using System;
using CoopHead.Core.Sync;
using Xunit;

namespace CoopHead.Tests
{
    // SyncScope is static: keep its tests in one non-parallel collection.
    [Collection("SyncScope")]
    public class CoreSyncTests
    {
        [Fact]
        public void SyncScope_CountsNestedScopesPerDomain()
        {
            SyncScope.ResetAll();
            Assert.False(SyncScope.IsActive(SyncDomain.Dialogue));

            using (SyncScope.Enter(SyncDomain.Dialogue))
            {
                Assert.True(SyncScope.IsActive(SyncDomain.Dialogue));
                Assert.False(SyncScope.IsActive(SyncDomain.Pause));
                using (SyncScope.Enter(SyncDomain.Dialogue))
                {
                    Assert.True(SyncScope.IsActive(SyncDomain.Dialogue));
                }
                Assert.True(SyncScope.IsActive(SyncDomain.Dialogue)); // outer scope still open
            }
            Assert.False(SyncScope.IsActive(SyncDomain.Dialogue));
        }

        [Fact]
        public void SyncScope_ClosesWhenTheBodyThrowsAndToleratesDoubleDispose()
        {
            SyncScope.ResetAll();
            Action body = () =>
            {
                using (SyncScope.Enter(SyncDomain.PlayerAction))
                {
                    throw new InvalidOperationException("boom");
                }
            };
            Assert.Throws<InvalidOperationException>(body);
            Assert.False(SyncScope.IsActive(SyncDomain.PlayerAction));

            SyncScope.Handle outer = SyncScope.Enter(SyncDomain.Scene);
            SyncScope.Handle inner = SyncScope.Enter(SyncDomain.Scene);
            inner.Dispose();
            inner.Dispose(); // second dispose must not close the outer scope
            Assert.True(SyncScope.IsActive(SyncDomain.Scene));
            outer.Dispose();
            Assert.False(SyncScope.IsActive(SyncDomain.Scene));
        }

        [Fact]
        public void SyncScope_ResetAllClearsLeakedScopes()
        {
            SyncScope.ResetAll();
            SyncScope.Enter(SyncDomain.SaveMutation); // leaked on purpose (e.g. a stopped coroutine)
            Assert.True(SyncScope.IsActive(SyncDomain.SaveMutation));
            SyncScope.ResetAll();
            Assert.False(SyncScope.IsActive(SyncDomain.SaveMutation));
        }

        [Fact]
        public void SceneFraming_PrefixesTransitionIdThatTheReaderSeesFirst()
        {
            Assert.True(SceneFraming.IsSceneScoped(CoopHead.Core.Net.PacketType.SceneTransitionExecute)); // 21
            Assert.True(SceneFraming.IsSceneScoped(CoopHead.Core.Net.PacketType.GuestHazardHit));         // 49
            Assert.True(SceneFraming.IsSceneScoped(CoopHead.Core.Net.PacketType.CameraState));            // 53
            Assert.False(SceneFraming.IsSceneScoped(CoopHead.Core.Net.PacketType.SaveSnapshotChunk));     // 10
            Assert.False(SceneFraming.IsSceneScoped(CoopHead.Core.Net.PacketType.HandshakeAck));          // 2
            Assert.False(SceneFraming.IsSceneScoped(CoopHead.Core.Net.PacketType.DebugStats));            // 60

            var payload = new CoopHead.Core.Net.PacketWriter();
            payload.WriteString("scene_level_slime");
            byte[] framed = SceneFraming.Prefix(0xA1B2C3D4u, payload.ToArray());

            var reader = new CoopHead.Core.Net.PacketReader(framed, 0, framed.Length);
            Assert.Equal(0xA1B2C3D4u, reader.ReadUInt32());
            Assert.Equal("scene_level_slime", reader.ReadString());
            Assert.Equal(0, reader.Remaining);

            byte[] empty = SceneFraming.Prefix(7, null);
            Assert.Equal(4, empty.Length);
            Assert.Equal(7u, new CoopHead.Core.Net.PacketReader(empty, 0, 4).ReadUInt32());
        }

        [Fact]
        public void TransitionFence_AcceptsOnlyTheCurrentSceneAndCountsDrops()
        {
            var host = new TransitionFence();
            var guest = new TransitionFence();
            Assert.Equal(0u, host.Current);

            uint first = host.Next();
            guest.Adopt(first);
            Assert.True(guest.Accept(first));

            uint second = host.Next();
            Assert.Equal(first + 1, second);
            guest.Adopt(second);
            Assert.False(guest.Accept(first));      // late packet from the previous scene
            Assert.False(guest.Accept(second + 1)); // packet from a scene we haven't entered
            Assert.True(guest.Accept(second));
            Assert.Equal(2, guest.Dropped);

            guest.Reset();
            Assert.Equal(0u, guest.Current);
            Assert.Equal(0, guest.Dropped);
        }

        [Fact]
        public void WorldWire_RoundTrips_SfxVfxForcesAndCamera()
        {
            var w = new CoopHead.Core.Net.PacketWriter();
            WorldWire.WriteSfx(w, new WorldSfxMessage { Op = CoopHead.Core.Net.WorldSfxOp.PlayLoop, Key = "frogs_fan_loop", IntArg = 2 });
            WorldWire.WriteVfx(w, new WorldVfxMessage { PrefabKey = "Effect/Dust", PosX = 12.5f, PosY = -3f, ScaleX = -1f, ScaleY = 1f, RotZ = 45f });
            WorldWire.WriteForces(w, new PlayerForcesState
            {
                GroundForce = 120f,
                AirForce = -35f,
                Forces = new[] { new ExternalForceItem { YAxis = true, Value = 85f } }
            });
            WorldWire.WriteCamera(w, new CameraStateData
            {
                PosX = 240f,
                PosY = 18f,
                OrthoSize = 360f,
                Locked = true,
                AutoScrolling = true,
                Left = -640f,
                Right = 1280f,
                Bottom = -360f,
                Top = 360f
            });

            byte[] bytes = w.ToArray();
            var r = new CoopHead.Core.Net.PacketReader(bytes, 0, bytes.Length);
            WorldSfxMessage sfx = WorldWire.ReadSfx(r);
            Assert.Equal(CoopHead.Core.Net.WorldSfxOp.PlayLoop, sfx.Op);
            Assert.Equal("frogs_fan_loop", sfx.Key);
            Assert.Equal(2, sfx.IntArg);

            WorldVfxMessage vfx = WorldWire.ReadVfx(r);
            Assert.Equal("Effect/Dust", vfx.PrefabKey);
            Assert.Equal(12.5f, vfx.PosX);
            Assert.Equal(-1f, vfx.ScaleX);
            Assert.Equal(45f, vfx.RotZ);

            PlayerForcesState forces = WorldWire.ReadForces(r);
            Assert.Equal(120f, forces.GroundForce);
            Assert.Equal(-35f, forces.AirForce);
            Assert.Single(forces.Forces);
            Assert.True(forces.Forces[0].YAxis);
            Assert.Equal(85f, forces.Forces[0].Value);

            CameraStateData cam = WorldWire.ReadCamera(r);
            Assert.Equal(240f, cam.PosX);
            Assert.Equal(360f, cam.OrthoSize);
            Assert.True(cam.Locked);
            Assert.True(cam.AutoScrolling);
            Assert.Equal(1280f, cam.Right);
            Assert.Equal(0, r.Remaining);
        }
    }
}
