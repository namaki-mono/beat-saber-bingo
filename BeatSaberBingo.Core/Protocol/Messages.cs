using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;

namespace BeatSaberBingo.Core.Protocol
{
    // The payloads of the WebSocket protocol. Each class is one message type; ProtocolCodec maps
    // them to their wire names and wraps them in the { "v", "t", "d" } envelope.
    // Every field a client sends is untrusted: the server validates it before use.

    // ---- Client → server ----

    /// <summary>The first message on every connection.</summary>
    public sealed class HelloMessage
    {
        /// <summary>The platform user id (unverified: the server doesn't check platform identity yet).</summary>
        public string PlayerId;
        public string Name;
        /// <summary>"steam", "oculus", …, for display and logs.</summary>
        public string Platform;
        public string ModVersion;
        /// <summary>The token from an earlier <see cref="WelcomeMessage"/>, to take back a seat after a dropped connection.</summary>
        public string ResumeToken;
    }

    public sealed class CreateRoomMessage { }

    public sealed class JoinRoomMessage
    {
        public string Code;
    }

    public sealed class LeaveRoomMessage { }

    /// <summary>Asks for the public rooms. Answered with a <see cref="RoomListMessage"/>.</summary>
    public sealed class ListRoomsMessage
    {
        /// <summary>Optional: the room the player was last in. The answer says whether it would take them back.</summary>
        public string RejoinCode;
    }

    public sealed class SetTeamMessage
    {
        /// <summary>Null to spectate.</summary>
        public int? Team;
    }

    public sealed class SetSettingsMessage
    {
        public SettingsDto Settings;
    }

    /// <summary>Host only: the playlist a playlist room draws from. At most <see cref="MapPool.MaxEntries"/> maps.</summary>
    public sealed class SetMapPoolMessage
    {
        public string Name;
        public List<MapPoolEntryDto> Maps = new List<MapPoolEntryDto>();

        /// <summary>The pool, or null when anything in the message is malformed.</summary>
        public MapPool ToPool() =>
            Maps == null || Maps.Any(m => m == null) ? null
                : MapPool.TryCreate(Name, Maps.Select(m => (m.Hash, (IReadOnlyList<MapDifficulty>)m.Difficulties)).ToList());
    }

    public sealed class MapPoolEntryDto
    {
        public string Hash;
        /// <summary>Highlighted Standard difficulties; empty or null for none.</summary>
        public List<MapDifficulty> Difficulties;
    }

    public sealed class KickMessage
    {
        public string PlayerId;
    }

    public sealed class StartGameMessage { }

    public sealed class ReturnToLobbyMessage { }

    public sealed class SubmitScoreMessage
    {
        public int Tile;
        public int Score;
    }

    /// <summary>The player started a tile, or stopped playing. Unknown to servers from before 2026-12-21, which hang up on it.</summary>
    public sealed class SetPlayingMessage
    {
        /// <summary>Missing once the run is over.</summary>
        public int? Tile;
    }

    /// <summary>
    /// The caster overlay's only message, on its own connection: watch a room without a seat in it. Answered with a
    /// <see cref="RoomMessage"/>, and another after every change.
    /// </summary>
    public sealed class WatchRoomMessage
    {
        public string Code;
        /// <summary>Optional: the room's caster key, which shows what the fog of war hides.</summary>
        public string Key;
    }

    // ---- Server → client ----

    public sealed class WelcomeMessage
    {
        public string PlayerId;
        /// <summary>Keep this to take the seat back after a dropped connection (send it in the next hello).</summary>
        public string ResumeToken;
        /// <summary>True when the hello's token took back a seat; a room snapshot follows. False means no seat is kept.</summary>
        public bool Resumed;
    }

    /// <summary>
    /// The room as it is now, plus what just happened. Sent to everyone in the room after every change; clients
    /// replace their copy instead of applying changes, so a missed message can never leave a client out of sync.
    /// </summary>
    public sealed class RoomMessage
    {
        public RoomSnapshot Room;
        public List<EventDto> Events = new List<EventDto>();
        /// <summary>Only in the host's copy: the key for a caster link. Missing for everyone else, and from an older server.</summary>
        public string CasterKey;
    }

    /// <summary>The public rooms right now. Only what a stranger needs to pick one: no player ids, nothing private.</summary>
    public sealed class RoomListMessage
    {
        public List<RoomListEntryDto> Rooms = new List<RoomListEntryDto>();
        /// <summary>The asked <see cref="ListRoomsMessage.RejoinCode"/>, normalized; null when none was asked (or an older server).</summary>
        public string RejoinCode;
        /// <summary>Whether that room exists and would seat the player now. Set with <see cref="RejoinCode"/>.</summary>
        public bool? RejoinOpen;
    }

    public sealed class RoomListEntryDto
    {
        public string Code;
        /// <summary>The host's cleaned name. Outside text: show with rich text off.</summary>
        public string HostName;
        public Rooms.RoomPhase Phase;
        public int Players;
        public int MaxPlayers;
        public int GridSize;
        public int TeamCount;
        public MapSource Source;
        public Rooms.HotJoin HotJoin;
    }

    public enum LeftReason
    {
        Left,
        Kicked,
        /// <summary>The server closed the room (expired, or shutting down).</summary>
        Closed,
        /// <summary>The seat was taken back by a newer connection of the same player.</summary>
        Replaced
    }

    /// <summary>This client is no longer in a room.</summary>
    public sealed class LeftRoomMessage
    {
        public LeftReason Reason;
    }

    /// <summary>The answer to the sender's own <see cref="SubmitScoreMessage"/>.</summary>
    public sealed class ScoreResultMessage
    {
        public int Tile;
        public Rules.ClaimKind Claim;
    }

    public sealed class ErrorMessage
    {
        /// <summary>A <see cref="ErrorCodes"/> value. Clients show their own text for codes they know.</summary>
        public string Code;
        /// <summary>English fallback text, for logs and unknown codes.</summary>
        public string Message;
    }
}
