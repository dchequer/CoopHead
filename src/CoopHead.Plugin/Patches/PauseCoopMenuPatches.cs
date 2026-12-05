using System;
using System.Collections.Generic;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace CoopHead.Plugin.Patches
{
    /// <summary>
    /// Adds a native "CO-OP" item to LevelPauseGUI (used by both in-level PauseGUI and overworld MapPauseUI),
    /// giving full controller/keyboard access to HUD badge preferences, Unstick Characters, Resync Save, and Disconnect.
    /// Inserts directly after Options so visual and Up/Down selection order match, while remapping shifted
    /// vanilla indices (OnPause/Init/Select) cleanly.
    /// </summary>
    [HarmonyPatch(typeof(LevelPauseGUI))]
    internal static class PauseCoopMenuPatches
    {
        private const string PauseItemName = "CoopHead_PauseCoop";
        private const int OptionsIndex = 3;
        private const int VanillaExitDesktopIndex = 7;

        private static readonly AccessTools.FieldRef<LevelPauseGUI, Text[]> MenuItems =
            AccessTools.FieldRefAccess<LevelPauseGUI, Text[]>("menuItems");
        private static readonly AccessTools.FieldRef<LevelPauseGUI, int> Selection =
            AccessTools.FieldRefAccess<LevelPauseGUI, int>("_selection");

        [HarmonyPatch("Awake")]
        [HarmonyPostfix]
        private static void Awake_Postfix(LevelPauseGUI __instance)
        {
            try
            {
                Text[] items = MenuItems(__instance);
                if (items == null || items.Length <= OptionsIndex)
                {
                    return;
                }
                if (items[0] != null && items[0].font != null)
                {
                    NativeUiTheme.CaptureMenuFont(items[0].font);
                }
                if (Array.Exists(items, t => t != null && t.name == PauseItemName))
                {
                    return;
                }

                Text optionsItem = items[OptionsIndex];
                if (optionsItem == null)
                {
                    return;
                }

                Text coopItem = UnityEngine.Object.Instantiate(optionsItem.gameObject, optionsItem.transform.parent).GetComponent<Text>();
                coopItem.name = PauseItemName;

                LocalizationHelper loc = coopItem.GetComponent<LocalizationHelper>();
                if (loc != null)
                {
                    UnityEngine.Object.DestroyImmediate(loc);
                }
                coopItem.text = "CO-OP";
                coopItem.color = items[items.Length - 1] != null ? items[items.Length - 1].color : optionsItem.color;
                coopItem.gameObject.SetActive(true);

                NativeUiTheme.PlaceMenuItemBelow(optionsItem, coopItem, items);

                int insertIndex = OptionsIndex + 1;
                var updated = new List<Text>(items);
                updated.Insert(insertIndex, coopItem);
                MenuItems(__instance) = updated.ToArray();

                PauseCoopController controller = __instance.gameObject.GetComponent<PauseCoopController>();
                if (controller == null)
                {
                    controller = __instance.gameObject.AddComponent<PauseCoopController>();
                }
                controller.Init(insertIndex);
            }
            catch (Exception ex)
            {
                CoopSessionManager.Instance?.Log?.LogWarning("Could not add CO-OP to LevelPauseGUI: " + ex);
            }
        }

        [HarmonyPatch("Init", new[] { typeof(bool), typeof(OptionsGUI), typeof(AchievementsGUI), typeof(RestartTowerConfirmGUI) })]
        [HarmonyPostfix]
        private static void Init_Postfix(LevelPauseGUI __instance)
        {
            PauseCoopController controller = __instance.GetComponent<PauseCoopController>();
            if (controller == null || controller.CoopItemIndex < 0)
            {
                return;
            }
            // Vanilla Init() hid index 7 on console; after inserting CO-OP at 4, ExitToTitle is 7 and ExitToDesktop is 8.
            if (PlatformHelper.IsConsole)
            {
                Text[] items = MenuItems(__instance);
                int shiftedExitDesktop = VanillaExitDesktopIndex + 1;
                if (items != null && shiftedExitDesktop < items.Length)
                {
                    items[VanillaExitDesktopIndex]?.gameObject.SetActive(true);
                    items[shiftedExitDesktop]?.gameObject.SetActive(false);
                }
            }
        }

        [HarmonyPatch("OnPause")]
        [HarmonyPostfix]
        private static void OnPause_Postfix(LevelPauseGUI __instance)
        {
            PauseCoopController controller = __instance.GetComponent<PauseCoopController>();
            if (controller == null || controller.CoopItemIndex < 0)
            {
                return;
            }
            Text[] items = MenuItems(__instance);
            if (items == null)
            {
                return;
            }
            // Vanilla OnPause() hardcodes index 4 for Player2Leave; restore CO-OP at 4 and apply Multiplayer to 5.
            if (controller.CoopItemIndex < items.Length && items[controller.CoopItemIndex] != null)
            {
                items[controller.CoopItemIndex].gameObject.SetActive(true);
            }
            int shiftedPlayer2Leave = controller.CoopItemIndex + 1;
            if (shiftedPlayer2Leave < items.Length && items[shiftedPlayer2Leave] != null)
            {
                items[shiftedPlayer2Leave].gameObject.SetActive(PlayerManager.Multiplayer);
            }
        }

        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static bool Update_Prefix(LevelPauseGUI __instance)
        {
            PauseCoopController controller = __instance.GetComponent<PauseCoopController>();
            if (controller != null && controller.Modal != null && controller.Modal.IsActiveOrJustClosed)
            {
                return false;
            }
            if (CoopLobbyOverlay.IsQuickMenuOpen || UpdatePrompt.IsOpen)
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch("Select")]
        [HarmonyPrefix]
        private static bool Select_Prefix(LevelPauseGUI __instance, out int __state)
        {
            __state = Selection(__instance);
            PauseCoopController controller = __instance.GetComponent<PauseCoopController>();
            if (controller == null || controller.CoopItemIndex < 0)
            {
                return true;
            }
            if (__state == controller.CoopItemIndex)
            {
                controller.OpenModal();
                return false;
            }
            if (__state > controller.CoopItemIndex)
            {
                Selection(__instance) = __state - 1;
            }
            return true;
        }

        [HarmonyPatch("Select")]
        [HarmonyPostfix]
        private static void Select_Postfix(LevelPauseGUI __instance, int __state)
        {
            PauseCoopController controller = __instance.GetComponent<PauseCoopController>();
            if (controller != null && controller.CoopItemIndex >= 0 && __state > controller.CoopItemIndex)
            {
                Selection(__instance) = __state;
            }
        }

        [HarmonyPatch("OnUnpause")]
        [HarmonyPostfix]
        private static void OnUnpause_Postfix(LevelPauseGUI __instance)
        {
            PauseCoopController controller = __instance.GetComponent<PauseCoopController>();
            controller?.Modal?.Close(false);
        }
    }

    internal sealed class PauseCoopController : MonoBehaviour
    {
        private bool _confirmDisconnect;
        public int CoopItemIndex { get; private set; } = -1;
        public NativeCoopModal Modal { get; private set; }

        public void Init(int coopItemIndex)
        {
            CoopItemIndex = coopItemIndex;
            if (Modal == null)
            {
                Modal = gameObject.AddComponent<NativeCoopModal>();
                Modal.Initialize(1215);
            }
        }

        public void OpenModal()
        {
            _confirmDisconnect = false;
            Modal.Open(
                "CO-OP",
                BuildSubtitle,
                BuildRows,
                () => "ENTER / A: SELECT     ESC / B: BACK TO PAUSE",
                onClose: () => _confirmDisconnect = false,
                width: 560f);
        }

        private static string BuildSubtitle()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return "Currently playing offline.\nHost or join co-op from the Title Screen's MULTIPLAYER menu.";
            }
            string partner = string.IsNullOrEmpty(session.PartnerName) ? "partner" : session.PartnerName;
            string role = session.IsHost ? "HOST (P1)" : "GUEST (P2)";
            return role + "  ·  Playing with <b>" + partner + "</b>  ·  " + session.PingMs + " ms";
        }

        private List<NativeCoopModal.RowSpec> BuildRows()
        {
            var rows = new List<NativeCoopModal.RowSpec>();
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null)
            {
                CoopLobbyOverlay.AppendLobbyActionRows(
                    rows,
                    Modal,
                    session,
                    ref _confirmDisconnect,
                    () => _confirmDisconnect = true,
                    () => _confirmDisconnect = false,
                    onOpenJoinCode: null,
                    includeGameplayActions: true);
            }
            else
            {
                rows.Add(new NativeCoopModal.RowSpec
                {
                    Label = "HUD BADGE",
                    ValueText = "< " + NativeUiTheme.FormatHudBadgeMode(NativeUiTheme.HudBadgeMode) + " >",
                    OnAdjust = delta => NativeUiTheme.CycleHudBadgeMode(delta)
                });
            }

            rows.Add(new NativeCoopModal.RowSpec
            {
                Label = "BACK",
                OnAccept = () => Modal.Close(true)
            });
            return rows;
        }
    }
}
