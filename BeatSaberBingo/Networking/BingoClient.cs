using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberBingo.Configuration;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;

namespace BeatSaberBingo.Networking
{
    internal enum ConnectionState
    {
        Offline,
        Connecting,
        Online,
        /// <summary>The connection dropped while in a room; trying to take the seat back.</summary>
        Reconnecting
    }

    /// <summary>
    /// The game's side of the protocol: connects on demand, says hello, keeps the latest room snapshot,
    /// and takes the seat back after a dropped connection. App-scoped, so it survives the menu → song → menu trip.
    /// Main thread only: UI calls it, and <see cref="BingoConnection"/> raises its events on the main thread.
    /// It never decides anything about the game; it sends what the player did and shows what the server says.
    /// </summary>
    internal sealed class BingoClient : IDisposable
    {
        /// <summary>The public server, on Fly.io. Developer Mode uses its own address instead.</summary>
        public const string PublicServerUrl = "wss://beat-saber-bingo.fly.dev/ws";

        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan WelcomeTimeout = TimeSpan.FromSeconds(10);
        private static readonly int[] ReconnectDelaysSeconds = { 1, 2, 4, 8, 15 };

        private readonly PluginConfig _config;
        private readonly PlatformAccount _platform;
        private BingoConnection _connection;
        private Task<bool> _connecting;
        private TaskCompletionSource<string> _welcome;
        private bool _disposed;
        /// <summary>Whether the last welcome took back a seat (the room snapshot follows it).</summary>
        private bool _resumedSeat;
        /// <summary>The saved room code the server last said would seat the player, or null.</summary>
        private string _rejoinOpenFor;
        /// <summary>The room code the last list request asked about.</summary>
        private string _rejoinAsked;
        /// <summary>The server answered a Rejoin question without an answer: it predates the check, so Rejoin shows unchecked.</summary>
        private bool _rejoinUnchecked;
        /// <summary>A Create was sent: its room snapshot gets the host's saved settings.</summary>
        private bool _applySavedSettings;
        /// <summary>The host's settings changes on their way, shown before the server answers.</summary>
        private readonly SettingsRequests _settings = new SettingsRequests();
        /// <summary>Bumped by each change, so only the last of a burst sends.</summary>
        private int _settingsChange;
        private static readonly TimeSpan SettingsPause = TimeSpan.FromMilliseconds(400);

        public BingoClient(PluginConfig config, PlatformAccount platform)
        {
            _config = config;
            _platform = platform;
        }

        public ConnectionState State { get; private set; } = ConnectionState.Offline;
        /// <summary>Why the client is offline or what last went wrong, for the player; null when there's nothing to say.</summary>
        public string Problem { get; private set; }
        public string PlayerId { get; private set; }
        /// <summary>The room as the server last described it; null when not in one.</summary>
        public RoomSnapshot Room { get; private set; }

        /// <summary>The link to this room's overlay page for casters; null unless this player is the host.</summary>
        public string CasterLink => IsHost ? Core.Protocol.CasterLink.For(ServerUrl, Room.Code, _casterKey) : null;
        private string _casterKey;

        public bool IsHost => Room != null && Room.HostId == PlayerId;
        public PlayerDto Me => Room?.Players.Find(p => p.Id == PlayerId);

        /// <summary>The room's settings as this player should see them: the host's own choice while it is on its way.</summary>
        public SettingsDto Settings => Room == null ? null : _settings.Shown(Room.Settings);

        /// <summary><see cref="State"/> or <see cref="Problem"/> changed.</summary>
        public event Action StateChanged;
        /// <summary>A new room snapshot arrived, with what happened.</summary>
        public event Action<IReadOnlyList<EventDto>> RoomChanged;
        /// <summary>No longer in a room, with a player-facing reason (null when the player left by choice).</summary>
        public event Action<string> LeftRoom;
        /// <summary>The server refused something, as player-facing text.</summary>
        public event Action<string> Refused;

        /// <summary>The public rooms as the server last listed them (see <see cref="RequestRoomList"/>).</summary>
        public IReadOnlyList<RoomListEntryDto> PublicRooms { get; private set; } = new RoomListEntryDto[0];
        public event Action PublicRoomsChanged;

        // ---- Commands from the UI ----

        // Connecting says hello with the saved resume token, which may put the player straight back in their room.
        // Then a Create or Join would only be refused ("already in a room"), so it isn't sent.

        public async void CreateRoom()
        {
            try
            {
                if (!await EnsureOnlineAsync() || _resumedSeat || Room != null) return;
                _applySavedSettings = true;
                Send(new CreateRoomMessage());
            }
            catch (Exception e) { Plugin.Log.Error(e); }
        }

        /// <summary>Saves settings this player sent as host, for the next room they create.</summary>
        public void RememberSettings(SettingsDto settings) => _config.SavedRoomSettings = ProtocolCodec.EncodeSettings(settings);

        /// <summary>Saves the playlist this player picked as host, for their next Playlist room.</summary>
        public void RememberPlaylist(string title) => _config.SavedPlaylist = title ?? "";

        /// <summary>The playlist title saved by <see cref="RememberPlaylist"/>, or null.</summary>
        public string SavedPlaylist => string.IsNullOrEmpty(_config.SavedPlaylist) ? null : _config.SavedPlaylist;

        /// <summary>
        /// Sends the saved settings to the room this player just created. The server checks them like any change;
        /// Playlist falls back to BeatSaver without the playlist library.
        /// </summary>
        private void ApplySavedSettings()
        {
            var saved = ProtocolCodec.DecodeSettings(_config.SavedRoomSettings);
            if (saved == null) return;
            if (saved.Source == Core.Maps.MapSource.Playlist && !Gameplay.LocalPlaylists.Available) saved.Source = Core.Maps.MapSource.BeatSaver;
            if (ProtocolCodec.EncodeSettings(saved) == ProtocolCodec.EncodeSettings(Room.Settings)) return;
            SetSettings(saved);
        }

        /// <summary>
        /// Asks for the public rooms; the answer raises <see cref="PublicRoomsChanged"/>. Connects first if needed.
        /// Only for Home: a player in a room has no use for the list.
        /// </summary>
        public async void RequestRoomList()
        {
            try
            {
                if (!await EnsureOnlineAsync() || Room != null || State != ConnectionState.Online) return;
                _rejoinAsked = LastRoomCode;
                Send(new ListRoomsMessage { RejoinCode = _rejoinAsked });
            }
            catch (Exception e) { Plugin.Log.Error(e); }
        }

        public async void JoinRoom(string code)
        {
            try { if (await EnsureOnlineAsync() && !_resumedSeat && Room == null) Send(new JoinRoomMessage { Code = code }); }
            catch (Exception e) { Plugin.Log.Error(e); }
        }

        private string ServerUrl => _config.DeveloperMode ? _config.DevServerUrl : PublicServerUrl;

        /// <summary>The room the player may still have a seat in (see <see cref="Rejoin"/>), or null.</summary>
        public string LastRoomCode => string.IsNullOrEmpty(_config.LastRoomCode) ? null : _config.LastRoomCode;

        /// <summary>
        /// Whether to offer <see cref="Rejoin"/>: the room list answer said <see cref="LastRoomCode"/> would seat the player
        /// (or the server is too old to say). A room that wouldn't is forgotten when the answer comes.
        /// </summary>
        public bool CanRejoin => LastRoomCode != null && (LastRoomCode == _rejoinOpenFor || _rejoinUnchecked);

        /// <summary>
        /// Back into <see cref="LastRoomCode"/> after a dropped connection or a restart: connecting takes the seat back
        /// if the server still keeps it; if it doesn't, this joins the room again by its code (as a new seat).
        /// </summary>
        public async void Rejoin()
        {
            try
            {
                string code = LastRoomCode;
                if (!await EnsureOnlineAsync() || _resumedSeat || Room != null || code == null) return;
                // The seat is gone: join as anyone would. If the room is gone too, the error says so and the button goes away
                _config.LastRoomCode = "";
                Send(new JoinRoomMessage { Code = code });
            }
            catch (Exception e) { Plugin.Log.Error(e); }
        }

        public void LeaveRoom()
        {
            FlushSettings();
            Send(new LeaveRoomMessage());
        }

        public void SetTeam(int? team) => Send(new SetTeamMessage { Team = team });
        public void SetSettings(SettingsDto settings) => Send(new SetSettingsMessage { Settings = settings });

        /// <summary>
        /// The host changed a setting: it shows at once and is sent after a short pause in clicking, so a burst of clicks
        /// is one message and the server's answers to earlier clicks never move the controls back.
        /// </summary>
        public async void ChangeSettings(SettingsDto next)
        {
            try
            {
                _settings.Change(next);
                int change = ++_settingsChange;
                await Task.Delay(SettingsPause);
                if (change == _settingsChange) FlushSettings();
            }
            catch (Exception e) { Plugin.Log.Error(e); }
        }

        /// <summary>Sends a settings change still waiting for its pause, and saves it for the next room.</summary>
        public void FlushSettings()
        {
            var next = _settings.TakeUnsent();
            if (next == null) return;
            SetSettings(next);
            RememberSettings(next);   // only the host changes settings: someone else's room is never saved
        }

        public void SetMapPool(SetMapPoolMessage pool) => Send(pool);
        public void Kick(string playerId) => Send(new KickMessage { PlayerId = playerId });
        public void StartGame()
        {
            FlushSettings();   // the server handles messages in order, so the game starts with the change
            Send(new StartGameMessage());
        }

        public void ReturnToLobby() => Send(new ReturnToLobbyMessage());
        /// <summary>
        /// A cleared run's score, for the game it was started in (room code + start time). Refused here if that game
        /// is over; held and sent after a reconnect if the connection dropped during the song.
        /// </summary>
        public void SubmitRun(string roomCode, DateTime? gameStartedAt, int tile, int score)
        {
            if (!IsCurrentGame(roomCode, gameStartedAt))
            {
                Refused?.Invoke("The game ended before your run finished, so it doesn't count.");
                return;
            }
            _pendingRun = new PendingRun { RoomCode = roomCode, StartedAt = gameStartedAt, Tile = tile, Score = score };
            SendPendingRun();
        }

        /// <summary>
        /// The tile the player is playing in the room's current game, or null once the run is over, so the others can see it.
        /// Kept through a dropped connection and said again after it.
        /// </summary>
        public void SetPlaying(int? tile)
        {
            _playing = tile.HasValue && Room != null ? new PlayingTile { RoomCode = Room.Code, StartedAt = Room.StartedAt, Tile = tile.Value } : null;
            SyncPlaying();
        }

        private sealed class PlayingTile
        {
            public string RoomCode;
            public DateTime? StartedAt;
            public int Tile;
        }

        private PlayingTile _playing;
        /// <summary>The tile the server was last told on this connection.</summary>
        private int? _toldPlaying;

        /// <summary>Tells the server what is being played when it doesn't know yet. A run that outlasts its game counts as none.</summary>
        private void SyncPlaying()
        {
            if (State != ConnectionState.Online || _connection == null || Room == null) return;
            int? tile = _playing != null && IsCurrentGame(_playing.RoomCode, _playing.StartedAt) ? _playing.Tile : (int?)null;
            if (tile == _toldPlaying) return;
            _toldPlaying = tile;
            _connection.Send(new SetPlayingMessage { Tile = tile });
        }

        private sealed class PendingRun
        {
            public string RoomCode;
            public DateTime? StartedAt;
            public int Tile;
            public int Score;
        }

        private PendingRun _pendingRun;

        private bool IsCurrentGame(string roomCode, DateTime? startedAt) =>
            Room != null && Room.Code == roomCode && Room.StartedAt == startedAt && Room.Phase == RoomPhase.Running;

        /// <summary>Sends a held run once online, or drops it if its game is gone.</summary>
        private void SendPendingRun()
        {
            var run = _pendingRun;
            if (run == null || State != ConnectionState.Online || _connection == null) return;
            _pendingRun = null;
            if (IsCurrentGame(run.RoomCode, run.StartedAt))
                _connection.Send(new SubmitScoreMessage { Tile = run.Tile, Score = run.Score });
        }

        /// <summary>Hangs up on purpose (leaving the Bingo screens while not in a room).</summary>
        public void Disconnect()
        {
            if (State == ConnectionState.Offline) return;
            CloseConnection();
            Room = null;
            SetState(ConnectionState.Offline, null);
        }

        /// <summary>Where the client would connect, or why it can't.</summary>
        public bool TryGetServer(out Uri uri, out string problem)
        {
            uri = null;
            string url = ServerUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                problem = "DevServerUrl is empty. Set it in the config.";
                return false;
            }
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri) || (uri.Scheme != "ws" && uri.Scheme != "wss"))
            {
                problem = "The server address is not valid.";
                return false;
            }
            // Unencrypted only for a developer's own local server
            if (uri.Scheme == "ws" && !_config.DeveloperMode)
            {
                problem = "The server address must be secure (wss://).";
                return false;
            }
            problem = null;
            return true;
        }

        public void Dispose()
        {
            _disposed = true;
            CloseConnection();
        }

        // ---- Connecting ----

        private Task<bool> EnsureOnlineAsync()
        {
            if (State == ConnectionState.Online) return Task.FromResult(true);
            if (_connecting != null) return _connecting;
            var task = ConnectAsync();
            if (!task.IsCompleted) _connecting = task;
            return task;
        }

        private async Task<bool> ConnectAsync()
        {
            try
            {
                SetState(ConnectionState.Connecting, null);
                string problem = await OpenAsync();
                if (problem == null)
                {
                    SetState(ConnectionState.Online, null);
                    return true;
                }
                GoOffline(problem);
                return false;
            }
            finally
            {
                _connecting = null;
            }
        }

        /// <summary>Opens a connection and says hello. Returns null once welcomed, or what went wrong.</summary>
        private async Task<string> OpenAsync()
        {
            CloseConnection();
            if (!TryGetServer(out var uri, out var problem)) return problem;

            UserInfo user;
            try { user = await _platform.GetUserAsync(); }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Couldn't read the platform user: {e.Message}");
                user = null;
            }
            if (user == null || string.IsNullOrEmpty(user.platformUserId)) return "Couldn't read your platform account.";

            var connection = new BingoConnection();
            connection.MessageReceived += OnMessage;
            connection.Closed += reason => OnClosed(connection, reason);
            _connection = connection;
            _welcome = new TaskCompletionSource<string>();
            var welcome = _welcome;

            try
            {
                await connection.ConnectAsync(uri, ConnectTimeout);
            }
            catch (Exception e)
            {
                Plugin.Log.Info($"Couldn't connect to {uri}: {e.Message}");
                if (_connection == connection) CloseConnection();
                return "Couldn't reach the server.";
            }
            if (_connection != connection) return "Connection cancelled.";

            string platform = user.platform.ToString().ToLowerInvariant();
            connection.Send(new HelloMessage
            {
                PlayerId = $"{platform}:{user.platformUserId}",
                Name = user.userName,
                Platform = platform,
                ModVersion = Plugin.Metadata.HVersion.ToString(),
                ResumeToken = string.IsNullOrEmpty(_config.ResumeToken) ? null : _config.ResumeToken
            });

            var first = await Task.WhenAny(welcome.Task, Task.Delay(WelcomeTimeout));
            if (first != welcome.Task)
            {
                CloseConnection();
                return "The server didn't answer.";
            }
            if (welcome.Task.Result != null)
            {
                CloseConnection();
                return welcome.Task.Result;
            }
            Plugin.Log.Info($"Connected to {uri} as {PlayerId}.");
            return null;
        }

        private void OnClosed(BingoConnection connection, string reason)
        {
            if (connection != _connection) return;   // an old connection
            _connection = null;
            Plugin.Log.Info($"Bingo connection ended: {reason}.");

            if (_welcome != null && !_welcome.Task.IsCompleted)
            {
                _welcome.TrySetResult("The server closed the connection.");
                return;   // OpenAsync reports it
            }
            if (State != ConnectionState.Online) return;

            if (Room != null && !_disposed) Reconnect();
            else GoOffline(null);
        }

        /// <summary>Tries to take the seat back a few times before giving up.</summary>
        private async void Reconnect()
        {
            try
            {
                SetState(ConnectionState.Reconnecting, "Reconnecting...");
                string problem = null;
                foreach (int delay in ReconnectDelaysSeconds)
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay));
                    if (_disposed || State != ConnectionState.Reconnecting) return;   // the player gave up or hung up meanwhile
                    problem = await OpenAsync();
                    if (problem == null)
                    {
                        SetState(ConnectionState.Online, null);
                        SyncPlaying();   // the seat's snapshot may have come before this
                        return;
                    }
                    if (State != ConnectionState.Reconnecting) return;
                }
                GoOffline("Lost the connection to the server.");
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
                GoOffline("Lost the connection to the server.");
            }
        }

        // ---- Messages from the server ----

        /// <summary>Reads whether the saved room would take the player back.</summary>
        private void OnRejoinAnswer(RoomListMessage list)
        {
            if (list.RejoinCode == null)
            {
                if (_rejoinAsked != null) _rejoinUnchecked = true;   // asked, but the server doesn't know the question
                return;
            }
            if (list.RejoinCode != LastRoomCode) return;   // an answer about a code the player has since moved on from
            // Null means "can't say now" (too many wrong codes from this address): keep what we knew and ask again next time
            if (list.RejoinOpen == true) _rejoinOpenFor = list.RejoinCode;
            else if (list.RejoinOpen == false)
            {
                // Gone, full, closed to joining or banned: forget it, so Rejoin doesn't come back for this room
                _rejoinOpenFor = null;
                _config.LastRoomCode = "";
            }
        }

        private void OnMessage(object message)
        {
            switch (message)
            {
                case WelcomeMessage welcome:
                    PlayerId = welcome.PlayerId;
                    _resumedSeat = welcome.Resumed;
                    _rejoinUnchecked = false;   // maybe a newer server: ask again
                    _settings.Reset();   // a change sent before a drop may be lost
                    _toldPlaying = null;   // the server forgets it with the connection
                    _config.ResumeToken = welcome.ResumeToken ?? "";
                    if (!welcome.Resumed && Room != null)
                    {
                        // Reconnected, but the seat had expired
                        Room = null;
                        _config.LastRoomCode = "";
                        LeftRoom?.Invoke("Your seat in the room expired.");
                    }
                    _welcome?.TrySetResult(null);
                    break;

                case ErrorMessage error:
                    _applySavedSettings = false;   // a refused Create; an error in a room comes after its first snapshot anyway
                    _settings.Answered();
                    string text = ClientText.Error(error);
                    if (_welcome != null && !_welcome.Task.IsCompleted) _welcome.TrySetResult(text);
                    else Refused?.Invoke(text);
                    break;

                case RoomMessage room:
                    Room = room.Room;
                    _casterKey = room.CasterKey;
                    _settings.Answered();
                    _resumedSeat = false;   // the restored seat's snapshot has arrived; commands work again
                    _config.LastRoomCode = room.Room?.Code ?? "";
                    if (_applySavedSettings && Room != null)
                    {
                        _applySavedSettings = false;
                        if (IsHost && Room.Phase == RoomPhase.Lobby) ApplySavedSettings();
                    }
                    RoomChanged?.Invoke(room.Events);
                    SendPendingRun();
                    SyncPlaying();
                    break;

                case RoomListMessage list:
                    PublicRooms = list.Rooms ?? new List<RoomListEntryDto>();
                    OnRejoinAnswer(list);
                    PublicRoomsChanged?.Invoke();
                    break;

                case LeftRoomMessage left:
                    Room = null;
                    _toldPlaying = null;
                    _applySavedSettings = false;
                    _resumedSeat = false;
                    _settings.Reset();
                    _config.LastRoomCode = "";   // left, kicked, closed or taken over: no seat to come back to
                    if (left.Reason == LeftReason.Replaced)
                    {
                        // Another game took this seat; this connection is about to be closed by the server
                        CloseConnection();
                        SetState(ConnectionState.Offline, ClientText.Left(left.Reason));
                    }
                    LeftRoom?.Invoke(ClientText.Left(left.Reason));
                    break;

                case ScoreResultMessage score:
                    Plugin.Log.Info($"Tile {score.Tile} score: {score.Claim}");   // the room snapshot shows the change
                    break;
            }
        }

        // ---- Helpers ----

        private void Send(object message)
        {
            if (_connection == null || State != ConnectionState.Online)
            {
                Refused?.Invoke(State == ConnectionState.Reconnecting ? "Reconnecting..." : "Not connected.");
                return;
            }
            _connection.Send(message);
        }

        private void GoOffline(string problem)
        {
            CloseConnection();
            bool wasInRoom = Room != null;
            _settings.Reset();
            Room = null;
            _applySavedSettings = false;
            SetState(ConnectionState.Offline, problem);
            if (wasInRoom) LeftRoom?.Invoke(problem);
        }

        private void CloseConnection()
        {
            var connection = _connection;
            _connection = null;
            connection?.Close();
        }

        private void SetState(ConnectionState state, string problem)
        {
            State = state;
            Problem = problem;
            StateChanged?.Invoke();
            SendPendingRun();
        }
    }
}
