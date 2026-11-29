using System.Collections.Generic;

namespace CoopHead.Core.Sync
{
    /// <summary>
    /// Guest side of BossTargetSelected (packet 44, docs/SYNC_CONTRACT.md 5.2). The host sends every
    /// PlayerManager.GetRandom() result tagged with (transitionId, stateIndex, targetSeq); the guest's puppet
    /// boss consumes them in order instead of rolling its own target.
    ///
    /// Replaces v0.1's single "pending override" bool, which lost targets when two GetRandom() calls happened
    /// back to back. Entries from another transition, or from a boss phase the guest has already left, are
    /// discarded. Gaps in targetSeq, and reads with nothing queued, are counted so the debug view can show
    /// when the guest's boss calls GetRandom() more or less often than the host's.
    /// </summary>
    public sealed class BossTargetQueue
    {
        private struct Entry
        {
            public uint TransitionId;
            public int StateIndex;
            public uint Seq;
            public byte Target;
        }

        private readonly Queue<Entry> _queue = new Queue<Entry>();
        private uint _transitionId;
        private uint _nextExpectedSeq;
        private bool _hasExpectedSeq;

        /// <summary>Reads with nothing usable queued (the guest asked for a target the host never sent yet).</summary>
        public int Underflows { get; private set; }

        /// <summary>Targets the guest never consumed: sequence gaps and entries dropped by phase/transition changes.</summary>
        public int Skipped { get; private set; }

        public int Count => _queue.Count;

        /// <summary>New scene: forget everything queued for the previous one.</summary>
        public void Reset(uint transitionId)
        {
            Skipped += _queue.Count;
            _queue.Clear();
            _transitionId = transitionId;
            _hasExpectedSeq = false;
        }

        /// <summary>Host target received. Entries for another transition are ignored.</summary>
        public void Enqueue(uint transitionId, int stateIndex, uint seq, byte target)
        {
            if (transitionId != _transitionId)
            {
                Skipped++;
                return;
            }
            if (_hasExpectedSeq && seq > _nextExpectedSeq)
            {
                Skipped += (int)(seq - _nextExpectedSeq); // reliable channel, so a gap means a host-side reset
            }
            _nextExpectedSeq = seq + 1;
            _hasExpectedSeq = true;
            _queue.Enqueue(new Entry { TransitionId = transitionId, StateIndex = stateIndex, Seq = seq, Target = target });
        }

        /// <summary>
        /// Next host target for the guest's boss in <paramref name="stateIndex"/>. Entries from earlier phases
        /// are skipped; an entry for a later phase stays queued until the guest's boss gets there.
        /// </summary>
        public bool TryDequeue(uint transitionId, int stateIndex, out byte target)
        {
            target = 0;
            if (transitionId != _transitionId)
            {
                Underflows++;
                return false;
            }
            while (_queue.Count > 0 && _queue.Peek().StateIndex < stateIndex)
            {
                _queue.Dequeue();
                Skipped++;
            }
            if (_queue.Count == 0 || _queue.Peek().StateIndex > stateIndex)
            {
                Underflows++;
                return false;
            }
            target = _queue.Dequeue().Target;
            return true;
        }
    }
}
