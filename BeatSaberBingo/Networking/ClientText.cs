using BeatSaberBingo.Core.Protocol;

namespace BeatSaberBingo.Networking
{
    /// <summary>What players read for server errors and departures. Short, and in the player's terms.</summary>
    internal static class ClientText
    {
        public static string Error(ErrorMessage error)
        {
            switch (error.Code)
            {
                case ErrorCodes.RoomNotFound: return "No room with that code.";
                case ErrorCodes.RateLimited: return "Too many tries. Wait a minute.";
                case ErrorCodes.ServerFull: return "The server is full right now.";
                // The server says how many it found and where; that's more useful than anything generic
                case ErrorCodes.NotEnoughMaps: return string.IsNullOrEmpty(error.Message) ? "Not enough maps for this board. Loosen the map filters or pick a smaller board." : error.Message + " Loosen the filters or pick a smaller board.";
                case ErrorCodes.NoMapPool: return "Pick a playlist first.";
                case ErrorCodes.BeatSaverUnavailable: return "Couldn't reach BeatSaver. Try again in a moment.";
                case ErrorCodes.Preparing: return "The game is starting...";
                case "invalidScore": return "That score isn't possible on this map, so it wasn't counted.";
                case "invalidMapPool": return "That playlist can't be used.";
                case ErrorCodes.UnsupportedVersion: return "Update Beat Saber Bingo to play on this server.";
                case ErrorCodes.AlreadyConnected: return "You're already connected from another game.";
                case ErrorCodes.AlreadyInARoom: return "You're still in another room. Try again in a few minutes.";
                case "banned": return "You were removed from this room.";
                case "roomFull": return "That room is full.";
                case "notHost": return "Only the host can do that.";
                case "teamLocked": return "Teams are fixed once a game starts.";
                case "joinClosed": return "That game has already started. Try again once it's over.";
                case "spectatorsOnly": return "You can pick a team back in the lobby.";
                case "noPlayersOnTeams": return "Someone needs to join a team first.";
                case "invalidName": return "Your name can't be shown. Check your platform name.";
                default: return string.IsNullOrEmpty(error.Message) ? $"Server error: {error.Code}" : error.Message;
            }
        }

        public static string Left(LeftReason reason)
        {
            switch (reason)
            {
                case LeftReason.Kicked: return "The host removed you from the room.";
                case LeftReason.Closed: return "The room closed.";
                case LeftReason.Replaced: return "You joined from another game.";
                default: return null;
            }
        }
    }
}
