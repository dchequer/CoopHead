using System;
using CoopHead.Core.Net;

namespace CoopHead.Core.Sync
{
    /// <summary>
    /// Wire framing for scene-scoped packets (docs/SYNC_CONTRACT.md section 8): every packet with an ID in
    /// 20-49 starts with the sender's uint transitionId (little endian), read by the router before dispatch.
    /// </summary>
    public static class SceneFraming
    {
        public static bool IsSceneScoped(PacketType type)
        {
            byte id = (byte)type;
            return id >= 20 && id <= 49;
        }

        /// <summary>Returns a new payload: transitionId (4 bytes, little endian) followed by <paramref name="payload"/>.</summary>
        public static byte[] Prefix(uint transitionId, byte[] payload)
        {
            int length = payload != null ? payload.Length : 0;
            byte[] framed = new byte[4 + length];
            framed[0] = (byte)transitionId;
            framed[1] = (byte)(transitionId >> 8);
            framed[2] = (byte)(transitionId >> 16);
            framed[3] = (byte)(transitionId >> 24);
            if (length > 0)
            {
                Buffer.BlockCopy(payload, 0, framed, 4, length);
            }
            return framed;
        }
    }
}
