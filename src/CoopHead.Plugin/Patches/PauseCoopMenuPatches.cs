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
    /// Appends to menuItems so vanilla hardcoded indices 0..7 stay intact.
    /// </summary>
    [HarmonyPatch(typeof(LevelPauseGUI))]
    internal static class PauseCoopMenuPatches
    {
        private const string PauseItemName = "CoopHead_PauseCoop";
        private const int OptionsIndex = 3;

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

                var updated = new List<Text>(items) { coopItem };
                MenuItems(__instance) = updated.ToArray();

                PauseCoopController controller = __instance.gameObject.GetComponent<PauseCoopController>();
                if (controller == null)
                {
                    controller = __instance.gameObject.AddComponent<PauseCoopController>();
                }
                controller.Init(updated.Count - 1);
            }
            catch (Exception ex)
            {
                CoopSessionManager.Instance?.Log?.LogWarning("Could not add CO-OP to LevelPauseGUI: " + ex);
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
        private static bool Select_Prefix(LevelPauseGUI __instance)
        {
            PauseCoopController controller = __instance.GetComponent<PauseCoopController>();
            if (controller == null || controller.CoopItemIndex < 0)
            {
                return true;
            }
            if (Selection(__instance) != controller.CoopItemIndex)
            {
                return true;
            }
            controller.OpenModal();
            return false;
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
