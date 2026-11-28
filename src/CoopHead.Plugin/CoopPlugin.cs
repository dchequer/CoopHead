using BepInEx;
using CoopHead.Plugin.Save;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using CoopHead.Plugin.UI;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin
{
    [BepInPlugin("com.coophead.mod", "CoopHead", "0.1.0")]
    public sealed class CoopPlugin : BaseUnityPlugin
    {
        private Harmony _harmony;

        private void Awake()
        {
            Logger.LogInfo("CoopHead initializing...");

            GameObject root = new GameObject("CoopHead_Root");
            root.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(root);

            CoopSessionManager session = root.AddComponent<CoopSessionManager>();
            session.Initialize(Logger);

            SaveSyncManager saveSync = root.AddComponent<SaveSyncManager>();
            saveSync.Initialize(session);

            SceneSyncManager sceneSync = root.AddComponent<SceneSyncManager>();
            sceneSync.Initialize(session);

            MapSyncController mapSync = root.AddComponent<MapSyncController>();
            mapSync.Initialize(session);

            PlayerSyncController playerSync = root.AddComponent<PlayerSyncController>();
            playerSync.Initialize(session);

            LevelSyncController levelSync = root.AddComponent<LevelSyncController>();
            levelSync.Initialize(session);

            root.AddComponent<CoopLobbyOverlay>();

            _harmony = new Harmony("com.coophead.mod");
            _harmony.PatchAll(typeof(CoopPlugin).Assembly);

            Logger.LogInfo("CoopHead Harmony patches applied.");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }
    }
}
