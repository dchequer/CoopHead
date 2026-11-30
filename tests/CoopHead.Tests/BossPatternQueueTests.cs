using CoopHead.Core.Sync;
using Xunit;

namespace CoopHead.Tests
{
    public class BossPatternQueueTests
    {
        private static HostPattern P(uint seq, int state, int index, int pattern) =>
            new HostPattern { Seq = seq, StateIndex = state, PatternIndex = index, Pattern = pattern, Patterns = new[] { 10, 11, 12 } };

        [Fact]
        public void HostSteps_AreUsedInOrder()
        {
            var q = new BossPatternQueue();
            q.Reset(3);
            q.Enqueue(3, P(1, 0, 1, 11));
            q.Enqueue(3, P(2, 0, 2, 12));
            Assert.Equal(PatternDecision.UseHost, q.Next(3, 0, out HostPattern a));
            Assert.Equal(11, a.Pattern);
            Assert.Equal(PatternDecision.UseHost, q.Next(3, 0, out HostPattern b));
            Assert.Equal(12, b.Pattern);
            Assert.Equal(2, q.UsedHost);
        }

        [Fact]
        public void GuestAhead_AlignsAndDropsTheHostsCopyOfThatStep()
        {
            var q = new BossPatternQueue();
            q.Reset(1);
            q.Enqueue(1, P(1, 0, 0, 10));
            q.Next(1, 0, out _);

            Assert.Equal(PatternDecision.AlignToLatest, q.Next(1, 0, out HostPattern latest)); // host's step 2 not here yet
            Assert.Equal(0, latest.PatternIndex); // align to the host's last index; NextPattern then steps to 1

            q.Enqueue(1, P(2, 0, 1, 11)); // the same step arrives late: must not be used again
            q.Enqueue(1, P(3, 0, 2, 12));
            Assert.Equal(PatternDecision.UseHost, q.Next(1, 0, out HostPattern c));
            Assert.Equal(12, c.Pattern);
            Assert.Equal(1, q.Dropped);
        }

        [Fact]
        public void OldPhasesAndOtherTransitions_AreDropped()
        {
            var q = new BossPatternQueue();
            q.Reset(2);
            q.Enqueue(1, P(1, 0, 0, 10)); // other transition
            q.Enqueue(2, P(2, 0, 0, 10)); // phase 0, the guest is already in phase 1
            q.Enqueue(2, P(3, 1, 1, 11));
            Assert.Equal(PatternDecision.UseHost, q.Next(2, 1, out HostPattern e));
            Assert.Equal(11, e.Pattern);
            Assert.Equal(2, q.Dropped);
            Assert.Equal(PatternDecision.Own, q.Next(2, 2, out _)); // nothing for phase 2 yet
        }
    }
}
