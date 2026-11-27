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
    /// Enforces CoopHead's shared-unlock + shared-purse invariant cleanly in tests and plugin code.
    /// </summary>
    public static class SharedWalletRules
    {
        public static void ApplySharedPurchase(
            IList<int> buyerUnlocks,
            IList<int> partnerUnlocks,
            int itemId,
            ref int buyerMoney,
            ref int partnerMoney,
            int cost)
        {
            if (!buyerUnlocks.Contains(itemId))
            {
                buyerUnlocks.Add(itemId);
            }
            if (!partnerUnlocks.Contains(itemId))
            {
                partnerUnlocks.Add(itemId);
            }

            buyerMoney = Math.Max(0, buyerMoney - cost);
            partnerMoney = Math.Max(0, partnerMoney - cost);
        }
    }
}
