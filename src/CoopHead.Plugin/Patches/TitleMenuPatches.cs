using System;
using System.Collections.Generic;
using CoopHead.Plugin.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace CoopHead.Plugin.Patches
{
    /// <summary>
    /// Adds a native "MULTIPLAYER" entry right under START on the title main menu. Selecting it hosts a
    /// Steam lobby (if none is open yet) and opens the Steam friend invite dialog.
    /// </summary>
    [HarmonyPatch(typeof(SlotSelectScreen))]
    internal static class TitleMenuPatches
    {
        // Not a real MainMenuItem: the vanilla switch ignores it, our postfix handles it.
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
        private static readonly System.Reflection.MethodInfo GetButtonDownMethod =
            AccessTools.Method(typeof(SlotSelectScreen), "GetButtonDown", new[] { typeof(CupheadButton) });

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
                Text multiplayer = UnityEngine.Object.Instantiate(start.gameObject, start.transform.parent).GetComponent<Text>();
                multiplayer.name = "CoopHead_Multiplayer";

                // The cloned LocalizationHelper would keep translating the text back to "START".
                LocalizationHelper helper = multiplayer.GetComponent<LocalizationHelper>();
                if (helper != null)
                {
                    UnityEngine.Object.DestroyImmediate(helper);
                }
                multiplayer.text = Label;

                PlaceBelow(start, multiplayer, texts, startIndex);

                var newTexts = new List<Text>(texts);
                var newItems = new List<SlotSelectScreen.MainMenuItem>(items);
                newTexts.Insert(startIndex + 1, multiplayer);
                newItems.Insert(startIndex + 1, MultiplayerItem);
                MenuTexts(__instance) = newTexts.ToArray();
                MenuItems(__instance) = newItems.ToArray();
            }
            catch (Exception ex)
            {
                Session.CoopSessionManager.Instance?.Log?.LogWarning("Could not add MULTIPLAYER to the title menu: " + ex);
            }
        }

        /// <summary>
        /// Uses the parent's layout group when there is one; otherwise shifts the following items down by the
        /// existing item spacing so the new entry gets its own row.
        /// </summary>
        private static void PlaceBelow(Text start, Text inserted, Text[] texts, int startIndex)
        {
            Transform parent = start.transform.parent;
            if (parent != null && parent.GetComponent<LayoutGroup>() != null)
            {
                inserted.transform.SetSiblingIndex(start.transform.GetSiblingIndex() + 1);
                return;
            }

            RectTransform startRect = start.rectTransform;
            Vector2 step = new Vector2(0f, -startRect.rect.height);
            if (startIndex + 1 < texts.Length)
            {
                step = texts[startIndex + 1].rectTransform.anchoredPosition - startRect.anchoredPosition;
            }

            inserted.rectTransform.anchoredPosition = startRect.anchoredPosition + step;
            for (int i = startIndex + 1; i < texts.Length; i++)
            {
                texts[i].rectTransform.anchoredPosition += step;
            }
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
            // Same gate the vanilla menu uses before acting on Accept.
            if (TimeSinceStart(__instance) < 0.75f || GetButtonDownMethod == null)
            {
                return;
            }
            if (GetButtonDownMethod.Invoke(__instance, new object[] { CupheadButton.Accept }) is bool pressed && pressed)
            {
                CoopLobbyOverlay.RequestHostAndInvite();
            }
        }
    }
}
