using System;
using System.Collections.Generic;
using System.Linq;

namespace BeatSaberBingo.Core.Maps
{
    /// <summary>
    /// Tile modifiers (DESIGN 3.4): which ones exist, which can't go together, how tiles get them, and what they do to
    /// the score cap.
    /// </summary>
    public static class Modifiers
    {
        /// <summary>Every modifier a tile can have. Order is the order the settings and tiles show them.</summary>
        public static readonly IReadOnlyList<GameModifier> Pool = new[]
        {
            GameModifier.FasterSong, GameModifier.SuperFastSong, GameModifier.SlowerSong,
            GameModifier.GhostNotes, GameModifier.DisappearingArrows, GameModifier.SmallNotes, GameModifier.ProMode
        };

        /// <summary>The most modifiers one tile can get.</summary>
        public const int MaxPerTileLimit = 3;

        /// <summary>
        /// Modifiers that can't share a tile. The game keeps its own lists in its assets
        /// (<c>GameplayModifierParamsSO.mutuallyExclusives</c>; the mod logs them at startup): one song speed at most,
        /// since the game has a single speed setting, and Ghost Notes never with Disappearing Arrows.
        /// </summary>
        private static readonly GameModifier[][] ConflictGroups =
        {
            new[] { GameModifier.FasterSong, GameModifier.SuperFastSong, GameModifier.SlowerSong },
            new[] { GameModifier.GhostNotes, GameModifier.DisappearingArrows }
        };

        public static bool Conflict(GameModifier a, GameModifier b) =>
            a != b && ConflictGroups.Any(g => g.Contains(a) && g.Contains(b));

        /// <summary>Whether a set of modifiers can be one tile's: known, no repeats, no conflicts.</summary>
        public static bool IsValidSet(IReadOnlyList<GameModifier> modifiers) =>
            modifiers.All(m => Pool.Contains(m)) && modifiers.Distinct().Count() == modifiers.Count &&
            !modifiers.Any(a => modifiers.Any(b => Conflict(a, b)));

        /// <summary>
        /// Gives each tile modifiers with the settings' chance: a random 1 to <paramref name="maxPerTile"/> of the
        /// allowed ones, none conflicting (fewer when the allowed ones can't make that many). The server calls this
        /// once per board, after picking maps, whatever the map source.
        /// </summary>
        public static IReadOnlyList<TileSpec> Roll(IReadOnlyList<TileSpec> tiles, double chance, int maxPerTile,
            IReadOnlyList<GameModifier> allowed, Random random)
        {
            if (chance <= 0 || allowed == null || allowed.Count == 0) return tiles;
            int max = Math.Max(1, Math.Min(MaxPerTileLimit, maxPerTile));
            return tiles.Select(t =>
            {
                if (random.NextDouble() >= chance) return t;
                int wanted = random.Next(1, max + 1);
                var picked = new List<GameModifier>();
                foreach (var m in allowed.OrderBy(_ => random.Next()))
                {
                    if (picked.Count >= wanted) break;
                    if (!picked.Any(p => Conflict(p, m))) picked.Add(m);
                }
                return t.WithModifiers(Pool.Where(picked.Contains).ToList());
            }).ToList();
        }
    }
}
