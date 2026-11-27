using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;

namespace CoopHead.Plugin.Patches
{
    [HarmonyPatch(typeof(SceneLoader))]
    internal static class SceneLoaderPatches
    {
        private static bool ShouldIntercept()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && !SceneSyncManager.IsApplyingRemoteSceneCommand;
        }

        [HarmonyPatch("LoadScene", new[] { typeof(string), typeof(SceneLoader.Transition), typeof(SceneLoader.Transition), typeof(SceneLoader.Icon), typeof(SceneLoader.Context) })]
        [HarmonyPrefix]
        private static bool LoadSceneName_Prefix(string sceneName, SceneLoader.Transition transitionStart, SceneLoader.Transition transitionEnd, SceneLoader.Icon icon, SceneLoader.Context context)
        {
            if (!ShouldIntercept()) return true;
            SceneSyncManager.Instance?.RequestSceneTransition(SceneTransitionKind.SceneName, sceneName, 0, transitionStart, transitionEnd, icon, context);
            return false;
        }

        [HarmonyPatch("LoadScene", new[] { typeof(Scenes), typeof(SceneLoader.Transition), typeof(SceneLoader.Transition), typeof(SceneLoader.Icon), typeof(SceneLoader.Context) })]
        [HarmonyPrefix]
        private static bool LoadSceneEnum_Prefix(Scenes scene, SceneLoader.Transition transitionStart, SceneLoader.Transition transitionEnd, SceneLoader.Icon icon, SceneLoader.Context context)
        {
            if (!ShouldIntercept()) return true;
            SceneSyncManager.Instance?.RequestSceneTransition(SceneTransitionKind.SceneName, scene.ToString(), 0, transitionStart, transitionEnd, icon, context);
            return false;
        }

        [HarmonyPatch("LoadLevel")]
        [HarmonyPrefix]
        private static bool LoadLevel_Prefix(Levels level, SceneLoader.Transition transitionStart, SceneLoader.Icon icon, SceneLoader.Context context)
        {
            if (!ShouldIntercept()) return true;
            SceneSyncManager.Instance?.RequestSceneTransition(SceneTransitionKind.Level, string.Empty, (int)level, transitionStart, transitionStart, icon, context);
            return false;
        }

        [HarmonyPatch("LoadDicePalaceLevel")]
        [HarmonyPrefix]
        private static bool LoadDicePalaceLevel_Prefix(DicePalaceLevels dicePalaceLevel)
        {
            if (!ShouldIntercept()) return true;
            SceneSyncManager.Instance?.RequestSceneTransition(SceneTransitionKind.DicePalaceLevel, string.Empty, (int)dicePalaceLevel, SceneLoader.Transition.Iris, SceneLoader.Transition.Iris, SceneLoader.Icon.Hourglass, null);
            return false;
        }

        [HarmonyPatch("ReloadLevel")]
        [HarmonyPrefix]
        private static bool ReloadLevel_Prefix()
        {
            if (!ShouldIntercept()) return true;
            SceneSyncManager.Instance?.RequestSceneTransition(SceneTransitionKind.ReloadLevel, string.Empty, 0, SceneLoader.Transition.Iris, SceneLoader.Transition.Iris, SceneLoader.Icon.Hourglass, null);
            return false;
        }

        [HarmonyPatch("LoadLastMap")]
        [HarmonyPrefix]
        private static bool LoadLastMap_Prefix()
        {
            if (!ShouldIntercept()) return true;
            SceneSyncManager.Instance?.RequestSceneTransition(SceneTransitionKind.LoadLastMap, string.Empty, 0, SceneLoader.Transition.Iris, SceneLoader.Transition.Iris, SceneLoader.Icon.Hourglass, null);
            return false;
        }

        [HarmonyPatch("Out")]
        [HarmonyPrefix]
        private static bool Out_Prefix()
        {
            if (SceneSyncManager.Instance == null)
            {
                return true;
            }
            return SceneSyncManager.Instance.HandleLocalOutAttempt();
        }
    }

    [HarmonyPatch(typeof(AbstractPauseGUI))]
    internal static class PauseSyncPatches
    {
        [HarmonyPatch("Pause")]
        [HarmonyPostfix]
        private static void Pause_Postfix(AbstractPauseGUI __instance)
        {
            if (SceneSyncManager.IsApplyingRemotePauseCommand || __instance is AbstractEquipUI)
            {
                return;
            }
            SceneSyncManager.Instance?.BroadcastPauseState(true);
        }

        [HarmonyPatch("Unpause")]
        [HarmonyPostfix]
        private static void Unpause_Postfix(AbstractPauseGUI __instance)
        {
            if (SceneSyncManager.IsApplyingRemotePauseCommand || __instance is AbstractEquipUI)
            {
                return;
            }
            SceneSyncManager.Instance?.BroadcastPauseState(false);
        }
    }

    [HarmonyPatch(typeof(ShopScenePlayer))]
    internal static class ShopExitSyncPatches
    {
        [HarmonyPatch("Exit")]
        [HarmonyPostfix]
        private static void Exit_Postfix(ShopScenePlayer __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || PlayerSyncController.IsApplyingRemoteAction)
            {
                return;
            }
            PlayerId id = (PlayerId)GameAccess.ShopPlayerId.GetValue(__instance);
            if (id == session.LocalPlayerId)
            {
                PlayerSyncController.Instance?.SendShopExit(id);
            }
        }
    }

    [HarmonyPatch(typeof(MapEquipUICard))]
    internal static class MapEquipSyncPatches
    {
        [HarmonyPatch("Close")]
        [HarmonyPostfix]
        private static void Close_Postfix(MapEquipUICard __instance)
        {
            SendReadyState(__instance, true);
        }

        [HarmonyPatch("RotateToFront")]
        [HarmonyPostfix]
        private static void RotateToFront_Postfix(MapEquipUICard __instance)
        {
            SendReadyState(__instance, false);
        }

        private static void SendReadyState(MapEquipUICard card, bool ready)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || PlayerSyncController.IsApplyingRemoteAction || card == null)
            {
                return;
            }
            PlayerId id = (PlayerId)GameAccess.EquipCardPlayerId.GetValue(card);
            if (id == session.LocalPlayerId)
            {
                PlayerSyncController.Instance?.SendEquipCardReady(id, ready);
            }
        }
    }
}
