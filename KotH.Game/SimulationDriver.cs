using System;
using KotH.Client.Hud;
using KotH.Client.Net;
using KotH.Client.Player;
using KotH.Shared.Bots;
using KotH.Shared.Simulation;
using Stride.Core;
using Stride.Engine;
using Stride.Games;

namespace KotH.Client
{
    /// <summary>Runs the simulation at 40 Hz from the frame rate like Unity's FixedUpdate (an
    /// accumulator, at most a third of a second per frame); input first, so a press reaches the
    /// next tick. Runs before every other script; networked, the session steps the world. The
    /// ticks themselves run on the simulation thread while the frame draws (SimulationJob).</summary>
    [DataContract("KotH.SimulationDriver")]
    public sealed class SimulationDriver : SyncScript
    {
        readonly TickClock clock = new TickClock();

        /// <summary>The local player's input, set by GameRoot.</summary>
        [DataMemberIgnore] public PlayerInputReader LocalInput { get; set; }

        /// <summary>Whether the mouse drives the view.</summary>
        [DataMemberIgnore] public bool Captured { get; private set; }

        /// <summary>
        /// The main menu is open: the mouse is free and belongs to it and
        /// nothing ticks. Closing it grabs the mouse.
        /// </summary>
        [DataMemberIgnore]
        public bool InMenu
        {
            get => inMenu;
            set
            {
                inMenu = value;
                SetCaptured(!value && !paused);
            }
        }

        /// <summary>The pause menu is open: the mouse belongs to it, the own figure holds
        /// no key, the game runs on. Closing it grabs the mouse; that frame neither looks
        /// nor swings.</summary>
        [DataMemberIgnore]
        public bool Paused
        {
            get => paused;
            set
            {
                paused = value;
                SetCaptured(!value && !inMenu);
                settling = !value;
            }
        }

        /// <summary>The chat is open: the own figure holds no key; the mouse stays grabbed. Closing it
        /// lets that frame neither look nor swing, as after the pause menu.</summary>
        [DataMemberIgnore]
        public bool Typing
        {
            get => typing;
            set
            {
                if (typing && !value)
                    settling = true;
                typing = value;
            }
        }

        bool inMenu, paused, settling, typing;

        public SimulationDriver()
        {
            Priority = -1000;
        }

        public override void Start()
        {
            SetCaptured(!LaunchOptions.Current.ShowsMenu);
        }

        bool unculled;

        // Culling off for every view while the load screen warms (LoadScreen.Warming), on again after.
        void Unculled(bool on)
        {
            if (on == unculled || SceneSystem.SceneInstance is not { } scene)
                return;
            unculled = on;
            for (int i = 0; i < scene.VisibilityGroups.Count; i++)
                DisableCulling(scene.VisibilityGroups[i]) = on;
        }

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "DisableCulling")]
        static extern ref bool DisableCulling(Stride.Rendering.VisibilityGroup group);   // internal in Stride

        public override void Update()
        {
            SimulationSystem system = Services.GetService<SimulationSystem>();
            if (system == null)
                return;

            bool focused = Game.Window.Focused;
            if (focused && !wasFocused)
                settling = true;
            wasFocused = focused;
            if (paused || inMenu || typing)
                LocalInput?.Rest();
            else if (!focused)
                LocalInput?.Rest(testKeys: true);
            else
                LocalInput?.Collect(Input, Captured && !settling, (float)Game.UpdateTime.Elapsed.TotalSeconds);
            settling = false;

            // Alone, the round starts once the load screen is gone; networked
            // the session starts then (GameRoot), and until then nothing ticks.
            LoadScreen cover = Services.GetService<LoadScreen>();
            cover?.Update(Game.UpdateTime.Elapsed.TotalSeconds, Game.UpdateTime.FrameCount, Game.GraphicsContext.CommandList);
            Unculled(cover?.Warming ?? false);

            // The ticks run while this frame draws (SimulationJob), up to where the clock will be at the
            // next Update: one frame ahead by the smoothed frame time, at most a tick.
            double elapsed = Game.UpdateTime.Elapsed.TotalSeconds;
            frameSeconds += (Math.Min(elapsed, TickClock.TickSeconds) - frameSeconds) * 0.1;
            if (Services.GetService<NetClient>() is { } net)
            {
                net.Update();
                TickInterpolation.Alpha = net.Alpha;
                if (!net.Restarting)
                {
                    this.net = net;
                    SimulationJob.Schedule(netStep ??= () => this.net.Step(frameSeconds * 1000.0));
                }
            }
            else
            {
                this.net = null;
                if (!LaunchOptions.Current.Networked && !inMenu && cover is not { Covers: true })
                {
                    // Due counts the clock's ticks, stepped those run; a tick run ahead shows from the next frame.
                    due += clock.Advance(elapsed);
                    TickInterpolation.Alpha = Math.Clamp(clock.Alpha + (due - stepped), 0f, 1f);
                    this.system = system;
                    target = due + (clock.SinceTick + frameSeconds >= TickClock.TickSeconds ? 1 : 0);
                    if (target > stepped)
                        SimulationJob.Schedule(offlineStep ??= StepOffline);
                }
            }

            // After the last frame's ticks: the states they made final go to the bots.
            Services.GetService<BotDirector>()?.Pump(BotBudget);
        }

        // Milliseconds a frame may spend on the bots without their own thread.
        const double BotBudget = 0.25;

        double frameSeconds;
        long due, stepped, target;
        bool wasFocused = true;
        NetClient net;
        SimulationSystem system;
        Action netStep, offlineStep;

        void StepOffline()
        {
            for (; stepped < target; stepped++)
                system.Tick();
        }

        void SetCaptured(bool captured)
        {
            Captured = captured;
            if (captured)
                Input.LockMousePosition(true);
            else
                Input.UnlockMousePosition();
            Game.IsMouseVisible = !captured;
            Gamepad.Pad.IgnoreMouseBriefly();
        }
    }

    /// <summary>How far the current frame sits between the last two simulation ticks.
    /// Presentation only: it smooths the 40 Hz tick for the eye and never feeds back into
    /// the simulation.</summary>
    public static class TickInterpolation
    {
        public static float Alpha { get; internal set; }
    }
}
