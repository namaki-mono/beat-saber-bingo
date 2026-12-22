using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;

namespace BeatSaberBingo.Core.Rooms
{
    /// <summary>Who may join once a game has started, until the room is back in the lobby.</summary>
    public enum HotJoin
    {
        /// <summary>Anyone, and players without a team may pick one. First, so a missing protocol field means this.</summary>
        Yes,
        /// <summary>Nobody new.</summary>
        No,
        /// <summary>Anyone, but only to watch.</summary>
        Spectator
    }

    /// <summary>The host's lobby settings. Immutable: changing settings replaces the object.</summary>
    public sealed class RoomSettings
    {
        public const int MinTeams = 2;
        public const int MaxTeams = 4;
        public const int MinGridSize = 3;
        public const int MaxGridSize = 7;
        public static readonly TimeSpan MinTimeLimit = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan MaxTimeLimit = TimeSpan.FromHours(3);
        /// <summary>The longest grace period; zero turns grace off.</summary>
        public static readonly TimeSpan MaxGracePeriod = TimeSpan.FromMinutes(20);
        public static readonly TimeSpan DefaultGracePeriod = TimeSpan.FromMinutes(5);

        public static RoomSettings Default { get; } = new RoomSettings(teamCount: 2, gridSize: 5, timeLimit: null);

        /// <summary>The share of tiles that get a modifier by default.</summary>
        public const double DefaultModifierChance = 0;

        public RoomSettings(int teamCount, int gridSize, TimeSpan? timeLimit,
            MapSource source = MapSource.BeatSaver, MapFilters filters = null,
            double modifierChance = DefaultModifierChance, IReadOnlyList<GameModifier> allowedModifiers = null,
            bool isPublic = false, TimeSpan? gracePeriod = null, HotJoin hotJoin = HotJoin.Yes,
            int maxModifiersPerTile = 1, bool fogOfWar = true)
        {
            FogOfWar = fogOfWar;
            MaxModifiersPerTile = maxModifiersPerTile;
            HotJoin = hotJoin;
            IsPublic = isPublic;
            GracePeriod = gracePeriod ?? DefaultGracePeriod;
            TeamCount = teamCount;
            GridSize = gridSize;
            TimeLimit = timeLimit;
            Source = source;
            Filters = filters ?? MapFilters.Default;
            ModifierChance = modifierChance;
            AllowedModifiers = allowedModifiers ?? Modifiers.Pool;
        }

        public int TeamCount { get; }
        /// <summary>The board is GridSize x GridSize tiles.</summary>
        public int GridSize { get; }
        /// <summary>Null for no time limit (the default).</summary>
        public TimeSpan? TimeLimit { get; }
        public MapSource Source { get; }
        public MapFilters Filters { get; }
        /// <summary>0 to 1: how likely each tile is to get a modifier.</summary>
        public double ModifierChance { get; }
        /// <summary>The modifiers tiles may get; a subset of <see cref="Modifiers.Pool"/>. Empty means none.</summary>
        public IReadOnlyList<GameModifier> AllowedModifiers { get; }
        /// <summary>A modified tile gets a random 1 to this many modifiers, none conflicting (1 to <see cref="Modifiers.MaxPerTileLimit"/>).</summary>
        public int MaxModifiersPerTile { get; }

        /// <summary>True when the room is listed for everyone to see and join. Private by default.</summary>
        public bool IsPublic { get; }

        /// <summary>
        /// How long after the start a line can't win yet; zero for none. A line held when it ends wins then.
        /// </summary>
        public TimeSpan GracePeriod { get; }

        public HotJoin HotJoin { get; }

        /// <summary>True when teams can't see which tiles other teams are playing. On by default.</summary>
        public bool FogOfWar { get; }

        public int TileCount => GridSize * GridSize;

        public bool IsValid =>
            TeamCount >= MinTeams && TeamCount <= MaxTeams &&
            GridSize >= MinGridSize && GridSize <= MaxGridSize &&
            (TimeLimit == null || (TimeLimit.Value >= MinTimeLimit && TimeLimit.Value <= MaxTimeLimit)) &&
            GracePeriod >= TimeSpan.Zero && GracePeriod <= MaxGracePeriod &&
            Enum.IsDefined(typeof(MapSource), Source) &&
            Enum.IsDefined(typeof(HotJoin), HotJoin) &&
            Filters.IsValid &&
            ModifierChance >= 0 && ModifierChance <= 1 &&
            MaxModifiersPerTile >= 1 && MaxModifiersPerTile <= Modifiers.MaxPerTileLimit &&
            AllowedModifiers.All(m => Modifiers.Pool.Contains(m)) &&
            AllowedModifiers.Distinct().Count() == AllowedModifiers.Count;
    }
}
