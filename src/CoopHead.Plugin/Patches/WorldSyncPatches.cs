using System.Collections.Generic;
using System.Reflection;
using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Patches
{
    [HarmonyPatch(typeof(AudioManager))]
    internal static class WorldSfxSyncPatches
    {
        private static bool ShouldInterceptWorldAudio(string key)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null
                && session.IsActive
                && Level.Current != null
                && EntityTracker.Instance != null
                && EntityTracker.Instance.LevelStarted
                && !WorldSyncController.IsLocalPlayerOrUiSfx(key);
        }

        [HarmonyPatch("Play", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool Play_Prefix(string key)
        {
            if (!ShouldInterceptWorldAudio(key))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(WorldSfxOp.Play, key);
                return true;
            }
            return false;
        }

        [HarmonyPatch("PlayLoop", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool PlayLoop_Prefix(string key)
        {
            if (!ShouldInterceptWorldAudio(key))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(WorldSfxOp.PlayLoop, key);
                return true;
            }
            return false;
        }

        [HarmonyPatch("Stop", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool Stop_Prefix(string key)
        {
            if (!ShouldInterceptWorldAudio(key))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(WorldSfxOp.Stop, key);
                return true;
            }
            return false;
        }

        [HarmonyPatch("Pause", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool Pause_Prefix(string key)
        {
            if (!ShouldInterceptWorldAudio(key))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(WorldSfxOp.Pause, key);
                return true;
            }
            return false;
        }

        [HarmonyPatch("Unpaused", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool Unpaused_Prefix(string key)
        {
            if (!ShouldInterceptWorldAudio(key))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(WorldSfxOp.Unpause, key);
                return true;
            }
            return false;
        }

        [HarmonyPatch("StopAll")]
        [HarmonyPrefix]
        private static bool StopAll_Prefix()
        {
            if (!ShouldInterceptWorldAudio(string.Empty))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(WorldSfxOp.StopAll);
                return true;
            }
            return false;
        }

        [HarmonyPatch("StartBGMAlternate", new[] { typeof(int) })]
        [HarmonyPrefix]
        private static bool StartBGMAlternate_Prefix(int index)
        {
            if (!ShouldInterceptWorldAudio(string.Empty))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(WorldSfxOp.StartBgmAlternate, string.Empty, index);
                return true;
            }
            return false;
        }

        // 3-arg FadeSFXVolume/FadeSFXVolumeLinear delegate to the 4-arg overloads with startVolume = -1.
        private static bool HandleFadeSfx(WorldSfxOp op, string key, float startVolume, float endVolume, float time)
        {
            if (!ShouldInterceptWorldAudio(key))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfxFade(op, key, startVolume, endVolume, time);
                return true;
            }
            return false;
        }

        [HarmonyPatch("FadeSFXVolume", new[] { typeof(string), typeof(float), typeof(float), typeof(float) })]
        [HarmonyPrefix]
        private static bool FadeSFXVolume_Prefix(string key, float startVolume, float endVolume, float time)
            => HandleFadeSfx(WorldSfxOp.FadeSfxVolume, key, startVolume, endVolume, time);

        [HarmonyPatch("FadeSFXVolumeLinear", new[] { typeof(string), typeof(float), typeof(float), typeof(float) })]
        [HarmonyPrefix]
        private static bool FadeSFXVolumeLinear_Prefix(string key, float startVolume, float endVolume, float time)
            => HandleFadeSfx(WorldSfxOp.FadeSfxVolumeLinear, key, startVolume, endVolume, time);
    }

    // Effects created from player weapon/super/plane code use unparented plain Effect prefabs whose
    // callers immediately dereference .transform; keep them un-suppressed on Guest and un-replicated by Host.
    [HarmonyPatch]
    internal static class PlayerEffectScopePatches
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase[] targets =
            {
                AccessTools.Method(typeof(AbstractPlaneWeapon), "fireProjectile"),
                AccessTools.Method(typeof(AbstractLevelWeapon), "fireProjectile"),
                AccessTools.Method(typeof(LevelPlayerWeaponManager), "CreateExDust"),
                AccessTools.Method(typeof(PlanePlayerAnimationController), "Breakout"),
                AccessTools.Method(typeof(PlayerSuperBeam), "OnDealDamage")
            };
            for (int i = 0; i < targets.Length; i++)
            {
                if (targets[i] != null)
                {
                    yield return targets[i];
                }
            }
        }

        [HarmonyPrefix]
        private static void Prefix() => WorldSyncController.PushLocalEffect();

        [HarmonyFinalizer]
        private static void Finalizer() => WorldSyncController.PopLocalEffect();
    }

    [HarmonyPatch(typeof(Effect))]
    internal static class WorldVfxSyncPatches
    {
        [HarmonyPatch("Create", new[] { typeof(Vector3) })]
        [HarmonyPrefix]
        private static bool CreatePos_Prefix(Effect __instance, ref Effect __result) => Create_Prefix(__instance, ref __result);

        [HarmonyPatch("Create", new[] { typeof(Vector3), typeof(Vector3) })]
        [HarmonyPrefix]
        private static bool Create_Prefix(Effect __instance, ref Effect __result)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || session.IsHost || Level.Current == null
                || EntityTracker.Instance == null || !EntityTracker.Instance.LevelStarted)
            {
                return true;
            }
            if (!WorldSyncController.IsLocalPlayerOrUiEffect(__instance))
            {
                __result = null;
                return false;
            }
            return true;
        }

        [HarmonyPatch("Initialize", new[] { typeof(Vector3), typeof(Vector3), typeof(bool) })]
        [HarmonyPostfix]
        private static void Initialize_Postfix(Effect __instance, Vector3 position, Vector3 scale)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && session.IsHost)
            {
                WorldSyncController.Instance?.HostEmitVfx(__instance, position, scale);
            }
        }
    }

    [HarmonyPatch(typeof(LevelPlayerMotor))]
    internal static class GuestExternalForcePatches
    {
        [HarmonyPatch("Move")]
        [HarmonyPrefix]
        private static void Move_Prefix(LevelPlayerMotor __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && !session.IsHost)
            {
                WorldSyncController.Instance?.ApplyGuestExternalForces(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(CupheadLevelCamera))]
    internal static class GuestCameraSyncPatches
    {
        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static bool Update_Prefix(CupheadLevelCamera __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && !session.IsHost
                && WorldSyncController.Instance != null
                && WorldSyncController.Instance.ApplyGuestCameraInUpdate(__instance))
            {
                return false;
            }
            return true;
        }
    }
}
