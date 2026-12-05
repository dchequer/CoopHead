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

            SceneCoordinator sceneSync = root.AddComponent<SceneCoordinator>();
            sceneSync.Initialize(session);

            MapSyncController mapSync = root.AddComponent<MapSyncController>();
            mapSync.Initialize(session);

            PlayerSyncController playerSync = root.AddComponent<PlayerSyncController>();
            playerSync.Initialize(session);

            LevelSyncController levelSync = root.AddComponent<LevelSyncController>();
            levelSync.Initialize(session);

            root.AddComponent<EntityTracker>().Initialize(session);
            root.AddComponent<EntityReplicator>().Initialize(session);
            ScoreSync.Initialize(session);

            var hudBadge = Config.Bind("UI", "HudBadgeMode", HudBadgeMode.Smart,
                "Corner co-op status pill visibility: Smart (menus/pause/ping spikes/toasts), Always, or Hidden.");
            NativeUiTheme.BindConfig(hudBadge.Value, mode =>
            {
                hudBadge.Value = mode;
                Config.Save();
            });

            root.AddComponent<CoopLobbyOverlay>();
            root.AddComponent<UpdatePrompt>();

            // Developer-only sync debug view: off unless the BepInEx config entry or --coop-debug enables it.
            // It always answers the partner's debug requests, so one developer with it on is enough.
            bool devOverlay = Config.Bind("Debug", "DevOverlay", false,
                "Developer-only co-op sync debug view (toggle in game with F10, Ctrl+F10 writes it to the log). Not meant for players.").Value;
            DevDebugOverlay.Enabled = devOverlay || System.Array.Exists(System.Environment.GetCommandLineArgs(),
                a => string.Equals(a, "--coop-debug", System.StringComparison.OrdinalIgnoreCase));
            root.AddComponent<DevDebugOverlay>().Initialize(session);
            if (DevDebugOverlay.Enabled)
            {
                Logger.LogInfo("Dev debug view enabled (F10).");
            }

            LocalTestHarness.ParseArgs();
            root.AddComponent<LocalTestHarness>();

            _harmony = new Harmony("com.coophead.mod");
            // Patch class by class: Harmony.PatchAll aborts on the first failing patch, which silently
            // disabled every patch class after it. Now a bad patch only disables its own class.
            int failed = 0;
            foreach (System.Type type in AccessTools.GetTypesFromAssembly(typeof(CoopPlugin).Assembly))
            {
                try
                {
                    _harmony.CreateClassProcessor(type).Patch();
                }
                catch (System.Exception ex)
                {
                    failed++;
                    Logger.LogError("CoopHead patch class " + type.FullName + " failed: " + ex.Message);
                }
            }

            Logger.LogInfo(failed == 0
                ? "CoopHead Harmony patches applied."
                : "CoopHead Harmony patches applied with " + failed + " failing class(es); see errors above.");

            // Boss attack pattern sync patches one closed generic type per boss, so it runs after the classes.
            PatternSync.Initialize(session, _harmony);
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }
    }
}
