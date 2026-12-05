using System;
using System.Collections.Generic;
using CoopHead.Plugin.Save;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using UnityEngine;
using UnityEngine.UI;

namespace CoopHead.Plugin.UI
{
    /// <summary>
    /// Native uGUI co-op HUD:
    /// - Compact vintage corner pill (status dot + partner + ping), smartly auto-fading in active levels
    ///   when set to Smart mode, or configurable in the Co-op pause/F9 menu.
    /// - Vintage parchment waiting strip when guest is in menus or waiting for partner scene load.
    /// - Controller/keyboard/mouse F9 quick drawer built on NativeCoopModal (zero IMGUI).
    /// </summary>
    public sealed class CoopLobbyOverlay : MonoBehaviour
    {
        private static CoopLobbyOverlay _instance;

        private bool _inviteWhenLobbyReady;
        private bool _showAdvanced;
        private bool _enterCodeMode;
        private bool _confirmDisconnect;
        private string _joinLobbyInput = string.Empty;
        private string _flashMessage = string.Empty;
        private float _flashUntil;
        private float _smartHoldUntil;
        private bool _wasActive;
        private bool _wasOpenSession;
        private int _lastPingSpikeCheck;

        private Canvas _hudCanvas;
        private RectTransform _pillRect;
        private CanvasGroup _pillGroup;
        private Image _pillDot;
        private Text _pillText;

        private GameObject _waitRoot;
        private Text _waitText;

        private NativeCoopModal _quickModal;

        public static bool IsQuickMenuOpen => _instance != null && _instance._quickModal != null && _instance._quickModal.IsOpen;

        private void Awake()
        {
            _instance = this;
            BuildHudCanvas();
            _quickModal = gameObject.AddComponent<NativeCoopModal>();
            _quickModal.Initialize(1220);
        }

        private void Start()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session != null)
            {
                session.OnSessionEnded += reason =>
                {
                    if (session.EndedSessionWasGuest)
                    {
                        Flash("Session ended: " + (string.IsNullOrEmpty(reason) ? "host left" : reason), 8f);
                    }
                    _quickModal?.RequestRebuild();
                };
                session.OnHandshakeCompleted += () =>
                {
                    Flash("Connected to " + (string.IsNullOrEmpty(session.PartnerName) ? "partner" : session.PartnerName) + ".", 4f);
                    _quickModal?.RequestRebuild();
                };
                // Joins are only accepted while the host is on the title/slot select (D10): tell both players.
                session.OnJoinRejected += message =>
                {
                    Flash(message, 10f);
                    _quickModal?.RequestRebuild();
                };
            }
        }

        private void BuildHudCanvas()
        {
            _hudCanvas = NativeUiTheme.CreateOverlayCanvas("CoopHead_HudCanvas", 1000, raycast: true);
            _hudCanvas.transform.SetParent(transform, false);

            // Top-left status pill.
            _pillRect = NativeUiTheme.CreateRect("StatusPill", _hudCanvas.transform);
            _pillRect.anchorMin = new Vector2(0f, 1f);
            _pillRect.anchorMax = new Vector2(0f, 1f);
            _pillRect.pivot = new Vector2(0f, 1f);
            _pillRect.anchoredPosition = new Vector2(14f, -14f);
            _pillRect.sizeDelta = new Vector2(220f, 30f);

            _pillGroup = _pillRect.gameObject.AddComponent<CanvasGroup>();
            NativeUiTheme.AddImage(_pillRect, NativeUiTheme.PillSprite, NativeUiTheme.PillDarkBg, Image.Type.Sliced);

            RectTransform pillBorder = NativeUiTheme.CreateRect("PillBorder", _pillRect);
            pillBorder.anchorMin = Vector2.zero;
            pillBorder.anchorMax = Vector2.one;
            pillBorder.offsetMin = Vector2.zero;
            pillBorder.offsetMax = Vector2.zero;
            NativeUiTheme.AddImage(pillBorder, NativeUiTheme.BorderSprite, NativeUiTheme.PillDarkBorder, Image.Type.Sliced);

            HorizontalLayoutGroup pillHlg = _pillRect.gameObject.AddComponent<HorizontalLayoutGroup>();
            pillHlg.padding = new RectOffset(10, 12, 4, 4);
            pillHlg.spacing = 8f;
            pillHlg.childAlignment = TextAnchor.MiddleLeft;
            pillHlg.childControlWidth = true;
            pillHlg.childControlHeight = true;
            pillHlg.childForceExpandWidth = false;
            pillHlg.childForceExpandHeight = false;

            RectTransform dotRt = NativeUiTheme.CreateRect("Dot", _pillRect);
            LayoutElement dotLe = dotRt.gameObject.AddComponent<LayoutElement>();
            dotLe.preferredWidth = 10f;
            dotLe.preferredHeight = 10f;
            _pillDot = NativeUiTheme.AddImage(dotRt, NativeUiTheme.DotSprite, NativeUiTheme.DotGray);

            _pillText = NativeUiTheme.AddText(_pillRect, "Label", "CoopHead  F9", 14, NativeUiTheme.InkLight, TextAnchor.MiddleLeft, FontStyle.Bold);
            LayoutElement textLe = _pillText.gameObject.AddComponent<LayoutElement>();
            textLe.flexibleWidth = 1f;

            ContentSizeFitter csf = _pillRect.gameObject.AddComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Bottom-center waiting card.
            RectTransform waitRt = NativeUiTheme.CreateRect("WaitingBanner", _hudCanvas.transform);
            waitRt.anchorMin = new Vector2(0.5f, 0f);
            waitRt.anchorMax = new Vector2(0.5f, 0f);
            waitRt.pivot = new Vector2(0.5f, 0f);
            waitRt.anchoredPosition = new Vector2(0f, 36f);
            waitRt.sizeDelta = new Vector2(560f, 44f);
            _waitRoot = waitRt.gameObject;

            NativeUiTheme.AddImage(waitRt, NativeUiTheme.CardSprite, NativeUiTheme.CardCream, Image.Type.Sliced);
            RectTransform waitBorder = NativeUiTheme.CreateRect("WaitBorder", waitRt);
            waitBorder.anchorMin = Vector2.zero;
            waitBorder.anchorMax = Vector2.one;
            waitBorder.offsetMin = Vector2.zero;
            waitBorder.offsetMax = Vector2.zero;
            NativeUiTheme.AddImage(waitBorder, NativeUiTheme.BorderSprite, NativeUiTheme.CardBorder, Image.Type.Sliced);

            _waitText = NativeUiTheme.AddText(waitRt, "Text", string.Empty, 16, NativeUiTheme.InkDark, TextAnchor.MiddleCenter, FontStyle.Bold, addShadow: true);
            _waitText.rectTransform.anchorMin = Vector2.zero;
            _waitText.rectTransform.anchorMax = Vector2.one;
            _waitText.rectTransform.offsetMin = new Vector2(18f, 4f);
            _waitText.rectTransform.offsetMax = new Vector2(-18f, -4f);

            HorizontalLayoutGroup waitHlg = waitRt.gameObject.AddComponent<HorizontalLayoutGroup>();
            waitHlg.padding = new RectOffset(22, 22, 10, 10);
            waitHlg.childAlignment = TextAnchor.MiddleCenter;
            ContentSizeFitter waitCsf = waitRt.gameObject.AddComponent<ContentSizeFitter>();
            waitCsf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            waitCsf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _waitRoot.SetActive(false);
        }

        /// <summary>Title menu or quick action: host a Steam lobby if needed, then open the friend invite dialog.</summary>
        public static void RequestHostAndInvite()
        {
            _instance?.HostAndInvite();
        }

        public static void ShowFlash(string message, float seconds = 4f)
        {
            _instance?.Flash(message, seconds);
        }

        private void HostAndInvite()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                return;
            }
            if (session.HasOpenSession && !session.IsHost)
            {
                Flash("Already connected to a host.");
                return;
            }
            if (!session.HasOpenSession)
            {
                session.HostSteamLobby();
            }
            // The lobby is created asynchronously; the invite dialog needs its id.
            _inviteWhenLobbyReady = true;
            _smartHoldUntil = Time.unscaledTime + 6f;
        }

        private void Flash(string message, float seconds = 4f)
        {
            _flashMessage = message ?? string.Empty;
            _flashUntil = Time.unscaledTime + seconds;
            _smartHoldUntil = Mathf.Max(_smartHoldUntil, _flashUntil);
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F9))
            {
                if (_quickModal.IsOpen)
                {
                    _quickModal.Close(playSound: true);
                }
                else if (!NativeCoopModal.AnyOpen)
                {
                    OpenQuickModal();
                }
            }

            // Click on the top-left corner pill to open the quick co-op drawer.
            if (!NativeCoopModal.AnyOpen
                && !UpdatePrompt.IsOpen
                && _pillGroup.alpha > 0.1f
                && Input.GetMouseButtonDown(0)
                && RectTransformUtility.RectangleContainsScreenPoint(_pillRect, Input.mousePosition, null))
            {
                OpenQuickModal();
            }

            // Keep cursor hidden during controller/keyboard play; show if mouse moved inside an open modal
            // or when the game window is unfocused.
            bool wantCursor = !Application.isFocused
                || ((NativeCoopModal.AnyOpen || UpdatePrompt.IsOpen) && NativeCoopModal.UsedMouseRecently);
            if (Cursor.visible != wantCursor)
            {
                Cursor.visible = wantCursor;
            }

            CoopSessionManager session = CoopSessionManager.Instance;
            if (_inviteWhenLobbyReady && session != null)
            {
                if (!session.HasOpenSession)
                {
                    _inviteWhenLobbyReady = false;
                    Flash("Could not create the Steam lobby.");
                    _quickModal?.RequestRebuild();
                }
                else if (session.Transport == session.SteamTransport && !string.IsNullOrEmpty(session.SteamTransport.LobbyCode))
                {
                    _inviteWhenLobbyReady = false;
                    session.OpenSteamInviteOverlay();
                    _quickModal?.RequestRebuild();
                }
            }

            UpdateCornerPill(session);
            UpdateWaitingBanner(session);
        }

        private void UpdateCornerPill(CoopSessionManager session)
        {
            if (session == null)
            {
                _pillRect.gameObject.SetActive(false);
                return;
            }

            if (session.IsActive != _wasActive || session.HasOpenSession != _wasOpenSession)
            {
                _wasActive = session.IsActive;
                _wasOpenSession = session.HasOpenSession;
                _smartHoldUntil = Time.unscaledTime + 4f;
                _quickModal?.RequestRebuild();
            }

            if (session.IsActive && session.PingMs >= 150 && Time.unscaledTime >= _lastPingSpikeCheck + 2f)
            {
                _lastPingSpikeCheck = (int)Time.unscaledTime;
                _smartHoldUntil = Mathf.Max(_smartHoldUntil, Time.unscaledTime + 3f);
            }

            bool hasFlash = !string.IsNullOrEmpty(_flashMessage) && Time.unscaledTime < _flashUntil;
            bool inActiveLevel = Level.Current != null && !SceneCoordinator.IsMenuScene(SceneLoader.SceneName);
            bool paused = PauseManager.state == PauseManager.State.Paused;

            bool shouldShow;
            switch (NativeUiTheme.HudBadgeMode)
            {
                case HudBadgeMode.Hidden:
                    shouldShow = hasFlash || _quickModal.IsOpen;
                    break;
                case HudBadgeMode.Always:
                    shouldShow = true;
                    break;
                default: // Smart: menus, connecting, paused, lag spikes, recent connect, or flash toasts.
                    shouldShow = !inActiveLevel
                        || paused
                        || !session.IsActive
                        || hasFlash
                        || _quickModal.IsOpen
                        || Time.unscaledTime < _smartHoldUntil;
                    break;
            }

            _pillRect.gameObject.SetActive(shouldShow);
            if (!shouldShow)
            {
                return;
            }

            Color dotColor;
            string line;
            if (hasFlash)
            {
                dotColor = NativeUiTheme.DotAmber;
                line = _flashMessage;
            }
            else if (session.IsActive)
            {
                string partner = string.IsNullOrEmpty(session.PartnerName) ? "partner" : session.PartnerName;
                dotColor = session.PingMs >= 150 ? NativeUiTheme.DotAmber : NativeUiTheme.DotGreen;
                line = partner + "  <color=#C6BBA8>" + session.PingMs + " ms</color>";
            }
            else if (session.IsTransportConnected)
            {
                dotColor = NativeUiTheme.DotAmber;
                line = "Connecting...";
            }
            else if (session.HasOpenSession)
            {
                dotColor = NativeUiTheme.DotAmber;
                line = session.IsHost ? "Waiting for friend..." : "Joining...";
            }
            else
            {
                dotColor = NativeUiTheme.DotGray;
                line = "CoopHead  <color=#B5AA97>F9</color>";
            }

            _pillDot.color = dotColor;
            _pillText.text = line;
            _pillGroup.alpha = 1f;
        }

        private void UpdateWaitingBanner(CoopSessionManager session)
        {
            if (session == null || NativeCoopModal.AnyOpen || UpdatePrompt.IsOpen)
            {
                _waitRoot.SetActive(false);
                return;
            }

            bool guestInMenus = SceneCoordinator.IsGuestWaitingInMenus;
            bool waitingBarrier = SceneCoordinator.IsWaitingForPartner;
            if (!guestInMenus && !waitingBarrier)
            {
                _waitRoot.SetActive(false);
                return;
            }

            string partner = string.IsNullOrEmpty(session.PartnerName) ? "partner" : session.PartnerName;
            int dotsCount = ((int)(Time.unscaledTime * 2f)) % 3 + 1;
            string dots = new string('.', dotsCount);
            _waitText.text = guestInMenus
                ? "Connected  ·  " + partner + " (Host) picks the save" + dots
                : "Waiting for " + partner + " to load" + dots;
            _waitRoot.SetActive(true);
        }

        private void OpenQuickModal()
        {
            _showAdvanced = false;
            _enterCodeMode = false;
            _confirmDisconnect = false;
            _quickModal.Open(
                "CO-OP MENU",
                BuildSessionSummary,
                BuildQuickRows,
                () => "ENTER / A: SELECT     F9 / ESC / B: CLOSE",
                onClose: () =>
                {
                    _confirmDisconnect = false;
                    _enterCodeMode = false;
                },
                initialInput: _joinLobbyInput,
                width: 560f);
        }

        private static string BuildSessionSummary()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                return "Offline";
            }
            if (session.IsActive)
            {
                string partner = string.IsNullOrEmpty(session.PartnerName) ? "partner" : session.PartnerName;
                string role = session.IsHost ? "HOST (P1)" : "GUEST (P2)";
                string saveNote = (!session.IsHost && SaveSyncManager.Instance != null && !SaveSyncManager.Instance.HasReceivedHostSave)
                    ? "\nWaiting for host's save..."
                    : string.Empty;
                return role + "  ·  Partner: " + partner + "  ·  " + session.PingMs + " ms" + saveNote;
            }
            if (session.HasOpenSession)
            {
                return session.IsHost
                    ? "Hosting Steam lobby  ·  Waiting for friend to join..."
                    : "Connecting to partner...";
            }
            return !string.IsNullOrEmpty(session.StatusMessage)
                ? session.StatusMessage
                : "Offline · Not connected to a partner";
        }

        private List<NativeCoopModal.RowSpec> BuildQuickRows()
        {
            var rows = new List<NativeCoopModal.RowSpec>();
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                rows.Add(new NativeCoopModal.RowSpec { Label = "BACK", OnAccept = () => _quickModal.Close(true) });
                return rows;
            }

            if (_enterCodeMode && !session.HasOpenSession)
            {
                AppendCodeEntryRows(rows, _quickModal, session, val => _joinLobbyInput = val, () => _enterCodeMode = false);
                return rows;
            }

            AppendLobbyActionRows(
                rows,
                _quickModal,
                session,
                ref _confirmDisconnect,
                () => _confirmDisconnect = true,
                () => _confirmDisconnect = false,
                onOpenJoinCode: () => _enterCodeMode = true,
                includeGameplayActions: true);

            if (!session.HasOpenSession)
            {
                AppendLocalTestRows(rows, session, _showAdvanced, () => _showAdvanced = !_showAdvanced);
            }

            rows.Add(new NativeCoopModal.RowSpec
            {
                Label = "CLOSE",
                OnAccept = () => _quickModal.Close(true)
            });
            return rows;
        }

        internal static void AppendCodeEntryRows(
            List<NativeCoopModal.RowSpec> rows,
            NativeCoopModal modal,
            CoopSessionManager session,
            Action<string> onCodeChanged,
            Action onDone)
        {
            Action submit = () =>
            {
                string code = (modal.InputBuffer ?? string.Empty).Trim();
                onCodeChanged?.Invoke(code);
                if (string.IsNullOrEmpty(code))
                {
                    modal.ShowNotice("Enter or paste a Steam lobby code first.");
                    return;
                }
                onDone?.Invoke();
                session.JoinSteamLobby(code);
                modal.ShowNotice("Joining lobby " + code + "...");
            };

            rows.Add(new NativeCoopModal.RowSpec
            {
                Label = "CODE",
                IsTextInput = true,
                OnTextChanged = onCodeChanged,
                OnAccept = submit
            });
            rows.Add(new NativeCoopModal.RowSpec
            {
                Label = "PASTE CODE FROM CLIPBOARD",
                OnAccept = () =>
                {
                    modal.SetInputBuffer(GUIUtility.systemCopyBuffer);
                    string pasted = modal.InputBuffer;
                    onCodeChanged?.Invoke(pasted);
                    modal.ShowNotice(string.IsNullOrEmpty(pasted) ? "Clipboard has no numeric lobby code." : "Pasted lobby code.");
                }
            });
            rows.Add(new NativeCoopModal.RowSpec { Label = "JOIN LOBBY", OnAccept = submit });
            rows.Add(new NativeCoopModal.RowSpec { Label = "BACK", OnAccept = () => onDone?.Invoke() });
        }

        internal static void AppendLobbyActionRows(
            List<NativeCoopModal.RowSpec> rows,
            NativeCoopModal modal,
            CoopSessionManager session,
            ref bool confirmDisconnect,
            Action setConfirm,
            Action clearConfirm,
            Action onOpenJoinCode,
            bool includeGameplayActions)
        {
            if (!session.HasOpenSession)
            {
                if (onOpenJoinCode != null)
                {
                    rows.Add(new NativeCoopModal.RowSpec
                    {
                        Label = "HOST & INVITE FRIEND",
                        OnAccept = () =>
                        {
                            RequestHostAndInvite();
                            modal.ShowNotice("Creating Steam lobby...");
                        }
                    });
                    rows.Add(new NativeCoopModal.RowSpec
                    {
                        Label = "JOIN BY LOBBY CODE",
                        OnAccept = onOpenJoinCode
                    });
                }
            }
            else
            {
                if (session.IsHost && session.Transport == session.SteamTransport)
                {
                    rows.Add(new NativeCoopModal.RowSpec
                    {
                        Label = "INVITE FRIEND",
                        OnAccept = () => session.OpenSteamInviteOverlay()
                    });
                }
                string code = session.Transport != null ? session.Transport.LobbyCode : string.Empty;
                if (!string.IsNullOrEmpty(code))
                {
                    rows.Add(new NativeCoopModal.RowSpec
                    {
                        Label = "COPY LOBBY CODE",
                        ValueText = code,
                        OnAccept = () =>
                        {
                            GUIUtility.systemCopyBuffer = code;
                            modal.ShowNotice("Lobby code copied!");
                            ShowFlash("Lobby code copied.");
                        }
                    });
                }
                if (includeGameplayActions && session.IsActive && Level.Current != null)
                {
                    rows.Add(new NativeCoopModal.RowSpec
                    {
                        Label = "UNSTICK CHARACTERS",
                        OnAccept = () =>
                        {
                            PlayerSyncController.Instance?.UnstickPlayersNow();
                            modal.ShowNotice("Characters unstuck.");
                            ShowFlash("Characters unstuck.");
                        }
                    });
                }
                if (includeGameplayActions && session.IsActive && session.IsHost)
                {
                    rows.Add(new NativeCoopModal.RowSpec
                    {
                        Label = "RESYNC SAVE TO PARTNER",
                        OnAccept = () =>
                        {
                            SaveSyncManager.Instance?.SendFullSaveToGuest();
                            modal.ShowNotice("Save sent to partner.");
                            ShowFlash("Save resynced.");
                        }
                    });
                }
            }

            rows.Add(new NativeCoopModal.RowSpec
            {
                Label = "HUD BADGE",
                ValueText = "< " + NativeUiTheme.FormatHudBadgeMode(NativeUiTheme.HudBadgeMode) + " >",
                OnAdjust = delta =>
                {
                    NativeUiTheme.CycleHudBadgeMode(delta);
                    modal.ShowNotice("HUD badge: " + NativeUiTheme.FormatHudBadgeMode(NativeUiTheme.HudBadgeMode));
                }
            });

            if (session.HasOpenSession)
            {
                bool armed = confirmDisconnect;
                rows.Add(new NativeCoopModal.RowSpec
                {
                    Label = armed
                        ? "CONFIRM DISCONNECT?"
                        : (session.IsTransportConnected ? "DISCONNECT" : "CANCEL LOBBY"),
                    OnAccept = () =>
                    {
                        if (session.IsActive && !armed)
                        {
                            setConfirm?.Invoke();
                            modal.ShowNotice("Press again to end the session.");
                            return;
                        }
                        clearConfirm?.Invoke();
                        session.Disconnect("Closed by user");
                    }
                });
            }
        }

        internal static void AppendLocalTestRows(
            List<NativeCoopModal.RowSpec> rows,
            CoopSessionManager session,
            bool expanded,
            Action toggleExpanded)
        {
            rows.Add(new NativeCoopModal.RowSpec
            {
                Label = expanded ? "LOCAL TEST OPTIONS  ▾" : "LOCAL TEST OPTIONS  ▸",
                OnAccept = toggleExpanded
            });
            if (expanded)
            {
                rows.Add(new NativeCoopModal.RowSpec { Label = "LOCAL UDP HOST", OnAccept = () => session.StartLocalUdp(true) });
                rows.Add(new NativeCoopModal.RowSpec { Label = "LOCAL UDP JOIN", OnAccept = () => session.StartLocalUdp(false) });
            }
        }
    }
}
