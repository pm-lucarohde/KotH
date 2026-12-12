using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KotH.Client.Rendering.Dlss;
using KotH.Shared.Net;
using Stride.Graphics;
using Vortice.Vulkan;

namespace KotH.Client.Rendering
{
    /// <summary>Stride makes every pipeline without a cache, so a start leaned on the driver's own disk cache
    /// (NVIDIA's stops at about 1 GB, then each start compiled again). The device's pipeline functions are
    /// swapped for ones that pass a cache of our own, kept in ~/.cache/KotH/pipelines.bin for this GPU and
    /// driver (across builds); loaded before the first pipeline, saved once the menu is ready and at exit.</summary>
    public static unsafe class PipelineCache
    {
        static readonly byte[] Magic = "KOTHPC1\n"u8.ToArray();
        // Earlier builds' pipelines pile up; past this it starts fresh. One build's set is 60-80 MB, so 128 MB dropped
        // the cache at every second start after an update (cold again): room for about three sets.
        const int Largest = 256 << 20;

        static delegate* unmanaged<VkDevice, VkPipelineCache, uint, VkGraphicsPipelineCreateInfo*, VkAllocationCallbacks*, VkPipeline*, VkResult> graphics;
        static delegate* unmanaged<VkDevice, VkPipelineCache, uint, VkComputePipelineCreateInfo*, VkAllocationCallbacks*, VkPipeline*, VkResult> compute;
        static VkPipelineCache cache;
        static VkDevice device;
        static VkDeviceApi api;
        static int made, saved;
        static readonly System.Threading.Lock saving = new System.Threading.Lock();

        /// <summary>Where the cache lives (also PipelineWarmup's file).</summary>
        public static string Folder => OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KotH", "cache")
            : Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } xdg ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "KotH");

        static string FilePath => Path.Combine(Folder, "pipelines.bin");

        /// <summary>Right after the device is made, before Stride's first pipeline; KOTH_PIPELINECACHE=0 leaves it out.</summary>
        public static void Install(GraphicsDevice graphicsDevice)
        {
            if (cache.Handle != 0 || Environment.GetEnvironmentVariable("KOTH_PIPELINECACHE") == "0")
                return;
            long at = StartLog.Now;
            try
            {
                device = StrideVulkan.Device(graphicsDevice);
                api = StrideVulkan.DeviceApi(graphicsDevice);
                byte[] initial = Load(graphicsDevice, out string why);
                VkPipelineCache made;
                fixed (byte* data = initial)
                {
                    var info = new VkPipelineCacheCreateInfo { initialDataSize = (ulong)(initial?.Length ?? 0), pInitialData = data };
                    VkResult result = api.vkCreatePipelineCache(device, &info, null, &made);
                    if (result != VkResult.Success && initial != null)
                    {
                        why = $"refused by the driver ({result})";
                        info.initialDataSize = 0;
                        info.pInitialData = null;
                        result = api.vkCreatePipelineCache(device, &info, null, &made);
                    }
                    if (result != VkResult.Success)
                    {
                        StartLog.Warn($"pipeline cache: none ({result})");
                        return;
                    }
                }
                cache = made;
                graphics = (delegate* unmanaged<VkDevice, VkPipelineCache, uint, VkGraphicsPipelineCreateInfo*, VkAllocationCallbacks*, VkPipeline*, VkResult>)
                    api.vkCreateGraphicsPipelines_ptr.Value;
                compute = (delegate* unmanaged<VkDevice, VkPipelineCache, uint, VkComputePipelineCreateInfo*, VkAllocationCallbacks*, VkPipeline*, VkResult>)
                    api.vkCreateComputePipelines_ptr.Value;
                // Readonly fields Stride reads at each call, as for the device hook.
                delegate* unmanaged<VkDevice, VkPipelineCache, uint, VkGraphicsPipelineCreateInfo*, VkAllocationCallbacks*, VkPipeline*, VkResult> g = &CreateGraphics;
                delegate* unmanaged<VkDevice, VkPipelineCache, uint, VkComputePipelineCreateInfo*, VkAllocationCallbacks*, VkPipeline*, VkResult> c = &CreateCompute;
                Unsafe.AsRef(in api.vkCreateGraphicsPipelines_ptr) = new PFN_vkVoidFunction((delegate* unmanaged<void>)g);
                Unsafe.AsRef(in api.vkCreateComputePipelines_ptr) = new PFN_vkVoidFunction((delegate* unmanaged<void>)c);
                StartLog.Took("pipeline cache", at, why);
            }
            catch (Exception e)
            {
                StartLog.Warn($"pipeline cache: none ({e.GetType().Name}: {e.Message})");
            }
        }

        [UnmanagedCallersOnly]
        static VkResult CreateGraphics(VkDevice d, VkPipelineCache c, uint count, VkGraphicsPipelineCreateInfo* infos, VkAllocationCallbacks* allocator, VkPipeline* pipelines)
        {
            Interlocked.Add(ref made, (int)count);
            if (Salt != null)
                for (uint i = 0; i < count; i++)
                    for (uint s = 0; s < infos[i].stageCount; s++)
                        if (infos[i].pStages[s].pSpecializationInfo == null)
                            ((VkPipelineShaderStageCreateInfo*)infos[i].pStages)[s].pSpecializationInfo = Salt;
            long at = StartLog.Now;
            VkResult result = graphics(d, c.Handle == 0 ? cache : c, count, infos, allocator, pipelines);
            NoteSlow("graphics", at);
            return result;
        }

        [UnmanagedCallersOnly]
        static VkResult CreateCompute(VkDevice d, VkPipelineCache c, uint count, VkComputePipelineCreateInfo* infos, VkAllocationCallbacks* allocator, VkPipeline* pipelines)
        {
            Interlocked.Add(ref made, (int)count);
            if (Salt != null)
                for (uint i = 0; i < count; i++)
                    if (infos[i].stage.pSpecializationInfo == null)
                        infos[i].stage.pSpecializationInfo = Salt;
            long at = StartLog.Now;
            VkResult result = compute(d, c.Handle == 0 ? cache : c, count, infos, allocator, pipelines);
            NoteSlow("compute", at);
            return result;
        }

        // Test aid: KOTH_PIPELINE_SALT=n gives every pipeline an unused specialization constant n, so the driver sees
        // new pipelines as after a shader change (its own disk cache cannot be turned off on Windows).
        static readonly VkSpecializationInfo* Salt = MakeSalt();

        static VkSpecializationInfo* MakeSalt()
        {
            if (!uint.TryParse(Environment.GetEnvironmentVariable("KOTH_PIPELINE_SALT"), out uint value))
                return null;
            var entry = (VkSpecializationMapEntry*)NativeMemory.Alloc((nuint)sizeof(VkSpecializationMapEntry));
            *entry = new VkSpecializationMapEntry { constantID = 0x4B07, offset = 0, size = 4 };
            var data = (uint*)NativeMemory.Alloc(4);
            *data = value;
            var info = (VkSpecializationInfo*)NativeMemory.Alloc((nuint)sizeof(VkSpecializationInfo));
            *info = new VkSpecializationInfo { mapEntryCount = 1, pMapEntries = entry, dataSize = 4, pData = data };
            return info;
        }

        // A pipeline the cache missed: the driver compiled it on the spot (a hitch where a frame waits on it).
        static void NoteSlow(string kind, long at)
        {
            if (StartLog.Now - at >= 2)
                StartLog.Took($"{kind} pipeline compiled by the driver", at);
        }

        /// <summary>Writes the cache if pipelines were made since the last save: off the game thread (the driver
        /// locks the cache itself), or at once at exit, before the device goes.</summary>
        public static void Save(bool now)
        {
            if (cache.Handle == 0 || Volatile.Read(ref made) == saved)
                return;
            if (now)
                Write();
            else
                Task.Run(Write);
        }

        static void Write()
        {
            lock (saving)
            {
                int count = Volatile.Read(ref made);
                if (count == saved || cache.Handle == 0)
                    return;
                long at = StartLog.Now;
                try
                {
                    var get = (delegate* unmanaged<VkDevice, VkPipelineCache, nuint*, void*, VkResult>)api.vkGetPipelineCacheData_ptr.Value;
                    nuint size = 0;
                    if (get(device, cache, &size, null) != VkResult.Success || size == 0)
                        return;
                    // Native, not a byte[]: the blob is ~120 MB, saved just after the load screen's collection,
                    // and a managed array that size counted against the round's collection budget.
                    byte* data = (byte*)NativeMemory.Alloc(size);
                    try
                    {
                        if (get(device, cache, &size, data) is not (VkResult.Success or VkResult.Incomplete))
                            return;
                        byte[] build = Encoding.ASCII.GetBytes(NetProtocol.BuildText);
                        string path = FilePath;
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        string temporary = path + ".new";
                        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                        {
                            file.Write(Magic);
                            file.Write(BitConverter.GetBytes(build.Length));
                            file.Write(build);
                            file.Write(new ReadOnlySpan<byte>(data, checked((int)size)));
                        }
                        File.Move(temporary, path, overwrite: true);
                    }
                    finally
                    {
                        NativeMemory.Free(data);
                    }
                    saved = count;
                    StartLog.Took($"pipeline cache saved, {count} pipelines this run, {size / 1024} KiB", at);
                    PipelineWarmup.Save();
                }
                catch (Exception e)
                {
                    StartLog.Warn($"pipeline cache not saved: {e.Message}");
                }
            }
        }

        // The driver's data from the file, or null with the reason: none, unreadable, too large, another GPU or driver.
        static byte[] Load(GraphicsDevice graphicsDevice, out string why)
        {
            string path = FilePath;
            if (!File.Exists(path))
            {
                why = "new";
                return null;
            }
            try
            {
                long size = new FileInfo(path).Length;
                if (size > Largest)
                {
                    why = $"dropped, {size >> 20} MB (starts fresh)";
                    return null;
                }
                byte[] all = File.ReadAllBytes(path);
                int at = Magic.Length + 4;
                int length = all.Length >= at ? BitConverter.ToInt32(all, Magic.Length) : -1;
                if (!all.AsSpan(0, Math.Min(all.Length, Magic.Length)).SequenceEqual(Magic) || length < 0 || all.Length < at + length + 32)
                {
                    why = "dropped, unreadable";
                    return null;
                }
                // Another build's pipelines stay: the driver keys each by its shaders and state.
                string build = Encoding.ASCII.GetString(all, at, length) == NetProtocol.BuildText ? "this build" : "an earlier build";
                byte[] data = all[(at + length)..];
                // VkPipelineCacheHeaderVersionOne: size, version, vendor, device, then the cache UUID.
                VkPhysicalDeviceProperties properties;
                StrideVulkan.InstanceApi(StrideVulkan.FactoryOf(null, false)).vkGetPhysicalDeviceProperties(StrideVulkan.PhysicalDevice(graphicsDevice), &properties);
                bool same = BitConverter.ToUInt32(data, 8) == properties.vendorID && BitConverter.ToUInt32(data, 12) == properties.deviceID
                            && new ReadOnlySpan<byte>(properties.pipelineCacheUUID, 16).SequenceEqual(data.AsSpan(16, 16));
                why = same ? $"loaded {data.Length / 1024} KiB from {build}" : "dropped, another GPU or driver";
                return same ? data : null;
            }
            catch (Exception e)
            {
                why = $"dropped, unreadable ({e.Message})";
                return null;
            }
        }

        /// <summary>At exit, before the device goes: stops warmup, saves, then destroys the cache.</summary>
        public static void Shutdown()
        {
            bool stopped = PipelineWarmup.Stop();
            Save(now: true);
            lock (saving)
            {
                // A warmup stuck in the driver still uses the cache: leave it to the process's end.
                if (cache.Handle == 0 || !stopped)
                    return;
                api.vkDestroyPipelineCache(device, cache, null);
                cache = default;
            }
        }
    }
}
