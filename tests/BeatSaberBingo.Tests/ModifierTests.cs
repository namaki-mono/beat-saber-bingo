using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Core.Rules;
using BeatSaberBingo.Server;
using Microsoft.Extensions.Options;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class ModifierTests
    {
        private static List<TileSpec> Tiles(int n, int? maxScore = 1000) => TestData.Tiles(n, maxScore);

        // ---- Rolling ----

        private static GameModifier[] Mods(params GameModifier[] m) => m;

        [Fact]
        public void A_full_chance_with_one_per_tile_gives_every_tile_exactly_one_allowed_modifier()
        {
            var allowed = Mods(GameModifier.GhostNotes, GameModifier.SmallNotes);
            var rolled = Modifiers.Roll(Tiles(49), 1.0, 1, allowed, new Random(1));

            Assert.All(rolled, t => Assert.Contains(Assert.Single(t.Modifiers), allowed));
            Assert.Equal(2, rolled.Select(t => t.Modifiers[0]).Distinct().Count());
        }

        [Fact]
        public void No_chance_or_no_allowed_modifiers_leave_tiles_plain()
        {
            Assert.All(Modifiers.Roll(Tiles(25), 0, 3, Modifiers.Pool, new Random(1)), t => Assert.Empty(t.Modifiers));
            Assert.All(Modifiers.Roll(Tiles(25), 1, 3, new GameModifier[0], new Random(1)), t => Assert.Empty(t.Modifiers));
        }

        [Fact]
        public void A_quarter_chance_modifies_about_a_quarter_of_tiles()
        {
            var rolled = Modifiers.Roll(Tiles(1000).Select((t, i) => new TileSpec($"h{i}", "Standard", MapDifficulty.Hard)).ToList(), 0.25, 1, Modifiers.Pool, new Random(2));
            int modified = rolled.Count(t => t.Modifiers.Count > 0);
            Assert.InRange(modified, 200, 300);
        }

        [Fact]
        public void Up_to_three_modifiers_come_in_every_count_and_never_conflict()
        {
            var rolled = Modifiers.Roll(Tiles(1000).Select((t, i) => new TileSpec($"h{i}", "Standard", MapDifficulty.Hard)).ToList(), 1.0, 3, Modifiers.Pool, new Random(3));

            Assert.Equal(new[] { 1, 2, 3 }, rolled.Select(t => t.Modifiers.Count).Distinct().OrderBy(n => n).ToArray());
            Assert.All(rolled, t => Assert.True(Modifiers.IsValidSet(t.Modifiers)));
            // Listed in the pool's order, so tags and names always read the same way
            Assert.All(rolled, t => Assert.Equal(Modifiers.Pool.Where(t.Modifiers.Contains), t.Modifiers));
            Assert.Contains(rolled, t => t.Modifiers.Contains(GameModifier.ProMode));
        }

        [Fact]
        public void When_only_conflicting_modifiers_are_allowed_a_tile_gets_one()
        {
            var speeds = Mods(GameModifier.FasterSong, GameModifier.SuperFastSong, GameModifier.SlowerSong);
            Assert.All(Modifiers.Roll(Tiles(49), 1.0, 3, speeds, new Random(4)), t => Assert.Single(t.Modifiers));
        }

        [Fact]
        public void Song_speeds_conflict_and_so_do_ghost_notes_with_disappearing_arrows()
        {
            Assert.True(Modifiers.Conflict(GameModifier.FasterSong, GameModifier.SlowerSong));
            Assert.True(Modifiers.Conflict(GameModifier.SuperFastSong, GameModifier.FasterSong));
            Assert.True(Modifiers.Conflict(GameModifier.GhostNotes, GameModifier.DisappearingArrows));
            Assert.False(Modifiers.Conflict(GameModifier.GhostNotes, GameModifier.SuperFastSong));
            Assert.False(Modifiers.Conflict(GameModifier.ProMode, GameModifier.SmallNotes));
            Assert.False(Modifiers.Conflict(GameModifier.FasterSong, GameModifier.FasterSong));
        }

        [Fact]
        public void A_rolled_tile_keeps_its_map_names_and_unmodified_max_score()
        {
            var tile = new TileSpec("abc", "Standard", MapDifficulty.Expert, maxScore: 500000, info: new MapInfo("k1", "Song", null, null, "Mapper"));
            var modified = tile.WithModifiers(Mods(GameModifier.FasterSong));

            Assert.Equal((500000, "Song", MapDifficulty.Expert), (modified.MaxScore.Value, modified.Info.SongName, modified.Difficulty));
        }

        // ---- The score cap ----

        [Fact]
        public void A_modified_tile_is_capped_at_the_maps_own_maximum()
        {
            var room = TestData.LobbyWithTwoTeams();
            room.Start("a", Tiles(25).Select(t => t.WithModifiers(Mods(GameModifier.SuperFastSong, GameModifier.GhostNotes))).ToList());

            Assert.True(room.SubmitScore("a", 0, 1000).Ok);   // scores are before modifiers: a perfect run is the maximum
            Assert.Equal(RoomError.InvalidScore, room.SubmitScore("a", 1, 1001).Error);
        }

        [Fact]
        public void Without_a_known_maximum_any_score_counts()
        {
            var room = TestData.LobbyWithTwoTeams();
            room.Start("a", Tiles(25, maxScore: null).Select(t => t.WithModifiers(Mods(GameModifier.GhostNotes))).ToList());

            Assert.True(room.SubmitScore("a", 0, 5000000).Ok);
        }

        // ---- Settings ----

        [Fact]
        public void Modifier_settings_are_validated()
        {
            Assert.False(new RoomSettings(2, 5, null, modifierChance: 1.5).IsValid);
            Assert.False(new RoomSettings(2, 5, null, modifierChance: -0.1).IsValid);
            Assert.False(new RoomSettings(2, 5, null, allowedModifiers: new[] { GameModifier.None }).IsValid);
            Assert.False(new RoomSettings(2, 5, null, allowedModifiers: new[] { GameModifier.GhostNotes, GameModifier.GhostNotes }).IsValid);
            Assert.False(new RoomSettings(2, 5, null, allowedModifiers: new[] { (GameModifier)99 }).IsValid);
            Assert.True(new RoomSettings(2, 5, null, modifierChance: 0, allowedModifiers: new GameModifier[0]).IsValid);
            Assert.False(new RoomSettings(2, 5, null, maxModifiersPerTile: 0).IsValid);
            Assert.False(new RoomSettings(2, 5, null, maxModifiersPerTile: 4).IsValid);
            Assert.True(new RoomSettings(2, 5, null, maxModifiersPerTile: 3).IsValid);
        }

        [Fact]
        public void Settings_without_modifier_fields_keep_the_defaults()
        {
            // An older client, or the dev client's "settings" command, sends no modifier fields
            var settings = new SettingsDto { TeamCount = 2, GridSize = 4 }.ToSettings();

            Assert.Equal(0, settings.ModifierChance);   // off unless the host turns it on
            Assert.Equal(0, RoomSettings.Default.ModifierChance);
            Assert.Equal(1, settings.MaxModifiersPerTile);
            Assert.Equal(Modifiers.Pool, settings.AllowedModifiers);
            Assert.Contains(GameModifier.ProMode, Modifiers.Pool);
        }

        [Fact]
        public void Modifier_settings_round_trip_and_copies_are_deep()
        {
            var dto = SettingsDto.From(new RoomSettings(2, 5, null, modifierChance: 0.5, allowedModifiers: new[] { GameModifier.FasterSong }, maxModifiersPerTile: 2));
            Assert.True(ProtocolCodec.TryDecode(ProtocolCodec.Encode(new SetSettingsMessage { Settings = dto }), out var decoded, out _));
            var back = ((SetSettingsMessage)decoded).Settings.ToSettings();
            Assert.Equal((0.5, GameModifier.FasterSong, 2), (back.ModifierChance, Assert.Single(back.AllowedModifiers), back.MaxModifiersPerTile));

            var copy = dto.Copy();
            copy.Modifiers.Add(GameModifier.GhostNotes);
            copy.Filters.MinRating = 0.1;
            Assert.Single(dto.Modifiers);
            Assert.NotEqual(0.1, dto.Filters.MinRating);
        }

        // ---- Results ----

        [Fact]
        public void A_tile_keeps_its_scorers_name_after_they_leave()
        {
            var room = TestData.RunningGame();
            room.SubmitScore("b", 3, 500);
            room.Leave("b");

            var tile = RoomSnapshot.From(room, _ => true).Board.Tiles[3];
            Assert.Equal(("b", "Bob"), (tile.TopPlayerId, tile.TopPlayerName));
        }
    }

    public class ServerModifierAndHostTests
    {
        private readonly FakeClock _clock = new FakeClock();
        private readonly BingoServerOptions _options = new BingoServerOptions();
        private readonly BingoServer _server;

        public ServerModifierAndHostTests()
        {
            var options = Options.Create(_options);
            _server = new BingoServer(_clock, options, new AddressLimits(options), new PlaceholderTileSource(), null, new Random(4));
        }

        private (ClientSession, FakeLink) Connect(string id)
        {
            var link = new FakeLink();
            var session = _server.Connect(link);
            _server.Receive(session, new HelloMessage { PlayerId = id, Name = id.ToUpperInvariant() });
            return (session, link);
        }

        private (ClientSession a, FakeLink aLink, ClientSession b, FakeLink bLink) TwoPlayers()
        {
            var (a, aLink) = Connect("a");
            _server.Receive(a, new CreateRoomMessage());
            var (b, bLink) = Connect("b");
            _server.Receive(b, new JoinRoomMessage { Code = aLink.Room.Code });
            return (a, aLink, b, bLink);
        }

        [Fact]
        public async Task The_server_rolls_modifiers_onto_every_board()
        {
            var (a, link) = Connect("a");
            _server.Receive(a, new CreateRoomMessage());
            _server.Receive(a, new SetSettingsMessage { Settings = new SettingsDto { TeamCount = 2, GridSize = 5, ModifierChance = 1, Modifiers = new List<GameModifier> { GameModifier.DisappearingArrows } } });
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            _server.Receive(a, new StartGameMessage());
            await _server.PendingStart;

            Assert.All(link.Room.Board.Tiles, t => Assert.Equal(GameModifier.DisappearingArrows, Assert.Single(t.Modifiers)));
        }

        [Fact]
        public async Task Stacked_modifiers_reach_players_as_a_list_since_protocol_3()
        {
            Assert.True(ProtocolCodec.Version >= 3);
            var (a, link) = Connect("a");
            _server.Receive(a, new CreateRoomMessage());
            _server.Receive(a, new SetSettingsMessage { Settings = new SettingsDto { TeamCount = 2, GridSize = 5, ModifierChance = 1, MaxModifiers = 3,
                Modifiers = new List<GameModifier> { GameModifier.SuperFastSong, GameModifier.GhostNotes, GameModifier.ProMode } } });
            _server.Receive(a, new SetTeamMessage { Team = 0 });
            _server.Receive(a, new StartGameMessage());
            await _server.PendingStart;

            var tiles = link.Room.Board.Tiles;   // decoded from the wire by FakeLink
            Assert.Contains(tiles, t => t.Modifiers.Count == 3);
            Assert.All(tiles, t => Assert.InRange(t.Modifiers.Count, 1, 3));
        }

        [Fact]
        public void A_host_away_past_the_limit_hands_host_to_a_connected_player()
        {
            var (a, aLink, b, bLink) = TwoPlayers();
            _server.Disconnect(a);

            _clock.Advance(_options.HostAwayLimit - TimeSpan.FromSeconds(1));
            _server.Tick();
            Assert.Equal("a", bLink.Room.HostId);

            _clock.Advance(TimeSpan.FromSeconds(1));
            _server.Tick();
            Assert.Equal("b", bLink.Room.HostId);
            Assert.Contains(bLink.Last<RoomMessage>().Events, e => e.Kind == EventKind.HostChanged && e.PlayerId == "b");

            // Coming back doesn't take it back
            var (_, again) = ConnectWithToken("a", aLink.Last<WelcomeMessage>().ResumeToken);
            _server.Tick();
            Assert.Equal("b", again.Room.HostId);
        }

        [Fact]
        public void Host_stays_put_when_nobody_else_is_connected()
        {
            var (a, aLink, b, bLink) = TwoPlayers();
            _server.Disconnect(a);
            _server.Disconnect(b);

            _clock.Advance(_options.HostAwayLimit + TimeSpan.FromSeconds(5));
            _server.Tick();

            var (_, again) = ConnectWithToken("b", bLink.Last<WelcomeMessage>().ResumeToken);
            Assert.Equal("a", again.Room.HostId);
        }

        [Fact]
        public void Host_does_not_change_while_maps_are_being_picked()
        {
            var tiles = new ManualTiles();
            var options = Options.Create(_options);
            var server = new BingoServer(_clock, options, new AddressLimits(options), tiles, null, new Random(1));
            var aLink = new FakeLink();
            var a = server.Connect(aLink);
            server.Receive(a, new HelloMessage { PlayerId = "a", Name = "A" });
            server.Receive(a, new CreateRoomMessage());
            server.Receive(a, new SetTeamMessage { Team = 0 });
            var bLink = new FakeLink();
            var b = server.Connect(bLink);
            server.Receive(b, new HelloMessage { PlayerId = "b", Name = "B" });
            server.Receive(b, new JoinRoomMessage { Code = aLink.Room.Code });

            server.Receive(a, new StartGameMessage());
            server.Disconnect(a);
            _clock.Advance(_options.HostAwayLimit + TimeSpan.FromSeconds(5));
            server.Tick();

            Assert.Equal("a", bLink.Room.HostId);
            Assert.True(bLink.Room.Preparing);
        }

        private (ClientSession, FakeLink) ConnectWithToken(string id, string token)
        {
            var link = new FakeLink();
            var session = _server.Connect(link);
            _server.Receive(session, new HelloMessage { PlayerId = id, Name = id.ToUpperInvariant(), ResumeToken = token });
            return (session, link);
        }

        private sealed class ManualTiles : ITileSource
        {
            public Task<TileResult> GetTilesAsync(TileRequest request, System.Threading.CancellationToken token) =>
                new TaskCompletionSource<TileResult>().Task;
        }
    }
}
