using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Core.Rules;
using BeatSaberBingo.Server;
using Microsoft.Extensions.Options;
using Xunit;

namespace BeatSaberBingo.Tests
{
    /// <summary>A connection that records what the server sends it.</summary>
    internal sealed class FakeLink : IClientLink
    {
        private readonly List<object> _received = new List<object>();
        public FakeLink(string address = "10.0.0.1") { Address = address; }

        public string Address { get; }
        public bool Closed { get; private set; }

        public void Send(string frame)
        {
            Assert.True(ProtocolCodec.TryDecode(frame, out var payload, out var error), $"server sent an undecodable frame ({error})");
            _received.Add(payload);
        }

        public void Close() => Closed = true;

        public IReadOnlyList<object> Received => _received;
        public T Last<T>() => _received.OfType<T>().Last();
        public bool Got<T>() => _received.OfType<T>().Any();
        public ErrorMessage LastError => Last<ErrorMessage>();
        public RoomSnapshot Room => Last<RoomMessage>().Room;
        public void Clear() => _received.Clear();
    }

    public class ServerTests
    {
        private readonly FakeClock _clock = new FakeClock();
        private readonly BingoServerOptions _options = new BingoServerOptions();
        private readonly BingoServer _server;

        public ServerTests()
        {
            var options = Options.Create(_options);
            _server = new BingoServer(_clock, options, new AddressLimits(options), new PlaceholderTileSource());
        }

        private (ClientSession session, FakeLink link) Connect(string playerId, string name = null, string token = null, string address = "10.0.0.1")
        {
            var link = new FakeLink(address);
            var session = _server.Connect(link);
            _server.Receive(session, new HelloMessage { PlayerId = playerId, Name = name ?? playerId, ResumeToken = token });
            return (session, link);
        }

        private string CreateRoom(ClientSession session, FakeLink link)
        {
            _server.Receive(session, new CreateRoomMessage());
            return link.Room.Code;
        }

        // ---- Hello ----

        [Fact]
        public void Hello_is_answered_with_a_welcome_and_a_resume_token()
        {
            var (_, link) = Connect("7656");
            var welcome = link.Last<WelcomeMessage>();
            Assert.Equal("7656", welcome.PlayerId);
            Assert.False(string.IsNullOrEmpty(welcome.ResumeToken));
        }

        [Fact]
        public void Anything_before_hello_is_refused_and_hangs_up()
        {
            var link = new FakeLink();
            _server.Receive(_server.Connect(link), new CreateRoomMessage());

            Assert.Equal(ErrorCodes.HelloFirst, link.LastError.Code);
            Assert.True(link.Closed);
        }

        [Theory]
        [InlineData("")]
        [InlineData("has space")]
        [InlineData("<script>")]
        public void Hello_with_a_bad_player_id_is_refused(string playerId)
        {
            var (_, link) = Connect(playerId, "Name");
            Assert.Equal(ErrorCodes.BadMessage, link.LastError.Code);
            Assert.True(link.Closed);
        }

        [Fact]
        public void A_second_connection_for_a_connected_player_is_refused_without_the_token()
        {
            Connect("a");
            var (_, second) = Connect("a");

            Assert.Equal(ErrorCodes.AlreadyConnected, second.LastError.Code);
            Assert.True(second.Closed);
        }

        [Fact]
        public void Server_messages_from_a_client_are_refused()
        {
            var (session, link) = Connect("a");
            _server.Receive(session, new WelcomeMessage());
            Assert.Equal(ErrorCodes.BadMessage, link.LastError.Code);
        }

        // ---- Rooms ----

        [Fact]
        public void Creating_a_room_seats_the_creator_as_host()
        {
            var (session, link) = Connect("a", "Alice");
            string code = CreateRoom(session, link);

            Assert.Equal(code, RoomCodes.Normalize(code));
            Assert.Equal("a", link.Room.HostId);
            Assert.Equal(("Alice", true), (link.Room.Players.Single().Name, link.Room.Players.Single().Connected));
            Assert.Equal(1, _server.RoomCount);
        }

        [Fact]
        public void Joining_by_code_tells_everyone()
        {
            var (a, aLink) = Connect("a");
            string code = CreateRoom(a, aLink);
            var (b, bLink) = Connect("b", "Bob");

            _server.Receive(b, new JoinRoomMessage { Code = code.ToLowerInvariant() });

            Assert.Equal(2, bLink.Room.Players.Count);
            Assert.Equal(2, aLink.Room.Players.Count);
            Assert.Contains(aLink.Last<RoomMessage>().Events, e => e.Kind == EventKind.PlayerJoined && e.PlayerId == "b" && e.Name == "Bob");
        }

        [Fact]
        public void A_wrong_code_is_not_found_and_repeated_guesses_are_rate_limited()
        {
            var (b, link) = Connect("b");
            for (int i = 0; i < _options.FailedJoinsPerMinute; i++)
            {
                _server.Receive(b, new JoinRoomMessage { Code = "ZZZZ" });
                Assert.Equal(ErrorCodes.RoomNotFound, link.LastError.Code);
            }

            _server.Receive(b, new JoinRoomMessage { Code = "ZZZZ" });
            Assert.Equal(ErrorCodes.RateLimited, link.LastError.Code);

            _clock.Advance(TimeSpan.FromMinutes(1));
            _server.Receive(b, new JoinRoomMessage { Code = "ZZZZ" });
            Assert.Equal(ErrorCodes.RoomNotFound, link.LastError.Code);
        }

        [Fact]
        public void Room_creation_is_rate_limited_per_address()
        {
            for (int i = 0; i < _options.RoomsCreatedPerAddressPerMinute; i++)
            {
                var (s, l) = Connect($"p{i}");
                CreateRoom(s, l);
            }
            var (late, lateLink) = Connect("late");
            _server.Receive(late, new CreateRoomMessage());
            Assert.Equal(ErrorCodes.RateLimited, lateLink.LastError.Code);

            var (other, otherLink) = Connect("other", address: "10.0.0.2");
            _server.Receive(other, new CreateRoomMessage());
            Assert.True(otherLink.Got<RoomMessage>());
        }

        [Fact]
        public void A_player_is_in_one_room_at_a_time()
        {
            var (a, link) = Connect("a");
            CreateRoom(a, link);
            _server.Receive(a, new CreateRoomMessage());
            Assert.Equal(ErrorCodes.AlreadyInARoom, link.LastError.Code);
        }

        [Fact]
        public void Room_commands_need_a_room()
        {
            var (a, link) = Connect("a");
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            Assert.Equal(ErrorCodes.NotInARoom, link.LastError.Code);
        }

        [Fact]
        public void Room_errors_reach_the_sender_only()
        {
            var (a, aLink) = Connect("a");
            string code = CreateRoom(a, aLink);
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });
            aLink.Clear();

            _server.Receive(b, new StartGameMessage());

            Assert.Equal("notHost", bLink.LastError.Code);
            Assert.Empty(aLink.Received);
        }

        [Fact]
        public void Leaving_the_last_seat_closes_the_room()
        {
            var (a, link) = Connect("a");
            CreateRoom(a, link);
            _server.Receive(a, new LeaveRoomMessage());

            Assert.Equal(LeftReason.Left, link.Last<LeftRoomMessage>().Reason);
            Assert.Equal(0, _server.RoomCount);
        }

        [Fact]
        public void A_kicked_player_is_told_and_cannot_rejoin()
        {
            var (a, aLink) = Connect("a");
            string code = CreateRoom(a, aLink);
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });

            _server.Receive(a, new KickMessage { PlayerId = "b" });

            Assert.Equal(LeftReason.Kicked, bLink.Last<LeftRoomMessage>().Reason);
            Assert.Single(aLink.Room.Players);
            Assert.Contains(aLink.Last<RoomMessage>().Events, e => e.Kind == EventKind.PlayerKicked && e.PlayerId == "b");

            _server.Receive(b, new JoinRoomMessage { Code = code });
            Assert.Equal("banned", bLink.LastError.Code);
        }

        // ---- A game ----

        [Fact]
        public void A_score_is_answered_and_broadcast()
        {
            var (a, aLink) = Connect("a");
            string code = CreateRoom(a, aLink);
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            _server.Receive(b, new SetTeamMessage { Team = 1 });
            _server.Receive(a, new StartGameMessage());
            Assert.Equal(RoomPhase.Running, bLink.Room.Phase);
            Assert.Equal(25, bLink.Room.Board.Tiles.Count);

            _server.Receive(b, new SubmitScoreMessage { Tile = 7, Score = 500 });

            Assert.Equal(ClaimKind.Claimed, bLink.Last<ScoreResultMessage>().Claim);
            Assert.False(aLink.Got<ScoreResultMessage>());
            Assert.Equal(1, aLink.Room.Board.Tiles[7].Team);
        }

        [Fact]
        public void A_score_that_beats_nothing_still_reaches_everyone()
        {
            var (a, aLink) = Connect("a");
            string code = CreateRoom(a, aLink);
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            _server.Receive(b, new SetTeamMessage { Team = 1 });
            _server.Receive(a, new StartGameMessage());
            _server.Receive(a, new SubmitScoreMessage { Tile = 7, Score = 900 });
            aLink.Clear();
            bLink.Clear();

            _server.Receive(b, new SubmitScoreMessage { Tile = 7, Score = 850 });

            Assert.Equal(ClaimKind.None, bLink.Last<ScoreResultMessage>().Claim);
            foreach (var link in new[] { aLink, bLink })
            {
                Assert.True(link.Got<RoomMessage>());
                Assert.Empty(link.Last<RoomMessage>().Events);   // nothing for the feed
                var tile = link.Room.Board.Tiles[7];
                Assert.Equal((0, 900, "a"), (tile.Team.Value, tile.TopScore, tile.TopPlayerId));
            }
            Assert.Equal(850, bLink.Room.Board.Tiles[7].Scores.Single(s => s.PlayerId == "b").Score);
            Assert.DoesNotContain(aLink.Room.Board.Tiles[7].Scores, s => s.PlayerId == "b");   // fog of war, on by default
        }

        // ---- Dropped connections ----

        [Fact]
        public void A_dropped_player_keeps_the_seat_and_takes_it_back_with_the_token()
        {
            var (a, aLink) = Connect("a");
            string code = CreateRoom(a, aLink);
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });
            _server.Receive(b, new SetTeamMessage { Team = 1 });
            string token = bLink.Last<WelcomeMessage>().ResumeToken;

            _server.Disconnect(b);
            Assert.False(aLink.Room.Players.Single(p => p.Id == "b").Connected);

            Assert.False(bLink.Last<WelcomeMessage>().Resumed);
            var (_, again) = Connect("b", token: token);
            Assert.Equal(token, again.Last<WelcomeMessage>().ResumeToken);
            Assert.True(again.Last<WelcomeMessage>().Resumed);
            var snapshot = again.Room;
            Assert.True(snapshot.Players.Single(p => p.Id == "b").Connected);
            Assert.Equal(1, snapshot.Players.Single(p => p.Id == "b").Team);
            Assert.Contains(aLink.Last<RoomMessage>().Events, e => e.Kind == EventKind.PlayerReconnected);
        }

        [Fact]
        public void A_reconnect_with_the_token_replaces_a_connection_that_has_not_timed_out_yet()
        {
            var (a, aLink) = Connect("a");
            CreateRoom(a, aLink);
            string token = aLink.Last<WelcomeMessage>().ResumeToken;

            var (a2, a2Link) = Connect("a", token: token);

            Assert.Equal(LeftReason.Replaced, aLink.Last<LeftRoomMessage>().Reason);
            Assert.True(aLink.Closed);
            Assert.True(a2Link.Got<RoomMessage>());

            _server.Disconnect(a);   // the old socket finally closes
            _server.Receive(a2, new SetTeamMessage { Team = 0 });
            Assert.Equal(0, a2Link.Room.Players.Single().Team);
        }

        [Fact]
        public void Without_the_token_a_dropped_seat_cannot_be_taken_or_left_behind()
        {
            var (a, aLink) = Connect("a");
            CreateRoom(a, aLink);
            _server.Disconnect(a);

            var (a2, a2Link) = Connect("a");
            Assert.False(a2Link.Got<RoomMessage>());
            _server.Receive(a2, new CreateRoomMessage());
            Assert.Equal(ErrorCodes.AlreadyInARoom, a2Link.LastError.Code);
        }

        [Fact]
        public void A_seat_expires_after_the_grace_period_and_host_passes_on()
        {
            var (a, aLink) = Connect("a");
            string code = CreateRoom(a, aLink);
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });

            _server.Disconnect(a);
            _clock.Advance(_options.SeatGrace - TimeSpan.FromSeconds(1));
            _server.Tick();
            Assert.Equal(2, bLink.Room.Players.Count);

            _clock.Advance(TimeSpan.FromSeconds(1));
            _server.Tick();
            Assert.Equal("b", bLink.Room.HostId);
            Assert.Single(bLink.Room.Players);
        }

        [Fact]
        public void A_room_with_nobody_connected_closes_after_the_idle_time()
        {
            _options.SeatGrace = TimeSpan.FromHours(1);   // seats outlive the idle limit here
            var (a, aLink) = Connect("a");
            CreateRoom(a, aLink);
            _server.Disconnect(a);

            _server.Tick();
            _clock.Advance(_options.RoomIdle);
            _server.Tick();

            Assert.Equal(0, _server.RoomCount);
            var (_, again) = Connect("a", token: aLink.Last<WelcomeMessage>().ResumeToken);
            Assert.False(again.Got<RoomMessage>());
            Assert.False(again.Last<WelcomeMessage>().Resumed);
        }

        [Fact]
        public void The_time_limit_ends_the_game_on_the_tick()
        {
            var (a, link) = Connect("a");
            CreateRoom(a, link);
            _server.Receive(a, new SetSettingsMessage { Settings = new SettingsDto { TeamCount = 2, GridSize = 3, TimeLimitMinutes = 5 } });
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            _server.Receive(a, new StartGameMessage());
            _server.Receive(a, new SubmitScoreMessage { Tile = 0, Score = 1 });

            _clock.Advance(TimeSpan.FromMinutes(5));
            _server.Tick();

            Assert.Equal(RoomPhase.Ended, link.Room.Phase);
            Assert.Equal(0, link.Room.Result.WinningTeam);
        }

        [Fact]
        public void A_line_made_during_grace_wins_on_the_tick_when_grace_ends()
        {
            var (a, link) = Connect("a");
            CreateRoom(a, link);
            _server.Receive(a, new SetSettingsMessage { Settings = new SettingsDto { TeamCount = 2, GridSize = 3, GraceMinutes = 2 } });
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            _server.Receive(a, new StartGameMessage());
            foreach (int i in new[] { 0, 1, 2 }) _server.Receive(a, new SubmitScoreMessage { Tile = i, Score = 1 });

            Assert.Equal(RoomPhase.Running, link.Room.Phase);
            Assert.Equal(link.Room.StartedAt + TimeSpan.FromMinutes(2), link.Room.GraceEndsAt);

            _clock.Advance(TimeSpan.FromMinutes(2));
            _server.Tick();

            Assert.Equal(RoomPhase.Ended, link.Room.Phase);
            Assert.Equal(GameEndReason.Line, link.Room.Result.Reason);
            Assert.Equal(0, link.Room.Result.WinningTeam);
        }
    }
}
