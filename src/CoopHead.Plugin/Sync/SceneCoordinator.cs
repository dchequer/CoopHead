using CoopHead.Core.Sync;
using CoopHead.Core.Net;
using CoopHead.Plugin.Save;
using CoopHead.Plugin.Session;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    /// <summary>
    /// Scene and session lifecycle owner (docs/SYNC_CONTRACT.md section 4). The host starts every transition
    /// with a new transitionId (CoopSessionManager.Fence) and broadcasts SceneTransitionExecute; the guest only
    /// requests transitions in game. After a level loads, one barrier holds it (Time.timeScale = 0) until both
    /// peers sent SceneReady (packet 22), then the host sends SceneGo (packet 29) and both re-seed Random.
    /// </summary>
    public sealed class SceneCoordinator : MonoBehaviour
    {
        private CoopSessionManager _session;
        private bool _remotelyOpenedPause;
        private bool _returnGuestToTitle;
        private System.Action _pendingExecute;
        private bool _remoteConfirmAny;
        private bool _remoteConfirmAction;
        private float _remoteConfirmAt = -100f;
        private const float RemoteConfirmLifetimeSec = 3f;

        // The single scene barrier: each machine freezes a freshly loaded level (Time.timeScale = 0; the game
        // never touches timeScale itself) until both players have loaded it, then the host starts both.
        // SceneReady/SceneGo are fenced by transitionId in the router, so a "ready" from a previous attempt of
        // the same level can't start this one.
        private const float LevelBarrierTimeoutSec = 30f;
        private const float ReadyResendSec = 2f;
        private bool _levelBarrierActive;
        private string _levelBarrierScene = string.Empty;
        private float _levelBarrierStart;
        private float _nextReadyResend;
        private bool _partnerReadyThisTransition; // host: guest sent SceneReady for the current transition
        private bool _startedThisTransition;      // host: SceneGo already sent for the current transition

        /// <summary>True while this machine waits for the partner to finish loading the level.</summary>
        public static bool IsWaitingForPartner => Instance != null && Instance._levelBarrierActive;

        public static SceneCoordinator Instance { get; private set; }
        public static int CurrentLevelSeed { get; private set; } = 12345;

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
            _session.RegisterHandler(PacketType.SceneTransitionRequest, OnSceneTransitionRequest);
            _session.RegisterHandler(PacketType.SceneTransitionExecute, OnSceneTransitionExecute);
            _session.RegisterHandler(PacketType.SceneLoadedReady, OnSceneReady);
            _session.RegisterHandler(PacketType.PauseStateChanged, OnPauseStateChanged);
            _session.RegisterHandler(PacketType.EquipStateChanged, OnEquipStateChanged);
            _session.RegisterHandler(PacketType.SharedConfirm, OnSharedConfirm);
            _session.RegisterHandler(PacketType.LevelStartSync, OnSceneGo);
            _session.OnSessionEnded += OnSessionEnded;
        }

        /// <summary>
        /// The single teardown path (docs/SYNC_CONTRACT.md 4.4) for a disconnect: unfreeze the level, close
        /// shared menus, restore single-player input, forget pending transitions, and send a guest that was
        /// playing back to the title screen.
        /// </summary>
        private void OnSessionEnded(string reason)
        {
            bool wasRemotePause = _remotelyOpenedPause;
            _remotelyOpenedPause = false;
            _pendingRemotePause = -1;
            // Scopes left open by an interrupted coroutine must not swallow the next session's broadcasts.
            SyncScope.ResetAll();

            AbstractEquipUI equipUi = FindEquipUI();
            if (equipUi != null && equipUi.state == AbstractPauseGUI.State.Paused)
            {
                SyncScope.Handle pauseScope = SyncScope.Enter(SyncDomain.Pause);
                try
                {
                    Map.Current?.OnCloseEquipMenu();
                    GameAccess.PauseGuiUnpause?.Invoke(equipUi, null);
                }
                finally
                {
                    pauseScope.Dispose();
                }
            }
            else if (wasRemotePause && PauseManager.state == PauseManager.State.Paused)
            {
                ApplyRemotePause(false);
            }

            Patches.PlayerManagerPatches.RestoreSinglePlayerInput();

            _pendingExecute = null;
            ClearSharedConfirms();
            _partnerReadyThisTransition = false;
            _startedThisTransition = false;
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
            _session.Log?.LogInfo("Level " + _levelBarrierScene + " loaded (transition " + _session.Fence.Current
                + "); waiting for partner. (tutorialDone=" + (data != null && data.IsTutorialCompleted) + ", inGame=" + PlayerData.inGame + ")");
            SendSceneBarrier(PacketType.SceneLoadedReady);
            TryHostStartLevel();
        }

        /// <summary>SceneReady (22) or SceneGo (29); the router stamps and checks the transitionId.</summary>
        private void SendSceneBarrier(PacketType type)
        {
            PacketWriter w = new PacketWriter(32);
            w.WriteString(SceneLoader.SceneName ?? string.Empty);
            _session.Send(type, w, SendMode.Reliable);
        }

        private void TryHostStartLevel()
        {
            if (!_session.IsHost || !_levelBarrierActive || !_partnerReadyThisTransition)
            {
                return;
            }
            _startedThisTransition = true;
            SendSceneBarrier(PacketType.LevelStartSync);
            ReleaseLevelBarrier("both players ready", started: true);
        }

        /// <summary>SceneReady from the partner (already fenced to the current transition by the router).</summary>
        private void OnSceneReady(PacketReader reader)
        {
            string scene = reader.ReadString() ?? string.Empty;
            if (!_session.IsHost)
            {
                return;
            }
            if (_startedThisTransition)
            {
                // We already started this level (our "go" got lost, or we timed out): start the guest too.
                _session.Log?.LogInfo("Guest is still waiting in " + scene + "; resending start.");
                SendSceneBarrier(PacketType.LevelStartSync);
                return;
            }
            _partnerReadyThisTransition = true;
            TryHostStartLevel();
        }

        /// <summary>SceneGo from the host.</summary>
        private void OnSceneGo(PacketReader reader)
        {
            reader.ReadString();
            if (!_session.IsHost && _levelBarrierActive)
            {
                ReleaseLevelBarrier("host started the level", started: true);
            }
        }

        private void ReleaseLevelBarrier(string why, bool started = false)
        {
            if (!_levelBarrierActive)
            {
                return;
            }
            _levelBarrierActive = false;
            Time.timeScale = 1f;
            if (started)
            {
                // Both PCs leave the barrier with the same Random state (docs/SYNC_CONTRACT.md 4.2).
                UnityEngine.Random.InitState(CurrentLevelSeed ^ 0x5EED);
            }
            _session?.Log?.LogInfo("Level start barrier released (" + why + ") after "
                + (Time.realtimeSinceStartup - _levelBarrierStart).ToString("F1") + " s.");
        }

        private void Update()
        {
            if (_session != null && _session.IsActive)
            {
                RetryRemotePause();
            }

            if (_levelBarrierActive && Time.realtimeSinceStartup - _levelBarrierStart >= LevelBarrierTimeoutSec)
            {
                _session.Log?.LogWarning("Partner did not finish loading " + _levelBarrierScene + " in "
                    + LevelBarrierTimeoutSec + " s; starting anyway.");
                if (_session.IsHost)
                {
                    _startedThisTransition = true;
                }
                ReleaseLevelBarrier("timeout");
            }
            else if (_levelBarrierActive && !_session.IsHost && Time.realtimeSinceStartup >= _nextReadyResend && _session.IsActive)
            {
                // Repeat "ready" in case the host timed out and already started; it answers with SceneGo.
                _nextReadyResend = Time.realtimeSinceStartup + ReadyResendSec;
                SendSceneBarrier(PacketType.SceneLoadedReady);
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

            if (SceneLoader.CurrentlyLoading)
            {
                // The game ignores LoadScene while a load is running, but this prefix runs before that check.
                // Broadcasting it anyway made the host send a second transition for the same scene (both
                // players confirmed the level card, or the shop exit ran on both PCs), and the guest loaded twice.
                _session.Log?.LogInfo("Ignored " + kind + " " + sceneName + " request: a scene is already loading.");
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
                    SaveSyncManager.Instance?.SendFullSaveToGuest(forceInGame: true);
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

        public void BroadcastPauseState(bool paused)
        {
            _pendingRemotePause = -1; // the local player decided last
            if (!paused)
            {
                _remotelyOpenedPause = false;
            }
            if (_session == null || !_session.IsActive || SyncScope.IsActive(SyncDomain.Pause))
            {
                return;
            }
            PacketWriter w = new PacketWriter(4);
            w.WriteBool(paused);
            _session.Send(PacketType.PauseStateChanged, w, SendMode.Reliable);
        }

        public void BroadcastEquipState(bool open)
        {
            if (_session == null || !_session.IsActive || SyncScope.IsActive(SyncDomain.Pause))
            {
                return;
            }
            PacketWriter w = new PacketWriter(4);
            w.WriteBool(open);
            _session.Send(PacketType.EquipStateChanged, w, SendMode.Reliable);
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

            // A save made in this same frame must reach the guest before the new scene (it reads the mirror).
            SaveSyncManager.Instance?.FlushPendingSave();
            // New scene epoch: the Execute and everything after it carry the new transitionId.
            uint transitionId = _session.Fence.Next();
            _session.Log?.LogInfo("Transition " + transitionId + ": " + kind + " " + sceneName + (kind == SceneTransitionKind.Level ? " " + (Levels)enumValue : string.Empty));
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
            _session.Log?.LogInfo("Transition " + _session.Fence.Current + ": " + kind + " " + sceneName + (kind == SceneTransitionKind.Level ? " " + (Levels)enumValue : string.Empty));
            if (SceneLoader.CurrentlyLoading)
            {
                // SceneLoader ignores LoadScene while loading: keep only the newest host transition and run it
                // when this load finishes (the router already moved us to its transitionId).
                _session.Log?.LogInfo("Transition " + _session.Fence.Current + " queued until the current load finishes.");
                _pendingExecute = run;
                ReleaseLevelBarrier("host moved on");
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
            _remotelyOpenedPause = false;
            _pendingRemotePause = -1;
            _pendingExecute = null;
            ClearSharedConfirms();
            // Barrier state belongs to one transition (the router also drops older SceneReady/SceneGo).
            _partnerReadyThisTransition = false;
            _startedThisTransition = false;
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

            SyncScope.Handle sceneScope = SyncScope.Enter(SyncDomain.Scene);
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
                sceneScope.Dispose();
            }
        }

        private void OnPauseStateChanged(PacketReader reader)
        {
            bool paused = reader.ReadBool();
            ApplyRemotePause(paused);
        }

        private void ApplyRemotePause(bool paused)
        {
            _pendingRemotePause = -1;
            if (!TryApplyRemotePause(paused))
            {
                // The pause menu here is mid-animation or in a sub-menu (options...): retry for a moment instead of
                // leaving one PC paused. Unpausing only the game under an open menu kept its player frozen in
                // the last action on the partner's screen.
                _pendingRemotePause = paused ? 1 : 0;
                _pendingRemotePauseUntil = Time.realtimeSinceStartup + RemotePauseRetrySec;
            }
        }

        private const float RemotePauseRetrySec = 2f;
        private int _pendingRemotePause = -1; // -1 none, 0 unpause, 1 pause
        private float _pendingRemotePauseUntil;

        private void RetryRemotePause()
        {
            if (_pendingRemotePause < 0)
            {
                return;
            }
            bool paused = _pendingRemotePause == 1;
            if (TryApplyRemotePause(paused))
            {
                _pendingRemotePause = -1;
                return;
            }
            if (Time.realtimeSinceStartup < _pendingRemotePauseUntil)
            {
                return;
            }
            _pendingRemotePause = -1;
            SyncScope.Handle pauseScope = SyncScope.Enter(SyncDomain.Pause);
            try
            {
                _session?.Log?.LogWarning("Pause menu didn't settle; forcing " + (paused ? "pause" : "unpause") + " to match the partner.");
                // Force it: every open (non-equip) pause menu runs its Unpause/Pause whatever state it's in.
                foreach (AbstractPauseGUI gui in FindObjectsOfType<AbstractPauseGUI>())
                {
                    if (gui != null && !(gui is AbstractEquipUI) && (paused ? gui.state == AbstractPauseGUI.State.Unpaused : gui.state != AbstractPauseGUI.State.Unpaused))
                    {
                        (paused ? GameAccess.PauseGuiPause : GameAccess.PauseGuiUnpause)?.Invoke(gui, null);
                    }
                }
                if (paused && PauseManager.state != PauseManager.State.Paused)
                {
                    PauseManager.Pause();
                }
                else if (!paused && PauseManager.state == PauseManager.State.Paused)
                {
                    PauseManager.Unpause();
                }
            }
            finally
            {
                pauseScope.Dispose();
            }
        }

        /// <summary>True when this PC now matches the partner's pause state.</summary>
        private bool TryApplyRemotePause(bool paused)
        {
            SyncScope.Handle pauseScope = SyncScope.Enter(SyncDomain.Pause);
            try
            {
                if (paused)
                {
                    if (PauseManager.state == PauseManager.State.Paused)
                    {
                        return true;
                    }
                    if (TryTogglePauseGui(AbstractPauseGUI.State.Unpaused, GameAccess.PauseGuiPause))
                    {
                        _remotelyOpenedPause = true;
                        return true;
                    }
                    if (AnyPauseGuiIn(AbstractPauseGUI.State.Animating))
                    {
                        return false; // closing right now; pause once it's done
                    }
                    PauseManager.Pause();
                    _remotelyOpenedPause = true;
                    return true;
                }

                _remotelyOpenedPause = false;
                if (TryTogglePauseGui(AbstractPauseGUI.State.Paused, GameAccess.PauseGuiUnpause))
                {
                    return true;
                }
                if (AnyPauseGuiIn(AbstractPauseGUI.State.Paused) || AnyPauseGuiIn(AbstractPauseGUI.State.Animating))
                {
                    return false; // opening, or a sub-menu blocks it: retry
                }
                if (PauseManager.state == PauseManager.State.Paused)
                {
                    PauseManager.Unpause();
                }
                return true;
            }
            finally
            {
                pauseScope.Dispose();
            }
        }

        private static bool AnyPauseGuiIn(AbstractPauseGUI.State state)
        {
            foreach (AbstractPauseGUI gui in FindObjectsOfType<AbstractPauseGUI>())
            {
                if (gui != null && !(gui is AbstractEquipUI) && gui.state == state)
                {
                    return true;
                }
            }
            return false;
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

            SyncScope.Handle pauseScope = SyncScope.Enter(SyncDomain.Pause);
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
                pauseScope.Dispose();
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
