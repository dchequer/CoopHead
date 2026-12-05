using System;
using CoopHead.Plugin.Session;
using HarmonyLib;
using Rewired;

namespace CoopHead.Plugin.Patches
{
    [HarmonyPatch(typeof(PlayerManager))]
    internal static class PlayerManagerPatches
    {
        private static bool IsFrontendScene()
        {
            string sceneName = SceneLoader.SceneName;
            if (string.IsNullOrEmpty(sceneName))
            {
                sceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            }
            return string.Equals(sceneName, "scene_start", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sceneName, "scene_title", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sceneName, "scene_slot_select", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sceneName, "scene_menu", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsCoopGameplayAllowed()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return false;
            }
            if (!PlayerData.inGame || IsFrontendScene())
            {
                return false;
            }
            if (Level.Current != null && GameAccess.LevelAllowMultiplayer != null)
            {
                bool allowMp = (bool)GameAccess.LevelAllowMultiplayer.GetValue(Level.Current);
                if (!allowMp)
                {
                    return false;
                }
            }
            return true;
        }

        internal static void EnsureLocalKeyboardMouse()
        {
            // In the two-window local test the controller-only window must never get the keyboard back.
            if (LocalTestHarness.InputMode == LocalTestHarness.DeviceMode.Gamepad)
            {
                return;
            }
            Rewired.Player p0 = ReInput.players?.GetPlayer(0);
            if (p0 != null && !p0.controllers.hasKeyboard)
            {
                p0.controllers.hasKeyboard = true;
                p0.controllers.hasMouse = true;
            }
        }

        internal static void RestoreSinglePlayerInput()
        {
            if (GameAccess.PlayerManagerSlots?.GetValue(null) is Array slots && slots.Length >= 2)
            {
                for (int i = 0; i < 2; i++)
                {
                    object slot = slots.GetValue(i);
                    if (slot != null)
                    {
                        if (GameAccess.ControllerStateNoController != null)
                        {
                            GameAccess.SlotControllerState?.SetValue(slot, GameAccess.ControllerStateNoController);
                        }
                        GameAccess.SlotDisconnectPlm?.SetValue(slot, false);
                    }
                }
            }

            if (!IsFrontendScene() && PlayerManager.Multiplayer)
            {
                PlayerManager.PlayerLeave(PlayerId.PlayerTwo);
            }

            if (ControllerDisconnectedPrompt.Instance != null && ControllerDisconnectedPrompt.Instance.Visible)
            {
                GameAccess.InterruptingPromptDismiss?.Invoke(ControllerDisconnectedPrompt.Instance, null);
            }

            EnsureLocalKeyboardMouse();
        }

        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static void Update_Prefix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                EnsureLocalKeyboardMouse();
                return;
            }

            if (!IsCoopGameplayAllowed())
            {
                EnsureLocalKeyboardMouse();
                return;
            }

            PlayerManager.Multiplayer = true;

            if (GameAccess.PlayerManagerSlots?.GetValue(null) is System.Array slots && slots.Length >= 2)
            {
                for (int i = 0; i < 2; i++)
                {
                    object slot = slots.GetValue(i);
                    if (slot != null)
                    {
                        if (GameAccess.JoinStateJoined != null)
                        {
                            GameAccess.SlotJoinState?.SetValue(slot, GameAccess.JoinStateJoined);
                        }
                        GameAccess.SlotDisconnectPlm?.SetValue(slot, false);
                    }
                }
            }

            Rewired.Player p1Hardware = ReInput.players?.GetPlayer(1);
            if (p1Hardware != null)
            {
                if (p1Hardware.controllers.hasKeyboard) p1Hardware.controllers.hasKeyboard = false;
                if (p1Hardware.controllers.hasMouse) p1Hardware.controllers.hasMouse = false;
                if (p1Hardware.controllers.joystickCount > 0) p1Hardware.controllers.ClearControllersOfType(ControllerType.Joystick);
            }
        }

        [HarmonyPatch("DoesPlayerExist")]
        [HarmonyPrefix]
        private static bool DoesPlayerExist_Prefix(PlayerId player, ref bool __result)
        {
            if (!IsCoopGameplayAllowed())
            {
                return true;
            }
            // Inside a level once players are spawned, let vanilla DoesPlayerExist (!IsDead) govern camera
            // centering (PlayerManager.GetFirst / Center) and boss targeting when one player dies.
            if (Level.Current != null && Level.Current.PlayersCreated)
            {
                return true;
            }

            if (player == PlayerId.PlayerOne || player == PlayerId.PlayerTwo)
            {
                __result = true;
                return false;
            }
            return true;
        }

        [HarmonyPatch("BothPlayersActive")]
        [HarmonyPrefix]
        private static bool BothPlayersActive_Prefix(ref bool __result)
        {
            if (!IsCoopGameplayAllowed())
            {
                return true;
            }
            if (Level.Current != null && Level.Current.PlayersCreated)
            {
                return true;
            }

            __result = true;
            return false;
        }

        [HarmonyPatch("IsControllerDisconnected")]
        [HarmonyPrefix]
        private static bool IsControllerDisconnected_Prefix(PlayerId playerId, ref bool __result)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return true;
            }

            if (playerId == session.RemotePlayerId || playerId == session.LocalPlayerId)
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch("PlayerLeave")]
        [HarmonyPrefix]
        private static bool PlayerLeave_Prefix(PlayerId player)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && player == PlayerId.PlayerTwo)
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch("GetPlayerInput")]
        [HarmonyPrefix]
        private static bool GetPlayerInput_Prefix(PlayerId id, ref Rewired.Player __result)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return true;
            }

            if (!IsCoopGameplayAllowed())
            {
                __result = ReInput.players.GetPlayer(id == PlayerId.PlayerOne ? 0 : 1);
                return false;
            }

            if (id == session.LocalPlayerId)
            {
                __result = ReInput.players.GetPlayer(0);
                return false;
            }

            if (id == session.RemotePlayerId)
            {
                __result = ReInput.players.GetPlayer(1);
                return false;
            }

            return true;
        }
    }
}
