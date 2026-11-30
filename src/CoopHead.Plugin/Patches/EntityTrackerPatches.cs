using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;

namespace CoopHead.Plugin.Patches
{
    // Phase 5b: feed EntityTracker. AbstractPausableComponent.Awake is the base Awake every collidable
    // reaches through base.Awake() (AbstractMonoBehaviour.Awake is too small to patch reliably: Mono may
    // inline it). Projectiles, minions and hazards are created by Create(), Object.Instantiate and
    // InstantiatePrefab alike, and all of them run Awake.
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
}

namespace CoopHead.Plugin.Patches
{
    using CoopHead.Core.Sync;
    using UnityEngine;

    // Phase 5c collisions of replicated entities (docs/SYNC_CONTRACT.md D7).
    // - A spawned entity never reacts to the partner's proxy: on the host the guest decides its own hits, and
    //   on the guest a mirror touching the host's proxy must not end early. (Damage to a proxy was already
    //   dropped by PlayerDamageSyncPatches; this also stops the hazard from dying or bursting on it.)
    //   The host replays a reported GuestHazardHit with EntityReplicator.ReplayingGuestHit set.
    // - While a registered entity runs its collision code, EntityReplicator.CollidingEntity names it, so the
    //   guest knows which mirror hurt its player.
    [HarmonyPatch(typeof(AbstractCollidableObject))]
    internal static class EntityCollisionPatches
    {
        [HarmonyPatch("checkCollision")]
        [HarmonyPrefix]
        private static bool CheckCollision_Prefix(AbstractCollidableObject __instance, Collider2D col, out AbstractCollidableObject __state)
        {
            __state = EntityReplicator.CollidingEntity;
            CoopSessionManager session = CoopSessionManager.Instance;
            EntityTracker tracker = EntityTracker.Instance;
            if (session == null || !session.IsActive || tracker == null || !tracker.LevelStarted
                || !tracker.Registry.TryGetId(__instance, out uint id))
            {
                return true;
            }
            if (EntityRegistry<AbstractCollidableObject>.KindOf(id) == EntityKind.Spawned && col != null && !EntityReplicator.ReplayingGuestHit)
            {
                AbstractPlayerController owner = col.GetComponentInParent<AbstractPlayerController>();
                if (owner != null && owner.id == session.RemotePlayerId)
                {
                    return false;
                }
            }
            EntityReplicator.CollidingEntity = __instance;
            return true;
        }

        [HarmonyPatch("checkCollision")]
        [HarmonyPostfix]
        private static void CheckCollision_Postfix(AbstractCollidableObject __state)
        {
            EntityReplicator.CollidingEntity = __state;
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

namespace CoopHead.Plugin.Patches
{
    // D13: only the host ends a mirror. A mirror is a bare prefab instance, so its own distance or lifetime
    // timer could end it before the host's projectile; those deaths are skipped for mirrors.
    [HarmonyPatch(typeof(AbstractProjectile))]
    internal static class MirrorLifetimePatches
    {
        private static bool IsMirror(AbstractProjectile p)
        {
            EntityReplicator rep = EntityReplicator.Instance;
            return rep != null && rep.IsMirror(p);
        }

        [HarmonyPatch("OnDieDistance")]
        [HarmonyPrefix]
        private static bool OnDieDistance_Prefix(AbstractProjectile __instance) => !IsMirror(__instance);

        [HarmonyPatch("OnDieLifetime")]
        [HarmonyPrefix]
        private static bool OnDieLifetime_Prefix(AbstractProjectile __instance) => !IsMirror(__instance);
    }
}
