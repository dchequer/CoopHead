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
        public void BossTargetQueue_KeepsFifoOrderAcrossBursts()
        {
            var q = new BossTargetQueue();
            q.Reset(transitionId: 3);
            q.Enqueue(3, stateIndex: 0, seq: 0, target: 1);
            q.Enqueue(3, 0, 1, 0);
            q.Enqueue(3, 0, 2, 1);

            Assert.True(q.TryDequeue(3, 0, out byte a));
            Assert.True(q.TryDequeue(3, 0, out byte b));
            Assert.True(q.TryDequeue(3, 0, out byte c));
            Assert.Equal(new byte[] { 1, 0, 1 }, new[] { a, b, c });
            Assert.Equal(0, q.Underflows);
            Assert.Equal(0, q.Skipped);
        }

        [Fact]
        public void BossTargetQueue_SkipsOldPhasesAndHoldsFuturePhases()
        {
            var q = new BossTargetQueue();
            q.Reset(1);
            q.Enqueue(1, stateIndex: 0, seq: 0, target: 1);
            q.Enqueue(1, 0, 1, 1);
            q.Enqueue(1, 2, 2, 0);

            // The guest's boss has already reached phase 1: phase-0 targets are stale.
            Assert.False(q.TryDequeue(1, 1, out _));
            Assert.Equal(2, q.Skipped);
            Assert.Equal(1, q.Underflows);
            Assert.Equal(1, q.Count); // the phase-2 target waits

            Assert.True(q.TryDequeue(1, 2, out byte target));
            Assert.Equal(0, target);
        }

        [Fact]
        public void BossTargetQueue_IgnoresOtherTransitionsAndCountsSequenceGaps()
        {
            var q = new BossTargetQueue();
            q.Reset(5);
            q.Enqueue(4, 0, 0, 1); // previous scene: ignored
            Assert.Equal(0, q.Count);
            Assert.Equal(1, q.Skipped);

            q.Enqueue(5, 0, 0, 1);
            q.Enqueue(5, 0, 3, 0); // seq 1 and 2 never arrived
            Assert.Equal(3, q.Skipped);

            Assert.False(q.TryDequeue(4, 0, out _)); // asked for the wrong scene
            Assert.Equal(1, q.Underflows);

            q.Reset(6); // leaving the scene drops what was queued
            Assert.Equal(0, q.Count);
            Assert.Equal(5, q.Skipped);
        }
    }
}
