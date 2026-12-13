using Vortice.Vulkan;

namespace KotH.Client.Rendering
{
    /// <summary>The player's low-latency choice; Boost (Reflex only) also keeps the GPU's clocks up.</summary>
    public enum LowLatencyMode { Off, On, Boost }

    /// <summary>One switch for the GPU's low-latency mode: NVIDIA Reflex where the device has it, else AMD
    /// Anti-Lag 2, else nothing. The game calls these at the frame's points; each passes to the one in use.</summary>
    public static class LowLatency
    {
        /// <summary>Whether this GPU offers either.</summary>
        public static bool Supported => Reflex.Supported || AntiLag.Supported;

        /// <summary>The Settings row's name: the technique in use, else the plain words.</summary>
        public static string NameKey => Reflex.Supported ? "settings.gfx.reflex" : AntiLag.Supported ? "settings.gfx.antilag" : "settings.gfx.low_latency";

        /// <summary>What the settings ask for, given to the one in use.</summary>
        public static LowLatencyMode Mode
        {
            get => Reflex.Supported ? Reflex.Mode : AntiLag.Mode;
            set
            {
                Reflex.Mode = value;
                AntiLag.Mode = Reflex.Supported ? LowLatencyMode.Off : value;
            }
        }

        /// <summary>Update's start, where input is read.</summary>
        public static void InputRead()
        {
            Reflex.Mark(VkLatencyMarkerNV.SimulationStart);
            Reflex.Mark(VkLatencyMarkerNV.InputSample);
        }

        /// <summary>Draw's start: the frame's game logic is done, its rendering begins.</summary>
        public static void RenderStart()
        {
            Reflex.Mark(VkLatencyMarkerNV.SimulationEnd);
            Reflex.Mark(VkLatencyMarkerNV.RendersubmitStart);
        }

        /// <summary>Just before the present.</summary>
        public static void BeforePresent()
        {
            Reflex.Mark(VkLatencyMarkerNV.RendersubmitEnd);
            AntiLag.Present();
        }

        /// <summary>After the present, before the next frame pumps its events and reads input: may wait.</summary>
        public static void NextFrame()
        {
            Reflex.Sleep();
            AntiLag.Input();
        }
    }
}
