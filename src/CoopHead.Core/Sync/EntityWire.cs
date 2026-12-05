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
        HasProjectileMasks = 2,

        /// <summary>v11: host entity can currently deal contact/projectile damage to players.</summary>
        CanHurt = 4,

        /// <summary>v11: host entity currently has an enabled Collider2D.</summary>
        ColliderEnabled = 8,

        /// <summary>v12: root SpriteRenderer.flipX on the host.</summary>
        FlipX = 16,

        /// <summary>v12: root SpriteRenderer.flipY on the host.</summary>
        FlipY = 32,

        /// <summary>v12: root SpriteRenderer exists on host and is disabled.</summary>
        SpriteHidden = 64
    }

    /// <summary>One changed child transform/sprite/collider on a replicated entity (v12, collider bit v15).</summary>
    public struct EntityChildState
    {
        public byte Index;
        public bool Active;
        public bool FlipX;
        public bool FlipY;
        public bool SpriteHidden;
        public bool HasCollider;
        public bool ColliderEnabled;
        public float LocalPosX, LocalPosY;
        public float LocalRotZ;
        public float LocalScaleX, LocalScaleY;
    }

    /// <summary>Non-base Animator layer state (layer >= 1) on a multi-layer entity (v15).</summary>
    public struct EntityAnimLayer
    {
        public byte Layer;
        public float Weight;
        public int Hash;
        public float Time;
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

        /// <summary>v11: activeInHierarchy on the host (activates/deactivates scene-placed phase bodies and pooled platforms).</summary>
        public bool Active;

        /// <summary>v11: entity currently damages players on the host (drives guest mirror hazard hits without running enemy AI/Update).</summary>
        public bool CanHurt;

        /// <summary>v11: entity currently has an enabled Collider2D on the host (gates both shooting and contact on mirrors).</summary>
        public bool ColliderEnabled;

        /// <summary>v12: entity is currently parryable on the host (catches SetParryable called in Start() or mid-fight).</summary>
        public bool Parryable;

        /// <summary>v12: root SpriteRenderer.flipX on the host.</summary>
        public bool FlipX;

        /// <summary>v12: root SpriteRenderer.flipY on the host.</summary>
        public bool FlipY;

        /// <summary>v12: root SpriteRenderer exists on host and is disabled.</summary>
        public bool SpriteHidden;

        /// <summary>v12: optional list of child transforms/sprites whose state changed from prefab baseline.</summary>
        public List<EntityChildState> Children;

        /// <summary>v15: optional Animator layers >= 1 when layerCount &gt; 1.</summary>
        public List<EntityAnimLayer> ExtraAnimLayers;
    }

    /// <summary>
    /// Wire layout of the entity replication packets (docs/SYNC_CONTRACT.md). The transitionId
    /// prefix is added and checked by the router, not here.
    ///
    /// EntitySpawnDestroy (Ch 0): op byte, then
    ///   Spawn:   netId u32, prefabKey string, pos 2×f32, rotZ f32, scale 2×f32, velocity 2×f32, flags byte (v8/v11),
    ///            damage mask byte, collision-death mask byte (v9)
    ///   Destroy: netId u32
    /// EntityStateBatch (Ch 1): hostTime f32, count u16, then per entity:
    ///   netId u32, flags u16 (v12),
    ///   pos 2×f32, velocity 2×f32, rotZ f32, scale 2×f32, [animHash i32, animNormalizedTime f32],
    ///   [childCount u8, childCount × (idx u8, flags u8, localPos 2×f32, localRotZ f32, localScale 2×f32)]
    /// Batches are split so each packet stays under the ~1200-byte unreliable Steam P2P limit.
    /// </summary>
    public static class EntityWire
    {
        public const int MaxBatchBytes = 1100;
        private const int BatchHeaderBytes = 4 + 2;
        private const int ChildStateBytes = 1 + 1 + 5 * 4;
        private const int ExtraAnimLayerBytes = 1 + 4 + 4 + 4;
        private const ushort FlagAnim = 1;
        private const ushort FlagDead = 2;
        private const ushort FlagActive = 4;
        private const ushort FlagCanHurt = 8;
        private const ushort FlagCollider = 16;
        private const ushort FlagParryable = 32;
        private const ushort FlagFlipX = 64;
        private const ushort FlagFlipY = 128;
        private const ushort FlagSpriteHidden = 256;
        private const ushort FlagChildren = 512;
        private const ushort FlagExtraAnimLayers = 1024;

        private const byte ChildFlagActive = 1;
        private const byte ChildFlagFlipX = 2;
        private const byte ChildFlagFlipY = 4;
        private const byte ChildFlagSpriteHidden = 8;
        private const byte ChildFlagHasCollider = 16;
        private const byte ChildFlagColliderEnabled = 32;

        public static int StateBytes(EntityState s)
        {
            int childCount = s.Children != null ? s.Children.Count : 0;
            int layerCount = s.ExtraAnimLayers != null ? s.ExtraAnimLayers.Count : 0;
            return 4 + 2 + 7 * 4 + (s.HasAnim ? 8 : 0)
                + (childCount > 0 ? 1 + childCount * ChildStateBytes : 0)
                + (layerCount > 0 ? 1 + layerCount * ExtraAnimLayerBytes : 0);
        }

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
                ushort flags = r.ReadUInt16();
                s.PosX = r.ReadSingle();
                s.PosY = r.ReadSingle();
                s.VelX = r.ReadSingle();
                s.VelY = r.ReadSingle();
                s.RotZ = r.ReadSingle();
                s.ScaleX = r.ReadSingle();
                s.ScaleY = r.ReadSingle();
                s.Dead = (flags & FlagDead) != 0;
                s.Active = (flags & FlagActive) != 0;
                s.CanHurt = (flags & FlagCanHurt) != 0;
                s.ColliderEnabled = (flags & FlagCollider) != 0;
                s.Parryable = (flags & FlagParryable) != 0;
                s.FlipX = (flags & FlagFlipX) != 0;
                s.FlipY = (flags & FlagFlipY) != 0;
                s.SpriteHidden = (flags & FlagSpriteHidden) != 0;
                if ((flags & FlagAnim) != 0)
                {
                    s.HasAnim = true;
                    s.AnimHash = r.ReadInt32();
                    s.AnimTime = r.ReadSingle();
                }
                if ((flags & FlagChildren) != 0)
                {
                    int childCount = r.ReadByte();
                    if (childCount > 0)
                    {
                        s.Children = new List<EntityChildState>(childCount);
                        for (int c = 0; c < childCount; c++)
                        {
                            byte idx = r.ReadByte();
                            byte cf = r.ReadByte();
                            s.Children.Add(new EntityChildState
                            {
                                Index = idx,
                                Active = (cf & ChildFlagActive) != 0,
                                FlipX = (cf & ChildFlagFlipX) != 0,
                                FlipY = (cf & ChildFlagFlipY) != 0,
                                SpriteHidden = (cf & ChildFlagSpriteHidden) != 0,
                                HasCollider = (cf & ChildFlagHasCollider) != 0,
                                ColliderEnabled = (cf & ChildFlagColliderEnabled) != 0,
                                LocalPosX = r.ReadSingle(),
                                LocalPosY = r.ReadSingle(),
                                LocalRotZ = r.ReadSingle(),
                                LocalScaleX = r.ReadSingle(),
                                LocalScaleY = r.ReadSingle()
                            });
                        }
                    }
                }
                if ((flags & FlagExtraAnimLayers) != 0)
                {
                    int extraCount = r.ReadByte();
                    if (extraCount > 0)
                    {
                        s.ExtraAnimLayers = new List<EntityAnimLayer>(extraCount);
                        for (int l = 0; l < extraCount; l++)
                        {
                            s.ExtraAnimLayers.Add(new EntityAnimLayer
                            {
                                Layer = r.ReadByte(),
                                Weight = r.ReadSingle(),
                                Hash = r.ReadInt32(),
                                Time = r.ReadSingle()
                            });
                        }
                    }
                }
                into.Add(s);
            }
            return hostTime;
        }

        private static void WriteState(PacketWriter w, EntityState s)
        {
            int childCount = s.Children != null ? s.Children.Count : 0;
            int layerCount = s.ExtraAnimLayers != null ? s.ExtraAnimLayers.Count : 0;
            w.WriteUInt32(s.NetId);
            w.WriteUInt16((ushort)((s.HasAnim ? FlagAnim : 0)
                | (s.Dead ? FlagDead : 0)
                | (s.Active ? FlagActive : 0)
                | (s.CanHurt ? FlagCanHurt : 0)
                | (s.ColliderEnabled ? FlagCollider : 0)
                | (s.Parryable ? FlagParryable : 0)
                | (s.FlipX ? FlagFlipX : 0)
                | (s.FlipY ? FlagFlipY : 0)
                | (s.SpriteHidden ? FlagSpriteHidden : 0)
                | (childCount > 0 ? FlagChildren : 0)
                | (layerCount > 0 ? FlagExtraAnimLayers : 0)));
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
            if (childCount > 0)
            {
                int clamped = childCount > 255 ? 255 : childCount;
                w.WriteByte((byte)clamped);
                for (int c = 0; c < clamped; c++)
                {
                    EntityChildState ch = s.Children[c];
                    w.WriteByte(ch.Index);
                    w.WriteByte((byte)((ch.Active ? ChildFlagActive : 0)
                        | (ch.FlipX ? ChildFlagFlipX : 0)
                        | (ch.FlipY ? ChildFlagFlipY : 0)
                        | (ch.SpriteHidden ? ChildFlagSpriteHidden : 0)
                        | (ch.HasCollider ? ChildFlagHasCollider : 0)
                        | (ch.ColliderEnabled ? ChildFlagColliderEnabled : 0)));
                    w.WriteSingle(ch.LocalPosX);
                    w.WriteSingle(ch.LocalPosY);
                    w.WriteSingle(ch.LocalRotZ);
                    w.WriteSingle(ch.LocalScaleX);
                    w.WriteSingle(ch.LocalScaleY);
                }
            }
            if (layerCount > 0)
            {
                int clampedLayers = layerCount > 255 ? 255 : layerCount;
                w.WriteByte((byte)clampedLayers);
                for (int l = 0; l < clampedLayers; l++)
                {
                    EntityAnimLayer el = s.ExtraAnimLayers[l];
                    w.WriteByte(el.Layer);
                    w.WriteSingle(el.Weight);
                    w.WriteInt32(el.Hash);
                    w.WriteSingle(el.Time);
                }
            }
        }
    }
}
