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
        private static bool ShouldInterceptGlobalAudio()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null
                && session.IsActive
                && Level.Current != null
                && EntityTracker.Instance != null
                && EntityTracker.Instance.LevelStarted
                && !WorldSyncController.IsInLocalAudioScope();
        }

        private static bool ShouldInterceptKeyedAudio(string key)
            => ShouldInterceptGlobalAudio() && !WorldSyncController.IsLocalPlayerOrUiSfx(key);

        private static bool HandleKeyedSfx(
            WorldSfxOp op,
            string key,
            int intArg = 0,
            float floatA = 0f,
            float floatB = 0f,
            float floatC = 0f)
        {
            if (!ShouldInterceptKeyedAudio(key))
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(op, key, intArg, floatA, floatB, floatC, requiresKey: true);
                return true;
            }
            return false;
        }

        private static bool HandleGlobalSfx(
            WorldSfxOp op,
            int intArg = 0,
            float floatA = 0f,
            float floatB = 0f,
            float floatC = 0f)
        {
            if (!ShouldInterceptGlobalAudio())
            {
                return true;
            }
            if (CoopSessionManager.Instance.IsHost)
            {
                WorldSyncController.Instance?.HostEmitSfx(op, string.Empty, intArg, floatA, floatB, floatC, requiresKey: false);
                return true;
            }
            return false;
        }

        [HarmonyPatch("Play", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool Play_Prefix(string key) => HandleKeyedSfx(WorldSfxOp.Play, key);

        [HarmonyPatch("PlayLoop", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool PlayLoop_Prefix(string key) => HandleKeyedSfx(WorldSfxOp.PlayLoop, key);

        [HarmonyPatch("Stop", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool Stop_Prefix(string key) => HandleKeyedSfx(WorldSfxOp.Stop, key);

        [HarmonyPatch("Pause", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool Pause_Prefix(string key) => HandleKeyedSfx(WorldSfxOp.Pause, key);

        [HarmonyPatch("Unpaused", new[] { typeof(string) })]
        [HarmonyPrefix]
        private static bool Unpaused_Prefix(string key) => HandleKeyedSfx(WorldSfxOp.Unpause, key);

        [HarmonyPatch("StopAll")]
        [HarmonyPrefix]
        private static bool StopAll_Prefix() => HandleGlobalSfx(WorldSfxOp.StopAll);

        [HarmonyPatch("StartBGMAlternate", new[] { typeof(int) })]
        [HarmonyPrefix]
        private static bool StartBGMAlternate_Prefix(int index) => HandleGlobalSfx(WorldSfxOp.StartBgmAlternate, index);

        // 3-arg FadeSFXVolume/FadeSFXVolumeLinear delegate to the 4-arg overloads with startVolume = -1.
        [HarmonyPatch("FadeSFXVolume", new[] { typeof(string), typeof(float), typeof(float), typeof(float) })]
        [HarmonyPrefix]
        private static bool FadeSFXVolume_Prefix(string key, float startVolume, float endVolume, float time)
            => HandleKeyedSfx(WorldSfxOp.FadeSfxVolume, key, 0, startVolume, endVolume, time);

        [HarmonyPatch("FadeSFXVolumeLinear", new[] { typeof(string), typeof(float), typeof(float), typeof(float) })]
        [HarmonyPrefix]
        private static bool FadeSFXVolumeLinear_Prefix(string key, float startVolume, float endVolume, float time)
            => HandleKeyedSfx(WorldSfxOp.FadeSfxVolumeLinear, key, 0, startVolume, endVolume, time);

        [HarmonyPatch("FadeBGMVolume", new[] { typeof(float), typeof(float), typeof(bool) })]
        [HarmonyPrefix]
        private static bool FadeBGMVolume_Prefix(float endVolume, float time, bool fadeOut)
            => HandleGlobalSfx(WorldSfxOp.FadeBgmVolume, fadeOut ? 1 : 0, endVolume, time);

        [HarmonyPatch("PlayBGM")]
        [HarmonyPrefix]
        private static bool PlayBGM_Prefix() => HandleGlobalSfx(WorldSfxOp.PlayBgm);

        [HarmonyPatch("StopBGM")]
        [HarmonyPrefix]
        private static bool StopBGM_Prefix() => HandleGlobalSfx(WorldSfxOp.StopBgm);

        [HarmonyPatch("PlayBGMPlaylistManually", new[] { typeof(bool) })]
        [HarmonyPrefix]
        private static bool PlayBGMPlaylistManually_Prefix(bool goThroughPlaylistAfter)
            => HandleGlobalSfx(WorldSfxOp.PlayBgmPlaylistManually, goThroughPlaylistAfter ? 1 : 0);

        [HarmonyPatch("ChangeBGMPitch", new[] { typeof(float), typeof(float) })]
        [HarmonyPrefix]
        private static bool ChangeBGMPitch_Prefix(float endPitch, float time)
            => HandleGlobalSfx(WorldSfxOp.ChangeBgmPitch, 0, endPitch, time);

        [HarmonyPatch("ChangeSFXPitch", new[] { typeof(string), typeof(float), typeof(float) })]
        [HarmonyPrefix]
        private static bool ChangeSFXPitch_Prefix(string key, float endPitch, float time)
            => HandleKeyedSfx(WorldSfxOp.ChangeSfxPitch, key, 0, endPitch, time);

        [HarmonyPatch("Attenuation", new[] { typeof(string), typeof(bool), typeof(float) })]
        [HarmonyPrefix]
        private static bool Attenuation_Prefix(string key, bool attenuation, float endVolume)
            => HandleKeyedSfx(WorldSfxOp.Attenuation, key, attenuation ? 1 : 0, endVolume);

        [HarmonyPatch("Pan", new[] { typeof(string), typeof(float) })]
        [HarmonyPrefix]
        private static bool Pan_Prefix(string key, float value)
            => HandleKeyedSfx(WorldSfxOp.Pan, key, 0, value);
    }

    // Super and game-over BGM pitch shifts run locally for each client's own actions/UI;
    // keep them un-suppressed on Guest and un-replicated by Host.
    [HarmonyPatch]
    internal static class PlayerAudioScopePatches
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase[] targets =
            {
                AccessTools.Method(typeof(AbstractPlayerSuper), "StartSuper"),
                AccessTools.Method(typeof(AbstractPlayerSuper), "EndSuper"),
                AccessTools.Method(typeof(AbstractPlayerSuper), "Interrupt"),
                AccessTools.Method(typeof(AbstractPlaneSuper), "StartSuper"),
                AccessTools.Method(typeof(AbstractPlaneSuper), "SnapshotAudio"),
                AccessTools.Method(typeof(PlaneSuperChalice), "RestoreAudio"),
                AccessTools.Method(typeof(PlayerSuperInvincible).GetNestedType("<invincibility_fx_cr>c__Iterator1", BindingFlags.NonPublic), "MoveNext"),
                AccessTools.Method(typeof(LevelGameOverGUI), "Select"),
                AccessTools.Method(typeof(LevelGameOverGUI).GetNestedType("<in_cr>c__Iterator0", BindingFlags.NonPublic), "MoveNext")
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
        private static void Prefix() => WorldSyncController.PushLocalAudio();

        [HarmonyFinalizer]
        private static void Finalizer() => WorldSyncController.PopLocalAudio();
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
                AccessTools.Method(typeof(ArcadePlayerWeaponManager), "CreateExDust"),
                AccessTools.Method(typeof(PlayerLevelSpreadExChild).GetNestedType("<trail_cr>c__Iterator0", BindingFlags.NonPublic), "MoveNext"),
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
        // Silence non-local Effect instances visually/audibly instead of returning null so callers that
        // dereference .transform, .Play(), or .GetComponent() on Effect.Create(...) never throw NRE.
        [HarmonyPatch("Create", new[] { typeof(Vector3), typeof(Vector3) })]
        [HarmonyPostfix]
        private static void Create_Postfix(Effect __instance, Effect __result)
        {
            if (__result == null)
            {
                return;
            }
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || session.IsHost || Level.Current == null
                || EntityTracker.Instance == null || !EntityTracker.Instance.LevelStarted)
            {
                return;
            }
            if (!WorldSyncController.IsLocalPlayerOrUiEffect(__instance))
            {
                SuppressGuestEffect(__result);
            }
        }

        private static void SuppressGuestEffect(Effect effect)
        {
            GameObject go = effect.gameObject;
            Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null)
                {
                    renderers[i].enabled = false;
                }
            }
            Collider2D[] colliders = go.GetComponentsInChildren<Collider2D>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null)
                {
                    colliders[i].enabled = false;
                }
            }
            ParticleSystem[] particles = go.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i] != null)
                {
                    particles[i].Stop(true);
                }
            }
            AudioSource[] audioSources = go.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < audioSources.Length; i++)
            {
                if (audioSources[i] != null)
                {
                    audioSources[i].Stop();
                    audioSources[i].mute = true;
                }
            }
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
