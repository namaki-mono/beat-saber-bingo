using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Rooms;
using Xunit;

namespace BeatSaberBingo.Tests
{
    internal sealed class FakeClock : IClock
    {
        public DateTime UtcNow { get; set; } = new DateTime(2026, 11, 10, 20, 0, 0, DateTimeKind.Utc);
        public void Advance(TimeSpan by) => UtcNow += by;
    }

    internal static class TestData
    {
        /// <summary>count tiles on distinct made-up maps.</summary>
        public static List<TileSpec> Tiles(int count, int? maxScore = null) =>
            Enumerable.Range(0, count)
                .Select(i => new TileSpec($"hash{i:D4}", "Standard", MapDifficulty.Expert, maxScore: maxScore))
                .ToList();

        /// <summary>A room with host "a" on team 0 and "b" on team 1, still in the lobby.</summary>
        public static Room LobbyWithTwoTeams(FakeClock clock = null)
        {
            var room = new Room("ABC234", clock ?? new FakeClock());
            Assert.True(room.Join("a", "Alice").Ok);
            Assert.True(room.Join("b", "Bob").Ok);
            Assert.True(room.SetTeam("a", 0).Ok);
            Assert.True(room.SetTeam("b", 1).Ok);
            return room;
        }

        /// <summary>Default settings with no grace period, so a line wins as soon as it is made.</summary>
        public static RoomSettings NoGrace { get; } = new RoomSettings(2, 5, null, gracePeriod: TimeSpan.Zero);

        public static RoomSettings WithHotJoin(HotJoin hotJoin) => new RoomSettings(2, 5, null, gracePeriod: TimeSpan.Zero, hotJoin: hotJoin);

        /// <summary>The same room with a running game on the given settings (<see cref="NoGrace"/> when none are given).</summary>
        public static Room RunningGame(RoomSettings settings = null, FakeClock clock = null, int? maxScore = null)
        {
            var room = LobbyWithTwoTeams(clock);
            Assert.True(room.SetSettings("a", settings ?? NoGrace).Ok);
            Assert.True(room.Start("a", Tiles(room.Settings.TileCount, maxScore)).Ok);
            return room;
        }

        public static T Single<T>(CommandResult result) where T : RoomEvent => Assert.Single(result.Events.OfType<T>());
    }
}
