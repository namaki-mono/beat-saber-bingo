using System;
using BeatSaberBingo.Core.Rooms;
using Xunit;

namespace BeatSaberBingo.Tests
{
    public class RoomStatusTextTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(RoomPhase.Lobby, 3, "Lobby · 3/24")]
        [InlineData(RoomPhase.Running, 10, "In Game · 10/24")]
        [InlineData(RoomPhase.Ended, 24, "Game Over · 24/24")]
        public void Headline_names_the_phase_and_counts_players(RoomPhase phase, int players, string expected) =>
            Assert.Equal(expected, RoomStatusText.Headline(phase, players));

        [Theory]
        [InlineData(754, "12:34 left")]
        [InlineData(5, "0:05 left")]
        [InlineData(-3, "0:00 left")]
        [InlineData(3600, "1:00:00 left")]
        [InlineData(3845, "1:04:05 left")]
        public void Time_left_counts_down_to_zero(int seconds, string expected) =>
            Assert.Equal(expected, RoomStatusText.TimeLeft(RoomPhase.Running, Now.AddSeconds(seconds), Now));

        [Fact]
        public void No_time_left_without_a_limit() =>
            Assert.Null(RoomStatusText.TimeLeft(RoomPhase.Running, null, Now));

        [Theory]
        [InlineData(RoomPhase.Lobby)]
        [InlineData(RoomPhase.Ended)]
        public void No_time_left_outside_a_running_game(RoomPhase phase) =>
            Assert.Null(RoomStatusText.TimeLeft(phase, Now.AddMinutes(5), Now));
    }
}
