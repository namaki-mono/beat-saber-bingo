using BeatSaberBingo.Configuration;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using Zenject;

namespace BeatSaberBingo.Installers
{
    /// <summary>App-wide services that must outlive scene changes: the server connection (DESIGN 5.3).</summary>
    internal class AppInstaller : Installer
    {
        public override void InstallBindings()
        {
            Container.BindInstance(PluginConfig.Instance).AsSingle();
            Container.Bind<PlatformAccount>().AsSingle();
            Container.BindInterfacesAndSelfTo<BingoClient>().AsSingle();
            Container.Bind<BingoRun>().AsSingle();
        }
    }
}
