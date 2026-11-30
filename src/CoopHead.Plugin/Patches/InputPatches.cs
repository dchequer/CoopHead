using CoopHead.Core.Net;
using CoopHead.Core.Sync;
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
            __result = p.GetButton((int)button);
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
            __result = SharedPopupButton(button, p.GetButtonDown((int)button));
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
            __result = p.GetButtonUp((int)button);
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
        /// Win screen and map popups: a press from either player counts on both screens. Local presses are
        /// sent to the partner and the partner's presses are replayed here as if pressed locally.
        /// </summary>
        private static bool SharePress(bool localPressed, SharedConfirmKind kind)
        {
            SceneCoordinator sync = SceneCoordinator.Instance;
            if (sync == null || SceneCoordinator.CurrentSharedInputMode() == SceneCoordinator.SharedInputMode.None)
            {
                return localPressed;
            }
            if (localPressed)
            {
                sync.SendSharedConfirm(kind);
                return true;
            }
            return sync.ConsumeRemoteConfirm(kind);
        }

        /// <summary>
        /// Single-button reads are shared only while a map popup is open, and only for the buttons that close
        /// one (Accept, and EquipMenu for the equip tooltip). Replaying the partner's press into every button
        /// read let the map's Pause check consume it first, so confirming a popup opened the pause menu.
        /// </summary>
        private static bool SharedPopupButton(CupheadButton button, bool localPressed)
        {
            if (!SceneCoordinator.IsMapNotificationShowing || (button != CupheadButton.Accept && button != CupheadButton.EquipMenu))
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
                return SyncScope.IsActive(SyncDomain.EquipReplay);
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
                    MapSyncController.Instance?.SendEquipCardButtons(id, mask);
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

    /// <summary>
    /// Replays a partner's equip-card button presses into Rewired.Player.GetButtonDown, synchronously inside
    /// the partner card's HandleInput, under SyncScope(EquipReplay) (docs/SYNC_CONTRACT.md 7.3).
    /// </summary>
    internal static class EquipInputReplay
    {
        public static int Mask { get; private set; }
        /// <summary>
        /// True inside our own card's HandleInput: its Close/RotateToFront are replayed on the partner from the
        /// button mask, so they are not sent again as EquipCardOp.Ready. (Not a re-entrancy guard, so not a SyncScope.)
        /// </summary>
        public static bool InLocalHandleInput { get; set; }

        public static void Replay(MapEquipUICard card, int mask)
        {
            if (card == null || GameAccess.EquipCardHandleInput == null)
            {
                return;
            }
            using (SyncScope.Enter(SyncDomain.EquipReplay))
            {
                Mask = mask;
                try
                {
                    GameAccess.EquipCardHandleInput.Invoke(card, null);
                }
                finally
                {
                    Mask = 0;
                }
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
            if (!SyncScope.IsActive(SyncDomain.EquipReplay))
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
