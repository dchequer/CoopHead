using System;
using System.Collections.Generic;
using System.Reflection;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace CoopHead.Plugin.Patches
{
    /// <summary>
    /// Adds a native "MULTIPLAYER" entry right under START on the title main menu plus a controller/keyboard
    /// navigable parchment card (Host &amp; Invite, Join by Code, Local UDP test, live status, and quick jump to
    /// save slots once connected).
    /// </summary>
    [HarmonyPatch(typeof(SlotSelectScreen))]
    internal static class TitleMenuPatches
    {
        // Not a real MainMenuItem: the vanilla switch ignores it, our menu controller handles it.
        internal const SlotSelectScreen.MainMenuItem MultiplayerItem = (SlotSelectScreen.MainMenuItem)100;
        private const string Label = "MULTIPLAYER";

        private static readonly AccessTools.FieldRef<SlotSelectScreen, Text[]> MenuTexts =
            AccessTools.FieldRefAccess<SlotSelectScreen, Text[]>("mainMenuItems");
        private static readonly AccessTools.FieldRef<SlotSelectScreen, SlotSelectScreen.MainMenuItem[]> MenuItems =
            AccessTools.FieldRefAccess<SlotSelectScreen, SlotSelectScreen.MainMenuItem[]>("_availableMainMenuItems");
        private static readonly AccessTools.FieldRef<SlotSelectScreen, int> MenuSelection =
            AccessTools.FieldRefAccess<SlotSelectScreen, int>("_mainMenuSelection");
        private static readonly AccessTools.FieldRef<SlotSelectScreen, float> TimeSinceStart =
            AccessTools.FieldRefAccess<SlotSelectScreen, float>("timeSinceStart");
        private static readonly AccessTools.FieldRef<SlotSelectScreen, RectTransform> MainMenuChild =
            AccessTools.FieldRefAccess<SlotSelectScreen, RectTransform>("mainMenuChild");
        private static readonly AccessTools.FieldRef<SlotSelectScreen, SlotSelectScreenSlot[]> SlotsField =
            AccessTools.FieldRefAccess<SlotSelectScreen, SlotSelectScreenSlot[]>("slots");

        private static readonly MethodInfo GetButtonDownMethod =
            AccessTools.Method(typeof(SlotSelectScreen), "GetButtonDown", new[] { typeof(CupheadButton) });
        private static readonly MethodInfo SetStateMethod =
            AccessTools.Method(typeof(SlotSelectScreen), "SetState", new[] { typeof(SlotSelectScreen.State) });

        [HarmonyPatch("Awake")]
        [HarmonyPostfix]
        private static void Awake_Postfix(SlotSelectScreen __instance)
        {
            try
            {
                Text[] texts = MenuTexts(__instance);
                SlotSelectScreen.MainMenuItem[] items = MenuItems(__instance);
                int startIndex = Array.IndexOf(items, SlotSelectScreen.MainMenuItem.Start);
                if (texts == null || items == null || startIndex < 0 || Array.IndexOf(items, MultiplayerItem) >= 0)
                {
                    return;
                }

                Text start = texts[startIndex];
                if (start != null && start.font != null)
                {
                    NativeUiTheme.CaptureMenuFont(start.font);
                }

                Text multiplayer = UnityEngine.Object.Instantiate(start.gameObject, start.transform.parent).GetComponent<Text>();
                multiplayer.name = "CoopHead_Multiplayer";

                // The cloned LocalizationHelper would keep translating the text back to "START".
                LocalizationHelper helper = multiplayer.GetComponent<LocalizationHelper>();
                if (helper != null)
                {
                    UnityEngine.Object.DestroyImmediate(helper);
                }
                multiplayer.text = Label;

                NativeUiTheme.PlaceMenuItemBelow(start, multiplayer, texts);

                var newTexts = new List<Text>(texts);
                var newItems = new List<SlotSelectScreen.MainMenuItem>(items);
                newTexts.Insert(startIndex + 1, multiplayer);
                newItems.Insert(startIndex + 1, MultiplayerItem);
                MenuTexts(__instance) = newTexts.ToArray();
                MenuItems(__instance) = newItems.ToArray();

                TitleMultiplayerController controller = __instance.gameObject.GetComponent<TitleMultiplayerController>();
                if (controller == null)
                {
                    controller = __instance.gameObject.AddComponent<TitleMultiplayerController>();
                    controller.Init(__instance, MainMenuChild(__instance), start);
                }
            }
            catch (Exception ex)
            {
                CoopSessionManager.Instance?.Log?.LogWarning("Could not add MULTIPLAYER to the title menu: " + ex);
            }
        }

        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static bool Update_Prefix(SlotSelectScreen __instance)
        {
            TitleMultiplayerController controller = __instance.GetComponent<TitleMultiplayerController>();
            if (controller != null)
            {
                controller.TickStatus();
                if (controller.Modal.IsActiveOrJustClosed)
                {
                    return false;
                }
            }
            if (CoopLobbyOverlay.IsQuickMenuOpen || UpdatePrompt.IsOpen)
            {
                return false;
            }
            return true;
        }

        [HarmonyPatch("UpdateMainMenu")]
        [HarmonyPostfix]
        private static void UpdateMainMenu_Postfix(SlotSelectScreen __instance)
        {
            SlotSelectScreen.MainMenuItem[] items = MenuItems(__instance);
            int selection = MenuSelection(__instance);
            if (items == null || selection < 0 || selection >= items.Length || items[selection] != MultiplayerItem)
            {
                return;
            }
            if (TimeSinceStart(__instance) < 0.75f || GetButtonDownMethod == null)
            {
                return;
            }
            if (GetButtonDownMethod.Invoke(__instance, new object[] { CupheadButton.Accept }) is bool pressed && pressed)
            {
                TitleMultiplayerController controller = __instance.GetComponent<TitleMultiplayerController>();
                if (controller != null)
                {
                    controller.OpenMenu();
                }
                else
                {
                    CoopLobbyOverlay.RequestHostAndInvite();
                }
            }
        }

        internal static void OpenSlotSelect(SlotSelectScreen screen)
        {
            if (screen == null || SetStateMethod == null)
            {
                return;
            }
            SetStateMethod.Invoke(screen, new object[] { SlotSelectScreen.State.SlotSelect });
            SlotSelectScreenSlot[] slots = SlotsField(screen);
            if (slots != null)
            {
                for (int i = 0; i < slots.Length && i < 3; i++)
                {
                    slots[i]?.Init(i);
                }
            }
        }
    }

    internal sealed class TitleMultiplayerController : MonoBehaviour
    {
        private SlotSelectScreen _screen;
        private Text _statusLabel;
        private bool _showAdvanced;
        private bool _enterCodeMode;
        private bool _confirmDisconnect;
        private string _joinCodeInput = string.Empty;
        private bool _wasActive;
        private bool _wasOpenSession;

        public NativeCoopModal Modal { get; private set; }

        public void Init(SlotSelectScreen screen, RectTransform mainMenuChild, Text templateText)
        {
            _screen = screen;
            Modal = gameObject.AddComponent<NativeCoopModal>();
            Modal.Initialize(1210);

            if (mainMenuChild != null && templateText != null)
            {
                RectTransform bannerRt = NativeUiTheme.CreateRect("CoopHead_TitleStatus", mainMenuChild);
                bannerRt.anchorMin = new Vector2(0.5f, 0f);
                bannerRt.anchorMax = new Vector2(0.5f, 0f);
                bannerRt.pivot = new Vector2(0.5f, 0f);
                bannerRt.anchoredPosition = new Vector2(0f, 34f);
                bannerRt.sizeDelta = new Vector2(720f, 32f);

                _statusLabel = bannerRt.gameObject.AddComponent<Text>();
                _statusLabel.font = templateText.font;
                _statusLabel.fontSize = 18;
                _statusLabel.fontStyle = FontStyle.Bold;
                _statusLabel.alignment = TextAnchor.MiddleCenter;
                _statusLabel.color = NativeUiTheme.InkDark;
                _statusLabel.supportRichText = true;
                _statusLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
                _statusLabel.verticalOverflow = VerticalWrapMode.Overflow;
            }
        }

        public void TickStatus()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && (session.IsActive != _wasActive || session.HasOpenSession != _wasOpenSession))
            {
                _wasActive = session.IsActive;
                _wasOpenSession = session.HasOpenSession;
                Modal?.RequestRebuild();
            }

            if (_statusLabel == null)
            {
                return;
            }
            if (session == null || !session.HasOpenSession)
            {
                _statusLabel.text = string.Empty;
                return;
            }
            if (session.IsActive)
            {
                string partner = string.IsNullOrEmpty(session.PartnerName) ? "Partner" : session.PartnerName;
                _statusLabel.text = session.IsHost
                    ? "CO-OP READY  ·  " + partner + " JOINED  (PRESS START)"
                    : "CONNECTED TO " + partner + "  ·  HOST PICKS THE SAVE";
            }
            else if (session.IsTransportConnected)
            {
                _statusLabel.text = "CONNECTING TO PARTNER...";
            }
            else
            {
                _statusLabel.text = session.IsHost
                    ? "HOSTING LOBBY  ·  WAITING FOR FRIEND..."
                    : "JOINING LOBBY...";
            }
        }

        public void OpenMenu()
        {
            _showAdvanced = false;
            _enterCodeMode = false;
            _confirmDisconnect = false;
            Modal.Open(
                "MULTIPLAYER",
                BuildSubtitle,
                BuildRows,
                () => "ENTER / A: SELECT     ESC / B: BACK",
                onClose: () =>
                {
                    _enterCodeMode = false;
                    _confirmDisconnect = false;
                },
                initialInput: _joinCodeInput,
                width: 580f);
        }

        private static string BuildSubtitle()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                return "Session manager unavailable.";
            }
            if (session.IsActive)
            {
                string partner = string.IsNullOrEmpty(session.PartnerName) ? "partner" : session.PartnerName;
                return session.IsHost
                    ? "Connected with <b>" + partner + "</b> (" + session.PingMs + " ms).\nChoose a save slot to start playing!"
                    : "Connected with <b>" + partner + "</b> (" + session.PingMs + " ms).\nWaiting for the host to pick a save slot.";
            }
            if (session.HasOpenSession)
            {
                return session.IsHost
                    ? "Steam lobby is open — waiting for a friend to join..."
                    : "Joining partner's Steam lobby...";
            }
            return "Play Cuphead online together over Steam P2P.\nBoth players need the same CoopHead version.";
        }

        private List<NativeCoopModal.RowSpec> BuildRows()
        {
            var rows = new List<NativeCoopModal.RowSpec>();
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                rows.Add(new NativeCoopModal.RowSpec { Label = "BACK", OnAccept = () => Modal.Close(true) });
                return rows;
            }

            if (_enterCodeMode && !session.HasOpenSession)
            {
                CoopLobbyOverlay.AppendCodeEntryRows(rows, Modal, session, val => _joinCodeInput = val, () => _enterCodeMode = false);
                return rows;
            }

            if (session.IsActive && session.IsHost)
            {
                rows.Add(new NativeCoopModal.RowSpec
                {
                    Label = "CHOOSE SAVE SLOT",
                    OnAccept = () =>
                    {
                        Modal.Close(false);
                        TitleMenuPatches.OpenSlotSelect(_screen);
                    }
                });
            }

            CoopLobbyOverlay.AppendLobbyActionRows(
                rows,
                Modal,
                session,
                ref _confirmDisconnect,
                () => _confirmDisconnect = true,
                () => _confirmDisconnect = false,
                onOpenJoinCode: () => _enterCodeMode = true,
                includeGameplayActions: false);

            if (!session.HasOpenSession)
            {
                CoopLobbyOverlay.AppendLocalTestRows(rows, session, _showAdvanced, () => _showAdvanced = !_showAdvanced);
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
