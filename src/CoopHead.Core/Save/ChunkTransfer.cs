using System;
using System.Collections.Generic;
using System.Text;

namespace CoopHead.Core.Save
{
    public sealed class ChunkTransferBuilder
    {
        public static List<byte[]> SplitString(string payload, int maxChunkBytes)
        {
            byte[] raw = Encoding.UTF8.GetBytes(payload ?? string.Empty);
            List<byte[]> chunks = new List<byte[]>();
            if (raw.Length == 0)
            {
                chunks.Add(new byte[0]);
                return chunks;
            }

            int offset = 0;
            while (offset < raw.Length)
            {
                int len = Math.Min(maxChunkBytes, raw.Length - offset);
                byte[] chunk = new byte[len];
                Buffer.BlockCopy(raw, offset, chunk, 0, len);
                chunks.Add(chunk);
                offset += len;
            }
            return chunks;
        }
    }

    public sealed class ChunkAssembler
    {
        private readonly Dictionary<int, byte[]> _chunks = new Dictionary<int, byte[]>();
        private int _expectedCount = -1;
        private int _transferId = -1;

        public void Reset(int transferId, int expectedCount)
        {
            _transferId = transferId;
            _expectedCount = expectedCount;
            _chunks.Clear();
        }

        public bool AddChunk(int transferId, int index, int totalCount, byte[] data, out string completedText)
        {
            if (transferId != _transferId || totalCount != _expectedCount)
            {
                Reset(transferId, totalCount);
            }

            _chunks[index] = data ?? new byte[0];
            if (_chunks.Count < _expectedCount)
            {
                completedText = null;
                return false;
            }

            int totalBytes = 0;
            for (int i = 0; i < _expectedCount; i++)
            {
                if (!_chunks.TryGetValue(i, out byte[] part))
                {
                    completedText = null;
                    return false;
                }
                totalBytes += part.Length;
            }

            byte[] merged = new byte[totalBytes];
            int offset = 0;
            for (int i = 0; i < _expectedCount; i++)
            {
                byte[] part = _chunks[i];
                Buffer.BlockCopy(part, 0, merged, offset, part.Length);
                offset += part.Length;
            }

            completedText = Encoding.UTF8.GetString(merged);
            _chunks.Clear();
            return true;
        }
    }

    /// <summary>
    /// Per-player shop wallets, matching vanilla Cuphead co-op: only the buyer pays and only the buyer
    /// unlocks the item. Mirrors PlayerData.PlayerInventory.Buy so both peers apply a purchase identically.
    /// </summary>
    public static class ShopWalletRules
    {
        public static bool TryPurchase(IList<int> buyerUnlocks, ref int buyerMoney, int itemId, int cost)
        {
            if (buyerUnlocks.Contains(itemId) || buyerMoney < cost)
            {
                return false;
            }
            buyerMoney -= cost;
            buyerUnlocks.Add(itemId);
            return true;
        }
    }
}
