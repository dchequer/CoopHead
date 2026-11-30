using CoopHead.Core.Sync;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;

namespace CoopHead.Plugin.Patches
{
    // Shared results score (ScoreSync): every place the game adds to Level.ScoringData for a player.
    [HarmonyPatch(typeof(PlayerStatsManager))]
    internal static class ScoreSyncStatsPatches
    {
        private static bool Active => CoopSessionManager.Instance != null && CoopSessionManager.Instance.IsActive;

        // numTimesHit
        [HarmonyPatch("TakeDamage")]
        [HarmonyPrefix]
        private static void TakeDamage_Prefix(out ScoreCounts __state) => __state = ScoreSync.Read();

        [HarmonyPatch("TakeDamage")]
        [HarmonyPostfix]
        private static void TakeDamage_Postfix(PlayerStatsManager __instance, ScoreCounts __state)
        {
            if (Active && __instance.basePlayer != null)
            {
                ScoreSync.Attribute(__state, __instance.basePlayer.id);
            }
        }

        // numParries
        [HarmonyPatch("OnParry")]
        [HarmonyPrefix]
        private static void OnParry_Prefix(out ScoreCounts __state) => __state = ScoreSync.Read();

        [HarmonyPatch("OnParry")]
        [HarmonyPostfix]
        private static void OnParry_Postfix(PlayerStatsManager __instance, ScoreCounts __state)
        {
            if (Active && __instance.basePlayer != null)
            {
                ScoreSync.Attribute(__state, __instance.basePlayer.id);
            }
        }
    }

    // superMeterUsed: EX and super hits, attributed to the projectile's player.
    [HarmonyPatch(typeof(MeterScoreTracker))]
    internal static class ScoreSyncMeterPatches
    {
        [HarmonyPatch("OnDealDamage")]
        [HarmonyPrefix]
        private static void OnDealDamage_Prefix(out ScoreCounts __state) => __state = ScoreSync.Read();

        [HarmonyPatch("OnDealDamage")]
        [HarmonyPostfix]
        private static void OnDealDamage_Postfix(DamageDealer damageDealer, ScoreCounts __state)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && damageDealer != null)
            {
                ScoreSync.Attribute(__state, damageDealer.PlayerId);
            }
        }
    }
}
