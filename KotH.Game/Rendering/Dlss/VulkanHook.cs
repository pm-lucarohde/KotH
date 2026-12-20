using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Vortice.Vulkan;

namespace KotH.Client.Rendering.Dlss
{
    /// <summary>Stride 4.4 makes its Vulkan device with the swapchain extension only. Before the game
    /// creates it, its vkCreateDevice pointer is swapped for one that also asks for what DLSS and the
    /// low-latency mode need; if the device refuses, it is made as Stride wanted and both stay off.</summary>
    internal static unsafe class VulkanHook
    {
        static delegate* unmanaged<VkPhysicalDevice, VkDeviceCreateInfo*, VkAllocationCallbacks*, VkDevice*, VkResult> original;
        static VkInstance instance;
        static VkInstanceApi instanceApi;

        /// <summary>Whether the device got DLSS's extensions.</summary>
        public static bool Extended { get; private set; }

        /// <summary>Hooks the device creation; once, before the game's Run.</summary>
        public static void Install()
        {
            if (original != null)
                return;
            try
            {
                object factory = StrideVulkan.FactoryOf(null, false);
                instance = StrideVulkan.Instance(factory);
                VkInstanceApi api = instanceApi = StrideVulkan.InstanceApi(factory);
                original = (delegate* unmanaged<VkPhysicalDevice, VkDeviceCreateInfo*, VkAllocationCallbacks*, VkDevice*, VkResult>)
                    api.vkCreateDevice_ptr.Value;
                delegate* unmanaged<VkPhysicalDevice, VkDeviceCreateInfo*, VkAllocationCallbacks*, VkDevice*, VkResult> hook = &CreateDevice;
                // A readonly field Stride reads at each call; written once, before the device exists.
                System.Runtime.CompilerServices.Unsafe.AsRef(in api.vkCreateDevice_ptr) = new PFN_vkVoidFunction((delegate* unmanaged<void>)hook);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[dlss] no Vulkan hook: {e.Message}");
            }
        }

        [UnmanagedCallersOnly]
        static VkResult CreateDevice(VkPhysicalDevice physical, VkDeviceCreateInfo* info, VkAllocationCallbacks* allocator, VkDevice* device)
        {
            List<string> wanted;
            try
            {
                wanted = Dlss.DeviceExtensions(instance, physical);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[dlss] off: {e.GetType().Name}");
                wanted = new List<string>();
            }
            bool dlss = wanted.Count > 0;
            // The low-latency mode: Reflex where the GPU has it, else AMD's Anti-Lag 2.
            string[] reflex = [], antiLag = [], fifoLatest = [];
            try
            {
                reflex = Reflex.DeviceExtensions(instanceApi, physical);
                if (reflex.Length == 0)
                    antiLag = AntiLag.DeviceExtensions(instanceApi, physical);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[latency] off: {e.GetType().Name}");
            }
            try
            {
                fifoLatest = SwapchainImages.DeviceExtensions(instanceApi, physical);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[swapchain] fifo_latest_ready off: {e.GetType().Name}");
            }
            if (!dlss && reflex.Length == 0 && antiLag.Length == 0 && fifoLatest.Length == 0)
                return original(physical, info, allocator, device);
            if (dlss)
                Console.WriteLine($"[dlss] device extensions wanted: {string.Join(", ", wanted)}");
            wanted.AddRange(reflex);
            wanted.AddRange(antiLag);
            wanted.AddRange(fifoLatest);

            // Stride's names, then the missing ones, as one array of C strings.
            var names = new List<nint>();
            var have = new HashSet<string>();
            for (uint i = 0; i < info->enabledExtensionCount; i++)
            {
                names.Add((nint)info->ppEnabledExtensionNames[i]);
                have.Add(Marshal.PtrToStringUTF8((nint)info->ppEnabledExtensionNames[i]) ?? "");
            }
            var owned = new List<nint>();
            foreach (string name in wanted)
                if (have.Add(name))
                {
                    nint text = Marshal.StringToCoTaskMemUTF8(name);
                    owned.Add(text);
                    names.Add(text);
                }
            nint* array = stackalloc nint[names.Count];
            for (int i = 0; i < names.Count; i++)
                array[i] = names[i];

            VkDeviceCreateInfo extended = *info;
            extended.enabledExtensionCount = (uint)names.Count;
            extended.ppEnabledExtensionNames = (byte**)array;
            VkPhysicalDevicePresentIdFeaturesKHR presentIds = Reflex.Feature(info->pNext);
            VkPhysicalDeviceAntiLagFeaturesAMD antiLagFeature = AntiLag.Feature(info->pNext);
            if (reflex.Length > 0)
                extended.pNext = &presentIds;
            else if (antiLag.Length > 0)
                extended.pNext = &antiLagFeature;
            VkPhysicalDevicePresentModeFifoLatestReadyFeaturesKHR fifoLatestFeature = SwapchainImages.Feature(extended.pNext);
            if (fifoLatest.Length > 0)
                extended.pNext = &fifoLatestFeature;
            bool addresses = wanted.Contains("VK_KHR_buffer_device_address") || wanted.Contains("VK_EXT_buffer_device_address");
            VkPhysicalDeviceVulkan12Features* features12 = Find12(info->pNext);
            VkBool32 before = features12 != null ? features12->bufferDeviceAddress : VkBool32.False;
            if (addresses && features12 != null)
                features12->bufferDeviceAddress = VkBool32.True;

            VkResult result = original(physical, &extended, allocator, device);
            if (result != VkResult.Success)
            {
                Console.WriteLine($"[dlss] device refused the extensions ({result}), DLSS and low latency off");
                if (features12 != null)
                    features12->bufferDeviceAddress = before;
                result = original(physical, info, allocator, device);
            }
            else
            {
                Extended = dlss;
                if (reflex.Length > 0)
                    Reflex.DeviceMade();
                if (antiLag.Length > 0)
                    AntiLag.DeviceMade();
                if (fifoLatest.Length > 0)
                    SwapchainImages.FifoLatestReadyMade();
                Console.WriteLine($"[vulkan] extra device extensions: {string.Join(", ", wanted)}");
            }
            foreach (nint text in owned)
                Marshal.FreeCoTaskMem(text);
            return result;
        }

        static VkPhysicalDeviceVulkan12Features* Find12(void* next)
        {
            for (var s = (VkBaseInStructure*)next; s != null; s = s->pNext)
                if (s->sType == VkStructureType.PhysicalDeviceVulkan12Features)
                    return (VkPhysicalDeviceVulkan12Features*)s;
            return null;
        }
    }
}
