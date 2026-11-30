using System.Collections.Generic;
using CoopHead.Core.Net;

namespace CoopHead.Core.Sync
{
    /// <summary>Host entity created during play (EntitySpawnDestroy, op Spawn).</summary>
    public struct EntitySpawn
    {
        public uint NetId;
        public string PrefabKey;
        public float PosX, PosY;
        public float RotZ;
        public float ScaleX, ScaleY;
        public float VelX, VelY;

        /// <summary>v8: <see cref="EntitySpawnFlags"/> the host set at creation (e.g. a pink, parryable projectile).</summary>
        public EntitySpawnFlags Flags;

        /// <summary>v9, valid with <see cref="EntitySpawnFlags.HasProjectileMasks"/>: DamageMask bits (who it hurts).</summary>
        public byte DamageMask;

        /// <summary>v9, valid with <see cref="EntitySpawnFlags.HasProjectileMasks"/>: CollisionDeathMask bits (what ends it).</summary>
        public byte CollisionDeathMask;
    }

    /// <summary>State the host's creator set on a spawn that the bare prefab doesn't have.</summary>
    [System.Flags]
    public enum EntitySpawnFlags : byte
    {
        None = 0,
        Parryable = 1,

        /// <summary>v9: DamageMask and CollisionDeathMask carry the projectile's DamagesType and CollisionDeath.</summary>
        HasProjectileMasks = 2
    }

    /// <summary>One entity in an EntityStateBatch.</summary>
    public struct EntityState
    {
        public uint NetId;
        public float PosX, PosY;
        public float VelX, VelY;
        public float RotZ;
        public float ScaleX, ScaleY;
        public bool HasAnim;
        public int AnimHash;
        public float AnimTime;

        /// <summary>v9: the host's projectile is dying (collider off, death animation): the mirror stops colliding.</summary>
        public bool Dead;
    }

    /// <summary>
    /// Wire layout of the Phase 5c entity packets (docs/SYNC_CONTRACT.md 5.4, section 8). The transitionId
    /// prefix is added and checked by the router, not here.
    ///
    /// EntitySpawnDestroy (Ch 0): op byte, then
    ///   Spawn:   netId u32, prefabKey string, pos 2×f32, rotZ f32, scale 2×f32, velocity 2×f32, flags byte (v8),
    ///            damage mask byte, collision-death mask byte (v9)
    ///   Destroy: netId u32
    /// EntityStateBatch (Ch 1): hostTime f32, count u16, then per entity:
    ///   netId u32, flags byte (1 = animator, 2 = dead, v9), pos 2×f32, velocity 2×f32, rotZ f32, scale 2×f32,
    ///   [animHash i32, animNormalizedTime f32]
    /// Batches are split so each packet stays under the ~1200-byte unreliable Steam P2P limit.
    /// </summary>
    public static class EntityWire
    {
        public const int MaxBatchBytes = 1100;
        private const int BatchHeaderBytes = 4 + 2;
        private const byte FlagAnim = 1;
        private const byte FlagDead = 2;

        public static int StateBytes(EntityState s) => 4 + 1 + 7 * 4 + (s.HasAnim ? 8 : 0);

        public static void WriteSpawn(PacketWriter w, EntitySpawn s)
        {
            w.WriteByte((byte)EntityLifecycleOp.Spawn);
            w.WriteUInt32(s.NetId);
            w.WriteString(s.PrefabKey ?? string.Empty);
            w.WriteSingle(s.PosX);
            w.WriteSingle(s.PosY);
            w.WriteSingle(s.RotZ);
            w.WriteSingle(s.ScaleX);
            w.WriteSingle(s.ScaleY);
            w.WriteSingle(s.VelX);
            w.WriteSingle(s.VelY);
            w.WriteByte((byte)s.Flags);
            w.WriteByte(s.DamageMask);
            w.WriteByte(s.CollisionDeathMask);
        }

        public static void WriteDestroy(PacketWriter w, uint netId)
        {
            w.WriteByte((byte)EntityLifecycleOp.Destroy);
            w.WriteUInt32(netId);
        }

        /// <summary>Reads one EntitySpawnDestroy. <paramref name="spawn"/> is filled for Spawn; NetId is set for both.</summary>
        public static EntityLifecycleOp ReadLifecycle(PacketReader r, out EntitySpawn spawn)
        {
            spawn = default(EntitySpawn);
            EntityLifecycleOp op = (EntityLifecycleOp)r.ReadByte();
            spawn.NetId = r.ReadUInt32();
            if (op == EntityLifecycleOp.Spawn)
            {
                spawn.PrefabKey = r.ReadString() ?? string.Empty;
                spawn.PosX = r.ReadSingle();
                spawn.PosY = r.ReadSingle();
                spawn.RotZ = r.ReadSingle();
                spawn.ScaleX = r.ReadSingle();
                spawn.ScaleY = r.ReadSingle();
                spawn.VelX = r.ReadSingle();
                spawn.VelY = r.ReadSingle();
                spawn.Flags = (EntitySpawnFlags)r.ReadByte();
                spawn.DamageMask = r.ReadByte();
                spawn.CollisionDeathMask = r.ReadByte();
            }
            return op;
        }

        /// <summary>Splits the states into as few packets as fit under <see cref="MaxBatchBytes"/>.</summary>
        public static List<PacketWriter> WriteBatches(float hostTime, IList<EntityState> states)
        {
            var packets = new List<PacketWriter>();
            int i = 0;
            while (i < states.Count)
            {
                int size = BatchHeaderBytes;
                int end = i;
                while (end < states.Count && size + StateBytes(states[end]) <= MaxBatchBytes)
                {
                    size += StateBytes(states[end]);
                    end++;
                }
                if (end == i)
                {
                    end = i + 1; // can't happen with today's sizes; never loop forever
                }
                PacketWriter w = new PacketWriter(size);
                w.WriteSingle(hostTime);
                w.WriteUInt16((ushort)(end - i));
                for (int k = i; k < end; k++)
                {
                    WriteState(w, states[k]);
                }
                packets.Add(w);
                i = end;
            }
            return packets;
        }

        public static float ReadBatch(PacketReader r, List<EntityState> into)
        {
            float hostTime = r.ReadSingle();
            int count = r.ReadUInt16();
            for (int k = 0; k < count; k++)
            {
                EntityState s = new EntityState
                {
                    NetId = r.ReadUInt32()
                };
                byte flags = r.ReadByte();
                s.PosX = r.ReadSingle();
                s.PosY = r.ReadSingle();
                s.VelX = r.ReadSingle();
                s.VelY = r.ReadSingle();
                s.RotZ = r.ReadSingle();
                s.ScaleX = r.ReadSingle();
                s.ScaleY = r.ReadSingle();
                s.Dead = (flags & FlagDead) != 0;
                if ((flags & FlagAnim) != 0)
                {
                    s.HasAnim = true;
                    s.AnimHash = r.ReadInt32();
                    s.AnimTime = r.ReadSingle();
                }
                into.Add(s);
            }
            return hostTime;
        }

        private static void WriteState(PacketWriter w, EntityState s)
        {
            w.WriteUInt32(s.NetId);
            w.WriteByte((byte)((s.HasAnim ? FlagAnim : 0) | (s.Dead ? FlagDead : 0)));
            w.WriteSingle(s.PosX);
            w.WriteSingle(s.PosY);
            w.WriteSingle(s.VelX);
            w.WriteSingle(s.VelY);
            w.WriteSingle(s.RotZ);
            w.WriteSingle(s.ScaleX);
            w.WriteSingle(s.ScaleY);
            if (s.HasAnim)
            {
                w.WriteInt32(s.AnimHash);
                w.WriteSingle(s.AnimTime);
            }
        }
    }
}
