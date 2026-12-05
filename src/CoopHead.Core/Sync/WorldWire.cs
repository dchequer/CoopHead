using System.Collections.Generic;
using CoopHead.Core.Net;

namespace CoopHead.Core.Sync
{
    public struct WorldSfxMessage
    {
        public WorldSfxOp Op;
        public string Key;
        public int IntArg;
        public float FloatA;
        public float FloatB;
        public float FloatC;
    }

    public struct WorldVfxMessage
    {
        public string PrefabKey;
        public float PosX;
        public float PosY;
        public float ScaleX;
        public float ScaleY;
        public float RotZ;
    }

    public struct ExternalForceItem
    {
        public bool YAxis;
        public float Value;
    }

    public struct PlayerForcesState
    {
        public float GroundForce;
        public float AirForce;
        public ExternalForceItem[] Forces;
    }

    public struct CameraStateData
    {
        public float PosX;
        public float PosY;
        public float OrthoSize;
        public bool Locked;
        public bool AutoScrolling;
        public float Left;
        public float Right;
        public float Bottom;
        public float Top;
    }

    /// <summary>
    /// Wire codecs for Thin-Guest world streams: WorldSfx (50), WorldVfx (51), PlayerForces (52), CameraState (53).
    /// </summary>
    public static class WorldWire
    {
        private static int FloatCountForOp(WorldSfxOp op)
        {
            switch (op)
            {
                case WorldSfxOp.FadeSfxVolume:
                case WorldSfxOp.FadeSfxVolumeLinear:
                    return 3;
                case WorldSfxOp.FadeBgmVolume:
                case WorldSfxOp.ChangeBgmPitch:
                case WorldSfxOp.ChangeSfxPitch:
                    return 2;
                case WorldSfxOp.Attenuation:
                case WorldSfxOp.Pan:
                    return 1;
                default:
                    return 0;
            }
        }

        public static void WriteSfx(PacketWriter w, WorldSfxMessage msg)
        {
            w.WriteByte((byte)msg.Op);
            w.WriteString(msg.Key ?? string.Empty);
            w.WriteInt32(msg.IntArg);
            int floats = FloatCountForOp(msg.Op);
            if (floats >= 1) w.WriteSingle(msg.FloatA);
            if (floats >= 2) w.WriteSingle(msg.FloatB);
            if (floats >= 3) w.WriteSingle(msg.FloatC);
        }

        public static WorldSfxMessage ReadSfx(PacketReader r)
        {
            WorldSfxOp op = (WorldSfxOp)r.ReadByte();
            string key = r.ReadString() ?? string.Empty;
            int intArg = r.ReadInt32();
            int floats = FloatCountForOp(op);
            float floatA = floats >= 1 ? r.ReadSingle() : 0f;
            float floatB = floats >= 2 ? r.ReadSingle() : 0f;
            float floatC = floats >= 3 ? r.ReadSingle() : 0f;
            return new WorldSfxMessage
            {
                Op = op,
                Key = key,
                IntArg = intArg,
                FloatA = floatA,
                FloatB = floatB,
                FloatC = floatC
            };
        }

        public static void WriteVfx(PacketWriter w, WorldVfxMessage msg)
        {
            w.WriteString(msg.PrefabKey ?? string.Empty);
            w.WriteSingle(msg.PosX);
            w.WriteSingle(msg.PosY);
            w.WriteSingle(msg.ScaleX);
            w.WriteSingle(msg.ScaleY);
            w.WriteSingle(msg.RotZ);
        }

        public static WorldVfxMessage ReadVfx(PacketReader r)
        {
            return new WorldVfxMessage
            {
                PrefabKey = r.ReadString() ?? string.Empty,
                PosX = r.ReadSingle(),
                PosY = r.ReadSingle(),
                ScaleX = r.ReadSingle(),
                ScaleY = r.ReadSingle(),
                RotZ = r.ReadSingle()
            };
        }

        public static void WriteForces(PacketWriter w, PlayerForcesState state)
        {
            w.WriteSingle(state.GroundForce);
            w.WriteSingle(state.AirForce);
            int count = state.Forces != null ? state.Forces.Length : 0;
            if (count > byte.MaxValue) count = byte.MaxValue;
            w.WriteByte((byte)count);
            for (int i = 0; i < count; i++)
            {
                w.WriteBool(state.Forces[i].YAxis);
                w.WriteSingle(state.Forces[i].Value);
            }
        }

        public static PlayerForcesState ReadForces(PacketReader r)
        {
            float ground = r.ReadSingle();
            float air = r.ReadSingle();
            int count = r.ReadByte();
            ExternalForceItem[] forces = count > 0 ? new ExternalForceItem[count] : new ExternalForceItem[0];
            for (int i = 0; i < count; i++)
            {
                forces[i] = new ExternalForceItem
                {
                    YAxis = r.ReadBool(),
                    Value = r.ReadSingle()
                };
            }
            return new PlayerForcesState
            {
                GroundForce = ground,
                AirForce = air,
                Forces = forces
            };
        }

        public static void WriteCamera(PacketWriter w, CameraStateData cam)
        {
            w.WriteSingle(cam.PosX);
            w.WriteSingle(cam.PosY);
            w.WriteSingle(cam.OrthoSize);
            byte flags = (byte)((cam.Locked ? 1 : 0) | (cam.AutoScrolling ? 2 : 0));
            w.WriteByte(flags);
            w.WriteSingle(cam.Left);
            w.WriteSingle(cam.Right);
            w.WriteSingle(cam.Bottom);
            w.WriteSingle(cam.Top);
        }

        public static CameraStateData ReadCamera(PacketReader r)
        {
            float x = r.ReadSingle();
            float y = r.ReadSingle();
            float ortho = r.ReadSingle();
            byte flags = r.ReadByte();
            return new CameraStateData
            {
                PosX = x,
                PosY = y,
                OrthoSize = ortho,
                Locked = (flags & 1) != 0,
                AutoScrolling = (flags & 2) != 0,
                Left = r.ReadSingle(),
                Right = r.ReadSingle(),
                Bottom = r.ReadSingle(),
                Top = r.ReadSingle()
            };
        }
    }
}
