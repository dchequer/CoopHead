using CoopHead.Core.Sync;
using System.Collections.Generic;
using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    public sealed class PlayerSyncController : MonoBehaviour
    {
        private readonly SnapshotInterpolator _interpolator = new SnapshotInterpolator(0.045, 0.08);
        private readonly Dictionary<PlayerId, PlayerDeathEffect> _activeDeathEffects = new Dictionary<PlayerId, PlayerDeathEffect>();

        private CoopSessionManager _session;
        private uint _outboundSeq = 1;
        private Vector2 _lastLocalPos;
        private bool _hasLastLocalPos;
        private int _lastAppliedAnimHash;
        private Vector2 _remoteGhostTargetPos;
        private bool _hasRemoteGhostPos;
        private float _nextGhostSendTime;
        private float _suppressRemoteAnimUntil;
        private int _activeRemoteParryHitPauses;

        public static PlayerSyncController Instance { get; private set; }
        public bool IsInRemoteParryHitPause => _activeRemoteParryHitPauses > 0;

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
            _session.RegisterHandler(PacketType.PlayerSnapshot, OnRemoteSnapshot);
            _session.RegisterHandler(PacketType.PlayerActionEvent, OnRemoteActionEvent);
            _session.RegisterHandler(PacketType.PlayerHealthEvent, OnRemoteHealthEvent);
            _session.RegisterHandler(PacketType.PlayerRevived, OnRemotePlayerRevived);
            _session.RegisterHandler(PacketType.GhostPosition, OnRemoteGhostPosition);
            _session.RegisterHandler(PacketType.ParryHit, OnRemoteParryHit);
            _session.OnSessionEnded += OnSessionEnded;
        }

        public void ResetSceneState()
        {
            StopAllCoroutines();
            ReleaseAnyRemoteParryPause();
            _activeDeathEffects.Clear();
            _hasRemoteGhostPos = false;
            _hasLastLocalPos = false;
            _lastAppliedAnimHash = 0;
            _suppressRemoteAnimUntil = 0f;
        }

        public void RegisterDeathEffect(PlayerDeathEffect effect, PlayerId id)
        {
            if (effect != null)
            {
                _activeDeathEffects[id] = effect;
            }
        }

        public void UnregisterDeathEffect(PlayerDeathEffect effect)
        {
            if (effect == null)
            {
                return;
            }
            List<PlayerId> toRemove = null;
            foreach (KeyValuePair<PlayerId, PlayerDeathEffect> kv in _activeDeathEffects)
            {
                if (kv.Value == effect || kv.Value == null)
                {
                    if (toRemove == null) toRemove = new List<PlayerId>();
                    toRemove.Add(kv.Key);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _activeDeathEffects.Remove(toRemove[i]);
                }
            }
        }

        private void OnSessionEnded(string reason)
        {
            StopAllCoroutines();
            ReleaseAnyRemoteParryPause();
            _interpolator.Clear();
            _activeDeathEffects.Clear();
            _hasLastLocalPos = false;
            _hasRemoteGhostPos = false;
            _suppressRemoteAnimUntil = 0f;
        }

        private void ReleaseAnyRemoteParryPause()
        {
            if (_activeRemoteParryHitPauses > 0)
            {
                _activeRemoteParryHitPauses = 0;
                if (PauseManager.state == PauseManager.State.Paused && !IsAnyPauseMenuOpen())
                {
                    PauseManager.Unpause();
                }
            }
        }

        private static bool IsAnyPauseMenuOpen()
        {
            if (AbstractEquipUI.Current != null && AbstractEquipUI.Current.state == AbstractPauseGUI.State.Paused)
            {
                return true;
            }
            AbstractPauseGUI[] guis = FindObjectsOfType<AbstractPauseGUI>();
            for (int i = 0; i < guis.Length; i++)
            {
                if (guis[i] != null && guis[i].state == AbstractPauseGUI.State.Paused)
                {
                    return true;
                }
            }
            return false;
        }

        private void FixedUpdate()
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }

            SendLocalLevelOrPlaneSnapshot();
        }

        private void Update()
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }

            if (Map.Current != null && Level.Current == null)
            {
                SendLocalMapSnapshot();
            }

            SendLocalGhostPositionIfDead();
            ApplyRemoteSnapshot();
            ApplyRemoteGhostPosition();
            WatchForStuckPlayers();
        }

        // ---- Stuck-player watchdog ----
        // The game freezes a player during a parry by disabling its Animator (LevelPlayerAnimationController
        // .OnParryPause) and only re-enables it in OnParryAnimEnd/OnUnpaused. When a networked parry, death or
        // revive interrupts that sequence the character stayed frozen in one pose until a super reset it.
        private const float StuckAnimatorSec = 1.0f;
        private const float AliveSnapshotGraceSec = 1.0f;
        private readonly float[] _animatorOffSince = { -1f, -1f };
        private float _lastRemoteSnapshotRecv = -10f;
        private float _remoteDeadSince = -1f;

        private void WatchForStuckPlayers()
        {
            if (Level.Current == null || !Level.Current.PlayersCreated)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            bool gamePaused = PauseManager.state == PauseManager.State.Paused || Time.timeScale == 0f || Level.Current.Ending;

            for (int i = 0; i < 2; i++)
            {
                PlayerId id = i == 0 ? PlayerId.PlayerOne : PlayerId.PlayerTwo;
                LevelPlayerController lc = PlayerManager.GetPlayer(id) as LevelPlayerController;
                Animator anim = lc != null && lc.animationController != null ? lc.animationController.animator : null;
                bool frozen = anim != null && !anim.enabled && !lc.IsDead && !gamePaused
                    && _activeRemoteParryHitPauses == 0 && now >= _suppressRemoteAnimUntil;
                if (!frozen)
                {
                    _animatorOffSince[i] = -1f;
                    continue;
                }
                if (_animatorOffSince[i] < 0f)
                {
                    _animatorOffSince[i] = now;
                }
                else if (now - _animatorOffSince[i] >= StuckAnimatorSec)
                {
                    _session.Log?.LogWarning("Unsticking " + id + ": animator was frozen for " + StuckAnimatorSec + " s (interrupted parry).");
                    lc.animationController.ResumeNormanAnim();
                    if (id == _session.RemotePlayerId)
                    {
                        _lastAppliedAnimHash = 0;
                    }
                    _animatorOffSince[i] = -1f;
                }
            }

            // The partner only sends level snapshots while alive on their own PC. If they keep arriving long
            // after we marked the partner dead, we missed the revive: bring them back here as well.
            AbstractPlayerController remote = PlayerManager.GetPlayer(_session.RemotePlayerId);
            if (remote == null || !remote.IsDead)
            {
                _remoteDeadSince = -1f;
                return;
            }
            if (_remoteDeadSince < 0f)
            {
                _remoteDeadSince = now;
            }
            bool freshSnapshots = now - _lastRemoteSnapshotRecv < 0.25f;
            if (freshSnapshots && _lastRemoteSnapshotRecv - _remoteDeadSince >= AliveSnapshotGraceSec)
            {
                _session.Log?.LogWarning("Partner is alive on their PC but dead here; forcing the revive locally.");
                SyncScope.Handle actionScope = SyncScope.Enter(SyncDomain.PlayerAction);
                try
                {
                    ForceCompletePlayerRevive(remote, remote.transform.position, triggerAnim: false);
                }
                finally
                {
                    actionScope.Dispose();
                }
                _hasRemoteGhostPos = false;
                _lastAppliedAnimHash = 0;
                _remoteDeadSince = -1f;
            }
        }

        /// <summary>F9 panel "Unstick": immediately applies the watchdog fixes to both players.</summary>
        public void UnstickPlayersNow()
        {
            for (int i = 0; i < 2; i++)
            {
                LevelPlayerController lc = PlayerManager.GetPlayer(i == 0 ? PlayerId.PlayerOne : PlayerId.PlayerTwo) as LevelPlayerController;
                if (lc != null && !lc.IsDead && lc.animationController != null)
                {
                    lc.animationController.ResumeNormanAnim();
                }
            }
            _lastAppliedAnimHash = 0;
            _suppressRemoteAnimUntil = 0f;
            ReleaseAnyRemoteParryPause();
            _session.Log?.LogInfo("Unstick requested from the F9 panel.");
        }

        private void SendLocalLevelOrPlaneSnapshot()
        {
            if (Level.Current == null || !Level.Current.PlayersCreated)
            {
                return;
            }

            AbstractPlayerController local = PlayerManager.GetPlayer(_session.LocalPlayerId);
            if (local == null || local.IsDead)
            {
                _hasLastLocalPos = false;
                return;
            }

            Vector2 pos = local.transform.position;
            Vector2 vel = _hasLastLocalPos ? (pos - _lastLocalPos) / Mathf.Max(0.001f, Time.fixedDeltaTime) : Vector2.zero;
            _lastLocalPos = pos;
            _hasLastLocalPos = true;

            PlayerSnapshotData snap = new PlayerSnapshotData
            {
                TransitionId = _session.Fence.Current,
                Sequence = _outboundSeq++,
                PosX = pos.x,
                PosY = pos.y,
                VelX = vel.x,
                VelY = vel.y
            };

            if (local is LevelPlayerController lc)
            {
                snap.Mode = CoopPlayerMode.Level;
                snap.LookX = (sbyte)lc.motor.LookDirection.x;
                snap.LookY = (sbyte)lc.motor.LookDirection.y;
                int trueX = lc.motor.TrueLookDirection.x;
                if (trueX == 0)
                {
                    trueX = lc.transform.localScale.x >= 0f ? 1 : -1;
                }
                snap.TrueLookX = (sbyte)trueX;
                snap.MoveX = (sbyte)lc.motor.MoveDirection.x;
                snap.MoveY = (sbyte)lc.motor.MoveDirection.y;
                snap.Grounded = lc.motor.Grounded;
                snap.Ducking = lc.Ducking;
                snap.Dashing = lc.motor.Dashing;
                snap.Locked = lc.motor.Locked;
                snap.GravityReversed = lc.motor.GravityReversed;
                snap.IsShooting = lc.weaponManager.IsShooting;
                if (GameAccess.LevelWeaponCurrent?.GetValue(lc.weaponManager) is Weapon lw)
                {
                    snap.WeaponId = (int)lw;
                }

                Animator anim = lc.animationController != null ? lc.animationController.animator : lc.animator;
                if (anim != null && anim.runtimeAnimatorController != null)
                {
                    AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
                    snap.AnimStateHash = info.shortNameHash;
                    snap.AnimNormalizedTime = info.normalizedTime;
                }
            }
            else if (local is PlanePlayerController pc)
            {
                snap.Mode = CoopPlayerMode.Plane;
                snap.MoveX = (sbyte)pc.motor.MoveDirection.x;
                snap.MoveY = (sbyte)pc.motor.MoveDirection.y;
                snap.Shrunk = pc.Shrunk;
                snap.IsShooting = pc.weaponManager.IsShooting;
                if (GameAccess.PlaneWeaponCurrent?.GetValue(pc.weaponManager) is Weapon pw)
                {
                    snap.WeaponId = (int)pw;
                }

                Animator anim = pc.animationController != null ? pc.animationController.animator : pc.animator;
                if (anim != null && anim.runtimeAnimatorController != null)
                {
                    AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
                    snap.AnimStateHash = info.shortNameHash;
                    snap.AnimNormalizedTime = info.normalizedTime;
                }
            }
            else
            {
                return;
            }

            PacketWriter w = new PacketWriter(64);
            snap.WriteTo(w);
            _session.Send(PacketType.PlayerSnapshot, w, SendMode.Unreliable);
        }

        private void SendLocalMapSnapshot()
        {
            MapPlayerController localMapPlayer = FindMapPlayer(_session.LocalPlayerId);
            if (localMapPlayer == null)
            {
                return;
            }

            Vector2 pos = localMapPlayer.transform.position;
            Vector2 vel = localMapPlayer.motor != null ? localMapPlayer.motor.velocity : Vector2.zero;

            sbyte moveX = 0;
            sbyte moveY = 0;
            bool isWalking = false;
            if (localMapPlayer.animationController != null)
            {
                if (GameAccess.MapAnimAxis?.GetValue(localMapPlayer.animationController) is Trilean2 axis)
                {
                    moveX = (sbyte)axis.x;
                    moveY = (sbyte)axis.y;
                }
                if (GameAccess.MapAnimState?.GetValue(localMapPlayer.animationController) is MapPlayerAnimationController.State animState)
                {
                    isWalking = animState == MapPlayerAnimationController.State.Walk;
                }
                else
                {
                    isWalking = vel.sqrMagnitude > 0.01f;
                }
            }
            if (moveX == 0 && Mathf.Abs(vel.x) > 0.05f) moveX = vel.x > 0f ? (sbyte)1 : (sbyte)-1;
            if (moveY == 0 && Mathf.Abs(vel.y) > 0.05f) moveY = vel.y > 0f ? (sbyte)1 : (sbyte)-1;

            PlayerSnapshotData snap = new PlayerSnapshotData
            {
                TransitionId = _session.Fence.Current,
                Sequence = _outboundSeq++,
                Mode = CoopPlayerMode.Map,
                PosX = pos.x,
                PosY = pos.y,
                VelX = vel.x,
                VelY = vel.y,
                MoveX = moveX,
                MoveY = moveY,
                Grounded = isWalking
            };

            Animator anim = localMapPlayer.animationController != null ? localMapPlayer.animationController.animator : localMapPlayer.animator;
            if (anim != null && anim.runtimeAnimatorController != null)
            {
                AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
                snap.AnimStateHash = info.shortNameHash;
                snap.AnimNormalizedTime = info.normalizedTime;
            }

            PacketWriter w = new PacketWriter(64);
            snap.WriteTo(w);
            _session.Send(PacketType.PlayerSnapshot, w, SendMode.Unreliable);
        }

        private void SendLocalGhostPositionIfDead()
        {
            if (Level.Current == null || Time.realtimeSinceStartup < _nextGhostSendTime)
            {
                return;
            }

            PlayerDeathEffect localEffect = GetDeathEffect(_session.LocalPlayerId);
            if (localEffect != null)
            {
                _nextGhostSendTime = Time.realtimeSinceStartup + 0.035f;
                SendGhostPosition(localEffect.transform.position);
            }
        }

        private void ApplyRemoteSnapshot()
        {
            if (!_interpolator.TrySample(Time.realtimeSinceStartup, out PlayerSnapshotData snap))
            {
                return;
            }

            if (snap.Mode == CoopPlayerMode.Map && Map.Current != null)
            {
                MapPlayerController remoteMap = FindMapPlayer(_session.RemotePlayerId);
                if (remoteMap != null)
                {
                    remoteMap.transform.position = new Vector3(snap.PosX, snap.PosY, remoteMap.transform.position.z);
                    if (remoteMap.motor != null)
                    {
                        GameAccess.MapMotorVelocity?.SetValue(remoteMap.motor, new Vector2(snap.VelX, snap.VelY));
                    }
                    ApplyMapAnimation(remoteMap, snap);
                }
                return;
            }

            if (Level.Current == null)
            {
                return;
            }

            AbstractPlayerController remote = PlayerManager.GetPlayer(_session.RemotePlayerId);
            if (remote == null || remote.IsDead)
            {
                return;
            }

            remote.transform.position = new Vector3(snap.PosX, snap.PosY, remote.transform.position.z);

            if (remote is LevelPlayerController lc && snap.Mode == CoopPlayerMode.Level)
            {
                int trueX = snap.TrueLookX != 0 ? snap.TrueLookX : (lc.transform.localScale.x >= 0f ? 1 : -1);

                GameAccess.LevelMotorLookDir?.SetValue(lc.motor, new Trilean2(snap.LookX, snap.LookY));
                GameAccess.LevelMotorTrueLookDir?.SetValue(lc.motor, new Trilean2(trueX, snap.LookY));
                GameAccess.LevelMotorMoveDir?.SetValue(lc.motor, new Trilean2(snap.MoveX, snap.MoveY));
                GameAccess.LevelMotorGrounded?.SetValue(lc.motor, snap.Grounded);
                GameAccess.LevelMotorLocked?.SetValue(lc.motor, snap.Locked);
                GameAccess.LevelMotorGravRev?.SetValue(lc.motor, snap.GravityReversed);

                Vector3 scale = lc.transform.localScale;
                scale.x = trueX > 0 ? Mathf.Abs(scale.x) : -Mathf.Abs(scale.x);
                lc.transform.localScale = scale;

                ReconcileLevelWeaponAndAim(lc, snap);
                SyncAnimator(lc.animationController != null ? lc.animationController.animator : lc.animator, snap.AnimStateHash, snap.AnimNormalizedTime);
            }
            else if (remote is PlanePlayerController pc && snap.Mode == CoopPlayerMode.Plane)
            {
                GameAccess.PlaneMotorMoveDir?.SetValue(pc.motor, new Trilean2(snap.MoveX, snap.MoveY));
                ReconcilePlaneWeapon(pc, snap);
                if (pc.animationController != null)
                {
                    pc.animationController.ShrinkState = snap.Shrunk
                        ? PlanePlayerAnimationController.ShrinkStates.Shrunk
                        : PlanePlayerAnimationController.ShrinkStates.Ready;
                }
                SyncAnimator(pc.animationController != null ? pc.animationController.animator : pc.animator, snap.AnimStateHash, snap.AnimNormalizedTime);
            }
        }

        private static void ApplyMapAnimation(MapPlayerController remoteMap, PlayerSnapshotData snap)
        {
            MapPlayerAnimationController animCtrl = remoteMap.animationController;
            if (animCtrl == null)
            {
                return;
            }

            // Grounded carries the authoritative Walk vs Idle flag for Map snapshots while MoveX/MoveY preserve last facing axis.
            bool moving = snap.Grounded;
            int ax = snap.MoveX;
            int ay = snap.MoveY;
            if (moving && ax == 0 && ay == 0)
            {
                if (Mathf.Abs(snap.VelX) > 0.05f) ax = snap.VelX > 0f ? 1 : -1;
                if (Mathf.Abs(snap.VelY) > 0.05f) ay = snap.VelY > 0f ? 1 : -1;
            }

            MapPlayerAnimationController.State mapState = moving
                ? MapPlayerAnimationController.State.Walk
                : MapPlayerAnimationController.State.Idle;

            GameAccess.MapAnimState?.SetValue(animCtrl, mapState);
            GameAccess.MapAnimAxis?.SetValue(animCtrl, new Trilean2(ax, ay));

            if (ax != 0 && animCtrl.spriteRenderer != null)
            {
                Vector3 s = animCtrl.spriteRenderer.transform.localScale;
                s.x = ax > 0 ? Mathf.Abs(s.x) : -Mathf.Abs(s.x);
                animCtrl.spriteRenderer.transform.localScale = s;
            }

            Animator anim = animCtrl.animator;
            if (anim != null)
            {
                anim.SetInteger("X", ax);
                anim.SetInteger("Y", ay);
                anim.SetInteger("Speed", (int)mapState);
            }

            GameAccess.MapAnimSetDirRotation?.Invoke(animCtrl, null);
        }

        // Firing and weapon changes arrive twice: as reliable action events (immediately) and inside the
        // interpolated snapshots (~80 ms behind). Applying both made the partner's gun start/stop every few
        // frames, restarting its looped firing sound (the "stuck" audio on both machines). Snapshots now only
        // repair a mismatch that outlives the events, e.g. after a lost packet.
        private const float SnapshotRepairDelay = 0.3f;
        private static float _lastRemoteWeaponEventTime = -10f;
        private static float _firingMismatchSince = -1f;
        private static float _weaponMismatchSince = -1f;

        private static void NoteRemoteWeaponEvent()
        {
            _lastRemoteWeaponEventTime = Time.realtimeSinceStartup;
            _firingMismatchSince = -1f;
            _weaponMismatchSince = -1f;
        }

        private static bool ShouldRepair(bool mismatch, ref float since)
        {
            if (!mismatch)
            {
                since = -1f;
                return false;
            }
            float now = Time.realtimeSinceStartup;
            if (since < 0f)
            {
                since = now;
            }
            if (now - since < SnapshotRepairDelay || now - _lastRemoteWeaponEventTime < SnapshotRepairDelay)
            {
                return false;
            }
            since = -1f;
            return true;
        }

        private static void ReconcileLevelWeaponAndAim(LevelPlayerController lc, PlayerSnapshotData snap)
        {
            if (lc.weaponManager == null)
            {
                return;
            }

            SyncScope.Handle actionScope = SyncScope.Enter(SyncDomain.PlayerAction);
            try
            {
                bool weaponMismatch = snap.WeaponId != 0 && GameAccess.LevelWeaponCurrent?.GetValue(lc.weaponManager) is Weapon current && (int)current != snap.WeaponId;
                if (ShouldRepair(weaponMismatch, ref _weaponMismatchSince))
                {
                    GameAccess.LevelSwitchWeapon?.Invoke(lc.weaponManager, new object[] { (Weapon)snap.WeaponId });
                }

                GameAccess.LevelWeaponUpdateAim?.Invoke(lc.weaponManager, null);

                bool basicFiring = false;
                object basicState = GameAccess.LevelWeaponBasic?.GetValue(lc.weaponManager);
                if (basicState != null && GameAccess.WeaponStateFiring?.GetValue(basicState) is bool f)
                {
                    basicFiring = f;
                }

                if (ShouldRepair(snap.IsShooting != basicFiring, ref _firingMismatchSince))
                {
                    if (snap.IsShooting)
                    {
                        GameAccess.LevelStartBasic?.Invoke(lc.weaponManager, null);
                    }
                    else
                    {
                        GameAccess.LevelEndBasic?.Invoke(lc.weaponManager, null);
                    }
                }
            }
            finally
            {
                actionScope.Dispose();
            }
        }

        private static void ReconcilePlaneWeapon(PlanePlayerController pc, PlayerSnapshotData snap)
        {
            if (pc.weaponManager == null)
            {
                return;
            }

            SyncScope.Handle actionScope = SyncScope.Enter(SyncDomain.PlayerAction);
            try
            {
                bool weaponMismatch = snap.WeaponId != 0 && GameAccess.PlaneWeaponCurrent?.GetValue(pc.weaponManager) is Weapon current && (int)current != snap.WeaponId;
                if (ShouldRepair(weaponMismatch, ref _weaponMismatchSince))
                {
                    GameAccess.PlaneSwitchWeapon?.Invoke(pc.weaponManager, new object[] { (Weapon)snap.WeaponId });
                }

                if (ShouldRepair(snap.IsShooting != pc.weaponManager.IsShooting, ref _firingMismatchSince))
                {
                    if (snap.IsShooting)
                    {
                        GameAccess.PlaneStartBasic?.Invoke(pc.weaponManager, null);
                    }
                    else
                    {
                        GameAccess.PlaneEndBasic?.Invoke(pc.weaponManager, null);
                    }
                }
            }
            finally
            {
                actionScope.Dispose();
            }
        }

        private void ApplyRemoteGhostPosition()
        {
            if (!_hasRemoteGhostPos || Level.Current == null)
            {
                return;
            }

            PlayerDeathEffect effect = GetDeathEffect(_session.RemotePlayerId);
            if (effect != null)
            {
                effect.transform.position = new Vector3(_remoteGhostTargetPos.x, _remoteGhostTargetPos.y, effect.transform.position.z);
            }
        }

        private PlayerDeathEffect GetDeathEffect(PlayerId id)
        {
            // Return the live scene clone created in PlayerDeathEffect.Init (never the player's prefab reference).
            if (_activeDeathEffects.TryGetValue(id, out PlayerDeathEffect tracked) && tracked != null)
            {
                return tracked;
            }
            _activeDeathEffects.Remove(id);

            PlayerDeathEffect[] activeEffects = FindObjectsOfType<PlayerDeathEffect>();
            for (int i = 0; i < activeEffects.Length; i++)
            {
                PlayerDeathEffect cand = activeEffects[i];
                if (cand == null || !cand.gameObject.activeInHierarchy)
                {
                    continue;
                }
                if (GameAccess.DeathEffectPlayerId?.GetValue(cand) is PlayerId pid && pid == id)
                {
                    _activeDeathEffects[id] = cand;
                    return cand;
                }
            }
            return null;
        }

        private void SyncAnimator(Animator anim, int stateHash, float normalizedTime)
        {
            if (anim == null || anim.runtimeAnimatorController == null || stateHash == 0)
            {
                return;
            }
            if (_activeRemoteParryHitPauses > 0 || Time.realtimeSinceStartup < _suppressRemoteAnimUntil)
            {
                return;
            }
            if (_lastAppliedAnimHash != stateHash)
            {
                _lastAppliedAnimHash = stateHash;
                anim.Play(stateHash, 0, normalizedTime);
            }
        }

        public void SendAction(PlayerActionKind kind, int intArg = 0)
        {
            if (_session == null || !_session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return;
            }
            PacketWriter w = new PacketWriter(12);
            w.WriteByte((byte)_session.LocalPlayerId);
            w.WriteByte((byte)kind);
            w.WriteInt32(intArg);
            _session.Send(PacketType.PlayerActionEvent, w, SendMode.Reliable);
        }

        public void SendShopExit(PlayerId player)
        {
            PacketWriter w = new PacketWriter(12);
            w.WriteByte((byte)player);
            w.WriteByte(200);
            w.WriteInt32(0);
            _session.Send(PacketType.PlayerActionEvent, w, SendMode.Reliable);
        }

        public void SendEquipCardInput(PlayerId player, int buttonMask)
        {
            if (_session == null || !_session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return;
            }
            PacketWriter w = new PacketWriter(12);
            w.WriteByte((byte)player);
            w.WriteByte(202);
            w.WriteInt32(buttonMask);
            _session.Send(PacketType.PlayerActionEvent, w, SendMode.Reliable);
        }

        /// <summary>Guest → host: the guest opened a level door (e.g. the tutorial exit) that saves on exit.</summary>
        public void SendLevelDoorActivated(PlayerId player)
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }
            PacketWriter w = new PacketWriter(12);
            w.WriteByte((byte)player);
            w.WriteByte(203);
            w.WriteInt32(0);
            _session.Send(PacketType.PlayerActionEvent, w, SendMode.Reliable);
        }

        public void SendEquipCardReady(PlayerId player, bool ready)
        {
            PacketWriter w = new PacketWriter(12);
            w.WriteByte((byte)player);
            w.WriteByte(201);
            w.WriteInt32(ready ? 1 : 0);
            _session.Send(PacketType.PlayerActionEvent, w, SendMode.Reliable);
        }

        public void SendLocalHealthState(AbstractPlayerController player)
        {
            if (_session == null || !_session.IsActive || player == null || player.id != _session.LocalPlayerId)
            {
                return;
            }

            PacketWriter w = new PacketWriter(28);
            w.WriteByte((byte)player.id);
            w.WriteInt32(player.stats.Health);
            w.WriteSingle(player.stats.SuperMeter);
            w.WriteBool(player.stats.ChaliceShieldOn);
            w.WriteBool(player.IsDead);
            w.WriteInt32(player.stats.Deaths);
            w.WriteSingle(player.transform.position.x);
            w.WriteSingle(player.transform.position.y);
            _session.Send(PacketType.PlayerHealthEvent, w, SendMode.Reliable);
        }

        public void SendGhostPosition(Vector2 pos)
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }
            PacketWriter w = new PacketWriter(12);
            w.WriteSingle(pos.x);
            w.WriteSingle(pos.y);
            _session.Send(PacketType.GhostPosition, w, SendMode.Unreliable);
        }

        public void SendPlayerRevived(PlayerId revivedPlayer, Vector3 pos, bool isSteal)
        {
            if (_session == null || !_session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return;
            }
            PacketWriter w = new PacketWriter(16);
            w.WriteByte((byte)revivedPlayer);
            w.WriteSingle(pos.x);
            w.WriteSingle(pos.y);
            w.WriteByte(isSteal ? (byte)1 : (byte)0);
            _session.Send(PacketType.PlayerRevived, w, SendMode.Reliable);
        }

        private void OnRemoteSnapshot(PacketReader reader)
        {
            PlayerSnapshotData snap = PlayerSnapshotData.ReadFrom(reader);
            _interpolator.Push(snap, Time.realtimeSinceStartup);
            if (snap.Mode != CoopPlayerMode.Map)
            {
                _lastRemoteSnapshotRecv = Time.realtimeSinceStartup;
            }
        }

        private void OnRemoteGhostPosition(PacketReader reader)
        {
            float x = reader.ReadSingle();
            float y = reader.ReadSingle();
            _remoteGhostTargetPos = new Vector2(x, y);
            _hasRemoteGhostPos = true;
        }

        private void OnRemoteActionEvent(PacketReader reader)
        {
            PlayerId actor = (PlayerId)reader.ReadByte();
            byte rawKind = reader.ReadByte();
            int intArg = reader.ReadInt32();

            SyncScope.Handle actionScope = SyncScope.Enter(SyncDomain.PlayerAction);
            try
            {
                if (rawKind == 200 && ShopScene.Current != null)
                {
                    ShopScenePlayer sp = (actor == PlayerId.PlayerOne
                        ? GameAccess.ShopPlayerOne?.GetValue(ShopScene.Current)
                        : GameAccess.ShopPlayerTwo?.GetValue(ShopScene.Current)) as ShopScenePlayer;
                    if (sp != null)
                    {
                        GameAccess.ShopPlayerExit?.Invoke(sp, null);
                    }
                    return;
                }

                if (rawKind == 201 && AbstractEquipUI.Current != null)
                {
                    MapEquipUICard card = (actor == PlayerId.PlayerOne
                        ? GameAccess.EquipPlayerOne?.GetValue(AbstractEquipUI.Current)
                        : GameAccess.EquipPlayerTwo?.GetValue(AbstractEquipUI.Current)) as MapEquipUICard;
                    if (card != null)
                    {
                        if (intArg == 1) GameAccess.EquipCardClose?.Invoke(card, null);
                        else GameAccess.EquipCardRotateToFront?.Invoke(card, null);
                    }
                    return;
                }

                if (rawKind == 202 && AbstractEquipUI.Current != null)
                {
                    MapEquipUICard card = (actor == PlayerId.PlayerOne
                        ? GameAccess.EquipPlayerOne?.GetValue(AbstractEquipUI.Current)
                        : GameAccess.EquipPlayerTwo?.GetValue(AbstractEquipUI.Current)) as MapEquipUICard;
                    CoopHead.Plugin.Patches.EquipInputReplay.Replay(card, intArg);
                    return;
                }

                if (rawKind == 203)
                {
                    if (_session.IsHost)
                    {
                        CoopHead.Plugin.Patches.LevelDoorSyncPatches.ActivateOnHost();
                    }
                    return;
                }

                AbstractPlayerController remote = PlayerManager.GetPlayer(actor);
                if (remote == null)
                {
                    return;
                }

                PlayerActionKind kind = (PlayerActionKind)rawKind;
                if (kind == PlayerActionKind.StartBasic || kind == PlayerActionKind.EndBasic || kind == PlayerActionKind.SwitchWeapon)
                {
                    NoteRemoteWeaponEvent();
                }
                if (remote is LevelPlayerController lc)
                {
                    ApplyLevelAction(lc, kind, intArg);
                }
                else if (remote is PlanePlayerController pc)
                {
                    ApplyPlaneAction(pc, kind, intArg);
                }
            }
            finally
            {
                actionScope.Dispose();
            }
        }

        private static void ApplyLevelAction(LevelPlayerController lc, PlayerActionKind kind, int intArg)
        {
            switch (kind)
            {
                case PlayerActionKind.StartBasic:
                    GameAccess.LevelWeaponUpdateAim?.Invoke(lc.weaponManager, null);
                    GameAccess.LevelStartBasic?.Invoke(lc.weaponManager, null);
                    break;
                case PlayerActionKind.EndBasic:
                    GameAccess.LevelEndBasic?.Invoke(lc.weaponManager, null);
                    break;
                case PlayerActionKind.SwitchWeapon:
                    GameAccess.LevelSwitchWeapon?.Invoke(lc.weaponManager, new object[] { (Weapon)intArg });
                    break;
                case PlayerActionKind.StartEx:
                    GameAccess.LevelWeaponUpdateAim?.Invoke(lc.weaponManager, null);
                    GameAccess.LevelStartEx?.Invoke(lc.weaponManager, null);
                    break;
                case PlayerActionKind.FireEx:
                    GameAccess.LevelWeaponUpdateAim?.Invoke(lc.weaponManager, null);
                    GameAccess.LevelFireEx?.Invoke(lc.weaponManager, null);
                    break;
                case PlayerActionKind.EndEx:
                    GameAccess.LevelEndEx?.Invoke(lc.weaponManager, null);
                    break;
                case PlayerActionKind.StartSuper:
                    GameAccess.LevelStartSuper?.Invoke(lc.weaponManager, null);
                    break;
                case PlayerActionKind.EndSuper:
                    GameAccess.LevelEndSuper?.Invoke(lc.weaponManager, null);
                    break;
                case PlayerActionKind.StartParry:
                    if (lc.parryController != null)
                    {
                        // Keep snapshots from overriding the spin while it plays.
                        Instance?.HoldRemoteAnimForParry(0.35f);
                        // Raise the motor's parry event like a local jump-parry does, so the parry controller
                        // AND the animation controller (OnParryStart → "OnParry" spin trigger) both react.
                        // Calling the parry controller alone started the parry without its spin animation.
                        if (GameAccess.LevelMotorParryEvent?.GetValue(lc.motor) is System.Action parryEvent)
                        {
                            GameAccess.LevelMotorParrying?.SetValue(lc.motor, true, null);
                            parryEvent();
                        }
                        else
                        {
                            GameAccess.LevelStartParry?.Invoke(lc.parryController, null);
                        }
                    }
                    break;
            }
        }

        private static void ApplyPlaneAction(PlanePlayerController pc, PlayerActionKind kind, int intArg)
        {
            switch (kind)
            {
                case PlayerActionKind.StartBasic:
                    GameAccess.PlaneStartBasic?.Invoke(pc.weaponManager, null);
                    break;
                case PlayerActionKind.EndBasic:
                    GameAccess.PlaneEndBasic?.Invoke(pc.weaponManager, null);
                    break;
                case PlayerActionKind.SwitchWeapon:
                    GameAccess.PlaneSwitchWeapon?.Invoke(pc.weaponManager, new object[] { (Weapon)intArg });
                    break;
                case PlayerActionKind.StartEx:
                    GameAccess.PlaneStartEx?.Invoke(pc.weaponManager, null);
                    break;
                case PlayerActionKind.StartSuper:
                    GameAccess.PlaneStartSuper?.Invoke(pc.weaponManager, null);
                    break;
                case PlayerActionKind.StartParry:
                    if (pc.parryController != null)
                    {
                        Instance?.HoldRemoteAnimForParry(0.24f);
                        GameAccess.PlaneStartParry?.Invoke(pc.parryController, null);
                    }
                    break;
            }
        }

        private void HoldRemoteAnimForParry(float duration)
        {
            _suppressRemoteAnimUntil = Mathf.Max(_suppressRemoteAnimUntil, Time.realtimeSinceStartup + duration);
            _lastAppliedAnimHash = 0;
        }

        public void SendParryHit(AbstractPlayerController actor, bool hitEnemy, Vector2 sparkPos, byte targetKind, string targetName, Vector2 targetPos)
        {
            if (_session == null || !_session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction) || actor == null || actor.id != _session.LocalPlayerId)
            {
                return;
            }

            PacketWriter w = new PacketWriter(64);
            w.WriteByte((byte)actor.id);
            w.WriteBool(hitEnemy);
            w.WriteSingle(sparkPos.x);
            w.WriteSingle(sparkPos.y);
            w.WriteByte(targetKind);
            w.WriteString(targetName ?? string.Empty);
            w.WriteSingle(targetPos.x);
            w.WriteSingle(targetPos.y);
            _session.Send(PacketType.ParryHit, w, SendMode.Reliable);
        }

        private void OnRemoteParryHit(PacketReader reader)
        {
            PlayerId actorId = (PlayerId)reader.ReadByte();
            bool hitEnemy = reader.ReadBool();
            Vector2 sparkPos = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            byte targetKind = reader.ReadByte();
            string targetName = reader.ReadString() ?? string.Empty;
            Vector2 targetPos = new Vector2(reader.ReadSingle(), reader.ReadSingle());

            AbstractPlayerController remote = PlayerManager.GetPlayer(actorId);
            if (remote == null || remote.IsDead)
            {
                return;
            }

            ParrySwitch postPauseSwitch = null;
            SyncScope.Handle actionScope = SyncScope.Enter(SyncDomain.PlayerAction);
            SyncScope.Handle outcomeScope = SyncScope.Enter(SyncDomain.AuthoritativeOutcome);
            try
            {
                if (targetKind == 1)
                {
                    AbstractProjectile proj = FindClosestParryableProjectile(targetName, targetPos);
                    if (proj != null && proj.CanParry)
                    {
                        proj.OnParry(remote);
                    }
                }
                else if (targetKind == 2)
                {
                    ParrySwitch sw = FindClosestParrySwitch(targetName, targetPos);
                    if (sw != null && sw.IsParryable)
                    {
                        sw.OnParryPrePause(remote);
                        postPauseSwitch = sw;
                    }
                }
                // targetKind 3 (level entities) is applied by LevelSyncController's ObjectParried packet;
                // applying it here as well parried the same entity twice.
            }
            finally
            {
                outcomeScope.Dispose();
                actionScope.Dispose();
            }

            StartCoroutine(RemoteParryHitRoutine(remote, hitEnemy, sparkPos, postPauseSwitch));
        }

        private System.Collections.IEnumerator RemoteParryHitRoutine(AbstractPlayerController remote, bool hitEnemy, Vector2 sparkPos, ParrySwitch postPauseSwitch)
        {
            if (remote == null)
            {
                yield break;
            }

            float pauseDuration = hitEnemy ? 0.13875f : 0.185f;
            HoldRemoteAnimForParry(pauseDuration + 0.12f);

            AbstractParryEffect effect = FindOrCreateParryEffect(remote);
            _activeRemoteParryHitPauses++;

            SyncScope.Handle actionScope = SyncScope.Enter(SyncDomain.PlayerAction);
            try
            {
                if (effect != null)
                {
                    GameAccess.ParryEffectDidHitSomething?.SetValue(effect, true);
                    if (effect.animator != null)
                    {
                        effect.animator.enabled = true;
                    }
                    if (GameAccess.ParryEffectSprites?.GetValue(effect) is GameObject sprites && sprites != null)
                    {
                        sprites.SetActive(true);
                    }
                    if (GameAccess.ParryEffectSpark?.GetValue(effect) is Effect sparkPrefab && sparkPrefab != null)
                    {
                        sparkPrefab.Create(new Vector3(sparkPos.x, sparkPos.y, 0f));
                    }
                }

                // No PauseManager.Pause() here: the partner's parry reaches us a ping later, so freezing the
                // whole game for its hit-stop landed at random moments and felt like lag on this machine.
                // The partner gets the spark, sound and its own animation hold instead.
                AudioManager.Play("player_parry");
                if (effect != null)
                {
                    GameAccess.ParryEffectOnPaused?.Invoke(effect, null);
                }
            }
            finally
            {
                actionScope.Dispose();
            }

            float elapsed = 0f;
            try
            {
                while (elapsed < pauseDuration)
                {
                    yield return new WaitForFixedUpdate();
                    elapsed += Time.fixedDeltaTime;
                    if (_session == null || !_session.IsActive || remote == null || remote.IsDead)
                    {
                        break;
                    }
                }
            }
            finally
            {
                _activeRemoteParryHitPauses = Mathf.Max(0, _activeRemoteParryHitPauses - 1);
                SyncScope.Handle cleanupScope = SyncScope.Enter(SyncDomain.PlayerAction);
                try
                {
                    // Each step on its own: one failing (it runs game code on a remote-driven player) used to
                    // abort the rest, leaving the animator disabled until the 1 s watchdog revived it.
                    if (effect != null)
                    {
                        SafeStep("parry success", () => GameAccess.ParryEffectOnSuccess?.Invoke(effect, null));
                        SafeStep("parry unpause", () => GameAccess.ParryEffectOnUnpaused?.Invoke(effect, null));
                        SafeStep("parry end", () => GameAccess.ParryEffectOnEnd?.Invoke(effect, null));
                        SafeStep("parry detach", () =>
                        {
                            effect.transform.SetParent(null);
                            Collider2D col = effect.GetComponent<Collider2D>();
                            if (col != null)
                            {
                                col.enabled = false;
                            }
                        });
                    }

                    if (postPauseSwitch != null && !hitEnemy && remote != null)
                    {
                        SafeStep("parry switch", () => postPauseSwitch.OnParryPostPause(remote));
                    }

                    // Whatever happened above, the partner must not stay frozen in the parry pose.
                    if (remote is LevelPlayerController resumed && !resumed.IsDead && resumed.animationController != null)
                    {
                        SafeStep("parry resume", () => resumed.animationController.ResumeNormanAnim());
                    }
                }
                finally
                {
                    cleanupScope.Dispose();
                    HoldRemoteAnimForParry(0.08f);
                }
            }
        }

        private void SafeStep(string what, System.Action step)
        {
            try
            {
                step();
            }
            catch (System.Exception ex)
            {
                System.Exception inner = ex is System.Reflection.TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                _session?.Log?.LogWarning("Remote " + what + " failed: " + inner.GetType().Name + ": " + inner.Message);
            }
        }

        private static AbstractParryEffect FindOrCreateParryEffect(AbstractPlayerController player)
        {
            if (player == null)
            {
                return null;
            }

            AbstractParryEffect existing = player.GetComponentInChildren<AbstractParryEffect>(true);
            if (existing != null)
            {
                Collider2D existingCol = existing.GetComponent<Collider2D>();
                if (existingCol != null)
                {
                    existingCol.enabled = false;
                }
                return existing;
            }

            AbstractParryEffect prefab = null;
            if (player is LevelPlayerController lc && lc.parryController != null)
            {
                prefab = GameAccess.LevelParryCtrlEffect?.GetValue(lc.parryController) as AbstractParryEffect;
            }
            else if (player is PlanePlayerController pc && pc.parryController != null)
            {
                AbstractParryEffect instance = GameAccess.PlaneParryCtrlEffectInstance?.GetValue(pc.parryController) as AbstractParryEffect;
                if (instance != null)
                {
                    return instance;
                }
                prefab = GameAccess.PlaneParryCtrlEffect?.GetValue(pc.parryController) as AbstractParryEffect;
            }

            if (prefab == null)
            {
                return null;
            }

            AbstractParryEffect created = prefab.Create(player);
            if (created != null)
            {
                Collider2D col = created.GetComponent<Collider2D>();
                if (col != null)
                {
                    col.enabled = false;
                }
            }
            return created;
        }

        private static T FindClosestComponent<T>(string nameHint, Vector2 pos, float maxSqrDist, System.Func<T, bool> predicate) where T : Component
        {
            T[] all = FindObjectsOfType<T>();
            T best = null;
            float bestScore = maxSqrDist;
            for (int i = 0; i < all.Length; i++)
            {
                T cand = all[i];
                if (cand == null || !predicate(cand))
                {
                    continue;
                }
                float d = ((Vector2)cand.transform.position - pos).sqrMagnitude;
                if (!string.IsNullOrEmpty(nameHint) && cand.name == nameHint)
                {
                    d *= 0.25f;
                }
                if (d < bestScore)
                {
                    bestScore = d;
                    best = cand;
                }
            }
            return best;
        }

        private static AbstractProjectile FindClosestParryableProjectile(string nameHint, Vector2 pos)
            => FindClosestComponent<AbstractProjectile>(nameHint, pos, 90000f, p => p.CanParry);

        private static ParrySwitch FindClosestParrySwitch(string nameHint, Vector2 pos)
            => FindClosestComponent<ParrySwitch>(nameHint, pos, 40000f, s => s.enabled && s.IsParryable && !(s is PlayerDeathParrySwitch));

        private void OnRemoteHealthEvent(PacketReader reader)
        {
            PlayerId id = (PlayerId)reader.ReadByte();
            int hp = reader.ReadInt32();
            float super = reader.ReadSingle();
            bool chaliceShield = reader.ReadBool();
            bool dead = reader.ReadBool();
            int deaths = reader.ReadInt32();
            float x = reader.ReadSingle();
            float y = reader.ReadSingle();

            AbstractPlayerController remote = PlayerManager.GetPlayer(id);
            if (remote == null || remote.stats == null)
            {
                return;
            }

            SyncScope.Handle actionScope = SyncScope.Enter(SyncDomain.PlayerAction);
            try
            {
                // Capture prior death state BEFORE SetHealth(0) marks remote.IsDead == true!
                bool wasDead = remote.IsDead;
                int previousHp = remote.stats.Health;

                remote.stats.SetHealth(hp);
                if (dead != wasDead)
                {
                    _session.Log?.LogInfo("Partner " + id + (dead ? " died" : " is alive again") + " (hp " + hp + ").");
                }

                // The partner's hit only happens on their PC (projectiles just vanish on ours), so replay the
                // game's own hit reaction: Hit animation, flash effect and sound.
                object animCtrl = remote is LevelPlayerController hitLevel ? (object)hitLevel.animationController
                    : remote is PlanePlayerController hitPlane ? hitPlane.animationController : null;
                if (!dead && !wasDead && hp < previousHp && animCtrl != null)
                {
                    System.Reflection.MethodInfo onDamage = HarmonyLib.AccessTools.Method(animCtrl.GetType(), "OnDamageTaken");
                    if (onDamage != null)
                    {
                        DamageDealer.DamageInfo info = new DamageDealer.DamageInfo(previousHp - hp, DamageDealer.Direction.Neutral, remote.center, DamageDealer.DamageSource.Enemy);
                        onDamage.Invoke(animCtrl, new object[] { info });
                        _lastAppliedAnimHash = 0;
                    }
                }
                bool superChanged = Mathf.Abs(remote.stats.SuperMeter - super) > 0.001f;
                GameAccess.StatsSuperMeter?.SetValue(remote.stats, super);
                if (superChanged)
                {
                    // Setting the backing field alone left the partner's HUD cards stale.
                    GameAccess.StatsOnSuperChanged?.Invoke(remote.stats, new object[] { false });
                }
                remote.stats.SetChaliceShield(chaliceShield);
                GameAccess.StatsDeaths?.SetValue(remote.stats, deaths);

                if (dead && !wasDead)
                {
                    remote.transform.position = new Vector3(x, y, remote.transform.position.z);
                    _remoteGhostTargetPos = new Vector2(x, y);
                    _hasRemoteGhostPos = true;

                    // StatsOnDeath triggers OnPlayerDeathEvent -> LevelPlayerController.OnDeath / PlanePlayerController.OnDeath.
                    GameAccess.StatsOnDeath?.Invoke(remote.stats, null);

                    // Defensive fallback in case deathEffect wasn't spawned by the event.
                    if (GetDeathEffect(id) == null)
                    {
                        if (remote is LevelPlayerController lc)
                        {
                            GameAccess.LevelPlayerOnDeath?.Invoke(lc, new object[] { id });
                        }
                        else if (remote is PlanePlayerController pc)
                        {
                            GameAccess.PlanePlayerOnDeath?.Invoke(pc, new object[] { id });
                        }
                    }
                }
                else if (!dead)
                {
                    _hasRemoteGhostPos = false;
                    if (wasDead)
                    {
                        ForceCompletePlayerRevive(remote, new Vector3(x, y, 0f), triggerAnim: false);
                    }
                }
            }
            finally
            {
                actionScope.Dispose();
            }
        }

        private void OnRemotePlayerRevived(PacketReader reader)
        {
            PlayerId revivedId = (PlayerId)reader.ReadByte();
            float x = reader.ReadSingle();
            float y = reader.ReadSingle();
            bool isSteal = reader.ReadByte() != 0;

            AbstractPlayerController player = PlayerManager.GetPlayer(revivedId);
            if (player == null)
            {
                return;
            }

            SyncScope.Handle actionScope = SyncScope.Enter(SyncDomain.PlayerAction);
            try
            {
                _hasRemoteGhostPos = false;
                Vector3 pos = new Vector3(x, y, 0f);
                PlayerDeathEffect effect = GetDeathEffect(revivedId);
                if (effect != null)
                {
                    bool exiting = GameAccess.DeathEffectExiting != null && (bool)GameAccess.DeathEffectExiting.GetValue(effect);
                    if (!exiting)
                    {
                        if (isSteal)
                        {
                            GameAccess.DeathEffectReviveOutOfFrame?.Invoke(effect, null);
                            exiting = GameAccess.DeathEffectExiting != null && (bool)GameAccess.DeathEffectExiting.GetValue(effect);
                        }
                        if (!exiting)
                        {
                            effect.transform.position = new Vector3(x, y, effect.transform.position.z);
                            GameAccess.DeathEffectOnParrySwitch?.Invoke(effect, null);
                        }
                    }
                }
                else if (player.IsDead)
                {
                    ForceCompletePlayerRevive(player, pos, triggerAnim: false);
                }

                if (revivedId == _session.LocalPlayerId && player.stats != null)
                {
                    // Ensure our living state immediately propagates back after OnPreRevive sets Health=1.
                    actionScope.Dispose();
                    SendLocalHealthState(player);
                }
            }
            finally
            {
                actionScope.Dispose();
            }
        }

        private void ForceCompletePlayerRevive(AbstractPlayerController player, Vector3 pos, bool triggerAnim)
        {
            if (player == null)
            {
                return;
            }

            PlayerDeathEffect effect = GetDeathEffect(player.id);
            if (effect != null)
            {
                bool exiting = GameAccess.DeathEffectExiting != null && (bool)GameAccess.DeathEffectExiting.GetValue(effect);
                if (!exiting && triggerAnim)
                {
                    GameAccess.DeathEffectOnParrySwitch?.Invoke(effect, null);
                    return;
                }
                if (GameAccess.DeathEffectOnReviveEvent != null)
                {
                    GameAccess.DeathEffectOnReviveParryAnimComplete?.Invoke(effect, null);
                    if (!player.IsDead)
                    {
                        _activeDeathEffects.Remove(player.id);
                        return;
                    }
                }
            }

            if (player.IsDead)
            {
                GameAccess.PlayerOnPreRevive?.Invoke(player, new object[] { pos });
                GameAccess.PlayerOnRevive?.Invoke(player, new object[] { pos });
                if (player is LevelPlayerController lc && player.stats != null && player.stats.isChalice && lc.motor != null)
                {
                    GameAccess.LevelPlayerOnChaliceRevive?.Invoke(lc.motor, null);
                }
            }
            _activeDeathEffects.Remove(player.id);
        }

        internal static MapPlayerController FindMapPlayer(PlayerId id)
        {
            if (Map.Current == null || Map.Current.players == null)
            {
                return null;
            }
            for (int i = 0; i < Map.Current.players.Length; i++)
            {
                MapPlayerController mp = Map.Current.players[i];
                if (mp != null && mp.id == id)
                {
                    return mp;
                }
            }
            return null;
        }
    }
}
