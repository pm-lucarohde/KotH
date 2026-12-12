using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using KotH.Client;
using KotH.Client.Audio;
using KotH.Client.Hud;
using KotH.Client.Net;
using KotH.Client.Player;
using KotH.Client.Settings;
using KotH.Client.Steam;
using Stride.Core.Diagnostics;
using Stride.Core.Mathematics;
using Stride.Core.Threading;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Input;

#if !WINDOWS
Gen0Budget.Ensure(args);
#endif
DevSwitches.Apply();
StartLog.Begin(args);
#if !WINDOWS
StdCxxPreload.Run();
#endif

// Logs with decimal points, whatever the machine's locale.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

// Six render threads instead of all 24: Stride's workers spin after every
// parallel loop, and on this scene fewer of them are faster and far lighter
// on the CPU (measured 20.10.2026, Luca's choice). The variable still wins.
if (Environment.GetEnvironmentVariable("STRIDE_MAX_PARALLELISM") == null)
    Dispatcher.MaxDegreeOfParallelism = 6;

// Satori GC (Linux build) in LowLatency: pauses under 1 ms for ~5 % FPS (A/B 11.11.2026, Luca's choice).
// Builds without Satori keep the default. Measuring aid: KOTH_GCLATENCY=Interactive|LowLatency|… wins.
if (Enum.TryParse(Environment.GetEnvironmentVariable("KOTH_GCLATENCY"), out System.Runtime.GCLatencyMode latency))
    System.Runtime.GCSettings.LatencyMode = latency;
else if (GC.GetConfigurationVariables().ContainsKey("SatoriGC"))
    System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.LowLatency;

// Before the options are read: the player's name comes from Steam.
long steamAt = StartLog.Now;
SteamClient.Start();
StartLog.Took("steam", steamAt, SteamClient.Ready ? "ready" : SteamClient.Failure);
// The own XP and wins come from Steam's leaderboards (KotH.Client.Steam.SteamStats).
KotH.Client.Steam.SteamStats.Start();
#if !WINDOWS
// In a Wayland session the window is native there (system SDL, Vulkan instance with Wayland's surface).
KotH.Client.Rendering.Wayland.Prepare(typeof(KotHGame).Assembly);
#endif
using var game = new KotHGame();
game.Run();
KotH.Client.Steam.SteamStats.Settle(3);
SteamClient.Shutdown();

/// <summary>The game: borderless fullscreen, F11 toggles the window. Plus test aids (KOTH_*
/// below, times from the end of the load screen): KOTH_SHOT=path saves the back buffer as PNG
/// after KOTH_SHOT_SECONDS with the F3 readout and quits; taken inside the game on purpose, a
/// desktop screenshot would capture whatever else is on the screen.</summary>
sealed class KotHGame : Game
{
    readonly string shotPath = Environment.GetEnvironmentVariable("KOTH_SHOT");
    readonly double shotSeconds = Number("KOTH_SHOT_SECONDS") ?? 3.0;
    readonly double? shotYaw = Number("KOTH_SHOT_YAW"); // view held there, with _PITCH and _FOV
    readonly double shotSpin = Number("KOTH_SHOT_SPIN") ?? 0.0; // turns the view steadily, deg/s (pilot: view only, pitch sways)
    readonly double shotPitch = Number("KOTH_SHOT_PITCH") ?? 0.0;
    readonly double? shotFov = Number("KOTH_SHOT_FOV");
    readonly double shotThirdDistance = Number("KOTH_SHOT_THIRD") ?? 0.0; // third person (1), above 1 the camera's distance in metres
    bool shotThird => shotThirdDistance > 0.0;
    readonly bool shotStill = Environment.GetEnvironmentVariable("KOTH_SHOT_STILL") == "1"; // no fog, clouds or their shadow
    Vector3? shotAt = Point("KOTH_SHOT_AT"); // body there (Stride metres), again on every placing
    readonly double? shotFace = Number("KOTH_SHOT_FACE"); // turned this way (deg) when placed
    int shotPlaced = int.MinValue;   // placed once at the start too (maps without a spawn ring never place)
    PlayerInputReader shotPlacedBody;
    bool shotSwing = Environment.GetEnvironmentVariable("KOTH_SHOT_SWING") == "1"; // swings 1 s before, reports the hit
    bool shotShake = Environment.GetEnvironmentVariable("KOTH_SHOT_SHAKE") == "1"; // takes a hit, reports the shake
    bool shotBlink = Environment.GetEnvironmentVariable("KOTH_SHOT_BLINK") == "1"; // every figure shows shut lids
    double? shotHit = Number("KOTH_SHOT_HIT", 0); // deg[,s]: hits every figure from deg (0 front, 90 right)
    readonly double shotHitLead = Number("KOTH_SHOT_HIT", 1) ?? 0.1; // s before the shot
    readonly string shotMove = Environment.GetEnvironmentVariable("KOTH_SHOT_MOVE"); // x,y[,sprint[,s]] held (D and W +1) until s
    PlayerInputReader shotMoved;
    bool shotMoveReleased;
    readonly double shotMoveUntil = Environment.GetEnvironmentVariable("KOTH_SHOT_MOVE")?.Split(',') is { Length: > 3 } held
        ? double.Parse(held[3], CultureInfo.InvariantCulture) : double.PositiveInfinity;
    // KOTH_SHOT_APPLY=s:file.toml[;s:file.toml]: Apply on the Settings page with that file's settings at s.
    readonly Queue<(double At, string File)> shotApplies = new Queue<(double, string)>(
        (Environment.GetEnvironmentVariable("KOTH_SHOT_APPLY") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => (double.Parse(p[..p.IndexOf(':')], CultureInfo.InvariantCulture), p[(p.IndexOf(':') + 1)..])));
    double? shotCrouch = Number("KOTH_SHOT_CROUCH"); // crouch held from s (out of a sprint: slide)
    double? shotDash = Number("KOTH_SHOT_DASH", 0); // s[,m]: crouch tapped at s (a dash from 1.5 m up), lifted m first
    readonly double shotDashLift = Number("KOTH_SHOT_DASH", 1) ?? 0.0;
    bool shotDashLifted;
    readonly double shotVideo = Number("KOTH_SHOT_VIDEO") ?? 0.0; // last s as raw 30 fps frames, path.rgba
    FileStream video;
    double videoAt = double.NaN;
    // KOTH_SHOT_CROP=x,y,w,h: the video is every frame of that region instead, read back a few frames late
    // through a staging ring so the game keeps its frame rate; frame times to path.times.
    readonly int[] shotCrop = Environment.GetEnvironmentVariable("KOTH_SHOT_CROP")?.Split(',').Select(int.Parse).ToArray();
    Texture[] cropRing;
    readonly Queue<(int Slot, double Time)> cropPending = new();
    byte[] cropData;
    int cropNext;
    StreamWriter cropTimes;
    // KOTH_SHOT_TURN=deg,s[,orbit] turns the view at s (third person: the camera circles by orbit),
    // KOTH_SHOT_JUMP=s[,s2] jumps (s2: double jump), KOTH_SHOT_STRIKE=s[,s2] swings every cane.
    readonly double[] shotTurn = Environment.GetEnvironmentVariable("KOTH_SHOT_TURN")?.Split(',')
        .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
    readonly Queue<double> shotJumps = new Queue<double>(
        (Environment.GetEnvironmentVariable("KOTH_SHOT_JUMP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.Parse(s, CultureInfo.InvariantCulture)));
    // KOTH_SHOT_BLASTER=s draws the blaster at s, KOTH_SHOT_FIRE=s[,s2] presses the trigger (or swings).
    double? shotBlaster = Number("KOTH_SHOT_BLASTER");
    readonly Queue<double> shotFires = new Queue<double>(
        (Environment.GetEnvironmentVariable("KOTH_SHOT_FIRE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.Parse(s, CultureInfo.InvariantCulture)));
    readonly Queue<double> shotStrikes = new Queue<double>(
        (Environment.GetEnvironmentVariable("KOTH_SHOT_STRIKE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.Parse(s, CultureInfo.InvariantCulture)));
    // KOTH_FRAMELOG=path writes a line per frame at the end (FrameRow) and one per collection to path.gc (GcRow);
    // KOTH_FRAMELOG_SECONDS=s quits after s seconds of running round, KOTH_SHOT_PILOT=1 has the host's bot
    // director fly the own figure.
    readonly string frameLogPath = Environment.GetEnvironmentVariable("KOTH_FRAMELOG");
    readonly double frameLogSeconds = Number("KOTH_FRAMELOG_SECONDS") ?? double.PositiveInfinity;
    readonly bool shotPilot = Environment.GetEnvironmentVariable("KOTH_SHOT_PILOT") == "1";
    // KOTH_GPULOG=path: Stride's profiler on, every GPU timing of the running round (start, ms, pass) at the end.
    readonly string gpuLogPath = Environment.GetEnvironmentVariable("KOTH_GPULOG");
    System.Collections.Concurrent.ConcurrentQueue<(double At, double Ms, string Key)> gpuEvents;
    volatile bool gpuRecording;
    readonly string posLogPath = Environment.GetEnvironmentVariable("KOTH_POSLOG"); // own body per tick, F8 marks
    StreamWriter posLog;
    int posTick = int.MinValue;
    readonly double? musicVolume = Number("KOTH_MUSIC_VOLUME"); // 0..1; 0 mutes the sounds too
    readonly double? musicTail = Number("KOTH_MUSIC_TAIL"); // tracks start s before their end
    readonly double? sfxVolume = Number("KOTH_SFX_VOLUME"); // 0..1 for ambience and figures
    readonly bool soundLog = Environment.GetEnvironmentVariable("KOTH_SOUNDLOG") == "1"; // logs every sound
    bool sfxSet;
    readonly bool headless = Environment.GetEnvironmentVariable("KOTH_HEADLESS") == "1"; // no window, renders KOTH_SIZE
    bool musicSet;
    // KOTH_START_AWAY=focus|minimize: test aid, the window loses the focus (another window in front) or is
    // minimised right after it shows, and gets it back a second after the load screen lifted.
    readonly string startAway = Environment.GetEnvironmentVariable("KOTH_START_AWAY");
    nint awayWindow;
    double awayBack = double.NaN;
    TimeSpan minimizedRate;
    bool minimizedRestored;
    Int2 windowedSize;
    bool confined;

    // Fullscreen before loading, see Initialize; the size asked for then is
    // where F11 returns to. A fixed KOTH_SIZE stays a window.
    readonly bool startFullscreen = Environment.GetEnvironmentVariable("KOTH_SIZE") == null &&
                                    Environment.GetEnvironmentVariable("KOTH_HEADLESS") != "1";
    int restoreFrames, maximiseFrames;
    readonly KotH.Client.Settings.SettingsApplier settings;
    WindowMode? windowShown;
    Int2 sizeShown;
    int windowVersion;

    // Real ms of the frame, its update (Update's start to Draw's), its draw and the rest; ticks, collections,
    // KiB allocated, what showed (Shown), camera and view, the end (CLOCK_MONOTONIC), the game thread's CPU ms
    // in update and draw, with KOTH_VKTIMES=1 per Vulkan call its ms and count (game thread, others); last the
    // bytes the game thread allocated in update and draw and those of AllocMeter's parts (Avalonia in update).
    struct GcRow { public int Frame, Index, Generation, Count, Unseen; public float PauseMs, PausePercent; public long PromotedKiB, HeapKiB; }
    struct FrameRow { public float Ms, Update, Draw, UpdateCpu, DrawCpu; public byte Ticks, Gc0, Gc1, Gc2, Shown; public int KiB; public Vector3 Eye; public float Yaw, Pitch; public long End; public VkRow Vk; public long UpdateBytes, DrawBytes, SimBytes, BotBytes, AvaloniaBytes; }
    [System.Runtime.CompilerServices.InlineArray((int)KotH.Client.Rendering.VulkanTimes.Call.Count)] struct VkMs { float first; }
    [System.Runtime.CompilerServices.InlineArray((int)KotH.Client.Rendering.VulkanTimes.Call.Count)] struct VkCount { int first; }
    struct VkRow { public VkMs Game, Other; public VkCount Count; }
    struct TimeSpec { public long Seconds, Nanos; }
#if WINDOWS
    // Windows counts a thread's CPU in cycles only: turned into ns by the rate a 20 ms spin measured.
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern int QueryThreadCycleTime(IntPtr thread, out ulong cycles);
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern IntPtr GetCurrentThread();
    static double cyclesPerNano;
    static long ThreadCpuNanos()
    {
        if (cyclesPerNano == 0)
        {
            QueryThreadCycleTime(GetCurrentThread(), out ulong c0);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            while (System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds < 20) { }
            QueryThreadCycleTime(GetCurrentThread(), out ulong c1);
            cyclesPerNano = (c1 - c0) / System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalNanoseconds;
        }
        return QueryThreadCycleTime(GetCurrentThread(), out ulong c) != 0 ? (long)(c / cyclesPerNano) : 0;
    }
#else
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "clock_gettime")] static extern int ClockGetTime(int clock, out TimeSpec time);
    static long ThreadCpuNanos() => ClockGetTime(3, out TimeSpec t) == 0 ? t.Seconds * 1_000_000_000 + t.Nanos : 0; // CLOCK_THREAD_CPUTIME_ID
#endif
    long updateCpu, drawCpu, updateBytes, drawBytes;
    bool warmStarted;
    enum Shown : byte { Other, Lobby, Round, Covered }

    // Ten minutes at 2000 FPS, allocated once so logging never allocates.
    FrameRow[] frameLog;
    GcRow[] gcLog;
    int frameCount, gcCount;
    long updateStart, lastFrameEnd, lastAllocated;
    int lastTick, lastGc0, lastGc1, lastGc2;
    double roundSeconds;

    public KotHGame()
    {
        // Warnings and errors reach the terminal in Release too; otherwise
        // a script failing in Start leaves nothing but a black window.
        ConsoleLogMode = ConsoleLogMode.Always;
        ConsoleLogLevel = LogMessageType.Warning;

        if (frameLogPath != null)
            (frameLog, gcLog, KotH.Shared.Simulation.AllocMeter.Enabled) = (new FrameRow[600 * 2000], new GcRow[4096], true);
        if (gpuLogPath != null)
        {
            gpuEvents = new();
            Profiler.EnableAll();
            System.Threading.Channels.ChannelReader<ProfilingEvent> channel = Profiler.Subscribe();
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                await foreach (ProfilingEvent e in channel.ReadAllAsync())
                    if (gpuRecording && e.IsGPUEvent())
                        gpuEvents.Enqueue((e.TimeStamp.TotalMilliseconds, e.ElapsedTime.TotalMilliseconds, e.Key.Name));
            });
        }

        // DLSS needs Vulkan extensions Stride does not ask for: hooked before the device exists.
        long hookAt = StartLog.Now;
        if (Environment.GetEnvironmentVariable("KOTH_DLSS") != "0")
            KotH.Client.Rendering.Dlss.Dlss.Prepare();
        StartLog.Took("vulkan instance and device hook", hookAt);

        // A hidden window never has the focus; a networked game must keep
        // its clock with the other window in front.
        MakeWindowVisibleOnRun = !headless;
        if (headless)
        {
            // The hidden window counts as minimised: no 15 fps cap, still drawn.
            DrawWhileMinimized = true;
            MinimizedMinimumUpdateRate.MinimumElapsedTime = TimeSpan.Zero;
        }
        else
        {
            // Loading goes on minimised, at full speed: the bake needs frames (Stride's default draws none).
            minimizedRate = MinimizedMinimumUpdateRate.MinimumElapsedTime;
            DrawWhileMinimized = true;
            MinimizedMinimumUpdateRate.MinimumElapsedTime = TimeSpan.Zero;
        }
        // Every game may become a host: the pause menu leads back to the main menu.
        TreatNotFocusedLikeMinimized = false;
        InactiveSleepTime = TimeSpan.Zero;

        // Wayland's surface has no size of its own (extent 0xFFFFFFFF): Stride's back buffer must not take it.
        GraphicsDeviceManager.PreparingDeviceSettings += (_, e) =>
        {
            if (KotH.Client.Rendering.Wayland.Native)
                e.GraphicsDeviceInformation.PresentationParameters.SkipBackBufferClampToWindow = true;
        };

        // Frame cap and V-Sync from the settings (off by Luca's choice), --fps, KOTH_FPS or KOTH_VSYNC.
        settings = new KotH.Client.Settings.SettingsApplier(this, headless);

        // The sound device of the settings; OpenAL opens it when the audio starts, so a new one needs a restart.
        if (KotH.Client.Settings.ClientSettings.Applied.OutputDevice is { Length: > 0 } device)
            Audio.RequestedAudioDevice = new Stride.Audio.AudioDevice { Name = device };
    }

    KotH.Client.Rendering.StartSplash splash;
    // The studio intro comes first, then the splash (not in tests: KOTH_SHOT_INTRO=1 keeps both); the load screen
    // and the music wait for both.
    KotH.Client.Rendering.StudioIntro intro;
    bool introNext, introHeld;
    readonly bool shotIntro = Environment.GetEnvironmentVariable("KOTH_SHOT_INTRO") == "1";

    protected override void PrepareContext()
    {
        base.PrepareContext();

        // Stride's splash, drawn by StartSplash: with SceneSystem's own the scene loads on worker threads, whose
        // uploads race the first swapchain resize (vkDeviceWaitIdle without the queue lock: about one AOT start in
        // six ended in VK_ERROR_DEVICE_LOST). Tests and headless runs start without it.
        string splashUrl = SceneSystem.SplashScreenUrl;
        SceneSystem.SplashScreenUrl = null;
        if (!headless && shotPath == null || shotIntro)
            splash = KotH.Client.Rendering.StartSplash.Take(SceneSystem, splashUrl);
        introNext = splash != null;

        // After the settings are applied, so the override wins over them.
        string[] size = Environment.GetEnvironmentVariable("KOTH_SIZE")?.Split('x');
        if (size is { Length: 2 } && int.TryParse(size[0], out int width) && int.TryParse(size[1], out int height))
        {
            GraphicsDeviceManager.PreferredBackBufferWidth = width;
            GraphicsDeviceManager.PreferredBackBufferHeight = height;
        }
    }

    /// <summary>Waits for the window manager to show and focus the window (two seconds at most),
    /// then goes fullscreen and captures the mouse. Waiting for the first frame after loading let
    /// the pointer leave for the other screen, and a grab only holds in a window covering the screen.</summary>
    protected override void Initialize()
    {
        long systemsAt = StartLog.Now;
        base.Initialize();
        StartLog.Took("game systems", systemsAt, $"audio {AudioReport()}");
        // Test aid: KOTH_MAPCULL=metres, the edge of MapCulling's clusters (0 draws the map's meshes whole).
        if (Number("KOTH_MAPCULL") is double cell)
            KotH.Client.Rendering.MapCulling.Cell = (float)cell;
        // Stride swallows a device that fails to open; every sound is then a silent no-op (AudioRevive retries).
        if (Audio?.AudioEngine is not { State: not Stride.Audio.AudioEngineState.Invalidated })
            StartLog.Warn($"no audio device opened ({Audio?.RequestedAudioDevice?.Name ?? "default"}): music and sounds are off; trying again every 2 s");
        GraphicsDeviceManager.DeviceCreated += (_, _) =>
        {
            StartLog.Mark("device created");
            KotH.Client.Rendering.PipelineCache.Install(GraphicsDeviceManager.GraphicsDevice);
            KotH.Client.Rendering.SwapchainImages.Install(GraphicsDeviceManager.GraphicsDevice);
            KotH.Client.Rendering.MapCulling.Install(GraphicsDeviceManager.GraphicsDevice);
            // X and Alt+F4 ask first during a running online round (PauseMenu).
            KotH.Client.Menu.WindowCloseGuard.Install();
            if (frameLogPath != null && Environment.GetEnvironmentVariable("KOTH_VKTIMES") == "1")
                KotH.Client.Rendering.VulkanTimes.Install(GraphicsDeviceManager.GraphicsDevice);
        };
        // Stride pauses every sound while the window is in the background; a Play then does nothing.
        Activated += (_, _) =>
        {
            StartLog.Mark("window active, audio resumed");
            if (!headless && !KotH.Client.Menu.MenuTextBox.IsTyping)
                SdlGrab.SDL_StopTextInput();
        };
        Deactivated += (_, _) =>
        {
            StartLog.Mark("window inactive, audio paused");
            ReleaseStuckKeys();
        };
        KotH.Client.Rendering.EffectRecorder.Attach(EffectSystem);
        if (headless)
            return;
        if (Window.NativeWindow?.NativeWindow is not Stride.Graphics.SDL.Window sdl)
            return;
        sdl.FocusLostActions += _ => ReleaseStuckKeys();
        KotH.Client.Settings.DisplayModes.Window = sdl.SdlHandle;
        KotH.Client.Rendering.WindowIcon.Set(sdl.SdlHandle);
        // SDL starts with text input on; on Wayland the input method then reports a held letter as released at
        // once (only W walked). MenuTextBox turns it on while a field is typed in.
        SdlGrab.SDL_StopTextInput();

        // Pumping only moves the window's events into SDL's queue; the game
        // still reads every one of them later. Wayland shows (and focuses) a window only with its first frame.
        StartLog.Mark(KotH.Client.Rendering.Wayland.Native ? "window on Wayland" : "window on X11");
        if (!KotH.Client.Rendering.Wayland.Native)
            PumpUntil("focus wait", () => SdlGrab.SDL_GetKeyboardFocus() == sdl.SdlHandle);

        if (LaunchOptions.Current.Display is { } display)
            MoveToDisplay(sdl.SdlHandle, display);

        if (startFullscreen)
        {
            // The window as the settings say. The size the window manager gave the new window is
            // where F11 returns to. Stride applies a switch only in its loop, after loading; the
            // window goes now, the device follows.
            SdlGrab.SDL_GetWindowSize(sdl.SdlHandle, out windowedSize.X, out windowedSize.Y);
            // Stride's windows keep their size by default: no frame to drag, no maximise button.
            Window.AllowUserResizing = true;
            ApplyWindow();
            if (windowShown != WindowMode.Windowed)
                PumpUntil("fullscreen wait", () => CoversDisplay(sdl.SdlHandle));
            if (LaunchOptions.Current.Display != null)
            {
                SdlGrab.SDL_GetWindowPosition(sdl.SdlHandle, out int fx, out int fy);
                Console.WriteLine($"[monitor] fullscreen at {fx},{fy} on display {SdlGrab.SDL_GetWindowDisplayIndex(sdl.SdlHandle)} (monitor {LaunchOptions.Current.Display} from the left wanted)");
            }
        }

        GoAway(sdl.SdlHandle);

        // The main menu wants the pointer; SimulationDriver grabs it when a game starts.
        if (LaunchOptions.Current.ShowsMenu)
            return;
        // SDL's X11 grab (relative mode too) retries 5 s on a window that is not viewable (minimised,
        // hidden); the round's mouse lock and ConfinePointer catch it once it has the focus.
        if ((SdlGrab.SDL_GetWindowFlags(sdl.SdlHandle) & (SdlGrab.Minimized | SdlGrab.Hidden)) != 0)
            return;
        SdlGrab.SDL_SetRelativeMouseMode(1);
        if (!KotH.Client.Rendering.Wayland.Native)
        {
            SdlGrab.SDL_SetWindowGrab(sdl.SdlHandle, 1);
            confined = true;
        }
    }

    /// <summary>
    /// KOTH_HEADLESS: the frames go into a texture instead of the hidden
    /// window's swapchain, in the formats it would have; shots read it like the back buffer.
    /// </summary>
    void RenderOffscreen()
    {
        GraphicsDeviceManager manager = GraphicsDeviceManager;
        string[] size = (Environment.GetEnvironmentVariable("KOTH_SIZE") ?? "2560x1440").Split('x');
        PixelFormat format = GraphicsDevice.ColorSpace == ColorSpace.Linear
            ? manager.PreferredBackBufferFormat.ToSRgb() : manager.PreferredBackBufferFormat;
        Texture target = Texture.New2D(GraphicsDevice, int.Parse(size[0]), int.Parse(size[1]), format,
                                       TextureFlags.RenderTarget | TextureFlags.ShaderResource);
        GraphicsDevice.Presenter = new RenderTargetGraphicsPresenter(GraphicsDevice, target, manager.PreferredDepthStencilFormat);
        Console.WriteLine($"[headless] {target.Width}x{target.Height} {target.ViewFormat}");
    }

    /// <summary>Puts the window on a monitor counted from the left, 0 the leftmost, before it goes fullscreen
    /// there. SDL's own numbering follows no order. Wayland moves no window: there the position only
    /// names the screen its fullscreen goes to.</summary>
    static void MoveToDisplay(nint window, int fromLeft)
    {
        int count = SdlGrab.SDL_GetNumVideoDisplays();
        var bounds = new System.Collections.Generic.List<SdlGrab.Rect>();
        for (int i = 0; i < count; i++)
            if (SdlGrab.SDL_GetDisplayBounds(i, out SdlGrab.Rect r) == 0)
                bounds.Add(r);
        if (bounds.Count == 0)
            return;
        bounds.Sort((a, b) => a.X.CompareTo(b.X));
        SdlGrab.Rect target = bounds[Math.Clamp(fromLeft, 0, bounds.Count - 1)];
        if (KotH.Client.Rendering.Wayland.Native)
        {
            SdlGrab.SDL_SetWindowPosition(window, target.X + 40, target.Y + 40);
            return;
        }
        // The window manager hands out the new window maximised, and a
        // maximised window does not move.
        SdlGrab.SDL_RestoreWindow(window);
        SdlGrab.SDL_SetWindowPosition(window, target.X + 40, target.Y + 40);
        PumpUntil("monitor move", () =>
        {
            SdlGrab.SDL_GetWindowPosition(window, out int x, out int y);
            return x >= target.X && x < target.X + target.W;
        });
    }

    static void PumpUntil(string what, Func<bool> done)
    {
        long at = StartLog.Now;
        var wait = System.Diagnostics.Stopwatch.StartNew();
        bool met;
        while (!(met = done()) && wait.ElapsedMilliseconds < 2000)
        {
            SdlGrab.SDL_PumpEvents();
            System.Threading.Thread.Sleep(5);
        }
        StartLog.Took(what, at, met ? "met" : "TIMEOUT");
    }

    /// <summary>Whether the window is fullscreen and covers its screen, within 2 % (scaling rounds sizes): in
    /// screen units or in pixels. Off any screen (index −1) there is nothing to wait for.</summary>
    static bool CoversDisplay(nint window)
    {
        int index = SdlGrab.SDL_GetWindowDisplayIndex(window);
        if (index < 0)
            return true;
        if ((SdlGrab.SDL_GetWindowFlags(window) & SdlGrab.Fullscreen) == 0)
            return false;
        SdlGrab.SDL_GetWindowSize(window, out int width, out int height);
        SdlGrab.SDL_Vulkan_GetDrawableSize(window, out int pixelsX, out int pixelsY);
        bool units = SdlGrab.SDL_GetDisplayBounds(index, out SdlGrab.Rect bounds) == 0 && Near(width, bounds.W) && Near(height, bounds.H);
        bool pixels = SdlGrab.SDL_GetDesktopDisplayMode(index, out SdlGrab.DisplayMode mode) == 0 && Near(pixelsX, mode.W) && Near(pixelsY, mode.H);
        return units || pixels;
    }

    static bool Near(int a, int b) => Math.Abs(a - b) * 50 <= b;

    void GoAway(nint window)
    {
        if (startAway == "minimize")
        {
            // X11 minimises in its own time: as a player who had minimised it already.
            SdlGrab.SDL_MinimizeWindow(window);
            PumpUntil("test: minimise", () => (SdlGrab.SDL_GetWindowFlags(window) & SdlGrab.Minimized) != 0);
        }
        else if (startAway == "focus")
        {
            awayWindow = SdlGrab.SDL_CreateWindow("KotH away", 100, 100, 320, 200, 0x4);
            SdlGrab.SDL_RaiseWindow(awayWindow);
            SdlGrab.SDL_SetWindowInputFocus(awayWindow);
        }
        if (startAway != null)
            StartLog.Mark($"test: window away ({startAway})");
    }

    void ComeBack(GameTime time)
    {
        if (startAway == null || !double.IsNaN(awayBack) && awayBack < 0.0 || Window.NativeWindow?.NativeWindow is not Stride.Graphics.SDL.Window sdl)
            return;
        if (double.IsNaN(awayBack) && Services.GetService<LoadScreen>() is { Covers: false })
            awayBack = time.Total.TotalSeconds + 1.0;
        if (double.IsNaN(awayBack) || time.Total.TotalSeconds < awayBack)
            return;
        awayBack = -1.0;
        if (awayWindow != 0)
            SdlGrab.SDL_DestroyWindow(awayWindow);
        SdlGrab.SDL_RestoreWindow(sdl.SdlHandle);
        SdlGrab.SDL_RaiseWindow(sdl.SdlHandle);
        SdlGrab.SDL_SetWindowInputFocus(sdl.SdlHandle);
        StartLog.Mark("test: window back");
    }

    // Stride makes the device after Initialize: NGX may start on it from here.
    protected override void BeginRun()
    {
        StartLog.Mark(splash == null ? "scene loaded" : "intro and splash start");
        base.BeginRun();
        KotH.Client.Rendering.Dlss.Dlss.Offer(GraphicsDevice);
        // Stride records a stage of 6+ meshes on worker threads, each part its own command buffer and render pass:
        // the prepass and every shadow tile split, which cost more GPU and CPU time than it saved. One command
        // list draws the same meshes in the same order (A/B 12.11.2026: FPS +3 %, 1 % low +7 %).
        SetDeferred(GraphicsDevice, false);
    }

    /// <summary>The audio engine's state and device, for the start log.</summary>
    string AudioReport()
        => Audio?.AudioEngine is { } engine ? $"{engine.State}, device {Audio.RequestedAudioDevice?.Name ?? "default"}" : "none";

    bool presented;
    int frames;
    static readonly CompiledCommandList[] NoCommandLists = [];

    protected override void EndDraw(bool present)
    {
        base.EndDraw(present);
        // Stride 4.4.3 frees disposed Vulkan objects only in ExecuteCommandLists, which one list per frame never
        // calls: every disposed texture kept its memory, the third map change ran out of VRAM (device lost). An empty
        // submit now and then frees what the GPU is done with.
        if (++frames % 30 == 0)
            GraphicsDevice.ExecuteCommandLists(0, NoCommandLists);
        if (presented || !present)
            return;
        presented = true;
        StartLog.Mark($"first frame presented, {GraphicsDevice.Presenter?.BackBuffer?.Width}x{GraphicsDevice.Presenter?.BackBuffer?.Height}");
    }

    protected override void EndRun()
    {
        SimulationJob.Drop();
        SimulationJob.Join();
        StartLog.Mark($"exit, {GraphicsDevice?.Presenter?.BackBuffer?.Width}x{GraphicsDevice?.Presenter?.BackBuffer?.Height}");
        KotH.Client.Rendering.PipelineCache.Shutdown();
        KotH.Client.Rendering.Dlss.Dlss.Shutdown();
        base.EndRun();

        if (gpuEvents != null)
        {
            using var gpu = new StreamWriter(gpuLogPath);
            foreach ((double at, double ms, string key) in gpuEvents)
                gpu.WriteLine(FormattableString.Invariant($"{at:F4} {ms:F4} {key}"));
        }
        if (frameLog == null)
            return;
        using var writer = new StreamWriter(frameLogPath);
        writer.WriteLine("# ms update draw ticks gc0 gc1 gc2 kib shown(0 other, 1 lobby, 2 round, 3 covered) x y z yaw pitch end(s) updatecpu drawcpu, then per VulkanTimes.Call game ms, game count, other ms, then bytes allocated in update, draw, simulation, bots, avalonia (in update)");
        for (int i = 0; i < frameCount; i++)
        {
            FrameRow r = frameLog[i];
            writer.Write(FormattableString.Invariant(
                $"{r.Ms:F3} {r.Update:F3} {r.Draw:F3} {r.Ticks} {r.Gc0} {r.Gc1} {r.Gc2} {r.KiB} {r.Shown} {r.Eye.X:F2} {r.Eye.Y:F2} {r.Eye.Z:F2} {r.Yaw:F1} {r.Pitch:F1} {r.End / (double)System.Diagnostics.Stopwatch.Frequency:F6} {r.UpdateCpu:F3} {r.DrawCpu:F3}"));
            for (int c = 0; c < (int)KotH.Client.Rendering.VulkanTimes.Call.Count; c++)
                writer.Write(FormattableString.Invariant($" {r.Vk.Game[c]:F3}"));
            for (int c = 0; c < (int)KotH.Client.Rendering.VulkanTimes.Call.Count; c++)
                writer.Write(FormattableString.Invariant($" {r.Vk.Count[c]}"));
            for (int c = 0; c < (int)KotH.Client.Rendering.VulkanTimes.Call.Count; c++)
                writer.Write(FormattableString.Invariant($" {r.Vk.Other[c]:F3}"));
            writer.WriteLine(FormattableString.Invariant($" {r.UpdateBytes} {r.DrawBytes} {r.SimBytes} {r.BotBytes} {r.AvaloniaBytes}"));
        }
        Console.WriteLine($"[frames] {frameCount} frames to {frameLogPath}");
        using var gcWriter = new StreamWriter(frameLogPath + ".gc");
        gcWriter.WriteLine($"# gc {(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")}" +
                           $"{(GC.GetConfigurationVariables().ContainsKey("SatoriGC") ? " satori" : "")}, " +
                           $"latency {System.Runtime.GCSettings.LatencyMode}, gen0size {Environment.GetEnvironmentVariable("DOTNET_GCgen0size")}");
        gcWriter.WriteLine("# frame index generation collections pause(ms) pause(% of time) promoted(KiB) heap(KiB) unseen(1: CollectUnseen)");
        for (int i = 0; i < gcCount; i++)
        {
            GcRow g = gcLog[i];
            gcWriter.WriteLine(FormattableString.Invariant(
                $"{g.Frame} {g.Index} {g.Generation} {g.Count} {g.PauseMs:F3} {g.PausePercent:F2} {g.PromotedKiB} {g.HeapKiB} {g.Unseen}"));
        }
    }

    // Steam Overlay or Alt+Tab can swallow KeyUp events on SDL/Wayland, leaving keys stuck down.
    void ReleaseStuckKeys()
    {
        if (Input?.Keyboard is not Stride.Input.KeyboardDeviceBase kb || kb.DownKeys.Count == 0)
            return;
        foreach (Keys k in kb.DownKeys.ToArray())
            kb.HandleKeyUp(k);
    }

    protected override void Update(GameTime gameTime)
    {
        updateStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (frameLog != null)
            (updateCpu, updateBytes) = (ThreadCpuNanos(), GC.GetAllocatedBytesForCurrentThread());
        // The last frame's ticks, before anything reads the world.
        SimulationJob.Join();
        if (!warmStarted && GraphicsDevice != null)
        {
            warmStarted = true;
            KotH.Client.Rendering.PipelineWarmup.Start(GraphicsDevice, EffectSystem, KotH.Client.Rendering.PipelineCache.Folder);
        }
        // The intro, then the splash, hold the load screen and the music. Nothing loads under the video (the scene
        // and the menu map load behind the still Stride logo), so it plays smoothly. Esc ends each on its own.
        if (introNext)
        {
            introNext = false;
            try
            {
                intro = KotH.Client.Rendering.StudioIntro.Start(SceneSystem);
                StartLog.Mark(intro != null ? "intro starts" : "no intro: no video");
            }
            catch (Exception e)
            {
                // Without its FFmpeg libraries or with a broken video: the game goes on without the intro.
                StartLog.Warn($"intro fails, left out: {e.Message}");
            }
        }
        if (intro != null)
        {
            if (KeyPresses.Pressed(Input, Keys.Escape))
                intro.Skip();
            intro.Update(gameTime.Elapsed.TotalSeconds, StartLog.Mark);
            if (intro.Done)
                intro = null;
        }
        else if (splash != null)
        {
            if (KeyPresses.Pressed(Input, Keys.Escape))
                splash.Skip(StartLog.Mark);
            splash.Ready = Services.GetService<LoadScreen>() is { IsLoaded: true };
            splash.Update(SceneSystem, StartLog.Mark);
            if (splash.Done)
                splash = null;
        }
        bool holding = splash != null || introNext || intro != null;
        if (holding || introHeld)
        {
            introHeld = holding;
            if (Services.GetService<LoadScreen>() is { } cover)
                cover.Behind = holding;
            if (Find<MusicPlayer>() is { } held)
                held.Held = holding;
        }
        // Steam's callbacks before the scripts, which read lobbies and sessions.
        SteamClient.RunFrame();
        if (!headless)
        {
            KotH.Client.Menu.MenuTextBox.SyncTextInput(Input);
            if (!KotH.Client.Menu.MenuTextBox.IsTyping && SdlGrab.SDL_IsTextInputActive() != 0)
                SdlGrab.SDL_StopTextInput();
        }
        settings.Update();
        KotH.Client.Gamepad.Pad.Update(Input, gameTime.Elapsed.TotalSeconds);
        if (windowVersion != ClientSettings.Version)
        {
            windowVersion = ClientSettings.Version;
            ApplyWindow();
        }
        // Before the scripts run, so the first piece already starts with these.
        if (!musicSet && (musicVolume.HasValue || musicTail.HasValue) && Find<MusicPlayer>() is { } music)
        {
            musicSet = true;
            music.Volume = (float)(musicVolume ?? music.Volume);
            music.TailSeconds = musicTail ?? 0.0;
        }
        if (!sfxSet && Find<SoundEffects>() is { } sounds)
        {
            sfxSet = true;
            sounds.Master = (float)(sfxVolume ?? (musicVolume == 0.0 ? 0.0 : 1.0));
            sounds.Trace = soundLog;
        }

        ComeBack(gameTime);
        KotH.Client.Audio.AudioRevive.Tick(Audio, IsActive);

        // Lifted (loaded and the menu settled): minimised again as Stride has it.
        if (!headless && !minimizedRestored && Services.GetService<LoadScreen>() is { IsLoaded: true, Covers: false })
        {
            minimizedRestored = true;
            DrawWhileMinimized = false;
            MinimizedMinimumUpdateRate.MinimumElapsedTime = minimizedRate;
        }

        // Not in Initialize: with the window hidden the device is not ready there.
        if (headless && GraphicsDevice.Presenter is not RenderTargetGraphicsPresenter)
            RenderOffscreen();

        base.Update(gameTime);

        if (KeyPresses.Pressed(Input, Keys.F11))
            ToggleFullscreen();
        RestoreWindowSize();
        ConfinePointer();
        LogPosition();
        Hide();
        if (shotStill)
            Still();
        if (shotPilot && Cached(ref loggedReader) is { Pilot: null } flown)
            flown.Pilot = PilotInput;
        if (shotPilot && shotSpin != 0.0 && Cached(ref spunCamera) is { } spun)
        {
            double t = gameTime.Total.TotalSeconds;
            spun.ViewTurn = new Vector2((float)(shotSpin * t % 360.0), (float)(25.0 * Math.Sin(0.9 * t)));
        }
        if (frameLog != null)
            NoteWorld();

        if (shotPath == null)
            return;

        // Shots show the detailed readout, unless the settings show one themselves (then as they ask).
        if (Find<PerformanceOverlay>() is { } overlay)
            overlay.Visible = !ClientSettings.Applied.ShowFps;
        double now = TestSeconds(gameTime);
        while (shotApplies.Count > 0 && now >= shotApplies.Peek().At)
        {
            Console.WriteLine($"[settings] {now:F1} s: {shotApplies.Peek().File}");
            ClientSettings.Apply(SettingsFile.Load(shotApplies.Dequeue().File));
        }
        bool turned = shotTurn != null && now >= shotTurn[1];
        bool orbit = turned && shotThird && shotTurn.Length > 2 && now >= shotTurn[1] + 0.2;
        if ((shotYaw.HasValue || shotTurn != null) && Find<PlayerInputReader>() is { } reader)
            reader.Look((float)((shotYaw ?? 0.0) + shotSpin * Math.Max(now, 0.0) + (turned ? shotTurn[0] : 0.0) + (orbit ? shotTurn[2] : 0.0)), (float)shotPitch);
        if (shotFov.HasValue && Find<CameraComponent>() is { } camera)
            camera.VerticalFieldOfView = (float)shotFov.Value;
        if (Find<PlayerInputReader>() is { } player)
        {
            if (shotThird && (shotTurn == null || now >= shotTurn[1] + 0.2))
                player.ThirdPerson = true;
            if (shotThirdDistance > 1.0 && Find<PlayerCamera>() is { } behind)
                behind.Distance = (float)shotThirdDistance;
            // Every own body anew: networked, the round's restart spawns another.
            if (shotMove != null && player != shotMoved)
            {
                string[] parts = shotMove.Split(',');
                player.Hold(new Vector2(float.Parse(parts[0], CultureInfo.InvariantCulture),
                                        float.Parse(parts[1], CultureInfo.InvariantCulture)),
                            parts.Length > 2 && parts[2] == "sprint");
                shotMoved = player;
            }
            if (!shotMoveReleased && shotMoved == player && TestSeconds(gameTime) >= shotMoveUntil)
            {
                player.Hold(Vector2.Zero, false);
                shotMoveReleased = true;
            }
            // Also after the round has put everyone at its start (MountDestiny: at random).
            if (shotAt.HasValue && (player != shotPlacedBody || player.PlacedTick != shotPlaced) && player.Simulation is { CurrentTick: > 0 } &&
                player.Entity.Get<KotH.Shared.Player.PlayerMotor>() is { } motor)
            {
                if (shotFace.HasValue)
                    player.PlaceAt(shotAt.Value, (float)shotFace.Value);
                else
                    motor.Teleport(shotAt.Value);
                shotPlaced = player.PlacedTick;
                shotPlacedBody = player;
            }
            if (shotCrouch.HasValue && TestSeconds(gameTime) >= shotCrouch.Value)
            {
                player.HoldCrouch();
                shotCrouch = null;
            }
            if (shotDash.HasValue && shotDashLift > 0 && !shotDashLifted && TestSeconds(gameTime) >= shotDash.Value - 0.1 &&
                player.Entity.Get<KotH.Shared.Player.PlayerMotor>() is { } lifted)
            {
                lifted.Teleport(lifted.Position + new Vector3(0f, (float)shotDashLift, 0f));
                shotDashLifted = true;
            }
            if (shotDash.HasValue && TestSeconds(gameTime) >= shotDash.Value)
            {
                player.TapCrouch();
                shotDash = null;
            }
            while (shotJumps.Count > 0 && TestSeconds(gameTime) >= shotJumps.Peek())
            {
                player.Jump();
                shotJumps.Dequeue();
            }
            if (shotBlaster.HasValue && TestSeconds(gameTime) >= shotBlaster.Value)
            {
                player.Blaster = true;
                shotBlaster = null;
            }
            while (shotFires.Count > 0 && TestSeconds(gameTime) >= shotFires.Peek())
            {
                player.Swing();
                shotFires.Dequeue();
            }
            if (shotSwing && TestSeconds(gameTime) >= shotSeconds - 1.0)
            {
                player.Swing();
                shotSwing = false;
            }

            // A hit taken just before the shot, as the camera sees one: a new tick.
            if (shotShake && TestSeconds(gameTime) >= shotSeconds - 0.05 &&
                player.Entity.Get<KotH.Shared.Combat.DamagePercent>() is { } hit)
            {
                hit.LastHitTick++;
                shotShake = false;
            }
        }

        // Every figure hit just before the shot, from one side; a frame early
        // enough even while the start still runs at 10 fps.
        if (shotHit.HasValue && TestSeconds(gameTime) >= shotSeconds - shotHitLead &&
            Find<PlayerVisualSystem>() is { } struck)
        {
            struck.HitAll((float)shotHit.Value);
            shotHit = null;
        }

        // Every figure swings its cane at these times, only shown.
        while (shotStrikes.Count > 0 && TestSeconds(gameTime) >= shotStrikes.Peek() &&
               Find<PlayerVisualSystem>() is { } swinging)
        {
            swinging.SwingAll();
            shotStrikes.Dequeue();
        }

        // Shut at the shot: a third of the blink closes the lid.
        if (shotBlink && Find<PlayerVisualSystem>() is { } visuals &&
            TestSeconds(gameTime) >= shotSeconds - visuals.BlinkSeconds * 0.4)
        {
            visuals.BlinkAll();
            shotBlink = false;
        }
    }

    /// <summary>SDL's relative mode only hides the pointer on X11 (XWayland): it never grabs,
    /// so the pointer left the fullscreen window for the other screen. While the game has the
    /// mouse, the window grabs it as well. On Wayland relative mode locks the pointer itself.</summary>
    void ConfinePointer()
    {
        if (KotH.Client.Rendering.Wayland.Native)
            return;
        bool confine = Input.IsMousePositionLocked && Window.Focused;
        if (confine == confined || Window.NativeWindow?.NativeWindow is not Stride.Graphics.SDL.Window sdl)
            return;
        SdlGrab.SDL_SetWindowGrab(sdl.SdlHandle, confine ? 1 : 0);
        confined = confine;
    }

    /// <summary>F11: from fullscreen (borderless or exclusive, as set) to a maximised window and
    /// back; for this session only, the settings stay.</summary>
    void ToggleFullscreen()
    {
        if (GraphicsDeviceManager.IsFullScreen)
            GoWindowed(Int2.Zero);
        else
            GoFullscreen(ClientSettings.Applied.Window == WindowMode.Exclusive, new Int2(ClientSettings.Applied.Width, ClientSettings.Applied.Height));
    }

    /// <summary>The Window and Resolution settings, at the start and after an Apply that changed them.
    /// Borderless keeps the screen's size (Resolution there is the scene's, see DlssRenderer). Not with
    /// KOTH_SIZE or headless, which keep their fixed window.</summary>
    void ApplyWindow()
    {
        if (!startFullscreen)
            return;
        PlayerSettings s = ClientSettings.Applied;
        var size = new Int2(s.Width, s.Height);
        if (s.Window == windowShown && (s.Window == WindowMode.Borderless || size == sizeShown))
            return;
        (windowShown, sizeShown) = (s.Window, size);
        if (s.Window == WindowMode.Windowed)
            GoWindowed(size);
        else
            GoFullscreen(s.Window == WindowMode.Exclusive, size);
    }

    /// <summary>Set on the device manager: Stride 4.4's Window.IsFullscreen handler runs the orientation
    /// update instead. SDL is told too: a switch between borderless and exclusive changes no flag Stride
    /// compares, and before the loop Stride applies nothing. Exclusive switches the screen's mode.</summary>
    void GoFullscreen(bool exclusive, Int2 size)
    {
        GraphicsDeviceManager manager = GraphicsDeviceManager;
        if (!manager.IsFullScreen)
        {
            Rectangle bounds = Window.ClientBounds;
            windowedSize = new Int2(bounds.Width, bounds.Height);
        }
        restoreFrames = maximiseFrames = 0;
        Int2 native = DisplayModes.Native();
        Int2 full = exclusive && size != Int2.Zero ? size : native != Int2.Zero ? native : new Int2(Window.ClientBounds.Width, Window.ClientBounds.Height);
        Window.FullscreenIsBorderlessWindow = !exclusive;
        FollowSizeEvents(!exclusive);
        var sdl = Window.NativeWindow?.NativeWindow as Stride.Graphics.SDL.Window;
        // Exclusive: the mode first (SDL takes it from the window's size otherwise, which the window
        // manager resets while switching), then the device at its size.
        if (exclusive && sdl != null)
        {
            var mode = new SdlGrab.DisplayMode { W = full.X, H = full.Y };
            SdlGrab.SDL_SetWindowDisplayMode(sdl.SdlHandle, ref mode);
            SdlGrab.SDL_SetWindowSize(sdl.SdlHandle, full.X, full.Y);
            SdlGrab.SDL_SetWindowFullscreen(sdl.SdlHandle, SdlGrab.Fullscreen);
        }
        manager.PreferredBackBufferWidth = full.X;
        manager.PreferredBackBufferHeight = full.Y;
        manager.IsFullScreen = true;
        manager.ApplyChanges();
        if (!exclusive && sdl != null)
            SdlGrab.SDL_SetWindowFullscreen(sdl.SdlHandle, SdlGrab.FullscreenDesktop);
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "set_IsDeferred")]
    static extern void SetDeferred(GraphicsDevice device, bool value);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "ClientSizeChanged")]
    static extern ref EventHandler<EventArgs> SizeEvents(GameWindow window);

    EventHandler<EventArgs> managerSizeHandler;

    /// <summary>In exclusive fullscreen the device manager must not follow the window's size: each of its
    /// device changes sets the size again, SDL then sets the screen's mode again and reports a new size,
    /// a swapchain rebuild every frame (8 fps, the pointer kept in the middle). ApplyWindow sizes it there.</summary>
    void FollowSizeEvents(bool follow)
    {
        ref EventHandler<EventArgs> events = ref SizeEvents(Window);
        if (!follow && managerSizeHandler == null && events != null)
            foreach (Delegate d in events.GetInvocationList())
                if (d.Target == GraphicsDeviceManager)
                {
                    managerSizeHandler = (EventHandler<EventArgs>)d;
                    events -= managerSizeHandler;
                }
        if (follow && managerSizeHandler != null)
        {
            events += managerSizeHandler;
            managerSizeHandler = null;
        }
    }

    /// <summary>A window of that size, or maximised for zero (the screen's own size).</summary>
    void GoWindowed(Int2 size)
    {
        GraphicsDeviceManager manager = GraphicsDeviceManager;
        FollowSizeEvents(true);
        bool maximise = size == Int2.Zero;
        if (!maximise)
            windowedSize = size;
        if (manager.IsFullScreen)
        {
            manager.PreferredBackBufferWidth = windowedSize.X;
            manager.PreferredBackBufferHeight = windowedSize.Y;
            manager.IsFullScreen = false;
            manager.ApplyChanges();
            if (Window.NativeWindow?.NativeWindow is Stride.Graphics.SDL.Window sdl)
                SdlGrab.SDL_SetWindowFullscreen(sdl.SdlHandle, 0);
        }
        restoreFrames = maximise ? 0 : 30;
        maximiseFrames = maximise ? 20 : 0;
        if (Window.NativeWindow?.NativeWindow is not Stride.Graphics.SDL.Window window)
            return;
        if (maximise)
            SdlGrab.SDL_MaximizeWindow(window.SdlHandle);
        else
        {
            // The window manager hands the window out maximised; a maximised window keeps its size.
            SdlGrab.SDL_RestoreWindow(window.SdlHandle);
            Window.SetSize(windowedSize);
        }
    }

    /// <summary>Stride asks for the old window size while the window is still fullscreen,
    /// and the window manager then brings back the fullscreen size. Asked again once the
    /// window is back, for half a second at most.</summary>
    void RestoreWindowSize()
    {
        // Likewise a maximised window: maximised again until the window manager says so.
        if (maximiseFrames > 0 && Window.NativeWindow?.NativeWindow is Stride.Graphics.SDL.Window maximised)
        {
            maximiseFrames--;
            if ((SdlGrab.SDL_GetWindowFlags(maximised.SdlHandle) & SdlGrab.Maximized) != 0)
                maximiseFrames = 0;
            else
                SdlGrab.SDL_MaximizeWindow(maximised.SdlHandle);
        }
        if (restoreFrames <= 0)
            return;
        restoreFrames--;

        Rectangle bounds = Window.ClientBounds;
        if (bounds.Width != windowedSize.X || bounds.Height != windowedSize.Y)
        {
            if (Window.NativeWindow?.NativeWindow is Stride.Graphics.SDL.Window sdl)
                SdlGrab.SDL_RestoreWindow(sdl.SdlHandle);
            Window.SetSize(windowedSize);
        }
        else
            restoreFrames = 0;
    }

    static double? Number(string variable) =>
        double.TryParse(Environment.GetEnvironmentVariable(variable), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double value) ? value : null;

    /// <summary>The index-th of the comma-separated numbers in the variable.</summary>
    static double? Number(string variable, int index)
    {
        string[] parts = Environment.GetEnvironmentVariable(variable)?.Split(',');
        return parts != null && index < parts.Length &&
               double.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;
    }

    static Vector3? Point(string variable)
    {
        string[] parts = Environment.GetEnvironmentVariable(variable)?.Split(',');
        if (parts == null || parts.Length != 3)
            return null;
        var v = new float[3];
        for (int i = 0; i < 3; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]))
                return null;
        return new Vector3(v[0], v[1], v[2]);
    }

    protected override void Draw(GameTime gameTime)
    {
        long drawStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (frameLog != null)
            (drawCpu, drawBytes) = (ThreadCpuNanos(), GC.GetAllocatedBytesForCurrentThread());
        base.Draw(gameTime);
        if (intro != null)
            intro.Draw(this);
        else
            splash?.Draw(this, gameTime);
        CollectUnseen();
        if (frameLog != null)
            LogFrame(drawStart);

        if (shotPath != null && shotVideo > 0.0 && shotCrop != null)
            RecordCrop(TestSeconds(gameTime), false);
        else if (shotPath != null && shotVideo > 0.0)
            RecordVideo(TestSeconds(gameTime));
        if (shotPath == null || TestSeconds(gameTime) < shotSeconds)
            return;
        if (shotCrop != null)
            RecordCrop(TestSeconds(gameTime), true);
        video?.Dispose();
        cropTimes?.Dispose();
        SimulationJob.Join(); // the reports below read the world

        // The back buffer's alpha is whatever the last pass left, low in
        // shadows; a viewer blends that with white. Opaque before saving.
        using (Image image = GraphicsDevice.Presenter.BackBuffer.GetDataAsImage(GraphicsContext.CommandList))
        using (FileStream f = File.Create(shotPath))
        {
            PixelBuffer pixels = image.PixelBuffer[0];
            byte[] data = pixels.GetPixels<byte>();
            for (int i = 3; i < data.Length; i += 4)
                data[i] = 255;
            pixels.SetPixels(data);
            image.Save(f, ImageFileType.Png);
        }

        Console.WriteLine($"[shot] {shotPath} after {TestSeconds(gameTime):F1} s, {gameTime.FramePerSecond:F0} fps, " +
                          $"yaw {Find<PlayerInputReader>()?.Yaw:F2}°");
        if (Find<MusicPlayer>() is { } music)
            Console.WriteLine($"[music] {music.Readout}");
        if (Find<PlayerInputReader>()?.Entity.Get<KotH.Shared.Combat.MeleeAttack>() is { } melee)
            Console.WriteLine($"[swing] {melee.SwingCount} swings, {melee.HitCount} hits, " +
                              $"last {melee.LastHitDistance:F3} m");
        if (Find<PlayerInputReader>() is { } look && Find<PlayerCamera>() is { } view)
        {
            Quaternion still = KotH.Shared.Mathematics.UMath.Euler(look.Pitch, look.Yaw);
            float dot = MathF.Min(1f, MathF.Abs(Quaternion.Dot(still, view.Entity.Transform.Rotation)));
            Console.WriteLine(string.Format(HudRenderer.Numbers, "[shake] view tilted {0:F2}° against the aim",
                                            2f * MathF.Acos(dot) * 180f / MathF.PI));
        }
        ReportFont();
        Exit();
    }

    /// <summary>
    /// One frame of KOTH_SHOT_VIDEO, written once for every 1/30 s slot it
    /// covers: a slow frame repeats, so the video keeps the game's time.
    /// </summary>
    // The test helpers count from the moment the load screen is gone, as a
    // player's time starts then; -1 while it still covers the screen. With
    // KOTH_SHOT_LOAD=1 it stays, and they count from the first frame.
    double coverLifted = double.NaN;
    readonly bool shotLoad = Environment.GetEnvironmentVariable("KOTH_SHOT_LOAD") == "1";

    double TestSeconds(GameTime time)
    {
        if (double.IsNaN(coverLifted) && (shotLoad || Services.GetService<LoadScreen>() is not { Covers: true }))
            coverLifted = time.Total.TotalSeconds;
        return double.IsNaN(coverLifted) ? -1.0 : time.Total.TotalSeconds - coverLifted;
    }

    void RecordCrop(double now, bool last)
    {
        CommandList list = GraphicsContext.CommandList;
        if (cropRing == null)
        {
            Texture back = GraphicsDevice.Presenter.BackBuffer;
            cropRing = new Texture[8];
            for (int i = 0; i < cropRing.Length; i++)
                cropRing[i] = Texture.New2D(GraphicsDevice, shotCrop[2], shotCrop[3], back.Format, TextureFlags.None, 1, GraphicsResourceUsage.Staging);
            cropData = new byte[shotCrop[2] * shotCrop[3] * 4];
            video = File.Create(shotPath + ".rgba");
            cropTimes = new StreamWriter(shotPath + ".times");
            Console.WriteLine($"[video] {shotPath}.rgba {shotCrop[2]}x{shotCrop[3]} {back.Format} every frame");
        }
        // Done copies first, oldest on; a full ring waits for its oldest.
        while (cropPending.Count > 0)
        {
            (int slot, double time) = cropPending.Peek();
            bool wait = last || cropPending.Count == cropRing.Length;
            if (!cropRing[slot].GetData(list, cropRing[slot], cropData.AsSpan(), 0, 0, !wait))
                break;
            cropPending.Dequeue();
            video.Write(cropData);
            cropTimes.WriteLine(time.ToString("F5", CultureInfo.InvariantCulture));
        }
        if (last || now < shotSeconds - shotVideo)
            return;
        int free = cropNext++ % cropRing.Length;
        var region = new ResourceRegion(shotCrop[0], shotCrop[1], 0, shotCrop[0] + shotCrop[2], shotCrop[1] + shotCrop[3], 1);
        list.CopyRegion(GraphicsDevice.Presenter.BackBuffer, 0, region, cropRing[free], 0);
        cropPending.Enqueue((free, now));
    }

    void RecordVideo(double now)
    {
        if (double.IsNaN(videoAt))
            videoAt = shotSeconds - shotVideo;
        int slots = 0;
        for (; videoAt <= now; videoAt += 1.0 / 30.0)
            slots++;
        if (slots == 0)
            return;
        using Image image = GraphicsDevice.Presenter.BackBuffer.GetDataAsImage(GraphicsContext.CommandList);
        byte[] data = image.PixelBuffer[0].GetPixels<byte>();
        if (video == null)
        {
            video = File.Create(shotPath + ".rgba");
            Console.WriteLine($"[video] {shotPath}.rgba {image.Description.Width}x{image.Description.Height} {image.Description.Format} 30 fps");
        }
        for (int i = 0; i < slots; i++)
            video.Write(data);
    }

    /// <summary>MeleeProbe's font check, moved here because measuring needs the loaded
    /// font and so a graphics device: a font without glyphs draws nothing while every
    /// other check stays green.</summary>
    void ReportFont()
    {
        DamageLabel label = Find<DamageLabel>();
        if (label == null)
        {
            Console.WriteLine("[font] no DamageLabel in the scene");
            return;
        }

        Vector2 size = label.Measure("1000.0 %");
        Console.WriteLine(string.Format(HudRenderer.Numbers,
            "[font] {0}, \"1000.0 %\" measures {1:F3} x {2:F3} m (must be above zero), " +
            "font size {3:F2} m, current text \"{4}\", label at y {5:F3}",
            label.Font?.FontType, size.X, size.Y, label.FontSize, label.Text, label.Entity.Transform.Position.Y));

        foreach (Entity e in SceneSystem.SceneInstance.RootScene.Entities)
            if (e.Get<DamageLabel>() is { } l)
                Console.WriteLine(string.Format(HudRenderer.Numbers, "[label] {0}: \"{1}\" at {2:F1} {3:F1} {4:F1}, UI {5}, world y {6:F1}, width {7:F0}",
                    e.Name, l.Text, e.Transform.Position.X, e.Transform.Position.Y, e.Transform.Position.Z,
                    e.Get<Stride.Engine.UIComponent>() is { } ui ? (ui.Enabled ? "on" : "off") : "missing",
                    e.Transform.WorldMatrix.TranslationVector.Y,
                    e.Get<Stride.Engine.UIComponent>()?.Page?.RootElement?.ActualWidth ?? -1f));
    }

    /// <summary>KOTH_POSLOG: one line per new tick of the own body, a marker on F8.</summary>
    void LogPosition()
    {
        if (posLogPath == null || Find<PlayerCamera>()?.Motor is not { } motor
            || Find<HillBoard>()?.Simulation is not { } simulation)
            return;
        if (posLog == null)
        {
            posLog = new StreamWriter(posLogPath, append: true) { AutoFlush = true };
            posLog.WriteLine("# tick x y z vx vy vz grounded (Stride metres)");
        }
        Vector3 p = motor.Position, v = motor.Velocity;
        if (KeyPresses.Pressed(Input, Keys.F8))
        {
            posLog.WriteLine(FormattableString.Invariant($"# mark {simulation.CurrentTick} {p.X:F3} {p.Y:F3} {p.Z:F3}"));
            Console.WriteLine(FormattableString.Invariant($"[poslog] mark at {p.X:F2}, {p.Y:F2}, {p.Z:F2}"));
        }
        if (simulation.CurrentTick == posTick)
            return;
        posTick = simulation.CurrentTick;
        posLog.WriteLine(FormattableString.Invariant(
            $"{posTick} {p.X:F3} {p.Y:F3} {p.Z:F3} {v.X:F2} {v.Y:F2} {v.Z:F2} {(motor.IsGrounded ? 1 : 0)}"));
    }

    // The world as the frame's Update left it; while it draws, the simulation thread ticks on (SimulationJob).
    int notedTick;
    Shown notedShown;
    float notedYaw, notedPitch;

    void NoteWorld()
    {
        NetClient net = Services.GetService<NetClient>();
        KotH.Shared.Simulation.SimulationSystem sim = net?.Session.Simulation
            ?? Services.GetService<KotH.Shared.Simulation.SimulationSystem>();
        notedTick = sim?.CurrentTick ?? 0;
        KotH.Shared.Match.MatchStage stage = net?.Stage ?? KotH.Shared.Match.MatchStage.Single;
        notedShown = Services.GetService<LoadScreen>() is { Covers: true } ? Shown.Covered
            : stage == KotH.Shared.Match.MatchStage.Lobby ? Shown.Lobby
            : sim?.Match?.State.Phase == KotH.Shared.Match.MatchPhase.Running ? Shown.Round : Shown.Other;
        notedYaw = (Cached(ref loggedReader)?.Yaw ?? 0f) + (spunCamera?.ViewTurn.X ?? 0f);
        notedPitch = (loggedReader?.Pitch ?? 0f) + (spunCamera?.ViewTurn.Y ?? 0f);
    }

    // A gen0 collection (a few ms) where no one sees the hitch: the view jumped (respawn, teleport, a new
    // round or map) or the load screen came up. Each resets the gen0 budget, so the next one mid-round
    // comes that much later; below 16 MB of new garbage it would not push it far enough to pay.
    Vector3 quietEye;
    bool quietCovered, quietSeen;
    int quietGc0;
    long quietSince;
    bool quietNow; // collected this frame (for the frame log)

    void CollectUnseen()
    {
        quietNow = false;
        if (SceneSystem.GraphicsCompositor?.Cameras is not { Count: > 0 } slots || slots[0].Camera is not { } camera)
            return;
        Vector3 eye = camera.Entity.Transform.WorldMatrix.TranslationVector;
        bool covered = Services.GetService<LoadScreen>() is { Covers: true };
        bool cut = quietSeen && (Vector3.DistanceSquared(eye, quietEye) > 4f || covered && !quietCovered);
        (quietEye, quietCovered, quietSeen) = (eye, covered, true);
        int gc0 = GC.CollectionCount(0);
        if (gc0 != quietGc0)
            (quietGc0, quietSince) = (gc0, GC.GetTotalAllocatedBytes());
        if (!cut || GC.GetTotalAllocatedBytes() - quietSince < 16L << 20)
            return;
        GC.Collect(0, GCCollectionMode.Forced, blocking: true);
        (quietGc0, quietSince, quietNow) = (GC.CollectionCount(0), GC.GetTotalAllocatedBytes(), true);
    }

    void LogFrame(long drawStart)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        static float Ms(long from, long to) => (float)((to - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        int tick = notedTick;
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
        // Precise: the rough sum counts a thread's whole fresh allocation block (~128 KiB) at once.
        long allocated = GC.GetTotalAllocatedBytes(precise: true);
        Shown shown = notedShown;
        gpuRecording = shown == Shown.Round;
        VkRow vk = default;
        KotH.Client.Rendering.VulkanTimes.Take(vk.Game, vk.Count, vk.Other);
        long drawn = GC.GetAllocatedBytesForCurrentThread(), cpu = ThreadCpuNanos();
        static long Taken(KotH.Shared.Simulation.AllocMeter.Part part) => KotH.Shared.Simulation.AllocMeter.Take(part);
        // The last collection of a frame that had any (GetGCMemoryInfo allocates, but only then).
        if (gc0 != lastGc0 && lastFrameEnd != 0 && gcCount < gcLog.Length)
        {
            GCMemoryInfo info = GC.GetGCMemoryInfo(GCKind.Any);
            gcLog[gcCount++] = new GcRow
            {
                Frame = frameCount, Index = (int)info.Index, Generation = info.Generation, Count = gc0 - lastGc0,
                PauseMs = (float)info.PauseDurations[0].TotalMilliseconds, PausePercent = (float)info.PauseTimePercentage,
                PromotedKiB = info.PromotedBytes >> 10, HeapKiB = info.HeapSizeBytes >> 10, Unseen = quietNow ? 1 : 0,
            };
        }
        if (lastFrameEnd != 0 && frameCount < frameLog.Length)
        {
            frameLog[frameCount++] = new FrameRow
            {
                Ms = Ms(lastFrameEnd, now), Update = Ms(updateStart, drawStart), Draw = Ms(drawStart, now),
                Ticks = (byte)Math.Clamp(tick - lastTick, 0, 255), Gc0 = (byte)Math.Min(gc0 - lastGc0, 255),
                Gc1 = (byte)Math.Min(gc1 - lastGc1, 255), Gc2 = (byte)Math.Min(gc2 - lastGc2, 255),
                KiB = (int)Math.Min((allocated - lastAllocated) >> 10, int.MaxValue), Shown = (byte)shown,
                Eye = Cached(ref loggedCamera)?.Entity.Transform.WorldMatrix.TranslationVector ?? default,
                Yaw = notedYaw, Pitch = notedPitch, End = now, Vk = vk,
                UpdateCpu = (drawCpu - updateCpu) / 1e6f, DrawCpu = (cpu - drawCpu) / 1e6f,
                UpdateBytes = drawBytes - updateBytes, DrawBytes = drawn - drawBytes,
                SimBytes = Taken(KotH.Shared.Simulation.AllocMeter.Part.Simulation),
                BotBytes = Taken(KotH.Shared.Simulation.AllocMeter.Part.Bots),
                AvaloniaBytes = Taken(KotH.Shared.Simulation.AllocMeter.Part.Avalonia),
            };
            if (shown == Shown.Round && (roundSeconds += frameLog[frameCount - 1].Ms / 1000.0) >= frameLogSeconds)
                Exit();
        }
        (lastFrameEnd, lastTick, lastGc0, lastGc1, lastGc2, lastAllocated) = (now, tick, gc0, gc1, gc2, allocated);
    }

    // The input the host's director thinks for the own figure, once its state 8 ticks back is final; the
    // figure joins the director again after each restart (a new one, the figure a new NetId).
    // From the round's tick 40 on, so the start's catch-up ticks never meet the pilot, wherever the ticks run.
    const int PilotFrom = 40;

    KotH.Shared.Player.MoveInput? PilotInput()
    {
        if (Services.GetService<NetClient>() is not { Host.Bots: KotH.Shared.Bots.BotDirector bots, Session: var s }
            || s.LocalNetId == 0 || s.Simulation.CurrentTick < PilotFrom)
            return null;
        if (!bots.IsBot(s.LocalNetId))
            bots.Add(s.LocalNetId);
        return bots.TryInput(s.LocalNetId, s.Simulation.CurrentTick + KotH.Shared.Net.PeerSession.InputDelay,
                             out KotH.Shared.Player.MoveInput input) ? input : null;
    }

    // KOTH_SHOT_STILL: the atmosphere off from its first frame on, so two shots of a still view (no grass, no
    // water, no arms) match pixel for pixel; drifting clouds and their shadow made every shot differ.
    void Still()
    {
        foreach (Entity e in SceneSystem.SceneInstance?.RootScene?.Entities ?? [])
            Off(e);
        Stride.Rendering.RenderContext.GetShared(Services).Tags.Remove(KotH.Client.Rendering.Atmosphere.Key);
        static void Off(Entity e)
        {
            if (e.Get<KotH.Client.Rendering.Atmosphere>() is { } air)
                e.Remove(air);
            foreach (Entity child in e.GetChildren())
                Off(child);
        }
    }

    // Test aid: KOTH_HIDE=Name[,Name] disables every model under entities of that name (Name* its start) or
    // component type; groupN takes render group N out of the game's view (grass 5, shells 6).
    readonly string[] hide = Environment.GetEnvironmentVariable("KOTH_HIDE")?.Split(',');
    void Hide()
    {
        if (hide == null || SceneSystem.SceneInstance?.RootScene is not { } scene)
            return;
        if (KotH.Client.Rendering.SceneThrottle.FindView(SceneSystem.GraphicsCompositor?.Game) is { } view)
            foreach (string h in hide)
                if (h.StartsWith("group") && int.TryParse(h[5..], out int g))
                    view.RenderMask &= ~(Stride.Rendering.RenderGroupMask)(1u << g);
        foreach (Entity e in scene.Entities)
            Look(e, false);
        void Look(Entity e, bool off)
        {
            off |= hide.Any(h => h == e.Name || h.EndsWith('*') && e.Name.StartsWith(h[..^1]))
                   || e.Components.Any(c => hide.Contains(c.GetType().Name));
            if (off)
                foreach (ModelComponent m in e.GetAll<ModelComponent>())
                    m.Enabled = false;
            foreach (Entity child in e.GetChildren())
                Look(child, off);
        }
    }

    // Per-frame test aids look up once and again only after the component left the scene
    // (a search over the root entities each frame cost a tenth of the main thread).
    CameraComponent loggedCamera;
    PlayerInputReader loggedReader;
    PlayerCamera spunCamera;
    T Cached<T>(ref T slot) where T : EntityComponent
        => slot?.Entity?.Scene != null ? slot : slot = Find<T>();

    T Find<T>() where T : EntityComponent
    {
        Scene scene = SceneSystem.SceneInstance?.RootScene;
        if (scene == null)
            return null;
        foreach (Entity e in scene.Entities)
            if (e.Get<T>() is { } found)
                return found;
        return null;
    }
}

#if !WINDOWS
/// <summary>A round allocates a little every frame and each gen0 collection costs a few milliseconds; with
/// a 96 MB budget one comes every ~15 s instead of ~3 s. NativeAOT reads the budget only from the
/// environment, so a start without it sets it and runs itself again (execv, same arguments and environment).</summary>
static class Gen0Budget
{
    const string Name = "DOTNET_GCgen0size";

    [DllImport("libc", EntryPoint = "setenv")]
    static extern int SetEnv(string name, string value, int overwrite);

    [DllImport("libc", EntryPoint = "execv", SetLastError = true)]
    static extern int Execv(IntPtr path, IntPtr[] argv);

    public static void Ensure(string[] args)
    {
        if (Environment.GetEnvironmentVariable(Name) != null || Environment.ProcessPath is not { } self)
            return;
        SetEnv(Name, "0x6000000", 1);
        var argv = new IntPtr[args.Length + 2];
        argv[0] = Marshal.StringToCoTaskMemUTF8(self);
        for (int i = 0; i < args.Length; i++)
            argv[i + 1] = Marshal.StringToCoTaskMemUTF8(args[i]);
        Execv(argv[0], argv);
        // Only back here if execv failed: on with the default budget.
        Console.Error.WriteLine($"execv failed ({Marshal.GetLastPInvokeError()}), default gen0 budget.");
    }
}

/// <summary>The .NET 11 apphost and NativeAOT binaries no longer pull in libstdc++, but
/// Stride's libstrideaudio.so expects its symbols in the global scope. Loading it
/// RTLD_GLOBAL before the engine starts restores that.</summary>
static class StdCxxPreload
{
    const int RtldNow = 0x002;
    const int RtldGlobal = 0x100;

    [DllImport("libc", EntryPoint = "dlopen")]
    static extern IntPtr DlOpen(string file, int mode);

    public static void Run()
    {
        if (DlOpen("libstdc++.so.6", RtldNow | RtldGlobal) == IntPtr.Zero)
            Console.Error.WriteLine("libstdc++.so.6 could not be loaded, audio is off.");
    }
}
#endif

static class SdlGrab
{
#if WINDOWS
    const string Lib = "SDL2";
#else
    const string Lib = "libSDL2-2.0.so";
#endif

    [DllImport(Lib)] public static extern void SDL_SetWindowGrab(nint window, int grabbed);
    [DllImport(Lib)] public static extern int SDL_SetRelativeMouseMode(int enabled);
    [DllImport(Lib)] public static extern nint SDL_GetKeyboardFocus();
    [DllImport(Lib)] public static extern void SDL_PumpEvents();
    [DllImport(Lib)] public static extern void SDL_StopTextInput();
    [DllImport(Lib)] public static extern int SDL_IsTextInputActive();
    [DllImport(Lib)] public static extern int SDL_SetWindowFullscreen(nint window, uint flags);

    /// <summary>SDL_WINDOW_FULLSCREEN_DESKTOP: borderless at the desktop's size; SDL_WINDOW_FULLSCREEN: the screen's mode switched.</summary>
    public const uint FullscreenDesktop = 0x1001, Fullscreen = 0x1, Hidden = 0x8, Minimized = 0x40, Maximized = 0x80;
    [DllImport(Lib)] public static extern void SDL_SetWindowSize(nint window, int w, int h);
    [DllImport(Lib)] public static extern void SDL_MaximizeWindow(nint window);
    [DllImport(Lib)] public static extern int SDL_SetWindowDisplayMode(nint window, ref DisplayMode mode);

    /// <summary>SDL_DisplayMode; format and refresh rate 0 let SDL pick the closest the screen has.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DisplayMode { public uint Format; public int W, H, RefreshRate; public nint DriverData; }
    [DllImport(Lib)] public static extern void SDL_GetWindowSize(nint window, out int w, out int h);
    [DllImport(Lib)] public static extern uint SDL_GetWindowFlags(nint window);
    [DllImport(Lib)] public static extern void SDL_Vulkan_GetDrawableSize(nint window, out int w, out int h);
    [DllImport(Lib)] public static extern int SDL_GetDesktopDisplayMode(int displayIndex, out DisplayMode mode);
    [DllImport(Lib)] public static extern int SDL_GetWindowDisplayIndex(nint window);
    [DllImport(Lib)] public static extern int SDL_GetDisplayBounds(int displayIndex, out Rect rect);
    [DllImport(Lib)] public static extern int SDL_GetNumVideoDisplays();
    [DllImport(Lib)] public static extern void SDL_RestoreWindow(nint window);
    [DllImport(Lib)] public static extern void SDL_MinimizeWindow(nint window);
    [DllImport(Lib)] public static extern void SDL_RaiseWindow(nint window);
    [DllImport(Lib)] public static extern int SDL_SetWindowInputFocus(nint window);
    [DllImport(Lib)] public static extern void SDL_DestroyWindow(nint window);
    [DllImport(Lib)] public static extern nint SDL_CreateWindow(string title, int x, int y, int w, int h, uint flags);
    [DllImport(Lib)] public static extern void SDL_SetWindowPosition(nint window, int x, int y);
    [DllImport(Lib)] public static extern void SDL_GetWindowPosition(nint window, out int x, out int y);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int X, Y, W, H; }
}
