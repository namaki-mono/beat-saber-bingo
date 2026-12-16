using System;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Core.Rules;
using Newtonsoft.Json.Linq;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class ProtocolTests
    {
        private static T RoundTrip<T>(T payload) where T : class
        {
            var json = ProtocolCodec.Encode(payload);
            Assert.True(ProtocolCodec.TryDecode(json, out var decoded, out var error), $"decode failed: {error} for {json}");
            return Assert.IsType<T>(decoded);
        }

        [Fact]
        public void The_envelope_carries_version_type_and_camel_cased_data()
        {
            var json = JObject.Parse(ProtocolCodec.Encode(new SubmitScoreMessage { Tile = 12, Score = 845210 }));

            Assert.Equal(ProtocolCodec.Version, json.Value<int>("v"));
            Assert.Equal("submitScore", json.Value<string>("t"));
            Assert.Equal(12, json["d"].Value<int>("tile"));
            Assert.Equal(845210, json["d"].Value<int>("score"));
        }

        [Fact]
        public void Messages_round_trip()
        {
            var hello = RoundTrip(new HelloMessage { PlayerId = "7656", Name = "Alice", Platform = "steam", ResumeToken = "tok" });
            Assert.Equal(("7656", "Alice", "tok"), (hello.PlayerId, hello.Name, hello.ResumeToken));

            Assert.Null(RoundTrip(new SetTeamMessage { Team = null }).Team);
            Assert.Equal(3, RoundTrip(new SetTeamMessage { Team = 3 }).Team);
            Assert.Equal(LeftReason.Kicked, RoundTrip(new LeftRoomMessage { Reason = LeftReason.Kicked }).Reason);
            Assert.Equal(ClaimKind.Stolen, RoundTrip(new ScoreResultMessage { Tile = 2, Claim = ClaimKind.Stolen }).Claim);

            var settings = RoundTrip(new SetSettingsMessage { Settings = new SettingsDto { TeamCount = 3, GridSize = 4, TimeLimitMinutes = 30 } }).Settings;
            Assert.Equal(TimeSpan.FromMinutes(30), settings.ToSettings().TimeLimit);
            Assert.Equal(RoomSettings.DefaultGracePeriod, settings.ToSettings().GracePeriod);

            var noGrace = RoundTrip(new SetSettingsMessage { Settings = new SettingsDto { TeamCount = 2, GridSize = 5, GraceMinutes = 0 } }).Settings;
            Assert.Equal(TimeSpan.Zero, noGrace.ToSettings().GracePeriod);
            Assert.Equal(12, SettingsDto.From(new RoomSettings(2, 5, null, gracePeriod: TimeSpan.FromMinutes(12))).GraceMinutes);

            // An older mod doesn't send Hot Join: that means Yes
            Assert.True(ProtocolCodec.TryDecode("{\"v\":" + ProtocolCodec.Version + ",\"t\":\"setSettings\",\"d\":{\"settings\":{\"teamCount\":2,\"gridSize\":5}}}", out var old, out _));
            Assert.Equal(HotJoin.Yes, ((SetSettingsMessage)old).Settings.ToSettings().HotJoin);
            var spectate = RoundTrip(new SetSettingsMessage { Settings = SettingsDto.From(TestData.WithHotJoin(HotJoin.Spectator)) }).Settings;
            Assert.Equal(HotJoin.Spectator, spectate.ToSettings().HotJoin);

            Assert.Equal("AB2C", RoundTrip(new ListRoomsMessage { RejoinCode = "AB2C" }).RejoinCode);
            var answer = RoundTrip(new RoomListMessage { RejoinCode = "AB2C", RejoinOpen = false });
            Assert.Equal(("AB2C", (bool?)false), (answer.RejoinCode, answer.RejoinOpen));
            // An older mod asks without a code, and an older server answers without the fields
            Assert.True(ProtocolCodec.TryDecode("{\"v\":" + ProtocolCodec.Version + ",\"t\":\"listRooms\",\"d\":{}}", out var plain, out _));
            Assert.Null(((ListRoomsMessage)plain).RejoinCode);
            Assert.Null(RoundTrip(new RoomListMessage()).RejoinOpen);
        }

        [Fact]
        public void A_room_snapshot_round_trips_with_board_and_result()
        {
            var room = TestData.RunningGame();
            foreach (int i in new[] { 0, 1, 2, 3, 4 }) room.SubmitScore("b", i, 100 + i);

            var message = RoundTrip(new RoomMessage { Room = RoomSnapshot.From(room, id => id == "a") });
            var snap = message.Room;

            Assert.Equal(("ABC234", RoomPhase.Ended, "a"), (snap.Code, snap.Phase, snap.HostId));
            Assert.Equal(new[] { true, false }, snap.Players.Select(p => p.Connected));
            Assert.Equal(25, snap.Board.Tiles.Count);
            Assert.Equal((1, 104, "b"), (snap.Board.Tiles[4].Team.Value, snap.Board.Tiles[4].TopScore, snap.Board.Tiles[4].TopPlayerId));
            Assert.Null(snap.Board.Tiles[5].Team);
            Assert.Equal(("b", 104), (snap.Board.Tiles[4].Scores.Single().PlayerId, snap.Board.Tiles[4].Scores.Single().Score));
            Assert.Null(snap.Board.Tiles[5].Scores);
            Assert.Equal(1, snap.Result.WinningTeam);
            Assert.Equal(LineKind.Row, snap.Result.Line.Kind);
            Assert.Equal(DateTimeKind.Utc, snap.StartedAt.Value.Kind);
        }

        [Fact]
        public void A_tiles_difficulty_label_reaches_the_snapshot_and_is_left_out_when_missing()
        {
            var room = TestData.LobbyWithTwoTeams();
            var tiles = TestData.Tiles(25);
            tiles[0] = new BeatSaberBingo.Core.Maps.TileSpec(tiles[0].MapHash, "Standard", tiles[0].Difficulty,
                info: new BeatSaberBingo.Core.Maps.MapInfo(null, "Song", null, null, null, difficultyLabel: "Chaos"));
            room.Start("a", tiles);

            var json = ProtocolCodec.Encode(new RoomMessage { Room = RoomSnapshot.From(room, _ => true) });
            var snap = RoundTrip(new RoomMessage { Room = RoomSnapshot.From(room, _ => true) }).Room;

            Assert.Equal("Chaos", snap.Board.Tiles[0].DifficultyLabel);
            Assert.Null(snap.Board.Tiles[1].DifficultyLabel);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "difficultyLabel"));
        }

        [Fact]
        public void Messages_without_data_decode_to_an_empty_payload()
        {
            Assert.True(ProtocolCodec.TryDecode("{\"v\":" + ProtocolCodec.Version + ",\"t\":\"createRoom\"}", out var payload, out _));
            Assert.IsType<CreateRoomMessage>(payload);
        }

        [Fact]
        public void Another_protocol_version_is_reported_as_such()
        {
            Assert.False(ProtocolCodec.TryDecode("{\"v\":1,\"t\":\"createRoom\",\"d\":{}}", out _, out var error));
            Assert.Equal(ErrorCodes.UnsupportedVersion, error);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{\"t\":\"createRoom\"}")]
        [InlineData("{\"v\":\"2\",\"t\":\"createRoom\"}")]
        [InlineData("{\"v\":4,\"t\":\"dropTables\"}")]
        [InlineData("{\"v\":4,\"t\":\"submitScore\",\"d\":[1,2]}")]
        [InlineData("{\"v\":4,\"t\":\"submitScore\",\"d\":{\"tile\":\"twelve\"}}")]
        [InlineData("{\"v\":4,\"t\":\"submitScore\",\"d\":{\"score\":99999999999999999999}}")]
        [InlineData("{\"v\":4,\"t\":\"leftRoom\",\"d\":{\"reason\":1}}")]
        [InlineData("{\"v\":4,\"t\":\"leftRoom\",\"d\":{\"reason\":\"exploded\"}}")]
        [InlineData("{\"v\":4,\"t\":\"createRoom\"}{\"v\":3,\"t\":\"createRoom\"}")]
        public void Malformed_frames_are_bad_messages(string json)
        {
            Assert.False(ProtocolCodec.TryDecode(json, out var payload, out var error));
            Assert.Null(payload);
            Assert.Equal(ErrorCodes.BadMessage, error);
        }

        [Fact]
        public void Deep_nesting_is_refused()
        {
            string deep = new string('[', 100) + new string(']', 100);
            Assert.False(ProtocolCodec.TryDecode("{\"v\":" + ProtocolCodec.Version + ",\"t\":\"joinRoom\",\"d\":{\"code\":" + deep + "}}", out _, out _));
        }

        [Fact]
        public void Saved_settings_round_trip()
        {
            var saved = SettingsDto.From(new RoomSettings(4, 3, TimeSpan.FromMinutes(30),
                source: BeatSaberBingo.Core.Maps.MapSource.Playlist, modifierChance: 0.5,
                allowedModifiers: new[] { BeatSaberBingo.Core.Maps.GameModifier.GhostNotes }, isPublic: true,
                gracePeriod: TimeSpan.Zero, hotJoin: HotJoin.Spectator, maxModifiersPerTile: 2));
            saved.Filters.MinRating = 0.8;

            var back = ProtocolCodec.DecodeSettings(ProtocolCodec.EncodeSettings(saved));

            Assert.NotNull(back);
            Assert.Equal(ProtocolCodec.EncodeSettings(saved), ProtocolCodec.EncodeSettings(back));
            Assert.Equal(4, back.TeamCount);
            Assert.True(back.Public);
            Assert.Equal(0.8, back.Filters.MinRating);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{\"teamCount\":9,\"gridSize\":5}")]
        [InlineData("{\"teamCount\":2,\"gridSize\":5,\"source\":\"nowhere\"}")]
        [InlineData("{\"teamCount\":2,\"gridSize\":5} {}")]
        public void Bad_saved_settings_read_as_none(string json)
        {
            Assert.Null(ProtocolCodec.DecodeSettings(json));
        }

        [Fact]
        public void Type_names_in_the_data_are_ignored()
        {
            var json = "{\"v\":" + ProtocolCodec.Version + ",\"t\":\"joinRoom\",\"d\":{\"$type\":\"System.IO.FileInfo, mscorlib\",\"code\":\"ABC2\"}}";
            Assert.True(ProtocolCodec.TryDecode(json, out var payload, out _));
            Assert.Equal("ABC2", Assert.IsType<JoinRoomMessage>(payload).Code);
        }

        [Fact]
        public void Room_errors_map_to_camel_cased_codes()
        {
            Assert.Equal("teamLocked", ErrorCodes.From(RoomError.TeamLocked));
        }

        // ---- Room codes ----

        [Fact]
        public void Generated_codes_are_well_formed_and_vary()
        {
            var rng = new Random(1);
            var codes = Enumerable.Range(0, 200).Select(_ => RoomCodes.Generate(b => rng.NextBytes(b))).ToList();

            Assert.All(codes, c => Assert.Equal(4, c.Length));
            Assert.All(codes, c => Assert.Equal(c, RoomCodes.Normalize(c)));
            Assert.True(codes.Distinct().Count() > 190);
        }

        [Theory]
        [InlineData("abc2", "ABC2")]
        [InlineData("AB-C2", "ABC2")]
        [InlineData(" a b c 2 ", "ABC2")]
        [InlineData("ABC", null)]
        [InlineData("ABC23", null)]
        [InlineData("ABC234", null)]
        [InlineData("AB1O", null)]
        [InlineData(null, null)]
        public void Typed_codes_are_normalized(string typed, string expected)
        {
            Assert.Equal(expected, RoomCodes.Normalize(typed));
        }
    }
}
