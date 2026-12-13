using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KotH.Client.Rendering.Dlss;
using Stride.Graphics;
using Vortice.Vulkan;

namespace KotH.Client.Rendering
{
    /// <summary>NVIDIA Reflex over VK_NV_low_latency2: each frame waits before it reads input until the driver
    /// says the GPU will be free, so no frames queue up in front of it. VulkanHook adds the extensions,
    /// SwapchainImages the latency mode; Stride's submits and presents carry the frame's id through hooks
    /// here. Without support (no NVIDIA card, old driver) every call is a no-op.</summary>
    public static unsafe class Reflex
    {
        const string SleepExtension = "VK_NV_low_latency2", IdExtension = "VK_KHR_present_id";

        /// <summary>Whether the device was made with Reflex's extensions.</summary>
        public static bool Supported { get; private set; }

        /// <summary>What the settings ask for; Off while unsupported.</summary>
        public static LowLatencyMode Mode
        {
            get => mode;
            set
            {
                mode = Supported ? value : LowLatencyMode.Off;
                Apply();
            }
        }

        static LowLatencyMode mode, applied;
        static bool modeSet;
        static VkDeviceApi api;
        static VkDevice device;
        static VkSwapchainKHR swapchain;
        static VkSemaphore semaphore;
        static ulong slept, frame = 1;   // the semaphore's last value; the present id of the frame being built
        static int missed;
        static delegate* unmanaged<VkQueue, uint, VkSubmitInfo2*, VkFence, VkResult> submit;
        static delegate* unmanaged<VkQueue, VkPresentInfoKHR*, VkResult> present;

        /// <summary>VulkanHook, before the device is made: Reflex's extension names if this GPU has both and
        /// present ids as a feature, else none. Test aid: KOTH_REFLEX=none acts as a GPU without it.</summary>
        internal static string[] DeviceExtensions(VkInstanceApi instanceApi, VkPhysicalDevice physical)
        {
            if (Environment.GetEnvironmentVariable("KOTH_REFLEX") == "none")
                return [];
            uint count = 0;
            if (instanceApi.vkEnumerateDeviceExtensionProperties(physical, null, &count, null) != VkResult.Success || count == 0)
                return [];
            var list = new VkExtensionProperties[count];
            bool sleep = false, ids = false;
            fixed (VkExtensionProperties* p = list)
            {
                if (instanceApi.vkEnumerateDeviceExtensionProperties(physical, null, &count, p) != VkResult.Success)
                    return [];
                for (uint i = 0; i < count; i++)
                {
                    string name = Marshal.PtrToStringUTF8((nint)p[i].extensionName);
                    sleep |= name == SleepExtension;
                    ids |= name == IdExtension;
                }
            }
            if (!sleep || !ids)
                return [];
            var idFeatures = new VkPhysicalDevicePresentIdFeaturesKHR { sType = VkStructureType.PhysicalDevicePresentIdFeaturesKHR };
            var features = new VkPhysicalDeviceFeatures2 { sType = VkStructureType.PhysicalDeviceFeatures2, pNext = &idFeatures };
            instanceApi.vkGetPhysicalDeviceFeatures2(physical, &features);
            return idFeatures.presentId ? [IdExtension, SleepExtension] : [];
        }

        /// <summary>VulkanHook, after the device took the extensions.</summary>
        internal static void DeviceMade() => Supported = true;

        /// <summary>The present-id feature the device must be made with, to put in its create chain.</summary>
        internal static VkPhysicalDevicePresentIdFeaturesKHR Feature(void* next)
            => new VkPhysicalDevicePresentIdFeaturesKHR { sType = VkStructureType.PhysicalDevicePresentIdFeaturesKHR, pNext = next, presentId = true };

        /// <summary>Right after the device is made, before SwapchainImages makes the first swapchain again.</summary>
        public static void Install(GraphicsDevice graphics)
        {
            if (!Supported || submit != null)
                return;
            api = StrideVulkan.DeviceApi(graphics);
            device = StrideVulkan.Device(graphics);
            var timeline = new VkSemaphoreTypeCreateInfo { sType = VkStructureType.SemaphoreTypeCreateInfo, semaphoreType = VkSemaphoreType.Timeline };
            var info = new VkSemaphoreCreateInfo { sType = VkStructureType.SemaphoreCreateInfo, pNext = &timeline };
            VkSemaphore made;
            if (api.vkCreateSemaphore(device, &info, null, &made) != VkResult.Success)
            {
                Supported = false;
                StartLog.Warn("reflex: no timeline semaphore, off");
                return;
            }
            semaphore = made;
            submit = (delegate* unmanaged<VkQueue, uint, VkSubmitInfo2*, VkFence, VkResult>)api.vkQueueSubmit2_ptr.Value;
            present = (delegate* unmanaged<VkQueue, VkPresentInfoKHR*, VkResult>)api.vkQueuePresentKHR_ptr.Value;
            delegate* unmanaged<VkQueue, uint, VkSubmitInfo2*, VkFence, VkResult> s = &Submit;
            delegate* unmanaged<VkQueue, VkPresentInfoKHR*, VkResult> p = &Present;
            // Readonly fields Stride reads at each call, as for the swapchain and the pipeline cache.
            Unsafe.AsRef(in api.vkQueueSubmit2_ptr) = new PFN_vkVoidFunction((delegate* unmanaged<void>)s);
            Unsafe.AsRef(in api.vkQueuePresentKHR_ptr) = new PFN_vkVoidFunction((delegate* unmanaged<void>)p);
        }

        /// <summary>SwapchainImages: what a new swapchain's create chain gets, so the driver paces it.</summary>
        internal static VkSwapchainLatencyCreateInfoNV SwapchainInfo(void* next)
            => new VkSwapchainLatencyCreateInfoNV { sType = VkStructureType.SwapchainLatencyCreateInfoNV, pNext = next, latencyModeEnable = true };

        /// <summary>SwapchainImages, after a swapchain was made with SwapchainInfo: the mode goes to it.</summary>
        internal static void SwapchainMade(VkSwapchainKHR made)
        {
            if (submit == null)
                return;
            swapchain = made;
            modeSet = false;
            Apply();
        }

        static void Apply()
        {
            if (swapchain == VkSwapchainKHR.Null || modeSet && applied == mode)
                return;
            var info = new VkLatencySleepModeInfoNV
            {
                sType = VkStructureType.LatencySleepModeInfoNV,
                lowLatencyMode = mode != LowLatencyMode.Off,
                lowLatencyBoost = mode == LowLatencyMode.Boost,
            };
            VkResult result = api.vkSetLatencySleepModeNV(device, swapchain, &info);
            (applied, modeSet, missed) = (mode, true, 0);
            StartLog.Mark($"reflex {mode.ToString().ToLowerInvariant()}{(result == VkResult.Success ? "" : $" refused ({result})")}");
        }

        /// <summary>A point of the frame for the driver's timing (input read, simulation, render, present).</summary>
        public static void Mark(VkLatencyMarkerNV marker)
        {
            if (swapchain == VkSwapchainKHR.Null)
                return;
            var info = new VkSetLatencyMarkerInfoNV { sType = VkStructureType.SetLatencyMarkerInfoNV, presentID = frame, marker = marker };
            api.vkSetLatencyMarkerNV(device, swapchain, &info);
        }

        /// <summary>After the present, before the next frame reads input: waits until the driver says go.
        /// A driver that never signals is given up after three 100 ms waits in a row.</summary>
        public static void Sleep()
        {
            if (swapchain == VkSwapchainKHR.Null || mode == LowLatencyMode.Off || missed >= 3)
                return;
            VkSemaphore s = semaphore;
            ulong value = ++slept;
            var info = new VkLatencySleepInfoNV { sType = VkStructureType.LatencySleepInfoNV, signalSemaphore = s, value = value };
            if (api.vkLatencySleepNV(device, swapchain, &info) != VkResult.Success)
                return;
            var wait = new VkSemaphoreWaitInfo { sType = VkStructureType.SemaphoreWaitInfo, semaphoreCount = 1, pSemaphores = &s, pValues = &value };
            if (api.vkWaitSemaphores(device, &wait, 100_000_000) == VkResult.Success)
                missed = 0;
            else if (++missed == 3)
                StartLog.Warn("reflex: the driver stopped answering, no more waits");
        }

        // Every submit until the present belongs to the frame being built.
        [UnmanagedCallersOnly]
        static VkResult Submit(VkQueue queue, uint count, VkSubmitInfo2* submits, VkFence fence)
        {
            if (count == 0 || count > 16)
                return submit(queue, count, submits, fence);
            VkLatencySubmissionPresentIdNV* ids = stackalloc VkLatencySubmissionPresentIdNV[(int)count];
            VkSubmitInfo2* copies = stackalloc VkSubmitInfo2[(int)count];
            for (int i = 0; i < count; i++)
            {
                ids[i] = new VkLatencySubmissionPresentIdNV { sType = VkStructureType.LatencySubmissionPresentIdNV, pNext = submits[i].pNext, presentID = frame };
                copies[i] = submits[i];
                copies[i].pNext = &ids[i];
            }
            return submit(queue, count, copies, fence);
        }

        // The window's present carries the frame's id; the next frame starts with the next one.
        [UnmanagedCallersOnly]
        static VkResult Present(VkQueue queue, VkPresentInfoKHR* info)
        {
            if (info->swapchainCount != 1 || info->pSwapchains[0] != swapchain)
                return present(queue, info);
            ulong id = frame;
            Mark(VkLatencyMarkerNV.PresentStart);
            var ids = new VkPresentIdKHR { sType = VkStructureType.PresentIdKHR, pNext = info->pNext, swapchainCount = 1, pPresentIds = &id };
            VkPresentInfoKHR copy = *info;
            copy.pNext = &ids;
            VkResult result = present(queue, &copy);
            Mark(VkLatencyMarkerNV.PresentEnd);
            frame++;
            if (log != null && frame % 32 == 0)
                Collect();
            return result;
        }

        // Test aid KOTH_REFLEXLOG=file: per frame the driver's time from reading input to the GPU's end of
        // the frame, written at exit (count, mean, median, 99th percentile in ms), for Off/On A/B runs.
        static readonly string log = Environment.GetEnvironmentVariable("KOTH_REFLEXLOG");
        static readonly VkLatencyTimingsFrameReportNV[] reports = log != null ? new VkLatencyTimingsFrameReportNV[64] : null;
        static readonly float[] latencies = log != null ? new float[1 << 18] : null;
        static int latencyCount;
        static ulong lastReported;

        static void Collect()
        {
            fixed (VkLatencyTimingsFrameReportNV* p = reports)
            {
                for (int i = 0; i < reports.Length; i++)
                    p[i] = new VkLatencyTimingsFrameReportNV { sType = VkStructureType.LatencyTimingsFrameReportNV };
                var info = new VkGetLatencyMarkerInfoNV { sType = VkStructureType.GetLatencyMarkerInfoNV, timingCount = (uint)reports.Length, pTimings = p };
                api.vkGetLatencyTimingsNV(device, swapchain, &info);
                for (int i = 0; i < info.timingCount && i < reports.Length; i++)
                {
                    VkLatencyTimingsFrameReportNV r = p[i];
                    if (r.presentID <= lastReported || r.inputSampleTimeUs == 0 || r.gpuRenderEndTimeUs <= r.inputSampleTimeUs)
                        continue;
                    lastReported = r.presentID;
                    if (latencyCount < latencies.Length)
                        latencies[latencyCount++] = (r.gpuRenderEndTimeUs - r.inputSampleTimeUs) / 1000f;
                }
            }
        }

        /// <summary>At exit: the latency summary for KOTH_REFLEXLOG.</summary>
        public static void WriteLog()
        {
            if (log == null)
                return;
            Span<float> seen = latencies.AsSpan(0, latencyCount);
            seen.Sort();
            double sum = 0;
            foreach (float v in seen)
                sum += v;
            string line = latencyCount == 0
                ? $"reflex {mode}: no timings (supported {Supported})"
                : $"reflex {mode}: {latencyCount} frames, input to GPU end mean {sum / latencyCount:F2} ms, median {seen[latencyCount / 2]:F2}, p99 {seen[latencyCount * 99 / 100]:F2}";
            File.WriteAllText(log, line + Environment.NewLine);
            Console.WriteLine(line);
        }
    }
}
