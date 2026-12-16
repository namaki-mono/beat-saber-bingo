using System;

namespace BeatSaberBingo.Core
{
    /// <summary>The time source for rules that need one (the time limit), so tests can control it.</summary>
    public interface IClock
    {
        DateTime UtcNow { get; }
    }

    public sealed class SystemClock : IClock
    {
        public static readonly SystemClock Instance = new SystemClock();
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
