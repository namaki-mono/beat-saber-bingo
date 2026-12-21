using System;

namespace BeatSaberBingo.Core.Rooms
{
    /// <summary>A room in a few words, for small displays outside the room's own screens.</summary>
    public static class RoomStatusText
    {
        /// <summary>"Lobby · 3/24", "In Game · 10/24" or "Game Over · 10/24".</summary>
        public static string Headline(RoomPhase phase, int players)
        {
            string name = phase == RoomPhase.Lobby ? "Lobby" : phase == RoomPhase.Running ? "In Game" : "Game Over";
            return $"{name} · {players}/{Room.MaxPlayers}";
        }

        /// <summary>"12:34 left", or null unless a game with a time limit is running.</summary>
        public static string TimeLeft(RoomPhase phase, DateTime? endsAt, DateTime now) =>
            phase == RoomPhase.Running && endsAt.HasValue ? $"{Countdown(endsAt.Value - now)} left" : null;

        /// <summary>"4:05", or "1:04:05" from an hour up. Never below zero.</summary>
        public static string Countdown(TimeSpan left)
        {
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            return left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left.Minutes:D2}:{left.Seconds:D2}" : $"{left.Minutes}:{left.Seconds:D2}";
        }
    }
}
