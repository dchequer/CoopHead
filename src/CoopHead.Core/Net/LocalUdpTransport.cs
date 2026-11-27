using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace CoopHead.Core.Net
{
    /// <summary>
    /// Loopback / LAN UDP transport implementing lightweight sequence/ACK reliability
    /// for single-PC dual-window testing without Steam P2P.
    /// </summary>
    public sealed class LocalUdpTransport : ITransport
    {
        private const ushort Magic = 0x4348; // "CH"
        private const byte FlagUnreliable = 0;
        private const byte FlagReliable = 1;
        private const byte FlagAckOnly = 2;
        private const long RetransmitIntervalMs = 50;
        private const int MaxInboundBuffer = 65536;

        private sealed class PendingReliable
        {
            public uint Seq;
            public byte[] Frame;
            public long LastSentMs;
        }

        private readonly int _localPort;
        private readonly int _remotePort;
        private readonly string _remoteHost;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Queue<PendingReliable> _unacked = new Queue<PendingReliable>();
        private readonly Dictionary<uint, byte[]> _outOfOrderReliable = new Dictionary<uint, byte[]>();

        private UdpClient _udp;
        private IPEndPoint _remoteEndPoint;
        private uint _nextOutboundReliableSeq = 1;
        private uint _nextExpectedInboundReliableSeq = 1;
        private double _simulatedDropRate;
        private readonly Random _dropRng = new Random(1337);

        public LocalUdpTransport(bool isHost, int localPort, int remotePort, string remoteHost = "127.0.0.1")
        {
            IsHost = isHost;
            _localPort = localPort;
            _remotePort = remotePort;
            _remoteHost = remoteHost;
            LocalPeerId = isHost ? 1UL : 2UL;
            RemotePeerId = isHost ? 2UL : 1UL;
            StatusText = "Idle (Local UDP)";
        }

        public bool IsHost { get; private set; }
        public bool IsConnected { get; private set; }
        public ulong LocalPeerId { get; private set; }
        public ulong RemotePeerId { get; private set; }
        public string StatusText { get; private set; }
        public string LobbyCode => string.Format("{0}:{1}", _remoteHost, _localPort);

        /// <summary>
        /// Optional packet loss injection (0.0 to 1.0) for automated tests.
        /// </summary>
        public double SimulatedDropRate
        {
            get { return _simulatedDropRate; }
            set { _simulatedDropRate = value; }
        }

        public void Host(string metadata)
        {
            OpenSocket();
            IsHost = true;
            LocalPeerId = 1UL;
            RemotePeerId = 2UL;
            IsConnected = true;
            StatusText = string.Format("Hosting Local UDP :{0} -> :{1}", _localPort, _remotePort);
        }

        public void Join(string target)
        {
            OpenSocket();
            IsHost = false;
            LocalPeerId = 2UL;
            RemotePeerId = 1UL;
            IsConnected = true;
            StatusText = string.Format("Connected Local UDP :{0} -> :{1}", _localPort, _remotePort);
        }

        private void OpenSocket()
        {
            CloseSocket();
            _nextOutboundReliableSeq = 1;
            _nextExpectedInboundReliableSeq = 1;
            _unacked.Clear();
            _outOfOrderReliable.Clear();

            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, _localPort));
            _udp.Client.Blocking = false;
            _remoteEndPoint = new IPEndPoint(IPAddress.Parse(_remoteHost), _remotePort);
        }

        public void Disconnect()
        {
            IsConnected = false;
            CloseSocket();
            StatusText = "Disconnected";
        }

        public void Dispose()
        {
            Disconnect();
        }

        private void CloseSocket()
        {
            if (_udp != null)
            {
                try { _udp.Close(); } catch { }
                _udp = null;
            }
        }

        public void Send(PacketType type, byte[] payload, SendMode mode)
        {
            if (!IsConnected || _udp == null)
            {
                return;
            }

            byte[] data = payload ?? new byte[0];
            if (mode == SendMode.Reliable)
            {
                uint seq = _nextOutboundReliableSeq++;
                byte[] frame = EncodeFrame(FlagReliable, seq, (byte)type, data);
                _unacked.Enqueue(new PendingReliable
                {
                    Seq = seq,
                    Frame = frame,
                    LastSentMs = _clock.ElapsedMilliseconds
                });
                TransmitFrame(frame);
            }
            else
            {
                byte[] frame = EncodeFrame(FlagUnreliable, 0, (byte)type, data);
                TransmitFrame(frame);
            }
        }

        public void Poll(Action<PacketType, PacketReader> onPacket)
        {
            if (!IsConnected || _udp == null)
            {
                return;
            }

            long nowMs = _clock.ElapsedMilliseconds;
            foreach (PendingReliable pending in _unacked)
            {
                if (nowMs - pending.LastSentMs >= RetransmitIntervalMs)
                {
                    pending.LastSentMs = nowMs;
                    TransmitFrame(pending.Frame);
                }
            }

            bool sendAck = false;
            while (_udp != null && _udp.Available > 0)
            {
                IPEndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                byte[] raw;
                try
                {
                    raw = _udp.Receive(ref sender);
                }
                catch (SocketException)
                {
                    break;
                }

                if (raw == null || raw.Length < 14 || raw.Length > MaxInboundBuffer)
                {
                    continue;
                }

                PacketReader reader = new PacketReader(raw, 0, raw.Length);
                ushort magic = reader.ReadUInt16();
                if (magic != Magic)
                {
                    continue;
                }

                byte flag = reader.ReadByte();
                uint seq = reader.ReadUInt32();
                uint ackedThrough = reader.ReadUInt32();
                byte pktType = reader.ReadByte();
                ushort len = reader.ReadUInt16();
                if (len > reader.Remaining)
                {
                    continue;
                }

                PruneAcked(ackedThrough);

                if (flag == FlagAckOnly)
                {
                    continue;
                }

                if (flag == FlagUnreliable)
                {
                    if (onPacket != null)
                    {
                        onPacket((PacketType)pktType, new PacketReader(raw, 14, len));
                    }
                    continue;
                }

                if (flag == FlagReliable)
                {
                    sendAck = true;
                    if (seq == _nextExpectedInboundReliableSeq)
                    {
                        DispatchReliable((PacketType)pktType, raw, 14, len, onPacket);
                        _nextExpectedInboundReliableSeq++;
                        while (_outOfOrderReliable.TryGetValue(_nextExpectedInboundReliableSeq, out byte[] buffered))
                        {
                            _outOfOrderReliable.Remove(_nextExpectedInboundReliableSeq);
                            PacketType bufferedType = (PacketType)buffered[0];
                            if (onPacket != null)
                            {
                                onPacket(bufferedType, new PacketReader(buffered, 1, buffered.Length - 1));
                            }
                            _nextExpectedInboundReliableSeq++;
                        }
                    }
                    else if (seq > _nextExpectedInboundReliableSeq && !_outOfOrderReliable.ContainsKey(seq))
                    {
                        byte[] copy = new byte[len + 1];
                        copy[0] = pktType;
                        Buffer.BlockCopy(raw, 14, copy, 1, len);
                        _outOfOrderReliable[seq] = copy;
                    }
                }
            }

            if (sendAck && _udp != null)
            {
                byte[] ackFrame = EncodeFrame(FlagAckOnly, 0, 0, new byte[0]);
                TransmitFrame(ackFrame);
            }
        }

        private void DispatchReliable(PacketType type, byte[] raw, int offset, int len, Action<PacketType, PacketReader> onPacket)
        {
            if (onPacket != null)
            {
                onPacket(type, new PacketReader(raw, offset, len));
            }
        }

        private void PruneAcked(uint ackedThrough)
        {
            while (_unacked.Count > 0 && _unacked.Peek().Seq <= ackedThrough)
            {
                _unacked.Dequeue();
            }
        }

        private byte[] EncodeFrame(byte flag, uint seq, byte packetType, byte[] payload)
        {
            PacketWriter w = new PacketWriter(14 + payload.Length);
            w.WriteUInt16(Magic);
            w.WriteByte(flag);
            w.WriteUInt32(seq);
            w.WriteUInt32(_nextExpectedInboundReliableSeq > 0 ? _nextExpectedInboundReliableSeq - 1 : 0);
            w.WriteByte(packetType);
            w.WriteUInt16((ushort)payload.Length);
            for (int i = 0; i < payload.Length; i++)
            {
                w.WriteByte(payload[i]);
            }
            return w.ToArray();
        }

        private void TransmitFrame(byte[] frame)
        {
            if (_udp == null || _remoteEndPoint == null)
            {
                return;
            }
            if (_simulatedDropRate > 0.0 && _dropRng.NextDouble() < _simulatedDropRate)
            {
                return;
            }
            try
            {
                _udp.Send(frame, frame.Length, _remoteEndPoint);
            }
            catch (SocketException)
            {
            }
        }
    }
}
