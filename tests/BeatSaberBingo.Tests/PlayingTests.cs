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
    /// <summary>Who is playing which tile, and who gets to know.</summary>
    public class PlayingRoomTests
    {
        private static int? Playing(Room room, string id) => room.FindPlayer(id).PlayingTile;

        [Fact]
        public void A_player_starts_and_stops_playing_without_an_event()
        {
            var room = TestData.RunningGame();
            var started = room.SetPlaying("a", 3);
            Assert.True(started.Ok);
            Assert.Empty(started.Events);   // older mods can't read a new kind of event
            Assert.Equal(3, Playing(room, "a"));
            Assert.True(room.SetPlaying("a", null).Ok);
            Assert.Null(Playing(room, "a"));
        }

        [Fact]
        public void Starting_needs_a_running_game_a_team_and_a_real_tile()
        {
            var lobby = TestData.LobbyWithTwoTeams();
            Assert.Equal(RoomError.WrongPhase, lobby.SetPlaying("a", 0).Error);
            Assert.True(lobby.SetPlaying("a", null).Ok);

            var room = TestData.RunningGame();
            room.Join("c", "Cleo");
            Assert.Equal(RoomError.NotOnTeam, room.SetPlaying("c", 0).Error);
            Assert.Equal(RoomError.InvalidTile, room.SetPlaying("a", -1).Error);
            Assert.Equal(RoomError.InvalidTile, room.SetPlaying("a", 25).Error);
            Assert.Equal(RoomError.NotInRoom, room.SetPlaying("nobody", 0).Error);
        }

        [Fact]
        public void The_end_of_the_game_and_the_lobby_stop_everyone()
        {
            var won = TestData.RunningGame();
            won.SetPlaying("a", 9);
            for (int i = 0; i < 5; i++) won.SubmitScore("b", i, 100);
            Assert.Equal(RoomPhase.Ended, won.Phase);
            Assert.Null(Playing(won, "a"));

            var stopped = TestData.RunningGame();
            stopped.SetPlaying("b", 9);
            stopped.ReturnToLobby("a");
            Assert.Null(Playing(stopped, "b"));
        }

        [Fact]
        public void A_player_who_leaves_and_returns_is_not_playing()
        {
            var room = TestData.RunningGame();
            room.SetPlaying("b", 9);
            room.Leave("b");
            room.Join("b", "Bob");
            Assert.Null(Playing(room, "b"));
        }

        [Fact]
        public void Fog_of_war_is_on_unless_turned_off()
        {
            Assert.True(RoomSettings.Default.FogOfWar);
            // Older mods and settings saved before it don't have the field
            Assert.True(ProtocolCodec.DecodeSettings("{\"teamCount\":2,\"gridSize\":5}").ToSettings().FogOfWar);
            var off = SettingsDto.From(new RoomSettings(2, 5, null, fogOfWar: false));
            Assert.False(ProtocolCodec.DecodeSettings(ProtocolCodec.EncodeSettings(off)).ToSettings().FogOfWar);
        }
    }

    public class PlayingServerTests
    {
        private readonly BingoServer _server;
        private readonly FakeClock _clock = new FakeClock();
        private readonly Dictionary<string, (ClientSession Session, FakeLink Link)> _players = new Dictionary<string, (ClientSession, FakeLink)>();

        public PlayingServerTests()
        {
            var options = Options.Create(new BingoServerOptions());
            _server = new BingoServer(_clock, options, new AddressLimits(options), new PlaceholderTileSource());
        }

        private FakeLink Connect(string id, string token = null)
        {
            var link = new FakeLink();
            var session = _server.Connect(link);
            _server.Receive(session, new HelloMessage { PlayerId = id, Name = id, ResumeToken = token });
            _players[id] = (session, link);
            return link;
        }

        private void Send(string id, object message) => _server.Receive(_players[id].Session, message);

        /// <summary>What a player's latest snapshot says someone is playing.</summary>
        private int? Seen(string viewer, string player) => _players[viewer].Link.Room.Players.Single(p => p.Id == player).Playing;

        /// <summary>red1 (host) and red2 on Red, blue on Blue, watcher on no team, in a running game.</summary>
        private void Game(bool fogOfWar)
        {
            Connect("red1");
            Send("red1", new CreateRoomMessage());
            string code = _players["red1"].Link.Room.Code;
            foreach (var id in new[] { "red2", "blue", "watcher" })
            {
                Connect(id);
                Send(id, new JoinRoomMessage { Code = code });
            }
            Send("red1", new SetSettingsMessage { Settings = SettingsDto.From(new RoomSettings(2, 5, null, fogOfWar: fogOfWar)) });
            Send("red1", new SetTeamMessage { Team = 0 });
            Send("red2", new SetTeamMessage { Team = 0 });
            Send("blue", new SetTeamMessage { Team = 1 });
            Send("red1", new StartGameMessage());
            Assert.Equal(RoomPhase.Running, _players["blue"].Link.Room.Phase);
        }

        [Fact]
        public void Everyone_sees_who_plays_what()
        {
            Game(fogOfWar: false);
            Send("red2", new SetPlayingMessage { Tile = 7 });
            foreach (var viewer in _players.Keys) Assert.Equal(7, Seen(viewer, "red2"));
            Send("red2", new SetPlayingMessage());
            foreach (var viewer in _players.Keys) Assert.Null(Seen(viewer, "red2"));
        }

        [Fact]
        public void Fog_of_war_keeps_it_from_other_teams_but_not_from_spectators()
        {
            Game(fogOfWar: true);
            Send("red2", new SetPlayingMessage { Tile = 7 });
            Send("blue", new SetPlayingMessage { Tile = 8 });

            Assert.Equal((7, (int?)null), (Seen("red1", "red2"), Seen("red1", "blue")));
            Assert.Equal(((int?)null, 8), (Seen("blue", "red2"), Seen("blue", "blue")));
            Assert.Equal((7, 8), (Seen("watcher", "red2"), Seen("watcher", "blue")));

            // Every later snapshot hides it too, whatever caused it
            Send("blue", new SubmitScoreMessage { Tile = 8, Score = 500 });
            Assert.Null(Seen("blue", "red2"));
            Assert.Null(Seen("red1", "blue"));
            Assert.Equal(1, _players["red1"].Link.Room.Board.Tiles[8].Team);
        }

        /// <summary>Whose scores on a tile a player's latest snapshot carries.</summary>
        private string SeenScores(string viewer, int tile) => string.Join(",",
            (_players[viewer].Link.Room.Board.Tiles[tile].Scores ?? new List<PlayerScoreDto>()).Select(s => $"{s.PlayerId}:{s.Team}:{s.Score}").OrderBy(s => s));

        [Fact]
        public void Without_fog_everyone_sees_every_score()
        {
            Game(fogOfWar: false);
            Send("blue", new SubmitScoreMessage { Tile = 3, Score = 500 });
            Send("red2", new SubmitScoreMessage { Tile = 3, Score = 400 });
            foreach (var viewer in _players.Keys) Assert.Equal("blue:1:500,red2:0:400", SeenScores(viewer, 3));
        }

        [Fact]
        public void Fog_of_war_hides_other_teams_scores_until_the_game_ends()
        {
            Game(fogOfWar: true);
            // Nobody is playing: the scores alone must be enough to split the frames
            Send("blue", new SubmitScoreMessage { Tile = 3, Score = 500 });
            Send("red2", new SubmitScoreMessage { Tile = 3, Score = 400 });
            Assert.Equal("red2:0:400", SeenScores("red1", 3));
            Assert.Equal("blue:1:500", SeenScores("blue", 3));
            Assert.Equal("blue:1:500,red2:0:400", SeenScores("watcher", 3));

            // The holder is public: it is what everyone has to beat
            var tile = _players["red1"].Link.Room.Board.Tiles[3];
            Assert.Equal((1, 500, "blue"), (tile.Team, tile.TopScore, tile.TopPlayerName));

            // Red fills the first row once grace is over
            _clock.Advance(TimeSpan.FromMinutes(6));
            for (int i = 0; i < 5; i++) Send("red1", new SubmitScoreMessage { Tile = i, Score = 600 });
            Assert.Equal(RoomPhase.Ended, _players["blue"].Link.Room.Phase);
            foreach (var viewer in _players.Keys) Assert.Equal("blue:1:500,red1:0:600,red2:0:400", SeenScores(viewer, 3));
        }

        [Fact]
        public void A_score_keeps_its_name_and_team_after_the_player_leaves()
        {
            Game(fogOfWar: true);
            Send("red2", new SubmitScoreMessage { Tile = 3, Score = 400 });
            Send("red2", new LeaveRoomMessage());
            var score = Assert.Single(_players["red1"].Link.Room.Board.Tiles[3].Scores);
            Assert.Equal(("red2", 0, 400), (score.Name, score.Team, score.Score));
            Assert.Null(_players["blue"].Link.Room.Board.Tiles[3].Scores);
        }

        [Fact]
        public void Saying_the_same_thing_twice_sends_nothing()
        {
            Game(fogOfWar: false);
            Send("red2", new SetPlayingMessage { Tile = 7 });
            foreach (var p in _players.Values) p.Link.Clear();
            Send("red2", new SetPlayingMessage { Tile = 7 });
            Assert.All(_players.Values, p => Assert.Empty(p.Link.Received));
        }

        [Fact]
        public void A_dropped_player_is_not_playing_until_they_say_so_again()
        {
            Game(fogOfWar: false);
            string token = _players["red2"].Link.Last<WelcomeMessage>().ResumeToken;
            Send("red2", new SetPlayingMessage { Tile = 7 });
            _server.Disconnect(_players["red2"].Session);
            Assert.Null(Seen("blue", "red2"));

            Connect("red2", token);
            Assert.Null(Seen("blue", "red2"));
            Send("red2", new SetPlayingMessage { Tile = 7 });
            Assert.Equal(7, Seen("blue", "red2"));

            // A reconnect that beats the old connection's timeout starts over as well
            Connect("red2", token);
            Assert.Null(Seen("blue", "red2"));
        }

        [Fact]
        public void A_kicked_player_leaves_nothing_behind()
        {
            Game(fogOfWar: true);
            Send("blue", new SetPlayingMessage { Tile = 7 });
            Send("red1", new KickMessage { PlayerId = "blue" });
            Assert.DoesNotContain(_players["watcher"].Link.Room.Players, p => p.Playing.HasValue);
        }
    }

    public class OutlineSplitTests
    {
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void Teams_share_the_whole_outline_evenly(int parts)
        {
            const float w = 12f, h = 14f, t = 0.5f;
            var bars = OutlineSplit.Bars(w, h, t, parts);

            Assert.True(bars.Count <= OutlineSplit.MaxBars(parts));
            Assert.Equal(Enumerable.Range(0, parts), bars.Select(b => b.Part).Distinct().OrderBy(p => p));
            // All inside the box, together exactly the ring
            Assert.All(bars, b => Assert.True(Math.Abs(b.X) + b.Width / 2 <= w / 2 + 0.001f && Math.Abs(b.Y) + b.Height / 2 <= h / 2 + 0.001f));
            float ring = w * h - (w - 2 * t) * (h - 2 * t);
            Assert.Equal(ring, bars.Sum(b => b.Width * b.Height), 2);
            // The corners aren't counted twice, so shares may differ by a corner or two
            foreach (var part in bars.GroupBy(b => b.Part))
                Assert.InRange(part.Sum(b => b.Width * b.Height), ring / parts - 2 * t * t, ring / parts + 2 * t * t);
        }

        [Fact]
        public void Two_teams_get_the_right_and_the_left_half()
        {
            var bars = OutlineSplit.Bars(10f, 10f, 1f, 2);
            Assert.All(bars.Where(b => b.Part == 0), b => Assert.True(b.X > 0));
            Assert.All(bars.Where(b => b.Part == 1), b => Assert.True(b.X < 0));
        }
    }
}
