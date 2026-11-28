using System;
using System.Collections.Generic;
using System.IO;
using CoopHead.Core.Net;
using CoopHead.Core.Save;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using UnityEngine;

namespace CoopHead.Plugin.Save
{
    public sealed class SaveSyncManager : MonoBehaviour
    {
        private readonly ChunkAssembler _chunkAssembler = new ChunkAssembler();
        private CoopSessionManager _session;
        private int _transferId = 1;

        public static SaveSyncManager Instance { get; private set; }
        public static bool IsApplyingRemoteSaveMutation { get; internal set; }

        public PlayerData GuestMirrorData { get; private set; }
        public bool HasReceivedHostSave => _session != null && (_session.IsHost ? PlayerData.inGame : GuestMirrorData != null);

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
            _session.RegisterHandler(PacketType.SaveSnapshotChunk, OnSaveSnapshotChunk);
            _session.RegisterHandler(PacketType.SaveSnapshotComplete, OnSaveSnapshotComplete);
            _session.RegisterHandler(PacketType.LoadoutChanged, OnRemoteLoadoutChanged);
            _session.RegisterHandler(PacketType.ShopPurchase, OnRemoteShopPurchase);
            _session.RegisterHandler(PacketType.CoinCollected, OnRemoteCoinCollected);

            _session.OnHandshakeCompleted += HandleHandshakeCompleted;
            _session.OnSessionEnded += HandleSessionEnded;
        }

        private void HandleHandshakeCompleted()
        {
            if (_session.IsHost && PlayerData.inGame)
            {
                if (Map.Current != null && !PlayerManager.DoesPlayerExist(PlayerId.PlayerTwo))
                {
                    PlayerManager.Multiplayer = true;
                    GameAccess.MapOnPlayerJoined?.Invoke(Map.Current, new object[] { PlayerId.PlayerTwo });
                }
                SendFullSaveToGuest(includeSceneLoad: true);
            }
        }

        private void HandleSessionEnded(string reason)
        {
            GuestMirrorData = null;
            _chunkAssembler.Reset(-1, -1);
        }

        public string GetGuestMirrorFilePath()
        {
            string baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cuphead");
            if (OnlineManager.Instance != null && OnlineManager.Instance.Interface is OnlineInterfaceSteam steamIf)
            {
                if (GameAccess.SteamSavePathProp?.GetValue(steamIf, null) is string savePath && !string.IsNullOrEmpty(savePath))
                {
                    baseDir = savePath;
                }
            }
            ulong hostId = _session != null && _session.Transport != null ? _session.Transport.RemotePeerId : 0UL;
            return Path.Combine(baseDir, "coophead_mirror_" + hostId + ".sav");
        }

        public void WriteGuestMirrorToDisk()
        {
            if (GuestMirrorData == null)
            {
                return;
            }
            try
            {
                GameAccess.PlayerDataDialoguerState?.SetValue(GuestMirrorData, Dialoguer.GetGlobalVariablesState());
                string json = JsonUtility.ToJson(GuestMirrorData);
                string path = GetGuestMirrorFilePath();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                _session.Log?.LogError("Failed writing guest mirror save: " + ex);
            }
        }

        public void SendFullSaveToGuest(bool includeSceneLoad = true, bool forceInGame = false)
        {
            if (_session == null || !_session.IsActive || !_session.IsHost)
            {
                return;
            }

            PlayerData active = PlayerData.Data;
            if (active == null)
            {
                return;
            }

            bool inGameFlag = forceInGame || PlayerData.inGame;
            EnsureSharedInventories(active);
            GameAccess.PlayerDataDialoguerState?.SetValue(active, Dialoguer.GetGlobalVariablesState());
            string json = JsonUtility.ToJson(active);

            int transferId = _transferId++;
            List<byte[]> chunks = ChunkTransferBuilder.SplitString(json, CoopProtocol.MaxSaveChunkBytes);

            for (int i = 0; i < chunks.Count; i++)
            {
                PacketWriter cw = new PacketWriter(64 + chunks[i].Length);
                cw.WriteInt32(transferId);
                cw.WriteInt32(i);
                cw.WriteInt32(chunks.Count);
                cw.WriteBytes(chunks[i]);
                _session.Send(PacketType.SaveSnapshotChunk, cw, SendMode.Reliable);
            }

            PacketWriter done = new PacketWriter(128);
            done.WriteInt32(transferId);
            done.WriteInt32(PlayerData.CurrentSaveFileIndex);
            done.WriteBool(PlayerManager.player1IsMugman);
            done.WriteBool(inGameFlag);
            done.WriteString(includeSceneLoad ? (SceneLoader.SceneName ?? string.Empty) : string.Empty);
            done.WriteInt32((int)active.CurrentMap);
            _session.Send(PacketType.SaveSnapshotComplete, done, SendMode.Reliable);
            _session.Log?.LogInfo("Sent full save snapshot to Guest (inGame=" + inGameFlag + ", includeSceneLoad=" + includeSceneLoad + ")");
        }

        public void SendLocalLoadout(PlayerId id)
        {
            if (_session == null || !_session.IsActive || PlayerData.Data == null)
            {
                return;
            }
            PlayerData.PlayerLoadouts.PlayerLoadout loadout = PlayerData.Data.Loadouts.GetPlayerLoadout(id);
            PacketWriter w = new PacketWriter(32);
            w.WriteByte((byte)id);
            w.WriteInt32((int)loadout.primaryWeapon);
            w.WriteInt32((int)loadout.secondaryWeapon);
            w.WriteInt32((int)loadout.super);
            w.WriteInt32((int)loadout.charm);
            w.WriteBool(loadout.HasEquippedSecondaryRegularWeapon);
            w.WriteBool(loadout.HasEquippedSecondarySHMUPWeapon);
            _session.Send(PacketType.LoadoutChanged, w, SendMode.Reliable);
        }

        public void SendShopPurchase(PlayerId buyer, ShopItemKind kind, int itemId, int cost)
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }
            PacketWriter w = new PacketWriter(24);
            w.WriteByte((byte)buyer);
            w.WriteByte((byte)kind);
            w.WriteInt32(itemId);
            w.WriteInt32(cost);
            _session.Send(PacketType.ShopPurchase, w, SendMode.Reliable);
        }

        public void SendCoinCollected(string coinId, bool collected, PlayerId collector)
        {
            if (_session == null || !_session.IsActive || string.IsNullOrEmpty(coinId))
            {
                return;
            }
            PacketWriter w = new PacketWriter(64);
            w.WriteString(coinId);
            w.WriteBool(collected);
            w.WriteByte((byte)collector);
            _session.Send(PacketType.CoinCollected, w, SendMode.Reliable);
        }

        private void OnSaveSnapshotChunk(PacketReader reader)
        {
            if (_session.IsHost)
            {
                return;
            }
            int transferId = reader.ReadInt32();
            int index = reader.ReadInt32();
            int total = reader.ReadInt32();
            byte[] data = reader.ReadBytes();

            if (_chunkAssembler.AddChunk(transferId, index, total, data, out string completedJson))
            {
                ApplyGuestSaveSnapshot(completedJson);
            }
        }

        private void ApplyGuestSaveSnapshot(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return;
            }

            PlayerData parsed = JsonUtility.FromJson<PlayerData>(json);
            if (parsed == null)
            {
                return;
            }

            if (GameAccess.PlayerDataMigrate != null)
            {
                parsed = (PlayerData)GameAccess.PlayerDataMigrate.Invoke(null, new object[] { parsed }) ?? parsed;
            }

            EnsureSharedInventories(parsed);
            GuestMirrorData = parsed;
            GameAccess.PlayerDataLoadDialogue?.Invoke(GuestMirrorData, null);
            WriteGuestMirrorToDisk();
            _session.Log?.LogInfo("Applied Host save snapshot to Guest mirror.");
        }

        private void OnSaveSnapshotComplete(PacketReader reader)
        {
            if (_session.IsHost)
            {
                return;
            }
            reader.ReadInt32(); // transferId
            int hostSlot = reader.ReadInt32();
            bool hostP1IsMugman = reader.ReadBool();
            bool hostInGame = reader.ReadBool();
            string hostSceneName = reader.ReadString();
            reader.ReadInt32(); // hostMap

            PlayerData.CurrentSaveFileIndex = hostSlot;
            PlayerManager.player1IsMugman = hostP1IsMugman;
            PlayerData.inGame = hostInGame;
            PlayerManager.Multiplayer = true;

            if (hostInGame && !string.IsNullOrEmpty(hostSceneName) && SceneLoader.SceneName != hostSceneName)
            {
                SceneSyncManager.Instance?.ExecuteRemoteSceneName(hostSceneName, UnityEngine.Random.Range(int.MinValue, int.MaxValue));
            }
            else if (hostInGame && Map.Current != null && !PlayerManager.DoesPlayerExist(PlayerId.PlayerTwo))
            {
                GameAccess.MapOnPlayerJoined?.Invoke(Map.Current, new object[] { PlayerId.PlayerTwo });
            }
        }

        private void OnRemoteLoadoutChanged(PacketReader reader)
        {
            if (PlayerData.Data == null)
            {
                return;
            }
            PlayerId id = (PlayerId)reader.ReadByte();
            Weapon primary = (Weapon)reader.ReadInt32();
            Weapon secondary = (Weapon)reader.ReadInt32();
            Super super = (Super)reader.ReadInt32();
            Charm charm = (Charm)reader.ReadInt32();
            bool hasSecReg = reader.ReadBool();
            bool hasSecShmup = reader.ReadBool();

            PlayerData.PlayerLoadouts.PlayerLoadout loadout = PlayerData.Data.Loadouts.GetPlayerLoadout(id);
            loadout.primaryWeapon = primary;
            loadout.secondaryWeapon = secondary;
            loadout.super = super;
            loadout.charm = charm;
            loadout.HasEquippedSecondaryRegularWeapon = hasSecReg;
            loadout.HasEquippedSecondarySHMUPWeapon = hasSecShmup;

            if (AbstractEquipUI.Current != null)
            {
                MapEquipUICard card = (id == PlayerId.PlayerOne
                    ? GameAccess.EquipPlayerOne?.GetValue(AbstractEquipUI.Current)
                    : GameAccess.EquipPlayerTwo?.GetValue(AbstractEquipUI.Current)) as MapEquipUICard;
                if (card != null && GameAccess.EquipCardFront?.GetValue(card) is MapEquipUICardFront front)
                {
                    GameAccess.EquipCardFrontRefresh?.Invoke(front, null);
                }
            }
        }

        private void OnRemoteShopPurchase(PacketReader reader)
        {
            if (PlayerData.Data == null)
            {
                return;
            }
            PlayerId buyer = (PlayerId)reader.ReadByte();
            ShopItemKind kind = (ShopItemKind)reader.ReadByte();
            int itemId = reader.ReadInt32();
            int cost = reader.ReadInt32();

            IsApplyingRemoteSaveMutation = true;
            try
            {
                ApplySharedUnlockAndCost(PlayerData.Data, kind, itemId, cost);
                RefreshShopVisualsAfterRemotePurchase(buyer);
            }
            finally
            {
                IsApplyingRemoteSaveMutation = false;
            }
        }

        private void OnRemoteCoinCollected(PacketReader reader)
        {
            string coinId = reader.ReadString();
            reader.ReadBool(); // collected
            PlayerId collector = (PlayerId)reader.ReadByte();

            IsApplyingRemoteSaveMutation = true;
            try
            {
                LevelCoin[] coins = FindObjectsOfType<LevelCoin>();
                for (int i = 0; i < coins.Length; i++)
                {
                    if (coins[i].GlobalID == coinId)
                    {
                        GameAccess.LevelCoinCollect?.Invoke(coins[i], new object[] { collector });
                        break;
                    }
                }
            }
            finally
            {
                IsApplyingRemoteSaveMutation = false;
            }
        }

        public static void ApplySharedUnlockAndCost(PlayerData data, ShopItemKind kind, int itemId, int cost)
        {
            if (data == null)
            {
                return;
            }

            switch (kind)
            {
                case ShopItemKind.Weapon:
                    Weapon w = (Weapon)itemId;
                    if (!data.IsUnlocked(PlayerId.PlayerOne, w)) data.Gift(PlayerId.PlayerOne, w);
                    if (!data.IsUnlocked(PlayerId.PlayerTwo, w)) data.Gift(PlayerId.PlayerTwo, w);
                    break;
                case ShopItemKind.Super:
                    Super s = (Super)itemId;
                    if (!data.IsUnlocked(PlayerId.PlayerOne, s)) data.Gift(PlayerId.PlayerOne, s);
                    if (!data.IsUnlocked(PlayerId.PlayerTwo, s)) data.Gift(PlayerId.PlayerTwo, s);
                    break;
                case ShopItemKind.Charm:
                    Charm c = (Charm)itemId;
                    if (!data.IsUnlocked(PlayerId.PlayerOne, c)) data.Gift(PlayerId.PlayerOne, c);
                    if (!data.IsUnlocked(PlayerId.PlayerTwo, c)) data.Gift(PlayerId.PlayerTwo, c);
                    break;
            }

            PlayerData.PlayerInventories invs = GameAccess.PlayerDataInventories?.GetValue(data) as PlayerData.PlayerInventories;
            if (invs != null)
            {
                PlayerData.PlayerInventory p1 = invs.GetPlayer(PlayerId.PlayerOne);
                PlayerData.PlayerInventory p2 = invs.GetPlayer(PlayerId.PlayerTwo);
                int sharedMoney = Mathf.Min(p1.money, p2.money);
                sharedMoney = Mathf.Max(0, sharedMoney - cost);
                p1.money = sharedMoney;
                p2.money = sharedMoney;
            }
        }

        public static void EnsureSharedInventories(PlayerData data)
        {
            if (data == null)
            {
                return;
            }

            PlayerData.PlayerInventories invs = GameAccess.PlayerDataInventories?.GetValue(data) as PlayerData.PlayerInventories;
            if (invs == null)
            {
                return;
            }

            PlayerData.PlayerInventory p1 = invs.GetPlayer(PlayerId.PlayerOne);
            PlayerData.PlayerInventory p2 = invs.GetPlayer(PlayerId.PlayerTwo);

            MergeList<Weapon>(GameAccess.InvWeapons?.GetValue(p1) as List<Weapon>, GameAccess.InvWeapons?.GetValue(p2) as List<Weapon>);
            MergeList<Super>(GameAccess.InvSupers?.GetValue(p1) as List<Super>, GameAccess.InvSupers?.GetValue(p2) as List<Super>);
            MergeList<Charm>(GameAccess.InvCharms?.GetValue(p1) as List<Charm>, GameAccess.InvCharms?.GetValue(p2) as List<Charm>);

            int syncedMoney = Mathf.Max(p1.money, p2.money);
            p1.money = syncedMoney;
            p2.money = syncedMoney;
        }

        private static void MergeList<T>(List<T> a, List<T> b)
        {
            if (a == null || b == null)
            {
                return;
            }
            for (int i = 0; i < a.Count; i++)
            {
                if (!b.Contains(a[i])) b.Add(a[i]);
            }
            for (int i = 0; i < b.Count; i++)
            {
                if (!a.Contains(b[i])) a.Add(b[i]);
            }
        }

        private static void RefreshShopVisualsAfterRemotePurchase(PlayerId buyer)
        {
            if (ShopScene.Current == null)
            {
                return;
            }
            ShopScenePlayer p1 = GameAccess.ShopPlayerOne?.GetValue(ShopScene.Current) as ShopScenePlayer;
            ShopScenePlayer p2 = GameAccess.ShopPlayerTwo?.GetValue(ShopScene.Current) as ShopScenePlayer;
            ShopScenePlayer shopPlayer = buyer == PlayerId.PlayerOne ? p1 : p2;
            if (shopPlayer != null)
            {
                ShopSceneItem currentItem = GameAccess.ShopCurrentItem?.GetValue(shopPlayer, null) as ShopSceneItem;
                if (currentItem != null && currentItem.state == ShopSceneItem.State.Ready)
                {
                    GameAccess.ShopPlayerPurchase?.Invoke(shopPlayer, null);
                }
            }
            if (p1 != null) GameAccess.ShopPlayerUpdateSelection?.Invoke(p1, null);
            if (p2 != null) GameAccess.ShopPlayerUpdateSelection?.Invoke(p2, null);
        }
    }
}
