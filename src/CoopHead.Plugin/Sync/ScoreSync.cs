using CoopHead.Core.Net;
using CoopHead.Core.Sync;
using CoopHead.Plugin.Session;

namespace CoopHead.Plugin.Sync
{
    /// <summary>
    /// Keeps Level.ScoringData (the shared results-screen score) equal on both PCs.
    ///
    /// The parries, hits and super-meter use of the local player are counted here; whatever the partner's
    /// replayed actions add on this PC is reverted, and the partner's own totals arrive in ScoreContribution
    /// (packet 37). Before this, each PC graded the fight from what it happened to see, so parries (counted
    /// only where the parrying player was) made the two results screens differ.
    /// </summary>
    public static class ScoreSync
    {
        private static readonly ScoreTally Tally = new ScoreTally();
        private static CoopSessionManager _session;

        public static void Initialize(CoopSessionManager session)
        {
            _session = session;
            _session.RegisterHandler(PacketType.ScoreContribution, OnScoreContribution);
        }

        /// <summary>Level.Awake.</summary>
        public static void ResetLevel()
        {
            Tally.Reset();
        }

        private static bool Active => _session != null && _session.IsActive && Level.ScoringData != null;

        public static ScoreCounts Read()
        {
            LevelScoringData d = Level.ScoringData;
            return d == null
                ? default(ScoreCounts)
                : new ScoreCounts { Parries = d.numParries, Hits = d.numTimesHit, SuperMeterUsed = d.superMeterUsed };
        }

        /// <summary>
        /// A scoring call by <paramref name="player"/> changed ScoringData from <paramref name="before"/>.
        /// The local player's change is kept and reported; anything else is reverted (the partner reports it).
        /// </summary>
        public static void Attribute(ScoreCounts before, PlayerId player)
        {
            if (!Active)
            {
                return;
            }
            ScoreCounts delta = Read() - before;
            if (delta.IsZero)
            {
                return;
            }
            if (player == _session.LocalPlayerId)
            {
                Tally.AddLocal(delta);
                PacketWriter w = new PacketWriter(16);
                w.WriteInt32(Tally.Local.Parries);
                w.WriteInt32(Tally.Local.Hits);
                w.WriteInt32(Tally.Local.SuperMeterUsed);
                _session.Send(PacketType.ScoreContribution, w, SendMode.Reliable);
            }
            else if (player == _session.RemotePlayerId)
            {
                Add(new ScoreCounts() - delta);
            }
        }

        private static void OnScoreContribution(PacketReader reader)
        {
            ScoreCounts totals = new ScoreCounts
            {
                Parries = reader.ReadInt32(),
                Hits = reader.ReadInt32(),
                SuperMeterUsed = reader.ReadInt32()
            };
            if (Active)
            {
                Add(Tally.ApplyPartner(totals));
            }
        }

        private static void Add(ScoreCounts delta)
        {
            LevelScoringData d = Level.ScoringData;
            if (d == null)
            {
                return;
            }
            d.numParries += delta.Parries;
            d.numTimesHit += delta.Hits;
            d.superMeterUsed += delta.SuperMeterUsed;
        }
    }
}
