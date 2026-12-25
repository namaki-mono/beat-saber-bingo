namespace BeatSaberBingo.Server
{
    /// <summary>
    /// Limits and timings, from the "Bingo" section of appsettings.json. The defaults are meant for a
    /// small friends-only server; tune them in config rather than code.
    /// </summary>
    public sealed class BingoServerOptions
    {
        public int MaxConnections { get; set; } = 500;
        public int MaxConnectionsPerAddress { get; set; } = 8;
        public int MaxRooms { get; set; } = 200;

        /// <summary>Overlay pages that may watch one room at once.</summary>
        public int MaxWatchersPerRoom { get; set; } = 20;

        /// <summary>The largest frame a client may send. Real messages are well under 1 KB.</summary>
        public int MaxMessageBytes { get; set; } = 16 * 1024;
        /// <summary>Messages a client may send per second on average, and in a burst, before it is disconnected.</summary>
        public double MessagesPerSecond { get; set; } = 10;
        public int MessageBurst { get; set; } = 20;
        /// <summary>Frames queued for a client that reads too slowly before it is disconnected.</summary>
        public int OutboxSize { get; set; } = 64;

        /// <summary>Wrong room codes an address may try per minute (stops guessing codes).</summary>
        public int FailedJoinsPerMinute { get; set; } = 10;
        public int RoomsCreatedPerAddressPerMinute { get; set; } = 5;

        public TimeSpan HelloTimeout { get; set; } = TimeSpan.FromSeconds(10);
        /// <summary>How long a dropped player keeps their seat.</summary>
        public TimeSpan SeatGrace { get; set; } = TimeSpan.FromMinutes(10);
        /// <summary>A host whose connection is down this long passes host to a connected player.</summary>
        public TimeSpan HostAwayLimit { get; set; } = TimeSpan.FromMinutes(1);
        /// <summary>A room with nobody connected closes after this long.</summary>
        public TimeSpan RoomIdle { get; set; } = TimeSpan.FromMinutes(10);
        public TimeSpan MaxRoomAge { get; set; } = TimeSpan.FromHours(12);

        /// <summary>The BeatSaver API the server asks for maps.</summary>
        public string BeatSaverApiUrl { get; set; } = "https://api.beatsaver.com";

        /// <summary>
        /// Offline development only: when set (relative to the server folder), BeatSaver rooms draw from this map list
        /// instead of BeatSaver. Playlist rooms still look their maps up on BeatSaver. Empty by default.
        /// </summary>
        public string MapListPath { get; set; } = "";

        /// <summary>
        /// When set, the client's address is read from this header instead of the socket, for a server behind a
        /// tunnel or proxy (Cloudflare: "CF-Connecting-IP"). Leave it empty when clients connect directly,
        /// or anyone could fake their address.
        /// </summary>
        public string ClientAddressHeader { get; set; }
    }
}
