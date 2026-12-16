using System;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Server;
using Microsoft.Extensions.Options;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class RoomListTests
    {
        private readonly FakeClock _clock = new FakeClock();
        private readonly BingoServerOptions _options = new BingoServerOptions();
        private readonly BingoServer _server;

        public RoomListTests()
        {
            var options = Options.Create(_options);
            _server = new BingoServer(_clock, options, new AddressLimits(options), new PlaceholderTileSource());
        }

        private (ClientSession, FakeLink) Connect(string id)
        {
            var link = new FakeLink();
            var session = _server.Connect(link);
            _server.Receive(session, new HelloMessage { PlayerId = id, Name = id.ToUpperInvariant() });
            return (session, link);
        }

        private (ClientSession, FakeLink) MakeRoomWithSession(string host, bool isPublic)
        {
            var (s, link) = Connect(host);
            _server.Receive(s, new CreateRoomMessage());
            if (isPublic)
            {
                var settings = SettingsDto.From(RoomSettings.Default);
                settings.Public = true;
                _server.Receive(s, new SetSettingsMessage { Settings = settings });
            }
            return (s, link);
        }

        private FakeLink MakeRoom(string host, bool isPublic) => MakeRoomWithSession(host, isPublic).Item2;

        private RoomListMessage List(string viewer = "viewer")
        {
            var (s, link) = Connect(viewer);
            _server.Receive(s, new ListRoomsMessage());
            return link.Last<RoomListMessage>();
        }

        [Fact]
        public void Rooms_are_private_unless_the_host_says_otherwise()
        {
            Assert.False(RoomSettings.Default.IsPublic);
            Assert.False(SettingsDto.From(RoomSettings.Default).ToSettings().IsPublic);
            Assert.True(new SettingsDto { TeamCount = 2, GridSize = 5, Public = true }.ToSettings().IsPublic);
        }

        [Fact]
        public void The_list_shows_public_rooms_only()
        {
            var open = MakeRoom("a", isPublic: true);
            MakeRoom("b", isPublic: false);

            var list = List();

            var entry = Assert.Single(list.Rooms);
            Assert.Equal(open.Room.Code, entry.Code);
            Assert.Equal("A", entry.HostName);
            Assert.Equal(RoomPhase.Lobby, entry.Phase);
            Assert.Equal(1, entry.Players);
            Assert.Equal(Room.MaxPlayers, entry.MaxPlayers);
        }

        [Fact]
        public void The_list_carries_no_player_ids_and_a_joiner_changes_the_count()
        {
            var open = MakeRoom("a", isPublic: true);
            var (b, _) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = open.Room.Code });

            var (v, vLink) = Connect("viewer");
            _server.Receive(v, new ListRoomsMessage());
            string json = ProtocolCodec.Encode(vLink.Last<RoomListMessage>());

            Assert.Equal(2, vLink.Last<RoomListMessage>().Rooms.Single().Players);
            Assert.DoesNotContain("\"a\"", json.Replace("\"a\":", ""));   // no player id "a" as a value
            Assert.DoesNotContain("playerId", json, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async System.Threading.Tasks.Task Lobbies_come_before_games_in_progress_and_closed_rooms_vanish()
        {
            var (aSession, running) = MakeRoomWithSession("a", isPublic: true);
            _clock.Advance(TimeSpan.FromSeconds(13));
            var (bSession, lobby) = MakeRoomWithSession("b", isPublic: true);

            _server.Receive(aSession, new SetTeamMessage { Team = 0 });
            _server.Receive(aSession, new StartGameMessage());
            await _server.PendingStart;

            var rooms = List("v1").Rooms;
            Assert.Equal(new[] { lobby.Room.Code, running.Room.Code }, rooms.Select(r => r.Code).ToArray());
            Assert.Equal(new[] { RoomPhase.Lobby, RoomPhase.Running }, rooms.Select(r => r.Phase).ToArray());

            // A room that closes leaves the list
            _server.Receive(bSession, new LeaveRoomMessage());
            _clock.Advance(BingoServer.RoomListInterval);
            _server.Tick();
            Assert.Equal(running.Room.Code, Assert.Single(List("v2").Rooms).Code);
        }

        [Fact]
        public async System.Threading.Tasks.Task Only_the_host_can_make_a_room_public_and_only_in_the_lobby()
        {
            var (host, hostLink) = MakeRoomWithSession("a", isPublic: false);
            var (guest, _) = Connect("b");
            _server.Receive(guest, new JoinRoomMessage { Code = hostLink.Room.Code });

            var open = SettingsDto.From(RoomSettings.Default);
            open.Public = true;
            _server.Receive(guest, new SetSettingsMessage { Settings = open });
            Assert.False(hostLink.Room.Settings.Public);

            _server.Receive(host, new SetTeamMessage { Team = 0 });
            _server.Receive(host, new StartGameMessage());
            await _server.PendingStart;
            _server.Receive(host, new SetSettingsMessage { Settings = open });
            Assert.False(hostLink.Room.Settings.Public);
        }

        [Fact]
        public async System.Threading.Tasks.Task Finished_games_are_not_listed()
        {
            var (a, _) = MakeRoomWithSession("a", isPublic: true);
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            _server.Receive(a, new StartGameMessage());
            await _server.PendingStart;
            _server.Receive(a, new SubmitScoreMessage { Tile = 0, Score = 1 });   // may or may not end the game
            Assert.All(List().Rooms, r => Assert.NotEqual(RoomPhase.Ended, r.Phase));
        }

        [Fact]
        public async System.Threading.Tasks.Task A_game_without_hot_join_is_unlisted_and_refuses_joiners_but_not_a_held_seat()
        {
            var (a, aLink) = MakeRoomWithSession("a", isPublic: true);
            SetHotJoin(a, HotJoin.No);
            Assert.Single(List("v1").Rooms);
            string code = aLink.Room.Code;
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });
            _server.Receive(a, new StartGameMessage());
            await _server.PendingStart;

            Assert.Empty(List("v2").Rooms);
            var (c, cLink) = Connect("c");
            _server.Receive(c, new JoinRoomMessage { Code = code });
            Assert.Equal(ErrorCodes.From(RoomError.JoinClosed), cLink.LastError.Code);

            // A dropped connection takes its seat back
            _server.Disconnect(b);
            var again = new FakeLink();
            _server.Receive(_server.Connect(again), new HelloMessage { PlayerId = "b", Name = "B", ResumeToken = bLink.Last<WelcomeMessage>().ResumeToken });
            Assert.True(again.Last<WelcomeMessage>().Resumed);

            _server.Receive(a, new ReturnToLobbyMessage());
            Assert.Single(List("v3").Rooms);
            _server.Receive(c, new JoinRoomMessage { Code = code });
            Assert.Equal(code, cLink.Room.Code);
        }

        [Fact]
        public async System.Threading.Tasks.Task A_spectators_only_game_is_listed_as_such()
        {
            var (a, _) = MakeRoomWithSession("a", isPublic: true);
            SetHotJoin(a, HotJoin.Spectator);
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            _server.Receive(a, new StartGameMessage());
            await _server.PendingStart;

            var entry = Assert.Single(List().Rooms);
            Assert.Equal(RoomPhase.Running, entry.Phase);
            Assert.Equal(HotJoin.Spectator, entry.HotJoin);
        }

        private void SetHotJoin(ClientSession host, HotJoin hotJoin)
        {
            var settings = SettingsDto.From(RoomSettings.Default);
            settings.Public = true;
            settings.HotJoin = hotJoin;
            _server.Receive(host, new SetSettingsMessage { Settings = settings });
        }

        [Fact]
        public void A_second_request_too_soon_is_ignored()
        {
            var (s, link) = Connect("viewer");
            _server.Receive(s, new ListRoomsMessage());
            int count = link.Received.Count;

            _server.Receive(s, new ListRoomsMessage());
            Assert.Equal(count, link.Received.Count);

            _clock.Advance(BingoServer.RoomListInterval);
            _server.Receive(s, new ListRoomsMessage());
            Assert.Equal(count + 1, link.Received.Count);
        }

        private RoomListMessage AskRejoin(string viewer, string code)
        {
            var (s, link) = Connect(viewer);
            _server.Receive(s, new ListRoomsMessage { RejoinCode = code });
            return link.Last<RoomListMessage>();
        }

        [Fact]
        public void Rejoin_is_answered_for_private_rooms_too_and_only_when_asked()
        {
            string code = MakeRoom("a", isPublic: false).Room.Code;

            var list = AskRejoin("b", code.ToLowerInvariant());
            Assert.Equal(code.ToLowerInvariant(), list.RejoinCode);   // echoed as asked, so the client can match it
            Assert.True(list.RejoinOpen);
            Assert.Empty(list.Rooms);

            var plain = List("c");
            Assert.Null(plain.RejoinCode);
            Assert.Null(plain.RejoinOpen);
        }

        [Fact]
        public void Rejoin_says_no_when_the_room_closed()
        {
            var (a, aLink) = MakeRoomWithSession("a", isPublic: true);
            string code = aLink.Room.Code;
            _server.Receive(a, new LeaveRoomMessage());

            var list = AskRejoin("a2", code);
            Assert.Equal(code, list.RejoinCode);
            Assert.False(list.RejoinOpen);
        }

        [Fact]
        public void Rejoin_misses_count_as_wrong_codes()
        {
            for (int i = 0; i < _options.FailedJoinsPerMinute; i++)
                Assert.False(AskRejoin("v" + i, "ZZZZ").RejoinOpen);

            Assert.Null(AskRejoin("late", "ZZZZ").RejoinOpen);   // can't say now
            var (j, jLink) = Connect("joiner");
            _server.Receive(j, new JoinRoomMessage { Code = "ZZZZ" });
            Assert.Equal(ErrorCodes.RateLimited, jLink.LastError.Code);

            _clock.Advance(TimeSpan.FromMinutes(1));
            Assert.False(AskRejoin("later", "ZZZZ").RejoinOpen);
        }

        [Fact]
        public void A_full_room_keeps_rejoin()
        {
            string code = MakeRoom("a", isPublic: false).Room.Code;
            for (int i = 1; i < Room.MaxPlayers; i++)
            {
                var (p, _) = Connect("p" + i);
                _server.Receive(p, new JoinRoomMessage { Code = code });
            }

            var (late, lateLink) = Connect("late");
            _server.Receive(late, new JoinRoomMessage { Code = code });
            Assert.Equal(ErrorCodes.From(RoomError.RoomFull), lateLink.LastError.Code);
            Assert.True(AskRejoin("v", code).RejoinOpen);
        }

        [Fact]
        public void Rejoin_says_no_to_a_kicked_player()
        {
            var (a, aLink) = MakeRoomWithSession("a", isPublic: false);
            string code = aLink.Room.Code;
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });
            _server.Receive(a, new KickMessage { PlayerId = "b" });

            _server.Receive(b, new ListRoomsMessage { RejoinCode = code });
            Assert.False(bLink.Last<RoomListMessage>().RejoinOpen);
            Assert.True(AskRejoin("c", code).RejoinOpen);
        }

        [Fact]
        public async System.Threading.Tasks.Task Rejoin_follows_hot_join_but_a_player_who_left_mid_game_may_return()
        {
            var (a, aLink) = MakeRoomWithSession("a", isPublic: true);
            SetHotJoin(a, HotJoin.No);
            string code = aLink.Room.Code;
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = code });
            _server.Receive(b, new SetTeamMessage { Team = 1 });
            _server.Receive(a, new StartGameMessage());
            await _server.PendingStart;
            _server.Receive(b, new LeaveRoomMessage());

            Assert.False(AskRejoin("c", code).RejoinOpen);
            _clock.Advance(BingoServer.RoomListInterval);
            _server.Receive(b, new ListRoomsMessage { RejoinCode = code });
            Assert.True(bLink.Last<RoomListMessage>().RejoinOpen);
        }

        [Fact]
        public void The_list_is_capped()
        {
            for (int i = 0; i < BingoServer.MaxListedRooms + 5; i++)
            {
                var (s, _) = Connect("h" + i);
                _clock.Advance(TimeSpan.FromSeconds(13));   // stay under the per-address creation limit
                _server.Receive(s, new CreateRoomMessage());
                var settings = SettingsDto.From(RoomSettings.Default);
                settings.Public = true;
                _server.Receive(s, new SetSettingsMessage { Settings = settings });
            }
            Assert.Equal(BingoServer.MaxListedRooms, List().Rooms.Count);
        }
    }
}
