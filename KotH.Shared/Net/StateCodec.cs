using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KotH.Shared.Match;
using KotH.Shared.Player;
using KotH.Shared.Simulation;

namespace KotH.Shared.Net
{
    /// <summary>A snapshot as bytes and back, bit for bit: what a joining peer and a
    /// desync repair receive. Body states go over as their packed memory, which every
    /// peer reads the same way because all run the same build. Bodies are named by NetId,
    /// in tick order; the round names them too.</summary>
    public static class StateCodec
    {
        const uint Magic = 0x4B6F5448; // "KoTH"
        const int Version = 11;

        /// <summary>Bytes before the round: magic, version, tick, body count.</summary>
        public const int HeadBytes = 16;

        // RoundTicks, Phase, PhaseTicks, Inside, Winner, Holder, MinPlayers, Seed, Mode, Catchers, DrawnAt,
        // Rules (set, 5 floats), lobby flags.
        public const int MatchBytes = 4 + 1 + 4 + 4 + 4 + 4 + 1 + 4 + 1 + 1 + 4 + 1 + 5 * 4 + 1;

        public static int BodyStateSize => Unsafe.SizeOf<BodyState>();

        /// <summary>Appends the snapshot, each body's spawn state included.</summary>
        public static void Write(WorldSnapshot snapshot, IBufferWriter<byte> into)
        {
            int count = snapshot.Count;
            Span<byte> head = into.GetSpan(HeadBytes + MatchBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(head, Magic);
            BinaryPrimitives.WriteInt32LittleEndian(head[4..], Version);
            BinaryPrimitives.WriteInt32LittleEndian(head[8..], snapshot.Tick);
            BinaryPrimitives.WriteInt32LittleEndian(head[12..], count);
            WriteMatch(head[HeadBytes..], snapshot.Match);
            into.Advance(HeadBytes + MatchBytes);

            for (int i = 0; i < count; i++)
            {
                SimulationBody body = snapshot.BodyAt(i);
                BodyState state = snapshot.StateAt(i);
                BodyState spawn = body.SpawnState;

                Span<byte> rec = into.GetSpan(5 + 2 * BodyStateSize);
                BinaryPrimitives.WriteInt32LittleEndian(rec, body.NetId);
                rec[4] = body.HasSpawn ? (byte)1 : (byte)0;
                Bytes(ref state).CopyTo(rec[5..]);
                Bytes(ref spawn).CopyTo(rec[(5 + BodyStateSize)..]);
                into.Advance(5 + 2 * BodyStateSize);
            }
        }

        /// <summary>Fills a snapshot from bytes, finding each body by its NetId, and
        /// hands the spawn states over. False for bytes of another build, a body this peer
        /// does not have, or values no game makes (a negative tick, an unknown phase or mode,
        /// a float that is not finite, a ladder past ladders, a height no capsule has). Restore applies it.</summary>
        public static bool Read(ReadOnlySpan<byte> data, Func<int, SimulationBody> bodyOf, WorldSnapshot into,
                                int ladders = int.MaxValue)
        {
            into.Clear();
            if (data.Length < HeadBytes + MatchBytes ||
                BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic ||
                BinaryPrimitives.ReadInt32LittleEndian(data[4..]) != Version)
                return false;

            into.Tick = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
            int count = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
            ReadOnlySpan<byte> matchBytes = data.Slice(HeadBytes, MatchBytes);
            data = data[(HeadBytes + MatchBytes)..];

            int size = 5 + 2 * BodyStateSize;
            if (into.Tick < 0 || count < 0 || data.Length % size != 0 || data.Length / size != count ||
                matchBytes[4] > (byte)MatchPhase.Countdown || matchBytes[26] > (byte)MatchMode.Free)
                return false;

            MatchState match = ReadMatch(matchBytes, bodyOf);
            if (!Finite(match.Rules))
                return false;

            List<(SimulationBody Body, BodyState Spawn)> spawns = null;
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> rec = data.Slice(i * size, size);
                SimulationBody body = bodyOf(BinaryPrimitives.ReadInt32LittleEndian(rec));
                if (body == null || into.Contains(body))
                    return false;

                BodyState state = MemoryMarshal.Read<BodyState>(rec[5..]);
                BodyState spawn = MemoryMarshal.Read<BodyState>(rec[(5 + BodyStateSize)..]);
                if (!Valid(state, body, ladders) || rec[4] != 0 && !Valid(spawn, body, ladders))
                    return false;
                if (rec[4] != 0)
                    (spawns ??= new List<(SimulationBody, BodyState)>(count)).Add((body, spawn));
                into.Add(body, state);
            }

            if (spawns != null)
                for (int i = 0; i < spawns.Count; i++)
                    spawns[i].Body.SetSpawn(spawns[i].Spawn);

            into.Match = match;
            return true;
        }

        // What a motor needs to tick at all: a climber's ladder exists, the body's height makes a capsule.
        static bool Valid(in BodyState s, SimulationBody body, int ladders)
        {
            float h = s.Motor.CurrentHeight, stand = body.Motor?.StandHeight ?? float.MaxValue;
            float minH = body.Motor != null ? 2f * body.Motor.Radius : 0f;
            return Finite(s) && (!s.Motor.Climbing || (uint)s.Motor.Ladder < (uint)ladders) && h >= minH && h > 0f && h <= 2f * stand;
        }

        static bool Finite(in BodyState s)
            => Finite(s.Motor) && float.IsFinite(s.DamagePercent)
               && Finite(s.Blaster.Shot0) && Finite(s.Blaster.Shot1) && Finite(s.Blaster.Shot2);

        // Every float of the motor: one NaN a host sends spreads through every later tick.
        static bool Finite(in MotorState m)
            => Finite(m.Position) && Finite(m.Rotation) && Finite(m.Velocity) && Finite(m.GroundNormal)
               && Finite(m.ContactNormal) && Finite(m.Knock) && Finite(m.EyePosition) && Finite(m.PreviousEyePosition)
               && Finite(m.BodyCenter) && Finite(m.PreviousBodyCenter)
               && float.IsFinite(m.SlideSpeed) && float.IsFinite(m.SlideCooldownLeft) && float.IsFinite(m.LastStepSpeed)
               && float.IsFinite(m.CurrentHeight) && float.IsFinite(m.GroundAngle) && float.IsFinite(m.SteepTime)
               && float.IsFinite(m.KnockbackTime) && float.IsFinite(m.ChainHoldLeft) && float.IsFinite(m.HangJumpWait)
               && float.IsFinite(m.TimeSinceGroundJump) && float.IsFinite(m.TimeSinceAirPress)
               && float.IsFinite(m.JumpHeldTime) && float.IsFinite(m.JumpStartY) && float.IsFinite(m.SlamSpeed)
               && float.IsFinite(m.ClimbWait);

        static bool Finite(in KotH.Shared.Combat.BlasterShot s)
            => s.Age <= 0 || Finite(s.Position) && Finite(s.Velocity);

        static bool Finite(in RoundRules r)
            => !r.Set || float.IsFinite(r.StartPercent) && float.IsFinite(r.Melee) && float.IsFinite(r.Spore)
               && float.IsFinite(r.Dash) && float.IsFinite(r.Knock);

        static bool Finite(Stride.Core.Mathematics.Quaternion q)
            => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

        static bool Finite(Stride.Core.Mathematics.Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        /// <summary>FNV-1a over bytes: the checksum peers compare.</summary>
        public static ulong Hash(ReadOnlySpan<byte> data)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < data.Length; i++)
                h = (h ^ data[i]) * 1099511628211UL;
            return h;
        }

        static void WriteMatch(Span<byte> to, in MatchState m)
        {
            BinaryPrimitives.WriteInt32LittleEndian(to, m.RoundTicks);
            to[4] = (byte)m.Phase;
            BinaryPrimitives.WriteInt32LittleEndian(to[5..], m.PhaseTicks);
            BinaryPrimitives.WriteInt32LittleEndian(to[9..], m.Inside);
            BinaryPrimitives.WriteInt32LittleEndian(to[13..], m.Winner?.NetId ?? 0);
            BinaryPrimitives.WriteInt32LittleEndian(to[17..], m.Holder?.NetId ?? 0);
            to[21] = (byte)m.MinPlayers;
            BinaryPrimitives.WriteUInt32LittleEndian(to[22..], m.Seed);
            to[26] = (byte)m.Mode;
            to[27] = m.Catchers;
            BinaryPrimitives.WriteInt32LittleEndian(to[28..], m.DrawnAt);
            to[32] = (byte)(m.Rules.Set ? 1 : 0);
            BinaryPrimitives.WriteSingleLittleEndian(to[33..], m.Rules.StartPercent);
            BinaryPrimitives.WriteSingleLittleEndian(to[37..], m.Rules.Melee);
            BinaryPrimitives.WriteSingleLittleEndian(to[41..], m.Rules.Spore);
            BinaryPrimitives.WriteSingleLittleEndian(to[45..], m.Rules.Dash);
            BinaryPrimitives.WriteSingleLittleEndian(to[49..], m.Rules.Knock);
            to[53] = (byte)((m.ManualStart ? 1 : 0) | (m.Forced ? 2 : 0));
        }

        static MatchState ReadMatch(ReadOnlySpan<byte> from, Func<int, SimulationBody> bodyOf)
        {
            int winner = BinaryPrimitives.ReadInt32LittleEndian(from[13..]);
            int holder = BinaryPrimitives.ReadInt32LittleEndian(from[17..]);
            return new MatchState
            {
                RoundTicks = BinaryPrimitives.ReadInt32LittleEndian(from),
                Phase = (MatchPhase)from[4],
                PhaseTicks = BinaryPrimitives.ReadInt32LittleEndian(from[5..]),
                Inside = BinaryPrimitives.ReadInt32LittleEndian(from[9..]),
                Winner = winner != 0 ? bodyOf(winner) : null,
                Holder = holder != 0 ? bodyOf(holder) : null,
                MinPlayers = from[21],
                Seed = BinaryPrimitives.ReadUInt32LittleEndian(from[22..]),
                Mode = (MatchMode)from[26],
                Catchers = from[27],
                DrawnAt = BinaryPrimitives.ReadInt32LittleEndian(from[28..]),
                Rules = new RoundRules
                {
                    Set = from[32] != 0,
                    StartPercent = BinaryPrimitives.ReadSingleLittleEndian(from[33..]),
                    Melee = BinaryPrimitives.ReadSingleLittleEndian(from[37..]),
                    Spore = BinaryPrimitives.ReadSingleLittleEndian(from[41..]),
                    Dash = BinaryPrimitives.ReadSingleLittleEndian(from[45..]),
                    Knock = BinaryPrimitives.ReadSingleLittleEndian(from[49..]),
                },
                ManualStart = (from[53] & 1) != 0,
                Forced = (from[53] & 2) != 0,
            };
        }

        static Span<byte> Bytes(ref BodyState state)
            => MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref state, 1));
    }
}
