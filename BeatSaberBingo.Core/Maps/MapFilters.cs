using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BeatSaberBingo.Core.Rooms;

namespace BeatSaberBingo.Core.Maps
{
    /// <summary>Where a room's maps come from (DESIGN 3).</summary>
    public enum MapSource
    {
        /// <summary>Random BeatSaver maps that pass the room's filters.</summary>
        BeatSaver,
        /// <summary>Random maps from the host's playlist (the room's <see cref="MapPool"/>).</summary>
        Playlist
    }

    /// <summary>Which ranked leaderboard a BeatSaver map must be ranked on, if any.</summary>
    public enum LeaderboardFilter
    {
        Any,
        /// <summary>Ranked on ScoreSaber or BeatLeader.</summary>
        Ranked,
        ScoreSaber,
        BeatLeader
    }

    /// <summary>
    /// The host's map filters for BeatSaver rooms (DESIGN 3.1, 3.3). Rating, leaderboard, curation and length pick
    /// maps; the difficulty and notes-per-second ranges and <see cref="ModMaps"/> pick each tile's difficulty.
    /// Playlist rooms use none of them (DESIGN 3.2). A maximum of 0 means no limit. Immutable.
    /// </summary>
    public sealed class MapFilters
    {
        public const double MaxNpsLimit = 20;
        public const int MaxLengthLimit = 20 * 60;

        public static MapFilters Default { get; } = new MapFilters();

        public MapFilters(double minRating = 0.5, LeaderboardFilter leaderboard = LeaderboardFilter.Any,
            MapDifficulty minDifficulty = MapDifficulty.Easy, MapDifficulty maxDifficulty = MapDifficulty.ExpertPlus,
            double minNps = 0, double maxNps = 0, int minLengthSeconds = 0, int maxLengthSeconds = 360,
            bool curated = false, bool modMaps = false)
        {
            Curated = curated;
            ModMaps = modMaps;
            MinRating = minRating;
            Leaderboard = leaderboard;
            MinDifficulty = minDifficulty;
            MaxDifficulty = maxDifficulty;
            MinNps = minNps;
            MaxNps = maxNps;
            MinLengthSeconds = minLengthSeconds;
            MaxLengthSeconds = maxLengthSeconds;
        }

        /// <summary>BeatSaver's rating, 0 to 1.</summary>
        public double MinRating { get; }
        public LeaderboardFilter Leaderboard { get; }
        public MapDifficulty MinDifficulty { get; }
        public MapDifficulty MaxDifficulty { get; }
        public double MinNps { get; }
        /// <summary>0 for no limit.</summary>
        public double MaxNps { get; }
        public int MinLengthSeconds { get; }
        /// <summary>0 for no limit.</summary>
        public int MaxLengthSeconds { get; }
        /// <summary>Only maps BeatSaver's curators picked.</summary>
        public bool Curated { get; }
        /// <summary>
        /// Whether difficulties that need a mod (<see cref="MapMod"/>) may be picked, alongside plain ones. Off by default,
        /// since most players don't have them.
        /// </summary>
        public bool ModMaps { get; }

        public bool IsValid =>
            MinRating >= 0 && MinRating <= 1 &&
            Enum.IsDefined(typeof(LeaderboardFilter), Leaderboard) &&
            Enum.IsDefined(typeof(MapDifficulty), MinDifficulty) && Enum.IsDefined(typeof(MapDifficulty), MaxDifficulty) &&
            MinDifficulty <= MaxDifficulty &&
            MinNps >= 0 && MaxNps >= 0 && MaxNps <= MaxNpsLimit && (MaxNps == 0 || MinNps <= MaxNps) &&
            MinLengthSeconds >= 0 && MaxLengthSeconds >= 0 && MaxLengthSeconds <= MaxLengthLimit &&
            (MaxLengthSeconds == 0 || MinLengthSeconds <= MaxLengthSeconds);

        /// <summary>Whether a song this long fits the length range.</summary>
        public bool AllowsLength(int seconds) => seconds >= MinLengthSeconds && (MaxLengthSeconds == 0 || seconds <= MaxLengthSeconds);

        /// <summary>Whether a difficulty with this many notes per second may be a tile.</summary>
        public bool AllowsDifficulty(MapDifficulty difficulty, double nps) =>
            difficulty >= MinDifficulty && difficulty <= MaxDifficulty && nps >= MinNps && (MaxNps == 0 || nps <= MaxNps);
    }

    /// <summary>One map of a host's playlist, with its highlighted difficulties if it has any.</summary>
    public sealed class MapPoolEntry
    {
        public MapPoolEntry(string hash, IReadOnlyList<MapDifficulty> difficulties = null)
        {
            Hash = hash.ToLowerInvariant();
            Difficulties = difficulties ?? new MapDifficulty[0];
        }

        public string Hash { get; }
        /// <summary>Standard difficulties the playlist highlights; empty means "use the room's difficulty filters".</summary>
        public IReadOnlyList<MapDifficulty> Difficulties { get; }
    }

    /// <summary>
    /// The maps a playlist room draws from (DESIGN 3.2). The host's game reads the playlist and sends it; the server
    /// never sees the host's files. Untrusted, so <see cref="TryCreate"/> checks every entry.
    /// </summary>
    public sealed class MapPool
    {
        public const int MaxEntries = 1000;
        private static readonly Regex HashPattern = new Regex("^[0-9a-fA-F]{40}$");

        private MapPool(string name, IReadOnlyList<MapPoolEntry> entries)
        {
            Name = name;
            Entries = entries;
        }

        /// <summary>The playlist's title, cleaned like a player name.</summary>
        public string Name { get; }
        public IReadOnlyList<MapPoolEntry> Entries { get; }

        public static bool IsValidHash(string hash) => hash != null && HashPattern.IsMatch(hash);

        /// <summary>A pool from what a client sent, or null if anything is off (no maps, too many, a malformed hash).</summary>
        public static MapPool TryCreate(string name, IReadOnlyList<(string hash, IReadOnlyList<MapDifficulty> difficulties)> entries)
        {
            if (entries == null || entries.Count == 0 || entries.Count > MaxEntries) return null;
            if (entries.Any(e => !IsValidHash(e.hash))) return null;
            if (entries.Any(e => e.difficulties != null && (e.difficulties.Count > 5 || e.difficulties.Any(d => !Enum.IsDefined(typeof(MapDifficulty), d))))) return null;

            var unique = entries
                .GroupBy(e => e.hash.ToLowerInvariant())
                .Select(g => new MapPoolEntry(g.Key, g.SelectMany(e => e.difficulties ?? new MapDifficulty[0]).Distinct().ToList()))
                .ToList();
            return new MapPool(PlayerNames.Clean(name) ?? "Playlist", unique);
        }
    }
}
