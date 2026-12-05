using CoopHead.Core.Net;
using CoopHead.Core.Sync;
using Xunit;

namespace CoopHead.Tests
{
    public class RemotePlayerStateTests
    {
        [Fact]
        public void Overrides_FollowStartAndEndActions()
        {
            var s = new RemotePlayerState();
            Assert.True(s.SnapshotOwnsAnimator);

            s.ApplyAction(1, PlayerActionKind.StartEx);
            Assert.Equal(RemoteOverride.Ex, s.ActiveOverride);
            Assert.False(s.SnapshotOwnsAnimator);

            s.ApplyAction(2, PlayerActionKind.FireEx); // not an edge: keeps the override
            Assert.Equal(RemoteOverride.Ex, s.ActiveOverride);

            s.ApplyAction(3, PlayerActionKind.EndEx);
            Assert.Equal(RemoteOverride.None, s.ActiveOverride);
            Assert.True(s.AnimatorNeedsResync);
            s.AnimatorResynced();
            Assert.False(s.AnimatorNeedsResync);

            s.ApplyAction(4, PlayerActionKind.StartSuper);
            s.ApplyAction(5, PlayerActionKind.EndEx); // ending a different override changes nothing
            Assert.Equal(RemoteOverride.Super, s.ActiveOverride);
            s.ApplyAction(6, PlayerActionKind.EndSuper);
            Assert.Equal(RemoteOverride.None, s.ActiveOverride);

            s.ApplyAction(7, PlayerActionKind.StartSuper);
            Assert.Equal(RemoteOverride.Super, s.ActiveOverride);
            s.SuperEnded();
            Assert.Equal(RemoteOverride.None, s.ActiveOverride);
        }

        [Fact]
        public void Parry_EndsWhenTheGameSaysSoAndParryHitIsItsOwnOverride()
        {
            var s = new RemotePlayerState();
            s.ApplyAction(1, PlayerActionKind.StartParry);
            Assert.Equal(RemoteOverride.Parry, s.ActiveOverride);

            s.BeginParryHit();
            Assert.Equal(RemoteOverride.ParryHit, s.ActiveOverride);
            s.ParryEnded(); // parry controller already left Parrying: must not cut the hit short
            Assert.Equal(RemoteOverride.ParryHit, s.ActiveOverride);
            s.EndParryHit();
            Assert.Equal(RemoteOverride.None, s.ActiveOverride);
        }

        [Fact]
        public void Dash_IsAnOverrideUntilTheMotorFinishes()
        {
            var s = new RemotePlayerState();
            s.ApplyAction(1, PlayerActionKind.DashStart);
            Assert.Equal(RemoteOverride.Dash, s.ActiveOverride);
            Assert.False(s.SnapshotOwnsAnimator);
            s.DashEnded();
            Assert.Equal(RemoteOverride.None, s.ActiveOverride);
            Assert.True(s.AnimatorNeedsResync);
        }

        [Fact]
        public void Death_BlocksOtherOverridesUntilAlive()
        {
            var s = new RemotePlayerState();
            s.SetDead(true);
            s.ApplyAction(1, PlayerActionKind.StartParry); // ghost parry inputs don't override death
            Assert.Equal(RemoteOverride.Dead, s.ActiveOverride);
            s.SetDead(false);
            Assert.Equal(RemoteOverride.None, s.ActiveOverride);
        }

        [Fact]
        public void Repairs_OnlyForTheAcknowledgedActionAndOncePerKind()
        {
            var s = new RemotePlayerState();
            s.ApplyAction(7, PlayerActionKind.StartBasic);

            Assert.False(s.TryClaimRepair(RemoteRepair.Firing, 6)); // snapshot older than the action
            Assert.False(s.TryClaimRepair(RemoteRepair.Firing, 8)); // action 8 still in flight
            Assert.True(s.TryClaimRepair(RemoteRepair.Firing, 7));
            Assert.False(s.TryClaimRepair(RemoteRepair.Firing, 7)); // once per action: no toggling
            Assert.True(s.TryClaimRepair(RemoteRepair.Weapon, 7));  // the other kind is independent

            s.ApplyAction(8, PlayerActionKind.EndBasic);
            Assert.True(s.TryClaimRepair(RemoteRepair.Firing, 8)); // a new action re-arms repairs

            s.ApplyAction(9, PlayerActionKind.StartEx);
            Assert.False(s.TryClaimRepair(RemoteRepair.Weapon, 9)); // never during an override
        }

        [Fact]
        public void Reset_ClearsSceneStateAndSession()
        {
            var s = new RemotePlayerState();
            s.ApplyAction(3, PlayerActionKind.StartSuper);
            s.ResetScene();
            Assert.Equal(RemoteOverride.None, s.ActiveOverride);
            Assert.Equal(3u, s.LastAppliedActionSeq); // sequence keeps counting within a session
            s.Reset();
            Assert.Equal(0u, s.LastAppliedActionSeq);
        }
    }
}
