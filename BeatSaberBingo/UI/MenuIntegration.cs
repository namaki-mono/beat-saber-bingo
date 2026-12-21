using System;
using BeatSaberBingo.Configuration;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.MenuButtons;
using HMUI;
using Zenject;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The main menu's "Bingo" mod button and the status window, which open the Bingo screens.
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
        private readonly PluginConfig _config;
        private readonly MainFlowCoordinator _mainFlow;
        private StatusWindow _window;
        private MenuButton _button;
        private BingoFlowCoordinator _flow;

        public MenuIntegration(BingoClient client, TileLauncher launcher, TilePreview preview, GameplaySetupViewController gameplaySetup, PluginConfig config, MainFlowCoordinator mainFlow)
        {
            _config = config;
            _mainFlow = mainFlow;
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
            _window = StatusWindow.Create(_client, _config, _mainFlow, Open);
        }

        public void Dispose()
        {
            _tab.Remove();
            if (_window != null) UnityEngine.Object.Destroy(_window.gameObject);
            if (_flow != null) UnityEngine.Object.Destroy(_flow.gameObject);
            if (_button != null) MenuButtons.Instance?.UnregisterButton(_button);
        }

        private void Open()
        {
            // The status window can be pressed while other screens slide; presenting then would break the game's flow
            var current = _mainFlow.YoungestChildFlowCoordinatorOrSelf();
            if (current is BingoFlowCoordinator || current.isInTransition || IsSliding(current.topViewController)) return;

            if (_flow == null)
            {
                _flow = BeatSaberUI.CreateFlowCoordinator<BingoFlowCoordinator>();
                _flow.Setup(_client, _launcher, _preview, _covers, _downloader, _gameplaySetup);
            }
            current.PresentFlowCoordinator(_flow);
        }

        private static bool IsSliding(ViewController view) =>
            view != null && (view.isInTransition || (view is ContainerViewController container && container.IsChildInTransition()));
    }
}
