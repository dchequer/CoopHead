using System;
using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using HarmonyLib;
using Rewired;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    public sealed class MapSyncController : MonoBehaviour
    {
        private const byte StartUIActionNext = 1;
        private const byte StartUIActionOut = 2;

        private const byte DialogueActionContinue = 0;
        private const byte DialogueActionContinueChoice = 1;
        private const byte DialogueActionEnd = 2;
        private const byte DialogueActionChoiceCursor = 3;

        private CoopSessionManager _session;
        private int _lastSpeechChoiceIndex = -1;

        public static MapSyncController Instance { get; private set; }
        public static bool IsApplyingRemoteMapEvent { get; internal set; }
        public static bool IsApplyingRemoteDialogue { get; internal set; }
        public static int LastSpeechChoiceCount { get; set; }

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
            _session.RegisterHandler(PacketType.MapInteractiveActivated, OnRemoteMapInteractiveActivated);
            _session.RegisterHandler(PacketType.MapStartUIAction, OnRemoteMapStartUIAction);
            _session.RegisterHandler(PacketType.DialogueAction, OnRemoteDialogueAction);
            _session.OnSessionEnded += OnSessionEnded;
        }

        private void OnSessionEnded(string reason)
        {
            IsApplyingRemoteMapEvent = false;
            IsApplyingRemoteDialogue = false;
            _dialogueLine = 0;
            _lastSpeechChoiceIndex = -1;
            LastSpeechChoiceCount = 0;

            // If partner disconnected while we had a map prompt open with remote's Rewired player,
            // rebind it to local Player(0) so the surviving player can always back out or launch.
            Rewired.Player localHw = ReInput.players?.GetPlayer(0);
            if (localHw != null)
            {
                AbstractMapSceneStartUI activeUI = GetActiveMapStartUI();
                if (activeUI != null)
                {
                    GameAccess.StartUIPlayer?.SetValue(activeUI, localHw);
                }
            }
        }

        public void ResetDialogueTracking()
        {
            _dialogueLine = 0;
            _lastSpeechChoiceIndex = -1;
            LastSpeechChoiceCount = 0;
        }

        public void SendMapInteractiveActivated(AbstractMapInteractiveEntity entity, PlayerId activatorId)
        {
            if (_session == null || !_session.IsActive || IsApplyingRemoteMapEvent || entity == null || activatorId != _session.LocalPlayerId)
            {
                return;
            }

            PacketWriter w = new PacketWriter(96);
            w.WriteByte((byte)activatorId);
            w.WriteString(entity.GetType().FullName ?? string.Empty);
            w.WriteString(entity.name ?? string.Empty);
            Vector3 pos = entity.transform.position;
            w.WriteSingle(pos.x);
            w.WriteSingle(pos.y);
            w.WriteByte((byte)Level.CurrentMode);
            _session.Send(PacketType.MapInteractiveActivated, w, SendMode.Reliable);
        }

        public void SendStartUINext(int direction, Level.Mode currentMode)
        {
            if (_session == null || !_session.IsActive || IsApplyingRemoteMapEvent)
            {
                return;
            }
            PacketWriter w = new PacketWriter(8);
            w.WriteByte(StartUIActionNext);
            w.WriteInt32(direction);
            w.WriteByte((byte)currentMode);
            _session.Send(PacketType.MapStartUIAction, w, SendMode.Reliable);
        }

        public void SendStartUIOut()
        {
            if (_session == null || !_session.IsActive || IsApplyingRemoteMapEvent)
            {
                return;
            }
            PacketWriter w = new PacketWriter(8);
            w.WriteByte(StartUIActionOut);
            w.WriteInt32(0);
            w.WriteByte((byte)Level.CurrentMode);
            _session.Send(PacketType.MapStartUIAction, w, SendMode.Reliable);
        }

        /// <summary>
        /// Lines advanced in the current dialogue. Both players can press A on the same line; each continue
        /// carries the line it advanced from, so the partner applies it only if it is still on that line.
        /// Without this, two near-simultaneous presses advanced the dialogue twice on each machine.
        /// </summary>
        private int _dialogueLine;

        public void ResetDialogueLine()
        {
            _dialogueLine = 0;
        }

        public void SendDialogueContinue()
        {
            OnDialogueContinued(DialogueActionContinue, -1);
        }

        public void SendDialogueContinueChoice(int choice)
        {
            OnDialogueContinued(DialogueActionContinueChoice, choice);
        }

        private void OnDialogueContinued(byte kind, int intArg)
        {
            int fromLine = _dialogueLine;
            _dialogueLine++;
            if (!IsApplyingRemoteDialogue)
            {
                SendDialoguePacket(kind, intArg, fromLine);
            }
        }

        public void SendDialogueEnd()
        {
            _dialogueLine = 0;
            SendDialoguePacket(DialogueActionEnd, 0);
        }

        public void CheckLocalSpeechChoiceChanged(SpeechBubble bubble)
        {
            if (_session == null || !_session.IsActive || IsApplyingRemoteDialogue || IsApplyingRemoteMapEvent || bubble == null)
            {
                return;
            }

            if (bubble.displayState != SpeechBubble.DisplayState.WaitForSelection)
            {
                _lastSpeechChoiceIndex = -1;
                return;
            }

            if (GameAccess.SpeechBubbleCurrentChoice?.GetValue(bubble) is int idx && idx != _lastSpeechChoiceIndex)
            {
                _lastSpeechChoiceIndex = idx;
                SendDialoguePacket(DialogueActionChoiceCursor, idx);
            }
        }

        private void SendDialoguePacket(byte kind, int intArg, int fromLine = -1)
        {
            if (_session == null || !_session.IsActive || IsApplyingRemoteDialogue || IsApplyingRemoteMapEvent)
            {
                return;
            }
            PacketWriter w = new PacketWriter(12);
            w.WriteByte(kind);
            w.WriteInt32(intArg);
            w.WriteInt32(fromLine);
            _session.Send(PacketType.DialogueAction, w, SendMode.Reliable);
        }

        private void OnRemoteMapInteractiveActivated(PacketReader reader)
        {
            PlayerId activatorId = (PlayerId)reader.ReadByte();
            string typeName = reader.ReadString() ?? string.Empty;
            string goName = reader.ReadString() ?? string.Empty;
            Vector2 pos = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            Level.Mode initialMode = (Level.Mode)reader.ReadByte();

            if (Map.Current == null || SceneLoader.CurrentlyLoading)
            {
                return;
            }

            AbstractMapInteractiveEntity entity = FindMatchingInteractiveEntity(typeName, goName, pos);
            if (entity == null)
            {
                return;
            }

            MapPlayerController activator = PlayerSyncController.FindMapPlayer(activatorId);
            if (activator == null && Map.Current.players != null && Map.Current.players.Length > 0)
            {
                activator = Map.Current.players[0];
            }
            if (activator == null)
            {
                return;
            }

            IsApplyingRemoteMapEvent = true;
            try
            {
                // Pre-align Level.CurrentMode before MapDifficultySelectStartUI.In initializes the cursor/text highlight.
                Level.SetCurrentMode(initialMode);

                // Ensure HasPopupOpened / localState / prompt scale doesn't block remote-triggered activation.
                GameAccess.MapInteractiveHasPopupOpened?.SetValue(null, false);
                if (GameAccess.MapInteractiveStateInactive != null)
                {
                    GameAccess.MapInteractiveStateProp?.SetValue(entity, GameAccess.MapInteractiveStateInactive, null);
                }
                if (GameAccess.MapInteractiveDialogues?.GetValue(entity) is MapUIInteractionDialogue[] dlgs)
                {
                    int idx = (int)activator.id;
                    if (idx >= 0 && idx < dlgs.Length && dlgs[idx] != null)
                    {
                        dlgs[idx].transform.localScale = Vector3.one;
                    }
                }

                System.Reflection.MethodInfo activateMethod = AccessTools.Method(entity.GetType(), "Activate", new[] { typeof(MapPlayerController) })
                    ?? GameAccess.MapInteractiveActivate;
                activateMethod?.Invoke(entity, new object[] { activator });

                if (MapDifficultySelectStartUI.Current != null
                    && MapDifficultySelectStartUI.Current.CurrentState != AbstractMapSceneStartUI.State.Inactive)
                {
                    AlignDifficultyUI(MapDifficultySelectStartUI.Current, initialMode);
                }
            }
            finally
            {
                IsApplyingRemoteMapEvent = false;
            }
        }

        private void OnRemoteMapStartUIAction(PacketReader reader)
        {
            byte kind = reader.ReadByte();
            int direction = reader.ReadInt32();
            Level.Mode mode = (Level.Mode)reader.ReadByte();

            IsApplyingRemoteMapEvent = true;
            try
            {
                if (kind == StartUIActionNext)
                {
                    MapDifficultySelectStartUI diff = MapDifficultySelectStartUI.Current;
                    if (diff != null && diff.CurrentState != AbstractMapSceneStartUI.State.Inactive)
                    {
                        if (direction != 0)
                        {
                            GameAccess.DiffStartUINext?.Invoke(diff, new object[] { direction });
                        }
                        AlignDifficultyUI(diff, mode);
                    }
                }
                else if (kind == StartUIActionOut)
                {
                    AbstractMapSceneStartUI activeUI = GetActiveMapStartUI();
                    if (activeUI != null)
                    {
                        activeUI.Out();
                    }
                }
            }
            finally
            {
                IsApplyingRemoteMapEvent = false;
            }
        }

        private void OnRemoteDialogueAction(PacketReader reader)
        {
            byte kind = reader.ReadByte();
            int intArg = reader.ReadInt32();
            int fromLine = reader.ReadInt32();

            bool isContinue = kind == DialogueActionContinue || kind == DialogueActionContinueChoice;
            if (isContinue && fromLine != _dialogueLine)
            {
                // We already advanced past that line ourselves (both players pressed A): don't skip another one.
                return;
            }

            IsApplyingRemoteDialogue = true;
            try
            {
                switch (kind)
                {
                    case DialogueActionContinue:
                        _lastSpeechChoiceIndex = -1;
                        Dialoguer.ContinueDialogue();
                        break;
                    case DialogueActionContinueChoice:
                        _lastSpeechChoiceIndex = -1;
                        Dialoguer.ContinueDialogue(intArg);
                        break;
                    case DialogueActionEnd:
                        _lastSpeechChoiceIndex = -1;
                        Dialoguer.EndDialogue();
                        break;
                    case DialogueActionChoiceCursor:
                        ApplyRemoteSpeechChoiceCursor(intArg);
                        break;
                }
            }
            finally
            {
                IsApplyingRemoteDialogue = false;
            }
        }

        private void ApplyRemoteSpeechChoiceCursor(int targetIndex)
        {
            SpeechBubble bubble = SpeechBubble.Instance;
            if (bubble == null || bubble.displayState != SpeechBubble.DisplayState.WaitForSelection)
            {
                return;
            }

            int prev = GameAccess.SpeechBubbleCurrentChoice?.GetValue(bubble) is int p ? p : targetIndex;
            GameAccess.SpeechBubbleCurrentChoice?.SetValue(bubble, targetIndex);
            _lastSpeechChoiceIndex = targetIndex;

            if (prev != targetIndex)
            {
                if (bubble.animator != null)
                {
                    bubble.animator.SetTrigger(targetIndex > prev ? "MoveDown" : "MoveUp");
                }
                AudioManager.Play("level_menu_move");
            }

            if (LastSpeechChoiceCount > 0
                && GameAccess.SpeechBubbleGetCursorPos?.Invoke(bubble, new object[] { targetIndex, LastSpeechChoiceCount }) is Vector2 cursorPos
                && GameAccess.SpeechBubbleCursorRoot?.GetValue(bubble) is RectTransform rt
                && rt != null)
            {
                rt.anchoredPosition = cursorPos;
            }
        }

        private static void AlignDifficultyUI(MapDifficultySelectStartUI diff, Level.Mode targetMode)
        {
            if (diff == null || Level.CurrentMode == targetMode)
            {
                return;
            }

            if (!(GameAccess.DiffStartUIOptions?.GetValue(diff) is Level.Mode[] options) || options.Length == 0)
            {
                return;
            }

            int targetIdx = -1;
            for (int i = 0; i < options.Length; i++)
            {
                if (options[i] == targetMode)
                {
                    targetIdx = i;
                    break;
                }
            }
            if (targetIdx < 0)
            {
                return;
            }

            int currentIdx = GameAccess.DiffStartUIIndex?.GetValue(diff) is int ci ? ci : 0;
            while (currentIdx != targetIdx)
            {
                int step = targetIdx > currentIdx ? 1 : -1;
                int before = currentIdx;
                GameAccess.DiffStartUINext?.Invoke(diff, new object[] { step });
                currentIdx = GameAccess.DiffStartUIIndex?.GetValue(diff) is int after ? after : currentIdx;
                if (currentIdx == before)
                {
                    break;
                }
            }
        }

        public static AbstractMapSceneStartUI GetActiveMapStartUI()
        {
            if (MapDifficultySelectStartUI.Current != null && MapDifficultySelectStartUI.Current.CurrentState != AbstractMapSceneStartUI.State.Inactive)
            {
                return MapDifficultySelectStartUI.Current;
            }
            if (MapConfirmStartUI.Current != null && MapConfirmStartUI.Current.CurrentState != AbstractMapSceneStartUI.State.Inactive)
            {
                return MapConfirmStartUI.Current;
            }
            if (MapBasicStartUI.Current != null && MapBasicStartUI.Current.CurrentState != AbstractMapSceneStartUI.State.Inactive)
            {
                return MapBasicStartUI.Current;
            }
            return null;
        }

        private static AbstractMapInteractiveEntity FindMatchingInteractiveEntity(string typeName, string goName, Vector2 pos)
        {
            AbstractMapInteractiveEntity[] all = FindObjectsOfType<AbstractMapInteractiveEntity>();
            AbstractMapInteractiveEntity bestExact = null;
            float bestExactDist = float.MaxValue;
            AbstractMapInteractiveEntity bestType = null;
            float bestTypeDist = 25f;

            for (int i = 0; i < all.Length; i++)
            {
                AbstractMapInteractiveEntity cand = all[i];
                if (cand == null)
                {
                    continue;
                }

                float d = ((Vector2)cand.transform.position - pos).sqrMagnitude;
                string candType = cand.GetType().FullName ?? string.Empty;
                if (candType == typeName && cand.name == goName && d < bestExactDist)
                {
                    bestExactDist = d;
                    bestExact = cand;
                }
                else if (candType == typeName && d < bestTypeDist)
                {
                    bestTypeDist = d;
                    bestType = cand;
                }
            }

            return bestExact ?? bestType;
        }
    }
}
