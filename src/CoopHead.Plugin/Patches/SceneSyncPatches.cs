using System;
using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;
using Rewired;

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
            if (SceneSyncManager.IsApplyingRemotePauseCommand)
            {
                return;
            }
            if (__instance is AbstractEquipUI)
            {
                SceneSyncManager.Instance?.BroadcastEquipState(true);
                return;
            }
            SceneSyncManager.Instance?.BroadcastPauseState(true);
        }

        [HarmonyPatch("Unpause")]
        [HarmonyPostfix]
        private static void Unpause_Postfix(AbstractPauseGUI __instance)
        {
            if (SceneSyncManager.IsApplyingRemotePauseCommand)
            {
                return;
            }
            if (__instance is AbstractEquipUI)
            {
                SceneSyncManager.Instance?.BroadcastEquipState(false);
                return;
            }
            SceneSyncManager.Instance?.BroadcastPauseState(false);
        }
    }

    internal static class ExitToTitleSyncHelper
    {
        internal static void PrepareExitToTitle()
        {
            PlayerData.inGame = false;
            MapSyncController.Instance?.ResetDialogueTracking();
            if (PauseManager.state == PauseManager.State.Paused)
            {
                PauseManager.Unpause();
            }
        }
    }

    [HarmonyPatch(typeof(LevelPauseGUI), "ExitToTitle")]
    internal static class LevelPauseExitSyncPatches
    {
        [HarmonyPrefix]
        private static void ExitToTitle_Prefix()
        {
            ExitToTitleSyncHelper.PrepareExitToTitle();
        }
    }

    [HarmonyPatch(typeof(MapDLCUI), "ExitToTitle")]
    internal static class MapDLCExitSyncPatches
    {
        [HarmonyPrefix]
        private static void ExitToTitle_Prefix()
        {
            ExitToTitleSyncHelper.PrepareExitToTitle();
        }
    }

    [HarmonyPatch(typeof(AbstractMapInteractiveEntity))]
    internal static class MapInteractiveSyncPatches
    {
        [HarmonyPatch("Activate", new[] { typeof(MapPlayerController) })]
        [HarmonyPostfix]
        private static void Activate_Postfix(AbstractMapInteractiveEntity __instance, MapPlayerController player)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || MapSyncController.IsApplyingRemoteMapEvent || __instance == null || player == null)
            {
                return;
            }
            if (player.id == session.LocalPlayerId)
            {
                MapSyncController.Instance?.SendMapInteractiveActivated(__instance, player.id);
            }
        }

        [HarmonyPatch("Update")]
        [HarmonyPostfix]
        private static void Update_Postfix(AbstractMapInteractiveEntity __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || MapSyncController.IsApplyingRemoteMapEvent || __instance == null)
            {
                return;
            }
            object entityState = GameAccess.MapInteractiveStateProp?.GetValue(__instance, null);
            bool isInactive = entityState != null
                && GameAccess.MapInteractiveStateInactive != null
                && entityState.Equals(GameAccess.MapInteractiveStateInactive);

            if (__instance.interactor != AbstractMapInteractiveEntity.Interactor.Both
                || !isInactive
                || Map.Current == null
                || Map.Current.CurrentState != Map.State.Ready
                || Map.Current.players == null
                || Map.Current.players.Length < 2
                || InterruptingPrompt.IsInterrupting())
            {
                return;
            }

            bool hasPopup = GameAccess.MapInteractiveHasPopupOpened?.GetValue(null) is bool b && b;
            if (hasPopup || !__instance.PlayerWithinDistance(0) || !__instance.PlayerWithinDistance(1))
            {
                return;
            }

            Rewired.Player localInput = PlayerManager.GetPlayerInput(session.LocalPlayerId);
            if (localInput != null && localInput.GetButtonDown((int)CupheadButton.Accept))
            {
                MapPlayerController localPlayer = PlayerSyncController.FindMapPlayer(session.LocalPlayerId);
                if (localPlayer != null)
                {
                    GameAccess.MapInteractiveActivate?.Invoke(__instance, new object[] { localPlayer });
                }
            }
        }
    }

    [HarmonyPatch(typeof(AbstractMapSceneStartUI))]
    internal static class MapStartUISyncPatches
    {
        [HarmonyPatch("GetButtonDown", new[] { typeof(CupheadButton) })]
        [HarmonyPrefix]
        private static bool GetButtonDown_Prefix(AbstractMapSceneStartUI __instance, CupheadButton button, ref bool __result)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return true;
            }

            bool able = GameAccess.StartUIAbleProp?.GetValue(__instance, null) is bool b && b;
            if (!able || InterruptingPrompt.IsInterrupting())
            {
                __result = false;
                return false;
            }

            Rewired.Player localInput = PlayerManager.GetPlayerInput(session.LocalPlayerId);
            __result = localInput != null && localInput.GetButtonDown((int)button);
            return false;
        }

        [HarmonyPatch("Out")]
        [HarmonyPostfix]
        private static void Out_Postfix()
        {
            MapSyncController.Instance?.SendStartUIOut();
        }
    }

    [HarmonyPatch(typeof(MapDifficultySelectStartUI))]
    internal static class MapDifficultyStartUISyncPatches
    {
        [HarmonyPatch("Next", new[] { typeof(int) })]
        [HarmonyPostfix]
        private static void Next_Postfix(int direction)
        {
            MapSyncController.Instance?.SendStartUINext(direction, Level.CurrentMode);
        }
    }

    [HarmonyPatch(typeof(Dialoguer))]
    internal static class DialogueSyncPatches
    {
        [HarmonyPatch("ContinueDialogue", new Type[0])]
        [HarmonyPostfix]
        private static void ContinueDialogue_Postfix()
        {
            MapSyncController.Instance?.SendDialogueContinue();
        }

        [HarmonyPatch("ContinueDialogue", new[] { typeof(int) })]
        [HarmonyPostfix]
        private static void ContinueDialogueChoice_Postfix(int choice)
        {
            MapSyncController.Instance?.SendDialogueContinueChoice(choice);
        }

        [HarmonyPatch("EndDialogue")]
        [HarmonyPrefix]
        private static void EndDialogue_Prefix(out bool __state)
        {
            __state = GameAccess.DialoguerCurrentDialogue?.GetValue(null) != null;
        }

        [HarmonyPatch("EndDialogue")]
        [HarmonyPostfix]
        private static void EndDialogue_Postfix(bool __state)
        {
            if (__state)
            {
                MapSyncController.Instance?.SendDialogueEnd();
            }
        }
    }

    [HarmonyPatch(typeof(DialoguerCore.DialoguerDialogueManager))]
    internal static class DialogueStartSyncPatches
    {
        [HarmonyPatch("startDialogue")]
        [HarmonyPrefix]
        private static void StartDialogue_Prefix()
        {
            MapSyncController.Instance?.ResetDialogueLine();
        }

        [HarmonyPatch("startDialogueWithCallback")]
        [HarmonyPrefix]
        private static void StartDialogueWithCallback_Prefix()
        {
            MapSyncController.Instance?.ResetDialogueLine();
        }
    }

    [HarmonyPatch(typeof(SpeechBubble))]
    internal static class SpeechBubbleSyncPatches
    {
        [HarmonyPatch("getCursorPos", new[] { typeof(int), typeof(int) })]
        [HarmonyPostfix]
        private static void GetCursorPos_Postfix(int choiceCount)
        {
            // Harmony binds by parameter name: the game's signature is getCursorPos(int choiceIndex, int choiceCount).
            MapSyncController.LastSpeechChoiceCount = choiceCount;
        }

        [HarmonyPatch("Update")]
        [HarmonyPostfix]
        private static void Update_Postfix(SpeechBubble __instance)
        {
            MapSyncController.Instance?.CheckLocalSpeechChoiceChanged(__instance);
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

        // The partner's ShopScenePlayer reads an empty Rewired player on this machine, so its cursor never
        // moves by itself: mirror the local cursor / "can't afford" shake to the partner explicitly.
        [HarmonyPatch("UpdateSelection")]
        [HarmonyPostfix]
        private static void UpdateSelection_Postfix(ShopScenePlayer __instance)
        {
            SendLocalShopAction(__instance, ShopSelectionAction.Select);
        }

        [HarmonyPatch("CantPurchase")]
        [HarmonyPostfix]
        private static void CantPurchase_Postfix(ShopScenePlayer __instance)
        {
            SendLocalShopAction(__instance, ShopSelectionAction.CantPurchase);
        }

        private static void SendLocalShopAction(ShopScenePlayer shopPlayer, ShopSelectionAction action)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || Save.SaveSyncManager.IsApplyingRemoteSaveMutation)
            {
                return;
            }
            PlayerId id = (PlayerId)GameAccess.ShopPlayerId.GetValue(shopPlayer);
            if (id != session.LocalPlayerId || !(GameAccess.ShopPlayerIndex?.GetValue(shopPlayer) is int index))
            {
                return;
            }
            Save.SaveSyncManager.Instance?.SendShopSelection(id, action, index);
        }
    }

    /// <summary>
    /// The tutorial exit door banks the level coins (LevelCoin.OnLevelComplete), marks the tutorial done and
    /// saves, all on the machine that opened it. When the guest opened it that only touched the guest's
    /// mirror save, so the host never got the coin. The guest now asks the host to open the door instead.
    /// </summary>
    [HarmonyPatch(typeof(TutorialLevelDoor), "Activate")]
    internal static class LevelDoorSyncPatches
    {
        private static bool _hostApplying;

        [HarmonyPrefix]
        private static bool Prefix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || session.IsHost || _hostApplying)
            {
                return true;
            }
            PlayerSyncController.Instance?.SendLevelDoorActivated(session.LocalPlayerId);
            return false;
        }

        internal static void ActivateOnHost()
        {
            TutorialLevelDoor door = UnityEngine.Object.FindObjectOfType<TutorialLevelDoor>();
            if (door == null)
            {
                return;
            }
            _hostApplying = true;
            try
            {
                AccessTools.Method(typeof(TutorialLevelDoor), "Activate")?.Invoke(door, null);
            }
            finally
            {
                _hostApplying = false;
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
            // Presses made inside HandleInput are already replayed on the partner's copy of this card
            // (EquipInputReplay); sending the ready state as well would apply Close/RotateToFront twice.
            if (session == null || !session.IsActive || PlayerSyncController.IsApplyingRemoteAction || card == null
                || EquipInputReplay.InLocalHandleInput)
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
