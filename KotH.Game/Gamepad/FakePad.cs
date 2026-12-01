using System;
using System.Globalization;
using Silk.NET.SDL;

namespace KotH.Client.Gamepad
{
    /// <summary>Test aid KOTH_FAKEPAD="STEP …": an SDL virtual gamepad ("Virtual Joystick") inside the game, played on
    /// the game thread from the first frame (Windows has no uinput; .work/tools/fakepad.cs is the Linux one). Steps:
    /// sleep:S, press:BTN[:S] (held S, default 0.08), down:BTN, up:BTN, axis:NAME:V (lx ly rx ry -1..1, up = -1;
    /// lt rt 0..1). Buttons a b x y back guide start l3 r3 lb rb up down left right.</summary>
    internal static unsafe class FakePad
    {
        static readonly string[] Steps = Environment.GetEnvironmentVariable("KOTH_FAKEPAD")?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        static readonly string[] Buttons = { "a", "b", "x", "y", "back", "guide", "start", "l3", "r3", "lb", "rb", "up", "down", "left", "right" };
        static readonly string[] Axes = { "lx", "ly", "rx", "ry", "lt", "rt" };

        static Joystick* stick;
        static int next, held = -1;
        static double clock, wait;

        /// <summary>Once a frame before the pad is read (Pad.Update).</summary>
        public static void Step(Sdl sdl, double seconds)
        {
            if (Steps == null || sdl == null || next > Steps.Length)
                return;
            if (stick == null)
            {
                sdl.InitSubSystem(Sdl.InitGamecontroller);
                int index = sdl.JoystickAttachVirtual(JoystickType.Gamecontroller, Axes.Length, Buttons.Length, 0);
                stick = index >= 0 ? sdl.JoystickOpen(index) : null;
                if (stick == null)
                {
                    Console.WriteLine("[fakepad] not attached: " + sdl.GetErrorS());
                    next = Steps.Length + 1;
                    return;
                }
                // The triggers map the axis' whole range to 0..1: released is its bottom.
                sdl.JoystickSetVirtualAxis(stick, 4, short.MinValue);
                sdl.JoystickSetVirtualAxis(stick, 5, short.MinValue);
                Console.WriteLine($"[fakepad] attached as joystick {index}");
            }
            clock += seconds;
            wait -= seconds;
            while (wait <= 0.0 && next <= Steps.Length)
            {
                if (held >= 0)
                {
                    sdl.JoystickSetVirtualButton(stick, held, 0);
                    held = -1;
                    continue;
                }
                if (next == Steps.Length)
                {
                    next++;
                    Console.WriteLine($"[fakepad] {clock:F2} s: done");
                    return;
                }
                string[] part = Steps[next++].Split(':');
                Console.WriteLine($"[fakepad] {clock:F2} s: {string.Join(':', part)}");
                switch (part[0])
                {
                    case "sleep":
                        wait += Number(part[1]);
                        break;
                    case "press":
                        held = Array.IndexOf(Buttons, part[1]);
                        sdl.JoystickSetVirtualButton(stick, held, 1);
                        wait += part.Length > 2 ? Number(part[2]) : 0.08;
                        break;
                    case "down" or "up":
                        sdl.JoystickSetVirtualButton(stick, Array.IndexOf(Buttons, part[1]), (byte)(part[0] == "down" ? 1 : 0));
                        break;
                    case "axis":
                        int axis = Array.IndexOf(Axes, part[1]);
                        double v = Number(part[2]);
                        sdl.JoystickSetVirtualAxis(stick, axis, (short)Math.Clamp(axis >= 4 ? v * 65535.0 - 32768.0 : v * 32767.0, short.MinValue, short.MaxValue));
                        break;
                }
            }
        }

        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
    }
}
