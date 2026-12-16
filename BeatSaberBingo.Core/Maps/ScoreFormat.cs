using System.Globalization;

namespace BeatSaberBingo.Core.Maps
{
    /// <summary>
    /// Scores as players read them: a percent of the map's unmodified maximum, as the leaderboards show it (DESIGN 8.2).
    /// Positive modifiers can take it past 100%. Without a known maximum (a map list without them), the raw score shows.
    /// </summary>
    public static class ScoreFormat
    {
        /// <summary>
        /// "93.45%". Truncated, not rounded, so a lower score never shows higher than the one it lost to,
        /// and 99.996% doesn't read as a perfect 100.00%.
        /// </summary>
        public static string Percent(int score, int? maxScore, int decimals = 2)
        {
            if (!maxScore.HasValue || maxScore.Value <= 0) return score.ToString("N0", CultureInfo.InvariantCulture);
            long scale = 1;
            for (int i = 0; i < decimals; i++) scale *= 10;
            long units = (long)score * 100 * scale / maxScore.Value;   // whole steps of the last digit, floored
            if (units < 0) units = 0;
            return (units / (double)scale).ToString("F" + decimals, CultureInfo.InvariantCulture) + "%";
        }

        /// <summary>For a small label: "93.4%" (one decimal), or "845k" without a known maximum.</summary>
        public static string Short(int score, int? maxScore)
        {
            if (maxScore.HasValue && maxScore.Value > 0) return Percent(score, maxScore, 1);
            return score >= 10000 ? $"{score / 1000}k" : score.ToString(CultureInfo.InvariantCulture);
        }
    }
}
