using CoopHead.Plugin.Save;
using CoopHead.Plugin.Session;
using UnityEngine;

namespace CoopHead.Plugin.UI
{
    /// <summary>
    /// Minimal co-op HUD: a single status pill in the top-left corner (connection + partner + ping), plus a
    /// small F9 panel for the few actions people need. Inviting normally happens from the title menu's
    /// MULTIPLAYER entry (Steam invite dialog); the raw lobby code lives under "Advanced" as a fallback.
    /// </summary>
    public sealed class CoopLobbyOverlay : MonoBehaviour
    {
        private const float PanelWidth = 250f;
        private const float Margin = 10f;

        private static CoopLobbyOverlay _instance;

        private bool _panelOpen;
        private bool _showAdvanced;
        private string _joinLobbyInput = string.Empty;
        private bool _inviteWhenLobbyReady;
        private string _flashMessage;
        private float _flashUntil;

        private GUIStyle _pillStyle;
        private GUIStyle _panelStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _mutedStyle;
        private GUIStyle _buttonStyle;

        private void Awake()
        {
            _instance = this;
        }

        private void Start()
        {
            if (CoopSessionManager.Instance != null)
            {
                CoopSessionManager.Instance.OnSessionEnded += reason =>
                {
                    if (CoopSessionManager.Instance.EndedSessionWasGuest)
                    {
                        Flash("Session ended: " + (string.IsNullOrEmpty(reason) ? "host left" : reason), 8f);
                    }
                };
                // Joins are only accepted while the host is on the title/slot select (D10): tell both players.
                CoopSessionManager.Instance.OnJoinRejected += message => Flash(message, 10f);
            }
        }

        /// <summary>Title menu "MULTIPLAYER": host a Steam lobby if needed, then open the friend invite dialog.</summary>
        public static void RequestHostAndInvite()
        {
            _instance?.HostAndInvite();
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
        }

        private void Flash(string message, float seconds = 4f)
        {
            _flashMessage = message;
            _flashUntil = Time.unscaledTime + seconds;
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F9))
            {
                _panelOpen = !_panelOpen;
            }

            // The game is played with a controller/keyboard, so keep the mouse pointer out of the way while
            // the window has focus. F9 brings it back to use the panel; it also shows when the window loses focus.
            bool wantCursor = _panelOpen || UpdatePrompt.IsOpen || !Application.isFocused;
            if (Cursor.visible != wantCursor)
            {
                Cursor.visible = wantCursor;
            }

            CoopSessionManager session = CoopSessionManager.Instance;
            if (_inviteWhenLobbyReady && session != null)
            {
                if (!session.HasOpenSession)
                {
                    _inviteWhenLobbyReady = false; // lobby creation failed or was cancelled
                    Flash("Could not create the Steam lobby.");
                }
                else if (session.Transport == session.SteamTransport && !string.IsNullOrEmpty(session.SteamTransport.LobbyCode))
                {
                    _inviteWhenLobbyReady = false;
                    session.OpenSteamInviteOverlay();
                }
            }
        }

        private void EnsureStyles()
        {
            if (_pillStyle != null)
            {
                return;
            }
            Texture2D pillBg = MakeTexture(new Color(0.08f, 0.07f, 0.1f, 0.78f));
            Texture2D panelBg = MakeTexture(new Color(0.08f, 0.07f, 0.1f, 0.92f));

            _pillStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 13,
                richText = true,
                padding = new RectOffset(10, 10, 5, 5)
            };
            _pillStyle.normal.background = pillBg;
            _pillStyle.normal.textColor = new Color(0.97f, 0.93f, 0.86f);

            _panelStyle = new GUIStyle(GUI.skin.box) { padding = new RectOffset(10, 10, 8, 10) };
            _panelStyle.normal.background = panelBg;

            _labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, richText = true, wordWrap = true };
            _labelStyle.normal.textColor = new Color(0.97f, 0.93f, 0.86f);

            _mutedStyle = new GUIStyle(_labelStyle) { fontSize = 11 };
            _mutedStyle.normal.textColor = new Color(0.67f, 0.64f, 0.72f);

            _buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 12, fixedHeight = 24f };
        }

        private static Texture2D MakeTexture(Color color)
        {
            var tex = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        private void OnGUI()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                return;
            }
            EnsureStyles();

            GUIContent pill = new GUIContent(BuildStatusLine(session));
            Vector2 pillSize = _pillStyle.CalcSize(pill);
            Rect pillRect = new Rect(Margin, Margin, Mathf.Max(pillSize.x, 120f), pillSize.y);
            if (GUI.Button(pillRect, pill, _pillStyle))
            {
                _panelOpen = !_panelOpen;
            }

            bool guestInMenus = CoopHead.Plugin.Sync.SceneCoordinator.IsGuestWaitingInMenus;
            if (CoopHead.Plugin.Sync.SceneCoordinator.IsWaitingForPartner || guestInMenus)
            {
                string partner = string.IsNullOrEmpty(session.PartnerName) ? "partner" : session.PartnerName;
                GUIContent wait = new GUIContent(guestInMenus
                    ? "Connected. " + partner + " (host) picks the save and starts the game."
                    : "Waiting for " + partner + " to load...");
                Vector2 size = _pillStyle.CalcSize(wait);
                GUI.Box(new Rect((Screen.width - size.x) / 2f, Screen.height * 0.75f, size.x, size.y), wait, _pillStyle);
            }

            if (_panelOpen)
            {
                GUILayout.BeginArea(new Rect(Margin, pillRect.yMax + 4f, PanelWidth, Screen.height), GUIContent.none);
                GUILayout.BeginVertical(_panelStyle);
                DrawPanel(session);
                GUILayout.EndVertical();
                GUILayout.EndArea();
            }
        }

        private string BuildStatusLine(CoopSessionManager session)
        {
            if (!string.IsNullOrEmpty(_flashMessage) && Time.unscaledTime < _flashUntil)
            {
                return "<color=#F0A83A>●</color> " + _flashMessage;
            }
            if (session.IsActive)
            {
                string partner = string.IsNullOrEmpty(session.PartnerName) ? "partner" : session.PartnerName;
                return "<color=#3EC47D>●</color> " + partner + "  <color=#ACA2B8>" + session.PingMs + " ms</color>";
            }
            if (session.IsTransportConnected)
            {
                return "<color=#F2C14E>●</color> Connecting...";
            }
            if (session.HasOpenSession)
            {
                return session.IsHost
                    ? "<color=#F2C14E>●</color> Waiting for friend..."
                    : "<color=#F2C14E>●</color> Joining...";
            }
            return "<color=#ACA2B8>● CoopHead  F9</color>";
        }

        private void DrawPanel(CoopSessionManager session)
        {
            if (session.IsActive)
            {
                GUILayout.Label((session.IsHost ? "Host" : "Guest") + " · playing as " + session.LocalPlayerId, _mutedStyle);
                if (!session.IsHost && SaveSyncManager.Instance != null && !SaveSyncManager.Instance.HasReceivedHostSave)
                {
                    GUILayout.Label("Waiting for the host's save...", _mutedStyle);
                }
            }
            else if (!session.HasOpenSession && !string.IsNullOrEmpty(session.StatusMessage))
            {
                // Only surface errors / last disconnect reason; "waiting"/"joining" is already in the pill.
                GUILayout.Label(session.StatusMessage, _mutedStyle);
            }

            bool steamHost = session.IsHost && session.Transport == session.SteamTransport;
            if (!session.HasOpenSession)
            {
                if (GUILayout.Button("Host & invite friend", _buttonStyle))
                {
                    HostAndInvite();
                }
            }
            else
            {
                if (steamHost && GUILayout.Button("Invite friend", _buttonStyle))
                {
                    session.OpenSteamInviteOverlay();
                }
                if (session.IsActive && Level.Current != null && GUILayout.Button("Unstick characters", _buttonStyle))
                {
                    CoopHead.Plugin.Sync.PlayerSyncController.Instance?.UnstickPlayersNow();
                    Flash("Characters unstuck.");
                }
                if (session.IsActive && session.IsHost && GUILayout.Button("Resync save", _buttonStyle))
                {
                    SaveSyncManager.Instance?.SendFullSaveToGuest();
                }
                if (GUILayout.Button(session.IsTransportConnected ? "Disconnect" : "Cancel", _buttonStyle))
                {
                    session.Disconnect("Closed by user");
                }
            }

            GUILayout.Space(4f);
            _showAdvanced = GUILayout.Toggle(_showAdvanced, _showAdvanced ? " Advanced ▾" : " Advanced ▸", _mutedStyle);
            if (_showAdvanced)
            {
                DrawAdvanced(session);
            }
        }

        private void DrawAdvanced(CoopSessionManager session)
        {
            if (session.HasOpenSession)
            {
                string code = session.Transport != null ? session.Transport.LobbyCode : string.Empty;
                if (!string.IsNullOrEmpty(code))
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Lobby " + code, _mutedStyle);
                    if (GUILayout.Button("Copy", _buttonStyle, GUILayout.Width(50f)))
                    {
                        GUIUtility.systemCopyBuffer = code;
                        Flash("Lobby code copied.");
                    }
                    GUILayout.EndHorizontal();
                }
                return;
            }

            GUILayout.Label("Join with a lobby code:", _mutedStyle);
            GUILayout.BeginHorizontal();
            _joinLobbyInput = GUILayout.TextField(_joinLobbyInput, GUILayout.Width(170f));
            if (GUILayout.Button("Join", _buttonStyle))
            {
                session.JoinSteamLobby(_joinLobbyInput.Trim());
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Local UDP host", _buttonStyle))
            {
                session.StartLocalUdp(true);
            }
            if (GUILayout.Button("Local UDP join", _buttonStyle))
            {
                session.StartLocalUdp(false);
            }
            GUILayout.EndHorizontal();
        }
    }
}
