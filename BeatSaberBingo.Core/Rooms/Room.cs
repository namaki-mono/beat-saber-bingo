using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Rules;

namespace BeatSaberBingo.Core.Rooms
{
    /// <summary>
    /// One bingo room and every rule about who may do what in it. The server owns rooms and
    /// forwards each client command here; the room never trusts the caller, and answers with a
    /// <see cref="CommandResult"/> carrying the events to broadcast.
    ///
    /// Players here are seats, not connections: a dropped connection keeps its seat until the server
    /// removes it with <see cref="Leave"/>. Not thread-safe: the server must run one room's commands one at a time.
    /// </summary>
    public sealed class Room
    {
        public const int MaxPlayers = 24;

        private readonly IClock _clock;
        private readonly List<RoomPlayer> _players = new List<RoomPlayer>();
        private readonly HashSet<string> _banned = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>Teams of players who left during the running game, restored if they rejoin it, so leaving can't reset a fixed team.</summary>
        private readonly Dictionary<string, int> _teamsOfLeavers = new Dictionary<string, int>(StringComparer.Ordinal);

        public Room(string code, IClock clock)
        {
            if (string.IsNullOrEmpty(code)) throw new ArgumentException("A room needs a code.", nameof(code));
            Code = code;
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        public string Code { get; }
        public RoomPhase Phase { get; private set; } = RoomPhase.Lobby;
        public RoomSettings Settings { get; private set; } = RoomSettings.Default;
        /// <summary>The host's player id; null only when the room is empty.</summary>
        public string HostId { get; private set; }
        /// <summary>In join order. The earliest-joined player becomes host when the host leaves.</summary>
        public IReadOnlyList<RoomPlayer> Players => _players;
        /// <summary>The host's playlist, for <see cref="MapSource.Playlist"/> rooms; null until the host sends one.</summary>
        public MapPool MapPool { get; private set; }
        /// <summary>The board of the running or just-ended game; null in the lobby.</summary>
        public Board Board { get; private set; }
        public DateTime? StartedAt { get; private set; }
        /// <summary>When the time limit runs out, if the game has one.</summary>
        public DateTime? EndsAt => StartedAt + Settings.TimeLimit;
        /// <summary>When lines start to win, if the game has a grace period.</summary>
        public DateTime? GraceEndsAt => Settings.GracePeriod > TimeSpan.Zero ? StartedAt + Settings.GracePeriod : null;
        private bool InGrace => Phase == RoomPhase.Running && GraceEndsAt.HasValue && _clock.UtcNow < GraceEndsAt.Value;
        /// <summary>The outcome once the game has ended.</summary>
        public GameResult Result { get; private set; }
        public bool IsEmpty => _players.Count == 0;

        public RoomPlayer FindPlayer(string playerId) => _players.Find(p => p.Id == playerId);

        // ---- Seats ----

        /// <summary>Whether <see cref="Join"/> would seat this player (the name aside), without changing anything. Home offers
        /// Rejoin only when it would.</summary>
        public RoomError CanJoin(string playerId)
        {
            if (string.IsNullOrWhiteSpace(playerId)) return RoomError.InvalidPlayer;
            if (FindPlayer(playerId) != null) return RoomError.AlreadyInRoom;
            if (_banned.Contains(playerId)) return RoomError.Banned;
            if (Phase != RoomPhase.Lobby && Settings.HotJoin == HotJoin.No && !_teamsOfLeavers.ContainsKey(playerId))
                return RoomError.JoinClosed;
            if (_players.Count >= MaxPlayers) return RoomError.RoomFull;
            return RoomError.None;
        }

        /// <summary>Takes a seat, as a spectator. The first player in becomes host. During a game, and until the room is
        /// back in the lobby, <see cref="RoomSettings.HotJoin"/> decides; a player who left their team mid-game may always return.</summary>
        public CommandResult Join(string playerId, string name)
        {
            var check = CanJoin(playerId);
            if (check != RoomError.None) return CommandResult.Fail(check);
            string cleanName = PlayerNames.Clean(name);
            if (cleanName == null) return CommandResult.Fail(RoomError.InvalidName);

            var player = new RoomPlayer(playerId, cleanName);
            _players.Add(player);
            var events = new List<RoomEvent> { new PlayerJoined(player.Id, player.Name) };
            if (Phase == RoomPhase.Running && _teamsOfLeavers.TryGetValue(playerId, out int team))
            {
                player.Team = team;
                events.Add(new TeamChanged(player.Id, team));
            }
            if (HostId == null)
            {
                HostId = player.Id;
                events.Add(new HostChanged(HostId));
            }
            return CommandResult.Success(events);
        }

        /// <summary>Gives up the seat. The player's tiles stay with their team.</summary>
        public CommandResult Leave(string playerId) => Remove(playerId, PlayerLeaveReason.Left);

        /// <summary>Host only. The kicked player cannot rejoin this room.</summary>
        public CommandResult Kick(string hostId, string targetId)
        {
            var check = RequireHost(hostId);
            if (check != RoomError.None) return CommandResult.Fail(check);
            if (targetId == hostId) return CommandResult.Fail(RoomError.CannotKickSelf);
            if (FindPlayer(targetId) == null) return CommandResult.Fail(RoomError.PlayerNotFound);

            _banned.Add(targetId);
            return Remove(targetId, PlayerLeaveReason.Kicked);
        }

        private CommandResult Remove(string playerId, PlayerLeaveReason reason)
        {
            var player = FindPlayer(playerId);
            if (player == null) return CommandResult.Fail(RoomError.NotInRoom);

            _players.Remove(player);
            if (Phase == RoomPhase.Running && player.Team.HasValue) _teamsOfLeavers[playerId] = player.Team.Value;
            var events = new List<RoomEvent> { new PlayerLeft(playerId, reason) };
            if (HostId == playerId)
            {
                HostId = _players.Count > 0 ? _players[0].Id : null;
                events.Add(new HostChanged(HostId));
            }
            return CommandResult.Success(events);
        }

        /// <summary>
        /// Server only, not a player command: makes another player host. The server uses it when the host's connection
        /// has been down for a while, since only it knows who is connected.
        /// </summary>
        public CommandResult TransferHost(string newHostId)
        {
            if (FindPlayer(newHostId) == null) return CommandResult.Fail(RoomError.PlayerNotFound);
            if (newHostId == HostId) return CommandResult.Success();
            HostId = newHostId;
            return CommandResult.Success(new RoomEvent[] { new HostChanged(newHostId) });
        }

        // ---- Lobby ----

        /// <summary>
        /// Picks a team (null to spectate). Free in the lobby. During a game only a player without a team may pick
        /// one, and only with <see cref="HotJoin.Yes"/>; then it is fixed, so nobody can hop between teams mid-game.
        /// </summary>
        public CommandResult SetTeam(string playerId, int? team)
        {
            var player = FindPlayer(playerId);
            if (player == null) return CommandResult.Fail(RoomError.NotInRoom);
            if (Phase == RoomPhase.Ended) return CommandResult.Fail(RoomError.WrongPhase);
            if (team.HasValue && (team.Value < 0 || team.Value >= Settings.TeamCount)) return CommandResult.Fail(RoomError.InvalidTeam);
            if (player.Team == team) return CommandResult.Success();
            if (Phase == RoomPhase.Running && player.Team.HasValue) return CommandResult.Fail(RoomError.TeamLocked);
            if (Phase == RoomPhase.Running && Settings.HotJoin != HotJoin.Yes) return CommandResult.Fail(RoomError.SpectatorsOnly);

            player.Team = team;
            return CommandResult.Success(new RoomEvent[] { new TeamChanged(player.Id, team) });
        }

        /// <summary>Host only, in the lobby. With fewer teams, players on removed teams become spectators.</summary>
        public CommandResult SetSettings(string playerId, RoomSettings settings)
        {
            var check = RequireHost(playerId);
            if (check != RoomError.None) return CommandResult.Fail(check);
            if (Phase != RoomPhase.Lobby) return CommandResult.Fail(RoomError.WrongPhase);
            if (settings == null || !settings.IsValid) return CommandResult.Fail(RoomError.InvalidSettings);

            Settings = settings;
            var events = new List<RoomEvent> { new SettingsChanged(settings) };
            foreach (var player in _players.Where(p => p.Team >= settings.TeamCount))
            {
                player.Team = null;
                events.Add(new TeamChanged(player.Id, null));
            }
            return CommandResult.Success(events);
        }

        /// <summary>Host only, in the lobby: the playlist a <see cref="MapSource.Playlist"/> room draws from. Null pools are malformed ones.</summary>
        public CommandResult SetMapPool(string playerId, MapPool pool)
        {
            var check = RequireHost(playerId);
            if (check != RoomError.None) return CommandResult.Fail(check);
            if (Phase != RoomPhase.Lobby) return CommandResult.Fail(RoomError.WrongPhase);
            if (pool == null) return CommandResult.Fail(RoomError.InvalidMapPool);

            MapPool = pool;
            return CommandResult.Success(new RoomEvent[] { new MapPoolChanged(pool.Name, pool.Entries.Count) });
        }

        /// <summary>
        /// Host only, in the lobby. Starts a game on the given tiles: exactly GridSize² of them, each a different map,
        /// with at least one player on a team.
        /// </summary>
        public CommandResult Start(string playerId, IReadOnlyList<TileSpec> tiles)
        {
            var check = CheckCanStart(playerId);
            if (check != RoomError.None) return CommandResult.Fail(check);
            if (tiles == null || tiles.Count != Settings.TileCount || tiles.Any(t => t == null))
                return CommandResult.Fail(RoomError.WrongTileCount);
            if (tiles.Select(t => t.MapHash).Distinct().Count() != tiles.Count) return CommandResult.Fail(RoomError.DuplicateMap);

            Board = new Board(Settings.GridSize, tiles);
            _teamsOfLeavers.Clear();
            StopPlaying();
            StartedAt = _clock.UtcNow;
            Result = null;
            Phase = RoomPhase.Running;
            return CommandResult.Success(new RoomEvent[] { new GameStarted(Board, StartedAt.Value, EndsAt) });
        }

        /// <summary>
        /// Everything <see cref="Start"/> checks except the tiles: host, lobby, someone on a team. Lets the server refuse a
        /// start before spending time picking maps.
        /// </summary>
        public RoomError CheckCanStart(string playerId)
        {
            var check = RequireHost(playerId);
            if (check != RoomError.None) return check;
            if (Phase != RoomPhase.Lobby) return RoomError.WrongPhase;
            if (!_players.Any(p => p.Team.HasValue)) return RoomError.NoPlayersOnTeams;
            return RoomError.None;
        }

        /// <summary>Host only: ends a running game without a result, or leaves the results, and goes back to the lobby. Teams stay.</summary>
        public CommandResult ReturnToLobby(string playerId)
        {
            var check = RequireHost(playerId);
            if (check != RoomError.None) return CommandResult.Fail(check);
            if (Phase == RoomPhase.Lobby) return CommandResult.Fail(RoomError.WrongPhase);

            Phase = RoomPhase.Lobby;
            StopPlaying();
            Board = null;
            StartedAt = null;
            Result = null;
            return CommandResult.Success(new RoomEvent[] { new ReturnedToLobby() });
        }

        // ---- Game ----

        /// <summary>
        /// A cleared run's final score on a tile. Claims, raises or steals the tile, and ends the game
        /// when it completes a line for the scoring team. A score that arrives after the time limit ran out ends the
        /// game by time and is refused.
        /// </summary>
        public CommandResult SubmitScore(string playerId, int tileIndex, int score)
        {
            var player = FindPlayer(playerId);
            if (player == null) return CommandResult.Fail(RoomError.NotInRoom);

            var events = new List<RoomEvent>();
            CheckClock(events);
            if (Phase != RoomPhase.Running) return CommandResult.Fail(RoomError.WrongPhase, events);
            if (!player.Team.HasValue) return CommandResult.Fail(RoomError.NotOnTeam);
            if (tileIndex < 0 || tileIndex >= Board.Tiles.Count) return CommandResult.Fail(RoomError.InvalidTile);
            // Scores are before modifiers, so the map's own maximum is the cap on every tile
            int? cap = Board.Tiles[tileIndex].Spec.MaxScore;
            if (score < 0 || (cap.HasValue && score > cap.Value)) return CommandResult.Fail(RoomError.InvalidScore);

            int team = player.Team.Value;
            var outcome = Board.Apply(tileIndex, team, player.Id, score, player.Name);
            if (outcome.Kind != ClaimKind.None)
                events.Add(new TileUpdated(tileIndex, outcome.Kind, team, outcome.PreviousTeam, score, player.Id));

            // Only a newly gained tile can complete a line; a raise changes no holders.
            // During the grace period the line stands, and wins when grace ends if still held.
            if ((outcome.Kind == ClaimKind.Claimed || outcome.Kind == ClaimKind.Stolen) && !InGrace)
            {
                var line = Board.FindLine(team);
                if (line != null) End(GameResult.ByLine(team, line, TileCounts()), events);
            }
            return CommandResult.Success(events, outcome.Kind);
        }

        /// <summary>
        /// The tile a player started playing, or null once they stopped. Only for showing it to others: it claims nothing
        /// and has no event. Stopping always works, since a run can outlast its game.
        /// </summary>
        public CommandResult SetPlaying(string playerId, int? tileIndex)
        {
            var player = FindPlayer(playerId);
            if (player == null) return CommandResult.Fail(RoomError.NotInRoom);
            if (tileIndex.HasValue)
            {
                if (Phase != RoomPhase.Running) return CommandResult.Fail(RoomError.WrongPhase);
                if (!player.Team.HasValue) return CommandResult.Fail(RoomError.NotOnTeam);
                if (tileIndex.Value < 0 || tileIndex.Value >= Board.Tiles.Count) return CommandResult.Fail(RoomError.InvalidTile);
            }
            player.PlayingTile = tileIndex;
            return CommandResult.Success();
        }

        /// <summary>
        /// Whether a viewer may know what a team's players are playing and what they scored. Who holds a tile, and with
        /// which score, is never hidden.
        /// </summary>
        public bool CanSee(RoomViewer viewer, int? team) => !Fogged || viewer.SeesAll || (viewer.Team.HasValue && viewer.Team == team);

        /// <summary>Whether <see cref="RoomSettings.FogOfWar"/> hides anything now. It lifts when the game ends, so everyone can compare scores.</summary>
        public bool Fogged => Settings.FogOfWar && Phase == RoomPhase.Running;

        private void StopPlaying()
        {
            foreach (var player in _players) player.PlayingTile = null;
        }

        /// <summary>
        /// Ends the game if its grace period ended with a line on the board, or its time limit ran out.
        /// The server calls this on a timer.
        /// </summary>
        public CommandResult CheckTime()
        {
            var events = new List<RoomEvent>();
            CheckClock(events);
            return CommandResult.Success(events);
        }

        private void CheckClock(List<RoomEvent> events)
        {
            if (Phase != RoomPhase.Running) return;
            var now = _clock.UtcNow;

            // Lines held when grace ends win, unless the time limit ran out first (a late tick applies whichever came first).
            // Once grace is over a line ends the game when it is made, so this only ever finds lines made during grace.
            if (GraceEndsAt.HasValue && now >= GraceEndsAt.Value && !(EndsAt.HasValue && EndsAt.Value <= GraceEndsAt.Value))
            {
                var lines = Enumerable.Range(0, Settings.TeamCount)
                    .Select(t => (team: t, line: Board.FindLine(t)))
                    .Where(x => x.line != null)
                    .ToList();
                if (lines.Count > 0)
                {
                    End(GameResult.ByLines(lines, TileCounts()), events);
                    return;
                }
            }

            if (EndsAt.HasValue && now >= EndsAt.Value)
                End(GameResult.ByTime(TileCounts()), events);
        }

        private void End(GameResult result, List<RoomEvent> events)
        {
            Result = result;
            Phase = RoomPhase.Ended;
            StopPlaying();
            events.Add(new GameEnded(result));
        }

        private int[] TileCounts() => Enumerable.Range(0, Settings.TeamCount).Select(Board.CountTiles).ToArray();

        private RoomError RequireHost(string playerId)
        {
            if (FindPlayer(playerId) == null) return RoomError.NotInRoom;
            return playerId == HostId ? RoomError.None : RoomError.NotHost;
        }
    }
}
