using CoopHead.Core.Sync;
using System.Collections.Generic;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Patches
{
    [HarmonyPatch(typeof(Level))]
    internal static class LevelLifecycleSyncPatches
    {
        [HarmonyPatch("Awake")]
        [HarmonyPrefix]
        private static void Awake_Prefix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive)
            {
                LevelSyncController.Instance?.ResetSceneRegistry();
                EntityTracker.Instance?.ResetLevel();
                ScoreSync.ResetLevel();
                PatternSync.ResetLevel();
                PlayerSyncController.Instance?.ResetSceneState();
                UnityEngine.Random.InitState(SceneCoordinator.CurrentLevelSeed);
            }
        }

        // Every Level subclass calls base.Start(); hold the freshly loaded level until the partner has it too.
        [HarmonyPatch("Start")]
        [HarmonyPrefix]
        private static void Start_Prefix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive)
            {
                EntityTracker.Instance?.OnLevelStart();
                SceneCoordinator.Instance?.BeginLevelStartBarrier();
            }
        }

        [HarmonyPatch("CreatePlayers")]
        [HarmonyPrefix]
        private static void CreatePlayers_Prefix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive)
            {
                // Re-apply seed right before Rand.Bool() decides Ms. Chalice conflicts if any.
                UnityEngine.Random.InitState(SceneCoordinator.CurrentLevelSeed ^ 0x5A5A);
            }
        }

        // Diagnostics: a guest once reached the house after the tutorial with no players on screen.
        [HarmonyPatch("CreatePlayers")]
        [HarmonyPostfix]
        private static void CreatePlayers_Postfix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive)
            {
                AbstractPlayerController p1 = PlayerManager.GetPlayer(PlayerId.PlayerOne);
                AbstractPlayerController p2 = PlayerManager.GetPlayer(PlayerId.PlayerTwo);
                session.Log?.LogInfo("Players created in " + SceneLoader.SceneName + ": P1=" + Describe(p1) + ", P2=" + Describe(p2)
                    + ", multiplayer=" + PlayerManager.Multiplayer);
            }
        }

        private static string Describe(AbstractPlayerController p)
        {
            return p == null ? "missing" : (p.gameObject.activeInHierarchy ? "active" : "inactive");
        }

        [HarmonyPatch("zHack_OnStateChanged")]
        [HarmonyPostfix]
        private static void StateChanged_Postfix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && session.IsHost)
            {
                LevelSyncController.Instance?.BroadcastBossPhaseChange();
            }
        }

        [HarmonyPatch("zHack_OnWin")]
        [HarmonyPrefix]
        private static bool OnWin_Prefix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return true;
            }
            if (session.IsHost)
            {
                LevelSyncController.Instance?.BroadcastLevelOutcome(true);
                return true;
            }
            return SyncScope.IsActive(SyncDomain.AuthoritativeOutcome);
        }

        [HarmonyPatch("_OnLose")]
        [HarmonyPrefix]
        private static bool OnLose_Prefix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return true;
            }
            if (session.IsHost)
            {
                LevelSyncController.Instance?.BroadcastLevelOutcome(false);
                return true;
            }
            return SyncScope.IsActive(SyncDomain.AuthoritativeOutcome);
        }
    }

    [HarmonyPatch(typeof(DamageReceiver))]
    internal static class DamageReceiverSyncPatches
    {
        [HarmonyPatch("Awake")]
        [HarmonyPostfix]
        private static void Awake_Postfix(DamageReceiver __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive)
            {
                LevelSyncController.Instance?.RegisterReceiver(__instance);
            }
        }

        [HarmonyPatch("TakeDamage")]
        [HarmonyPrefix]
        private static bool TakeDamage_Prefix(DamageReceiver __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || session.IsHost || SyncScope.IsActive(SyncDomain.AuthoritativeDamage))
            {
                return true;
            }

            if (__instance is PlayerDamageReceiver || __instance.type == DamageReceiver.Type.Player)
            {
                return true;
            }

            // Guest never applies un-authorized enemy/boss DamageReceiver damage locally.
            return false;
        }

        [HarmonyPatch("TakeDamage")]
        [HarmonyPostfix]
        private static void TakeDamage_Postfix(DamageReceiver __instance, DamageDealer.DamageInfo info)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || !session.IsHost)
            {
                return;
            }
            if (__instance is PlayerDamageReceiver || __instance.type == DamageReceiver.Type.Player)
            {
                return;
            }
            LevelSyncController.Instance?.BroadcastAuthoritativeReceiverHit(__instance, info);
        }
    }

    [HarmonyPatch(typeof(DamageDealer))]
    internal static class DamageDealerSyncPatches
    {
        [HarmonyPatch("DealDamage")]
        [HarmonyPrefix]
        private static bool DealDamage_Prefix(DamageDealer __instance, GameObject hit, ref float __result)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || SyncScope.IsActive(SyncDomain.AuthoritativeDamage))
            {
                return true;
            }

            if (hit == null)
            {
                return true;
            }

            DamageReceiver receiver = hit.GetComponent<DamageReceiver>();
            if (receiver == null)
            {
                DamageReceiverChild child = hit.GetComponent<DamageReceiverChild>();
                if (child != null && child.enabled)
                {
                    receiver = child.Receiver;
                }
            }

            if (receiver == null || !receiver.enabled || receiver is PlayerDamageReceiver || receiver.type == DamageReceiver.Type.Player)
            {
                return true;
            }

            var typesMgr = GameAccess.DamageDealerDamageTypes?.GetValue(__instance) as DamageDealer.DamageTypesManager;
            if (typesMgr != null && !typesMgr.GetType(receiver.type))
            {
                return true;
            }

            if (__instance.PlayerId == session.RemotePlayerId)
            {
                __result = 0f;
                return false;
            }

            if (!session.IsHost)
            {
                if (__instance.PlayerId != session.LocalPlayerId)
                {
                    __result = 0f;
                    return false;
                }

                // Match Cuphead's DamageDealer cooldown gate so Guest hits neither double-hit nor bypass damageRate.
                int instanceId = receiver.GetInstanceID();
                float damageRate = GameAccess.DamageDealerRate != null ? (float)GameAccess.DamageDealerRate.GetValue(__instance) : 0f;
                Dictionary<int, float> timers = GameAccess.DamageDealerTimers?.GetValue(__instance) as Dictionary<int, float>;
                List<int> timersList = GameAccess.DamageDealerTimersList?.GetValue(__instance) as List<int>;
                if (timers != null && timersList != null)
                {
                    if (!timers.TryGetValue(instanceId, out float timer))
                    {
                        timer = damageRate;
                        timers.Add(instanceId, damageRate);
                        timersList.Add(instanceId);
                    }
                    else if (damageRate == 0f)
                    {
                        __result = 0f;
                        return false;
                    }

                    if (timer < damageRate)
                    {
                        __result = 0f;
                        return false;
                    }

                    timers[instanceId] = 0f;
                }

                float dmg = (float)GameAccess.DamageDealerDamage.GetValue(__instance) * (float)GameAccess.DamageDealerMultiplier.GetValue(__instance);
                DamageDealer.DamageSource src = (DamageDealer.DamageSource)GameAccess.DamageDealerSource.GetValue(__instance);
                DamageDealer.Direction dir = (DamageDealer.Direction)GameAccess.DamageDealerDirection.GetValue(__instance);
                Transform originT = GameAccess.DamageDealerOrigin.GetValue(__instance) as Transform;
                Vector2 origin = originT != null ? (Vector2)originT.position : Vector2.zero;

                if (GameAccess.DamageDealerDamageDealt != null)
                {
                    GameAccess.DamageDealerDamageDealt.SetValue(__instance, __instance.DamageDealt + dmg);
                }
                if (GameAccess.DamageDealerOnDealDamage?.GetValue(__instance) is DamageDealer.OnDealDamageHandler onDealDamage)
                {
                    onDealDamage.Invoke(dmg, receiver, __instance);
                }

                LevelSyncController.Instance?.SendGuestDamageRequest(receiver, dmg, src, dir, origin, __instance.StoneTime);
                __result = dmg;
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerLevelSpreadEx))]
    internal static class SpreadExOwnerPatches
    {
        [HarmonyPatch("Init")]
        [HarmonyPrefix]
        private static void Init_Prefix(PlayerLevelSpreadEx __instance)
        {
            // Work around base Cuphead assigning childPrefab.PlayerId after creating the first child.
            if (GameAccess.SpreadExChildPrefab?.GetValue(__instance) is PlayerLevelSpreadExChild prefab)
            {
                prefab.PlayerId = __instance.PlayerId;
            }
        }
    }

    [HarmonyPatch(typeof(WeaponExploderProjectileExplosion))]
    internal static class ExploderExplosionOwnerPatches
    {
        [HarmonyPatch("OnCollisionEnemy")]
        [HarmonyPrefix]
        private static void OnCollisionEnemy_Prefix(WeaponExploderProjectileExplosion __instance)
        {
            if (GameAccess.ExploderExplosionDamageDealer?.GetValue(__instance) is DamageDealer dd &&
                dd.PlayerId == PlayerId.Any &&
                GameAccess.ExploderExplosionWeapon?.GetValue(__instance) is AbstractLevelWeapon weapon &&
                GameAccess.LevelWeaponPlayer?.GetValue(weapon) is LevelPlayerController player &&
                player != null)
            {
                GameAccess.DamageDealerPlayerId?.SetValue(dd, player.id);
            }
        }
    }

    internal static class BombExplosionOwnerContext
    {
        public static PlayerId? PendingBombOwner;
    }

    [HarmonyPatch(typeof(PlaneWeaponBombProjectile))]
    internal static class PlaneBombProjectileOwnerPatches
    {
        [HarmonyPatch("Die")]
        [HarmonyPrefix]
        private static void Die_Prefix(PlaneWeaponBombProjectile __instance)
        {
            BombExplosionOwnerContext.PendingBombOwner = __instance.PlayerId;
        }

        [HarmonyPatch("Die")]
        [HarmonyFinalizer]
        private static void Die_Finalizer()
        {
            BombExplosionOwnerContext.PendingBombOwner = null;
        }
    }

    [HarmonyPatch(typeof(PlaneWeaponBombExplosion))]
    internal static class PlaneBombExplosionOwnerPatches
    {
        [HarmonyPatch("Awake")]
        [HarmonyPostfix]
        private static void Awake_Postfix(PlaneWeaponBombExplosion __instance)
        {
            if (BombExplosionOwnerContext.PendingBombOwner.HasValue &&
                GameAccess.BombExplosionDamageDealer?.GetValue(__instance) is DamageDealer dd)
            {
                GameAccess.DamageDealerPlayerId?.SetValue(dd, BombExplosionOwnerContext.PendingBombOwner.Value);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerSuperChaliceBounceBall))]
    internal static class ChaliceBounceOwnerPatches
    {
        [HarmonyPatch("Start")]
        [HarmonyPrefix]
        private static void Start_Prefix(PlayerSuperChaliceBounceBall __instance)
        {
            if (__instance.PlayerId == PlayerId.Any &&
                GameAccess.ChaliceBounceBallSuper?.GetValue(__instance) is AbstractPlayerSuper super &&
                GameAccess.AbstractSuperPlayer?.GetValue(super) is LevelPlayerController player &&
                player != null)
            {
                __instance.PlayerId = player.id;
            }
        }
    }

    [HarmonyPatch(typeof(PlayerManager))]
    internal static class PlayerTargetSyncPatches
    {
        [HarmonyPatch("GetRandom")]
        [HarmonyPrefix]
        private static bool GetRandom_Prefix(ref AbstractPlayerController __result)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return true;
            }

            if (!session.IsHost && LevelSyncController.ConsumeTargetOverride(out PlayerId overrideId))
            {
                AbstractPlayerController target = PlayerManager.GetPlayer(overrideId);
                if (target != null)
                {
                    __result = target;
                    return false;
                }
            }
            return true;
        }

        [HarmonyPatch("GetRandom")]
        [HarmonyPostfix]
        private static void GetRandom_Postfix(AbstractPlayerController __result)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && session.IsHost && __result != null)
            {
                LevelSyncController.Instance?.BroadcastTargetSelection(__result.id);
            }
        }
    }

    [HarmonyPatch(typeof(AbstractLevelEntity))]
    internal static class LevelEntityParrySyncPatches
    {
        [HarmonyPatch("OnParry")]
        [HarmonyPostfix]
        private static void OnParry_Postfix(AbstractLevelEntity __instance, AbstractPlayerController player)
        {
            // Suppress duplicate local hit-stop if ParryEffectSyncPatches is handling the parry hit.
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && !SyncScope.IsActive(SyncDomain.AuthoritativeOutcome) && player != null && player.id == session.LocalPlayerId)
            {
                LevelSyncController.Instance?.BroadcastObjectParried(__instance.name, __instance.transform.position, player.id);
            }
        }
    }
}
