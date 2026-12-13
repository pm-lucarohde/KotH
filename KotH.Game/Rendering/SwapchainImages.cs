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
        // Test aid: KOTH_SWAPCHAIN_IMAGES=n asks for n instead.
        static readonly uint Wanted = uint.TryParse(System.Environment.GetEnvironmentVariable("KOTH_SWAPCHAIN_IMAGES"), out uint n) ? n : 4;
        static delegate* unmanaged<VkDevice, VkSwapchainCreateInfoKHR*, VkAllocationCallbacks*, VkSwapchainKHR*, VkResult> create;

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
            // Windows: Mailbox frames go through the desktop compositor as GDI copies (PresentMon: ~11 ms to the
            // screen); Immediate gets a hardware flip (~4.5 ms, +13 % FPS on the 3070). KOTH_MAILBOX=1 keeps Mailbox.
            if (System.OperatingSystem.IsWindows() && info->presentMode == VkPresentModeKHR.Mailbox && System.Environment.GetEnvironmentVariable("KOTH_MAILBOX") != "1")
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
