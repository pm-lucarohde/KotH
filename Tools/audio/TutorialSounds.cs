#!/usr/bin/env -S dotnet run
// The tutorial's short sounds, synthesised (Luca may swap any file): a mouse click, the speech bubble's
// pop, a target's bell, a gate's chime, the countdown's tick and the finish fanfare.
// 48 kHz 16 bit mono, peaks at -3 dB, seeded -> KotH.Game/Resources/Tutorial/NAME.wav. Key1-6 there are
// recordings instead: CC0 keypresses (OpenGameArt "Keyboard Soundpack #1", unicaegames), trimmed and levelled.
//   dotnet run Tools/audio/TutorialSounds.cs
using System;
using System.IO;
using System.Runtime.CompilerServices;

const int Rate = 48000;
const float Tau = MathF.PI * 2f;
float phase = 0f;
string target = Path.GetFullPath(Path.Combine(Here(), "../../KotH.Game/Resources/Tutorial"));
Directory.CreateDirectory(target);
var random = new Random(7);

// The mouse: two micro clicks 6 ms apart.
Write("Click", 0.05f, (t, i) => Snap(t, 4300f) + 0.6f * Snap(t - 0.006f, 3900f));

// The bubble: a soft rising blip with its octave.
Write("Pop", 0.16f, (t, i) =>
{
    float f = 420f + 520f * MathF.Min(1f, t / 0.06f);
    float env = MathF.Min(1f, t / 0.004f) * MathF.Exp(-t / 0.045f);
    phase += Tau * f / Rate;
    return env * (MathF.Sin(phase) * 0.8f + MathF.Sin(2f * phase) * 0.2f);
});

// A target hit: a small bell, inharmonic partials.
Write("Ding", 0.9f, (t, i) =>
    Bell(t, 1320f, 0.35f, 1f) + Bell(t, 1320f * 2.76f, 0.16f, 0.45f) + Bell(t, 1320f * 5.4f, 0.07f, 0.25f));

// A gate opens or a station is done: two notes up (C6, G6).
Write("Gate", 0.9f, (t, i) => Bell(t, 1046.5f, 0.3f, 0.8f) + Bell(t - 0.12f, 1568f, 0.35f, 0.8f));

// The countdown's last seconds: a dry wooden tick.
Write("Tick", 0.06f, (t, i) => MathF.Sin(Tau * 1250f * t) * MathF.Exp(-t / 0.012f) + Noise() * MathF.Exp(-t / 0.001f) * 0.5f);

// The finish: C5 E5 G5, then C6 held, brassy (odd and even partials softened).
float[] notes = { 523.25f, 659.25f, 783.99f, 1046.5f };
Write("Fanfare", 1.6f, (t, i) =>
{
    float sum = 0f;
    for (int n = 0; n < notes.Length; n++)
    {
        float start = 0.13f * n, u = t - start;
        if (u < 0f)
            continue;
        float hold = n == notes.Length - 1 ? 0.75f : 0.12f;
        float env = MathF.Min(1f, u / 0.012f) * (u < hold ? 1f : MathF.Exp(-(u - hold) / 0.12f));
        for (int h = 1; h <= 6; h++)
            sum += env * MathF.Sin(Tau * notes[n] * h * u) / (h * h * 0.6f + 0.4f);
    }
    return sum;
});

float Noise() => (float)(random.NextDouble() * 2.0 - 1.0);

float Snap(float t, float ring) => t < 0f ? 0f : Noise() * MathF.Exp(-t / 0.0007f) + MathF.Sin(Tau * ring * t) * MathF.Exp(-t / 0.003f) * 0.5f;

static float Bell(float t, float f, float decay, float gain)
    => t < 0f ? 0f : gain * MathF.Min(1f, t / 0.002f) * MathF.Exp(-t / decay) * MathF.Sin(Tau * f * t);

// Renders seconds of f(t, i), DC removed, normalised to -3 dB, 0.3 ms in and 5 ms out, as 16 bit WAV.
void Write(string name, float seconds, Func<float, int, float> f)
{
    phase = 0f;
    int count = (int)(seconds * Rate);
    var samples = new float[count];
    float peak = 1e-6f, mean = 0f;
    for (int i = 0; i < count; i++)
        mean += samples[i] = f(i / (float)Rate, i);
    mean /= count;
    for (int i = 0; i < count; i++)
    {
        samples[i] -= mean;
        peak = MathF.Max(peak, MathF.Abs(samples[i]));
    }
    float gain = 0.708f / peak;
    int fadeIn = Rate / 3000, fadeOut = Rate / 200;
    using var w = new BinaryWriter(File.Create(Path.Combine(target, name + ".wav")));
    w.Write("RIFF"u8); w.Write(36 + count * 2); w.Write("WAVE"u8);
    w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
    w.Write("data"u8); w.Write(count * 2);
    for (int i = 0; i < count; i++)
    {
        float edge = MathF.Min(1f, MathF.Min(i / (float)fadeIn, (count - 1 - i) / (float)fadeOut));
        w.Write((short)Math.Clamp(MathF.Round(samples[i] * gain * edge * 32767f), -32768f, 32767f));
    }
    Console.WriteLine($"{name}.wav: {seconds:F2} s");
}

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path);
