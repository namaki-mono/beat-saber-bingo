using BeatSaberBingo.Configuration;
using BeatSaberBingo.Gameplay;
using Zenject;

namespace BeatSaberBingo.Installers
{
    /// <summary>In a Solo-type song: the tile info, only when the song is a bingo run.</summary>
    internal class PlayerInstaller : Installer
    {
        private readonly BingoRun _run;
        private readonly PluginConfig _config;
        private readonly GameplayCoreSceneSetupData _setup;

        public PlayerInstaller(BingoRun run, PluginConfig config, GameplayCoreSceneSetupData setup)
        {
            _run = run;
            _config = config;
            _setup = setup;
        }

        public override void InstallBindings()
        {
            if (!_run.Active || _config.TileInfo == TileInfoPlacement.Off || _setup.playerSpecificSettings.noTextsAndHuds) return;
            Container.Bind<TileHud>().FromNewComponentOnNewGameObject().WithGameObjectName("BingoTileHud").AsSingle().NonLazy();
        }
    }
}
