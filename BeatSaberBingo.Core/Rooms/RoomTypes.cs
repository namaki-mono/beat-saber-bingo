using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Rules;

namespace BeatSaberBingo.Core.Rooms
{
    public enum RoomPhase
    {
        Lobby,
        Running,
        Ended
    }

    /// <summary>Why a command was refused. The server turns these into protocol errors.</summary>
    public enum RoomError
    {
        None,
        InvalidPlayer,
        InvalidName,
        AlreadyInRoom,
        Banned,
        RoomFull,
        NotInRoom,
        PlayerNotFound,
        NotHost,
        CannotKickSelf,
        WrongPhase,
        InvalidSettings,
        InvalidTeam,
        /// <summary>During a game a player's team is fixed once picked.</summary>
        TeamLocked,
        WrongTileCount,
        DuplicateMap,
        NoPlayersOnTeams,
        NotOnTeam,
        InvalidTile,
        InvalidScore,
        InvalidMapPool,
        /// <summary>The game has started and the room takes nobody new (<see cref="HotJoin.No"/>).</summary>
        JoinClosed,
        /// <summary>The game has started and nobody without a team may pick one (<see cref="HotJoin"/>).</summary>
        SpectatorsOnly
    }

    public sealed class RoomPlayer
    {
        internal RoomPlayer(string id, string name)
        {
            Id = id;
            Name = name;
        }

        /// <summary>The player's platform user id.</summary>
        public string Id { get; }
        /// <summary>The display name, already cleaned (<see cref="PlayerNames.Clean"/>).</summary>
        public string Name { get; }
        /// <summary>The team index, or null for a spectator.</summary>
        public int? Team { get; internal set; }
        /// <summary>The tile the player is playing right now, or null. Who may know is up to <see cref="Room.CanSeePlaying"/>.</summary>
        public int? PlayingTile { get; internal set; }
    }

    public enum GameEndReason
    {
        /// <summary>A team completed a row, column or diagonal.</summary>
        Line,
        /// <summary>The time limit ran out; the team with most tiles wins.</summary>
        TimeLimit
    }

    public sealed class GameResult
    {
        private GameResult(GameEndReason reason, int? winningTeam, BingoLine line, int[] tileCounts)
        {
            Reason = reason;
            WinningTeam = winningTeam;
            Line = line;
            TileCounts = tileCounts;
        }

        public GameEndReason Reason { get; }
        /// <summary>The winner, or null for a draw.</summary>
        public int? WinningTeam { get; }
        public bool IsDraw => WinningTeam == null;
        /// <summary>The completed line, for a <see cref="GameEndReason.Line"/> win.</summary>
        public BingoLine Line { get; }
        /// <summary>Tiles held per team at the end, indexed by team.</summary>
        public IReadOnlyList<int> TileCounts { get; }

        internal static GameResult ByLine(int team, BingoLine line, int[] tileCounts) =>
            new GameResult(GameEndReason.Line, team, line, tileCounts);

        /// <summary>
        /// Lines held when the grace period ends: one holder wins; among several, most tiles wins, and a shared top
        /// count is a draw with no line shown.
        /// </summary>
        internal static GameResult ByLines(IReadOnlyList<(int team, BingoLine line)> lines, int[] tileCounts)
        {
            int best = lines.Max(l => tileCounts[l.team]);
            var leaders = lines.Where(l => tileCounts[l.team] == best).ToList();
            return leaders.Count == 1
                ? ByLine(leaders[0].team, leaders[0].line, tileCounts)
                : new GameResult(GameEndReason.Line, null, null, tileCounts);
        }

        /// <summary>Most tiles wins; a shared top count is a draw.</summary>
        internal static GameResult ByTime(int[] tileCounts)
        {
            int best = tileCounts.Max();
            var leaders = Enumerable.Range(0, tileCounts.Length).Where(t => tileCounts[t] == best).ToList();
            return new GameResult(GameEndReason.TimeLimit, leaders.Count == 1 ? leaders[0] : (int?)null, null, tileCounts);
        }
    }

    /// <summary>
    /// The answer to one room command: an error, or success; either way, the events to broadcast.
    /// An error can still carry events (a score sent just after the time limit ends the game and is refused).
    /// </summary>
    public sealed class CommandResult
    {
        private static readonly IReadOnlyList<RoomEvent> NoEvents = new RoomEvent[0];

        internal CommandResult(RoomError error, IReadOnlyList<RoomEvent> events, ClaimKind claim = ClaimKind.None)
        {
            Error = error;
            Events = events ?? NoEvents;
            Claim = claim;
        }

        public RoomError Error { get; }
        public bool Ok => Error == RoomError.None;
        public IReadOnlyList<RoomEvent> Events { get; }
        /// <summary>For a score: what it did to the tile (None when it was not high enough).</summary>
        public ClaimKind Claim { get; }

        internal static CommandResult Success(IReadOnlyList<RoomEvent> events = null, ClaimKind claim = ClaimKind.None) =>
            new CommandResult(RoomError.None, events, claim);

        internal static CommandResult Fail(RoomError error, IReadOnlyList<RoomEvent> events = null) =>
            new CommandResult(error, events);
    }
}
