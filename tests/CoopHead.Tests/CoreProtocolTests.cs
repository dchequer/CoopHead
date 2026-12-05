using System;
using System.Collections.Generic;
using CoopHead.Core.Net;
using CoopHead.Core.Save;
using Xunit;

namespace CoopHead.Tests
{
    public class CoreProtocolTests
    {
        [Fact]
        public void PacketIO_RoundTrips_AllPrimitivesAndSnapshots()
        {
            PlayerSnapshotData expected = new PlayerSnapshotData
            {
                TransitionId = 7,
                Sequence = 42,
                LastActionSeq = 1234,
                Mode = CoopPlayerMode.Plane,
                PosX = -123.5f,
                PosY = 77.25f,
                VelX = 12.5f,
                VelY = -4.25f,
                LookX = 0,
                LookY = 1,
                TrueLookX = -1,
                MoveX = 1,
                MoveY = 0,
                Grounded = false,
                Ducking = true,
                Dashing = false,
                Shrunk = true,
                GravityReversed = true,
                IsShooting = true,
                Locked = true,
                WeaponId = 1460621839,
                AnimStateHash = -991234,
                AnimNormalizedTime = 0.625f
            };

            PacketWriter writer = new PacketWriter();
            writer.WriteString("Hello CoopHead");
            writer.WriteUInt64(76561198000000001UL);
            expected.WriteTo(writer);

            byte[] raw = writer.ToArray();
            PacketReader reader = new PacketReader(raw, 0, raw.Length);

            Assert.Equal("Hello CoopHead", reader.ReadString());
            Assert.Equal(76561198000000001UL, reader.ReadUInt64());
            PlayerSnapshotData actual = PlayerSnapshotData.ReadFrom(reader);

            Assert.Equal(expected.TransitionId, actual.TransitionId);
            Assert.Equal(expected.Sequence, actual.Sequence);
            Assert.Equal(expected.LastActionSeq, actual.LastActionSeq);
            Assert.Equal(expected.Mode, actual.Mode);
            Assert.Equal(expected.PosX, actual.PosX);
            Assert.Equal(expected.PosY, actual.PosY);
            Assert.Equal(expected.VelX, actual.VelX);
            Assert.Equal(expected.VelY, actual.VelY);
            Assert.Equal(expected.LookX, actual.LookX);
            Assert.Equal(expected.LookY, actual.LookY);
            Assert.Equal(expected.TrueLookX, actual.TrueLookX);
            Assert.Equal(expected.MoveX, actual.MoveX);
            Assert.Equal(expected.MoveY, actual.MoveY);
            Assert.Equal(expected.Grounded, actual.Grounded);
            Assert.Equal(expected.Ducking, actual.Ducking);
            Assert.Equal(expected.Dashing, actual.Dashing);
            Assert.Equal(expected.Shrunk, actual.Shrunk);
            Assert.Equal(expected.GravityReversed, actual.GravityReversed);
            Assert.Equal(expected.IsShooting, actual.IsShooting);
            Assert.Equal(expected.Locked, actual.Locked);
            Assert.Equal(expected.WeaponId, actual.WeaponId);
            Assert.Equal(expected.AnimStateHash, actual.AnimStateHash);
            Assert.Equal(expected.AnimNormalizedTime, actual.AnimNormalizedTime);
            Assert.Equal(0, reader.Remaining);
        }

        [Fact]
        public void LocalUdpTransport_DeliversReliableOrderedPackets_EvenWithPacketLoss()
        {
            // Ephemeral high ports unlikely to collide
            int hostPort = 39155;
            int guestPort = 39156;

            using var host = new LocalUdpTransport(true, hostPort, guestPort);
            using var guest = new LocalUdpTransport(false, guestPort, hostPort);

            host.Host("test");
            guest.Join("127.0.0.1");
            host.SimulatedDropRate = 0.25;
            guest.SimulatedDropRate = 0.25;

            var received = new List<int>();
            for (int i = 0; i < 20; i++)
            {
                var w = new PacketWriter();
                w.WriteInt32(i);
                host.Send(PacketType.ShopPurchase, w.ToArray(), SendMode.Reliable);
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (received.Count < 20 && sw.ElapsedMilliseconds < 4000)
            {
                host.Poll((_, __) => { });
                guest.Poll((type, reader) =>
                {
                    if (type == PacketType.ShopPurchase)
                    {
                        received.Add(reader.ReadInt32());
                    }
                });
                Thread.Sleep(15);
            }

            Assert.Equal(Enumerable.Range(0, 20).ToList(), received);
        }

        [Fact]
        public void SnapshotInterpolator_InterpolatesSmoothlyAndIgnoresStale()
        {
            var interp = new SnapshotInterpolator(interpolationDelaySec: 0.05, maxExtrapolationSec: 0.08);

            interp.Push(new PlayerSnapshotData { Sequence = 1, Mode = CoopPlayerMode.Level, PosX = 0f, PosY = 10f }, 1.00);
            interp.Push(new PlayerSnapshotData { Sequence = 3, Mode = CoopPlayerMode.Level, PosX = 100f, PosY = 20f }, 1.10);
            // Out-of-order older packet should be ignored
            interp.Push(new PlayerSnapshotData { Sequence = 2, Mode = CoopPlayerMode.Level, PosX = 999f, PosY = 999f }, 1.11);

            // Render time at t=1.10 => 1.10 - 0.05 = 1.05 (halfway between 1.00 and 1.10)
            bool ok = interp.TrySample(1.10, out var sampled);
            Assert.True(ok);
            Assert.InRange(sampled.PosX, 49.9f, 50.1f);
            Assert.InRange(sampled.PosY, 14.9f, 15.1f);
        }

        [Fact]
        public void ChunkTransferAndAssembler_ReassemblesMultiChunkUtf8Json()
        {
            string payload = new string('A', 20000) + "\"emoji\":\"☕\"";
            var chunks = ChunkTransferBuilder.SplitString(payload, CoopProtocol.MaxSaveChunkBytes);
            Assert.True(chunks.Count >= 2);

            var assembler = new ChunkAssembler();
            string? result = null;
            // Deliver out of order (last chunk first)
            for (int i = chunks.Count - 1; i >= 0; i--)
            {
                bool done = assembler.AddChunk(7, i, chunks.Count, chunks[i], out result);
                Assert.Equal(i == 0, done);
            }

            Assert.Equal(payload, result);
        }

        [Fact]
        public void ShopWalletRules_OnlyBuyerPaysAndUnlocks()
        {
            var buyerUnlocks = new List<int> { 100 };
            var partnerUnlocks = new List<int> { 100 };
            int buyerMoney = 5;
            int partnerMoney = 5;

            Assert.True(ShopWalletRules.TryPurchase(buyerUnlocks, ref buyerMoney, 200, 4));

            Assert.Contains(200, buyerUnlocks);
            Assert.DoesNotContain(200, partnerUnlocks);
            Assert.Equal(1, buyerMoney);
            Assert.Equal(5, partnerMoney);
        }

        [Fact]
        public void ShopWalletRules_RejectsOwnedItemsAndInsufficientMoney()
        {
            var unlocks = new List<int> { 100 };
            int money = 3;

            Assert.False(ShopWalletRules.TryPurchase(unlocks, ref money, 100, 1)); // already owned
            Assert.False(ShopWalletRules.TryPurchase(unlocks, ref money, 200, 4)); // too expensive
            Assert.Equal(3, money);
            Assert.Single(unlocks);
        }

        [Fact]
        public void PacketTypes_HaveUniqueWireValues_IncludingMapEquipAndParryPackets()
        {
            PacketType[] values = (PacketType[])Enum.GetValues(typeof(PacketType));
            var wireBytes = new HashSet<byte>();
            foreach (PacketType pt in values)
            {
                Assert.True(wireBytes.Add((byte)pt), "Duplicate wire byte for " + pt);
            }

            Assert.Equal(24, (byte)PacketType.EquipStateChanged);
            Assert.Equal(25, (byte)PacketType.MapInteractiveActivated);
            Assert.Equal(26, (byte)PacketType.MapStartUIAction);
            Assert.Equal(27, (byte)PacketType.DialogueAction);
            Assert.Equal(35, (byte)PacketType.ParryHit);

            // v11 keeps existing IDs, renames 22/29 to SceneReady/SceneGo, and adds WorldSfx..CameraState (50-53).
            Assert.Equal(15, CoopProtocol.Version);
            Assert.Equal(16, (byte)PacketType.WorldTriggerRequest);
            Assert.Equal(22, (byte)PacketType.SceneReady);
            Assert.Equal(29, (byte)PacketType.SceneGo);
            Assert.Equal(30, (byte)PacketType.PlayerSnapshot);
            Assert.Equal(36, (byte)PacketType.EquipCardInput);
            Assert.Equal(37, (byte)PacketType.ScoreContribution);
            Assert.Equal(46, (byte)PacketType.LevelOutcome);
            Assert.Equal(47, (byte)PacketType.EntitySpawnDestroy);
            Assert.Equal(48, (byte)PacketType.EntityStateBatch);
            Assert.Equal(49, (byte)PacketType.GuestHazardHit);
            Assert.Equal(50, (byte)PacketType.WorldSfx);
            Assert.Equal(51, (byte)PacketType.WorldVfx);
            Assert.Equal(52, (byte)PacketType.PlayerForces);
            Assert.Equal(53, (byte)PacketType.CameraState);
            Assert.Equal(60, (byte)PacketType.DebugStats);

            // Phase 3 typed UI intents: these enum values are on the wire.
            Assert.Equal(2, (byte)ShopSelectionAction.Exit);
            Assert.Equal(1, (byte)EquipCardOp.ButtonMask);
            Assert.Equal(2, (byte)EquipCardOp.Ready);
            Assert.Equal(1, (byte)WorldTriggerKind.TutorialExitDoor);
            Assert.Equal(4, (byte)HandshakeRejectReason.HostInGame);
        }

        [Fact]
        public void MapAndParryPayloads_RoundTripCleanly()
        {
            var writer = new PacketWriter(128);
            writer.WriteByte((byte)PacketType.MapInteractiveActivated);
            writer.WriteByte(1);
            writer.WriteString("MapLevelLoader");
            writer.WriteString("elder_kettle_trigger");
            writer.WriteSingle(-14.25f);
            writer.WriteSingle(8.75f);
            writer.WriteByte(2);

            writer.WriteByte((byte)PacketType.MapStartUIAction);
            writer.WriteByte(1);
            writer.WriteInt32(-1);
            writer.WriteByte(0);

            writer.WriteByte((byte)PacketType.DialogueAction);
            writer.WriteByte(3);
            writer.WriteInt32(2);

            writer.WriteByte((byte)PacketType.ParryHit);
            writer.WriteByte(0);
            writer.WriteByte(0x03);
            writer.WriteSingle(0.185f);
            writer.WriteString("PinkSlimeOrb");
            writer.WriteSingle(120.5f);
            writer.WriteSingle(-42.0f);

            byte[] raw = writer.ToArray();
            var reader = new PacketReader(raw, 0, raw.Length);

            Assert.Equal((byte)PacketType.MapInteractiveActivated, reader.ReadByte());
            Assert.Equal(1, reader.ReadByte());
            Assert.Equal("MapLevelLoader", reader.ReadString());
            Assert.Equal("elder_kettle_trigger", reader.ReadString());
            Assert.Equal(-14.25f, reader.ReadSingle());
            Assert.Equal(8.75f, reader.ReadSingle());
            Assert.Equal(2, reader.ReadByte());

            Assert.Equal((byte)PacketType.MapStartUIAction, reader.ReadByte());
            Assert.Equal(1, reader.ReadByte());
            Assert.Equal(-1, reader.ReadInt32());
            Assert.Equal(0, reader.ReadByte());

            Assert.Equal((byte)PacketType.DialogueAction, reader.ReadByte());
            Assert.Equal(3, reader.ReadByte());
            Assert.Equal(2, reader.ReadInt32());

            Assert.Equal((byte)PacketType.ParryHit, reader.ReadByte());
            Assert.Equal(0, reader.ReadByte());
            Assert.Equal(0x03, reader.ReadByte());
            Assert.Equal(0.185f, reader.ReadSingle());
            Assert.Equal("PinkSlimeOrb", reader.ReadString());
            Assert.Equal(120.5f, reader.ReadSingle());
            Assert.Equal(-42.0f, reader.ReadSingle());
        }

        [Fact]
        public void WorldWire_RoundTrips_SfxFadeAndNonFadeMessages()
        {
            var play = new CoopHead.Core.Sync.WorldSfxMessage
            {
                Op = WorldSfxOp.PlayLoop,
                Key = "flower_boomerang_1",
                IntArg = 0
            };
            var fade = new CoopHead.Core.Sync.WorldSfxMessage
            {
                Op = WorldSfxOp.FadeSfxVolume,
                Key = "flower_boomerang_1",
                FloatA = -1f,
                FloatB = 0f,
                FloatC = 3f
            };
            var fadeLinear = new CoopHead.Core.Sync.WorldSfxMessage
            {
                Op = WorldSfxOp.FadeSfxVolumeLinear,
                Key = "custom_loop",
                FloatA = 0.8f,
                FloatB = 0.1f,
                FloatC = 1.5f
            };
            var bgmPitch = new CoopHead.Core.Sync.WorldSfxMessage
            {
                Op = WorldSfxOp.ChangeBgmPitch,
                Key = string.Empty,
                FloatA = 0.5f,
                FloatB = 0.25f
            };
            var pan = new CoopHead.Core.Sync.WorldSfxMessage
            {
                Op = WorldSfxOp.Pan,
                Key = "chess_cannon",
                FloatA = -0.75f
            };
            var stopBgm = new CoopHead.Core.Sync.WorldSfxMessage
            {
                Op = WorldSfxOp.StopBgm,
                Key = string.Empty
            };

            var w = new PacketWriter(128);
            CoopHead.Core.Sync.WorldWire.WriteSfx(w, play);
            CoopHead.Core.Sync.WorldWire.WriteSfx(w, fade);
            CoopHead.Core.Sync.WorldWire.WriteSfx(w, fadeLinear);
            CoopHead.Core.Sync.WorldWire.WriteSfx(w, bgmPitch);
            CoopHead.Core.Sync.WorldWire.WriteSfx(w, pan);
            CoopHead.Core.Sync.WorldWire.WriteSfx(w, stopBgm);

            byte[] raw = w.ToArray();
            var r = new PacketReader(raw, 0, raw.Length);

            var outPlay = CoopHead.Core.Sync.WorldWire.ReadSfx(r);
            Assert.Equal(WorldSfxOp.PlayLoop, outPlay.Op);
            Assert.Equal("flower_boomerang_1", outPlay.Key);

            var outFade = CoopHead.Core.Sync.WorldWire.ReadSfx(r);
            Assert.Equal(WorldSfxOp.FadeSfxVolume, outFade.Op);
            Assert.Equal("flower_boomerang_1", outFade.Key);
            Assert.Equal(-1f, outFade.FloatA);
            Assert.Equal(0f, outFade.FloatB);
            Assert.Equal(3f, outFade.FloatC);

            var outLinear = CoopHead.Core.Sync.WorldWire.ReadSfx(r);
            Assert.Equal(WorldSfxOp.FadeSfxVolumeLinear, outLinear.Op);
            Assert.Equal("custom_loop", outLinear.Key);
            Assert.Equal(0.8f, outLinear.FloatA);
            Assert.Equal(0.1f, outLinear.FloatB);
            Assert.Equal(1.5f, outLinear.FloatC);

            var outPitch = CoopHead.Core.Sync.WorldWire.ReadSfx(r);
            Assert.Equal(WorldSfxOp.ChangeBgmPitch, outPitch.Op);
            Assert.Equal(0.5f, outPitch.FloatA);
            Assert.Equal(0.25f, outPitch.FloatB);

            var outPan = CoopHead.Core.Sync.WorldWire.ReadSfx(r);
            Assert.Equal(WorldSfxOp.Pan, outPan.Op);
            Assert.Equal("chess_cannon", outPan.Key);
            Assert.Equal(-0.75f, outPan.FloatA);

            var outStopBgm = CoopHead.Core.Sync.WorldWire.ReadSfx(r);
            Assert.Equal(WorldSfxOp.StopBgm, outStopBgm.Op);
            Assert.Equal(0, r.Remaining);
        }
    }
}
