using CoopHead.Core.Sync;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Patches
{
    // EntityTracker feed: base Awake catches newly instantiated collidables, and ObjectPool patches catch
    // pooled spawns/recycles that reuse existing GameObjects without re-running Awake.
    [HarmonyPatch(typeof(AbstractPausableComponent))]
    internal static class EntityTrackerAwakePatches
    {
        [HarmonyPatch("Awake")]
        [HarmonyPostfix]
        private static void Awake_Postfix(AbstractPausableComponent __instance)
        {
            EntityTracker tracker = EntityTracker.Instance;
            if (tracker != null && CoopSessionManager.Instance != null && CoopSessionManager.Instance.IsActive)
            {
                tracker.OnAwake(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(AbstractCollidableObject))]
    internal static class EntityTrackerDestroyPatches
    {
        [HarmonyPatch("OnDestroy")]
        [HarmonyPostfix]
        private static void OnDestroy_Postfix(AbstractCollidableObject __instance)
        {
            EntityTracker.Instance?.OnDestroyed(__instance);
        }
    }

    [HarmonyPatch(typeof(ObjectPool))]
    internal static class ObjectPoolSyncPatches
    {
        [HarmonyPatch("Spawn", new[] { typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion) })]
        [HarmonyPostfix]
        private static void Spawn_Postfix(GameObject __result)
        {
            EntityTracker tracker = EntityTracker.Instance;
            if (tracker != null && CoopSessionManager.Instance != null && CoopSessionManager.Instance.IsActive)
            {
                tracker.OnPooledSpawned(__result);
            }
        }

        [HarmonyPatch("Recycle", new[] { typeof(GameObject), typeof(GameObject) })]
        [HarmonyPrefix]
        private static void Recycle_Prefix(GameObject obj)
        {
            EntityTracker tracker = EntityTracker.Instance;
            if (tracker != null && CoopSessionManager.Instance != null && CoopSessionManager.Instance.IsActive)
            {
                tracker.OnPooledRecycled(obj);
            }
        }

        [HarmonyPatch("RecycleAll", new[] { typeof(GameObject) })]
        [HarmonyPrefix]
        private static void RecycleAllPrefab_Prefix(GameObject prefab)
        {
            EntityTracker tracker = EntityTracker.Instance;
            if (tracker != null && CoopSessionManager.Instance != null && CoopSessionManager.Instance.IsActive)
            {
                tracker.OnPooledRecycleAll(prefab);
            }
        }

        [HarmonyPatch("RecycleAll", new System.Type[0])]
        [HarmonyPrefix]
        private static void RecycleAll_Prefix()
        {
            EntityTracker tracker = EntityTracker.Instance;
            if (tracker != null && CoopSessionManager.Instance != null && CoopSessionManager.Instance.IsActive)
            {
                tracker.OnPooledRecycleAll(null);
            }
        }
    }

    // Replicated entity collisions (docs/SYNC_CONTRACT.md D8):
    // - Suppress unverified/stray guest spawns before LateUpdate classifies them (zero 1-frame phantom hits).
    // - A spawned entity never reacts to the partner's proxy unless the host is replaying GuestHazardHit.
    // - EntityReplicator.CollidingEntity tracks which mirror hit the guest locally.
    [HarmonyPatch(typeof(AbstractCollidableObject))]
    internal static class EntityCollisionPatches
    {
        [HarmonyPatch("checkCollision")]
        [HarmonyPrefix]
        internal static bool CheckCollision_Prefix(AbstractCollidableObject __instance, Collider2D col, CollisionPhase phase, out AbstractCollidableObject __state)
        {
            __state = EntityReplicator.CollidingEntity;
            CoopSessionManager session = CoopSessionManager.Instance;
            EntityTracker tracker = EntityTracker.Instance;
            if (session == null || !session.IsActive || tracker == null || !tracker.LevelStarted)
            {
                return true;
            }
            if (!session.IsHost && tracker.IsSuppressed(__instance))
            {
                if (EntityTracker.IsIgnored(__instance))
                {
                    tracker.UnsuppressIfPlayerOwned(__instance);
                }
                else
                {
                    return false;
                }
            }
            if (!session.IsHost && EntityReplicator.Instance != null
                && EntityReplicator.Instance.TryHandleGuestHazardCollision(__instance, col, phase))
            {
                return false;
            }
            uint id = tracker.NetIdOf(__instance);
            if (id == 0)
            {
                return true;
            }
            AbstractCollidableObject targetEntity = tracker.Registry.TryGet(id, out AbstractCollidableObject ownerObj) && ownerObj != null
                ? ownerObj
                : __instance;
            if (col != null && !EntityReplicator.ReplayingGuestHit && IsHazardForProxy(targetEntity, id))
            {
                AbstractPlayerController owner = col.GetComponentInParent<AbstractPlayerController>();
                if (owner != null && owner.id == session.RemotePlayerId)
                {
                    return false;
                }
            }
            EntityReplicator.CollidingEntity = targetEntity;
            return true;
        }

        private static bool IsHazardForProxy(AbstractCollidableObject c, uint id)
        {
            if (c is LevelPlatform || c is AbstractSwitch)
            {
                return false;
            }
            if (EntityRegistry<AbstractCollidableObject>.KindOf(id) == EntityKind.Spawned)
            {
                return true;
            }
            return c is AbstractLevelEntity || c is AbstractProjectile;
        }

        [HarmonyPatch("checkCollision")]
        [HarmonyPostfix]
        internal static void CheckCollision_Postfix(AbstractCollidableObject __state)
        {
            EntityReplicator.CollidingEntity = __state;
        }
    }

    // AbstractProjectile overrides checkCollision with a lifetime < SafeTime early return before base.checkCollision.
    // Patch it too so Guest mirrors (where Update() is silenced and lifetime stays 0) still detect player hits.
    [HarmonyPatch(typeof(AbstractProjectile))]
    internal static class EntityProjectileCollisionPatches
    {
        [HarmonyPatch("checkCollision")]
        [HarmonyPrefix]
        private static bool CheckCollision_Prefix(AbstractProjectile __instance, Collider2D col, CollisionPhase phase, out AbstractCollidableObject __state)
        {
            return EntityCollisionPatches.CheckCollision_Prefix(__instance, col, phase, out __state);
        }

        [HarmonyPatch("checkCollision")]
        [HarmonyPostfix]
        private static void CheckCollision_Postfix(AbstractCollidableObject __state)
        {
            EntityCollisionPatches.CheckCollision_Postfix(__state);
        }
    }

    [HarmonyPatch(typeof(PlayerDamageReceiver))]
    internal static class GuestHazardHitPatches
    {
        [HarmonyPatch("TakeDamage")]
        [HarmonyPrefix]
        private static void TakeDamage_Prefix(PlayerDamageReceiver __instance, out int __state)
        {
            AbstractPlayerController p = GameAccess.PlayerDamageReceiverPlayer?.GetValue(__instance) as AbstractPlayerController;
            __state = p != null && p.stats != null ? p.stats.Health : -1;
        }

        [HarmonyPatch("TakeDamage")]
        [HarmonyPostfix]
        private static void TakeDamage_Postfix(PlayerDamageReceiver __instance, int __state)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            AbstractCollidableObject hazard = EntityReplicator.CollidingEntity;
            if (session == null || !session.IsActive || session.IsHost || hazard == null || __state < 0)
            {
                return;
            }
            AbstractPlayerController p = GameAccess.PlayerDamageReceiverPlayer?.GetValue(__instance) as AbstractPlayerController;
            if (p != null && p.id == session.LocalPlayerId && p.stats != null && p.stats.Health < __state)
            {
                EntityReplicator.Instance?.OnLocalPlayerHitBy(hazard);
            }
        }
    }
}
