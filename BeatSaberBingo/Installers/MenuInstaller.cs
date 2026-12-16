using BeatSaberBingo.Gameplay;
using BeatSaberBingo.UI;
using Zenject;

namespace BeatSaberBingo.Installers
{
    /// <summary>Menu-scene services. The config and the connection come from <see cref="AppInstaller"/>.</summary>
    internal class MenuInstaller : Installer
    {
        public override void InstallBindings()
        {
            // Starts tile levels; the menu scene stays loaded during songs, so it is still here when they end
            Container.Bind<TileLauncher>().AsSingle();
            // Logs the game's own modifier conflicts and multipliers once, to compare with Core's (DESIGN 3.4)
            Container.BindInterfacesTo<GameModifierCheck>().AsSingle();
            // Plays a tile's song while its pop-up is open
            Container.BindInterfacesAndSelfTo<TilePreview>().AsSingle();

            // Menu UI: the "Bingo" mod button and its screens
            Container.BindInterfacesTo<MenuIntegration>().AsSingle();
        }
    }
}
