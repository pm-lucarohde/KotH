using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KotH.Client.Rendering.Dlss;
using Stride.Graphics;
using Vortice.Vulkan;

namespace KotH.Client.Rendering
{
    /// <summary>Stride asks for the fewest swapchain images the driver allows (2 on Wayland, 3 on X11). The
    /// compositor holds one until its next refresh, so with 2 every frame waited ~2 ms to acquire (MountDestiny
    /// 266 FPS, with 4: 427). Swaps the device's vkCreateSwapchainKHR and remakes the first swapchain, once.</summary>
    public static unsafe class SwapchainImages
    {
        const string FifoLatestKhr = "VK_KHR_present_mode_fifo_latest_ready";
        const string FifoLatestExt = "VK_EXT_present_mode_fifo_latest_ready";
        // Test aid: KOTH_SWAPCHAIN_IMAGES=n asks for n instead.
        static readonly uint Wanted = uint.TryParse(Environment.GetEnvironmentVariable("KOTH_SWAPCHAIN_IMAGES"), out uint n) ? n : 4;
        static delegate* unmanaged<VkDevice, VkSwapchainCreateInfoKHR*, VkAllocationCallbacks*, VkSwapchainKHR*, VkResult> create;
        static VkInstanceApi instanceApi;
        static VkPhysicalDevice physicalDevice;

        /// <summary>Whether the device was made with VK_KHR/EXT_present_mode_fifo_latest_ready.</summary>
        public static bool FifoLatestReady { get; private set; }

        /// <summary>VulkanHook, before the device is made: the FIFO_LATEST_READY extension name if this GPU
        /// advertises it and its feature bit, else none.</summary>
        internal static string[] DeviceExtensions(VkInstanceApi api, VkPhysicalDevice physical)
        {
            instanceApi = api;
            physicalDevice = physical;
            uint count = 0;
            if (api.vkEnumerateDeviceExtensionProperties(physical, null, &count, null) != VkResult.Success || count == 0)
                return [];
            var list = new VkExtensionProperties[count];
            bool hasKhr = false, hasExt = false;
            fixed (VkExtensionProperties* p = list)
            {
                if (api.vkEnumerateDeviceExtensionProperties(physical, null, &count, p) != VkResult.Success)
                    return [];
                for (uint i = 0; i < count; i++)
                {
                    string name = Marshal.PtrToStringUTF8((nint)p[i].extensionName);
                    hasKhr |= name == FifoLatestKhr;
                    hasExt |= name == FifoLatestExt;
                }
            }
            if (!hasKhr && !hasExt)
                return [];
            var latest = new VkPhysicalDevicePresentModeFifoLatestReadyFeaturesKHR
            {
                sType = VkStructureType.PhysicalDevicePresentModeFifoLatestReadyFeaturesKHR
            };
            var features = new VkPhysicalDeviceFeatures2 { sType = VkStructureType.PhysicalDeviceFeatures2, pNext = &latest };
            api.vkGetPhysicalDeviceFeatures2(physical, &features);
            return latest.presentModeFifoLatestReady ? [hasKhr ? FifoLatestKhr : FifoLatestExt] : [];
        }

        /// <summary>VulkanHook, after the device took the FIFO_LATEST_READY extension.</summary>
        internal static void FifoLatestReadyMade() => FifoLatestReady = true;

        /// <summary>The FIFO_LATEST_READY feature struct to chain into VkDeviceCreateInfo.pNext.</summary>
        internal static VkPhysicalDevicePresentModeFifoLatestReadyFeaturesKHR Feature(void* next)
            => new VkPhysicalDevicePresentModeFifoLatestReadyFeaturesKHR
            {
                sType = VkStructureType.PhysicalDevicePresentModeFifoLatestReadyFeaturesKHR,
                pNext = next,
                presentModeFifoLatestReady = true
            };

        /// <summary>Right after the device is made.</summary>
        public static void Install(GraphicsDevice graphicsDevice)
        {
            if (create != null)
                return;
            VkDeviceApi api = StrideVulkan.DeviceApi(graphicsDevice);
            create = (delegate* unmanaged<VkDevice, VkSwapchainCreateInfoKHR*, VkAllocationCallbacks*, VkSwapchainKHR*, VkResult>)api.vkCreateSwapchainKHR_ptr.Value;
            delegate* unmanaged<VkDevice, VkSwapchainCreateInfoKHR*, VkAllocationCallbacks*, VkSwapchainKHR*, VkResult> hook = &Create;
            // A readonly field Stride reads at each call, as for the pipeline cache.
            Unsafe.AsRef(in api.vkCreateSwapchainKHR_ptr) = new PFN_vkVoidFunction((delegate* unmanaged<void>)hook);
            // The window's swapchain is made with the device, before this hook: made again through it.
            if (graphicsDevice.Presenter is SwapChainGraphicsPresenter presenter)
            {
                PresentationParameters d = presenter.Description;
                Recreate(presenter, d.BackBufferWidth, d.BackBufferHeight, d.BackBufferFormat);
            }
        }

        /// <summary>V-Sync on (Fifo) or off: Stride picks the present mode only when it makes a swapchain, and
        /// ApplyChanges keeps the old one at the same size, so the swapchain is made again here.</summary>
        public static void SetVSync(GraphicsDevice graphicsDevice, bool on)
        {
            PresentInterval interval = on ? PresentInterval.One : PresentInterval.Immediate;
            if (graphicsDevice?.Presenter is not SwapChainGraphicsPresenter presenter || presenter.PresentInterval == interval)
                return;
            presenter.PresentInterval = interval;
            PresentationParameters d = presenter.Description;
            graphicsDevice.Begin();
            Recreate(presenter, d.BackBufferWidth, d.BackBufferHeight, d.BackBufferFormat);
            graphicsDevice.End();
        }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RecreateBackBuffer")]
        static extern void Recreate(SwapChainGraphicsPresenter presenter, int width, int height, PixelFormat format);

        [UnmanagedCallersOnly]
        static VkResult Create(VkDevice device, VkSwapchainCreateInfoKHR* info, VkAllocationCallbacks* allocator, VkSwapchainKHR* made)
        {
            // Reflex paces only a swapchain made for it; Stride's chain is put back after.
            void* next = info->pNext;
            VkSwapchainLatencyCreateInfoNV latency = Reflex.SwapchainInfo(next);
            if (Reflex.Supported)
                info->pNext = &latency;
            VkResult result = CreateIn(device, info, allocator, made);
            info->pNext = next;
            if (result == VkResult.Success && Reflex.Supported)
                Reflex.SwapchainMade(*made);
            return result;
        }

        static VkResult CreateIn(VkDevice device, VkSwapchainCreateInfoKHR* info, VkAllocationCallbacks* allocator, VkSwapchainKHR* made)
        {
            // V-Sync: prefer FIFO_LATEST_READY on both Windows and Linux when the surface supports it, else FIFO.
            if (FifoLatestReady && info->presentMode == VkPresentModeKHR.Fifo && SurfaceSupports(info->surface, VkPresentModeKHR.FifoLatestReady))
            {
                info->presentMode = VkPresentModeKHR.FifoLatestReady;
                VkResult latest = CreateWithImages(device, info, allocator, made);
                if (latest == VkResult.Success)
                    return latest;
                info->oldSwapchain = default;
                info->presentMode = VkPresentModeKHR.Fifo;
            }
            // Windows: Mailbox frames go through the desktop compositor as GDI copies (PresentMon: ~11 ms to the
            // screen); Immediate gets a hardware flip (~4.5 ms, +13 % FPS on the 3070). KOTH_MAILBOX=1 keeps Mailbox.
            if (OperatingSystem.IsWindows() && info->presentMode == VkPresentModeKHR.Mailbox && Environment.GetEnvironmentVariable("KOTH_MAILBOX") != "1")
            {
                info->presentMode = VkPresentModeKHR.Immediate;
                VkResult immediate = CreateWithImages(device, info, allocator, made);
                if (immediate == VkResult.Success)
                    return immediate;
                // A failed vkCreateSwapchainKHR retires oldSwapchain; never pass it again on retry.
                info->oldSwapchain = default;
                info->presentMode = VkPresentModeKHR.Mailbox;
            }
            return CreateWithImages(device, info, allocator, made);
        }

        static bool SurfaceSupports(VkSurfaceKHR surface, VkPresentModeKHR wanted)
        {
            if (instanceApi == null || surface == VkSurfaceKHR.Null || physicalDevice == VkPhysicalDevice.Null)
                return false;
            if (instanceApi.vkGetPhysicalDeviceSurfacePresentModesKHR(physicalDevice, surface, out uint count) != VkResult.Success || count == 0 || count > 32)
                return false;
            Span<VkPresentModeKHR> modes = stackalloc VkPresentModeKHR[(int)count];
            if (instanceApi.vkGetPhysicalDeviceSurfacePresentModesKHR(physicalDevice, surface, modes) != VkResult.Success)
                return false;
            for (int i = 0; i < modes.Length; i++)
                if (modes[i] == wanted)
                    return true;
            return false;
        }

        static VkResult CreateWithImages(VkDevice device, VkSwapchainCreateInfoKHR* info, VkAllocationCallbacks* allocator, VkSwapchainKHR* made)
        {
            uint asked = info->minImageCount;
            if (asked < Wanted)
            {
                info->minImageCount = Wanted;
                VkResult more = create(device, info, allocator, made);
                info->minImageCount = asked;
                if (more == VkResult.Success)
                {
                    StartLog.Mark($"swapchain {info->imageExtent.width}x{info->imageExtent.height}, {info->presentMode}, {Wanted} images");
                    return more;
                }
                // Failed call retired oldSwapchain; clear it before falling back to Stride's image count.
                info->oldSwapchain = default;
                StartLog.Warn($"swapchain: {Wanted} images refused ({more}), {asked} as Stride asked");
            }
            return create(device, info, allocator, made);
        }
    }
}
