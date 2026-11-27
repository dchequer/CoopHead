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

        [HarmonyPatch("Buy", new[] { typeof(PlayerId), typeof(Weapon) })]
        [HarmonyPostfix]
        private static void BuyWeapon_Postfix(PlayerData __instance, PlayerId player, Weapon value, bool __result)
        {
            if (!__result || SaveSyncManager.IsApplyingRemoteSaveMutation)
            {
                return;
            }
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return;
            }

            PlayerId partner = player == PlayerId.PlayerOne ? PlayerId.PlayerTwo : PlayerId.PlayerOne;
            int cost = WeaponProperties.GetValue(value);
            SaveSyncManager.IsApplyingRemoteSaveMutation = true;
            try
            {
                if (!__instance.IsUnlocked(partner, value))
                {
                    __instance.Gift(partner, value);
                }
                if (GameAccess.PlayerDataInventories?.GetValue(__instance) is PlayerData.PlayerInventories invs)
                {
                    PlayerData.PlayerInventory partnerInv = invs.GetPlayer(partner);
                    partnerInv.money = Mathf.Max(0, partnerInv.money - cost);
                }
            }
            finally
            {
                SaveSyncManager.IsApplyingRemoteSaveMutation = false;
            }

            SaveSyncManager.Instance?.SendShopPurchase(player, ShopItemKind.Weapon, (int)value, cost);
        }

        [HarmonyPatch("Buy", new[] { typeof(PlayerId), typeof(Super) })]
        [HarmonyPostfix]
        private static void BuySuper_Postfix(PlayerData __instance, PlayerId player, Super value, bool __result)
        {
            if (!__result || SaveSyncManager.IsApplyingRemoteSaveMutation)
            {
                return;
            }
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return;
            }

            PlayerId partner = player == PlayerId.PlayerOne ? PlayerId.PlayerTwo : PlayerId.PlayerOne;
            int cost = WeaponProperties.GetValue(value);
            SaveSyncManager.IsApplyingRemoteSaveMutation = true;
            try
            {
                if (!__instance.IsUnlocked(partner, value))
                {
                    __instance.Gift(partner, value);
                }
                if (GameAccess.PlayerDataInventories?.GetValue(__instance) is PlayerData.PlayerInventories invs)
                {
                    PlayerData.PlayerInventory partnerInv = invs.GetPlayer(partner);
                    partnerInv.money = Mathf.Max(0, partnerInv.money - cost);
                }
            }
            finally
            {
                SaveSyncManager.IsApplyingRemoteSaveMutation = false;
            }

            SaveSyncManager.Instance?.SendShopPurchase(player, ShopItemKind.Super, (int)value, cost);
        }

        [HarmonyPatch("Buy", new[] { typeof(PlayerId), typeof(Charm) })]
        [HarmonyPostfix]
        private static void BuyCharm_Postfix(PlayerData __instance, PlayerId player, Charm value, bool __result)
        {
            if (!__result || SaveSyncManager.IsApplyingRemoteSaveMutation)
            {
                return;
            }
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return;
            }

            PlayerId partner = player == PlayerId.PlayerOne ? PlayerId.PlayerTwo : PlayerId.PlayerOne;
            int cost = WeaponProperties.GetValue(value);
            SaveSyncManager.IsApplyingRemoteSaveMutation = true;
            try
            {
                if (!__instance.IsUnlocked(partner, value))
                {
                    __instance.Gift(partner, value);
                }
                if (GameAccess.PlayerDataInventories?.GetValue(__instance) is PlayerData.PlayerInventories invs)
                {
                    PlayerData.PlayerInventory partnerInv = invs.GetPlayer(partner);
                    partnerInv.money = Mathf.Max(0, partnerInv.money - cost);
                }
            }
            finally
            {
                SaveSyncManager.IsApplyingRemoteSaveMutation = false;
            }

            SaveSyncManager.Instance?.SendShopPurchase(player, ShopItemKind.Charm, (int)value, cost);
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
