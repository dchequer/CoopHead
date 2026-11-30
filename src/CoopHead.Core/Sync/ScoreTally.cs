namespace CoopHead.Core.Sync
{
    /// <summary>The results-screen counters a player can add to (Level.ScoringData).</summary>
    public struct ScoreCounts
    {
        public int Parries;
        public int Hits;
        public int SuperMeterUsed;

        public bool IsZero => Parries == 0 && Hits == 0 && SuperMeterUsed == 0;

        public static ScoreCounts operator +(ScoreCounts a, ScoreCounts b) =>
            new ScoreCounts { Parries = a.Parries + b.Parries, Hits = a.Hits + b.Hits, SuperMeterUsed = a.SuperMeterUsed + b.SuperMeterUsed };

        public static ScoreCounts operator -(ScoreCounts a, ScoreCounts b) =>
            new ScoreCounts { Parries = a.Parries - b.Parries, Hits = a.Hits - b.Hits, SuperMeterUsed = a.SuperMeterUsed - b.SuperMeterUsed };
    }

    /// <summary>
    /// Keeps the shared results score equal on both PCs (ScoreContribution, packet 37).
    ///
    /// Level.ScoringData is one score for both players, but each PC only sees part of it: its own player's
    /// parries, hits and super use happen there, while the partner's are replayed (or not) in ways the game
    /// may count differently. So each PC counts only what its own player did, reverts whatever the partner's
    /// replay added locally, and sends its running totals; the partner adds the difference since the last
    /// totals. Totals (not deltas) on the reliable channel make a duplicate harmless.
    /// </summary>
    public sealed class ScoreTally
    {
        public ScoreCounts Local { get; private set; }
        public ScoreCounts Partner { get; private set; }

        /// <summary>New level.</summary>
        public void Reset()
        {
            Local = default(ScoreCounts);
            Partner = default(ScoreCounts);
        }

        public void AddLocal(ScoreCounts delta)
        {
            Local += delta;
        }

        /// <summary>Partner's new totals; returns what to add to this PC's ScoringData.</summary>
        public ScoreCounts ApplyPartner(ScoreCounts totals)
        {
            ScoreCounts delta = totals - Partner;
            Partner = totals;
            return delta;
        }
    }
}
