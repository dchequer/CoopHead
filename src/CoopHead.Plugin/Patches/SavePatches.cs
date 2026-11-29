using CoopHead.Core.Net;
using CoopHead.Plugin.Save;
using CoopHead.Plugin.Session;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Patches
{
    [HarmonyPatch(typeof(PlayerData))]
    internal static class PlayerDataPatches
    {
        private static bool ShouldUseGuestMirror()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            return session != null
                && session.IsActive
                && !session.IsHost
                && SaveSyncManager.Instance != null
                && SaveSyncManager.Instance.GuestMirrorData != null;
        }

        [HarmonyPatch("get_Data")]
        [HarmonyPrefix]
        private static bool GetData_Prefix(ref PlayerData __result)
        {
            if (!ShouldUseGuestMirror())
            {
                return true;
            }
            __result = SaveSyncManager.Instance.GuestMirrorData;
            return false;
        }

        [HarmonyPatch("GetDataForSlot")]
        [HarmonyPrefix]
        private static bool GetDataForSlot_Prefix(ref PlayerData __result)
        {
            if (!ShouldUseGuestMirror())
            {
                return true;
            }
            __result = SaveSyncManager.Instance.GuestMirrorData;
            return false;
        }

        [HarmonyPatch("Save")]
        [HarmonyPrefix]
        private static bool Save_Prefix(int fileIndex)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return true;
            }

            if (!session.IsHost)
            {
                SaveSyncManager.Instance?.WriteGuestMirrorToDisk();
                return false;
            }
            return true;
        }

        [HarmonyPatch("Save")]
        [HarmonyPostfix]
        private static void Save_Postfix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && session.IsHost)
            {
                SaveSyncManager.Instance?.SendFullSaveToGuest();
            }
        }

        // Per-player wallets (vanilla co-op rules): the buyer's own PlayerData.Buy already charged the buyer
        // and unlocked the item for the buyer only. Just tell the partner so its copy of the save matches.
        [HarmonyPatch("Buy", new[] { typeof(PlayerId), typeof(Weapon) })]
        [HarmonyPostfix]
        private static void BuyWeapon_Postfix(PlayerId player, Weapon value, bool __result)
        {
            SendLocalPurchase(__result, player, ShopItemKind.Weapon, (int)value, WeaponProperties.GetValue(value));
        }

        [HarmonyPatch("Buy", new[] { typeof(PlayerId), typeof(Super) })]
        [HarmonyPostfix]
        private static void BuySuper_Postfix(PlayerId player, Super value, bool __result)
        {
            SendLocalPurchase(__result, player, ShopItemKind.Super, (int)value, WeaponProperties.GetValue(value));
        }

        [HarmonyPatch("Buy", new[] { typeof(PlayerId), typeof(Charm) })]
        [HarmonyPostfix]
        private static void BuyCharm_Postfix(PlayerId player, Charm value, bool __result)
        {
            SendLocalPurchase(__result, player, ShopItemKind.Charm, (int)value, WeaponProperties.GetValue(value));
        }

        private static void SendLocalPurchase(bool bought, PlayerId player, ShopItemKind kind, int itemId, int cost)
        {
            if (!bought || SaveSyncManager.IsApplyingRemoteSaveMutation)
            {
                return;
            }
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || player != session.LocalPlayerId)
            {
                return;
            }
            SaveSyncManager.Instance?.SendShopPurchase(player, kind, itemId, cost);
        }

        [HarmonyPatch("SetLevelCoinCollected")]
        [HarmonyPostfix]
        private static void SetLevelCoinCollected_Postfix(LevelCoin coin, bool collected, PlayerId player)
        {
            if (SaveSyncManager.IsApplyingRemoteSaveMutation || coin == null)
            {
                return;
            }
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && player == session.LocalPlayerId)
            {
                SaveSyncManager.Instance?.SendCoinCollected(coin.GlobalID, collected, player);
            }
        }
    }

    [HarmonyPatch(typeof(SlotSelectScreen))]
    internal static class SlotSelectScreenPatches
    {
        // The connected guest can't navigate the main/save menus: only the host starts the game or picks a
        // save, and the guest is brought along by the host's transition (overlay shows "Waiting for host").
        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        private static bool Update_Prefix()
        {
            return !Sync.SceneSyncManager.IsGuestWaitingInMenus;
        }

        [HarmonyPatch("EnterGame")]
        [HarmonyPostfix]
        private static void EnterGame_Postfix()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null && session.IsActive && session.IsHost && !SceneLoader.CurrentlyLoading)
            {
                SaveSyncManager.Instance?.SendFullSaveToGuest(includeSceneLoad: false, forceInGame: true);
            }
        }
    }

    [HarmonyPatch(typeof(MapEquipUICardBackSelect))]
    internal static class LoadoutEquipPatches
    {
        [HarmonyPatch("Accept")]
        [HarmonyPostfix]
        private static void Accept_Postfix(MapEquipUICardBackSelect __instance)
        {
            SyncCardLoadout(__instance);
        }

        [HarmonyPatch("Unequip")]
        [HarmonyPostfix]
        private static void Unequip_Postfix(MapEquipUICardBackSelect __instance)
        {
            SyncCardLoadout(__instance);
        }

        private static void SyncCardLoadout(MapEquipUICardBackSelect card)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive || card == null || GameAccess.EquipSidePlayerId == null)
            {
                return;
            }
            PlayerId id = (PlayerId)GameAccess.EquipSidePlayerId.GetValue(card, null);
            if (id == session.LocalPlayerId)
            {
                SaveSyncManager.Instance?.SendLocalLoadout(id);
            }
        }
    }
}
