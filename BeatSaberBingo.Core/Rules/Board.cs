using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;

namespace BeatSaberBingo.Core.Rules
{
    /// <summary>What a score did to a tile.</summary>
    public enum ClaimKind
    {
        /// <summary>The score was not high enough to change anything.</summary>
        None,
        /// <summary>The tile was empty; the scoring team now holds it.</summary>
        Claimed,
        /// <summary>The holding team beat its own top score.</summary>
        Raised,
        /// <summary>Another team beat the top score and took the tile.</summary>
        Stolen
    }

    public readonly struct ClaimOutcome
    {
        public ClaimOutcome(ClaimKind kind, int? previousTeam)
        {
            Kind = kind;
            PreviousTeam = previousTeam;
        }

        public ClaimKind Kind { get; }
        /// <summary>The team that held the tile before this score, or null if it was empty.</summary>
        public int? PreviousTeam { get; }
    }

    /// <summary>A player's best accepted score on a tile, with the name and team they had, so it still reads after they leave.</summary>
    public sealed class PlayerScore
    {
        internal PlayerScore(string playerId, string name, int team, int score)
        {
            PlayerId = playerId;
            Name = name;
            Team = team;
            Score = score;
        }

        public string PlayerId { get; }
        public string Name { get; }
        public int Team { get; }
        public int Score { get; }
    }

    /// <summary>One square of the board: what to play, and who holds it with which score.</summary>
    public sealed class Tile
    {
        internal Tile(int index, TileSpec spec)
        {
            Index = index;
            Spec = spec;
        }

        public int Index { get; }
        public TileSpec Spec { get; }
        /// <summary>The team holding the tile, or null while nobody has scored on it.</summary>
        public int? HoldingTeam { get; private set; }
        /// <summary>The score the holder set. A steal must beat it.</summary>
        public int TopScore { get; private set; }
        /// <summary>The player who set <see cref="TopScore"/>.</summary>
        public string TopPlayerId { get; private set; }
        /// <summary>That player's name when they scored, so results can name them after they leave.</summary>
        public string TopPlayerName { get; private set; }

        private readonly Dictionary<string, PlayerScore> _bestScores = new Dictionary<string, PlayerScore>();

        /// <summary>Each player's best accepted score here, whether or not it took the tile. Keyed by player id.</summary>
        public IReadOnlyDictionary<string, PlayerScore> BestScores => _bestScores;

        internal void RecordScore(string playerId, string name, int team, int score)
        {
            if (playerId == null) return;
            if (!_bestScores.TryGetValue(playerId, out var best) || score > best.Score)
                _bestScores[playerId] = new PlayerScore(playerId, name, team, score);
        }

        internal void Set(int team, int score, string playerId, string playerName)
        {
            HoldingTeam = team;
            TopScore = score;
            TopPlayerId = playerId;
            TopPlayerName = playerName;
        }
    }

    public enum LineKind
    {
        Row,
        Column,
        /// <summary>Index 0 runs top-left to bottom-right, index 1 top-right to bottom-left.</summary>
        Diagonal
    }

    /// <summary>A full row, column or diagonal of the board.</summary>
    public sealed class BingoLine
    {
        internal BingoLine(LineKind kind, int index, int[] tiles)
        {
            Kind = kind;
            Index = index;
            Tiles = tiles;
        }

        public LineKind Kind { get; }
        public int Index { get; }
        /// <summary>The tile indices on this line, in order.</summary>
        public IReadOnlyList<int> Tiles { get; }

        public override string ToString() => $"{Kind} {Index}";
    }

    /// <summary>
    /// The NxN grid and the claim rules. Tiles are numbered row by row from the top-left, starting at 0.
    /// The board does not check who may score; <see cref="Rooms.Room"/> validates that before calling it.
    /// </summary>
    public sealed class Board
    {
        private readonly Tile[] _tiles;

        public Board(int size, IReadOnlyList<TileSpec> specs)
        {
            if (size < 1) throw new ArgumentOutOfRangeException(nameof(size));
            if (specs == null || specs.Count != size * size)
                throw new ArgumentException($"A {size}x{size} board needs {size * size} tiles.", nameof(specs));

            Size = size;
            _tiles = new Tile[specs.Count];
            for (int i = 0; i < specs.Count; i++)
                _tiles[i] = new Tile(i, specs[i] ?? throw new ArgumentException("A tile spec is missing.", nameof(specs)));
            Lines = BuildLines(size);
        }

        public int Size { get; }
        public IReadOnlyList<Tile> Tiles => _tiles;
        /// <summary>Every row, column and both diagonals: 2N + 2 lines.</summary>
        public IReadOnlyList<BingoLine> Lines { get; }

        /// <summary>
        /// Applies a cleared run's score. Empty tiles are claimed by any score; the holder raises its own top score
        /// with a higher one; another team steals only with a strictly higher score, so ties keep the holder.
        /// </summary>
        public ClaimOutcome Apply(int tileIndex, int team, string playerId, int score, string playerName = null)
        {
            var tile = _tiles[tileIndex];
            var previous = tile.HoldingTeam;
            tile.RecordScore(playerId, playerName, team, score);

            ClaimKind kind;
            if (previous == null) kind = ClaimKind.Claimed;
            else if (score <= tile.TopScore) kind = ClaimKind.None;
            else kind = previous == team ? ClaimKind.Raised : ClaimKind.Stolen;

            if (kind != ClaimKind.None) tile.Set(team, score, playerId, playerName);
            return new ClaimOutcome(kind, previous);
        }

        /// <summary>The first line the team holds completely, or null.</summary>
        public BingoLine FindLine(int team) =>
            Lines.FirstOrDefault(line => line.Tiles.All(i => _tiles[i].HoldingTeam == team));

        public int CountTiles(int team) => _tiles.Count(t => t.HoldingTeam == team);

        private static BingoLine[] BuildLines(int size)
        {
            var lines = new List<BingoLine>(2 * size + 2);
            for (int r = 0; r < size; r++)
                lines.Add(new BingoLine(LineKind.Row, r, Enumerable.Range(0, size).Select(c => r * size + c).ToArray()));
            for (int c = 0; c < size; c++)
                lines.Add(new BingoLine(LineKind.Column, c, Enumerable.Range(0, size).Select(r => r * size + c).ToArray()));
            lines.Add(new BingoLine(LineKind.Diagonal, 0, Enumerable.Range(0, size).Select(i => i * size + i).ToArray()));
            lines.Add(new BingoLine(LineKind.Diagonal, 1, Enumerable.Range(0, size).Select(i => i * size + (size - 1 - i)).ToArray()));
            return lines.ToArray();
        }
    }
}
