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
