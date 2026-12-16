using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Configuration;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.ViewControllers;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The intro (DESIGN 8.1): what the mod is and how to play on the left; the public rooms (with filters), Create,
    /// Quick Join and Join on the right. The list refreshes by polling while this screen is showing.
    /// </summary>
    [ViewDefinition("BeatSaberBingo.UI.HomeView.bsml")]
    internal class HomeViewController : BSMLAutomaticViewController
    {
        private const float PollSeconds = 5f;
        /// <summary>How long "Joining..." waits for the server before giving the buttons back.</summary>
        private const float JoinTimeoutSeconds = 10f;
        private const string HowToPlay =
            "1. Join a room and pick a team.\n" +
            "2. Play any tile. A cleared run claims it.\n" +
            "3. Teammates raise the top score. Rivals steal with a higher one.\n" +
            "4. The first full row, column or diagonal wins.";

        private static readonly Color Online = new Color(0.31f, 0.82f, 0.48f);
        private static readonly Color Pending = new Color(1f, 0.82f, 0.25f);

        private BingoClient _client;
        private PluginConfig _config;
        /// <summary>A message for the player (an error, or why they left a room), shown until their next action.</summary>
        private string _message;
        /// <summary>Every public room the server listed, and the ones the filters let through (what the list shows).</summary>
        private List<RoomListEntryDto> _rooms = new List<RoomListEntryDto>(), _shown = new List<RoomListEntryDto>();
        /// <summary>What the player is waiting on after Create or a join ("Joining..."), or null.</summary>
        private string _pending;
        private float _pendingSince;
        private Coroutine _poll;
        private bool _parsed;

#pragma warning disable CS0649 // assigned by BSML
        [UIComponent("status")] private TextMeshProUGUI _status;
        [UIComponent("badge")] private TextMeshProUGUI _badge;
        [UIComponent("intro")] private TextMeshProUGUI _intro;
        [UIComponent("howto")] private TextMeshProUGUI _howTo;
        [UIComponent("rooms")] private CustomListTableData _list;
        [UIComponent("hide-full")] private Button _hideFull;
        [UIComponent("hide-running")] private Button _hideRunning;
        [UIComponent("join-keyboard")] private ModalKeyboard _keyboard;
        [UIComponent("join-modal")] private ModalView _joinModal;
        [UIComponent("join-title")] private TextMeshProUGUI _joinTitle;
        [UIComponent("join-details")] private TextMeshProUGUI _joinDetails;
        [UIParams] private BeatSaberMarkupLanguage.Parser.BSMLParserParams _params;
#pragma warning restore CS0649

        /// <summary>The room picked from the list, waiting for the player to confirm.</summary>
        private RoomListEntryDto _picked;

        public void Setup(BingoClient client, PluginConfig config)
        {
            _client = client;
            _config = config;
        }

        [UIValue("version-text")] private string VersionText => $"Version {Plugin.Metadata.HVersion}";

        [UIValue("can-act")]
        private bool CanAct => _client != null && _pending == null
            && (_client.State == ConnectionState.Offline || _client.State == ConnectionState.Online)
            && _client.TryGetServer(out _, out _);

        [UIValue("can-rejoin")] private bool CanRejoin => CanAct && _client.Room == null && _client.CanRejoin;

        [UIValue("show-filters")] private bool ShowFilters => !CanRejoin;

        [UIValue("can-quick-join")] private bool CanQuickJoin => CanAct && QuickJoinPick() != null;

        [UIValue("rooms-title")] private string RoomsTitle => _rooms.Count > 0 ? $"Public Rooms ({_rooms.Count})" : "Public Rooms";

        [UIValue("join-code")] private string JoinCode { get; set; } = "";

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
            UiLayout.CloseModal(_keyboard?.ModalView);
            UiLayout.CloseModal(_joinModal);
            _pending = null;
            _client.PublicRoomsChanged -= OnPublicRoomsChanged;
            _client.PublicRoomsChanged += OnPublicRoomsChanged;
            if (_poll != null) StopCoroutine(_poll);
            _poll = StartCoroutine(Poll());
            Refresh();
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
            // A join switches screens while the keyboard is still animating closed; that strands it on screen
            UiLayout.CloseModal(_keyboard?.ModalView);
            UiLayout.CloseModal(_joinModal);
            _pending = null;
            _client.PublicRoomsChanged -= OnPublicRoomsChanged;
            if (_poll != null) StopCoroutine(_poll);
            _poll = null;
        }

        private IEnumerator Poll()
        {
            // Connect once when Home opens, unless something already went wrong (the server is down, or another
            // game took this seat): the poll itself never reconnects, so it can't fight a takeover or hammer a dead server
            if (CanAct && _client.State == ConnectionState.Offline && _client.Problem == null && _client.Room == null)
                _client.RequestRoomList();
            while (true)
            {
                yield return new WaitForSecondsRealtime(PollSeconds);
                if (_client.State == ConnectionState.Online && _client.Room == null) _client.RequestRoomList();
                // The server never answered a join: give the buttons back rather than wait forever
                if (_pending != null && Time.realtimeSinceStartup - _pendingSince > JoinTimeoutSeconds)
                    ShowMessage("The server did not answer. Try again.");
            }
        }

        private void OnPublicRoomsChanged()
        {
            _rooms = _client.PublicRooms.ToList();
            RefreshList();
            Refresh();
        }

        [UIAction("room-selected")]
        private void RoomSelected(TableView table, int index)
        {
            table.ClearSelection();
            if (index < 0 || index >= _shown.Count || !CanAct) return;

            var room = _shown[index];
            if (room.Players >= room.MaxPlayers)
            {
                ShowMessage("That room is full.");
                return;
            }
            // Ask first: a click on a list row is easy to make by accident
            _picked = room;
            _joinTitle.text = $"Join {room.HostName}'s room?";
            _joinDetails.text = $"{room.Code}  ·  {Details(room, false)}";
            _params.EmitEvent("show-join-room");
        }

        [UIAction("confirm-join")]
        private void ConfirmJoin()
        {
            _params.EmitEvent("hide-join-room");
            if (_picked == null || !CanAct) return;
            string code = _picked.Code;
            _picked = null;
            Join(code);
        }

        [UIAction("quick-join")]
        private void QuickJoin()
        {
            var room = CanAct ? QuickJoinPick() : null;
            if (room != null) Join(room.Code);
        }

        /// <summary>
        /// Quick Join's pick: the fullest public room still in its lobby with a free seat, so players gather in one room
        /// rather than spread over many. Ignores the filters: they only change what the list shows.
        /// </summary>
        private RoomListEntryDto QuickJoinPick() => _rooms
            .Where(r => r.Phase == RoomPhase.Lobby && r.Players < r.MaxPlayers)
            .OrderByDescending(r => r.Players)
            .FirstOrDefault();

        [UIAction("rejoin")]
        private void Rejoin()
        {
            StartPending("Rejoining...");
            _client.Rejoin();
            Refresh();
        }

        [UIAction("toggle-full")]
        private void ToggleFull()
        {
            _config.HideFullRooms = !_config.HideFullRooms;
            RefreshList();
            Refresh();
        }

        [UIAction("toggle-running")]
        private void ToggleRunning()
        {
            _config.HideRunningRooms = !_config.HideRunningRooms;
            RefreshList();
            Refresh();
        }

        [UIAction("#post-parse")]
        private void PostParse()
        {
            // Wrapped texts: pin their width so TextMeshPro's one-line width can't widen the row (bs-ui-design 2)
            UiLayout.PinWidth(_status, 58f);
            UiLayout.PinWidth(_intro, 44f);
            UiLayout.PinWidth(_howTo, 44f);
            _howTo.text = HowToPlay;
            _parsed = true;
            RefreshList();
            Refresh();
        }

        [UIAction("create")]
        private void Create()
        {
            StartPending("Creating a room...");
            _client.CreateRoom();
            Refresh();
        }

        [UIAction("join-entered")]
        private void JoinEntered(string typed)
        {
            string code = RoomCodes.Normalize(typed);
            if (code == null)
            {
                ShowMessage($"A room code is {RoomCodes.Length} letters and numbers.");
                return;
            }
            Join(code);
        }

        private void Join(string code)
        {
            StartPending($"Joining {code}...");
            _client.JoinRoom(code);
            Refresh();
        }

        private void StartPending(string text)
        {
            _message = null;
            _pending = text;
            _pendingSince = Time.realtimeSinceStartup;
        }

        /// <summary>Shows a message (an error, or why the player left a room). It also ends any "Joining...".</summary>
        public void ShowMessage(string text)
        {
            _message = text;
            _pending = null;
            Refresh();
        }

        private void RefreshList()
        {
            if (!_parsed) return;
            _shown = _rooms
                .Where(r => !(_config.HideFullRooms && r.Players >= r.MaxPlayers))
                .Where(r => !(_config.HideRunningRooms && r.Phase != RoomPhase.Lobby))
                .ToList();
            // Host names come from other players; the server strips markup characters, so rich text can't be injected
            _list.Data = _shown.Select(r => new CustomListTableData.CustomCellInfo($"{r.Code}  {r.HostName}", Details(r, true))).ToList();
            _list.TableView.ReloadData();
            EnableCellRichText();

            SetLabel(_hideFull, _config.HideFullRooms ? "Show Full" : "Hide Full");
            SetLabel(_hideRunning, _config.HideRunningRooms ? "Show In Game" : "Hide In Game");
        }

        /// <summary>
        /// List cells come with rich text off; turn it on for our phase colors. The table also builds cells while it
        /// scrolls, so <see cref="Update"/> repeats this a few times a second while the screen shows.
        /// </summary>
        private void EnableCellRichText()
        {
            foreach (var text in _list.TableView.GetComponentsInChildren<TextMeshProUGUI>(true)) text.richText = true;
        }

        private float _nextRichTextCheck;

        private void Update()
        {
            if (!_parsed || _shown.Count == 0 || Time.unscaledTime < _nextRichTextCheck) return;
            _nextRichTextCheck = Time.unscaledTime + 0.25f;
            EnableCellRichText();
        }

        /// <summary>
        /// The filter buttons say what a click does. (A color can't mark them on: the game's button animations own the
        /// label's color.)
        /// </summary>
        private static void SetLabel(Button button, string text)
        {
            var label = button != null ? button.GetComponentInChildren<TextMeshProUGUI>() : null;
            if (label != null) label.text = text;
        }

        /// <summary>The room's phase (colored when <paramref name="color"/>), players, board and teams, and whether a joiner can only watch.</summary>
        private static string Details(RoomListEntryDto r, bool color)
        {
            bool full = r.Players >= r.MaxPlayers;
            string phase = r.Phase == RoomPhase.Lobby ? "Lobby" : r.Phase != RoomPhase.Running ? "Finished"
                // The list's lines are cut at about 30 characters; the pop-up (no color) has room for more
                : r.HotJoin == HotJoin.Spectator ? (color ? "Spectate" : "Spectate only") : "In game";
            // Green for a lobby you can join, yellow for a game under way, gray once it is over
            string hex = r.Phase == RoomPhase.Lobby ? "#4fd17a" : r.Phase == RoomPhase.Running ? "#ffd23f" : "#9fb3c8";
            string players = $"{r.Players}/{r.MaxPlayers}";
            if (color)
            {
                phase = $"<color={hex}>{phase}</color>";
                if (full) players = $"<color=#ff8080>{players} full</color>";
            }
            return $"{phase}  ·  {players}  ·  {r.GridSize}x{r.GridSize}  ·  {r.TeamCount} teams"
                   + (r.Source == MapSource.Playlist ? "  ·  Playlist" : "");
        }

        public void Refresh()
        {
            // A failed connection ends a pending join: the client is offline again
            if (_pending != null && _client != null && _client.State == ConnectionState.Offline && _client.Problem != null)
            {
                _message = null;
                _pending = null;
            }
            NotifyPropertyChanged(nameof(CanAct));
            NotifyPropertyChanged(nameof(CanRejoin));
            NotifyPropertyChanged(nameof(ShowFilters));
            NotifyPropertyChanged(nameof(CanQuickJoin));
            NotifyPropertyChanged(nameof(RoomsTitle));
            if (_status == null || _client == null) return;

            RefreshBadge();

            string text;
            var color = UiLayout.Muted;
            // Plain dots: the game's font may lack the ellipsis character
            if (_client.State == ConnectionState.Connecting && _pending == null) text = "Connecting...";
            else if (_client.State == ConnectionState.Reconnecting) text = "Reconnecting...";
            else if (_pending != null) { text = _pending; color = Pending; }
            else if (_message != null) { text = _message; color = UiLayout.Warning; }
            else if (_client.Problem != null) { text = _client.Problem; color = UiLayout.Warning; }
            else if (!_client.TryGetServer(out _, out var problem))
                text = problem + "\nDeveloper Mode can use a local one.";   // two lines: the status row fits no more
            else if (CanRejoin) text = $"You were in room {_client.LastRoomCode}.";
            else if (_client.State != ConnectionState.Online) text = "Looking for rooms...";
            else if (_rooms.Count == 0) text = "No public rooms yet. Create one!";
            else if (_shown.Count == 0) text = $"Filters hide all {_rooms.Count} rooms.";
            else if (_shown.Count < _rooms.Count) text = $"{_shown.Count} of {_rooms.Count} visible";
            else text = "";

            _status.text = text;
            _status.color = color;
        }

        /// <summary>The connection, top right of the room list.</summary>
        private void RefreshBadge()
        {
            if (_badge == null) return;
            switch (_client.State)
            {
                case ConnectionState.Online: _badge.text = "Online"; _badge.color = Online; break;
                case ConnectionState.Connecting:
                case ConnectionState.Reconnecting: _badge.text = "Connecting..."; _badge.color = Pending; break;
                default:
                    _badge.text = _client.Problem != null || !_client.TryGetServer(out _, out _) ? "Offline" : "";
                    _badge.color = UiLayout.Muted;
                    break;
            }
        }
    }
}
