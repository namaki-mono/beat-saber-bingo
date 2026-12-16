using System;
using BeatSaberBingo.Core.Rules;

namespace BeatSaberBingo.Core.Rooms
{
    /// <summary>Something everyone in the room should hear about. Values are copied, so events stay true after later changes.</summary>
    public abstract class RoomEvent { }

    public enum PlayerLeaveReason
    {
        Left,
        Kicked
    }

    public sealed class PlayerJoined : RoomEvent
    {
        internal PlayerJoined(string playerId, string name) { PlayerId = playerId; Name = name; }
        public string PlayerId { get; }
        public string Name { get; }
    }

    public sealed class PlayerLeft : RoomEvent
    {
        internal PlayerLeft(string playerId, PlayerLeaveReason reason) { PlayerId = playerId; Reason = reason; }
        public string PlayerId { get; }
        public PlayerLeaveReason Reason { get; }
    }

    public sealed class HostChanged : RoomEvent
    {
        internal HostChanged(string hostId) { HostId = hostId; }
        /// <summary>Null when the room is now empty.</summary>
        public string HostId { get; }
    }

    public sealed class TeamChanged : RoomEvent
    {
        internal TeamChanged(string playerId, int? team) { PlayerId = playerId; Team = team; }
        public string PlayerId { get; }
        /// <summary>Null when the player became a spectator.</summary>
        public int? Team { get; }
    }

    public sealed class SettingsChanged : RoomEvent
    {
        internal SettingsChanged(RoomSettings settings) { Settings = settings; }
        public RoomSettings Settings { get; }
    }

    public sealed class MapPoolChanged : RoomEvent
    {
        internal MapPoolChanged(string name, int size) { Name = name; Size = size; }
        public string Name { get; }
        public int Size { get; }
    }

    public sealed class GameStarted : RoomEvent
    {
        internal GameStarted(Board board, DateTime startedAt, DateTime? endsAt) { Board = board; StartedAt = startedAt; EndsAt = endsAt; }
        public Board Board { get; }
        public DateTime StartedAt { get; }
        public DateTime? EndsAt { get; }
    }

    public sealed class TileUpdated : RoomEvent
    {
        internal TileUpdated(int tileIndex, ClaimKind kind, int team, int? previousTeam, int score, string playerId)
        {
            TileIndex = tileIndex;
            Kind = kind;
            Team = team;
            PreviousTeam = previousTeam;
            Score = score;
            PlayerId = playerId;
        }

        public int TileIndex { get; }
        public ClaimKind Kind { get; }
        /// <summary>The team now holding the tile.</summary>
        public int Team { get; }
        public int? PreviousTeam { get; }
        /// <summary>The tile's new top score.</summary>
        public int Score { get; }
        public string PlayerId { get; }
    }

    public sealed class GameEnded : RoomEvent
    {
        internal GameEnded(GameResult result) { Result = result; }
        public GameResult Result { get; }
    }

    public sealed class ReturnedToLobby : RoomEvent
    {
        internal ReturnedToLobby() { }
    }
}
