using System;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using CoopHead.Core.Net;
using Steamworks;

namespace CoopHead.Plugin.Net
{
    public sealed class SteamP2PTransport : ITransport
    {
        private const int ReliableChannel = 0;
        private const int UnreliableChannel = 1;
        private const string VersionKey = "coophead_ver";
        private const string HostNameKey = "host_name";

        private readonly ManualLogSource _log;
        private readonly byte[] _recvBuffer = new byte[65536];

        private CallResult<LobbyCreated_t> _lobbyCreated;
        private CallResult<LobbyEnter_t> _lobbyEntered;
        private Callback<LobbyChatUpdate_t> _lobbyChatUpdate;
        private Callback<GameLobbyJoinRequested_t> _lobbyJoinRequested;
        private Callback<P2PSessionRequest_t> _p2pSessionRequest;
        private Callback<P2PSessionConnectFail_t> _p2pConnectFail;

        private SteamAPICall_t _pendingCreateLobbyCall = SteamAPICall_t.Invalid;
        private SteamAPICall_t _pendingJoinLobbyCall = SteamAPICall_t.Invalid;
        private CSteamID _lobbyId = CSteamID.Nil;
        private CSteamID _remoteSteamId = CSteamID.Nil;
        private bool _callbacksRegistered;
        private bool _isHost;
        private float _nextP2PDiagTime;
        private bool _isConnected;

        public event Action<string> OnDisconnectedWithReason;
        public event Action OnPeerReady;
        public event Action OnJoinInitiated;

        public SteamP2PTransport(ManualLogSource log)
        {
            _log = log;
            StatusText = "Steam Idle";
            EnsureCallbacks();
        }

        public bool IsHost => _isHost;
        public bool IsConnected => _isConnected;
        public bool IsLobbyOpenOrPending => _lobbyId.IsValid() || _pendingCreateLobbyCall != SteamAPICall_t.Invalid || _pendingJoinLobbyCall != SteamAPICall_t.Invalid;
        public ulong LocalPeerId => GameAccess.IsSteamInitialized() ? SteamUser.GetSteamID().m_SteamID : 0UL;
        public ulong RemotePeerId => _remoteSteamId.m_SteamID;
        public string StatusText { get; private set; }
        public string LobbyCode => _lobbyId.IsValid() ? _lobbyId.m_SteamID.ToString() : string.Empty;
        public string RemotePersonaName { get; private set; } = string.Empty;

        public bool EnsureCallbacks()
        {
            if (_callbacksRegistered)
            {
                return true;
            }
            if (!GameAccess.IsSteamInitialized())
            {
                return false;
            }

            SteamNetworking.AllowP2PPacketRelay(true);
            _lobbyCreated = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            _lobbyEntered = CallResult<LobbyEnter_t>.Create(OnLobbyEntered);
            _lobbyChatUpdate = Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate);
            _lobbyJoinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnGameLobbyJoinRequested);
            _p2pSessionRequest = Callback<P2PSessionRequest_t>.Create(OnP2PSessionRequest);
            _p2pConnectFail = Callback<P2PSessionConnectFail_t>.Create(OnP2PSessionConnectFail);
            _callbacksRegistered = true;
            _log.LogInfo("SteamP2PTransport callbacks registered. SteamID=" + SteamUser.GetSteamID().m_SteamID + ", LoggedOn=" + SteamUser.BLoggedOn());
            return true;
        }

        public void Host(string metadata)
        {
            if (!EnsureCallbacks())
            {
                StatusText = "Steam is not initialized (launch via Steam)";
                _log.LogWarning(StatusText);
                return;
            }

            if (!SteamAPI.IsSteamRunning() || !SteamUser.BLoggedOn())
            {
                StatusText = "Steam offline or not logged on";
                _log.LogWarning(StatusText + " IsSteamRunning=" + SteamAPI.IsSteamRunning() + ", BLoggedOn=" + SteamUser.BLoggedOn());
                return;
            }

            Disconnect();
            _isHost = true;
            StatusText = "Creating Steam lobby...";
            SteamAPICall_t call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, 2);
            _log.LogInfo("SteamMatchmaking.CreateLobby returned handle=" + call.m_SteamAPICall);

            if (call == SteamAPICall_t.Invalid)
            {
                StatusText = "Steam CreateLobby returned invalid handle";
                _log.LogError(StatusText);
                return;
            }

            _pendingCreateLobbyCall = call;
            _lobbyCreated.Set(call, OnLobbyCreated);
        }

        public void Join(string target)
        {
            if (!EnsureCallbacks())
            {
                StatusText = "Steam is not initialized";
                _log.LogWarning(StatusText);
                return;
            }

            if (string.IsNullOrEmpty(target) || !ulong.TryParse(target.Trim(), out ulong rawLobbyId))
            {
                StatusText = "Invalid Steam Lobby ID";
                _log.LogWarning(StatusText + ": " + target);
                return;
            }

            JoinLobbyInternal(new CSteamID(rawLobbyId));
        }

        public void OpenInviteOverlay()
        {
            if (!GameAccess.IsSteamInitialized() || !_lobbyId.IsValid())
            {
                return;
            }
            SteamFriends.ActivateGameOverlayInviteDialog(_lobbyId);
        }

        private void JoinLobbyInternal(CSteamID lobbyId)
        {
            Disconnect();
            _isHost = false;
            _lobbyId = lobbyId;
            StatusText = "Joining Steam lobby...";
            SteamAPICall_t call = SteamMatchmaking.JoinLobby(lobbyId);
            _log.LogInfo("SteamMatchmaking.JoinLobby(" + lobbyId.m_SteamID + ") returned handle=" + call.m_SteamAPICall);

            if (call == SteamAPICall_t.Invalid)
            {
                StatusText = "Steam JoinLobby returned invalid handle";
                _log.LogError(StatusText);
                _lobbyId = CSteamID.Nil;
                return;
            }

            _pendingJoinLobbyCall = call;
            _lobbyEntered.Set(call, OnLobbyEntered);
        }

        public void Disconnect()
        {
            if (_remoteSteamId.IsValid() && GameAccess.IsSteamInitialized())
            {
                SteamNetworking.CloseP2PSessionWithUser(_remoteSteamId);
            }
            if (_lobbyId.IsValid() && GameAccess.IsSteamInitialized())
            {
                SteamMatchmaking.LeaveLobby(_lobbyId);
            }

            _pendingCreateLobbyCall = SteamAPICall_t.Invalid;
            _pendingJoinLobbyCall = SteamAPICall_t.Invalid;
            _lobbyId = CSteamID.Nil;
            _remoteSteamId = CSteamID.Nil;
            _isConnected = false;
            RemotePersonaName = string.Empty;
            StatusText = "Steam Idle";
        }

        public void Dispose()
        {
            Disconnect();
            if (_callbacksRegistered)
            {
                _lobbyCreated?.Cancel();
                _lobbyEntered?.Cancel();
                _lobbyChatUpdate?.Unregister();
                _lobbyJoinRequested?.Unregister();
                _p2pSessionRequest?.Unregister();
                _p2pConnectFail?.Unregister();
                _callbacksRegistered = false;
            }
        }

        public void Send(PacketType type, byte[] payload, SendMode mode)
        {
            if (!_isConnected || !_remoteSteamId.IsValid() || !GameAccess.IsSteamInitialized())
            {
                return;
            }

            int payloadLen = payload != null ? payload.Length : 0;
            byte[] packet = new byte[1 + payloadLen];
            packet[0] = (byte)type;
            if (payloadLen > 0)
            {
                Buffer.BlockCopy(payload, 0, packet, 1, payloadLen);
            }

            EP2PSend sendType = mode == SendMode.Reliable
                ? EP2PSend.k_EP2PSendReliable
                : EP2PSend.k_EP2PSendUnreliableNoDelay;
            int channel = mode == SendMode.Reliable ? ReliableChannel : UnreliableChannel;

            bool sent = SteamNetworking.SendP2PPacket(_remoteSteamId, packet, (uint)packet.Length, sendType, channel);
            if (!sent && mode == SendMode.Reliable)
            {
                _log.LogWarning("SteamNetworking.SendP2PPacket failed for " + type + " to " + _remoteSteamId.m_SteamID);
            }
        }

        public void Poll(Action<PacketType, PacketReader> onPacket)
        {
            if (!GameAccess.IsSteamInitialized())
            {
                return;
            }

            EnsureCallbacks();
            PollPendingSteamCalls();
            PollLobbyMemberFallback();
            LogP2PStateIfWaiting();
            DrainChannel(ReliableChannel, onPacket);
            DrainChannel(UnreliableChannel, onPacket);
        }

        private void LogP2PStateIfWaiting()
        {
            if (!_isConnected || !_remoteSteamId.IsValid())
            {
                return;
            }
            if (UnityEngine.Time.realtimeSinceStartup < _nextP2PDiagTime)
            {
                return;
            }
            _nextP2PDiagTime = UnityEngine.Time.realtimeSinceStartup + 2.0f;
            if (SteamNetworking.GetP2PSessionState(_remoteSteamId, out P2PSessionState_t state))
            {
                if (state.m_bConnecting != 0 && state.m_bConnectionActive == 0)
                {
                    SteamNetworking.AcceptP2PSessionWithUser(_remoteSteamId);
                    _log.LogInfo("P2P connecting to " + _remoteSteamId.m_SteamID + " relay=" + state.m_bUsingRelay + " err=" + state.m_eP2PSessionError);
                }
            }
        }

        private void PollLobbyMemberFallback()
        {
            if (!_lobbyId.IsValid() || _isConnected)
            {
                return;
            }

            int count = SteamMatchmaking.GetNumLobbyMembers(_lobbyId);
            if (count < 2)
            {
                return;
            }

            CSteamID self = SteamUser.GetSteamID();
            for (int i = 0; i < count; i++)
            {
                CSteamID member = SteamMatchmaking.GetLobbyMemberByIndex(_lobbyId, i);
                if (member.IsValid() && member != self)
                {
                    ConnectToPeer(member);
                    break;
                }
            }
        }

        /// <summary>
        /// Direct SteamUtils API-call fallback polling in case Steamworks.NET CallResult
        /// native vtable dispatch is missed on older Unity Mono x64 runtimes.
        /// </summary>
        private void PollPendingSteamCalls()
        {
            if (_pendingCreateLobbyCall != SteamAPICall_t.Invalid)
            {
                if (SteamUtils.IsAPICallCompleted(_pendingCreateLobbyCall, out bool failed))
                {
                    SteamAPICall_t handle = _pendingCreateLobbyCall;
                    _pendingCreateLobbyCall = SteamAPICall_t.Invalid;
                    if (TryReadApiCallResult(handle, LobbyCreated_t.k_iCallback, failed, out LobbyCreated_t result, out bool ioFail))
                    {
                        OnLobbyCreated(result, ioFail);
                    }
                }
            }

            if (_pendingJoinLobbyCall != SteamAPICall_t.Invalid)
            {
                if (SteamUtils.IsAPICallCompleted(_pendingJoinLobbyCall, out bool failed))
                {
                    SteamAPICall_t handle = _pendingJoinLobbyCall;
                    _pendingJoinLobbyCall = SteamAPICall_t.Invalid;
                    if (TryReadApiCallResult(handle, LobbyEnter_t.k_iCallback, failed, out LobbyEnter_t result, out bool ioFail))
                    {
                        OnLobbyEntered(result, ioFail);
                    }
                }
            }
        }

        private bool TryReadApiCallResult<T>(SteamAPICall_t call, int expectedCallbackId, bool completedFailed, out T result, out bool ioFailure) where T : struct
        {
            result = default(T);
            ioFailure = completedFailed;
            if (completedFailed)
            {
                _log.LogWarning("Steam API call failed: " + SteamUtils.GetAPICallFailureReason(call));
                return true;
            }

            int size = Marshal.SizeOf(typeof(T));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                bool ok = SteamUtils.GetAPICallResult(call, buffer, size, expectedCallbackId, out bool callFailed);
                ioFailure = callFailed || !ok;
                if (ok)
                {
                    result = (T)Marshal.PtrToStructure(buffer, typeof(T));
                }
                else
                {
                    _log.LogWarning("SteamUtils.GetAPICallResult returned false, reason=" + SteamUtils.GetAPICallFailureReason(call));
                }
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private void DrainChannel(int channel, Action<PacketType, PacketReader> onPacket)
        {
            while (SteamNetworking.IsP2PPacketAvailable(out uint msgSize, channel))
            {
                if (msgSize == 0 || msgSize > _recvBuffer.Length)
                {
                    byte[] temp = new byte[Math.Max(1U, msgSize)];
                    SteamNetworking.ReadP2PPacket(temp, (uint)temp.Length, out _, out _, channel);
                    continue;
                }

                if (!SteamNetworking.ReadP2PPacket(_recvBuffer, (uint)_recvBuffer.Length, out uint bytesRead, out CSteamID sender, channel))
                {
                    break;
                }

                if (bytesRead < 1)
                {
                    continue;
                }

                if (_remoteSteamId.IsValid() && sender != _remoteSteamId)
                {
                    continue;
                }

                PacketType type = (PacketType)_recvBuffer[0];
                onPacket?.Invoke(type, new PacketReader(_recvBuffer, 1, (int)bytesRead - 1));
            }
        }

        private void OnLobbyCreated(LobbyCreated_t cb, bool ioFailure)
        {
            if (_pendingCreateLobbyCall == SteamAPICall_t.Invalid && _lobbyId.IsValid())
            {
                return;
            }
            _pendingCreateLobbyCall = SteamAPICall_t.Invalid;

            if (ioFailure || cb.m_eResult != EResult.k_EResultOK)
            {
                StatusText = "Failed to create lobby: " + cb.m_eResult + (ioFailure ? " (IO failure)" : string.Empty);
                _log.LogError(StatusText);
                return;
            }

            _lobbyId = new CSteamID(cb.m_ulSteamIDLobby);
            SteamMatchmaking.SetLobbyData(_lobbyId, VersionKey, CoopProtocol.Version.ToString());
            SteamMatchmaking.SetLobbyData(_lobbyId, HostNameKey, SteamFriends.GetPersonaName());
            SteamMatchmaking.SetLobbyJoinable(_lobbyId, true);
            StatusText = "Hosting Lobby (waiting for friend)";
            _log.LogInfo("Created Steam Lobby: " + _lobbyId.m_SteamID);
        }

        private void OnLobbyEntered(LobbyEnter_t cb, bool ioFailure)
        {
            if (_pendingJoinLobbyCall == SteamAPICall_t.Invalid && _isConnected)
            {
                return;
            }
            _pendingJoinLobbyCall = SteamAPICall_t.Invalid;

            if (ioFailure || cb.m_EChatRoomEnterResponse != 1)
            {
                StatusText = "Failed to join lobby (" + cb.m_EChatRoomEnterResponse + ")";
                _log.LogWarning(StatusText);
                _lobbyId = CSteamID.Nil;
                return;
            }

            _lobbyId = new CSteamID(cb.m_ulSteamIDLobby);
            string version = SteamMatchmaking.GetLobbyData(_lobbyId, VersionKey);
            if (!string.IsNullOrEmpty(version) && version != CoopProtocol.Version.ToString())
            {
                Disconnect();
                StatusText = "Version mismatch with Host";
                OnDisconnectedWithReason?.Invoke(StatusText);
                return;
            }

            if (!_isHost)
            {
                CSteamID owner = SteamMatchmaking.GetLobbyOwner(_lobbyId);
                CSteamID self = SteamUser.GetSteamID();
                if (owner.IsValid() && owner != self)
                {
                    ConnectToPeer(owner);
                }
            }
        }

        private void OnLobbyChatUpdate(LobbyChatUpdate_t cb)
        {
            if (!_lobbyId.IsValid() || cb.m_ulSteamIDLobby != _lobbyId.m_SteamID)
            {
                return;
            }

            CSteamID changedUser = new CSteamID(cb.m_ulSteamIDUserChanged);
            CSteamID self = SteamUser.GetSteamID();
            if (changedUser == self)
            {
                return;
            }

            uint state = cb.m_rgfChatMemberStateChange;
            const uint enteredMask = (uint)EChatMemberStateChange.k_EChatMemberStateChangeEntered;
            const uint leftMask = (uint)(
                EChatMemberStateChange.k_EChatMemberStateChangeLeft |
                EChatMemberStateChange.k_EChatMemberStateChangeDisconnected |
                EChatMemberStateChange.k_EChatMemberStateChangeKicked |
                EChatMemberStateChange.k_EChatMemberStateChangeBanned);

            if ((state & enteredMask) != 0)
            {
                ConnectToPeer(changedUser);
            }
            else if ((state & leftMask) != 0 && changedUser == _remoteSteamId)
            {
                Disconnect();
                StatusText = "Partner left lobby";
                OnDisconnectedWithReason?.Invoke(StatusText);
            }
        }

        private void OnGameLobbyJoinRequested(GameLobbyJoinRequested_t cb)
        {
            _log.LogInfo("Steam overlay join requested for lobby " + cb.m_steamIDLobby.m_SteamID);
            OnJoinInitiated?.Invoke();
            JoinLobbyInternal(cb.m_steamIDLobby);
        }

        private void OnP2PSessionRequest(P2PSessionRequest_t cb)
        {
            if (!_lobbyId.IsValid() || !IsMemberInLobby(cb.m_steamIDRemote))
            {
                _log.LogWarning("Rejected P2P session from non-lobby SteamID " + cb.m_steamIDRemote.m_SteamID);
                return;
            }

            SteamNetworking.AcceptP2PSessionWithUser(cb.m_steamIDRemote);
            if (!_isConnected)
            {
                ConnectToPeer(cb.m_steamIDRemote);
            }
        }

        private void OnP2PSessionConnectFail(P2PSessionConnectFail_t cb)
        {
            if (cb.m_steamIDRemote == _remoteSteamId)
            {
                string reason = "Steam P2P connection failed (err " + cb.m_eP2PSessionError + ")";
                _log.LogWarning(reason);
                Disconnect();
                StatusText = reason;
                OnDisconnectedWithReason?.Invoke(reason);
            }
        }

        private void ConnectToPeer(CSteamID peerId)
        {
            _remoteSteamId = peerId;
            _isConnected = true;
            RemotePersonaName = SteamFriends.GetFriendPersonaName(peerId);
            SteamNetworking.AcceptP2PSessionWithUser(peerId);
            StatusText = "Connected to " + RemotePersonaName;
            _log.LogInfo("Steam P2P connected with " + RemotePersonaName + " (" + peerId.m_SteamID + ")");
            OnPeerReady?.Invoke();
        }

        private bool IsMemberInLobby(CSteamID userId)
        {
            if (!_lobbyId.IsValid())
            {
                return false;
            }
            int count = SteamMatchmaking.GetNumLobbyMembers(_lobbyId);
            for (int i = 0; i < count; i++)
            {
                if (SteamMatchmaking.GetLobbyMemberByIndex(_lobbyId, i) == userId)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
