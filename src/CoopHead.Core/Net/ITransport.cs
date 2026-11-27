using System;

namespace CoopHead.Core.Net
{
    public interface ITransport : IDisposable
    {
        bool IsHost { get; }
        bool IsConnected { get; }
        ulong LocalPeerId { get; }
        ulong RemotePeerId { get; }
        string StatusText { get; }
        string LobbyCode { get; }

        void Host(string metadata);
        void Join(string target);
        void Disconnect();
        void Send(PacketType type, byte[] payload, SendMode mode);
        void Poll(Action<PacketType, PacketReader> onPacket);
    }
}
