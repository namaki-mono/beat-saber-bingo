using System;
using System.Collections.Generic;

namespace BeatSaberBingo.Core.Maps
{
    /// <summary>Beat Saber's difficulties, in the game's order.</summary>
    public enum MapDifficulty
    {
        Easy,
        Normal,
        Hard,
        Expert,
        ExpertPlus
    }

    /// <summary>
    /// The modifiers a tile can force (DESIGN 3.4). The pool is deliberately small: only modifiers that keep
    /// the map's notes and the player's experience intact.
    /// </summary>
    public enum GameModifier
    {
        None,
        FasterSong,
        SuperFastSong,
        SlowerSong,
        GhostNotes,
        DisappearingArrows,
        SmallNotes,
        ProMode
    }

    /// <summary>
    /// A map's names, from BeatSaver, so players see what a tile is before they have the map. Display only: never
    /// used to find or check anything. Each text is capped, since it comes from outside.
    /// </summary>
    public sealed class MapInfo
    {
        public const int MaxTextLength = 100;

        public MapInfo(string key, string songName, string songSubName, string songAuthor, string mapper,
            int? durationSeconds = null, double? bpm = null, string difficultyLabel = null)
        {
            DifficultyLabel = Cap(difficultyLabel?.Trim());
            DurationSeconds = durationSeconds > 0 ? durationSeconds : null;
            Bpm = bpm > 0 && bpm < 10000 ? bpm : null;
            Key = Cap(key);
            SongName = Cap(songName);
            SongSubName = Cap(songSubName);
            SongAuthor = Cap(songAuthor);
            Mapper = Cap(mapper);
        }

        /// <summary>The BeatSaver key, like "1a2b3".</summary>
        public string Key { get; }
        public string SongName { get; }
        public string SongSubName { get; }
        public string SongAuthor { get; }
        public string Mapper { get; }
        /// <summary>The name the mapper gave the tile's difficulty ("Chaos"), or null when it has none.</summary>
        public string DifficultyLabel { get; }
        /// <summary>Song length in seconds, when BeatSaver gave one.</summary>
        public int? DurationSeconds { get; }
        public double? Bpm { get; }

        private static string Cap(string text) =>
            string.IsNullOrEmpty(text) ? null : text.Length <= MaxTextLength ? text : text.Substring(0, MaxTextLength);
    }

    /// <summary>A mod a map difficulty needs to play right (BeatSaver's difficulty flags; DESIGN 3.1).</summary>
    public enum MapMod
    {
        NoodleExtensions,
        MappingExtensions,
        Vivify
    }

    /// <summary>What a tile asks players to play. Identical for everyone in the room, and fixed for the whole game.</summary>
    public sealed class TileSpec
    {
        public TileSpec(string mapHash, string characteristic, MapDifficulty difficulty,
            IReadOnlyList<GameModifier> modifiers = null, int? maxScore = null, MapInfo info = null,
            IReadOnlyList<MapMod> requiredMods = null)
        {
            Info = info;
            RequiredMods = requiredMods ?? new MapMod[0];
            if (string.IsNullOrWhiteSpace(mapHash)) throw new ArgumentException("A tile needs a map hash.", nameof(mapHash));
            if (string.IsNullOrWhiteSpace(characteristic)) throw new ArgumentException("A tile needs a characteristic.", nameof(characteristic));
            if (maxScore.HasValue && maxScore.Value < 0) throw new ArgumentOutOfRangeException(nameof(maxScore));

            MapHash = mapHash.Trim().ToLowerInvariant();
            Characteristic = characteristic.Trim();
            Difficulty = difficulty;
            Modifiers = modifiers ?? new GameModifier[0];
            MaxScore = maxScore;
        }

        /// <summary>The map's BeatSaver hash, lowercase.</summary>
        public string MapHash { get; }
        /// <summary>"Standard", "OneSaber", …</summary>
        public string Characteristic { get; }
        public MapDifficulty Difficulty { get; }
        /// <summary>The modifiers everyone plays this tile with, in <see cref="Maps.Modifiers.Pool"/> order; empty for none.</summary>
        public IReadOnlyList<GameModifier> Modifiers { get; }
        /// <summary>
        /// The map difficulty's highest score with no modifiers, when known (from BeatSaver). Scores are compared before
        /// modifiers, so any score above this is rejected as impossible, modified tile or not.
        /// </summary>
        public int? MaxScore { get; }
        /// <summary>Names to show, when the tile source knows them.</summary>
        public MapInfo Info { get; }
        /// <summary>Mods the difficulty needs; empty for most maps.</summary>
        public IReadOnlyList<MapMod> RequiredMods { get; }

        /// <summary>The same tile with other modifiers. <see cref="MaxScore"/> stays the map's unmodified maximum.</summary>
        public TileSpec WithModifiers(IReadOnlyList<GameModifier> modifiers) =>
            new TileSpec(MapHash, Characteristic, Difficulty, modifiers, MaxScore, Info, RequiredMods);
    }
}
