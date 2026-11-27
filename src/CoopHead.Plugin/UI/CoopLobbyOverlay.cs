using CoopHead.Plugin.Save;
using CoopHead.Plugin.Session;
using UnityEngine;

namespace CoopHead.Plugin.UI
{
    public sealed class CoopLobbyOverlay : MonoBehaviour
    {
        private bool _visible = true;
        private string _joinLobbyInput = string.Empty;
        private Rect _windowRect = new Rect(18f, 18f, 340f, 330f);
        private bool _showDevUdp;

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F9))
            {
                _visible = !_visible;
            }
        }

        private void OnGUI()
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                return;
            }

            if (!_visible)
            {
                if (session.IsActive)
                {
                    GUI.Box(new Rect(10f, 10f, 225f, 24f), "CoopHead [F9] | " + session.LocalPlayerId + " | " + session.PingMs + "ms");
                }
                else
                {
                    GUI.Box(new Rect(10f, 10f, 155f, 24f), "CoopHead [F9] Menu");
                }
                return;
            }

            _windowRect = GUILayout.Window(94021, _windowRect, DrawWindow, "CoopHead P2P (F9 Toggle)");
        }

        private void DrawWindow(int id)
        {
            CoopSessionManager session = CoopSessionManager.Instance;
            GUILayout.Label("Status: " + session.StatusMessage);

            if (session.IsActive)
            {
                GUILayout.Label("Role: " + session.LocalPlayerId + (session.IsHost ? " (Host)" : " (Guest)"));
                GUILayout.Label("Partner: " + session.PartnerName + " (" + session.PingMs + " ms)");
                if (!session.IsHost && SaveSyncManager.Instance != null)
                {
                    GUILayout.Label("Save Sync: " + (SaveSyncManager.Instance.HasReceivedHostSave ? "Synced (Mirror)" : "Waiting for Host save..."));
                }
            }

            GUILayout.Space(6f);

            if (!session.HasOpenSession)
            {
                if (GUILayout.Button("Host Steam P2P Lobby"))
                {
                    session.HostSteamLobby();
                }

                GUILayout.BeginHorizontal();
                _joinLobbyInput = GUILayout.TextField(_joinLobbyInput, GUILayout.Width(210f));
                if (GUILayout.Button("Join ID"))
                {
                    session.JoinSteamLobby(_joinLobbyInput);
                }
                GUILayout.EndHorizontal();

                GUILayout.Space(4f);
                _showDevUdp = GUILayout.Toggle(_showDevUdp, "Dev Local UDP (127.0.0.1)");
                if (_showDevUdp)
                {
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Host Local"))
                    {
                        session.StartLocalUdp(true);
                    }
                    if (GUILayout.Button("Join Local"))
                    {
                        session.StartLocalUdp(false);
                    }
                    GUILayout.EndHorizontal();
                }
            }
            else
            {
                string code = session.Transport != null ? session.Transport.LobbyCode : string.Empty;
                if (!string.IsNullOrEmpty(code))
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Lobby:", GUILayout.Width(45f));
                    GUILayout.TextField(code);
                    if (GUILayout.Button("Copy", GUILayout.Width(50f)))
                    {
                        GUIUtility.systemCopyBuffer = code;
                    }
                    GUILayout.EndHorizontal();
                }

                if (session.IsHost && session.Transport == session.SteamTransport && !string.IsNullOrEmpty(code))
                {
                    if (GUILayout.Button("Invite Friend (Steam Overlay)"))
                    {
                        session.OpenSteamInviteOverlay();
                    }
                    if (session.IsActive && GUILayout.Button("Resync Save to Guest"))
                    {
                        SaveSyncManager.Instance?.SendFullSaveToGuest();
                    }
                }

                if (GUILayout.Button(session.IsTransportConnected ? "Disconnect" : "Cancel / Close Lobby"))
                {
                    session.Disconnect("Closed by user");
                }
            }

            GUILayout.Label("Log: BepInEx\\LogOutput.log");
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 24f));
        }
    }
}
