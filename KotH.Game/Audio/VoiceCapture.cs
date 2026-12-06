using System;
using System.Runtime.InteropServices;
using System.Text;

namespace KotH.Client.Audio
{
    /// <summary>Microphone capture: OpenAL Soft on Linux, native WinMM WaveIn on Windows (empty device
    /// name for the system default). 48 kHz mono 16-bit, read in 20 ms frames; buffered audio from
    /// before a start is discarded. Retries cleanly when the selected microphone changes.</summary>
    public sealed unsafe class VoiceCapture : IDisposable
    {
        public const int Rate = 48000, Frame = Rate / 50;
        const int MonoShort = 0x1101, CaptureSamples = 0x312;

        static readonly bool Windows = OperatingSystem.IsWindows();

        nint device;
        WinWaveIn waveIn;
        string openedFor, failedFor;
        bool running, failed;

        /// <summary>Why it is silent, null while it works.</summary>
        public string Failure { get; private set; }

        /// <summary>Starts recording on the device (opening it, or another one if the setting changed).</summary>
        public bool Start(string deviceName)
        {
            deviceName ??= "";
            if (failed && failedFor != deviceName)
            {
                failed = false;
                Failure = null;
            }
            if ((device != 0 || waveIn != null) && openedFor != deviceName)
                Close();
            if (device == 0 && waveIn == null && !Open(deviceName))
                return false;
            if (!running)
            {
                if (Windows)
                {
                    if (!waveIn.Start())
                        return Fail("WinMM waveInStart failed", deviceName);
                }
                else
                {
                    DropOpenAl();
                    Al.alcCaptureStart(device);
                }
                running = true;
            }
            return true;
        }

        public void Stop()
        {
            if (!running)
                return;
            if (Windows)
                waveIn?.Stop();
            else
                Al.alcCaptureStop(device);
            running = false;
        }

        /// <summary>The next 20 ms the microphone heard, if there are that many.</summary>
        public bool TryRead(Span<short> frame)
        {
            if (!running)
                return false;
            if (Windows)
                return waveIn != null && waveIn.TryRead(frame);
            if (AvailableOpenAl() < Frame)
                return false;
            fixed (short* p = frame)
                Al.alcCaptureSamples(device, p, Frame);
            return true;
        }

        int AvailableOpenAl()
        {
            int n = 0;
            Al.alcGetIntegerv(device, CaptureSamples, 1, &n);
            return n;
        }

        // Whatever waited from before the start: a press must not send old sound.
        void DropOpenAl()
        {
            Span<short> scrap = stackalloc short[Frame];
            for (int n = AvailableOpenAl(); n >= Frame; n -= Frame)
                fixed (short* p = scrap)
                    Al.alcCaptureSamples(device, p, Frame);
        }

        bool Open(string deviceName)
        {
            if (failed)
                return false;
            return Windows ? OpenWindows(deviceName) : OpenLinux(deviceName);
        }

        bool OpenLinux(string deviceName)
        {
            try
            {
                byte[] name = deviceName.Length > 0 ? Encoding.UTF8.GetBytes(deviceName + "\0") : null;
                fixed (byte* n = name)
                    device = Al.alcCaptureOpenDevice(n, Rate, MonoShort, Rate / 2);
                if (device == 0)
                    return Fail($"OpenAL opened no microphone ({(deviceName.Length > 0 ? deviceName : "system default")})", deviceName);
                openedFor = deviceName;
                return true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return Fail($"no OpenAL capture: {e.Message}", deviceName);
            }
        }

        bool OpenWindows(string deviceName)
        {
            try
            {
                if (!WinWaveIn.TryOpen(deviceName, out WinWaveIn opened, out string error))
                    return Fail(error, deviceName);
                waveIn = opened;
                openedFor = deviceName;
                return true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return Fail($"no WinMM capture: {e.Message}", deviceName);
            }
        }

        bool Fail(string why, string deviceName)
        {
            Close();
            failed = true;
            failedFor = deviceName;
            Failure = why;
            Console.WriteLine($"[voice] {why}");
            return false;
        }

        void Close()
        {
            if (Windows)
            {
                waveIn?.Dispose();
                waveIn = null;
                running = false;
                openedFor = null;
                return;
            }
            if (device == 0)
                return;
            Stop();
            Al.alcCaptureCloseDevice(device);
            device = 0;
            openedFor = null;
        }

        public void Dispose() => Close();

        static class Al
        {
            const string Lib = "libopenal.so.1";
            [DllImport(Lib)] public static extern nint alcCaptureOpenDevice(byte* name, uint rate, int format, int samples);
            [DllImport(Lib)] public static extern void alcCaptureStart(nint device);
            [DllImport(Lib)] public static extern void alcCaptureStop(nint device);
            [DllImport(Lib)] public static extern void alcCaptureSamples(nint device, void* buffer, int samples);
            [DllImport(Lib)] public static extern void alcGetIntegerv(nint device, int param, int size, int* data);
            [DllImport(Lib)] public static extern byte alcCaptureCloseDevice(nint device);
        }

        // Native Windows microphone capture via winmm.dll WaveIn (no third-party DLLs, no callback thread).
        sealed class WinWaveIn : IDisposable
        {
            const int Slots = 16, FrameBytes = Frame * sizeof(short);
            const uint WaveMapper = 0xFFFFFFFFu, WaveFormatPcm = 1u, WhdrDone = 0x00000001u, CallbackNull = 0u;

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            struct WaveFormatEx
            {
                public ushort FormatTag, Channels;
                public uint SamplesPerSec, AvgBytesPerSec;
                public ushort BlockAlign, BitsPerSample, Size;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            struct WaveHdr
            {
                public nint Data;
                public uint BufferLength, BytesRecorded;
                public nint User;
                public uint Flags, Loops;
                public nint Next, Reserved;
            }

            [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
            [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW")] static extern uint waveInGetDevCapsW(nuint id, Settings.AudioDevices.WaveInCapsW* caps, uint size);
            [DllImport("winmm.dll")] static extern uint waveInOpen(out nint hwi, uint id, WaveFormatEx* fmt, nuint callback, nuint instance, uint flags);
            [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(nint hwi, WaveHdr* hdr, uint size);
            [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(nint hwi, WaveHdr* hdr, uint size);
            [DllImport("winmm.dll")] static extern uint waveInAddBuffer(nint hwi, WaveHdr* hdr, uint size);
            [DllImport("winmm.dll")] static extern uint waveInStart(nint hwi);
            [DllImport("winmm.dll")] static extern uint waveInReset(nint hwi);
            [DllImport("winmm.dll")] static extern uint waveInClose(nint hwi);

            nint handle;
            WaveHdr* headers;
            short* samples;
            int prepared, head;

            public static bool TryOpen(string deviceName, out WinWaveIn result, out string error)
            {
                result = null;
                uint id = WaveMapper;
                if (deviceName.Length > 0 && !FindDevice(deviceName, out id))
                {
                    error = $"WinMM microphone not found ({deviceName})";
                    return false;
                }
                var fmt = new WaveFormatEx
                {
                    FormatTag = (ushort)WaveFormatPcm,
                    Channels = 1,
                    SamplesPerSec = Rate,
                    AvgBytesPerSec = Rate * sizeof(short),
                    BlockAlign = sizeof(short),
                    BitsPerSample = 16,
                    Size = 0,
                };
                uint rc = waveInOpen(out nint hwi, id, &fmt, 0, 0, CallbackNull);
                if (rc != 0 || hwi == 0)
                {
                    error = $"WinMM waveInOpen failed ({rc}, {(deviceName.Length > 0 ? deviceName : "system default")})";
                    return false;
                }
                var w = new WinWaveIn
                {
                    handle = hwi,
                    headers = (WaveHdr*)NativeMemory.AllocZeroed(Slots, (nuint)sizeof(WaveHdr)),
                    samples = (short*)NativeMemory.AllocZeroed((nuint)(Slots * Frame), sizeof(short)),
                };
                uint hdrSize = (uint)sizeof(WaveHdr);
                for (int i = 0; i < Slots; i++)
                {
                    w.headers[i].Data = (nint)(w.samples + i * Frame);
                    w.headers[i].BufferLength = FrameBytes;
                    if (waveInPrepareHeader(hwi, &w.headers[i], hdrSize) != 0)
                    {
                        w.Dispose();
                        error = "WinMM waveInPrepareHeader failed";
                        return false;
                    }
                    w.prepared = i + 1;
                    if (waveInAddBuffer(hwi, &w.headers[i], hdrSize) != 0)
                    {
                        w.Dispose();
                        error = "WinMM waveInAddBuffer failed";
                        return false;
                    }
                }
                result = w;
                error = null;
                return true;
            }

            static bool FindDevice(string wanted, out uint id)
            {
                uint count = waveInGetNumDevs();
                uint size = (uint)sizeof(Settings.AudioDevices.WaveInCapsW);
                for (uint i = 0; i < count; i++)
                {
                    Settings.AudioDevices.WaveInCapsW caps = default;
                    if (waveInGetDevCapsW(i, &caps, size) == 0 && caps.NameText() == wanted)
                    {
                        id = i;
                        return true;
                    }
                }
                id = WaveMapper;
                return false;
            }

            public bool Start() => handle != 0 && waveInStart(handle) == 0;

            public void Stop()
            {
                if (handle == 0)
                    return;
                waveInReset(handle);
                uint hdrSize = (uint)sizeof(WaveHdr);
                for (int i = 0; i < prepared; i++)
                    waveInAddBuffer(handle, &headers[i], hdrSize);
                head = 0;
            }

            public bool TryRead(Span<short> dst)
            {
                if (handle == 0 || headers == null)
                    return false;
                uint hdrSize = (uint)sizeof(WaveHdr);
                for (int step = 0; step < Slots; step++)
                {
                    WaveHdr* h = &headers[head];
                    if ((System.Threading.Volatile.Read(ref h->Flags) & WhdrDone) == 0)
                        return false;
                    bool full = h->BytesRecorded >= FrameBytes;
                    if (full)
                        new ReadOnlySpan<short>(samples + head * Frame, Frame).CopyTo(dst);
                    waveInAddBuffer(handle, h, hdrSize);
                    head = (head + 1) % Slots;
                    if (full)
                        return true;
                }
                return false;
            }

            public void Dispose()
            {
                if (handle != 0)
                {
                    waveInReset(handle);
                    uint hdrSize = (uint)sizeof(WaveHdr);
                    for (int i = 0; i < prepared; i++)
                        waveInUnprepareHeader(handle, &headers[i], hdrSize);
                    waveInClose(handle);
                    handle = 0;
                }
                if (headers != null) { NativeMemory.Free(headers); headers = null; }
                if (samples != null) { NativeMemory.Free(samples); samples = null; }
                prepared = 0;
            }
        }
    }
}
