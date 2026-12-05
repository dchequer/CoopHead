using CoopHead.Core.Net;

namespace CoopHead.Core.Sync
{
    /// <summary>A discrete action in progress on the partner, owned by Ch 0 (docs/SYNC_CONTRACT.md section 6).</summary>
    public enum RemoteOverride : byte
    {
        None = 0,
        Parry,
        ParryHit,
        Ex,
        Super,
        Dead,
        Dash
    }

    /// <summary>What a snapshot may repair once per acknowledged action.</summary>
    public enum RemoteRepair : byte
    {
        Weapon = 0,
        Firing = 1
    }

    /// <summary>
    /// Explicit state of the partner's character on this PC (replaces v0.1's _suppressRemoteAnimUntil,
    /// HoldRemoteAnimForParry and the 0.3 s SnapshotRepairDelay timers).
    ///
    /// Ch 0 (PlayerActionEvent, ParryHit, PlayerHealthEvent) owns edge transitions and sets
    /// <see cref="ActiveOverride"/>. Ch 1 (PlayerSnapshot) owns position, look and locomotion animation; while an
    /// override is active it only moves the character. A snapshot may repair the weapon or firing state only
    /// when its LastActionSeq equals the last action applied here: lower means the snapshot is older than that
    /// action, higher means an action is still in flight on the reliable channel. Each repair kind is used at
    /// most once per acknowledged action, so a lasting disagreement can't toggle the gun every frame.
    /// </summary>
    public sealed class RemotePlayerState
    {
        private bool _weaponRepairUsed;
        private bool _firingRepairUsed;

        public uint LastAppliedActionSeq { get; private set; }
        public RemoteOverride ActiveOverride { get; private set; }

        /// <summary>Snapshots may drive the Animator only when no Ch 0 action is in progress.</summary>
        public bool SnapshotOwnsAnimator => ActiveOverride == RemoteOverride.None;

        /// <summary>Set when an override ends: the next snapshot must re-apply its animation state.</summary>
        public bool AnimatorNeedsResync { get; private set; }

        /// <summary>Partner action received in order on the reliable channel.</summary>
        public void ApplyAction(uint actionSeq, PlayerActionKind kind)
        {
            LastAppliedActionSeq = actionSeq;
            _weaponRepairUsed = false;
            _firingRepairUsed = false;
            switch (kind)
            {
                case PlayerActionKind.StartParry:
                    Begin(RemoteOverride.Parry);
                    break;
                case PlayerActionKind.StartEx:
                    Begin(RemoteOverride.Ex);
                    break;
                case PlayerActionKind.EndEx:
                    End(RemoteOverride.Ex);
                    break;
                case PlayerActionKind.StartSuper:
                    Begin(RemoteOverride.Super);
                    break;
                case PlayerActionKind.DashStart:
                    Begin(RemoteOverride.Dash);
                    break;
                case PlayerActionKind.EndSuper:
                    End(RemoteOverride.Super);
                    break;
            }
        }

        /// <summary>The game's parry controller left its Parrying state.</summary>
        public void ParryEnded() => End(RemoteOverride.Parry);

        /// <summary>The partner's motor finished (or refused) the dash it replayed.</summary>
        public void DashEnded() => End(RemoteOverride.Dash);

        /// <summary>A plane super finished without an explicit EndSuper event.</summary>
        public void SuperEnded() => End(RemoteOverride.Super);

        public void BeginParryHit() => Begin(RemoteOverride.ParryHit);

        public void EndParryHit() => End(RemoteOverride.ParryHit);

        public void SetDead(bool dead)
        {
            if (dead)
            {
                ActiveOverride = RemoteOverride.Dead;
            }
            else
            {
                End(RemoteOverride.Dead);
            }
        }

        /// <summary>
        /// True when this snapshot may repair <paramref name="kind"/> now: no override, the snapshot reflects the
        /// last applied action, and that repair hasn't been used for this action yet. Claims it.
        /// </summary>
        public bool TryClaimRepair(RemoteRepair kind, uint snapshotLastActionSeq)
        {
            if (ActiveOverride != RemoteOverride.None || snapshotLastActionSeq != LastAppliedActionSeq)
            {
                return false;
            }
            if (kind == RemoteRepair.Weapon)
            {
                if (_weaponRepairUsed) return false;
                _weaponRepairUsed = true;
                return true;
            }
            if (_firingRepairUsed) return false;
            _firingRepairUsed = true;
            return true;
        }

        /// <summary>The animation state was re-applied after an override ended.</summary>
        public void AnimatorResynced() => AnimatorNeedsResync = false;

        /// <summary>New scene: drop any in-progress action; sequence numbers keep counting for the session.</summary>
        public void ResetScene()
        {
            ActiveOverride = RemoteOverride.None;
            AnimatorNeedsResync = true;
        }

        /// <summary>New session.</summary>
        public void Reset()
        {
            ResetScene();
            LastAppliedActionSeq = 0;
            _weaponRepairUsed = false;
            _firingRepairUsed = false;
        }

        private void Begin(RemoteOverride over)
        {
            if (ActiveOverride == RemoteOverride.Dead && over != RemoteOverride.Dead)
            {
                return; // nothing overrides death until the partner is alive again
            }
            ActiveOverride = over;
        }

        private void End(RemoteOverride over)
        {
            if (ActiveOverride == over)
            {
                ActiveOverride = RemoteOverride.None;
                AnimatorNeedsResync = true;
            }
        }
    }
}
