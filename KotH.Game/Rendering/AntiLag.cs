using System;
using System.Runtime.InteropServices;
using KotH.Client.Rendering.Dlss;
using Stride.Graphics;
using Vortice.Vulkan;

namespace KotH.Client.Rendering
{
    /// <summary>AMD Anti-Lag 2 over VK_AMD_anti_lag: the driver holds the frame at its input stage so no
    /// frames queue up in front of the GPU, and learns the frame's end at its present stage. VulkanHook adds
    /// the extension where Reflex is missing; without it every call is a no-op.</summary>
    public static unsafe class AntiLag
    {
        const string Extension = "VK_AMD_anti_lag";

        /// <summary>Whether the device was made with the extension.</summary>
        public static bool Supported { get; private set; }

        /// <summary>Off or on (Boost is Reflex's own and counts as on here); Off while unsupported.</summary>
        public static LowLatencyMode Mode
        {
            get => mode;
            set => mode = Supported && value != LowLatencyMode.Off ? LowLatencyMode.On : LowLatencyMode.Off;
        }

        static LowLatencyMode mode;
        static VkDeviceApi api;
        static VkDevice device;
        static ulong frame;

        /// <summary>VulkanHook, before the device is made: the extension's name if this GPU has it as a
        /// feature, else none. Test aid: KOTH_ANTILAG=none acts as a GPU without it.</summary>
        internal static string[] DeviceExtensions(VkInstanceApi instanceApi, VkPhysicalDevice physical)
        {
            if (Environment.GetEnvironmentVariable("KOTH_ANTILAG") == "none")
                return [];
            uint count = 0;
            if (instanceApi.vkEnumerateDeviceExtensionProperties(physical, null, &count, null) != VkResult.Success || count == 0)
                return [];
            var list = new VkExtensionProperties[count];
            bool found = false;
            fixed (VkExtensionProperties* p = list)
            {
                if (instanceApi.vkEnumerateDeviceExtensionProperties(physical, null, &count, p) != VkResult.Success)
                    return [];
                for (uint i = 0; i < count; i++)
                    found |= Marshal.PtrToStringUTF8((nint)p[i].extensionName) == Extension;
            }
            if (!found)
                return [];
            var antiLag = new VkPhysicalDeviceAntiLagFeaturesAMD { sType = VkStructureType.PhysicalDeviceAntiLagFeaturesAMD };
            var features = new VkPhysicalDeviceFeatures2 { sType = VkStructureType.PhysicalDeviceFeatures2, pNext = &antiLag };
            instanceApi.vkGetPhysicalDeviceFeatures2(physical, &features);
            return antiLag.antiLag ? [Extension] : [];
        }

        /// <summary>VulkanHook, after the device took the extension.</summary>
        internal static void DeviceMade() => Supported = true;

        /// <summary>The feature the device must be made with, to put in its create chain.</summary>
        internal static VkPhysicalDeviceAntiLagFeaturesAMD Feature(void* next)
            => new VkPhysicalDeviceAntiLagFeaturesAMD { sType = VkStructureType.PhysicalDeviceAntiLagFeaturesAMD, pNext = next, antiLag = true };

        /// <summary>Right after the device is made.</summary>
        public static void Install(GraphicsDevice graphics)
        {
            if (!Supported || api != null)
                return;
            api = StrideVulkan.DeviceApi(graphics);
            device = StrideVulkan.Device(graphics);
            StartLog.Mark("anti-lag 2 on the device");
        }

        /// <summary>Before the next frame reads input: the driver may wait here.</summary>
        public static void Input() => Update(VkAntiLagStageAMD.InputAMD, ++frame);

        /// <summary>Just before the frame is presented.</summary>
        public static void Present() => Update(VkAntiLagStageAMD.PresentAMD, frame);

        static void Update(VkAntiLagStageAMD stage, ulong index)
        {
            if (api == null || frame == 0)
                return;
            var presentation = new VkAntiLagPresentationInfoAMD { sType = VkStructureType.AntiLagPresentationInfoAMD, stage = stage, frameIndex = index };
            var data = new VkAntiLagDataAMD
            {
                sType = VkStructureType.AntiLagDataAMD,
                mode = mode == LowLatencyMode.Off ? VkAntiLagModeAMD.OffAMD : VkAntiLagModeAMD.OnAMD,
                pPresentationInfo = &presentation,
            };
            api.vkAntiLagUpdateAMD(device, &data);
        }
    }
}
