using CoopHead.Core.Sync;
using Xunit;

namespace CoopHead.Tests
{
    public class ScoreTallyTests
    {
        [Fact]
        public void PartnerTotals_AddOnlyWhatIsNew()
        {
            var t = new ScoreTally();
            ScoreCounts d = t.ApplyPartner(new ScoreCounts { Parries = 2, Hits = 1 });
            Assert.Equal(2, d.Parries);
            Assert.Equal(1, d.Hits);

            d = t.ApplyPartner(new ScoreCounts { Parries = 3, Hits = 1, SuperMeterUsed = 5 });
            Assert.Equal(1, d.Parries);
            Assert.Equal(0, d.Hits);
            Assert.Equal(5, d.SuperMeterUsed);

            Assert.True(t.ApplyPartner(new ScoreCounts { Parries = 3, Hits = 1, SuperMeterUsed = 5 }).IsZero); // duplicate
        }

        [Fact]
        public void LocalTotals_AccumulateAndReset()
        {
            var t = new ScoreTally();
            t.AddLocal(new ScoreCounts { Parries = 1 });
            t.AddLocal(new ScoreCounts { Parries = 1, SuperMeterUsed = 1 });
            Assert.Equal(2, t.Local.Parries);
            Assert.Equal(1, t.Local.SuperMeterUsed);
            t.ApplyPartner(new ScoreCounts { Hits = 4 });
            t.Reset();
            Assert.True(t.Local.IsZero);
            Assert.Equal(4, t.ApplyPartner(new ScoreCounts { Hits = 4 }).Hits); // partner counted from zero again
        }
    }
}
