using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using HarmonyLib;
using Rewired;

namespace CoopHead.Plugin.Patches
{
    [HarmonyPatch(typeof(PlayerInput))]
    internal static class PlayerInputPatches
    {
        private static bool IsRemote(PlayerInput instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && instance != null && instance.playerId == session.RemotePlayerId;
        }

        [HarmonyPatch("Init")]
        [HarmonyPostfix]
        private static void Init_Postfix(PlayerInput __instance, PlayerId playerId)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return;
            }
            GameAccess.PlayerInputActionsBacking?.SetValue(__instance, PlayerManager.GetPlayerInput(playerId));
        }

        [HarmonyPatch("GetAxis")]
        [HarmonyPrefix]
        private static bool GetAxis_Prefix(PlayerInput __instance, ref float __result)
        {
            if (IsRemote(__instance))
            {
                __result = 0f;
                return false;
            }
            return true;
        }

        [HarmonyPatch("GetAxisInt")]
        [HarmonyPrefix]
        private static bool GetAxisInt_Prefix(PlayerInput __instance, ref int __result)
        {
            if (IsRemote(__instance))
            {
                __result = 0;
                return false;
            }
            return true;
        }

        [HarmonyPatch("GetButton")]
        [HarmonyPrefix]
        private static bool GetButton_Prefix(PlayerInput __instance, ref bool __result)
        {
            if (IsRemote(__instance))
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CupheadInput.AnyPlayerInput))]
    internal static class AnyPlayerInputPatches
    {
        private static bool ShouldFilter(out Rewired.Player localHardware)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive)
            {
                localHardware = ReInput.players.GetPlayer(0);
                return localHardware != null;
            }
            localHardware = null;
            return false;
        }

        private static bool IsLocalPlayerDead(CupheadInput.AnyPlayerInput instance)
        {
            bool checkIfDead = GameAccess.AnyPlayerCheckIfDead != null && (bool)GameAccess.AnyPlayerCheckIfDead.GetValue(instance);
            if (!checkIfDead)
            {
                return false;
            }
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                return false;
            }
            AbstractPlayerController localPlayer = PlayerManager.GetPlayer(session.LocalPlayerId);
            return localPlayer != null && localPlayer.IsDead;
        }

        [HarmonyPatch("GetButton")]
        [HarmonyPrefix]
        private static bool GetButton_Prefix(CupheadInput.AnyPlayerInput __instance, CupheadButton button, ref bool __result)
        {
            if (!ShouldFilter(out Rewired.Player p)) return true;
            if (InterruptingPrompt.IsInterrupting() || IsLocalPlayerDead(__instance))
            {
                __result = false;
                return false;
            }
            __result = !GuestBlockedByHostOnly() && p.GetButton((int)button);
            return false;
        }

        [HarmonyPatch("GetButtonDown")]
        [HarmonyPrefix]
        private static bool GetButtonDown_Prefix(CupheadInput.AnyPlayerInput __instance, CupheadButton button, ref bool __result)
        {
            if (!ShouldFilter(out Rewired.Player p)) return true;
            if (InterruptingPrompt.IsInterrupting() || IsLocalPlayerDead(__instance))
            {
                __result = false;
                return false;
            }
            __result = HostOnlyButton(p.GetButtonDown((int)button));
            return false;
        }

        [HarmonyPatch("GetButtonUp")]
        [HarmonyPrefix]
        private static bool GetButtonUp_Prefix(CupheadInput.AnyPlayerInput __instance, CupheadButton button, ref bool __result)
        {
            if (!ShouldFilter(out Rewired.Player p)) return true;
            if (InterruptingPrompt.IsInterrupting() || IsLocalPlayerDead(__instance))
            {
                __result = false;
                return false;
            }
            __result = !GuestBlockedByHostOnly() && p.GetButtonUp((int)button);
            return false;
        }

        [HarmonyPatch("GetActionButtonDown")]
        [HarmonyPrefix]
        private static bool GetActionButtonDown_Prefix(CupheadInput.AnyPlayerInput __instance, ref bool __result)
        {
            if (!ShouldFilter(out Rewired.Player p)) return true;
            if (InterruptingPrompt.IsInterrupting() || IsLocalPlayerDead(__instance))
            {
                __result = false;
                return false;
            }
            __result = SharePress(p.GetButtonDown((int)CupheadButton.Accept), SharedConfirmKind.Action);
            return false;
        }

        /// <summary>
        /// On the win screen a confirm from either player advances both screens: local presses are sent to
        /// the partner and the partner's presses are replayed here as if pressed locally.
        /// </summary>
        private static bool SharePress(bool localPressed, SharedConfirmKind kind)
        {
            SceneSyncManager sync = SceneSyncManager.Instance;
            SceneSyncManager.SharedInputMode mode = SceneSyncManager.CurrentSharedInputMode();
            if (sync == null || mode == SceneSyncManager.SharedInputMode.None)
            {
                return localPressed;
            }

            bool isHost = CoopSessionManager.Instance.IsHost;
            if (mode == SceneSyncManager.SharedInputMode.HostOnly)
            {
                if (!isHost)
                {
                    // Map popups/dialogues: the guest's own presses are ignored; the host's are replayed here.
                    // Dialogue lines already follow the host via DialogueAction, so only popups consume presses.
                    return SceneSyncManager.IsMapNotificationShowing && sync.ConsumeRemoteConfirm(kind);
                }
                if (localPressed && SceneSyncManager.IsMapNotificationShowing)
                {
                    sync.SendSharedConfirm(kind);
                }
                return localPressed;
            }

            // Win screen: either player's press counts for both.
            if (localPressed)
            {
                sync.SendSharedConfirm(kind);
                return true;
            }
            return sync.ConsumeRemoteConfirm(kind);
        }

        private static bool GuestBlockedByHostOnly()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null && session.IsActive && !session.IsHost
                && SceneSyncManager.CurrentSharedInputMode() == SceneSyncManager.SharedInputMode.HostOnly;
        }

        /// <summary>Single-button reads (Accept, Cancel, EquipMenu...) during host-only map popups/dialogues.</summary>
        private static bool HostOnlyButton(bool localPressed)
        {
            if (SceneSyncManager.CurrentSharedInputMode() != SceneSyncManager.SharedInputMode.HostOnly)
            {
                return localPressed;
            }
            return SharePress(localPressed, SharedConfirmKind.AnyButton);
        }

        [HarmonyPatch("GetAnyButtonDown")]
        [HarmonyPrefix]
        private static bool GetAnyButtonDown_Prefix(CupheadInput.AnyPlayerInput __instance, ref bool __result)
        {
            if (!ShouldFilter(out Rewired.Player p)) return true;
            if (InterruptingPrompt.IsInterrupting() || IsLocalPlayerDead(__instance))
            {
                __result = false;
                return false;
            }
            __result = SharePress(p.GetAnyButtonDown(), SharedConfirmKind.AnyButton);
            return false;
        }

        [HarmonyPatch("GetAnyButtonHeld")]
        [HarmonyPrefix]
        private static bool GetAnyButtonHeld_Prefix(CupheadInput.AnyPlayerInput __instance, ref bool __result)
        {
            if (!ShouldFilter(out Rewired.Player p)) return true;
            if (InterruptingPrompt.IsInterrupting() || IsLocalPlayerDead(__instance))
            {
                __result = false;
                return false;
            }
            __result = p.GetAnyButton();
            return false;
        }
    }

    [HarmonyPatch(typeof(MapEquipUICard))]
    internal static class MapEquipUICardInputPatches
    {
        [HarmonyPatch("Init")]
        [HarmonyPostfix]
        private static void Init_Postfix(MapEquipUICard __instance, PlayerId id)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return;
            }
            GameAccess.EquipCardPlayerInput?.SetValue(__instance, PlayerManager.GetPlayerInput(id));
        }

        private static readonly int[] EquipButtons = { 11, 12, 13, 14, 15, 16, 18, 19, 20 };

        [HarmonyPatch("HandleInput")]
        [HarmonyPrefix]
        private static bool HandleInput_Prefix(MapEquipUICard __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return true;
            }
            PlayerId id = (PlayerId)GameAccess.EquipCardPlayerId.GetValue(__instance);
            if (id != session.LocalPlayerId)
            {
                // The partner's card only moves when we replay the buttons they pressed (EquipInputReplay).
                return EquipInputReplay.Replaying;
            }

            // Our own card: tell the partner which buttons we pressed this frame so their copy of our card
            // runs the exact same HandleInput (cursor moves, page turns, equip/unequip, ready).
            if (GameAccess.EquipCardPlayerInput?.GetValue(__instance) is Rewired.Player input)
            {
                int mask = 0;
                for (int i = 0; i < EquipButtons.Length; i++)
                {
                    if (input.GetButtonDown(EquipButtons[i]))
                    {
                        mask |= 1 << EquipButtons[i];
                    }
                }
                if (mask != 0)
                {
                    PlayerSyncController.Instance?.SendEquipCardInput(id, mask);
                }
            }
            EquipInputReplay.InLocalHandleInput = true;
            return true;
        }

        [HarmonyPatch("HandleInput")]
        [HarmonyFinalizer]
        private static void HandleInput_Finalizer()
        {
            EquipInputReplay.InLocalHandleInput = false;
        }
    }

    /// <summary>Replays a partner's equip-card button presses into Rewired.Player.GetButtonDown.</summary>
    internal static class EquipInputReplay
    {
        public static bool Replaying { get; private set; }
        public static int Mask { get; private set; }
        /// <summary>True inside our own card's HandleInput: its Close/RotateToFront are replayed, not re-sent.</summary>
        public static bool InLocalHandleInput { get; set; }

        public static void Replay(MapEquipUICard card, int mask)
        {
            if (card == null || GameAccess.EquipCardHandleInput == null)
            {
                return;
            }
            Replaying = true;
            Mask = mask;
            try
            {
                GameAccess.EquipCardHandleInput.Invoke(card, null);
            }
            finally
            {
                Replaying = false;
                Mask = 0;
            }
        }
    }

    [HarmonyPatch(typeof(Rewired.Player), "GetButtonDown", new[] { typeof(int) })]
    internal static class RewiredReplayPatches
    {
        // Positional __0: Rewired's parameter names are not part of its public contract.
        [HarmonyPrefix]
        private static bool Prefix(int __0, ref bool __result)
        {
            if (!EquipInputReplay.Replaying)
            {
                return true;
            }
            __result = __0 >= 0 && __0 < 32 && (EquipInputReplay.Mask & (1 << __0)) != 0;
            return false;
        }
    }

    [HarmonyPatch(typeof(ShopScenePlayer))]
    internal static class ShopScenePlayerInputPatches
    {
        [HarmonyPatch("Start")]
        [HarmonyPostfix]
        private static void Start_Postfix(ShopScenePlayer __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return;
            }
            PlayerId id = (PlayerId)GameAccess.ShopPlayerId.GetValue(__instance);
            GameAccess.ShopPlayerInput?.SetValue(__instance, PlayerManager.GetPlayerInput(id));
        }

        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static void Update_Prefix(ShopScenePlayer __instance)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return;
            }
            PlayerId id = (PlayerId)GameAccess.ShopPlayerId.GetValue(__instance);
            GameAccess.ShopPlayerInput?.SetValue(__instance, PlayerManager.GetPlayerInput(id));
        }
    }

    /// <summary>
    /// Button glyphs (the "A" above an overworld interactable, shop/equip prompts...) are looked up with
    /// CupheadInput.InputDisplayForButton(button, rewiredPlayerId), where rewiredPlayerId == (int)PlayerId.
    /// In co-op each machine's only real device lives on Rewired player 0 (see GetPlayerInput_Prefix) and
    /// Rewired player 1 is deliberately emptied, so PlayerTwo's glyph rendered as an empty frame on the Guest.
    /// Resolve every glyph against the local hardware player instead.
    /// </summary>
    [HarmonyPatch(typeof(CupheadInput), nameof(CupheadInput.InputDisplayForButton))]
    internal static class ButtonGlyphPatches
    {
        [HarmonyPrefix]
        private static void Prefix(ref int rewiredPlayerId)
        {
            if (rewiredPlayerId != 0 && PlayerManagerPatches.IsCoopGameplayAllowed())
            {
                rewiredPlayerId = 0;
            }
        }
    }
}
