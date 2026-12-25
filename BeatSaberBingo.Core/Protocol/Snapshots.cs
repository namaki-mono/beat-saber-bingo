using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Core.Rules;

namespace BeatSaberBingo.Core.Protocol
{
    public sealed class FiltersDto
    {
        public double MinRating;
        public LeaderboardFilter Leaderboard;
        public MapDifficulty MinDifficulty;
        public MapDifficulty MaxDifficulty;
        public double MinNps;
        public double MaxNps;
        public int MinLengthSeconds;
        /// <summary>0 (or missing) for no limit, as for <see cref="MaxNps"/>.</summary>
        public int MaxLengthSeconds;
        public bool Curated;
        /// <summary>Missing means no mod maps.</summary>
        public bool ModMaps;

        public static FiltersDto From(MapFilters f) => new FiltersDto
        {
            MinRating = f.MinRating,
            Leaderboard = f.Leaderboard,
            MinDifficulty = f.MinDifficulty,
            MaxDifficulty = f.MaxDifficulty,
            MinNps = f.MinNps,
            MaxNps = f.MaxNps,
            MinLengthSeconds = f.MinLengthSeconds,
            MaxLengthSeconds = f.MaxLengthSeconds,
            Curated = f.Curated,
            ModMaps = f.ModMaps
        };

        public MapFilters ToFilters() =>
            new MapFilters(MinRating, Leaderboard, MinDifficulty, MaxDifficulty, MinNps, MaxNps, MinLengthSeconds, MaxLengthSeconds, Curated, ModMaps);

        public FiltersDto Copy() => (FiltersDto)MemberwiseClone();
    }

    public sealed class SettingsDto
    {
        public int TeamCount;
        public int GridSize;
        /// <summary>Null for no time limit.</summary>
        public int? TimeLimitMinutes;
        public MapSource Source;
        /// <summary>Null means the default filters.</summary>
        public FiltersDto Filters;
        /// <summary>0 to 1; null means the default (<see cref="RoomSettings.DefaultModifierChance"/>, none).</summary>
        public double? ModifierChance;
        /// <summary>Most modifiers per modified tile; null means 1.</summary>
        public int? MaxModifiers;
        /// <summary>Allowed tile modifiers; null means all of them.</summary>
        public List<GameModifier> Modifiers;
        /// <summary>Whether the room is listed publicly; missing means private.</summary>
        public bool Public;
        /// <summary>Minutes a line can't win after the start; 0 for none, null means the default (<see cref="RoomSettings.DefaultGracePeriod"/>).</summary>
        public int? GraceMinutes;
        /// <summary>Who may join during a game; missing means <see cref="Rooms.HotJoin.Yes"/>.</summary>
        public HotJoin HotJoin;
        /// <summary>Whether teams are kept from seeing what other teams are playing; null means the default, that they are.</summary>
        public bool? FogOfWar;

        public static SettingsDto From(RoomSettings s) => new SettingsDto
        {
            TeamCount = s.TeamCount,
            GridSize = s.GridSize,
            TimeLimitMinutes = s.TimeLimit.HasValue ? (int?)(int)Math.Round(s.TimeLimit.Value.TotalMinutes) : null,
            Source = s.Source,
            Filters = FiltersDto.From(s.Filters),
            ModifierChance = s.ModifierChance,
            Modifiers = s.AllowedModifiers.ToList(),
            MaxModifiers = s.MaxModifiersPerTile,
            Public = s.IsPublic,
            GraceMinutes = (int)Math.Round(s.GracePeriod.TotalMinutes),
            HotJoin = s.HotJoin,
            FogOfWar = s.FogOfWar
        };

        public RoomSettings ToSettings() =>
            new RoomSettings(TeamCount, GridSize, TimeLimitMinutes.HasValue ? TimeSpan.FromMinutes(TimeLimitMinutes.Value) : (TimeSpan?)null,
                Source, Filters?.ToFilters(), ModifierChance ?? RoomSettings.DefaultModifierChance, Modifiers, Public,
                GraceMinutes.HasValue ? TimeSpan.FromMinutes(GraceMinutes.Value) : (TimeSpan?)null, HotJoin, MaxModifiers ?? 1, FogOfWar ?? true);

        /// <summary>A deep copy, so editing it never changes the snapshot it came from.</summary>
        public SettingsDto Copy()
        {
            var copy = (SettingsDto)MemberwiseClone();
            copy.Filters = Filters?.Copy();
            copy.Modifiers = Modifiers?.ToList();
            return copy;
        }
    }

    public sealed class PlayerDto
    {
        public string Id;
        public string Name;
        public int? Team;
        /// <summary>False while the player's connection is down but their seat is kept.</summary>
        public bool Connected;
        /// <summary>The tile they are playing right now; missing for none, or when this client may not know.</summary>
        public int? Playing;
    }

    public sealed class TileDto
    {
        public string MapHash;
        public string Characteristic;
        public MapDifficulty Difficulty;
        /// <summary>The tile's modifiers, in the pool's order; missing for none (protocol 3; it was one value).</summary>
        public List<GameModifier> Modifiers;
        public int? MaxScore;
        /// <summary>Names from BeatSaver, when the server knows them. Outside text: show with rich text off.</summary>
        public string Key;
        public string SongName;
        public string SongSubName;
        public string SongAuthor;
        public string Mapper;
        /// <summary>The mapper's name for the difficulty, shown in place of the base one; missing for none. Outside text.</summary>
        public string DifficultyLabel;
        /// <summary>Song length in seconds and tempo, when the server knows them. Optional.</summary>
        public int? Duration;
        public double? Bpm;
        /// <summary>The difficulty in numbers, when the server knows them. Optional.</summary>
        public MapStatsDto Stats;
        /// <summary>Mods the difficulty needs; missing for none.</summary>
        public List<MapMod> Mods;
        /// <summary>The holding team, or null while empty.</summary>
        public int? Team;
        public int TopScore;
        public string TopPlayerId;
        /// <summary>The scorer's name when they scored; kept after they leave, for results. Cleaned by the server.</summary>
        public string TopPlayerName;
        /// <summary>Each player's best accepted score on this tile, including ones that didn't take it; only those this
        /// client may know. Optional.</summary>
        public List<PlayerScoreDto> Scores;
    }

    public sealed class MapStatsDto
    {
        /// <summary>Notes per second.</summary>
        public double? Nps;
        public int? Notes;
        public int? Walls;
        public int? Bombs;
        /// <summary>Note jump speed.</summary>
        public double? Njs;

        /// <summary>Null for null.</summary>
        public static MapStatsDto From(MapStats s) => s == null ? null
            : new MapStatsDto { Nps = s.NotesPerSecond, Notes = s.Notes, Walls = s.Walls, Bombs = s.Bombs, Njs = s.NoteJumpSpeed };
    }

    public sealed class PlayerScoreDto
    {
        public string PlayerId;
        /// <summary>The player's name and team when they scored; kept after they leave. Missing from an older server.</summary>
        public string Name;
        public int? Team;
        public int Score;
    }

    public sealed class BoardDto
    {
        public int Size;
        /// <summary>Row by row from the top-left.</summary>
        public List<TileDto> Tiles = new List<TileDto>();
    }

    public sealed class LineDto
    {
        public LineKind Kind;
        public int Index;
        public List<int> Tiles = new List<int>();
    }

    public sealed class ResultDto
    {
        public GameEndReason Reason;
        /// <summary>Null for a draw.</summary>
        public int? WinningTeam;
        public LineDto Line;
        public List<int> TileCounts = new List<int>();
    }

    /// <summary>Everything a client needs to draw the room. Sent whole after every change.</summary>
    public sealed class RoomSnapshot
    {
        public string Code;
        public RoomPhase Phase;
        public string HostId;
        public SettingsDto Settings;
        /// <summary>The host's playlist for playlist rooms: its name and map count. Null until the host picks one.</summary>
        public string MapPoolName;
        public int MapPoolSize;
        /// <summary>True while the server is picking maps for a game the host just started.</summary>
        public bool Preparing;
        public List<PlayerDto> Players = new List<PlayerDto>();
        public BoardDto Board;
        public DateTime? StartedAt;
        public DateTime? EndsAt;
        /// <summary>When lines start to win, while the game has a grace period; null without one.</summary>
        public DateTime? GraceEndsAt;
        public ResultDto Result;

        /// <summary>
        /// The room as clients see it. <paramref name="isConnected"/> and <paramref name="preparing"/> come from the
        /// server, which knows about connections and map picking. <paramref name="viewer"/> is who it is for: what the
        /// fog of war hides from them is left out. Everything without one.
        /// </summary>
        public static RoomSnapshot From(Room room, Func<string, bool> isConnected, bool preparing = false,
            RoomViewer? viewer = null) => new RoomSnapshot
        {
            Code = room.Code,
            Phase = room.Phase,
            HostId = room.HostId,
            Settings = SettingsDto.From(room.Settings),
            MapPoolName = room.MapPool?.Name,
            MapPoolSize = room.MapPool?.Entries.Count ?? 0,
            Preparing = preparing,
            Players = room.Players.Select(p => new PlayerDto
            {
                Id = p.Id, Name = p.Name, Team = p.Team, Connected = isConnected(p.Id),
                Playing = room.CanSee(viewer ?? RoomViewer.Everything, p.Team) ? p.PlayingTile : null
            }).ToList(),
            Board = room.Board == null ? null : new BoardDto
            {
                Size = room.Board.Size,
                Tiles = room.Board.Tiles.Select(t => new TileDto
                {
                    MapHash = t.Spec.MapHash,
                    Characteristic = t.Spec.Characteristic,
                    Difficulty = t.Spec.Difficulty,
                    Modifiers = t.Spec.Modifiers.Count == 0 ? null : t.Spec.Modifiers.ToList(),
                    MaxScore = t.Spec.MaxScore,
                    Key = t.Spec.Info?.Key,
                    SongName = t.Spec.Info?.SongName,
                    SongSubName = t.Spec.Info?.SongSubName,
                    SongAuthor = t.Spec.Info?.SongAuthor,
                    Mapper = t.Spec.Info?.Mapper,
                    DifficultyLabel = t.Spec.Info?.DifficultyLabel,
                    Duration = t.Spec.Info?.DurationSeconds,
                    Bpm = t.Spec.Info?.Bpm,
                    Stats = MapStatsDto.From(t.Spec.Info?.Stats),
                    Mods = t.Spec.RequiredMods.Count == 0 ? null : t.Spec.RequiredMods.ToList(),
                    Team = t.HoldingTeam,
                    TopScore = t.TopScore,
                    TopPlayerId = t.TopPlayerId,
                    TopPlayerName = t.TopPlayerName,
                    Scores = ScoresFor(room, t, viewer ?? RoomViewer.Everything)
                }).ToList()
            },
            StartedAt = room.StartedAt,
            EndsAt = room.EndsAt,
            GraceEndsAt = room.GraceEndsAt,
            Result = room.Result == null ? null : new ResultDto
            {
                Reason = room.Result.Reason,
                WinningTeam = room.Result.WinningTeam,
                Line = room.Result.Line == null ? null : new LineDto { Kind = room.Result.Line.Kind, Index = room.Result.Line.Index, Tiles = room.Result.Line.Tiles.ToList() },
                TileCounts = room.Result.TileCounts.ToList()
            }
        };

        /// <summary>The scores on a tile the viewer may know, or null for none.</summary>
        private static List<PlayerScoreDto> ScoresFor(Room room, Tile tile, RoomViewer viewer)
        {
            var scores = tile.BestScores.Values.Where(s => room.CanSee(viewer, s.Team))
                .Select(s => new PlayerScoreDto { PlayerId = s.PlayerId, Name = s.Name, Team = s.Team, Score = s.Score }).ToList();
            return scores.Count == 0 ? null : scores;
        }
    }

    public enum EventKind
    {
        PlayerJoined,
        PlayerLeft,
        PlayerKicked,
        /// <summary>The player's connection dropped; their seat is kept for a while.</summary>
        PlayerDisconnected,
        PlayerReconnected,
        HostChanged,
        TeamChanged,
        SettingsChanged,
        MapPoolChanged,
        GameStarted,
        TileUpdated,
        GameEnded,
        ReturnedToLobby
    }

    /// <summary>
    /// One thing that happened, for the client's feed and sounds. A flat shape (fields unused by a kind stay null)
    /// rather than one class per kind, so decoding never has to pick a type from data the client sent.
    /// </summary>
    public sealed class EventDto
    {
        public EventKind Kind;
        public string PlayerId;
        public string Name;
        public int? Team;
        public int? PreviousTeam;
        public int? Tile;
        public int? Score;
        public ClaimKind? Claim;

        public static EventDto From(RoomEvent e)
        {
            switch (e)
            {
                case PlayerJoined j: return new EventDto { Kind = EventKind.PlayerJoined, PlayerId = j.PlayerId, Name = j.Name };
                case PlayerLeft l: return new EventDto { Kind = l.Reason == PlayerLeaveReason.Kicked ? EventKind.PlayerKicked : EventKind.PlayerLeft, PlayerId = l.PlayerId };
                case HostChanged h: return new EventDto { Kind = EventKind.HostChanged, PlayerId = h.HostId };
                case TeamChanged t: return new EventDto { Kind = EventKind.TeamChanged, PlayerId = t.PlayerId, Team = t.Team };
                case SettingsChanged _: return new EventDto { Kind = EventKind.SettingsChanged };
                case MapPoolChanged p: return new EventDto { Kind = EventKind.MapPoolChanged, Name = p.Name };
                case GameStarted _: return new EventDto { Kind = EventKind.GameStarted };
                case TileUpdated u: return new EventDto { Kind = EventKind.TileUpdated, Tile = u.TileIndex, Claim = u.Kind, Team = u.Team, PreviousTeam = u.PreviousTeam, Score = u.Score, PlayerId = u.PlayerId };
                case GameEnded g: return new EventDto { Kind = EventKind.GameEnded, Team = g.Result.WinningTeam };
                case ReturnedToLobby _: return new EventDto { Kind = EventKind.ReturnedToLobby };
                default: throw new ArgumentException($"No event mapping for {e.GetType().Name}.", nameof(e));
            }
        }
    }
}
