using CoopHead.Plugin.Session;
using HarmonyLib;
using Rewired;

namespace CoopHead.Plugin.Patches
{
    [HarmonyPatch(typeof(PlayerManager))]
    internal static class PlayerManagerPatches
    {
        private static bool IsCoopGameplayAllowed()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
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

        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static void Update_Prefix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return;
            }

            if (IsCoopGameplayAllowed())
            {
                PlayerManager.Multiplayer = true;
            }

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
