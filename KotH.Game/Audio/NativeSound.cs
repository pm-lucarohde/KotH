using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Stride.Audio;
using Stride.Core.Mathematics;

namespace KotH.Client.Audio
{
    /// <summary>What OpenAL itself says about a sound, past Stride's own bookkeeping: a streamed instance
    /// reports Playing whatever its source does, and one played while the engine is paused (window in
    /// the background) stays silent. Also the one worker that streams every music and ambience.</summary>
    internal static class NativeSound
    {
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Source")]
        static extern ref AudioLayer.Source SourceOf(SoundInstance instance);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "engine")]
        static extern ref AudioEngine EngineOf(SoundInstance instance);

        [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "readFromDiskWorker")]
        static extern ref Task Worker(DynamicSoundSource type);

        [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "Sources")]
        static extern ref List<DynamicSoundSource> Sources(DynamicSoundSource type);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "WorldTransform")]
        static extern ref Matrix WorldTransformOf(AudioListener listener);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Update")]
        static extern void UpdateListener(AudioListener listener);

        static AudioListener initializedListener;

        /// <summary>Pushes an orthonormal origin pose (+Z forward, +Y up) onto the default listener;
        /// Windows XAudio2 zero-initializes X3DAUDIO_LISTENER until ListenerPush3D runs.</summary>
        public static void InitListener(AudioListener listener)
        {
            if (listener == null || ReferenceEquals(listener, initializedListener))
                return;
            listener.Position = Vector3.Zero;
            listener.Velocity = Vector3.Zero;
            listener.Forward = Vector3.UnitZ;
            listener.Up = Vector3.UnitY;
            WorldTransformOf(listener) = Matrix.Identity;
            UpdateListener(listener);
            initializedListener = listener;
        }

        /// <summary>Whether the engine can play at all now (not paused, not without a device).</summary>
        public static bool EngineRunning(SoundInstance instance) => EngineOf(instance)?.State == AudioEngineState.Running;

        /// <summary>Whether OpenAL plays the instance's source; false without a device.</summary>
        public static bool Playing(SoundInstance instance)
            => EngineOf(instance)?.State is AudioEngineState.Running or AudioEngineState.Paused && AudioLayer.SourceIsPlaying(SourceOf(instance));

        /// <summary>The source's play position in seconds, as OpenAL counts it (it moves while it plays).</summary>
        public static double Position(SoundInstance instance)
            => EngineOf(instance)?.State is AudioEngineState.Running or AudioEngineState.Paused ? AudioLayer.SourceGetPosition(SourceOf(instance)) : 0.0;

        /// <summary>The streaming worker, null before the first streamed sound; once faulted, every streamed sound is silent.</summary>
        public static Task StreamWorker => Worker(null);

        /// <summary>After the worker failed: forgets it and its sources, so the next streamed instance starts a new one.</summary>
        public static void ForgetWorker()
        {
            Worker(null) = null;
            Sources(null).Clear();
        }
    }
}
