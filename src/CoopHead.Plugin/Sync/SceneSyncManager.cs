using CoopHead.Core.Net;
using CoopHead.Plugin.Save;
using CoopHead.Plugin.Session;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    public sealed class SceneSyncManager : MonoBehaviour
    {
        private const float BarrierTimeoutSec = 8.0f;

        private CoopSessionManager _session;
        private bool _waitingForPartnerReady;
        private float _barrierStartRealtime;
        private bool _partnerSceneReady;
        private bool _remotelyOpenedPause;
        private bool _returnGuestToTitle;
        private System.Action _pendingExecute;
        private bool _remoteConfirmAny;
        private bool _remoteConfirmAction;
        private float _remoteConfirmAt = -100f;
        private const float RemoteConfirmLifetimeSec = 3f;

        // Level start barrier: each machine freezes a freshly loaded level (Time.timeScale = 0; the game
        // never touches timeScale itself) until both players have loaded it, then the host starts both.
        private const byte LevelSyncReady = 0;
        private const byte LevelSyncGo = 1;
        private const float LevelBarrierTimeoutSec = 30f;
        private bool _levelBarrierActive;
        private string _levelBarrierScene = string.Empty;
        private float _levelBarrierStart;
        private string _partnerLevelReadyScene;
        private string _lastStartedScene;
        private float _nextReadyResend;
        private const float ReadyResendSec = 2f;

        /// <summary>True while this machine waits for the partner to finish loading the level.</summary>
        public static bool IsWaitingForPartner => Instance != null && Instance._levelBarrierActive;

        public static SceneSyncManager Instance { get; private set; }
        public static bool IsApplyingRemoteSceneCommand { get; internal set; }
        public static bool IsApplyingRemotePauseCommand { get; internal set; }
        public static bool AllowLocalOutExecution { get; internal set; }
        public static int CurrentLevelSeed { get; private set; } = 12345;

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
            _session.RegisterHandler(PacketType.SceneTransitionRequest, OnSceneTransitionRequest);
            _session.RegisterHandler(PacketType.SceneTransitionExecute, OnSceneTransitionExecute);
            _session.RegisterHandler(PacketType.SceneLoadedReady, OnSceneLoadedReady);
            _session.RegisterHandler(PacketType.PauseStateChanged, OnPauseStateChanged);
            _session.RegisterHandler(PacketType.EquipStateChanged, OnEquipStateChanged);
            _session.RegisterHandler(PacketType.SharedConfirm, OnSharedConfirm);
            _session.RegisterHandler(PacketType.LevelStartSync, OnLevelStartSync);
            _session.OnSessionEnded += OnSessionEnded;
        }

        private void OnSessionEnded(string reason)
        {
            bool wasWaiting = _waitingForPartnerReady;
            bool wasRemotePause = _remotelyOpenedPause;
            _waitingForPartnerReady = false;
            _partnerSceneReady = false;
            _remotelyOpenedPause = false;
            IsApplyingRemoteSceneCommand = false;
            IsApplyingRemotePauseCommand = false;
            AllowLocalOutExecution = false;

            if (wasWaiting)
            {
                ReleaseSceneOut();
            }

            AbstractEquipUI equipUi = FindEquipUI();
            if (equipUi != null && equipUi.state == AbstractPauseGUI.State.Paused)
            {
                IsApplyingRemotePauseCommand = true;
                try
                {
                    Map.Current?.OnCloseEquipMenu();
                    GameAccess.PauseGuiUnpause?.Invoke(equipUi, null);
                }
                finally
                {
                    IsApplyingRemotePauseCommand = false;
                }
            }
            else if (wasRemotePause && PauseManager.state == PauseManager.State.Paused)
            {
                ApplyRemotePause(false);
            }

            Patches.PlayerManagerPatches.RestoreSinglePlayerInput();

            _pendingExecute = null;
            ClearSharedConfirms();
            _partnerLevelReadyScene = null;
            ReleaseLevelBarrier("session ended");

            // The guest plays inside the host's world: once the host is gone there is nothing left to sync
            // with, and the guest used to be left in a frozen level/map. Send them back to the title screen.
            if (_session.EndedSessionWasGuest && PlayerData.inGame)
            {
                _session.Log?.LogInfo("Host left (" + reason + "); returning guest to the title screen.");
                _returnGuestToTitle = true;
            }
        }

        private void ReturnGuestToTitle()
        {
            _returnGuestToTitle = false;
            try
            {
                if (GameAccess.DialoguerCurrentDialogue?.GetValue(null) != null)
                {
                    Dialoguer.EndDialogue();
                }
            }
            catch (System.Exception ex)
            {
                _session.Log?.LogWarning("Ending dialogue before title failed: " + ex.Message);
            }

            GameAccess.MapInteractiveHasPopupOpened?.SetValue(null, false);
            MapSyncController.Instance?.ResetDialogueTracking();
            if (PauseManager.state == PauseManager.State.Paused)
            {
                PauseManager.Unpause();
            }
            PlayerData.inGame = false;
            PlayerManager.ResetPlayers();
            Patches.PlayerManagerPatches.RestoreSinglePlayerInput();
            SceneLoader.LoadScene(Scenes.scene_title, SceneLoader.Transition.Fade, SceneLoader.Transition.Iris, SceneLoader.Icon.None);
        }

        /// <summary>
        /// Called from Level.Start. Freezes the level until the partner has loaded it too: boss AI, intro and
        /// RNG otherwise start whenever each PC finishes loading, so a slower PC ran seconds behind.
        /// </summary>
        public void BeginLevelStartBarrier()
        {
            if (_session == null || !_session.IsActive || _levelBarrierActive)
            {
                return;
            }
            _levelBarrierActive = true;
            _levelBarrierScene = SceneLoader.SceneName ?? string.Empty;
            _levelBarrierStart = Time.realtimeSinceStartup;
            _nextReadyResend = Time.realtimeSinceStartup + ReadyResendSec;
            Time.timeScale = 0f;
            PlayerData data = PlayerData.Data;
            _session.Log?.LogInfo("Level " + _levelBarrierScene + " loaded; waiting for partner. (tutorialDone="
                + (data != null && data.IsTutorialCompleted) + ", inGame=" + PlayerData.inGame + ")");
            SendLevelStartSync(LevelSyncReady, _levelBarrierScene);
            TryHostStartLevel();
        }

        private void SendLevelStartSync(byte kind, string scene)
        {
            PacketWriter w = new PacketWriter(32);
            w.WriteByte(kind);
            w.WriteString(scene ?? string.Empty);
            _session.Send(PacketType.LevelStartSync, w, SendMode.Reliable);
        }

        private void TryHostStartLevel()
        {
            if (!_session.IsHost || !_levelBarrierActive
                || !string.Equals(_partnerLevelReadyScene, _levelBarrierScene, System.StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            _partnerLevelReadyScene = null;
            _lastStartedScene = _levelBarrierScene;
            SendLevelStartSync(LevelSyncGo, _levelBarrierScene);
            ReleaseLevelBarrier("both players ready");
        }

        private void OnLevelStartSync(PacketReader reader)
        {
            byte kind = reader.ReadByte();
            string scene = reader.ReadString() ?? string.Empty;
            if (kind == LevelSyncReady && _session.IsHost)
            {
                if (!_levelBarrierActive && string.Equals(scene, _lastStartedScene, System.StringComparison.OrdinalIgnoreCase))
                {
                    // We already started this level (e.g. our "go" got lost or we timed out): start the guest too.
                    _session.Log?.LogInfo("Guest is still waiting in " + scene + "; resending start.");
                    SendLevelStartSync(LevelSyncGo, scene);
                    return;
                }
                _partnerLevelReadyScene = scene;
                TryHostStartLevel();
            }
            else if (kind == LevelSyncGo && !_session.IsHost && _levelBarrierActive
                && string.Equals(scene, _levelBarrierScene, System.StringComparison.OrdinalIgnoreCase))
            {
                ReleaseLevelBarrier("host started the level");
            }
        }

        private void ReleaseLevelBarrier(string why)
        {
            if (!_levelBarrierActive)
            {
                return;
            }
            _levelBarrierActive = false;
            Time.timeScale = 1f;
            _session?.Log?.LogInfo("Level start barrier released (" + why + ") after "
                + (Time.realtimeSinceStartup - _levelBarrierStart).ToString("F1") + " s.");
        }

        private void Update()
        {
            if (_levelBarrierActive && Time.realtimeSinceStartup - _levelBarrierStart >= LevelBarrierTimeoutSec)
            {
                _session.Log?.LogWarning("Partner did not finish loading " + _levelBarrierScene + " in "
                    + LevelBarrierTimeoutSec + " s; starting anyway.");
                if (_session.IsHost)
                {
                    _lastStartedScene = _levelBarrierScene;
                }
                ReleaseLevelBarrier("timeout");
            }
            else if (_levelBarrierActive && Time.realtimeSinceStartup >= _nextReadyResend && _session != null && _session.IsActive)
            {
                // Repeat "ready" in case it crossed a reconnect or the host had already moved on.
                _nextReadyResend = Time.realtimeSinceStartup + ReadyResendSec;
                SendLevelStartSync(LevelSyncReady, _levelBarrierScene);
            }

            if (_returnGuestToTitle && !SceneLoader.CurrentlyLoading)
            {
                ReturnGuestToTitle();
                return;
            }

            // A host transition that arrived while this guest was still finishing the previous load would be
            // silently dropped by SceneLoader (it ignores LoadScene while loading). Replay it once loading ends.
            if (_pendingExecute != null && !SceneLoader.CurrentlyLoading && _session != null && _session.IsActive)
            {
                System.Action run = _pendingExecute;
                _pendingExecute = null;
                run();
            }

            if (_waitingForPartnerReady)
            {
                bool timedOut = Time.realtimeSinceStartup - _barrierStartRealtime >= BarrierTimeoutSec;
                if (_partnerSceneReady || timedOut)
                {
                    if (timedOut)
                    {
                        _session.Log?.LogWarning("SceneLoadedReady barrier timed out; opening iris.");
                    }
                    ReleaseSceneOut();
                }
            }
        }

        public void RequestSceneTransition(
            SceneTransitionKind kind,
            string sceneName,
            int enumValue,
            SceneLoader.Transition transStart,
            SceneLoader.Transition transEnd,
            SceneLoader.Icon icon,
            SceneLoader.Context context)
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }

            bool isGauntlet = context is GauntletContext;
            bool gauntletComplete = isGauntlet && ((GauntletContext)context).complete;
            byte levelMode = (byte)Level.CurrentMode;

            if (_session.IsHost)
            {
                // When Host starts from Slot Select, ensure Guest receives the chosen Save Slot BEFORE scene load executes.
                // Note: SlotSelectScreen.EnterGame() sets PlayerData.inGame = true AFTER SceneLoader.LoadScene(), so pass forceInGame: true.
                if (SceneLoader.SceneName == "scene_slot_select" || SceneLoader.SceneName == "scene_title")
                {
                    SaveSyncManager.Instance?.SendFullSaveToGuest(includeSceneLoad: false, forceInGame: true);
                }

                int seed = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
                BroadcastAndExecute(kind, sceneName, enumValue, transStart, transEnd, icon, isGauntlet, gauntletComplete, levelMode, seed);
            }
            else if (IsMenuScene(SceneLoader.SceneName))
            {
                // Only the host starts the game or picks the save; a guest doing it loaded the host into a
                // half-initialised game. The guest follows the host's transitions instead.
                _session.Log?.LogInfo("Guest tried to leave " + SceneLoader.SceneName + "; only the host can start the game.");
            }
            else
            {
                PacketWriter w = new PacketWriter(96);
                w.WriteByte((byte)kind);
                w.WriteString(sceneName ?? string.Empty);
                w.WriteInt32(enumValue);
                w.WriteInt32((int)transStart);
                w.WriteInt32((int)transEnd);
                w.WriteInt32((int)icon);
                w.WriteBool(isGauntlet);
                w.WriteBool(gauntletComplete);
                w.WriteByte(levelMode);
                _session.Send(PacketType.SceneTransitionRequest, w, SendMode.Reliable);
            }
        }

        public void ExecuteRemoteSceneName(string sceneName, int seed)
        {
            CurrentLevelSeed = seed;
            UnityEngine.Random.InitState(seed);
            _partnerSceneReady = false;
            _waitingForPartnerReady = false;

            IsApplyingRemoteSceneCommand = true;
            try
            {
                SceneLoader.LoadScene(
                    sceneName,
                    SceneLoader.Transition.Iris,
                    SceneLoader.Transition.Iris,
                    SceneLoader.Icon.Hourglass,
                    null);
            }
            finally
            {
                IsApplyingRemoteSceneCommand = false;
            }
        }

        public bool HandleLocalOutAttempt()
        {
            if (_session == null || !_session.IsActive || AllowLocalOutExecution)
            {
                return true;
            }

            SendSceneLoadedReady();
            if (_partnerSceneReady)
            {
                _partnerSceneReady = false;
                return true;
            }

            _waitingForPartnerReady = true;
            _barrierStartRealtime = Time.realtimeSinceStartup;
            return false;
        }

        public void BroadcastPauseState(bool paused)
        {
            if (!paused)
            {
                _remotelyOpenedPause = false;
            }
            if (_session == null || !_session.IsActive || IsApplyingRemotePauseCommand)
            {
                return;
            }
            PacketWriter w = new PacketWriter(4);
            w.WriteBool(paused);
            _session.Send(PacketType.PauseStateChanged, w, SendMode.Reliable);
        }

        public void BroadcastEquipState(bool open)
        {
            if (_session == null || !_session.IsActive || IsApplyingRemotePauseCommand)
            {
                return;
            }
            PacketWriter w = new PacketWriter(4);
            w.WriteBool(open);
            _session.Send(PacketType.EquipStateChanged, w, SendMode.Reliable);
        }

        private void SendSceneLoadedReady()
        {
            PacketWriter w = new PacketWriter(16);
            w.WriteString(SceneLoader.SceneName ?? string.Empty);
            _session.Send(PacketType.SceneLoadedReady, w, SendMode.Reliable);
        }

        private void ReleaseSceneOut()
        {
            _waitingForPartnerReady = false;
            _partnerSceneReady = false;
            if (SceneLoader.Exists && SceneLoader.instance != null)
            {
                AllowLocalOutExecution = true;
                try
                {
                    GameAccess.SceneLoaderOut?.Invoke(SceneLoader.instance, null);
                }
                finally
                {
                    AllowLocalOutExecution = false;
                }
            }
        }

        private void BroadcastAndExecute(
            SceneTransitionKind kind,
            string sceneName,
            int enumValue,
            SceneLoader.Transition transStart,
            SceneLoader.Transition transEnd,
            SceneLoader.Icon icon,
            bool isGauntlet,
            bool gauntletComplete,
            byte levelMode,
            int seed)
        {
            PacketWriter w = new PacketWriter(96);
            w.WriteByte((byte)kind);
            w.WriteString(sceneName ?? string.Empty);
            w.WriteInt32(enumValue);
            w.WriteInt32((int)transStart);
            w.WriteInt32((int)transEnd);
            w.WriteInt32((int)icon);
            w.WriteBool(isGauntlet);
            w.WriteBool(gauntletComplete);
            w.WriteByte(levelMode);
            w.WriteInt32(seed);
            _session.Send(PacketType.SceneTransitionExecute, w, SendMode.Reliable);

            SceneLoader.Context ctx = isGauntlet ? new GauntletContext(gauntletComplete) : null;
            ExecuteTransitionLocally(kind, sceneName, enumValue, transStart, transEnd, icon, ctx, (Level.Mode)levelMode, seed);
        }

        private void OnSceneTransitionRequest(PacketReader reader)
        {
            if (!_session.IsHost)
            {
                return;
            }

            SceneTransitionKind kind = (SceneTransitionKind)reader.ReadByte();
            string sceneName = reader.ReadString();
            int enumValue = reader.ReadInt32();
            SceneLoader.Transition transStart = (SceneLoader.Transition)reader.ReadInt32();
            SceneLoader.Transition transEnd = (SceneLoader.Transition)reader.ReadInt32();
            SceneLoader.Icon icon = (SceneLoader.Icon)reader.ReadInt32();
            bool isGauntlet = reader.ReadBool();
            bool gauntletComplete = reader.ReadBool();
            byte levelMode = reader.ReadByte();

            if (SceneLoader.CurrentlyLoading || IsMenuScene(SceneLoader.SceneName))
            {
                // Ignore guest requests from the title/save menus (older guests may still send them).
                return;
            }

            int seed = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
            BroadcastAndExecute(kind, sceneName, enumValue, transStart, transEnd, icon, isGauntlet, gauntletComplete, levelMode, seed);
        }

        private void OnSceneTransitionExecute(PacketReader reader)
        {
            if (_session.IsHost)
            {
                return;
            }

            SceneTransitionKind kind = (SceneTransitionKind)reader.ReadByte();
            string sceneName = reader.ReadString();
            int enumValue = reader.ReadInt32();
            SceneLoader.Transition transStart = (SceneLoader.Transition)reader.ReadInt32();
            SceneLoader.Transition transEnd = (SceneLoader.Transition)reader.ReadInt32();
            SceneLoader.Icon icon = (SceneLoader.Icon)reader.ReadInt32();
            bool isGauntlet = reader.ReadBool();
            bool gauntletComplete = reader.ReadBool();
            byte levelMode = reader.ReadByte();
            int seed = reader.ReadInt32();

            SceneLoader.Context ctx = isGauntlet ? new GauntletContext(gauntletComplete) : null;
            System.Action run = () => ExecuteTransitionLocally(kind, sceneName, enumValue, transStart, transEnd, icon, ctx, (Level.Mode)levelMode, seed);
            if (SceneLoader.CurrentlyLoading)
            {
                _session.Log?.LogInfo("Host transition " + kind + " " + sceneName + " queued until the current load finishes.");
                _pendingExecute = run;
                if (_waitingForPartnerReady)
                {
                    // We are parked at the iris barrier; the host has already moved on, so open it now.
                    ReleaseSceneOut();
                }
                return;
            }
            run();
        }

        /// <summary>Title and save-slot menus, where only the host may start the game.</summary>
        public static bool IsMenuScene(string sceneName)
        {
            return string.Equals(sceneName, "scene_title", System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(sceneName, "scene_slot_select", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The guest is connected and sitting in the menus waiting for the host to start.</summary>
        public static bool IsGuestWaitingInMenus
        {
            get
            {
                CoopSessionManager session = CoopSessionManager.Instance;
                return session != null && session.IsActive && !session.IsHost && IsMenuScene(SceneLoader.SceneName);
            }
        }

        /// <summary>Win screen: a press by either player counts for both (see AnyPlayerInputPatches).</summary>
        public static bool IsSharedConfirmScene()
        {
            return string.Equals(SceneLoader.SceneName, "scene_win", System.StringComparison.OrdinalIgnoreCase);
        }

        public enum SharedInputMode
        {
            /// <summary>Normal input.</summary>
            None,
            /// <summary>Win screen and map popups: either player's press counts on both screens.</summary>
            Both
        }

        /// <summary>True while a map notification (coins, new super, tooltip...) waits for a button.</summary>
        public static bool IsMapNotificationShowing =>
            Map.Current != null && MapEventNotification.Current != null && MapEventNotification.Current.showing;

        /// <summary>
        /// Win screen and map popups are closed by whichever player presses first, on both screens.
        /// (A host-only version left the guest stuck when the host had already closed its own popup.)
        /// Dialogue lines are synced separately through DialogueAction, so speech bubbles stay normal.
        /// </summary>
        public static SharedInputMode CurrentSharedInputMode()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null || !session.IsActive)
            {
                return SharedInputMode.None;
            }
            return IsSharedConfirmScene() || IsMapNotificationShowing ? SharedInputMode.Both : SharedInputMode.None;
        }

        private int _lastConfirmFrame = -1;

        public void SendSharedConfirm(SharedConfirmKind kind)
        {
            // Several reads of the same press in one frame (a popup checks it per flag) send it once.
            if (_session == null || !_session.IsActive || _lastConfirmFrame == Time.frameCount)
            {
                return;
            }
            _lastConfirmFrame = Time.frameCount;
            PacketWriter w = new PacketWriter(4);
            w.WriteByte((byte)kind);
            w.WriteString(SceneLoader.SceneName ?? string.Empty);
            _session.Send(PacketType.SharedConfirm, w, SendMode.Reliable);
        }

        public bool ConsumeRemoteConfirm(SharedConfirmKind kind)
        {
            // A press that arrives while nothing here is waiting for it must not close a later popup.
            if (Time.realtimeSinceStartup - _remoteConfirmAt > RemoteConfirmLifetimeSec)
            {
                _remoteConfirmAny = false;
                _remoteConfirmAction = false;
                return false;
            }
            if (kind == SharedConfirmKind.Action && _remoteConfirmAction)
            {
                _remoteConfirmAction = false;
                _remoteConfirmAny = false;
                return true;
            }
            if (kind == SharedConfirmKind.AnyButton && _remoteConfirmAny)
            {
                _remoteConfirmAny = false;
                return true;
            }
            return false;
        }

        private void ClearSharedConfirms()
        {
            _remoteConfirmAny = false;
            _remoteConfirmAction = false;
        }

        private void OnSharedConfirm(PacketReader reader)
        {
            SharedConfirmKind kind = (SharedConfirmKind)reader.ReadByte();
            string scene = reader.ReadString() ?? string.Empty;
            if (!SceneLoader.CurrentlyLoading && !string.Equals(scene, SceneLoader.SceneName, System.StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            _remoteConfirmAt = Time.realtimeSinceStartup;
            if (kind == SharedConfirmKind.Action)
            {
                _remoteConfirmAction = true;
            }
            else
            {
                _remoteConfirmAny = true;
            }
        }

        private void ExecuteTransitionLocally(
            SceneTransitionKind kind,
            string sceneName,
            int enumValue,
            SceneLoader.Transition transStart,
            SceneLoader.Transition transEnd,
            SceneLoader.Icon icon,
            SceneLoader.Context context,
            Level.Mode levelMode,
            int seed)
        {
            CurrentLevelSeed = seed;
            UnityEngine.Random.InitState(seed);
            _partnerSceneReady = false;
            _waitingForPartnerReady = false;
            _remotelyOpenedPause = false;
            _pendingExecute = null;
            ClearSharedConfirms();
            // A "ready" from the previous load must not start the next one (e.g. retrying the same boss).
            _partnerLevelReadyScene = null;
            _lastStartedScene = null;
            ReleaseLevelBarrier("new transition");

            if (PauseManager.state == PauseManager.State.Paused)
            {
                PauseManager.Unpause();
            }

            if (kind == SceneTransitionKind.SceneName && string.Equals(sceneName, "scene_title", System.StringComparison.OrdinalIgnoreCase))
            {
                Dialoguer.EndDialogue();
                GameAccess.MapInteractiveHasPopupOpened?.SetValue(null, false);
                MapSyncController.Instance?.ResetDialogueTracking();
                PlayerData.inGame = false;
                PlayerManager.ResetPlayers();
                Patches.PlayerManagerPatches.RestoreSinglePlayerInput();
            }
            else if (kind != SceneTransitionKind.SceneName || (!string.Equals(sceneName, "scene_slot_select", System.StringComparison.OrdinalIgnoreCase) && !string.Equals(sceneName, "scene_start", System.StringComparison.OrdinalIgnoreCase)))
            {
                PlayerData.inGame = true;
            }

            Level.SetCurrentMode(levelMode);

            IsApplyingRemoteSceneCommand = true;
            try
            {
                switch (kind)
                {
                    case SceneTransitionKind.SceneName:
                        SceneLoader.LoadScene(sceneName, transStart, transEnd, icon, context);
                        break;
                    case SceneTransitionKind.Level:
                        SceneLoader.LoadLevel((Levels)enumValue, transStart, icon, context);
                        break;
                    case SceneTransitionKind.DicePalaceLevel:
                        SceneLoader.LoadDicePalaceLevel((DicePalaceLevels)enumValue);
                        break;
                    case SceneTransitionKind.ReloadLevel:
                        SceneLoader.ReloadLevel();
                        break;
                    case SceneTransitionKind.LoadLastMap:
                        SceneLoader.LoadLastMap();
                        break;
                }
            }
            finally
            {
                IsApplyingRemoteSceneCommand = false;
            }
        }

        private void OnSceneLoadedReady(PacketReader reader)
        {
            reader.ReadString();
            _partnerSceneReady = true;
        }

        private void OnPauseStateChanged(PacketReader reader)
        {
            bool paused = reader.ReadBool();
            ApplyRemotePause(paused);
        }

        private void ApplyRemotePause(bool paused)
        {
            IsApplyingRemotePauseCommand = true;
            try
            {
                if (paused)
                {
                    if (PauseManager.state != PauseManager.State.Paused)
                    {
                        bool toggled = TryTogglePauseGui(AbstractPauseGUI.State.Unpaused, GameAccess.PauseGuiPause);
                        if (!toggled)
                        {
                            PauseManager.Pause();
                        }
                        _remotelyOpenedPause = true;
                    }
                }
                else
                {
                    _remotelyOpenedPause = false;
                    if (PauseManager.state == PauseManager.State.Paused)
                    {
                        bool toggled = TryTogglePauseGui(AbstractPauseGUI.State.Paused, GameAccess.PauseGuiUnpause);
                        if (!toggled)
                        {
                            PauseManager.Unpause();
                        }
                    }
                }
            }
            finally
            {
                IsApplyingRemotePauseCommand = false;
            }
        }

        private static bool TryTogglePauseGui(AbstractPauseGUI.State requiredState, System.Reflection.MethodInfo method)
        {
            AbstractPauseGUI[] guis = FindObjectsOfType<AbstractPauseGUI>();
            for (int i = 0; i < guis.Length; i++)
            {
                if (guis[i] != null && !(guis[i] is AbstractEquipUI) && guis[i].state == requiredState)
                {
                    method?.Invoke(guis[i], null);
                    return true;
                }
            }
            return false;
        }

        private void OnEquipStateChanged(PacketReader reader)
        {
            bool open = reader.ReadBool();
            AbstractEquipUI equipUi = FindEquipUI();
            if (equipUi == null)
            {
                return;
            }

            IsApplyingRemotePauseCommand = true;
            try
            {
                if (open)
                {
                    if (equipUi.state == AbstractPauseGUI.State.Unpaused && PauseManager.state == PauseManager.State.Unpaused)
                    {
                        GameAccess.PauseGuiPause?.Invoke(equipUi, null);
                    }
                }
                else
                {
                    if (equipUi.state == AbstractPauseGUI.State.Paused)
                    {
                        Map.Current?.OnCloseEquipMenu();
                        GameAccess.PauseGuiUnpause?.Invoke(equipUi, null);
                    }
                }
            }
            finally
            {
                IsApplyingRemotePauseCommand = false;
            }
        }

        private static AbstractEquipUI FindEquipUI()
        {
            if (AbstractEquipUI.Current != null)
            {
                return AbstractEquipUI.Current;
            }
            if (MapUI.Current != null && GameAccess.MapUIEquipUI?.GetValue(MapUI.Current) is AbstractEquipUI mapEquip && mapEquip != null)
            {
                return mapEquip;
            }
            return FindObjectOfType<AbstractEquipUI>();
        }
    }
}
