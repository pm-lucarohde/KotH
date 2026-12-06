using System;
using KotH.Client.Rendering;
using KotH.Shared.Player;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Particles;
using Stride.Particles.Components;
using Stride.Particles.Spawners;

namespace KotH.Client.Player
{
    /// <summary>Wading (Pyramid's pond, where the surface map has water): round ripples stay where they
    /// rose and spread, so a moving figure leaves a trail that widens behind it, a bow wave runs ahead
    /// of it, and a landing throws rings out from where it fell in. Visual only.</summary>
    public sealed partial class PlayerVisualSystem
    {
        /// <userdoc>Bow wave, round ripples and landing rings of a wading figure (emitters in that order).</userdoc>
        [Display("Water ripples", "Effects")] public Prefab WaterRipples;

        /// <userdoc>Round ripples a second for a figure standing in the water.</userdoc>
        [Display("Ripples standing (1/s)", "Effects")] public float RipplesStanding = 0.8f;

        /// <userdoc>Bow waves a second added per metre a second of walking speed.</userdoc>
        [Display("Ripples per speed", "Effects")] public float RipplesPerSpeed = 1.25f;

        /// <userdoc>Round ripples a second added per metre a second of walking speed (0.6: about one a step).</userdoc>
        [Display("Round ripples per speed", "Effects")] public float CirclesPerSpeed = 0.6f;

        // Ripples lie this far over the water, clear of its waves; below MinMoveSpeed no bow wave.
        const float RippleLift = 0.02f, MinMoveSpeed = 0.35f;
        const int Bow = 0, Circles = 1, SplashRings = 2;

        /// <summary>Wading or not from the feet (centre less half the height). In the water the emitters
        /// follow the figure: the bow wave turned along its velocity while it moves, round ripples by its
        /// speed, a landing's rings once (more for a longer fall). Out of it they stop, the rest fades.</summary>
        void Wade(Figure f, PlayerMotor motor, Vector3 center)
        {
            Vector3 feet = center - new Vector3(0f, 0.5f * motor.Height, 0f);
            float level = 0f;
            f.Wet = f.Body is not { IsOut: true } && Surface != null && Surface.InWater(feet, out level) && feet.Y > level - 2f;
            Vector3 v = motor.Velocity;
            float speed = MathF.Sqrt(v.X * v.X + v.Z * v.Z);
            var emitters = f.Ripples?.Get<ParticleSystemComponent>()?.ParticleSystem.Emitters;
            if (!f.Wet)
            {
                f.Splash = 0f;
                if (emitters != null)
                    for (int i = 0; i < emitters.Count; i++)
                        emitters[i].CanEmitParticles = false;
                return;
            }
            if (WaterRipples == null)
                return;
            if (f.Ripples == null)
            {
                f.Ripples = WaterRipples.Instantiate()[0];
                Entity.Scene.Entities.Add(f.Ripples);
                emitters = f.Ripples.Get<ParticleSystemComponent>()?.ParticleSystem.Emitters;
            }
            f.Ripples.Transform.Position = new Vector3(feet.X, level + RippleLift, feet.Z);
            // Local +Z of ShapeBuilderQuad is UV v = 0 (the bow of Ripple.png); turn it along velocity.
            if (speed > MinMoveSpeed)
                f.Ripples.Transform.Rotation = Quaternion.RotationY(MathF.Atan2(v.X, v.Z));
            if (emitters == null || emitters.Count <= SplashRings)
                return;
            Rate(emitters[Bow], speed > MinMoveSpeed, RipplesPerSpeed * speed);
            Rate(emitters[Circles], true, RipplesStanding + CirclesPerSpeed * speed);
            emitters[SplashRings].CanEmitParticles = true;
            if (f.Splash > 0f)
            {
                // Two rings for a step down, up to five for a long fall.
                emitters[SplashRings].EmitParticles(2 + (int)MathF.Min(f.Splash / 1.5f, 3f));
                f.Splash = 0f;
            }
        }

        // A new rate rebuilds the spawner's carry, so only in steps of half a ripple a second.
        static void Rate(ParticleEmitter emitter, bool on, float rate)
        {
            emitter.CanEmitParticles = on;
            if (on && emitter.Spawners[0] is SpawnerPerSecond spawner && MathF.Abs(spawner.SpawnCount - rate) > 0.5f)
                spawner.SpawnCount = rate;
        }

        /// <summary>Removes a figure's ripple emitters from the scene.</summary>
        static void DropRipples(Entity ripples) => ripples?.Scene?.Entities.Remove(ripples);
    }
}
