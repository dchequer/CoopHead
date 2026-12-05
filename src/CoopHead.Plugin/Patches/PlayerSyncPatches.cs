using CoopHead.Core.Sync;
using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Patches
{
    [HarmonyPatch(typeof(LevelPlayerMotor))]
    internal static class LevelPlayerMotorSyncPatches
    {
        private static bool IsRemote(LevelPlayerMotor m)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && m != null && m.player != null && m.player.id == session.RemotePlayerId;
        }

        [HarmonyPatch("FixedUpdate")]
        [HarmonyPrefix]
        private static bool FixedUpdate_Prefix(LevelPlayerMotor __instance)
        {
            return !IsRemote(__instance);
        }
    }

    [HarmonyPatch(typeof(PlanePlayerMotor))]
    internal static class PlanePlayerMotorSyncPatches
    {
        private static bool IsRemote(PlanePlayerMotor m)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && m != null && m.player != null && m.player.id == session.RemotePlayerId;
        }

        [HarmonyPatch("FixedUpdate")]
        [HarmonyPrefix]
        private static bool FixedUpdate_Prefix(PlanePlayerMotor __instance)
        {
            return !IsRemote(__instance);
        }
    }

    [HarmonyPatch(typeof(MapPlayerMotor))]
    internal static class MapPlayerMotorSyncPatches
    {
        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static bool Update_Prefix(MapPlayerMotor __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || __instance == null || __instance.player == null)
            {
                return true;
            }
            return __instance.player.id != session.RemotePlayerId;
        }
    }

    [HarmonyPatch(typeof(MapPlayerAnimationController))]
    internal static class MapPlayerAnimSyncPatches
    {
        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static bool Update_Prefix(MapPlayerAnimationController __instance)
        {
            return IsLocalOrAllowed(__instance);
        }

        // Update() is skipped for the remote map player, so UpdateDjimmiCodeTimer() never decays its spin
        // history while ApplyMapAnimation() feeds SetDirectionRotation() -> UpdateDjimmiCode(); block it here.
        [HarmonyPatch("UpdateDjimmiCode", new[] { typeof(int) })]
        [HarmonyPrefix]
        private static bool UpdateDjimmiCode_Prefix(MapPlayerAnimationController __instance)
        {
            return IsLocalOrAllowed(__instance);
        }

        private static bool IsLocalOrAllowed(MapPlayerAnimationController ctrl)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || ctrl == null || ctrl.player == null)
            {
                return true;
            }
            return ctrl.player.id != session.RemotePlayerId;
        }
    }

    [HarmonyPatch(typeof(LevelPlayerWeaponManager))]
    internal static class LevelWeaponSyncPatches
    {
        private static bool IsRemote(LevelPlayerWeaponManager mgr)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && mgr != null && mgr.player != null && mgr.player.id == session.RemotePlayerId;
        }

        private static bool ShouldEmit(LevelPlayerWeaponManager mgr)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && !SyncScope.IsActive(SyncDomain.PlayerAction) && mgr != null && mgr.player != null && mgr.player.id == session.LocalPlayerId;
        }

        [HarmonyPatch("HandleWeaponFiring")]
        [HarmonyPrefix]
        private static bool HandleWeaponFiring_Prefix(LevelPlayerWeaponManager __instance) => !IsRemote(__instance);

        [HarmonyPatch("HandleWeaponSwitch")]
        [HarmonyPrefix]
        private static bool HandleWeaponSwitch_Prefix(LevelPlayerWeaponManager __instance) => !IsRemote(__instance);

        [HarmonyPatch("StartBasic")]
        [HarmonyPostfix]
        private static void StartBasic_Postfix(LevelPlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.StartBasic);
        }

        [HarmonyPatch("EndBasic")]
        [HarmonyPostfix]
        private static void EndBasic_Postfix(LevelPlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.EndBasic);
        }

        [HarmonyPatch("SwitchWeapon")]
        [HarmonyPostfix]
        private static void SwitchWeapon_Postfix(LevelPlayerWeaponManager __instance, Weapon weapon)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.SwitchWeapon, (int)weapon);
        }

        [HarmonyPatch("StartEx")]
        [HarmonyPostfix]
        private static void StartEx_Postfix(LevelPlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.StartEx);
        }

        [HarmonyPatch("FireEx")]
        [HarmonyPostfix]
        private static void FireEx_Postfix(LevelPlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.FireEx);
        }

        [HarmonyPatch("EndEx")]
        [HarmonyPostfix]
        private static void EndEx_Postfix(LevelPlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.EndEx);
        }

        [HarmonyPatch("StartSuper")]
        [HarmonyPostfix]
        private static void StartSuper_Postfix(LevelPlayerWeaponManager __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && __instance != null && __instance.player != null)
            {
                session.Log?.LogInfo("Level StartSuper for " + __instance.player.id
                    + " (local=" + (__instance.player.id == session.LocalPlayerId)
                    + ", activeSuper=" + (__instance.activeSuper != null ? __instance.activeSuper.GetType().Name : "null") + ").");
            }
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.StartSuper);
        }

        [HarmonyPatch("EndSuper")]
        [HarmonyPostfix]
        private static void EndSuper_Postfix(LevelPlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.EndSuper);
        }
    }

    [HarmonyPatch(typeof(PlanePlayerWeaponManager))]
    internal static class PlaneWeaponSyncPatches
    {
        private static bool IsRemote(PlanePlayerWeaponManager mgr)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && mgr != null && mgr.player != null && mgr.player.id == session.RemotePlayerId;
        }

        private static bool ShouldEmit(PlanePlayerWeaponManager mgr)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && !SyncScope.IsActive(SyncDomain.PlayerAction) && mgr != null && mgr.player != null && mgr.player.id == session.LocalPlayerId;
        }

        [HarmonyPatch("CheckBasic")]
        [HarmonyPrefix]
        private static bool CheckBasic_Prefix(PlanePlayerWeaponManager __instance) => !IsRemote(__instance);

        [HarmonyPatch("CheckEx")]
        [HarmonyPrefix]
        private static bool CheckEx_Prefix(PlanePlayerWeaponManager __instance) => !IsRemote(__instance);

        [HarmonyPatch("HandleWeaponSwitch")]
        [HarmonyPrefix]
        private static bool HandleWeaponSwitch_Prefix(PlanePlayerWeaponManager __instance) => !IsRemote(__instance);

        [HarmonyPatch("StartBasic")]
        [HarmonyPostfix]
        private static void StartBasic_Postfix(PlanePlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.StartBasic);
        }

        [HarmonyPatch("EndBasic")]
        [HarmonyPostfix]
        private static void EndBasic_Postfix(PlanePlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.EndBasic);
        }

        [HarmonyPatch("SwitchWeapon")]
        [HarmonyPostfix]
        private static void SwitchWeapon_Postfix(PlanePlayerWeaponManager __instance, Weapon weapon)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.SwitchWeapon, (int)weapon);
        }

        [HarmonyPatch("StartEx")]
        [HarmonyPostfix]
        private static void StartEx_Postfix(PlanePlayerWeaponManager __instance)
        {
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.StartEx);
        }

        [HarmonyPatch("StartSuper")]
        [HarmonyPostfix]
        private static void StartSuper_Postfix(PlanePlayerWeaponManager __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && __instance != null && __instance.player != null)
            {
                session.Log?.LogInfo("Plane StartSuper for " + __instance.player.id
                    + " (local=" + (__instance.player.id == session.LocalPlayerId) + ").");
            }
            if (ShouldEmit(__instance)) PlayerSyncController.Instance?.SendAction(PlayerActionKind.StartSuper);
        }
    }

    [HarmonyPatch(typeof(LevelPlayerParryController))]
    internal static class LevelParrySyncPatches
    {
        [HarmonyPatch("StartParry")]
        [HarmonyPostfix]
        private static void StartParry_Postfix(LevelPlayerParryController __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && !SyncScope.IsActive(SyncDomain.PlayerAction) && __instance.player != null && __instance.player.id == session.LocalPlayerId)
            {
                PlayerSyncController.Instance?.SendAction(PlayerActionKind.StartParry);
            }
        }
    }

    [HarmonyPatch(typeof(PlanePlayerParryController))]
    internal static class PlaneParrySyncPatches
    {
        [HarmonyPatch("StartParry")]
        [HarmonyPostfix]
        private static void StartParry_Postfix(PlanePlayerParryController __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && !SyncScope.IsActive(SyncDomain.PlayerAction) && __instance.player != null && __instance.player.id == session.LocalPlayerId)
            {
                PlayerSyncController.Instance?.SendAction(PlayerActionKind.StartParry);
            }
        }
    }

    [HarmonyPatch(typeof(AbstractParryEffect))]
    internal static class ParryEffectSyncPatches
    {
        [HarmonyPatch("OnCollision")]
        [HarmonyPrefix]
        private static bool OnCollision_Prefix(AbstractParryEffect __instance, GameObject hit, CollisionPhase phase)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return true;
            }

            AbstractPlayerController player = GameAccess.ParryEffectPlayer?.GetValue(__instance) as AbstractPlayerController;
            if (player != null && player.id == session.RemotePlayerId)
            {
                return false;
            }

            // GuestAiSuppression disables AbstractLevelEntity components on Guest mirrors/scene enemies;
            // vanilla AbstractParryEffect.OnCollision checks entity.enabled && entity.canParry, so allow
            // local Guest parries against silenced parryable entities without re-enabling their AI.
            if (!session.IsHost && phase == CollisionPhase.Enter && hit != null && player != null && !player.IsDead && player.id == session.LocalPlayerId
                && !(GameAccess.ParryEffectCancel != null && (bool)GameAccess.ParryEffectCancel.GetValue(__instance)))
            {
                AbstractLevelEntity entity = hit.GetComponent<AbstractLevelEntity>();
                if (entity != null && !entity.enabled && entity.canParry && entity.gameObject.activeInHierarchy
                    && GameAccess.ParryEffectEntities?.GetValue(__instance) is System.Collections.Generic.List<AbstractLevelEntity> entities
                    && !entities.Contains(entity))
                {
                    entities.Add(entity);
                    bool didHit = GameAccess.ParryEffectDidHitSomething != null && (bool)GameAccess.ParryEffectDidHitSomething.GetValue(__instance);
                    if (!didHit && GameAccess.ParryEffectHitCr != null
                        && GameAccess.ParryEffectHitCr.Invoke(__instance, new object[] { false }) is System.Collections.IEnumerator routine)
                    {
                        __instance.StartCoroutine(routine);
                    }
                }
                else if (hit.GetComponent<AbstractProjectile>() == null
                    && hit.GetComponent<CollisionChild>() == null
                    && hit.GetComponentInParent<AbstractProjectile>() is AbstractProjectile parentProj
                    && parentProj.CanParry
                    && GameAccess.ParryEffectProjectiles?.GetValue(__instance) is System.Collections.Generic.List<AbstractProjectile> projs
                    && !projs.Contains(parentProj))
                {
                    projs.Add(parentProj);
                    bool didHit = GameAccess.ParryEffectDidHitSomething != null && (bool)GameAccess.ParryEffectDidHitSomething.GetValue(__instance);
                    if (!didHit && GameAccess.ParryEffectHitCr != null
                        && GameAccess.ParryEffectHitCr.Invoke(__instance, new object[] { false }) is System.Collections.IEnumerator routine)
                    {
                        __instance.StartCoroutine(routine);
                    }
                }
            }
            return true;
        }

        [HarmonyPatch("OnPaused")]
        [HarmonyPostfix]
        private static void OnPaused_Postfix(AbstractParryEffect __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return;
            }

            AbstractPlayerController player = GameAccess.ParryEffectPlayer?.GetValue(__instance) as AbstractPlayerController;
            if (player == null || player.id != session.LocalPlayerId)
            {
                return;
            }

            Vector2 sparkPos = __instance.transform.position;
            byte targetKind = 0;
            string targetName = string.Empty;
            Vector2 targetPos = sparkPos;
            uint targetNetId = 0;

            if (GameAccess.ParryEffectProjectiles?.GetValue(__instance) is System.Collections.Generic.List<AbstractProjectile> projs && projs.Count > 0 && projs[0] != null)
            {
                targetKind = 1;
                targetName = projs[0].name;
                targetPos = projs[0].transform.position;
                targetNetId = EntityTracker.Instance != null ? EntityTracker.Instance.NetIdOf(projs[0]) : 0u;
            }
            else if (GameAccess.ParryEffectSwitches?.GetValue(__instance) is System.Collections.Generic.List<ParrySwitch> switches && switches.Count > 0 && switches[0] != null)
            {
                if (!(switches[0] is PlayerDeathParrySwitch))
                {
                    targetKind = 2;
                    targetName = switches[0].name;
                    targetPos = switches[0].transform.position;
                }
            }
            else if (GameAccess.ParryEffectEntities?.GetValue(__instance) is System.Collections.Generic.List<AbstractLevelEntity> entities && entities.Count > 0 && entities[0] != null)
            {
                targetKind = 3;
                targetName = entities[0].name;
                targetPos = entities[0].transform.position;
            }

            bool hitEnemy = (player is LevelPlayerController lc && lc.parryController != null && lc.parryController.HasHitEnemy)
                || (player is PlanePlayerController pc && pc.parryController != null && pc.parryController.HasHitEnemy);

            PlayerSyncController.Instance?.SendParryHit(player, hitEnemy, sparkPos, targetKind, targetName, targetPos, targetNetId);
        }
    }

    [HarmonyPatch(typeof(PlayerDamageReceiver))]
    internal static class PlayerDamageSyncPatches
    {
        [HarmonyPatch("TakeDamage")]
        [HarmonyPrefix]
        private static bool TakeDamage_Prefix(PlayerDamageReceiver __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return true;
            }
            AbstractPlayerController p = GameAccess.PlayerDamageReceiverPlayer?.GetValue(__instance) as AbstractPlayerController;
            if (p != null && p.id == session.RemotePlayerId)
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch("TakeDamage")]
        [HarmonyPostfix]
        private static void TakeDamage_Postfix(PlayerDamageReceiver __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return;
            }
            AbstractPlayerController p = GameAccess.PlayerDamageReceiverPlayer?.GetValue(__instance) as AbstractPlayerController;
            if (p != null && p.id == session.LocalPlayerId)
            {
                PlayerSyncController.Instance?.SendLocalHealthState(p);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerStatsManager))]
    internal static class PlayerStatsSyncPatches
    {
        private static void EmitLocalHealth(PlayerStatsManager stats)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && !SyncScope.IsActive(SyncDomain.PlayerAction) && stats != null && stats.basePlayer != null && stats.basePlayer.id == session.LocalPlayerId)
            {
                PlayerSyncController.Instance?.SendLocalHealthState(stats.basePlayer);
            }
        }

        [HarmonyPatch("OnParry")]
        [HarmonyPostfix]
        private static void OnParry_Postfix(PlayerStatsManager __instance) => EmitLocalHealth(__instance);

        // The meter also fills while dealing damage, which raised no event the partner heard about.
        // Send right away when a card fills or empties, otherwise at most ~6 times per second.
        private static float _nextSuperSend;
        private static int _lastSentCards = -1;

        [HarmonyPatch("OnSuperChanged")]
        [HarmonyPostfix]
        private static void OnSuperChanged_Postfix(PlayerStatsManager __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction) || __instance == null
                || __instance.basePlayer == null || __instance.basePlayer.id != session.LocalPlayerId)
            {
                return;
            }
            int cards = Mathf.FloorToInt(__instance.SuperMeter / 10f);
            if (cards != _lastSentCards || Time.realtimeSinceStartup >= _nextSuperSend)
            {
                _lastSentCards = cards;
                _nextSuperSend = Time.realtimeSinceStartup + 0.15f;
                PlayerSyncController.Instance?.SendLocalHealthState(__instance.basePlayer);
            }
        }

        [HarmonyPatch("OnEx")]
        [HarmonyPostfix]
        private static void OnEx_Postfix(PlayerStatsManager __instance) => EmitLocalHealth(__instance);

        [HarmonyPatch("OnSuper")]
        [HarmonyPostfix]
        private static void OnSuper_Postfix(PlayerStatsManager __instance) => EmitLocalHealth(__instance);

        [HarmonyPatch("OnStatsDeath")]
        [HarmonyPostfix]
        private static void OnStatsDeath_Postfix(PlayerStatsManager __instance) => EmitLocalHealth(__instance);

        [HarmonyPatch("OnPreRevive")]
        [HarmonyPostfix]
        private static void OnPreRevive_Postfix(PlayerStatsManager __instance) => EmitLocalHealth(__instance);

        [HarmonyPatch("OnRevive")]
        [HarmonyPostfix]
        private static void OnRevive_Postfix(PlayerStatsManager __instance) => EmitLocalHealth(__instance);

        [HarmonyPatch("OnPartnerStealHealth")]
        [HarmonyPostfix]
        private static void OnPartnerStealHealth_Postfix(PlayerStatsManager __instance) => EmitLocalHealth(__instance);
    }

    [HarmonyPatch(typeof(PlayerDeathEffect))]
    internal static class PlayerDeathEffectSyncPatches
    {
        [HarmonyPatch("Init", new[] { typeof(PlayerId), typeof(PlayerInput), typeof(Vector2), typeof(int), typeof(PlayerMode), typeof(bool) })]
        [HarmonyPostfix]
        private static void Init_Postfix(PlayerDeathEffect __instance, PlayerId playerId)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive)
            {
                SpriteRenderer cuphead = GameAccess.DeathEffectCuphead?.GetValue(__instance) as SpriteRenderer;
                SpriteRenderer mugman = GameAccess.DeathEffectMugman?.GetValue(__instance) as SpriteRenderer;
                SpriteRenderer chalice = GameAccess.DeathEffectChalice?.GetValue(__instance) as SpriteRenderer;
                SpriteRenderer active = GameAccess.DeathEffectSpriteRenderer?.GetValue(__instance) as SpriteRenderer;
                SpriteRenderer fx = GameAccess.DeathEffectEffect?.GetValue(__instance) as SpriteRenderer;
                SpriteRenderer chaliceFx = GameAccess.DeathEffectChaliceEffect?.GetValue(__instance) as SpriteRenderer;
                AbstractPlayerController deadPlayer = PlayerManager.GetPlayer(playerId);
                bool isChalice = deadPlayer != null && deadPlayer.stats != null && deadPlayer.stats.isChalice;

                int activeCount = (cuphead != null && cuphead.gameObject.activeSelf ? 1 : 0)
                    + (mugman != null && mugman.gameObject.activeSelf ? 1 : 0)
                    + (chalice != null && chalice.gameObject.activeSelf ? 1 : 0);
                if (activeCount > 1 && active != null)
                {
                    if (cuphead != null) cuphead.gameObject.SetActive(cuphead == active);
                    if (mugman != null) mugman.gameObject.SetActive(mugman == active);
                    if (chalice != null) chalice.gameObject.SetActive(chalice == active);
                    session.Log?.LogWarning("PlayerDeathEffect had multiple ghost sprites active for " + playerId + "; forced exclusive active sprite.");
                }
                session.Log?.LogInfo("PlayerDeathEffect.Init " + playerId + " (isChalice=" + isChalice
                    + ", chaliceActive=" + (chalice != null && chalice.gameObject.activeSelf)
                    + ", mugmanActive=" + (mugman != null && mugman.gameObject.activeSelf)
                    + ", cupheadActive=" + (cuphead != null && cuphead.gameObject.activeSelf)
                    + ", fx=" + (fx != null && fx.enabled)
                    + ", chaliceFx=" + (chaliceFx != null && chaliceFx.enabled) + ").");

                PlayerSyncController.Instance?.RegisterDeathEffect(__instance, playerId);
            }
        }

        [HarmonyPatch("OnAnimationComplete")]
        [HarmonyPostfix]
        private static void OnAnimationComplete_Postfix(PlayerDeathEffect __instance)
        {
            PlayerSyncController.Instance?.NotifyDeathEffectAnimCompleted(__instance);
        }

        [HarmonyPatch("OnAnimationCompletePlane")]
        [HarmonyPostfix]
        private static void OnAnimationCompletePlane_Postfix(PlayerDeathEffect __instance)
        {
            PlayerSyncController.Instance?.NotifyDeathEffectAnimCompleted(__instance);
        }

        [HarmonyPatch("OnDestroy")]
        [HarmonyPostfix]
        private static void OnDestroy_Postfix(PlayerDeathEffect __instance)
        {
            PlayerSyncController.Instance?.UnregisterDeathEffect(__instance);
        }

        [HarmonyPatch("OnParrySwitch")]
        [HarmonyPostfix]
        private static void OnParrySwitch_Postfix(PlayerDeathEffect __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return;
            }
            PlayerId deadId = (PlayerId)GameAccess.DeathEffectPlayerId.GetValue(__instance);
            PlayerSyncController.Instance?.SendPlayerRevived(deadId, __instance.transform.position, isSteal: false);
        }

        [HarmonyPatch("ReviveOutOfFrame")]
        [HarmonyPrefix]
        private static bool ReviveOutOfFrame_Prefix(PlayerDeathEffect __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return true;
            }
            // Only the dead player's owner reads Jump input for out-of-frame steal revive.
            PlayerId deadId = (PlayerId)GameAccess.DeathEffectPlayerId.GetValue(__instance);
            return deadId == session.LocalPlayerId;
        }

        [HarmonyPatch("ReviveOutOfFrame")]
        [HarmonyPostfix]
        private static void ReviveOutOfFrame_Postfix(PlayerDeathEffect __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return;
            }
            PlayerId deadId = (PlayerId)GameAccess.DeathEffectPlayerId.GetValue(__instance);
            if (deadId == session.LocalPlayerId)
            {
                PlayerSyncController.Instance?.SendPlayerRevived(deadId, __instance.transform.position, isSteal: true);
            }
        }
    }

    [HarmonyPatch(typeof(PlanePlayerAnimationController))]
    internal static class PlanePlayerAnimSyncPatches
    {
        // Remote plane shrink state is driven by snapshots; running HandleShrunk on the remote peer
        // reads empty local input and spams Shrink_Out / player_plane_expand every snapshot tick.
        [HarmonyPatch("HandleShrunk")]
        [HarmonyPrefix]
        private static bool HandleShrunk_Prefix(PlanePlayerAnimationController __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || __instance == null || __instance.player == null)
            {
                return true;
            }
            return __instance.player.id != session.RemotePlayerId;
        }
    }
}
