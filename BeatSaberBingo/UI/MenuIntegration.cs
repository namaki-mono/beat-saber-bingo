using System;
using BeatSaberBingo.Configuration;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.MenuButtons;
using Zenject;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The main menu's "Bingo" mod button, which opens the Bingo screens.
    /// Registered for this menu and removed after it.
    /// </summary>
    internal class MenuIntegration : IInitializable, IDisposable
    {
        private readonly BingoClient _client;
        private readonly TileLauncher _launcher;
        private readonly TilePreview _preview;
        private readonly GameplaySetupViewController _gameplaySetup;
        private readonly CoverCache _covers = new CoverCache();
        private readonly MapDownloader _downloader = new MapDownloader();
        private readonly BingoTab _tab;
        private MenuButton _button;
        private BingoFlowCoordinator _flow;

        public MenuIntegration(BingoClient client, TileLauncher launcher, TilePreview preview, GameplaySetupViewController gameplaySetup, PluginConfig config)
        {
            _tab = new BingoTab(config);
            _client = client;
            _launcher = launcher;
            _preview = preview;
            _gameplaySetup = gameplaySetup;
        }

        public void Initialize()
        {
            _button = new MenuButton("Bingo", "Team bingo on a grid of maps.", Open);
            MenuButtons.Instance.RegisterButton(_button);
            _tab.Add();
        }

        public void Dispose()
        {
            _tab.Remove();
            if (_flow != null) UnityEngine.Object.Destroy(_flow.gameObject);
            if (_button != null) MenuButtons.Instance?.UnregisterButton(_button);
        }

        private void Open()
        {
            if (_flow == null)
            {
                _flow = BeatSaberUI.CreateFlowCoordinator<BingoFlowCoordinator>();
                _flow.Setup(_client, _launcher, _preview, _covers, _downloader, _gameplaySetup);
            }
            BeatSaberUI.MainFlowCoordinator.YoungestChildFlowCoordinatorOrSelf().PresentFlowCoordinator(_flow);
        }
    }
}
