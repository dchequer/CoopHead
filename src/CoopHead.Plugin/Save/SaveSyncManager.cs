using CoopHead.Core.Sync;
using System;
using System.Collections;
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
            _session.RegisterHandler(PacketType.ShopSelection, OnRemoteShopSelection);
            _session.RegisterHandler(PacketType.WorldTriggerRequest, OnWorldTriggerRequest);

            _session.OnHandshakeCompleted += HandleHandshakeCompleted;
            _session.OnSessionEnded += HandleSessionEnded;
        }

        private void HandleHandshakeCompleted()
        {
            // Guests only join while the host is in the menus (D10), so there is no in-game state to push here.
            // The save goes out when the host enters the game (SceneCoordinator) and after every host save.
            _savePending = false;
        }

        private void HandleSessionEnded(string reason)
        {
            GuestMirrorData = null;
            _savePending = false;
            _chunkAssembler.Reset(-1, -1);
        }

        // ---- Coalesced save sync (docs/SYNC_CONTRACT.md 4.3) ----
        // PlayerData.Save() runs several times in a row around transitions; v0.1 sent a full snapshot for each
        // (5-6 back to back in the logs). Saves now mark the snapshot dirty and one goes out at the end of
        // the frame, or earlier when a transition flushes it so the guest has it before the new scene.
        private bool _savePending;

        /// <summary>Host: send the save at the end of this frame (repeated calls in one frame send once).</summary>
        public void QueueSaveForGuest()
        {
            if (_session != null && _session.IsActive && _session.IsHost)
            {
                _savePending = true;
            }
        }

        /// <summary>Host: send a queued save now (before a SceneTransitionExecute, so it arrives first).</summary>
        public void FlushPendingSave()
        {
            if (_savePending)
            {
                _savePending = false;
                SendFullSaveToGuest();
            }
        }

        private void LateUpdate()
        {
            FlushPendingSave();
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

        /// <summary>Host: send the whole save now. Prefer QueueSaveForGuest for saves made during play.</summary>
        public void SendFullSaveToGuest(bool forceInGame = false)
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
            done.WriteInt32((int)active.CurrentMap);
            _session.Send(PacketType.SaveSnapshotComplete, done, SendMode.Reliable);
            _session.Log?.LogInfo("Sent full save snapshot to Guest (inGame=" + inGameFlag + ")");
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

        public void SendShopSelection(PlayerId player, ShopSelectionAction action, int index)
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }
            PacketWriter w = new PacketWriter(12);
            w.WriteByte((byte)player);
            w.WriteByte((byte)action);
            w.WriteInt32(index);
            _session.Send(PacketType.ShopSelection, w, SendMode.Reliable);
        }

        // ---- World triggers (WorldTriggerRequest, packet 16; replaces PlayerActionEvent 203) ----
        // Triggers that change the save (bank coins, mark progress, save, leave) only run on the host, whose
        // save is the real one; the guest asks for them and receives the save and the transition afterwards.

        /// <summary>Guest → host: please run this world trigger.</summary>
        public void SendWorldTrigger(WorldTriggerKind kind)
        {
            if (_session == null || !_session.IsActive || _session.IsHost)
            {
                return;
            }
            PacketWriter w = new PacketWriter(4);
            w.WriteByte((byte)kind);
            _session.Send(PacketType.WorldTriggerRequest, w, SendMode.Reliable);
        }

        private void OnWorldTriggerRequest(PacketReader reader)
        {
            WorldTriggerKind kind = (WorldTriggerKind)reader.ReadByte();
            if (!_session.IsHost)
            {
                return;
            }
            switch (kind)
            {
                case WorldTriggerKind.TutorialExitDoor:
                    _session.Log?.LogInfo("Guest opened the tutorial exit door; running it on the host.");
                    CoopHead.Plugin.Patches.LevelDoorSyncPatches.ActivateOnHost();
                    break;
                default:
                    _session.Log?.LogWarning("Unknown world trigger " + kind + " from guest.");
                    break;
            }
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
            reader.ReadInt32(); // hostMap

            // Mirror only. Scenes are loaded exclusively by SceneCoordinator (SceneTransitionExecute); v0.1 also
            // loaded the host's scene from here with a locally rolled seed (join-in-progress, removed by D10).
            PlayerData.CurrentSaveFileIndex = hostSlot;
            PlayerManager.player1IsMugman = hostP1IsMugman;
            PlayerData.inGame = hostInGame;
            PlayerManager.Multiplayer = true;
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

        /// <summary>
        /// The partner bought something with their own money. Apply it to the partner's inventory in our copy
        /// of the save and replay the purchase animation on the matching item of the partner's shop counter.
        /// </summary>
        private void OnRemoteShopPurchase(PacketReader reader)
        {
            if (PlayerData.Data == null)
            {
                return;
            }
            PlayerId buyer = (PlayerId)reader.ReadByte();
            ShopItemKind kind = (ShopItemKind)reader.ReadByte();
            int itemId = reader.ReadInt32();
            reader.ReadInt32(); // cost (PlayerData.Buy derives it from the item)

            SyncScope.Handle saveScope = SyncScope.Enter(SyncDomain.SaveMutation);
            try
            {
                ShopScenePlayer shopPlayer = GetShopPlayer(buyer);
                ShopSceneItem item = FindShopItem(shopPlayer, kind, itemId, out int itemIndex);
                bool itemReady = item != null && item.state == ShopSceneItem.State.Ready;

                if (!BuyForPlayer(PlayerData.Data, buyer, kind, itemId))
                {
                    _session.Log?.LogWarning($"Remote purchase {kind} {itemId} for {buyer} did not apply (already owned or not enough coins).");
                }

                if (shopPlayer != null && item != null)
                {
                    GameAccess.ShopPlayerIndex?.SetValue(shopPlayer, itemIndex);
                    if (itemReady && GameAccess.ShopItemPurchaseRoutine?.Invoke(item, null) is IEnumerator routine)
                    {
                        item.StartCoroutine(routine);
                    }
                    // Plays the purchase sound / coin animation and lets the shop add the next item.
                    GameAccess.ShopPlayerPurchase?.Invoke(shopPlayer, null);
                }
            }
            finally
            {
                saveScope.Dispose();
            }
        }

        /// <summary>The partner moved their shop cursor or failed to afford an item.</summary>
        private void OnRemoteShopSelection(PacketReader reader)
        {
            PlayerId player = (PlayerId)reader.ReadByte();
            ShopSelectionAction action = (ShopSelectionAction)reader.ReadByte();
            int index = reader.ReadInt32();

            ShopScenePlayer shopPlayer = GetShopPlayer(player);
            if (shopPlayer == null || player == _session.LocalPlayerId)
            {
                return;
            }

            SyncScope.Handle saveScope = SyncScope.Enter(SyncDomain.SaveMutation);
            try
            {
                if (action == ShopSelectionAction.Select)
                {
                    object current = GameAccess.ShopPlayerIndex?.GetValue(shopPlayer);
                    if (current is int currentIndex && currentIndex != index)
                    {
                        AudioManager.Play("shop_selection_change");
                    }
                    GameAccess.ShopPlayerIndex?.SetValue(shopPlayer, index);
                    GameAccess.ShopPlayerUpdateSelection?.Invoke(shopPlayer, null);
                }
                else if (action == ShopSelectionAction.CantPurchase)
                {
                    GameAccess.ShopPlayerIndex?.SetValue(shopPlayer, index);
                    GameAccess.ShopPlayerCantPurchase?.Invoke(shopPlayer, null);
                }
                else if (action == ShopSelectionAction.Exit)
                {
                    // v0.1 sent this as PlayerActionEvent sub-code 200. The Exit postfix must not echo it back.
                    using (SyncScope.Enter(SyncDomain.PlayerAction))
                    {
                        GameAccess.ShopPlayerExit?.Invoke(shopPlayer, null);
                    }
                }
            }
            finally
            {
                saveScope.Dispose();
            }
        }

        private void OnRemoteCoinCollected(PacketReader reader)
        {
            string coinId = reader.ReadString();
            reader.ReadBool(); // collected
            PlayerId collector = (PlayerId)reader.ReadByte();

            SyncScope.Handle saveScope = SyncScope.Enter(SyncDomain.SaveMutation);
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
                saveScope.Dispose();
            }
        }

        private static ShopScenePlayer GetShopPlayer(PlayerId player)
        {
            if (ShopScene.Current == null)
            {
                return null;
            }
            return (player == PlayerId.PlayerOne
                ? GameAccess.ShopPlayerOne?.GetValue(ShopScene.Current)
                : GameAccess.ShopPlayerTwo?.GetValue(ShopScene.Current)) as ShopScenePlayer;
        }

        private static ShopSceneItem FindShopItem(ShopScenePlayer shopPlayer, ShopItemKind kind, int itemId, out int index)
        {
            index = -1;
            if (shopPlayer == null || !(GameAccess.ShopPlayerItems?.GetValue(shopPlayer) is List<ShopSceneItem> items))
            {
                return null;
            }
            for (int i = 0; i < items.Count; i++)
            {
                ShopSceneItem item = items[i];
                bool match = kind == ShopItemKind.Weapon ? item.itemType == ItemType.Weapon && (int)item.weapon == itemId
                    : kind == ShopItemKind.Super ? item.itemType == ItemType.Super && (int)item.super == itemId
                    : item.itemType == ItemType.Charm && (int)item.charm == itemId;
                if (match)
                {
                    index = i;
                    return item;
                }
            }
            return null;
        }

        /// <summary>Vanilla per-player purchase: charges and unlocks only <paramref name="buyer"/>.</summary>
        private static bool BuyForPlayer(PlayerData data, PlayerId buyer, ShopItemKind kind, int itemId)
        {
            switch (kind)
            {
                case ShopItemKind.Weapon: return data.Buy(buyer, (Weapon)itemId);
                case ShopItemKind.Super: return data.Buy(buyer, (Super)itemId);
                case ShopItemKind.Charm: return data.Buy(buyer, (Charm)itemId);
                default: return false;
            }
        }
    }
}
