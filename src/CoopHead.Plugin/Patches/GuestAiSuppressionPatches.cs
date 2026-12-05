using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Patches
{
    /// <summary>
    /// Thin-Guest AI shutdown (docs/SYNC_CONTRACT.md D2): on the guest, boss pattern loops, phase scripts,
    /// platform managers and Run &amp; Gun spawners do not run. Boss bodies and host mirrors keep only their
    /// Animator, Renderer, Collider2D, DamageReceiver and collision/parry hooks.
    /// </summary>
    internal static class GuestAiSuppression
    {
        private static readonly HashSet<MethodInfo> Patched = new HashSet<MethodInfo>();

        internal static bool IsGuestSession()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && !session.IsHost;
        }

        internal static bool IsGuestBattleLevel()
        {
            return IsGuestSession() && Level.Current != null && Level.Current.LevelType == Level.Type.Battle;
        }

        public static void Initialize(Harmony harmony)
        {
            MethodInfo battlePrefix = AccessTools.Method(typeof(GuestAiSuppression), nameof(SkipGuestBattle_Prefix));
            HarmonyMethod hm = new HarmonyMethod(battlePrefix);
            Type levelBase = typeof(Level);
            Type platforming = typeof(PlatformingLevel);

            int count = 0;
            foreach (Type t in levelBase.Assembly.GetTypes())
            {
                if (!t.IsSubclassOf(levelBase) || t == platforming || t.IsSubclassOf(platforming))
                {
                    continue;
                }
                count += PatchDeclared(harmony, t, "OnLevelStart", hm);
                count += PatchDeclared(harmony, t, "OnStateChanged", hm);
            }
            CoopSessionManager.Instance?.Log?.LogInfo("Thin-Guest: patched " + count + " boss OnLevelStart/OnStateChanged overrides.");
        }

        private static int PatchDeclared(Harmony harmony, Type t, string methodName, HarmonyMethod prefix)
        {
            MethodInfo m = t.GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (m == null || m.IsAbstract || !Patched.Add(m))
            {
                return 0;
            }
            try
            {
                harmony.Patch(m, prefix: prefix);
                return 1;
            }
            catch (Exception ex)
            {
                CoopSessionManager.Instance?.Log?.LogWarning("Thin-Guest: could not patch " + t.Name + "." + methodName + ": " + ex.Message);
                return 0;
            }
        }

        private static bool SkipGuestBattle_Prefix()
        {
            return !IsGuestBattleLevel();
        }

        /// <summary>
        /// Stops AI coroutines and Update/FixedUpdate on a boss body or host mirror while keeping
        /// Animator, Renderer, Collider2D, DamageReceiver, and collision/parry handlers working.
        /// </summary>
        public static void SilenceComponentTree(AbstractMonoBehaviour root)
        {
            if (root == null)
            {
                return;
            }

            AbstractPausableComponent[] comps = root.GetComponentsInChildren<AbstractPausableComponent>(true);
            for (int i = 0; i < comps.Length; i++)
            {
                AbstractPausableComponent c = comps[i];
                if (c == null || c is DamageReceiver || c is AbstractPlayerController || c is Effect || c is AbstractSwitch)
                {
                    continue;
                }
                c.StopAllCoroutines();
                if (!(c is LevelPlatform))
                {
                    c.enabled = false;
                }
            }
        }
    }

    // Animation events on replicated Animators (e.g. FrogsLevelTall.OnMorphAnimationComplete or
    // VeggiesLevelOnion.StartCrying) fire even when Behaviour.enabled == false; prevent silenced guest
    // enemy components from starting local AI/attack coroutines.
    [HarmonyPatch(typeof(MonoBehaviour))]
    internal static class GuestCoroutineSuppressionPatches
    {
        [HarmonyPatch("StartCoroutine", new[] { typeof(IEnumerator) })]
        [HarmonyPrefix]
        private static bool StartCoroutine_Prefix(MonoBehaviour __instance, ref Coroutine __result)
        {
            if (GuestAiSuppression.IsGuestSession()
                && Level.Current != null
                && Level.Current.LevelType != Level.Type.Tutorial
                && __instance is AbstractMonoBehaviour mb
                && EntityTracker.Instance != null
                && EntityTracker.Instance.IsAiSuppressedOnGuest(mb))
            {
                __result = null;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PlatformingLevelEnemySpawner))]
    internal static class PlatformingSpawnerSuppressionPatches
    {
        [HarmonyPatch("StartSpawning")]
        [HarmonyPrefix]
        private static bool StartSpawning_Prefix() => !GuestAiSuppression.IsGuestSession();

        [HarmonyPatch("Spawn")]
        [HarmonyPrefix]
        private static bool Spawn_Prefix() => !GuestAiSuppression.IsGuestSession();
    }

    [HarmonyPatch(typeof(DragonLevelPlatformManager))]
    internal static class DragonPlatformSuppressionPatches
    {
        [HarmonyPatch("Init")]
        [HarmonyPrefix]
        private static bool Init_Prefix() => !GuestAiSuppression.IsGuestSession();

        [HarmonyPatch("UpdateProperties")]
        [HarmonyPrefix]
        private static bool UpdateProperties_Prefix() => !GuestAiSuppression.IsGuestSession();
    }

    // Only two gameplay classes override OnTriggerEnter2D directly (bypassing AbstractCollidableObject).
    [HarmonyPatch(typeof(FlyingMermaidLevelSplashManager))]
    internal static class MermaidSplashSuppressionPatches
    {
        [HarmonyPatch("OnTriggerEnter2D", new[] { typeof(Collider2D) })]
        [HarmonyPrefix]
        private static bool OnTriggerEnter2D_Prefix() => !GuestAiSuppression.IsGuestSession();
    }

    [HarmonyPatch(typeof(PirateLevelSquidProjectile))]
    internal static class PirateSquidInkIsolationPatches
    {
        [HarmonyPatch("OnTriggerEnter2D", new[] { typeof(Collider2D) })]
        [HarmonyPrefix]
        private static bool OnTriggerEnter2D_Prefix(Collider2D collider)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || collider == null)
            {
                return true;
            }
            string otherName = collider.name;
            if (otherName == session.RemotePlayerId.ToString())
            {
                return false;
            }
            if (!session.IsHost && otherName == "Level_Ground")
            {
                return false;
            }
            return true;
        }
    }
}
