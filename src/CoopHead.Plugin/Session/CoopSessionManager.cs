using System;
using System.Collections.Generic;
using BepInEx.Logging;
using CoopHead.Core.Net;
using CoopHead.Core.Sync;
using CoopHead.Plugin.Net;
using Steamworks;
using UnityEngine;

namespace CoopHead.Plugin.Session
{
    public sealed class CoopSessionManager : MonoBehaviour
    {
        private const float PingIntervalSec = 1.0f;

        private readonly Dictionary<PacketType, Action<PacketReader>> _handlers = new Dictionary<PacketType, Action<PacketReader>>();

        private ITransport _transport;
        private SteamP2PTransport _steamTransport;
        private float _nextPingTime;
        private float _nextHandshakeRetryTime;
        private bool _handshakeComplete;
        private bool _sentHandshake;
        private string _lastBannerMessage = string.Empty;
        private string _pendingConnectLobbyId = string.Empty;

        public static CoopSessionManager Instance { get; private set; }
        public ManualLogSource Log { get; private set; }

        public ITransport Transport => _transport;
        public SteamP2PTransport SteamTransport => _steamTransport;
        public bool IsTransportConnected => _transport != null && _transport.IsConnected;
        public bool HasOpenSession => IsTransportConnected || (_transport == _steamTransport && _steamTransport.IsLobbyOpenOrPending);
        public bool IsActive => IsTransportConnected && _handshakeComplete;
        public bool IsHost => _transport != null && _transport.IsHost;
        public PlayerId LocalPlayerId => IsHost ? PlayerId.PlayerOne : PlayerId.PlayerTwo;
        public PlayerId RemotePlayerId => IsHost ? PlayerId.PlayerTwo : PlayerId.PlayerOne;
        public int PingMs { get; private set; }
        public bool EndedSessionWasGuest { get; private set; }
        public string PartnerName { get; private set; } = string.Empty;
        public string StatusMessage => !string.IsNullOrEmpty(_lastBannerMessage)
            ? _lastBannerMessage
            : (_transport != null ? _transport.StatusText : "Offline");

        /// <summary>This plugin's release version (stamped by the release scripts); "0.1.0" for dev builds.</summary>
        public static readonly string LocalModVersion = ReadLocalModVersion();
        /// <summary>Last Steam lobby we tried to join (from an invite or a code), to rejoin after an update.</summary>
        public string LastJoinedLobbyCode { get; private set; } = string.Empty;

        /// <summary>(partnerName, partnerModVersion, lobbyToRejoin) when the partner runs a different release.</summary>
        public event Action<string, string, string> OnModVersionMismatch;
        public event Action OnHandshakeCompleted;

        private static string ReadLocalModVersion()
        {
            object[] attrs = typeof(CoopSessionManager).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
            if (attrs.Length > 0)
            {
                return ModVersion.Normalize(((System.Reflection.AssemblyInformationalVersionAttribute)attrs[0]).InformationalVersion);
            }
            System.Version v = typeof(CoopSessionManager).Assembly.GetName().Version;
            return v.Major + "." + v.Minor + "." + v.Build;
        }
        public event Action<string> OnSessionEnded;

        public void Initialize(ManualLogSource log)
        {
            Instance = this;
            Log = log;
            _steamTransport = new SteamP2PTransport(log);
            _steamTransport.OnJoinInitiated += OnSteamJoinInitiated;
            _steamTransport.OnPeerReady += OnTransportConnected;
            _steamTransport.OnDisconnectedWithReason += HandleTransportDisconnect;

            RegisterHandler(PacketType.Handshake, HandleHandshake);
            RegisterHandler(PacketType.HandshakeAck, HandleHandshakeAck);
            RegisterHandler(PacketType.Ping, HandlePing);
            RegisterHandler(PacketType.Pong, HandlePong);
            RegisterHandler(PacketType.Disconnect, HandleRemoteDisconnect);

            TryAutoLaunchFromArgs();
        }

        public void RegisterHandler(PacketType type, Action<PacketReader> handler)
        {
            _handlers[type] = handler;
        }

        public void HostSteamLobby()
        {
            SwitchToTransport(_steamTransport);
            _lastBannerMessage = string.Empty;
            _steamTransport.Host("cuphead");
        }

        public void JoinSteamLobby(string lobbyCode)
        {
            SwitchToTransport(_steamTransport);
            _lastBannerMessage = string.Empty;
            LastJoinedLobbyCode = lobbyCode ?? string.Empty;
            _steamTransport.Join(lobbyCode);
        }

        public void OpenSteamInviteOverlay()
        {
            _steamTransport?.OpenInviteOverlay();
        }

        public void StartLocalUdp(bool isHost, int hostPort = 27055, int guestPort = 27056)
        {
            int localPort = isHost ? hostPort : guestPort;
            int remotePort = isHost ? guestPort : hostPort;
            LocalUdpTransport udp = new LocalUdpTransport(isHost, localPort, remotePort);
            SwitchToTransport(udp);
            _lastBannerMessage = string.Empty;
            if (isHost)
            {
                udp.Host("local");
            }
            else
            {
                udp.Join("127.0.0.1");
            }
            OnTransportConnected();
        }

        public void Disconnect(string reason = "Disconnected")
        {
            if (_transport != null && _transport.IsConnected)
            {
                PacketWriter w = new PacketWriter(32);
                w.WriteString(reason ?? "Disconnected");
                _transport.Send(PacketType.Disconnect, w.ToArray(), SendMode.Reliable);
                _transport.Disconnect();
            }

            EndSession(reason ?? string.Empty, onlyIfActive: true);
        }

        public void Send(PacketType type, PacketWriter writer, SendMode mode = SendMode.Reliable)
        {
            SendBytes(type, writer != null ? writer.ToArray() : null, mode);
        }

        public void SendBytes(PacketType type, byte[] payload, SendMode mode = SendMode.Reliable)
        {
            if (!IsTransportConnected)
            {
                return;
            }
            if (IsSceneScoped(type))
            {
                payload = PrefixTransitionId(Fence.Current, payload);
            }
            _transport.Send(type, payload, mode);
        }

        // ---- Transition fencing (docs/SYNC_CONTRACT.md 4.1) ----
        // Every scene/gameplay packet (IDs 20-49) starts with the sender's transitionId. The router drops
        // packets from another scene here, so no controller ever applies a late "ready", pause, confirm or
        // hit from the previous scene. The host starts a new id per SceneTransitionExecute; the guest adopts it.

        /// <summary>Scene epoch shared with SceneCoordinator.</summary>
        public TransitionFence Fence { get; } = new TransitionFence();

        public static bool IsSceneScoped(PacketType type) => SceneFraming.IsSceneScoped(type);

        private static byte[] PrefixTransitionId(uint transitionId, byte[] payload) => SceneFraming.Prefix(transitionId, payload);

        private int _droppedLoggedFor = -1;

        /// <summary>Reads the transitionId header and decides whether the packet belongs to this scene.</summary>
        private bool PassesFence(PacketType type, PacketReader reader)
        {
            if (!IsSceneScoped(type))
            {
                return true;
            }
            uint transitionId = reader.ReadUInt32();
            if (type == PacketType.SceneTransitionExecute && !IsHost)
            {
                // The host's new scene: from now on only packets of this transition are current.
                Fence.Adopt(transitionId);
                return true;
            }
            if (Fence.Accept(transitionId))
            {
                return true;
            }
            if (_droppedLoggedFor != (int)Fence.Current)
            {
                _droppedLoggedFor = (int)Fence.Current;
                Log?.LogInfo("Dropping " + type + " from transition " + transitionId + " (current " + Fence.Current + ").");
            }
            return false;
        }

        // Cuphead sets Application.targetFrameRate = 60, but with V-Sync on Unity ignores it and follows the
        // monitor: a 240 Hz guest ran ~4x more frames than a 60 Hz host. Per-frame logic and the shared
        // Random state then drift apart, so the bosses diverge. While a session is active both run at 60 FPS.
        private const int CoopFrameRate = 60;
        private int _savedVSyncCount = -1;

        private void EnforceCoopFrameRate()
        {
            if (IsActive)
            {
                if (QualitySettings.vSyncCount != 0)
                {
                    if (_savedVSyncCount < 0)
                    {
                        _savedVSyncCount = QualitySettings.vSyncCount;
                        Log?.LogInfo("Co-op: V-Sync off and frame rate locked to " + CoopFrameRate + " FPS for the session.");
                    }
                    QualitySettings.vSyncCount = 0;
                }
                if (Application.targetFrameRate != CoopFrameRate)
                {
                    Application.targetFrameRate = CoopFrameRate;
                }
            }
            else if (_savedVSyncCount >= 0)
            {
                QualitySettings.vSyncCount = _savedVSyncCount;
                _savedVSyncCount = -1;
            }
        }

        private void Update()
        {
            EnforceCoopFrameRate();

            // Keep Steam callbacks alive for incoming lobby invites even while idle.
            if (GameAccess.IsSteamInitialized())
            {
                _steamTransport?.EnsureCallbacks();
                if (!string.IsNullOrEmpty(_pendingConnectLobbyId) && _transport == null)
                {
                    string lobby = _pendingConnectLobbyId;
                    _pendingConnectLobbyId = string.Empty;
                    JoinSteamLobby(lobby);
                }
            }

            if (_transport == null)
            {
                return;
            }

            _transport.Poll(DispatchPacket);

            if (_transport.IsConnected && !_handshakeComplete)
            {
                if (!_sentHandshake || Time.realtimeSinceStartup >= _nextHandshakeRetryTime)
                {
                    SendHandshake();
                }
            }

            if (IsActive && Time.realtimeSinceStartup >= _nextPingTime)
            {
                _nextPingTime = Time.realtimeSinceStartup + PingIntervalSec;
                PacketWriter w = new PacketWriter(8);
                w.WriteSingle(Time.realtimeSinceStartup);
                Send(PacketType.Ping, w, SendMode.Unreliable);
            }
        }

        private void OnApplicationQuit()
        {
            Disconnect("Partner closed game");
        }

        private void OnDestroy()
        {
            Disconnect("Session shutting down");
            _transport?.Dispose();
            if (_steamTransport != null && _steamTransport != _transport)
            {
                _steamTransport.Dispose();
            }
        }

        private void SwitchToTransport(ITransport next)
        {
            if (_transport != null && _transport != next)
            {
                _transport.Disconnect();
                if (_transport != _steamTransport)
                {
                    _transport.Dispose();
                }
            }
            _transport = next;
            _handshakeComplete = false;
            _sentHandshake = false;
            PingMs = 0;
            PartnerName = string.Empty;
        }

        private void OnSteamJoinInitiated()
        {
            SwitchToTransport(_steamTransport);
            _lastBannerMessage = string.Empty;
            Log?.LogInfo("CoopSessionManager switched to SteamP2PTransport from Steam overlay invite.");
        }

        private void OnTransportConnected()
        {
            if (_transport == null)
            {
                SwitchToTransport(_steamTransport);
                _lastBannerMessage = string.Empty;
            }
            _handshakeComplete = false;
            _sentHandshake = false;
            SendHandshake();
        }

        private void SendHandshake()
        {
            if (!IsTransportConnected)
            {
                return;
            }

            if (IsHost && !HostAcceptsGuests())
            {
                RejectJoin(string.Empty);
                return;
            }

            _sentHandshake = true;
            _nextHandshakeRetryTime = Time.realtimeSinceStartup + 0.75f;
            string myName = LocalName;
            PacketWriter w = new PacketWriter(64);
            w.WriteUInt16(CoopProtocol.Version);
            w.WriteBool(IsHost);
            w.WriteString(myName);
            w.WriteString(LocalModVersion);
            Log?.LogInfo("Sending Handshake (IsHost=" + IsHost + ", Name=" + myName + ")");
            _transport.Send(PacketType.Handshake, w.ToArray(), SendMode.Reliable);
        }

        private string LocalName => GameAccess.IsSteamInitialized() ? SteamFriends.GetPersonaName() : (IsHost ? "LocalHost" : "LocalGuest");

        // ---- Joining only from the host's menus (docs/SYNC_CONTRACT.md D10) ----

        /// <summary>(message) when a join was refused: on the guest, why; on the host, that someone tried.</summary>
        public event Action<string> OnJoinRejected;

        /// <summary>A guest can only join while the host is on the title screen or slot select (no join-in-progress).</summary>
        private static bool HostAcceptsGuests()
        {
            return Sync.SceneCoordinator.IsMenuScene(SceneLoader.SceneName) && !SceneLoader.CurrentlyLoading;
        }

        private const string HostInGameMessage = "The host is already playing. Ask them to go back to the title screen, then join again.";

        private void RejectJoin(string guestName)
        {
            Log?.LogInfo("Refusing " + (string.IsNullOrEmpty(guestName) ? "a guest" : guestName) + ": host is in " + SceneLoader.SceneName + " (joins only from the title/slot select).");
            PacketWriter ack = new PacketWriter(64);
            ack.WriteUInt16(CoopProtocol.Version);
            ack.WriteString(LocalName);
            ack.WriteString(LocalModVersion);
            ack.WriteByte((byte)HandshakeRejectReason.HostInGame);
            _transport.Send(PacketType.HandshakeAck, ack.ToArray(), SendMode.Reliable);
            OnJoinRejected?.Invoke((string.IsNullOrEmpty(guestName) ? "A friend" : guestName)
                + " tried to join. Go back to the title screen to play together.");
            // The Disconnect reason carries the same message in case the Ack doesn't make it before the close.
            Disconnect(HostInGameMessage);
        }

        private void DispatchPacket(PacketType type, PacketReader reader)
        {
            if (!PassesFence(type, reader))
            {
                return;
            }
            if (_handlers.TryGetValue(type, out Action<PacketReader> handler))
            {
                try
                {
                    handler(reader);
                }
                catch (Exception ex)
                {
                    Log?.LogError("Error handling packet " + type + ": " + ex);
                }
            }
        }

        private void HandleHandshake(PacketReader reader)
        {
            ushort remoteVer = reader.ReadUInt16();
            bool remoteIsHost = reader.ReadBool();
            string remoteName = reader.ReadString() ?? "Partner";

            if (remoteVer != CoopProtocol.Version)
            {
                Disconnect("Version mismatch (remote v" + remoteVer + ", local v" + CoopProtocol.Version + ")");
                return;
            }

            if (remoteIsHost == IsHost)
            {
                Disconnect("Role conflict: both peers configured as " + (IsHost ? "Host" : "Guest"));
                return;
            }

            string remoteMod = reader.Remaining > 0 ? reader.ReadString() : string.Empty;
            if (!CheckModVersion(remoteName, remoteMod))
            {
                return;
            }
            if (IsHost && !HostAcceptsGuests())
            {
                RejectJoin(remoteName);
                return;
            }

            PartnerName = remoteName;
            PacketWriter ack = new PacketWriter(64);
            ack.WriteUInt16(CoopProtocol.Version);
            ack.WriteString(LocalName);
            ack.WriteString(LocalModVersion);
            ack.WriteByte((byte)HandshakeRejectReason.None);
            Send(PacketType.HandshakeAck, ack, SendMode.Reliable);

            CompleteHandshake();
        }

        private void HandleHandshakeAck(PacketReader reader)
        {
            ushort remoteVer = reader.ReadUInt16();
            string remoteName = reader.ReadString() ?? "Partner";
            if (remoteVer != CoopProtocol.Version)
            {
                Disconnect("Version mismatch");
                return;
            }
            string remoteMod = reader.Remaining > 0 ? reader.ReadString() : string.Empty;
            HandshakeRejectReason rejected = reader.Remaining > 0 ? (HandshakeRejectReason)reader.ReadByte() : HandshakeRejectReason.None;
            if (rejected == HandshakeRejectReason.HostInGame)
            {
                Log?.LogInfo(remoteName + " refused the join: the host is already in a game.");
                OnJoinRejected?.Invoke(HostInGameMessage);
                HandleTransportDisconnect(HostInGameMessage);
                return;
            }
            if (!CheckModVersion(remoteName, remoteMod))
            {
                return;
            }
            PartnerName = remoteName;
            CompleteHandshake();
        }

        /// <summary>
        /// The protocol number only changes when packets change, so two different CoopHead releases could
        /// still connect (e.g. 0.1.4 with 0.1.5) and play with different fixes. Release builds must match.
        /// </summary>
        private bool CheckModVersion(string remoteName, string remoteMod)
        {
            if (ModVersion.AreCompatible(LocalModVersion, remoteMod))
            {
                if (!ModVersion.IsDevBuild(LocalModVersion) && ModVersion.IsDevBuild(remoteMod))
                {
                    Log?.LogWarning("Partner is running a dev build of CoopHead (" + remoteMod + ").");
                }
                return true;
            }

            string lobby = _transport != null && !string.IsNullOrEmpty(_transport.LobbyCode) ? _transport.LobbyCode : LastJoinedLobbyCode;
            Log?.LogWarning("CoopHead version mismatch: local " + LocalModVersion + ", " + remoteName + " " + remoteMod);
            OnModVersionMismatch?.Invoke(remoteName, remoteMod, IsHost ? string.Empty : lobby);
            Disconnect("CoopHead version mismatch: you have " + LocalModVersion + ", " + remoteName + " has " + remoteMod);
            return false;
        }

        private void CompleteHandshake()
        {
            if (_handshakeComplete)
            {
                return;
            }
            _handshakeComplete = true;
            Fence.Reset(); // sessions start in the menus, before the first transition (D10)
            _lastBannerMessage = "Connected (" + LocalPlayerId + ") with " + PartnerName;
            Log?.LogInfo("CoopHead handshake complete: " + _lastBannerMessage);
            OnHandshakeCompleted?.Invoke();
        }

        private void HandlePing(PacketReader reader)
        {
            float sentAt = reader.ReadSingle();
            PacketWriter pong = new PacketWriter(8);
            pong.WriteSingle(sentAt);
            Send(PacketType.Pong, pong, SendMode.Unreliable);
        }

        private void HandlePong(PacketReader reader)
        {
            float sentAt = reader.ReadSingle();
            float rttMs = Mathf.Max(0f, (Time.realtimeSinceStartup - sentAt) * 1000f);
            PingMs = Mathf.RoundToInt(rttMs);
        }

        private void HandleRemoteDisconnect(PacketReader reader)
        {
            string reason = reader.ReadString();
            HandleTransportDisconnect(string.IsNullOrEmpty(reason) ? "Partner disconnected" : reason);
        }

        private void HandleTransportDisconnect(string reason)
        {
            _transport?.Disconnect();
            EndSession(reason, onlyIfActive: false);
        }

        private void EndSession(string reason, bool onlyIfActive)
        {
            bool wasActive = _handshakeComplete || IsTransportConnected;
            // Read by OnSessionEnded handlers: a guest that was really playing goes back to the title screen.
            EndedSessionWasGuest = _handshakeComplete && _transport != null && !_transport.IsHost;
            _handshakeComplete = false;
            _sentHandshake = false;
            PingMs = 0;
            PartnerName = string.Empty;
            _lastBannerMessage = reason ?? string.Empty;
            Fence.Reset();

            if (!onlyIfActive || wasActive)
            {
                OnSessionEnded?.Invoke(_lastBannerMessage);
                CoopHead.Plugin.Patches.PlayerManagerPatches.RestoreSinglePlayerInput();
            }
        }

        private static string PendingLobbyFile => System.IO.Path.Combine(
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoopHead"),
            "pending-lobby.txt");

        /// <summary>Saved by "Update now" so the game, restarted by the launcher, rejoins the same invite.</summary>
        public static void WritePendingLobby(string lobby)
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PendingLobbyFile));
                System.IO.File.WriteAllText(PendingLobbyFile, lobby);
            }
            catch
            {
                // Best effort: the player can accept the invite again.
            }
        }

        /// <summary>Reads and deletes the pending lobby, ignoring ones older than 10 minutes.</summary>
        private static string TakePendingLobby()
        {
            try
            {
                if (!System.IO.File.Exists(PendingLobbyFile))
                {
                    return string.Empty;
                }
                bool fresh = (DateTime.Now - System.IO.File.GetLastWriteTime(PendingLobbyFile)).TotalMinutes < 10;
                string lobby = System.IO.File.ReadAllText(PendingLobbyFile).Trim();
                System.IO.File.Delete(PendingLobbyFile);
                return fresh ? lobby : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private void TryAutoLaunchFromArgs()
        {
            string[] args = Environment.GetCommandLineArgs();
            string role = null;
            int hostPort = 27055;
            int guestPort = 27056;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.StartsWith("--coop-role=", StringComparison.OrdinalIgnoreCase))
                {
                    role = arg.Substring("--coop-role=".Length).Trim().ToLowerInvariant();
                }
                else if (arg.StartsWith("--coop-host-port=", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(arg.Substring("--coop-host-port=".Length), out hostPort);
                }
                else if (arg.StartsWith("--coop-guest-port=", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(arg.Substring("--coop-guest-port=".Length), out guestPort);
                }
                else if (string.Equals(arg, "+connect_lobby", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    _pendingConnectLobbyId = args[i + 1];
                }
            }

            if (string.IsNullOrEmpty(_pendingConnectLobbyId))
            {
                _pendingConnectLobbyId = TakePendingLobby();
                if (!string.IsNullOrEmpty(_pendingConnectLobbyId))
                {
                    Log?.LogInfo("Rejoining lobby " + _pendingConnectLobbyId + " after the update restart.");
                }
            }

            if (role == "host")
            {
                StartLocalUdp(true, hostPort, guestPort);
            }
            else if (role == "guest")
            {
                StartLocalUdp(false, hostPort, guestPort);
            }
        }
    }
}
