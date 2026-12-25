using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BeatSaberBingo.Core;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BeatSaberBingo.Server
{
    /// <summary>One open connection as the server logic sees it. The WebSocket endpoint implements it; tests fake it.</summary>
    public interface IClientLink
    {
        /// <summary>The client's address, for per-address limits only.</summary>
        string Address { get; }
        /// <summary>Queues a frame. Never blocks.</summary>
        void Send(string frame);
        /// <summary>Closes the connection once queued frames are sent.</summary>
        void Close();
    }

    /// <summary>A connection's identity and where it sits. Created by <see cref="BingoServer.Connect"/>.</summary>
    public sealed class ClientSession
    {
        internal ClientSession(IClientLink link, bool overlay)
        {
            Link = link;
            Overlay = overlay;
        }

        public IClientLink Link { get; }
        /// <summary>A caster's overlay page: it may only watch a room, and never has a player id or a seat.</summary>
        public bool Overlay { get; }
        public bool Welcomed { get; internal set; }
        public string PlayerId { get; internal set; }
        public string Name { get; internal set; }
        internal string Token { get; set; }
        internal RoomHost Room { get; set; }
        internal DateTime LastRoomListAt { get; set; }
    }

    /// <summary>A player's place in a room, which outlives a dropped connection for <see cref="BingoServerOptions.SeatGrace"/>.</summary>
    internal sealed class Seat
    {
        public string PlayerId;
        public string Token;
        public ClientSession Session;
        public DateTime? DisconnectedAt;
    }

    /// <summary>An overlay page showing a room. It is not in the room: players don't see it, and it doesn't keep the room open.</summary>
    internal sealed class Watcher
    {
        public ClientSession Session;
        public bool HasKey;
    }

    internal sealed class RoomHost
    {
        public RoomHost(Room room, DateTime now, string casterKey)
        {
            Room = room;
            CreatedAt = now;
            CasterKey = casterKey;
        }

        public Room Room { get; }
        public DateTime CreatedAt { get; }
        public Dictionary<string, Seat> Seats { get; } = new Dictionary<string, Seat>();
        public List<Watcher> Watchers { get; } = new List<Watcher>();
        /// <summary>Shows a watcher everything, also under fog of war. Only the host is told it.</summary>
        public string CasterKey { get; }
        private readonly Dictionary<string, string> _publicIds = new Dictionary<string, string>();

        /// <summary>A stand-in for a player id, the same for as long as the room is open: watchers never learn platform ids.</summary>
        public string PublicId(string playerId)
        {
            if (playerId == null) return null;
            if (!_publicIds.TryGetValue(playerId, out string id)) _publicIds[playerId] = id = $"p{_publicIds.Count + 1}";
            return id;
        }

        /// <summary>Since when nobody in the room has been connected; null while someone is.</summary>
        public DateTime? IdleSince { get; set; }
        /// <summary>True while maps are being picked for a start; settings, the pool and another start wait.</summary>
        public bool Preparing { get; set; }
        /// <summary>False once the room is closed, so a map pick that finishes later knows to drop its result.</summary>
        public bool Open { get; set; } = true;
    }

    /// <summary>
    /// The server's rooms and the protocol's rules. Every entry point takes one lock, so commands run
    /// one at a time and never race; they only queue frames, so the lock is never held across I/O.
    /// The game rules themselves live in <see cref="Room"/>.
    /// </summary>
    public sealed class BingoServer
    {
        private static readonly Regex PlayerIdPattern = new Regex("^[A-Za-z0-9_.:-]{1,64}$", RegexOptions.Compiled);

        private readonly object _gate = new object();
        private readonly Dictionary<string, RoomHost> _rooms = new Dictionary<string, RoomHost>();
        private readonly Dictionary<string, Seat> _seatsByToken = new Dictionary<string, Seat>();
        private readonly Dictionary<string, RoomHost> _roomByPlayer = new Dictionary<string, RoomHost>();
        private readonly Dictionary<string, ClientSession> _online = new Dictionary<string, ClientSession>();

        private readonly IClock _clock;
        private readonly BingoServerOptions _options;
        private readonly AddressLimits _limits;
        private readonly ITileSource _tiles;
        private readonly ILogger _log;
        private readonly Random _random;

        public BingoServer(IClock clock, IOptions<BingoServerOptions> options, AddressLimits limits, ITileSource tiles,
            ILogger<BingoServer> log = null)
            : this(clock, options, limits, tiles, log, null)
        {
        }

        /// <summary>For tests: a seeded <paramref name="random"/> makes modifier rolls repeatable.</summary>
        internal BingoServer(IClock clock, IOptions<BingoServerOptions> options, AddressLimits limits, ITileSource tiles,
            ILogger<BingoServer> log, Random random)
        {
            _clock = clock;
            _options = options.Value;
            _limits = limits;
            _tiles = tiles;
            _log = (ILogger)log ?? NullLogger.Instance;
            _random = random ?? Random.Shared;
        }

        public int RoomCount { get { lock (_gate) return _rooms.Count; } }

        /// <summary>A new connection: a game, or an <paramref name="overlay"/> page.</summary>
        public ClientSession Connect(IClientLink link, bool overlay = false) => new ClientSession(link, overlay);

        /// <summary>One decoded message from a client.</summary>
        public void Receive(ClientSession session, object payload)
        {
            lock (_gate)
            {
                if (session.Overlay)
                {
                    if (!session.Welcomed && payload is WatchRoomMessage watch) OnWatchRoom(session, watch);
                    else Refuse(session, ErrorCodes.BadMessage, "An overlay can only watch one room.");
                    return;
                }

                if (!session.Welcomed)
                {
                    if (payload is HelloMessage hello) OnHello(session, hello);
                    else Refuse(session, ErrorCodes.HelloFirst, "Send hello first.");
                    return;
                }

                switch (payload)
                {
                    case CreateRoomMessage _: OnCreateRoom(session); break;
                    case JoinRoomMessage m: OnJoinRoom(session, m); break;
                    case LeaveRoomMessage _: OnLeaveRoom(session); break;
                    case ListRoomsMessage m: OnListRooms(session, m); break;
                    case SetTeamMessage m: RunCommand(session, room => room.SetTeam(session.PlayerId, m.Team)); break;
                    case SetSettingsMessage m:
                        if (CheckNotPreparing(session)) RunCommand(session, room => room.SetSettings(session.PlayerId, m.Settings?.ToSettings()));
                        break;
                    case SetMapPoolMessage m:
                        if (CheckNotPreparing(session)) RunCommand(session, room => room.SetMapPool(session.PlayerId, m.ToPool()));
                        break;
                    case KickMessage m: OnKick(session, m); break;
                    case StartGameMessage _: OnStartGame(session); break;
                    case ReturnToLobbyMessage _: RunCommand(session, room => room.ReturnToLobby(session.PlayerId)); break;
                    case SubmitScoreMessage m: OnSubmitScore(session, m); break;
                    case SetPlayingMessage m: OnSetPlaying(session, m); break;
                    default: Refuse(session, ErrorCodes.BadMessage, "Not a client message."); break;
                }
            }
        }

        /// <summary>The connection is gone. A seat stays for <see cref="BingoServerOptions.SeatGrace"/>.</summary>
        public void Disconnect(ClientSession session)
        {
            lock (_gate)
            {
                if (session.PlayerId != null && _online.TryGetValue(session.PlayerId, out var live) && live == session)
                    _online.Remove(session.PlayerId);

                var host = session.Room;
                session.Room = null;
                if (session.Overlay)
                {
                    host?.Watchers.RemoveAll(w => w.Session == session);
                    return;
                }
                if (host == null || !host.Seats.TryGetValue(session.PlayerId, out var seat) || seat.Session != session) return;

                seat.Session = null;
                seat.DisconnectedAt = _clock.UtcNow;
                host.Room.SetPlaying(session.PlayerId, null);   // the client says so again if it comes back mid-song
                Broadcast(host, null, new EventDto { Kind = EventKind.PlayerDisconnected, PlayerId = session.PlayerId });
            }
        }

        /// <summary>Time-based work: time limits, expired seats, idle rooms. Called about once a second.</summary>
        public void Tick()
        {
            lock (_gate)
            {
                var now = _clock.UtcNow;
                foreach (var host in _rooms.Values.ToList())
                {
                    var timeCheck = host.Room.CheckTime();
                    if (timeCheck.Events.Count > 0) Broadcast(host, timeCheck.Events);

                    foreach (var seat in host.Seats.Values.Where(s => s.Session == null && now - s.DisconnectedAt >= _options.SeatGrace).ToList())
                    {
                        var left = host.Room.Leave(seat.PlayerId);
                        RemoveSeat(host, seat);
                        Broadcast(host, left.Events);
                    }

                    PassHostIfAway(host, now);

                    bool anyoneConnected = host.Seats.Values.Any(s => s.Session != null);
                    if (anyoneConnected) host.IdleSince = null;
                    else if (host.IdleSince == null) host.IdleSince = now;

                    if (host.Room.IsEmpty) CloseRoom(host, "empty");
                    else if (host.IdleSince.HasValue && now - host.IdleSince.Value >= _options.RoomIdle) CloseRoom(host, "idle");
                    else if (now - host.CreatedAt >= _options.MaxRoomAge) CloseRoom(host, "too old");
                }
                _limits.Prune(now);
            }
        }

        /// <summary>
        /// A host whose connection has been down for <see cref="BingoServerOptions.HostAwayLimit"/> hands host to the
        /// earliest-joined connected player, so the room isn't stuck waiting. It doesn't come back when
        /// they return. Not while maps are being picked: that start belongs to the host who asked for it.
        /// </summary>
        private void PassHostIfAway(RoomHost host, DateTime now)
        {
            var room = host.Room;
            if (host.Preparing || room.HostId == null) return;
            if (!host.Seats.TryGetValue(room.HostId, out var hostSeat) || hostSeat.Session != null) return;
            if (hostSeat.DisconnectedAt == null || now - hostSeat.DisconnectedAt.Value < _options.HostAwayLimit) return;

            var next = room.Players.FirstOrDefault(p => p.Id != room.HostId && host.Seats.TryGetValue(p.Id, out var s) && s.Session != null);
            if (next == null) return;   // nobody here to take over
            var passed = room.TransferHost(next.Id);
            Broadcast(host, passed.Events);
        }

        // ---- Handlers (all called under the lock) ----

        private void OnHello(ClientSession session, HelloMessage hello)
        {
            if (hello.PlayerId == null || !PlayerIdPattern.IsMatch(hello.PlayerId))
            {
                Refuse(session, ErrorCodes.BadMessage, "Invalid player id.");
                return;
            }
            string name = PlayerNames.Clean(hello.Name);
            if (name == null)
            {
                Refuse(session, ErrorCodes.From(RoomError.InvalidName), "Invalid name.");
                return;
            }

            Seat resumed = null;
            if (!string.IsNullOrEmpty(hello.ResumeToken) && _seatsByToken.TryGetValue(hello.ResumeToken, out var seat) && seat.PlayerId == hello.PlayerId)
                resumed = seat;

            if (_online.TryGetValue(hello.PlayerId, out var existing))
            {
                // Only the holder of the seat's token may take over a live connection (a reconnect that beat the old socket's timeout)
                if (resumed == null)
                {
                    Refuse(session, ErrorCodes.AlreadyConnected, "This player is already connected.");
                    return;
                }
                existing.Room = null;
                existing.Link.Send(ProtocolCodec.Encode(new LeftRoomMessage { Reason = LeftReason.Replaced }));
                existing.Link.Close();
            }

            session.PlayerId = hello.PlayerId;
            session.Name = name;
            session.Welcomed = true;
            session.Token = resumed?.Token ?? NewToken();
            _online[session.PlayerId] = session;
            session.Link.Send(ProtocolCodec.Encode(new WelcomeMessage { PlayerId = session.PlayerId, ResumeToken = session.Token, Resumed = resumed != null }));

            if (resumed != null)
            {
                var host = _roomByPlayer[resumed.PlayerId];
                resumed.Session = session;
                resumed.DisconnectedAt = null;
                session.Room = host;
                host.Room.SetPlaying(session.PlayerId, null);   // it may have replaced a connection that was still open
                Broadcast(host, null, new EventDto { Kind = EventKind.PlayerReconnected, PlayerId = session.PlayerId });
            }
        }

        internal const int CasterKeyLength = 8;

        /// <summary>
        /// An overlay page asks to watch a room by its code. A refused page is hung up on. Wrong keys count as wrong
        /// codes do, so neither can be guessed.
        /// </summary>
        private void OnWatchRoom(ClientSession session, WatchRoomMessage message)
        {
            var now = _clock.UtcNow;
            if (!_limits.CanTryJoin(session.Link.Address, now))
            {
                Refuse(session, ErrorCodes.RateLimited, "Too many wrong codes; try again in a minute.");
                return;
            }

            string code = RoomCodes.Normalize(message.Code);
            if (code == null || !_rooms.TryGetValue(code, out var host))
            {
                _limits.RecordFailedJoin(session.Link.Address, now);
                Refuse(session, ErrorCodes.RoomNotFound, "No room with that code.");
                return;
            }

            bool hasKey = !string.IsNullOrWhiteSpace(message.Key);
            if (hasKey && RoomCodes.Normalize(message.Key, CasterKeyLength) != host.CasterKey)
            {
                _limits.RecordFailedJoin(session.Link.Address, now);
                Refuse(session, ErrorCodes.WrongKey, "That caster key isn't for this room.");
                return;
            }
            if (host.Watchers.Count >= _options.MaxWatchersPerRoom)
            {
                Refuse(session, ErrorCodes.ServerFull, "Too many overlays are watching this room.");
                return;
            }

            session.Welcomed = true;
            session.Room = host;
            var watcher = new Watcher { Session = session, HasKey = hasKey };
            host.Watchers.Add(watcher);
            session.Link.Send(ProtocolCodec.Encode(WatcherMessage(host, WatcherView(host, watcher), null, null)));
        }

        private void OnCreateRoom(ClientSession session)
        {
            if (!CheckNotSeated(session)) return;
            if (_rooms.Count >= _options.MaxRooms)
            {
                Send(session, Error(ErrorCodes.ServerFull, "The server has no room for more games right now."));
                return;
            }
            var now = _clock.UtcNow;
            if (!_limits.TryCreateRoom(session.Link.Address, now))
            {
                Send(session, Error(ErrorCodes.RateLimited, "Too many rooms created; try again in a minute."));
                return;
            }

            string code;
            do code = RoomCodes.Generate(bytes => RandomNumberGenerator.Fill(bytes));
            while (_rooms.ContainsKey(code));

            var host = new RoomHost(new Room(code, _clock), now, RoomCodes.Generate(bytes => RandomNumberGenerator.Fill(bytes), CasterKeyLength));
            var joined = host.Room.Join(session.PlayerId, session.Name);
            _rooms[code] = host;
            Seat(host, session);
            _log.LogInformation("Room {Code} created ({Rooms} open)", code, _rooms.Count);
            Broadcast(host, joined.Events);
        }

        private void OnJoinRoom(ClientSession session, JoinRoomMessage message)
        {
            if (!CheckNotSeated(session)) return;
            var now = _clock.UtcNow;
            if (!_limits.CanTryJoin(session.Link.Address, now))
            {
                Send(session, Error(ErrorCodes.RateLimited, "Too many wrong codes; try again in a minute."));
                return;
            }

            string code = RoomCodes.Normalize(message.Code);
            if (code == null || !_rooms.TryGetValue(code, out var host))
            {
                _limits.RecordFailedJoin(session.Link.Address, now);
                Send(session, Error(ErrorCodes.RoomNotFound, "No room with that code."));
                return;
            }

            var joined = host.Room.Join(session.PlayerId, session.Name);
            if (!joined.Ok)
            {
                SendRoomError(session, joined.Error);
                return;
            }
            Seat(host, session);
            Broadcast(host, joined.Events);
        }

        /// <summary>Most rooms one list carries, and the least time between two lists for one connection.</summary>
        internal const int MaxListedRooms = 50;
        internal static readonly TimeSpan RoomListInterval = TimeSpan.FromSeconds(2);

        /// <summary>
        /// The public rooms: lobbies first (fullest first), then games in progress that take new players. Only the code, the host's name and
        /// counts leave the server; a request that comes too soon after the last one is ignored (clients poll). A request may also
        /// ask whether the player's last room would take them back.
        /// </summary>
        private void OnListRooms(ClientSession session, ListRoomsMessage message)
        {
            var now = _clock.UtcNow;
            if (now - session.LastRoomListAt < RoomListInterval) return;
            session.LastRoomListAt = now;

            var rooms = _rooms.Values
                .Where(h => h.Room.Settings.IsPublic && h.Room.HostId != null && h.Room.Phase != RoomPhase.Ended
                            && (h.Room.Phase == RoomPhase.Lobby || h.Room.Settings.HotJoin != HotJoin.No))
                .OrderBy(h => h.Room.Phase == RoomPhase.Lobby ? 0 : 1)
                .ThenBy(h => h.Room.Players.Count >= Room.MaxPlayers ? 1 : 0)
                .ThenByDescending(h => h.Room.Players.Count)
                .ThenBy(h => h.CreatedAt)
                .Take(MaxListedRooms)
                .Select(h => new RoomListEntryDto
                {
                    Code = h.Room.Code,
                    HostName = h.Room.FindPlayer(h.Room.HostId)?.Name,
                    Phase = h.Room.Phase,
                    Players = h.Room.Players.Count,
                    MaxPlayers = Room.MaxPlayers,
                    GridSize = h.Room.Settings.GridSize,
                    TeamCount = h.Room.Settings.TeamCount,
                    Source = h.Room.Settings.Source,
                    HotJoin = h.Room.Settings.HotJoin
                })
                .ToList();
            var list = new RoomListMessage { Rooms = rooms };
            if (message.RejoinCode != null)
            {
                list.RejoinCode = message.RejoinCode;
                list.RejoinOpen = CanRejoin(session, message.RejoinCode, now);
            }
            Send(session, list);
        }

        /// <summary>
        /// Whether the room the player was last in would seat them now, or lacks only a free seat, or null while their address may not try
        /// codes. A miss counts as a wrong code, as in <see cref="OnJoinRoom"/>, so this can't be used to find private rooms.
        /// </summary>
        private bool? CanRejoin(ClientSession session, string typed, DateTime now)
        {
            if (!_limits.CanTryJoin(session.Link.Address, now)) return null;
            string code = RoomCodes.Normalize(typed);
            if (code == null || !_rooms.TryGetValue(code, out var host))
            {
                _limits.RecordFailedJoin(session.Link.Address, now);
                return false;
            }
            // A full room keeps the button (user, 2026-12-15): a seat may free up
            var check = host.Room.CanJoin(session.PlayerId);
            return check == RoomError.None || check == RoomError.RoomFull;
        }

        private void OnLeaveRoom(ClientSession session)
        {
            var host = session.Room;
            if (host == null)
            {
                Send(session, Error(ErrorCodes.NotInARoom, "You are not in a room."));
                return;
            }
            var left = host.Room.Leave(session.PlayerId);
            RemoveSeat(host, host.Seats[session.PlayerId]);
            Send(session, new LeftRoomMessage { Reason = LeftReason.Left });
            Broadcast(host, left.Events);
            if (host.Room.IsEmpty) CloseRoom(host, "empty");
        }

        private void OnKick(ClientSession session, KickMessage message)
        {
            var result = RunCommand(session, room => room.Kick(session.PlayerId, message.PlayerId), broadcast: false);
            if (result == null || !result.Ok) return;

            var host = session.Room;
            var seat = host.Seats[message.PlayerId];
            if (seat.Session != null)
            {
                seat.Session.Room = null;
                Send(seat.Session, new LeftRoomMessage { Reason = LeftReason.Kicked });
            }
            RemoveSeat(host, seat);
            Broadcast(host, result.Events);
        }

        /// <summary>
        /// Starting picks maps first, which can take a few seconds against BeatSaver, so it happens outside the lock:
        /// the room is marked Preparing (everyone sees it), then <see cref="FinishStartAsync"/> starts the game once
        /// the tiles arrive, checking again that the start is still allowed.
        /// </summary>
        private void OnStartGame(ClientSession session)
        {
            var host = session.Room;
            if (host == null)
            {
                Send(session, Error(ErrorCodes.NotInARoom, "You are not in a room."));
                return;
            }
            if (!CheckNotPreparing(session)) return;

            // Everything Start checks except the tiles, so a refused start never asks for maps
            var room = host.Room;
            var refused = room.CheckCanStart(session.PlayerId);
            if (refused != RoomError.None)
            {
                SendRoomError(session, refused);
                return;
            }

            host.Preparing = true;
            Broadcast(host, null);
            var request = new TileRequest(room.Settings, room.MapPool);
            Task<TileResult> picking;
            try { picking = _tiles.GetTilesAsync(request, CancellationToken.None); }
            catch (Exception e) { picking = Task.FromException<TileResult>(e); }
            PendingStart = FinishStartAsync(host, session.PlayerId, picking);
        }

        /// <summary>The latest start still picking maps, for tests to wait on.</summary>
        internal Task PendingStart { get; private set; } = Task.CompletedTask;

        private async Task FinishStartAsync(RoomHost host, string playerId, Task<TileResult> picking)
        {
            TileResult result;
            try
            {
                result = await picking.ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _log.LogWarning("Picking maps for room {Code} failed: {Error}", host.Room.Code, e.Message);
                result = TileResult.Fail(ErrorCodes.BeatSaverUnavailable, "Couldn't reach BeatSaver. Try again in a moment.");
            }

            // A source that finished at once continues here still holding the lock (it is re-entrant)
            lock (_gate)
            {
                host.Preparing = false;
                if (!host.Open) return;
                var starter = host.Seats.TryGetValue(playerId, out var seat) ? seat.Session : null;

                if (result.Tiles == null)
                {
                    if (starter != null) Send(starter, Error(result.ErrorCode, result.Message));
                    Broadcast(host, null);
                    return;
                }

                // Modifiers go on here, the same way for every map source
                var settings = host.Room.Settings;
                var tiles = Modifiers.Roll(result.Tiles, settings.ModifierChance, settings.MaxModifiersPerTile, settings.AllowedModifiers, _random);

                // Still the host, still in the lobby, still someone on a team? Start checks it all again
                var started = host.Room.Start(playerId, tiles);
                if (!started.Ok && starter != null) SendRoomError(starter, started.Error);
                Broadcast(host, started.Events);
                if (started.Ok) _log.LogInformation("Room {Code} started a {Size}x{Size} game", host.Room.Code, host.Room.Settings.GridSize, host.Room.Settings.GridSize);
            }
        }

        private bool CheckNotPreparing(ClientSession session)
        {
            if (session.Room == null || !session.Room.Preparing) return true;
            Send(session, Error(ErrorCodes.Preparing, "The game is starting. Wait a moment."));
            return false;
        }

        private void OnSubmitScore(ClientSession session, SubmitScoreMessage message)
        {
            var result = RunCommand(session, room => room.SubmitScore(session.PlayerId, message.Tile, message.Score));
            if (result == null || !result.Ok) return;
            // A score that beat nothing has no event, but it is in the snapshot: players see their own under the top one
            if (result.Events.Count == 0) Broadcast(session.Room, null);
            Send(session, new ScoreResultMessage { Tile = message.Tile, Claim = result.Claim });
        }

        private void OnSetPlaying(ClientSession session, SetPlayingMessage message)
        {
            int? before = session.Room?.Room.FindPlayer(session.PlayerId)?.PlayingTile;
            var result = RunCommand(session, room => room.SetPlaying(session.PlayerId, message.Tile));
            if (result != null && result.Ok && before != message.Tile) Broadcast(session.Room, null);
        }

        /// <summary>Runs a room command for a seated player: refuses with its error, and broadcasts its events.</summary>
        private CommandResult RunCommand(ClientSession session, Func<Room, CommandResult> command, bool broadcast = true)
        {
            var host = session.Room;
            if (host == null)
            {
                Send(session, Error(ErrorCodes.NotInARoom, "You are not in a room."));
                return null;
            }
            var result = command(host.Room);
            if (!result.Ok) SendRoomError(session, result.Error);
            if (broadcast && result.Events.Count > 0) Broadcast(host, result.Events);
            return result;
        }

        // ---- Seats and rooms ----

        private bool CheckNotSeated(ClientSession session)
        {
            if (session.Room == null && !_roomByPlayer.ContainsKey(session.PlayerId)) return true;
            // A seat kept from a dropped connection also counts, until it is resumed or expires
            Send(session, Error(ErrorCodes.AlreadyInARoom, "You are already in a room."));
            return false;
        }

        private void Seat(RoomHost host, ClientSession session)
        {
            var seat = new Seat { PlayerId = session.PlayerId, Token = session.Token, Session = session };
            host.Seats[seat.PlayerId] = seat;
            _seatsByToken[seat.Token] = seat;
            _roomByPlayer[seat.PlayerId] = host;
            session.Room = host;
        }

        private void RemoveSeat(RoomHost host, Seat seat)
        {
            host.Seats.Remove(seat.PlayerId);
            _seatsByToken.Remove(seat.Token);
            _roomByPlayer.Remove(seat.PlayerId);
            if (seat.Session != null && seat.Session.Room == host) seat.Session.Room = null;
        }

        private void CloseRoom(RoomHost host, string why)
        {
            host.Open = false;
            foreach (var seat in host.Seats.Values.ToList())
            {
                if (seat.Session != null) Send(seat.Session, new LeftRoomMessage { Reason = LeftReason.Closed });
                RemoveSeat(host, seat);
            }
            foreach (var watcher in host.Watchers)
            {
                watcher.Session.Room = null;
                Send(watcher.Session, new LeftRoomMessage { Reason = LeftReason.Closed });
                watcher.Session.Link.Close();
            }
            host.Watchers.Clear();
            _rooms.Remove(host.Room.Code);
            _log.LogInformation("Room {Code} closed: {Why} ({Rooms} open)", host.Room.Code, why, _rooms.Count);
        }

        /// <summary>
        /// The room's snapshot and what happened, to everyone connected in it and to its watchers. Everyone gets the same frame, except in a
        /// running game with fog of war: then each team gets its own, so what a team may not know never leaves the server.
        /// The host's own frame also carries the caster key.
        /// </summary>
        private void Broadcast(RoomHost host, IReadOnlyList<RoomEvent> events, EventDto extra = null)
        {
            var room = host.Room;
            var frames = new Dictionary<RoomViewer, string>();
            foreach (var seat in host.Seats.Values.Where(s => s.Session != null))
            {
                var viewer = room.Fogged ? RoomViewer.Player(room.FindPlayer(seat.PlayerId)?.Team) : RoomViewer.Everything;
                if (seat.PlayerId == room.HostId)
                {
                    var message = Message(host, viewer, events, extra);
                    message.CasterKey = host.CasterKey;
                    Send(seat.Session, message);
                    continue;
                }
                if (!frames.TryGetValue(viewer, out string frame)) frames[viewer] = frame = ProtocolCodec.Encode(Message(host, viewer, events, extra));
                seat.Session.Link.Send(frame);
            }

            frames.Clear();
            foreach (var watcher in host.Watchers)
            {
                var viewer = WatcherView(host, watcher);
                if (!frames.TryGetValue(viewer, out string frame)) frames[viewer] = frame = ProtocolCodec.Encode(WatcherMessage(host, viewer, events, extra));
                watcher.Session.Link.Send(frame);
            }
        }

        private static RoomMessage Message(RoomHost host, RoomViewer viewer, IReadOnlyList<RoomEvent> events, EventDto extra)
        {
            var message = new RoomMessage
            {
                Room = RoomSnapshot.From(host.Room, id => host.Seats.TryGetValue(id, out var s) && s.Session != null, host.Preparing, viewer)
            };
            if (events != null) message.Events.AddRange(events.Select(EventDto.From));
            if (extra != null) message.Events.Add(extra);
            return message;
        }

        private static RoomViewer WatcherView(RoomHost host, Watcher watcher) =>
            watcher.HasKey || !host.Room.Fogged ? RoomViewer.Everything : RoomViewer.Outsider;

        /// <summary>A watcher's copy: the same room, with stand-ins for the player ids.</summary>
        private static RoomMessage WatcherMessage(RoomHost host, RoomViewer viewer, IReadOnlyList<RoomEvent> events, EventDto extra)
        {
            // The extra event is shared with the players' frames, so it is copied before its id changes
            var message = Message(host, viewer, events, extra == null ? null : new EventDto { Kind = extra.Kind, PlayerId = extra.PlayerId });
            var room = message.Room;
            room.HostId = host.PublicId(room.HostId);
            foreach (var player in room.Players) player.Id = host.PublicId(player.Id);
            foreach (var tile in room.Board?.Tiles ?? new List<TileDto>())
            {
                tile.TopPlayerId = host.PublicId(tile.TopPlayerId);
                foreach (var score in tile.Scores ?? new List<PlayerScoreDto>()) score.PlayerId = host.PublicId(score.PlayerId);
            }
            foreach (var e in message.Events) e.PlayerId = host.PublicId(e.PlayerId);
            return message;
        }

        // ---- Replies ----

        private static void Send(ClientSession session, object payload) => session.Link.Send(ProtocolCodec.Encode(payload));

        private static ErrorMessage Error(string code, string message) => new ErrorMessage { Code = code, Message = message };

        /// <summary>A protocol violation: says why, then hangs up.</summary>
        private static void Refuse(ClientSession session, string code, string message)
        {
            Send(session, Error(code, message));
            session.Link.Close();
        }

        private static void SendRoomError(ClientSession session, RoomError error) =>
            Send(session, Error(ErrorCodes.From(error), RoomErrorText(error)));

        private static string RoomErrorText(RoomError error)
        {
            switch (error)
            {
                case RoomError.Banned: return "You were removed from this room.";
                case RoomError.RoomFull: return "This room is full.";
                case RoomError.NotHost: return "Only the host can do that.";
                case RoomError.WrongPhase: return "That can't be done right now.";
                case RoomError.TeamLocked: return "Teams are fixed during a game.";
                case RoomError.JoinClosed: return "That game has already started.";
                case RoomError.SpectatorsOnly: return "Teams can only be picked in the lobby.";
                case RoomError.NoPlayersOnTeams: return "Someone needs to join a team first.";
                case RoomError.InvalidSettings: return "Those settings are out of range.";
                case RoomError.InvalidScore: return "That score isn't possible on this map.";
                case RoomError.InvalidMapPool: return "That playlist can't be used (no maps, too many, or malformed).";
                default: return "That can't be done right now.";
            }
        }

        private static string NewToken()
        {
            var bytes = new byte[32];
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
    }
}
