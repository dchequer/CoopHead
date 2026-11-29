namespace CoopHead.Core.Net
{
    public struct PlayerSnapshotData
    {
        /// <summary>Scene epoch (docs/SYNC_CONTRACT.md 4.1): snapshots from another transition are dropped.</summary>
        public uint TransitionId;
        public uint Sequence;
        /// <summary>Last PlayerActionEvent sequence the sender had applied; Ch 1 never overrides newer Ch 0 actions.</summary>
        public uint LastActionSeq;
        public CoopPlayerMode Mode;
        public float PosX;
        public float PosY;
        public float VelX;
        public float VelY;
        public sbyte LookX;
        public sbyte LookY;
        public sbyte TrueLookX;
        public sbyte MoveX;
        public sbyte MoveY;
        public bool Grounded;
        public bool Ducking;
        public bool Dashing;
        public bool Shrunk;
        public bool GravityReversed;
        public bool IsShooting;
        public bool Locked;
        public int WeaponId;
        public int AnimStateHash;
        public float AnimNormalizedTime;

        public void WriteTo(PacketWriter writer)
        {
            writer.WriteUInt32(TransitionId);
            writer.WriteUInt32(Sequence);
            writer.WriteUInt32(LastActionSeq);
            writer.WriteByte((byte)Mode);
            writer.WriteSingle(PosX);
            writer.WriteSingle(PosY);
            writer.WriteSingle(VelX);
            writer.WriteSingle(VelY);
            writer.WriteSByte(LookX);
            writer.WriteSByte(LookY);
            writer.WriteSByte(TrueLookX);
            writer.WriteSByte(MoveX);
            writer.WriteSByte(MoveY);

            byte flags = 0;
            if (Grounded) flags |= 1 << 0;
            if (Ducking) flags |= 1 << 1;
            if (Dashing) flags |= 1 << 2;
            if (Shrunk) flags |= 1 << 3;
            if (GravityReversed) flags |= 1 << 4;
            if (IsShooting) flags |= 1 << 5;
            if (Locked) flags |= 1 << 6;
            writer.WriteByte(flags);

            writer.WriteInt32(WeaponId);
            writer.WriteInt32(AnimStateHash);
            writer.WriteSingle(AnimNormalizedTime);
        }

        public static PlayerSnapshotData ReadFrom(PacketReader reader)
        {
            PlayerSnapshotData s = new PlayerSnapshotData();
            s.TransitionId = reader.ReadUInt32();
            s.Sequence = reader.ReadUInt32();
            s.LastActionSeq = reader.ReadUInt32();
            s.Mode = (CoopPlayerMode)reader.ReadByte();
            s.PosX = reader.ReadSingle();
            s.PosY = reader.ReadSingle();
            s.VelX = reader.ReadSingle();
            s.VelY = reader.ReadSingle();
            s.LookX = reader.ReadSByte();
            s.LookY = reader.ReadSByte();
            s.TrueLookX = reader.ReadSByte();
            s.MoveX = reader.ReadSByte();
            s.MoveY = reader.ReadSByte();

            byte flags = reader.ReadByte();
            s.Grounded = (flags & (1 << 0)) != 0;
            s.Ducking = (flags & (1 << 1)) != 0;
            s.Dashing = (flags & (1 << 2)) != 0;
            s.Shrunk = (flags & (1 << 3)) != 0;
            s.GravityReversed = (flags & (1 << 4)) != 0;
            s.IsShooting = (flags & (1 << 5)) != 0;
            s.Locked = (flags & (1 << 6)) != 0;

            s.WeaponId = reader.ReadInt32();
            s.AnimStateHash = reader.ReadInt32();
            s.AnimNormalizedTime = reader.ReadSingle();
            return s;
        }
    }
}
