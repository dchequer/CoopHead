using System;
using System.Collections.Generic;

namespace CoopHead.Core.Net
{
    /// <summary>
    /// Smooths incoming remote player snapshots across minor network jitter using
    /// a fixed render delay buffer.
    /// </summary>
    public sealed class SnapshotInterpolator
    {
        private struct TimedSnapshot
        {
            public double ReceivedTime;
            public PlayerSnapshotData Snapshot;
        }

        private readonly List<TimedSnapshot> _buffer = new List<TimedSnapshot>(32);
        private readonly double _interpolationDelaySec;
        private readonly double _maxExtrapolationSec;
        private uint _highestSequence;

        public SnapshotInterpolator(double interpolationDelaySec = 0.045, double maxExtrapolationSec = 0.08)
        {
            _interpolationDelaySec = interpolationDelaySec;
            _maxExtrapolationSec = maxExtrapolationSec;
        }

        public bool HasSnapshot => _buffer.Count > 0;

        public void Clear()
        {
            _buffer.Clear();
            _highestSequence = 0;
        }

        public void Push(PlayerSnapshotData snapshot, double currentTimeSec)
        {
            if (snapshot.Sequence < _highestSequence)
            {
                return;
            }
            _highestSequence = snapshot.Sequence;

            if (_buffer.Count >= 32)
            {
                _buffer.RemoveAt(0);
            }

            _buffer.Add(new TimedSnapshot
            {
                ReceivedTime = currentTimeSec,
                Snapshot = snapshot
            });
        }

        public bool TrySample(double currentTimeSec, out PlayerSnapshotData result)
        {
            if (_buffer.Count == 0)
            {
                result = default(PlayerSnapshotData);
                return false;
            }

            double renderTime = currentTimeSec - _interpolationDelaySec;

            // Drop snapshots older than the pair bracketing renderTime.
            while (_buffer.Count >= 2 && _buffer[1].ReceivedTime <= renderTime)
            {
                _buffer.RemoveAt(0);
            }

            if (_buffer.Count == 1)
            {
                TimedSnapshot only = _buffer[0];
                result = only.Snapshot;
                double dt = currentTimeSec - only.ReceivedTime;
                if (dt > 0.0 && dt <= _maxExtrapolationSec)
                {
                    result.PosX += result.VelX * (float)dt;
                    result.PosY += result.VelY * (float)dt;
                }
                return true;
            }

            TimedSnapshot older = _buffer[0];
            TimedSnapshot newer = _buffer[1];

            // Snap across mode switches or teleport transitions (e.g. revive/portal).
            float dx = newer.Snapshot.PosX - older.Snapshot.PosX;
            float dy = newer.Snapshot.PosY - older.Snapshot.PosY;
            if (older.Snapshot.Mode != newer.Snapshot.Mode || (dx * dx + dy * dy) > 90000f)
            {
                result = newer.Snapshot;
                return true;
            }

            double span = newer.ReceivedTime - older.ReceivedTime;
            float t = span > 0.0001
                ? (float)Math.Max(0.0, Math.Min(1.0, (renderTime - older.ReceivedTime) / span))
                : 1.0f;

            result = newer.Snapshot;
            result.PosX = older.Snapshot.PosX + dx * t;
            result.PosY = older.Snapshot.PosY + dy * t;
            return true;
        }
    }
}
