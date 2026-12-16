using System;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// The tile being played right now, and the game it belongs to. App-scoped, so things in the song can read it.
    /// <see cref="TileLauncher"/> sets it when a run starts and clears it when the run is over; a restart from the
    /// pause menu keeps it.
    /// </summary>
    internal sealed class BingoRun
    {
        private string _roomCode;
        private DateTime? _gameStartedAt;

        /// <summary>The tile's index, or -1 when no bingo run is going on.</summary>
        public int Tile { get; private set; } = -1;
        public bool Active => Tile >= 0;

        public void Begin(int tile, RoomSnapshot room)
        {
            Tile = tile;
            _roomCode = room?.Code;
            _gameStartedAt = room?.StartedAt;
        }

        public void End() => Tile = -1;

        /// <summary>Whether this room is still in the game the run was started in.</summary>
        public bool InSameGame(RoomSnapshot room) =>
            room?.Board != null && room.Code == _roomCode && room.StartedAt == _gameStartedAt &&
            Tile >= 0 && Tile < room.Board.Tiles.Count;

        /// <summary>Whether a score from this run can still count.</summary>
        public bool StillCounts(RoomSnapshot room) => InSameGame(room) && room.Phase == RoomPhase.Running;
    }
}
