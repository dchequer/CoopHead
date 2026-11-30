using System.Collections.Generic;

namespace CoopHead.Core.Sync
{
    /// <summary>One host NextPattern step (BossPattern, packet 38).</summary>
    public struct HostPattern
    {
        public uint Seq;
        public int StateIndex;
        public int PatternIndex;
        public int Pattern;
        public int[] Patterns;
    }

    public enum PatternDecision
    {
        /// <summary>No host data for this phase: the guest's own NextPattern runs.</summary>
        Own,

        /// <summary>Use the host's step as the result.</summary>
        UseHost,

        /// <summary>The guest asked before the host's step arrived: align to the host's last step, then step once.</summary>
        AlignToLatest
    }

    /// <summary>
    /// Guest side of boss attack pattern sync (docs/SYNC_AUDIT.md). Every boss picks its next attack with
    /// AbstractLevelState.NextPattern, which walks a pattern list chosen (with its starting index) by Random
    /// when the phase starts. The host sends each step; the guest's NextPattern returns the host's attack.
    ///
    /// If the guest asks first, it aligns to the host's last step and takes the next one itself (the list is
    /// the same, so it's the attack the host is about to pick); the host's message for that step is then
    /// dropped by sequence so the guest doesn't step twice. Steps for a phase the guest has left are dropped.
    /// </summary>
    public sealed class BossPatternQueue
    {
        private readonly Queue<HostPattern> _queue = new Queue<HostPattern>();
        private uint _transitionId;
        private uint _lastConsumedSeq;
        private bool _hasLatest;
        private HostPattern _latest;

        public int UsedHost { get; private set; }
        public int RanAhead { get; private set; }
        public int Dropped { get; private set; }

        public void Reset(uint transitionId)
        {
            _queue.Clear();
            _transitionId = transitionId;
            _lastConsumedSeq = 0;
            _hasLatest = false;
            UsedHost = 0;
            RanAhead = 0;
            Dropped = 0;
        }

        public void Enqueue(uint transitionId, HostPattern p)
        {
            if (transitionId != _transitionId || p.Seq <= _lastConsumedSeq)
            {
                Dropped++;
                return;
            }
            _queue.Enqueue(p);
        }

        public PatternDecision Next(uint transitionId, int stateIndex, out HostPattern entry)
        {
            entry = default(HostPattern);
            if (transitionId != _transitionId)
            {
                return PatternDecision.Own;
            }
            while (_queue.Count > 0 && (_queue.Peek().StateIndex < stateIndex || _queue.Peek().Seq <= _lastConsumedSeq))
            {
                _queue.Dequeue();
                Dropped++;
            }
            if (_queue.Count > 0 && _queue.Peek().StateIndex == stateIndex)
            {
                entry = _queue.Dequeue();
                _lastConsumedSeq = entry.Seq;
                _latest = entry;
                _hasLatest = true;
                UsedHost++;
                return PatternDecision.UseHost;
            }
            if (_queue.Count == 0 && _hasLatest && _latest.StateIndex == stateIndex)
            {
                entry = _latest;
                _lastConsumedSeq = _latest.Seq + 1; // the host's next step is the one taken now
                _latest.Seq++;
                _latest.PatternIndex = _latest.Patterns != null && _latest.Patterns.Length > 0
                    ? (_latest.PatternIndex + 1) % _latest.Patterns.Length
                    : _latest.PatternIndex;
                RanAhead++;
                return PatternDecision.AlignToLatest;
            }
            return PatternDecision.Own;
        }
    }
}
