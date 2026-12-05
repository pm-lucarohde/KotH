#!/usr/bin/env -S dotnet run
// A round ripple on water (landings, standing, the trail of a wading figure): a white crest with a
// fainter second one inside it, alpha only (the particles tint, grow and fade it), 128 px, 4x
// supersampled, to KotH.Game/Resources/Effects/RippleRing.png.   dotnet run Tools/effects/RippleRing.cs
#:include ../Common/Png.cs
using System;
using System.IO;
using KotH.Tools;

const int Out = 128;
const double Crest = 0.86, Width = 0.055;   // the front's radius and half width, shares of the half size
const double Second = 0.66, Faint = 0.4;    // the trailing crest's radius and strength

var png = new Png(Out, Out, 4);
for (int y = 0; y < Out; y++)
    for (int x = 0; x < Out; x++)
    {
        double a = 0;
        for (int sy = 0; sy < 4; sy++)
            for (int sx = 0; sx < 4; sx++)
            {
                double u = (x + (sx + 0.5) / 4) / Out * 2 - 1, v = (y + (sy + 0.5) / 4) / Out * 2 - 1;
                double r = Math.Sqrt(u * u + v * v), d = (r - Crest) / Width, d2 = (r - Second) / (Width * 1.2);
                // Steep outside a crest, longer towards the middle, as a wave front.
                double front = Math.Exp(-d * d * (d > 0 ? 2.0 : 0.5)), back = Faint * Math.Exp(-d2 * d2 * (d2 > 0 ? 2.0 : 0.6));
                a += Math.Max(front, back) * (r < 1 ? 1 : 0);
            }
        int o = 4 * (y * Out + x);
        png.Pixels[o] = png.Pixels[o + 1] = png.Pixels[o + 2] = 255;
        png.Pixels[o + 3] = (byte)Math.Round(Math.Clamp(a / 16, 0, 1) * 255);
    }
string path = Path.GetFullPath(Path.Combine(Here(), "../../KotH.Game/Resources/Effects/RippleRing.png"));
png.Write(path);
Console.WriteLine($"{path}: {Out} px");
return 0;

static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
