using System.Runtime.CompilerServices;
using IPA.Config.Stores;
using IPA.Config.Stores.Attributes;
using IPA.Config.Stores.Converters;

[assembly: InternalsVisibleTo(GeneratedStore.AssemblyVisibilityTarget)]
namespace BeatSaberBingo.Configuration
{
    /// <summary>Where a bingo song shows the tile's holder and score to beat, in the order the setting lists them.</summary>
    internal enum TileInfoPlacement { Off, Top, Bottom, Left, Right }

    /// <summary>Saved to "UserData/Beat Saber Bingo.json" (BSIPA names it after the manifest's display name).</summary>
    internal class PluginConfig
    {
        public static PluginConfig Instance { get; set; }

        /// <summary>
        /// Developer tools: connects to <see cref="DevServerUrl"/> (a local server) instead of the public one, and allows
        /// unencrypted ws:// addresses. Only set by editing the config file with the game closed.
        /// </summary>
        public virtual bool DeveloperMode { get; set; }

        /// <summary>The server used in Developer Mode.</summary>
        [NonNullable] public virtual string DevServerUrl { get; set; } = "ws://localhost:7300/ws";

        /// <summary>
        /// The server's token for this player's seat, so a crash or restart can take the seat back. Useless once the
        /// seat expires on the server.
        /// </summary>
        [NonNullable] public virtual string ResumeToken { get; set; } = "";

        /// <summary>
        /// The room this player was last in, while they still may have a seat there (cleared when the server says
        /// they left). Shows Home's Rejoin button after a dropped connection or a restart.
        /// </summary>
        [NonNullable] public virtual string LastRoomCode { get; set; } = "";

        /// <summary>Home's room list filter: hide rooms with no free seats.</summary>
        public virtual bool HideFullRooms { get; set; }

        /// <summary>Home's room list filter: hide rooms whose game has started or ended.</summary>
        public virtual bool HideRunningRooms { get; set; }

        /// <summary>The tile pop-up's No Fail toggle: tiles start with No Fail, and a run that reaches zero energy doesn't count.</summary>
        public virtual bool NoFail { get; set; }

        /// <summary>The Bingo tab's Tile Info setting (Gameplay/TileHud).</summary>
        [UseConverter(typeof(EnumConverter<TileInfoPlacement>))]
        public virtual TileInfoPlacement TileInfo { get; set; } = TileInfoPlacement.Right;

        /// <summary>Where the status window starts, and where Reset Window Position puts it: near the floor, just in front of the main screen: under Solo's song list and past its row of song categories.</summary>
        public const float DefaultStatusWindowX = 0f, DefaultStatusWindowY = 0.25f, DefaultStatusWindowZ = 3.2f;

        /// <summary>Shows the room's status in the menus while Bingo is closed (UI/StatusWindow).</summary>
        public virtual bool StatusWindow { get; set; } = true;

        /// <summary>Whether holding the trigger on the status window moves it.</summary>
        public virtual bool StatusWindowDraggable { get; set; } = true;

        /// <summary>The status window's place in the menu, in meters. It always faces the player, so there is no rotation.</summary>
        public virtual float StatusWindowX { get; set; } = DefaultStatusWindowX;
        public virtual float StatusWindowY { get; set; } = DefaultStatusWindowY;
        public virtual float StatusWindowZ { get; set; } = DefaultStatusWindowZ;

        /// <summary>
        /// The settings this player last chose as host, as JSON (<c>ProtocolCodec.EncodeSettings</c>), sent again when
        /// they create a room. Empty for the defaults. Settings of someone else's room are never saved here.
        /// </summary>
        [NonNullable] public virtual string SavedRoomSettings { get; set; } = "";

        /// <summary>The title of the playlist this player last picked as host, picked again in their next Playlist room.</summary>
        [NonNullable] public virtual string SavedPlaylist { get; set; } = "";

        public virtual void Changed() { }
    }
}
