using System;
using System.Linq;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Core.Rules;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class RoomTests
    {
        // ---- Seats and host ----

        [Fact]
        public void The_first_player_in_becomes_host_and_everyone_starts_as_a_spectator()
        {
            var room = new Room("ABC234", new FakeClock());
            var first = room.Join("a", "Alice");
            room.Join("b", "Bob");

            Assert.Equal("a", TestData.Single<HostChanged>(first).HostId);
            Assert.Equal("a", room.HostId);
            Assert.All(room.Players, p => Assert.Null(p.Team));
        }

        [Fact]
        public void When_the_host_leaves_the_earliest_joined_player_takes_over()
        {
            var room = new Room("ABC234", new FakeClock());
            room.Join("a", "Alice");
            room.Join("b", "Bob");
            room.Join("c", "Cara");

            var result = room.Leave("a");

            Assert.Equal("b", TestData.Single<HostChanged>(result).HostId);
            Assert.Equal("b", room.HostId);
        }

        [Fact]
        public void The_last_player_leaving_empties_the_room()
        {
            var room = new Room("ABC234", new FakeClock());
            room.Join("a", "Alice");
            var result = room.Leave("a");

            Assert.True(room.IsEmpty);
            Assert.Null(room.HostId);
            Assert.Null(TestData.Single<HostChanged>(result).HostId);
        }

        [Fact]
        public void A_player_cannot_join_twice()
        {
            var room = new Room("ABC234", new FakeClock());
            room.Join("a", "Alice");
            Assert.Equal(RoomError.AlreadyInRoom, room.Join("a", "Alice again").Error);
        }

        [Fact]
        public void A_full_room_refuses_more_players()
        {
            var room = new Room("ABC234", new FakeClock());
            for (int i = 0; i < Room.MaxPlayers; i++) Assert.True(room.Join($"p{i}", $"Player {i}").Ok);
            Assert.Equal(RoomError.RoomFull, room.Join("late", "Late").Error);
        }

        [Fact]
        public void Only_the_host_can_kick_and_a_kicked_player_cannot_return()
        {
            var room = TestData.LobbyWithTwoTeams();

            Assert.Equal(RoomError.NotHost, room.Kick("b", "a").Error);
            Assert.Equal(RoomError.CannotKickSelf, room.Kick("a", "a").Error);
            Assert.Equal(RoomError.PlayerNotFound, room.Kick("a", "nobody").Error);

            var kick = room.Kick("a", "b");
            Assert.Equal(PlayerLeaveReason.Kicked, TestData.Single<PlayerLeft>(kick).Reason);
            Assert.Equal(RoomError.Banned, room.Join("b", "Bob").Error);
        }

        [Fact]
        public void A_player_who_left_keeps_their_teams_tiles()
        {
            var room = TestData.RunningGame();
            room.SubmitScore("b", 0, 500);
            room.Leave("b");

            Assert.Equal(1, room.Board.Tiles[0].HoldingTeam);
        }

        // ---- Names ----

        [Theory]
        [InlineData("  Alice  ", "Alice")]
        [InlineData("Al\tice\n", "Al ice")]
        [InlineData("<size=500>Big</size>", "size=500Big/size")]
        [InlineData("A\u0000B", "AB")]
        public void Names_are_cleaned(string given, string expected)
        {
            Assert.Equal(expected, PlayerNames.Clean(given));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("<>")]
        public void A_name_with_nothing_usable_is_refused(string name)
        {
            var room = new Room("ABC234", new FakeClock());
            Assert.Equal(RoomError.InvalidName, room.Join("a", name).Error);
        }

        [Fact]
        public void Long_names_are_cut_without_splitting_an_emoji()
        {
            string name = new string('x', PlayerNames.MaxLength - 1) + "😀";   // the emoji straddles the limit
            string clean = PlayerNames.Clean(name);

            Assert.Equal(PlayerNames.MaxLength - 1, clean.Length);
            Assert.False(char.IsHighSurrogate(clean[clean.Length - 1]));
        }

        // ---- Teams and settings ----

        [Fact]
        public void Team_must_exist()
        {
            var room = TestData.LobbyWithTwoTeams();
            Assert.Equal(RoomError.InvalidTeam, room.SetTeam("a", 2).Error);
            Assert.Equal(RoomError.InvalidTeam, room.SetTeam("a", -1).Error);
        }

        [Fact]
        public void Teams_are_free_in_the_lobby_but_fixed_once_picked_in_a_game()
        {
            var room = TestData.LobbyWithTwoTeams();
            Assert.True(room.SetTeam("a", 1).Ok);
            Assert.True(room.SetTeam("a", null).Ok);
            Assert.True(room.SetTeam("a", 0).Ok);

            room.Start("a", TestData.Tiles(25));
            Assert.Equal(RoomError.TeamLocked, room.SetTeam("a", 1).Error);
            Assert.Equal(RoomError.TeamLocked, room.SetTeam("a", null).Error);
        }

        [Fact]
        public void Leaving_and_rejoining_a_game_restores_the_fixed_team()
        {
            var room = TestData.RunningGame();
            room.Leave("b");

            var rejoin = room.Join("b", "Bob");

            Assert.Equal(1, room.FindPlayer("b").Team);
            Assert.Equal(1, TestData.Single<TeamChanged>(rejoin).Team);
            Assert.Equal(RoomError.TeamLocked, room.SetTeam("b", 0).Error);
        }

        [Fact]
        public void A_new_game_forgets_teams_of_players_who_left_the_last_one()
        {
            var room = TestData.RunningGame();
            room.Leave("b");
            room.ReturnToLobby("a");
            room.Start("a", TestData.Tiles(25));

            room.Join("b", "Bob");

            Assert.Null(room.FindPlayer("b").Team);
        }

        [Fact]
        public void A_late_joiner_can_pick_a_team_during_a_game()
        {
            var room = TestData.RunningGame();
            room.Join("c", "Cara");

            Assert.True(room.SetTeam("c", 1).Ok);
            Assert.Equal(ClaimKind.Claimed, room.SubmitScore("c", 7, 300).Claim);
        }

        // ---- Hot Join ----

        [Fact]
        public void Hot_join_is_on_by_default_and_must_be_a_known_value()
        {
            Assert.Equal(HotJoin.Yes, RoomSettings.Default.HotJoin);
            Assert.True(TestData.WithHotJoin(HotJoin.Spectator).IsValid);
            Assert.False(TestData.WithHotJoin((HotJoin)99).IsValid);
        }

        [Fact]
        public void Without_hot_join_nobody_new_gets_in_until_the_lobby()
        {
            var room = TestData.LobbyWithTwoTeams();
            room.SetSettings("a", TestData.WithHotJoin(HotJoin.No));
            Assert.True(room.Join("early", "Early").Ok);
            room.Start("a", TestData.Tiles(25));
            Assert.Equal(RoomError.JoinClosed, room.Join("c", "Cara").Error);
            Assert.Null(room.FindPlayer("c"));

            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("a", i, 100);
            Assert.Equal(RoomPhase.Ended, room.Phase);
            Assert.Equal(RoomError.JoinClosed, room.Join("c", "Cara").Error);

            room.ReturnToLobby("a");
            Assert.True(room.Join("c", "Cara").Ok);
            Assert.True(room.SetTeam("c", 1).Ok);
        }

        [Fact]
        public void With_spectator_hot_join_a_late_joiner_only_watches_until_the_lobby()
        {
            var room = TestData.RunningGame(TestData.WithHotJoin(HotJoin.Spectator));
            Assert.True(room.Join("c", "Cara").Ok);
            Assert.Null(room.FindPlayer("c").Team);
            Assert.Equal(RoomError.SpectatorsOnly, room.SetTeam("c", 1).Error);
            Assert.Equal(RoomError.NotOnTeam, room.SubmitScore("c", 7, 300).Error);

            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("a", i, 100);
            Assert.True(room.Join("d", "Dan").Ok);

            room.ReturnToLobby("a");
            Assert.True(room.SetTeam("c", 1).Ok);
        }

        [Theory]
        [InlineData(HotJoin.No)]
        [InlineData(HotJoin.Spectator)]
        public void Without_full_hot_join_a_player_with_no_team_at_the_start_keeps_spectating(HotJoin hotJoin)
        {
            var room = TestData.LobbyWithTwoTeams();
            room.SetSettings("a", TestData.WithHotJoin(hotJoin));
            room.Join("c", "Cara");
            room.Start("a", TestData.Tiles(25));

            Assert.Equal(RoomError.SpectatorsOnly, room.SetTeam("c", 1).Error);
        }

        [Theory]
        [InlineData(HotJoin.No)]
        [InlineData(HotJoin.Spectator)]
        public void A_player_who_left_their_team_mid_game_returns_to_it_whatever_hot_join_says(HotJoin hotJoin)
        {
            var room = TestData.RunningGame(TestData.WithHotJoin(hotJoin));
            room.Leave("b");

            Assert.True(room.Join("b", "Bob").Ok);
            Assert.Equal(1, room.FindPlayer("b").Team);

            room.Kick("a", "b");
            Assert.Equal(RoomError.Banned, room.Join("b", "Bob").Error);
        }

        [Fact]
        public void Only_the_host_changes_settings_and_only_in_the_lobby()
        {
            var room = TestData.LobbyWithTwoTeams();
            var settings = new RoomSettings(3, 4, null);

            Assert.Equal(RoomError.NotHost, room.SetSettings("b", settings).Error);
            Assert.True(room.SetSettings("a", settings).Ok);
            Assert.Equal(4, room.Settings.GridSize);

            room.Start("a", TestData.Tiles(16));
            Assert.Equal(RoomError.WrongPhase, room.SetSettings("a", RoomSettings.Default).Error);
        }

        [Theory]
        [InlineData(1, 5)]
        [InlineData(5, 5)]
        [InlineData(2, 2)]
        [InlineData(2, 8)]
        public void Settings_outside_the_ranges_are_refused(int teams, int size)
        {
            var room = TestData.LobbyWithTwoTeams();
            Assert.Equal(RoomError.InvalidSettings, room.SetSettings("a", new RoomSettings(teams, size, null)).Error);
        }

        [Theory]
        [InlineData(2)]
        [InlineData(4)]
        public void Two_to_four_teams_are_accepted(int teams)
        {
            var room = TestData.LobbyWithTwoTeams();
            Assert.True(room.SetSettings("a", new RoomSettings(teams, 5, null)).Ok);
        }

        [Fact]
        public void Time_limits_outside_the_range_are_refused()
        {
            var room = TestData.LobbyWithTwoTeams();
            Assert.Equal(RoomError.InvalidSettings, room.SetSettings("a", new RoomSettings(2, 5, TimeSpan.FromMinutes(1))).Error);
            Assert.Equal(RoomError.InvalidSettings, room.SetSettings("a", new RoomSettings(2, 5, TimeSpan.FromHours(4))).Error);
            Assert.True(room.SetSettings("a", new RoomSettings(2, 5, TimeSpan.FromMinutes(30))).Ok);
        }

        [Fact]
        public void Fewer_teams_turn_players_on_removed_teams_into_spectators()
        {
            var room = TestData.LobbyWithTwoTeams();
            room.SetSettings("a", new RoomSettings(3, 5, null));
            room.Join("c", "Cara");
            room.SetTeam("c", 2);

            var result = room.SetSettings("a", new RoomSettings(2, 5, null));

            Assert.Null(room.FindPlayer("c").Team);
            Assert.Equal("c", TestData.Single<TeamChanged>(result).PlayerId);
            Assert.Equal(0, room.FindPlayer("a").Team);
        }

        // ---- Starting ----

        [Fact]
        public void Starting_needs_the_host_the_right_tile_count_distinct_maps_and_a_player_on_a_team()
        {
            var room = TestData.LobbyWithTwoTeams();

            Assert.Equal(RoomError.NotHost, room.Start("b", TestData.Tiles(25)).Error);
            Assert.Equal(RoomError.WrongTileCount, room.Start("a", TestData.Tiles(24)).Error);

            var duplicate = TestData.Tiles(25);
            duplicate[24] = duplicate[0];
            Assert.Equal(RoomError.DuplicateMap, room.Start("a", duplicate).Error);

            room.SetTeam("a", null);
            room.SetTeam("b", null);
            Assert.Equal(RoomError.NoPlayersOnTeams, room.Start("a", TestData.Tiles(25)).Error);
            Assert.Equal(RoomPhase.Lobby, room.Phase);
        }

        [Fact]
        public void Starting_creates_the_board_and_cannot_happen_twice()
        {
            var room = TestData.LobbyWithTwoTeams();
            var result = room.Start("a", TestData.Tiles(25));

            Assert.Equal(RoomPhase.Running, room.Phase);
            Assert.Equal(25, TestData.Single<GameStarted>(result).Board.Tiles.Count);
            Assert.Null(TestData.Single<GameStarted>(result).EndsAt);
            Assert.Equal(RoomError.WrongPhase, room.Start("a", TestData.Tiles(25)).Error);
        }

        // ---- Scoring ----

        [Fact]
        public void Scores_need_a_running_game_and_a_team()
        {
            var room = TestData.LobbyWithTwoTeams();
            Assert.Equal(RoomError.WrongPhase, room.SubmitScore("a", 0, 100).Error);

            room.Start("a", TestData.Tiles(25));
            room.Join("c", "Cara");
            Assert.Equal(RoomError.NotOnTeam, room.SubmitScore("c", 0, 100).Error);
            Assert.Equal(RoomError.NotInRoom, room.SubmitScore("nobody", 0, 100).Error);
        }

        [Theory]
        [InlineData(-1, 100)]
        [InlineData(25, 100)]
        public void Scores_on_tiles_off_the_board_are_refused(int tile, int score)
        {
            var room = TestData.RunningGame();
            Assert.Equal(RoomError.InvalidTile, room.SubmitScore("a", tile, score).Error);
        }

        [Fact]
        public void Impossible_scores_are_refused()
        {
            var room = TestData.RunningGame(maxScore: 1000);

            Assert.Equal(RoomError.InvalidScore, room.SubmitScore("a", 0, -1).Error);
            Assert.Equal(RoomError.InvalidScore, room.SubmitScore("a", 0, 1001).Error);
            Assert.True(room.SubmitScore("a", 0, 1000).Ok);
        }

        [Fact]
        public void A_refused_score_is_not_kept_as_a_best()
        {
            var room = TestData.RunningGame(maxScore: 1000);

            room.SubmitScore("b", 0, 1001);
            Assert.False(room.Board.Tiles[0].BestScores.ContainsKey("b"));
        }

        [Fact]
        public void A_claim_is_broadcast_and_a_score_too_low_to_matter_is_not()
        {
            var room = TestData.RunningGame();

            var claim = room.SubmitScore("a", 6, 500);
            var update = TestData.Single<TileUpdated>(claim);
            Assert.Equal((6, ClaimKind.Claimed, 0, 500, "a"), (update.TileIndex, update.Kind, update.Team, update.Score, update.PlayerId));

            var tooLow = room.SubmitScore("b", 6, 500);
            Assert.True(tooLow.Ok);
            Assert.Equal(ClaimKind.None, tooLow.Claim);
            Assert.Empty(tooLow.Events);

            var steal = room.SubmitScore("b", 6, 501);
            Assert.Equal(ClaimKind.Stolen, steal.Claim);
            Assert.Equal(0, TestData.Single<TileUpdated>(steal).PreviousTeam);
        }

        // ---- Winning ----

        [Fact]
        public void Completing_a_line_wins_and_ends_the_game()
        {
            var room = TestData.RunningGame();
            foreach (int i in new[] { 0, 1, 2, 3 }) room.SubmitScore("b", i, 100);
            Assert.Equal(RoomPhase.Running, room.Phase);

            var last = room.SubmitScore("b", 4, 100);

            var ended = TestData.Single<GameEnded>(last);
            Assert.Equal(RoomPhase.Ended, room.Phase);
            Assert.Equal(GameEndReason.Line, ended.Result.Reason);
            Assert.Equal(1, ended.Result.WinningTeam);
            Assert.Equal((LineKind.Row, 0), (ended.Result.Line.Kind, ended.Result.Line.Index));
            Assert.Equal(new[] { 0, 5 }, ended.Result.TileCounts);
        }

        [Fact]
        public void A_steal_can_complete_a_line()
        {
            var room = TestData.RunningGame();
            foreach (int i in new[] { 0, 5, 10, 15 }) room.SubmitScore("a", i, 100);
            room.SubmitScore("b", 20, 100);

            var steal = room.SubmitScore("a", 20, 200);

            Assert.Equal(0, TestData.Single<GameEnded>(steal).Result.WinningTeam);
        }

        [Fact]
        public void Scores_after_the_game_ended_do_not_count()
        {
            var room = TestData.RunningGame();
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("b", i, 100);

            Assert.Equal(RoomError.WrongPhase, room.SubmitScore("a", 0, 999).Error);
            Assert.Equal(1, room.Board.Tiles[0].HoldingTeam);
        }

        // ---- Time limit ----

        [Fact]
        public void When_time_runs_out_the_team_with_most_tiles_wins()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(new RoomSettings(2, 5, TimeSpan.FromMinutes(30)), clock);
            room.SubmitScore("a", 0, 100);
            room.SubmitScore("a", 6, 100);
            room.SubmitScore("b", 12, 100);

            clock.Advance(TimeSpan.FromMinutes(29));
            Assert.Empty(room.CheckTime().Events);

            clock.Advance(TimeSpan.FromMinutes(1));
            var ended = TestData.Single<GameEnded>(room.CheckTime());
            Assert.Equal(GameEndReason.TimeLimit, ended.Result.Reason);
            Assert.Equal(0, ended.Result.WinningTeam);
            Assert.Equal(RoomPhase.Ended, room.Phase);
        }

        [Fact]
        public void Equal_tile_counts_at_the_time_limit_are_a_draw()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(new RoomSettings(2, 5, TimeSpan.FromMinutes(30)), clock);
            room.SubmitScore("a", 0, 100);
            room.SubmitScore("b", 1, 100);

            clock.Advance(TimeSpan.FromMinutes(31));
            var ended = TestData.Single<GameEnded>(room.CheckTime());

            Assert.True(ended.Result.IsDraw);
        }

        [Fact]
        public void A_score_that_arrives_after_the_time_limit_ends_the_game_and_is_refused()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(new RoomSettings(2, 5, TimeSpan.FromMinutes(30)), clock);
            room.SubmitScore("a", 0, 100);

            clock.Advance(TimeSpan.FromMinutes(30));
            var late = room.SubmitScore("b", 1, 100);

            Assert.Equal(RoomError.WrongPhase, late.Error);
            Assert.Equal(0, TestData.Single<GameEnded>(late).Result.WinningTeam);
            Assert.Null(room.Board.Tiles[1].HoldingTeam);
        }

        // ---- Grace period ----

        private static RoomSettings Grace(int minutes, int? timeLimitMinutes = null) =>
            new RoomSettings(2, 5, timeLimitMinutes.HasValue ? TimeSpan.FromMinutes(timeLimitMinutes.Value) : (TimeSpan?)null,
                gracePeriod: TimeSpan.FromMinutes(minutes));

        [Fact]
        public void Grace_periods_outside_the_range_are_refused_and_the_default_is_five_minutes()
        {
            var room = TestData.LobbyWithTwoTeams();
            Assert.Equal(TimeSpan.FromMinutes(5), RoomSettings.Default.GracePeriod);
            Assert.Equal(RoomError.InvalidSettings, room.SetSettings("a", Grace(21)).Error);
            Assert.Equal(RoomError.InvalidSettings, room.SetSettings("a", Grace(-1)).Error);
            Assert.True(room.SetSettings("a", Grace(0)).Ok);
            Assert.True(room.SetSettings("a", Grace(20)).Ok);
        }

        [Fact]
        public void A_line_made_during_grace_wins_when_grace_ends()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(5), clock);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("b", i, 100);
            Assert.Equal(RoomPhase.Running, room.Phase);

            clock.Advance(TimeSpan.FromMinutes(4));
            Assert.Empty(room.CheckTime().Events);

            clock.Advance(TimeSpan.FromMinutes(1));
            var ended = TestData.Single<GameEnded>(room.CheckTime());
            Assert.Equal(GameEndReason.Line, ended.Result.Reason);
            Assert.Equal(1, ended.Result.WinningTeam);
            Assert.Equal((LineKind.Row, 0), (ended.Result.Line.Kind, ended.Result.Line.Index));
        }

        [Fact]
        public void A_line_broken_during_grace_does_not_win()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(5), clock);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("b", i, 100);
            room.SubmitScore("a", 2, 200);

            clock.Advance(TimeSpan.FromMinutes(5));
            Assert.Empty(room.CheckTime().Events);
            Assert.Equal(RoomPhase.Running, room.Phase);
        }

        [Fact]
        public void A_line_made_after_grace_wins_at_once()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(5), clock);
            clock.Advance(TimeSpan.FromMinutes(5));
            foreach (int i in new[] { 0, 1, 2, 3 }) room.SubmitScore("b", i, 100);

            Assert.Equal(1, TestData.Single<GameEnded>(room.SubmitScore("b", 4, 100)).Result.WinningTeam);
        }

        [Fact]
        public void Several_lines_when_grace_ends_go_to_the_team_with_most_tiles()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(5), clock);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("a", i, 100);
            foreach (int i in new[] { 5, 6, 7, 8, 9, 10 }) room.SubmitScore("b", i, 100);

            clock.Advance(TimeSpan.FromMinutes(5));
            var ended = TestData.Single<GameEnded>(room.CheckTime());

            Assert.Equal(1, ended.Result.WinningTeam);
            Assert.Equal((LineKind.Row, 1), (ended.Result.Line.Kind, ended.Result.Line.Index));
        }

        [Fact]
        public void Several_lines_with_equal_tiles_when_grace_ends_are_a_draw()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(5), clock);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("a", i, 100);
            foreach (int i in new[] { 5, 6, 7, 8, 9 }) room.SubmitScore("b", i, 100);

            clock.Advance(TimeSpan.FromMinutes(5));
            var ended = TestData.Single<GameEnded>(room.CheckTime());

            Assert.True(ended.Result.IsDraw);
            Assert.Equal(GameEndReason.Line, ended.Result.Reason);
            Assert.Null(ended.Result.Line);
        }

        [Fact]
        public void A_score_after_grace_ends_lets_a_held_line_win_first()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(5), clock);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("b", i, 100);

            clock.Advance(TimeSpan.FromMinutes(6));
            var late = room.SubmitScore("a", 2, 200);

            Assert.Equal(RoomError.WrongPhase, late.Error);
            Assert.Equal(1, TestData.Single<GameEnded>(late).Result.WinningTeam);
            Assert.Equal(1, room.Board.Tiles[2].HoldingTeam);
        }

        [Fact]
        public void A_time_limit_inside_grace_ends_by_most_tiles()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(20, timeLimitMinutes: 10), clock);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("b", i, 100);

            clock.Advance(TimeSpan.FromMinutes(25));
            var ended = TestData.Single<GameEnded>(room.CheckTime());

            Assert.Equal(GameEndReason.TimeLimit, ended.Result.Reason);
            Assert.Equal(1, ended.Result.WinningTeam);
        }

        [Fact]
        public void A_time_limit_equal_to_grace_ends_by_most_tiles()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(10, timeLimitMinutes: 10), clock);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("b", i, 100);
            room.SubmitScore("a", 10, 100);

            clock.Advance(TimeSpan.FromMinutes(10));
            var ended = TestData.Single<GameEnded>(room.CheckTime());

            Assert.Equal(GameEndReason.TimeLimit, ended.Result.Reason);
            Assert.Equal(1, ended.Result.WinningTeam);
        }

        [Fact]
        public void A_steal_completing_a_line_during_grace_waits_for_grace_to_end()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(5), clock);
            foreach (int i in new[] { 0, 5, 10, 15 }) room.SubmitScore("a", i, 100);
            room.SubmitScore("b", 20, 100);

            var steal = room.SubmitScore("a", 20, 200);
            Assert.Equal(ClaimKind.Stolen, steal.Claim);
            Assert.Empty(steal.Events.OfType<GameEnded>());

            clock.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(0, TestData.Single<GameEnded>(room.CheckTime()).Result.WinningTeam);
        }

        [Fact]
        public void With_three_teams_a_tie_between_two_line_holders_is_a_draw_even_if_a_third_team_has_more_tiles()
        {
            var clock = new FakeClock();
            var room = TestData.LobbyWithTwoTeams(clock);
            Assert.True(room.SetSettings("a", new RoomSettings(3, 5, null, gracePeriod: TimeSpan.FromMinutes(5))).Ok);
            room.Join("c", "Cara");
            room.SetTeam("c", 2);
            Assert.True(room.Start("a", TestData.Tiles(25)).Ok);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("a", i, 100);
            foreach (int i in new[] { 5, 6, 7, 8, 9 }) room.SubmitScore("b", i, 100);
            foreach (int i in new[] { 10, 11, 12, 15, 16, 17 }) room.SubmitScore("c", i, 100);

            clock.Advance(TimeSpan.FromMinutes(5));
            var ended = TestData.Single<GameEnded>(room.CheckTime());

            Assert.True(ended.Result.IsDraw);
            Assert.Equal(GameEndReason.Line, ended.Result.Reason);
        }

        [Fact]
        public void A_late_tick_still_lets_grace_end_before_a_later_time_limit()
        {
            var clock = new FakeClock();
            var room = TestData.RunningGame(Grace(5, timeLimitMinutes: 10), clock);
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("b", i, 100);

            clock.Advance(TimeSpan.FromMinutes(11));
            Assert.Equal(GameEndReason.Line, TestData.Single<GameEnded>(room.CheckTime()).Result.Reason);
        }

        // ---- Back to the lobby ----

        [Fact]
        public void The_host_returns_to_the_lobby_with_teams_kept()
        {
            var room = TestData.RunningGame();
            Assert.Equal(RoomError.NotHost, room.ReturnToLobby("b").Error);

            Assert.True(room.ReturnToLobby("a").Ok);
            Assert.Equal(RoomPhase.Lobby, room.Phase);
            Assert.Null(room.Board);
            Assert.Equal(1, room.FindPlayer("b").Team);
            Assert.Equal(RoomError.WrongPhase, room.ReturnToLobby("a").Error);
            Assert.True(room.Start("a", TestData.Tiles(25)).Ok);
        }
    }
}
