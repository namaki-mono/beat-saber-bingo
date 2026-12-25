using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Server;
using Microsoft.Extensions.Options;
using Xunit;

namespace BeatSaberBingo.Tests
{
    /// <summary>Caster overlays: watching a room without a seat in it.</summary>
    public class WatchTests
    {
        private readonly FakeClock _clock = new FakeClock();
        private readonly BingoServerOptions _options = new BingoServerOptions();
        private readonly BingoServer _server;
        private readonly Dictionary<string, (ClientSession Session, FakeLink Link)> _players = new Dictionary<string, (ClientSession, FakeLink)>();
        private string _code;

        public WatchTests()
        {
            var options = Options.Create(_options);
            _server = new BingoServer(_clock, options, new AddressLimits(options), new PlaceholderTileSource());
        }

        private void Join(string id, int team)
        {
            var link = new FakeLink();
            var session = _server.Connect(link);
            _players[id] = (session, link);
            Send(id, new HelloMessage { PlayerId = id, Name = "Name of " + id.Substring(6) });
            if (_code == null)
            {
                Send(id, new CreateRoomMessage());
                _code = link.Room.Code;
            }
            else Send(id, new JoinRoomMessage { Code = _code });
            Send(id, new SetTeamMessage { Team = team });
        }

        private void Send(string id, object message) => _server.Receive(_players[id].Session, message);

        /// <summary>steam:red (host) and steam:blue in a running game, where blue holds tile 3, red scored lower on it and blue plays tile 7.</summary>
        private void Game(bool fogOfWar)
        {
            Join("steam:red", 0);
            Join("steam:blue", 1);
            Send("steam:red", new SetSettingsMessage { Settings = SettingsDto.From(new RoomSettings(2, 5, null, fogOfWar: fogOfWar)) });
            Send("steam:red", new StartGameMessage());
            Send("steam:blue", new SubmitScoreMessage { Tile = 3, Score = 500 });
            Send("steam:red", new SubmitScoreMessage { Tile = 3, Score = 400 });
            Send("steam:blue", new SetPlayingMessage { Tile = 7 });
        }

        private string Key => _players["steam:red"].Link.Last<RoomMessage>().CasterKey;

        private (ClientSession Session, FakeLink Link) Watch(string code, string key = null, string address = "10.0.0.9")
        {
            var link = new FakeLink(address);
            var session = _server.Connect(link, overlay: true);
            _server.Receive(session, new WatchRoomMessage { Code = code, Key = key });
            return (session, link);
        }

        private static int Scores(FakeLink link) => link.Room.Board.Tiles[3].Scores?.Count ?? 0;
        private static int Playing(FakeLink link) => link.Room.Players.Count(p => p.Playing.HasValue);

        [Fact]
        public void The_code_alone_shows_everything_without_fog()
        {
            Game(fogOfWar: false);
            var link = Watch(_code.ToLowerInvariant()).Link;
            Assert.Equal((2, 1), (Scores(link), Playing(link)));
        }

        [Fact]
        public void Under_fog_the_code_alone_shows_only_what_every_team_may_know()
        {
            Game(fogOfWar: true);
            var link = Watch(_code).Link;
            Assert.Equal((0, 0), (Scores(link), Playing(link)));
            Assert.Equal((1, 500), (link.Room.Board.Tiles[3].Team, link.Room.Board.Tiles[3].TopScore));

            // Later snapshots too
            Send("steam:red", new SubmitScoreMessage { Tile = 3, Score = 450 });
            Assert.Equal((0, 0), (Scores(link), Playing(link)));
        }

        [Fact]
        public void The_key_lifts_the_fog()
        {
            Game(fogOfWar: true);
            var link = Watch(_code, Key).Link;
            Assert.Equal((2, 1), (Scores(link), Playing(link)));
            Send("steam:red", new SetPlayingMessage { Tile = 8 });
            Assert.Equal((2, 2), (Scores(link), Playing(link)));
        }

        [Fact]
        public void Only_the_host_is_told_the_key()
        {
            Game(fogOfWar: true);
            string key = Key;
            Assert.Equal(BingoServer.CasterKeyLength, key.Length);
            var watcher = Watch(_code, key).Link;
            Send("steam:red", new SetPlayingMessage { Tile = 8 });
            Assert.All(_players["steam:blue"].Link.Received.Concat(watcher.Received).OfType<RoomMessage>(), m => Assert.Null(m.CasterKey));

            // It goes along when the host changes, so a running cast keeps working
            Send("steam:red", new LeaveRoomMessage());
            Assert.Equal(key, _players["steam:blue"].Link.Last<RoomMessage>().CasterKey);
            Assert.False(watcher.Closed);
        }

        [Fact]
        public void Watchers_never_get_a_player_id()
        {
            Game(fogOfWar: false);
            var link = Watch(_code).Link;
            Send("steam:red", new SubmitScoreMessage { Tile = 3, Score = 600 });
            _server.Disconnect(_players["steam:blue"].Session);
            Assert.Equal(3, link.Received.Count);
            foreach (var message in link.Received) Assert.DoesNotContain("steam:", ProtocolCodec.Encode(message));

            // The stand-ins still tell who is who
            string red = link.Room.Players.Single(p => p.Name == "Name of red").Id;
            Assert.Equal(red, link.Room.HostId);
            Assert.Equal(red, link.Room.Board.Tiles[3].TopPlayerId);
            Assert.Contains(link.Room.Board.Tiles[3].Scores, s => s.PlayerId == red && s.Score == 600);
            Assert.NotEqual(red, Assert.Single(link.Last<RoomMessage>().Events).PlayerId);

            // The players' own frames keep the real ones
            Assert.Equal("steam:blue", Assert.Single(_players["steam:red"].Link.Last<RoomMessage>().Events).PlayerId);
        }

        [Fact]
        public void A_wrong_code_or_key_is_refused_and_counts_toward_the_limit()
        {
            Game(fogOfWar: true);
            for (int i = 0; i < _options.FailedJoinsPerMinute; i++)
            {
                bool wrongKey = i % 2 == 0;
                var link = Watch(wrongKey ? _code : "????", wrongKey ? "22222222" : null).Link;
                Assert.Equal(wrongKey ? ErrorCodes.WrongKey : ErrorCodes.RoomNotFound, link.LastError.Code);
                Assert.True(link.Closed);
            }
            Assert.Equal(ErrorCodes.RateLimited, Watch(_code, Key).Link.LastError.Code);
            Assert.True(Watch(_code, Key, "10.0.0.10").Link.Got<RoomMessage>());
            _clock.Advance(TimeSpan.FromMinutes(1));
            Assert.True(Watch(_code, Key).Link.Got<RoomMessage>());
        }

        [Fact]
        public void A_room_takes_only_so_many_watchers()
        {
            _options.MaxWatchersPerRoom = 2;
            Game(fogOfWar: false);
            var first = Watch(_code);
            Watch(_code);
            Assert.Equal(ErrorCodes.ServerFull, Watch(_code).Link.LastError.Code);

            _server.Disconnect(first.Session);
            Assert.True(Watch(_code).Link.Got<RoomMessage>());
        }

        [Fact]
        public void A_watcher_can_only_watch_and_a_game_cannot()
        {
            Game(fogOfWar: false);
            var watcher = Watch(_code);
            _server.Receive(watcher.Session, new SubmitScoreMessage { Tile = 3, Score = 900 });
            Assert.Equal(ErrorCodes.BadMessage, watcher.Link.LastError.Code);
            Assert.True(watcher.Link.Closed);

            var hello = new FakeLink();
            _server.Receive(_server.Connect(hello, overlay: true), new HelloMessage { PlayerId = "steam:x", Name = "X" });
            Assert.Equal(ErrorCodes.BadMessage, hello.LastError.Code);

            Send("steam:blue", new WatchRoomMessage { Code = _code });
            Assert.Equal(ErrorCodes.BadMessage, _players["steam:blue"].Link.LastError.Code);
        }

        [Fact]
        public void A_watcher_is_not_in_the_room_and_does_not_keep_it_open()
        {
            Game(fogOfWar: false);
            _players["steam:blue"].Link.Clear();
            var watcher = Watch(_code).Link;
            Assert.Empty(_players["steam:blue"].Link.Received);
            Assert.Equal(2, watcher.Room.Players.Count);

            Send("steam:red", new LeaveRoomMessage());
            Send("steam:blue", new LeaveRoomMessage());
            _server.Tick();
            Assert.Equal(0, _server.RoomCount);
            Assert.Equal(LeftReason.Closed, watcher.Last<LeftRoomMessage>().Reason);
            Assert.True(watcher.Closed);
        }

        [Theory]
        [InlineData("wss://bingo.example/ws", "https://bingo.example/overlay/#code=AB23&key=K")]
        [InlineData("ws://localhost:7300/ws", "http://localhost:7300/overlay/#code=AB23&key=K")]
        [InlineData("nonsense", null)]
        public void The_link_points_at_the_server_the_game_uses(string server, string link) =>
            Assert.Equal(link, CasterLink.For(server, "AB23", "K"));

        [Fact]
        public void An_older_server_gives_no_link() => Assert.Null(CasterLink.For("wss://bingo.example/ws", "AB23", null));
    }
}
