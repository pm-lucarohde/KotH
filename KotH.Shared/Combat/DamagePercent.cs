using KotH.Shared.Match;
using KotH.Shared.Mathematics;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Engine.Design;

namespace KotH.Shared.Combat
{
    /// <summary>How far a body is charged up. Not health: it only counts upwards and
    /// stops at a cap, and it is meant to scale how far a hit sends the body flying later
    /// on. Belongs on the body that gets hit.</summary>
    [DataContract("KotH.DamagePercent")]
    [Display("Damage percent")]
    [ComponentCategory("KotH")]
    public sealed class DamagePercent : EntityComponent
    {
        /// <userdoc>Upper limit. Above it the body takes nothing more.</userdoc>
        [Display("Maximum", "Damage percent")] public float MaxPercent = 1000f;

        /// <userdoc>Minimum percent a hit computes knockback from: 0-10 % all push as at 10 %.</userdoc>
        [Display("Min knock as at %", "Damage percent")] public float KnockFloor = 10f;

        /// <userdoc>Hits push as if the body had this many percent more: 0 leaves the
        /// knockback curve unshifted (0 % stays 0 %, 10 % stays 10 %).</userdoc>
        [Display("Knock as from %", "Damage percent")] public float KnockOffset = 0f;

        float percent;

        [DataMemberIgnore] public float Percent => percent;

        /// <summary>The percent a hit's knock is computed from (at least KnockFloor, plus KnockOffset).</summary>
        [DataMemberIgnore] public float KnockPercent => UMath.Max(percent + KnockOffset, KnockFloor);
        [DataMemberIgnore] public bool IsCapped => percent >= MaxPercent;

        /// <summary>The tick of the last hit taken, also at the cap; -1 for none. For the
        /// camera shake only, not part of the state: a hit simulated again in a rollback
        /// keeps its tick, so the shake does not start twice.</summary>
        [DataMemberIgnore] public int LastHitTick { get; set; } = -1;

        /// <summary>Where the last hit pushed, flat, from the attacker towards this body;
        /// zero when unknown. For the figure's recoil only, not part of the state, like
        /// LastHitTick.</summary>
        [DataMemberIgnore] public Vector3 LastHitAway { get; set; }

        /// <summary>
        /// Where the last hit struck, from the body's centre at that tick;
        /// zero when unknown. For the hit effect only, like LastHitTick.
        /// </summary>
        [DataMemberIgnore] public Vector3 LastHitAt { get; set; }

        /// <summary>Set: only this kind of hit counts, every other passes by (the tutorial's stations teach
        /// one each). Not part of the state; null in a round.</summary>
        [DataMemberIgnore] public HitKind? OnlyFrom { get; set; }

        public bool Takes(HitKind kind) => OnlyFrom == null || OnlyFrom == kind;

        /// <summary>Charges the body up. Returns whether the value actually moved - at
        /// the cap the answer is false, and that is the place where "nothing happens
        /// after this" will turn into something else.</summary>
        public bool Add(float amount)
        {
            if (amount <= 0f || percent >= MaxPercent)
                return false;

            percent = UMath.Min(percent + amount, MaxPercent);
            return true;
        }

        /// <summary>
        /// Sets the value as a rollback captured it. Not a hit: no cap
        /// check, no notion of change, just the state as it was.
        /// </summary>
        public void Restore(float value)
        {
            percent = value;
        }

        /// <summary>Back to zero, for a round restart or a probe.</summary>
        public void Reset()
        {
            percent = 0f;
        }
    }
}
