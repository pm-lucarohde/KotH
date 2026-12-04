using System;
using KotH.Client.Settings;
using Stride.Audio;
using Stride.Core.Serialization.Contents;

namespace KotH.Client.Tutorial
{
    /// <summary>The tutorial's own short sounds (keys recorded, CC0; the rest from Tools/audio/TutorialSounds.cs;
    /// Luca may swap any): keys, click, bubble, target, gate, tick, fanfare. Three voices per sound so quick
    /// repeats overlap; a sound missing from the build stays silent.</summary>
    public sealed class TutorialSounds : IDisposable
    {
        public enum Cue { Key1, Key2, Key3, Key4, Key5, Key6, Click, Pop, Ding, Gate, Tick, Fanfare }

        static readonly string[] Names = { "Key1", "Key2", "Key3", "Key4", "Key5", "Key6", "Click", "Pop", "Ding", "Gate", "Tick", "Fanfare" };
        public const int KeyCount = 6;
        const int Voices = 3;

        /// <summary>All of them at about the game's other effects (SoundEffects' volumes).</summary>
        public float Volume = 0.12f;

        readonly ContentManager content;
        readonly SoundInstance[,] voices = new SoundInstance[Names.Length, Voices];
        readonly int[] next = new int[Names.Length];

        public TutorialSounds(ContentManager content)
        {
            this.content = content;
            for (int i = 0; i < Names.Length; i++)
            {
                string url = Url(i);
                if (!content.Exists(url))
                    continue;
                Sound sound = content.Load<Sound>(url);
                for (int v = 0; v < Voices; v++)
                    voices[i, v] = sound.CreateInstance();
            }
        }

        static string Url(int i) => "Tutorial/Sounds/" + Names[i];

        public void Play(Cue cue, float gain = 1f)
        {
            int i = (int)cue;
            SoundInstance voice = voices[i, next[i]];
            if (voice == null)
                return;
            next[i] = (next[i] + 1) % Voices;
            voice.Stop();
            voice.Volume = Volume * gain * PlayerSettings.Gain(ClientSettings.Applied.Effects);
            voice.Play();
        }

        public void Dispose()
        {
            for (int i = 0; i < Names.Length; i++)
            {
                if (voices[i, 0] == null)
                    continue;
                for (int v = 0; v < Voices; v++)
                {
                    voices[i, v].Stop();
                    voices[i, v].Dispose();
                    voices[i, v] = null;
                }
                if (content.IsLoaded(Url(i)))
                    content.Unload(Url(i));
            }
        }
    }
}
