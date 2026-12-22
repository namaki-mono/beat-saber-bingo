using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage;
using HMUI;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The Bingo screens, following what the server says about the room:
    /// <list type="bullet">
    /// <item>not in a room: Home;</item>
    /// <item>in the lobby: the teams in the middle, settings on the left, players on the right;</item>
    /// <item>in or after a game: the board in the middle, the game's own settings panel on the left, the game status and events on the right;
    /// the selected tile in a pop-up over the board.</item>
    /// </list>
    /// It stays presented while the player is in a song, so runs come back here.
    /// </summary>
    internal class BingoFlowCoordinator : FlowCoordinator
    {
        private enum Screen { Home, Lobby, Game }

        private HomeViewController _home;
        private LobbyViewController _lobby;
        private RoomSettingsViewController _settings;
        private PlayersViewController _players;
        private BoardViewController _board;
        private GameStatusViewController _status;
        /// <summary>The game's own panel (player options, colors, mods), shared with Solo and the other modes.</summary>
        private GameplaySetupViewController _gameplaySetup;
        private BingoClient _client;
        private TileLauncher _launcher;
        private CoverCache _covers;
        private MapDownloader _downloader;
        private Screen _shown;
        /// <summary>
        /// True while the player is in a bingo song. The menu is inactive then, so screen switches (the host ended the
        /// game, a kick, the room closed) wait and happen when the song ends.
        /// </summary>
        private bool _inSong;
        /// <summary>
        /// The settings panel goes on the left once the screens stop sliding. Solo may have that same panel there when
        /// Bingo opens, and a screen ignores a view it already shows, so it would keep Solo's tabs.
        /// </summary>
        private bool _setupPending;
        /// <summary>How the mode under Bingo had set up the settings panel, given back on the way out; null when untouched.</summary>
        private (bool Modifiers, bool Environments, bool Colors, bool Multiplayer)? _setupBefore;

        private void Awake()
        {
            if (_home == null) _home = BeatSaberUI.CreateViewController<HomeViewController>();
            if (_lobby == null) _lobby = BeatSaberUI.CreateViewController<LobbyViewController>();
            if (_settings == null) _settings = BeatSaberUI.CreateViewController<RoomSettingsViewController>();
            if (_players == null) _players = BeatSaberUI.CreateViewController<PlayersViewController>();
            if (_board == null) _board = BeatSaberUI.CreateViewController<BoardViewController>();
            if (_status == null) _status = BeatSaberUI.CreateViewController<GameStatusViewController>();
        }

        public void Setup(BingoClient client, TileLauncher launcher, TilePreview preview, CoverCache covers, MapDownloader downloader, GameplaySetupViewController gameplaySetup)
        {
            _client = client;
            _launcher = launcher;
            _covers = covers;
            _downloader = downloader;
            _gameplaySetup = gameplaySetup;
            _home.Setup(client, Configuration.PluginConfig.Instance);
            _lobby.Setup(client);
            _settings.Setup(client);
            _players.Setup(client);
            _board.Setup(client, covers, downloader, preview);
            _status.Setup(client);
            _board.Detail.PlayClicked += Play;
            _board.Detail.DownloadClicked += Download;
            _covers.Loaded += _ => { _board.Refresh(); _board.Detail.Refresh(); };
            _downloader.Changed += _ => _board.Detail.Refresh();
        }

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            if (firstActivation) showBackButton = true;
            if (!addedToHierarchy) return;

            _inSong = false;   // safety net: a dropped launch must not freeze screen changes for good
            _launcher.Reset();
            _client.SetPlaying(null);
            _client.StateChanged += OnStateChanged;
            _client.RoomChanged += OnRoomChanged;
            _client.LeftRoom += OnLeftRoom;
            _client.Refused += OnRefused;

            _shown = Wanted();
            _setupBefore = null;
            _setupPending = _shown == Screen.Game && Parent() != BeatSaberUI.MainFlowCoordinator;
            switch (_shown)
            {
                case Screen.Home: ProvideInitialViewControllers(_home); break;
                case Screen.Lobby: ProvideInitialViewControllers(_lobby, _settings, _players); break;
                default: ProvideInitialViewControllers(_board, _setupPending ? null : PrepareGameplaySetup(), _status); break;
            }
            SetTitle("Beat Saber Bingo");   // without the room code, which has its own button
            RefreshAll();
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            if (!removedFromHierarchy) return;
            _client.StateChanged -= OnStateChanged;
            _client.RoomChanged -= OnRoomChanged;
            _client.LeftRoom -= OnLeftRoom;
            _client.Refused -= OnRefused;
        }

        protected override void BackButtonWasPressed(ViewController topViewController)
        {
            // Staying in a room keeps the connection (the Bingo button brings you back); otherwise hang up
            if (_client.Room == null) _client.Disconnect();
            var parent = Parent();
            if (parent != BeatSaberUI.MainFlowCoordinator)
            {
                // Take the side panels off at once. Solo swaps its own right panel as soon as it is back, which would
                // cut ours off mid-fade and leave it on screen; and the settings panel only refreshes when it comes back on
                SetLeftScreenViewController(null, ViewController.AnimationType.None);
                SetRightScreenViewController(null, ViewController.AnimationType.None);
            }
            if (_setupBefore.HasValue)
            {
                var before = _setupBefore.Value;
                _setupBefore = null;
                _gameplaySetup.Setup(before.Modifiers, before.Environments, before.Colors, before.Multiplayer,
                    PlayerSettingsPanelController.PlayerSettingsPanelLayout.Singleplayer);
            }
            parent.DismissFlowCoordinator(this);
        }

        /// <summary>The flow Bingo was opened from: the main menu, or any other mode through the status window.</summary>
        private FlowCoordinator Parent()
        {
            FlowCoordinator flow = BeatSaberUI.MainFlowCoordinator;
            while (flow.childFlowCoordinator != null && flow.childFlowCoordinator != this) flow = flow.childFlowCoordinator;
            return flow;
        }

        // ---- Playing a tile ----

        private void Play(int tile)
        {
            var room = _client.Room;
            if (room?.Board == null || tile < 0 || tile >= room.Board.Tiles.Count) return;

            // Remember which game this run belongs to: a run that ends after the game did must not count in the next one
            string code = room.Code;
            DateTime? startedAt = room.StartedAt;
            if (_launcher.Launch(tile, room, Configuration.PluginConfig.Instance.NoFail, outcome => OnRunFinished(outcome, code, startedAt), out var problem))
            {
                _inSong = true;
                _client.SetPlaying(tile);
            }
            else
                Plugin.Log.Warn($"Couldn't start tile {tile}: {problem}");
        }

        private async void Download(int tile)
        {
            try
            {
                var dto = _client.Room?.Board?.Tiles.ElementAtOrDefault(tile);
                if (dto == null) return;
                string problem = await _downloader.DownloadAsync(dto);
                _board.Refresh();
                if (problem == null) _board.PlaySongIfOpen(tile);
                else Plugin.Log.Warn($"Tile {tile} wasn't downloaded: {problem}");
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }

        private void OnRunFinished(RunOutcome outcome, string roomCode, DateTime? startedAt)
        {
            // Catch up on whatever changed during the song
            _inSong = false;
            _client.SetPlaying(null);
            Show(Wanted());
            RefreshAll();

            // Removed or closed during the song: Home already says why, so don't overwrite it
            if (_client.Room == null) return;

            // The pop-up comes back on the tile, but only if the board is still what's shown (the host may have ended
            // the game during the song); otherwise a deferred open would fire in some later game.
            // Once the game is over it stays closed, so it doesn't cover the winning line.
            _board.Select(outcome.Tile, open: _shown == Screen.Game && _client.Room.Phase == RoomPhase.Running);
            if (outcome.Counts) _client.SubmitRun(roomCode, startedAt, outcome.Tile, outcome.Score);
        }

        // ---- Following the client ----

        private void OnStateChanged()
        {
            Show(Wanted());
            RefreshAll();
        }

        private void OnRoomChanged(IReadOnlyList<EventDto> events)
        {
            _status.Events.AddEvents(events);
            Show(Wanted());
            RefreshAll();
        }

        private void OnLeftRoom(string why)
        {
            Show(Wanted());
            if (why != null) _home.ShowMessage(why);
            else _home.Refresh();
        }

        private void OnRefused(string text)
        {
            switch (_shown)
            {
                case Screen.Lobby: _lobby.ShowMessage(text); break;
                case Screen.Game: Plugin.Log.Warn($"Refused: {text}"); break;   // the board has no line for messages
                default: _home.ShowMessage(text); break;
            }
            _settings.Refresh();   // a refused settings change snaps back
        }

        private Screen Wanted()
        {
            var room = _client.Room;
            if (room == null) return Screen.Home;
            return room.Phase == RoomPhase.Lobby || room.Board == null ? Screen.Lobby : Screen.Game;
        }

        /// <summary>
        /// Catches up on a screen change that came while the screens were sliding, such as a held seat taken back just
        /// after Bingo opens.
        /// </summary>
        protected override void TransitionDidFinish()
        {
            base.TransitionDidFinish();
            if (!isActivated || _client == null) return;
            if (_setupPending && Wanted() == _shown)
            {
                _setupPending = false;
                SetLeftScreenViewController(PrepareGameplaySetup(), ViewController.AnimationType.In);
            }
            if (Wanted() == _shown) return;
            Show(Wanted());
            RefreshAll();
        }

        /// <summary>
        /// Switches screens, unless the player is in a song or the screens are still sliding; both catch up afterwards.
        /// During a slide the game drops the swap without a word but still records the new screen as shown. The side
        /// panels then belong to a screen that never appeared, and Back can't close it and leaves all input off.
        /// </summary>
        private void Show(Screen screen)
        {
            if (screen != _shown && isActivated && !_inSong && !isInTransition)
            {
                _shown = screen;
                _setupPending = false;
                switch (screen)
                {
                    case Screen.Home: SetScreens(_home, null, null); break;
                    case Screen.Lobby: SetScreens(_lobby, _settings, _players); break;
                    default:
                        SetScreens(_board, PrepareGameplaySetup(), _status);
                        _board.Detail.Show(_board.SelectedTile);
                        break;
                }
            }
        }

        /// <summary>
        /// The game's settings panel, set up for Bingo: without its Modifiers tab, since the tile decides the modifiers.
        /// Every mode shares this panel and picks its own tabs, so this runs each time before it is shown.
        /// Changes go to the saved player data, where <see cref="TileLauncher"/> reads them.
        /// </summary>
        private ViewController PrepareGameplaySetup()
        {
            if (_setupBefore == null && Parent() != BeatSaberUI.MainFlowCoordinator)
                _setupBefore = (_gameplaySetup._showModifiers, _gameplaySetup._showEnvironmentOverrideSettings,
                    _gameplaySetup._showColorSchemesSettings, _gameplaySetup._showMultiplayer);
            _gameplaySetup.Setup(showModifiers: false, showEnvironmentOverrideSettings: true, showColorSchemesSettings: true,
                showMultiplayer: false, PlayerSettingsPanelController.PlayerSettingsPanelLayout.Singleplayer);
            return _gameplaySetup;
        }

        private void SetScreens(ViewController main, ViewController left, ViewController right)
        {
            ReplaceTopViewController(main, animationType: ViewController.AnimationType.None);
            SetLeftScreenViewController(left, ViewController.AnimationType.None);
            SetRightScreenViewController(right, ViewController.AnimationType.None);
        }

        private void RefreshAll()
        {
            _home.Refresh();
            _lobby.Refresh();
            _settings.Refresh();
            _players.Refresh();
            _board.Refresh();
            _status.Refresh();
            _status.Events.Refresh();
            _board.Detail.Show(_board.SelectedTile);
        }

        private void OnDestroy()
        {
            // Not _gameplaySetup: it belongs to the game
            foreach (var view in new ViewController[] { _home, _lobby, _settings, _players, _board, _status })
                if (view != null) Destroy(view.gameObject);
        }
    }
}
