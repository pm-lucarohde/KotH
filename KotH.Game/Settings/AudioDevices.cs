using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KotH.Client.Localization;

namespace KotH.Client.Settings
{
    /// <summary>Sound devices for Settings: OpenAL Soft on Linux (outputs and microphones) and WinMM
    /// WaveIn microphones on Windows (where Stride plays on XAudio2's system default). The empty name
    /// comes first for the system choice.</summary>
    public static unsafe class AudioDevices
    {
        const int AllDevices = 0x1013, Devices = 0x1005, CaptureDevices = 0x310;

        [DllImport("libopenal.so.1", EntryPoint = "alcGetString")]
        static extern nint LinuxString(nint device, int param);

        [DllImport("winmm.dll")]
        static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW")]
        static extern uint waveInGetDevCapsW(nuint deviceId, WaveInCapsW* caps, uint size);

        [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
        internal struct WaveInCapsW
        {
            public ushort Mid, Pid;
            public uint DriverVersion;
            public fixed char Name[32];
            public uint Formats;
            public ushort Channels, Reserved1;

            public string NameText()
            {
                fixed (char* p = Name)
                {
                    int len = 0;
                    while (len < 32 && p[len] != '\0')
                        len++;
                    return new string(p, 0, len);
                }
            }
        }

        static List<string> outputs, inputs;

        public static IReadOnlyList<string> Outputs() => outputs ??= OperatingSystem.IsWindows()
            ? new List<string> { "" } : ListOpenAl(AllDevices, Devices);

        public static IReadOnlyList<string> Inputs() => inputs ??= OperatingSystem.IsWindows()
            ? ListWindowsInputs() : ListOpenAl(CaptureDevices, CaptureDevices);

        /// <summary>A device as the page writes it; OpenAL Soft puts "OpenAL Soft on " before each name.</summary>
        public static string Text(string name) => string.IsNullOrEmpty(name) ? Loc.T("settings.sound.system_default")
            : name.StartsWith("OpenAL Soft on ") ? name[15..] : name;

        // OpenAL's list: NUL-terminated names ended by a second NUL; advance by raw bytes, not decoded UTF-8.
        static List<string> ListOpenAl(int param, int fallback)
        {
            var names = new List<string> { "" };
            try
            {
                nint text = LinuxString(0, param);
                if (text == 0)
                    text = LinuxString(0, fallback);
                while (text != 0 && Marshal.ReadByte(text) != 0)
                {
                    int len = 0;
                    while (Marshal.ReadByte(text, len) != 0)
                        len++;
                    names.Add(Marshal.PtrToStringUTF8(text, len) ?? "");
                    text += len + 1;
                }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
            }
            return names;
        }

        static List<string> ListWindowsInputs()
        {
            var names = new List<string> { "" };
            try
            {
                uint count = waveInGetNumDevs();
                uint size = (uint)sizeof(WaveInCapsW);
                for (uint i = 0; i < count; i++)
                {
                    WaveInCapsW caps = default;
                    if (waveInGetDevCapsW(i, &caps, size) != 0)
                        continue;
                    string name = caps.NameText();
                    if (name.Length > 0 && !names.Contains(name))
                        names.Add(name);
                }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
            }
            return names;
        }
    }
}
