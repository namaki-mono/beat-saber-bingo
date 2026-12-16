using BeatSaberBingo.Core.Maps;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class ScoreFormatTests
    {
        [Theory]
        [InlineData(845210, 904475, "93.44%")]    // 93.4475...: truncated, not rounded up
        [InlineData(904475, 904475, "100.00%")]
        [InlineData(904474, 904475, "99.99%")]    // a hair under the maximum never reads as 100%
        [InlineData(0, 904475, "0.00%")]
        [InlineData(1000000, 904475, "110.56%")]  // never sent (scores are capped at the maximum), but not clamped
        [InlineData(2000000000, 1000, "200000000.00%")]  // no overflow
        public void Percent_IsTruncatedToTwoDecimals(int score, int max, string expected) =>
            Assert.Equal(expected, ScoreFormat.Percent(score, max));

        [Fact]
        public void Percent_WithoutMaximum_ShowsTheScore()
        {
            Assert.Equal("845,210", ScoreFormat.Percent(845210, null));
            Assert.Equal("845,210", ScoreFormat.Percent(845210, 0));
        }

        [Theory]
        [InlineData(845210, 904475, "93.4%")]
        [InlineData(845210, null, "845k")]
        [InlineData(9999, null, "9999")]
        public void Short_UsesOneDecimal_OrThousands(int score, int? max, string expected) =>
            Assert.Equal(expected, ScoreFormat.Short(score, max));
    }
}
