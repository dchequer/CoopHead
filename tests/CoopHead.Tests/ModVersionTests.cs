using CoopHead.Core.Net;
using Xunit;

namespace CoopHead.Tests
{
    public class ModVersionTests
    {
        [Theory]
        [InlineData("0.1.6", "0.1.5", 1)]
        [InlineData("0.1.5", "0.1.6", -1)]
        [InlineData("0.1.10", "0.1.9", 1)]
        [InlineData("v0.2.0", "0.1.99", 1)]
        [InlineData("0.1.6+abc123", "0.1.6", 0)]
        public void Compare_orders_numerically(string a, string b, int expected)
        {
            Assert.Equal(expected, ModVersion.Compare(a, b));
        }

        [Fact]
        public void Release_builds_must_match()
        {
            Assert.True(ModVersion.AreCompatible("0.1.6", "0.1.6"));
            Assert.False(ModVersion.AreCompatible("0.1.6", "0.1.5"));
        }

        [Fact]
        public void Dev_builds_are_allowed_with_anything()
        {
            Assert.True(ModVersion.IsDevBuild("0.1.0"));
            Assert.True(ModVersion.IsDevBuild(""));
            Assert.True(ModVersion.AreCompatible("0.1.0", "0.1.6"));
            Assert.True(ModVersion.AreCompatible("0.1.6", "0.1.0"));
        }
    }
}
