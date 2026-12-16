using BeatSaberBingo.Configuration;
using BeatSaberBingo.Installers;
using IPA;
using IPA.Config.Stores;
using IPA.Loader;
using SiraUtil.Zenject;
using IPALogger = IPA.Logging.Logger;

namespace BeatSaberBingo
{
    [Plugin(RuntimeOptions.SingleStartInit), NoEnableDisable]
    public class Plugin
    {
        internal static IPALogger Log { get; private set; }
        internal static PluginMetadata Metadata { get; private set; }

        [Init]
        public Plugin(IPALogger logger, IPA.Config.Config config, PluginMetadata metadata, Zenjector zenjector)
        {
            Log = logger;
            Metadata = metadata;
            PluginConfig.Instance = config.Generated<PluginConfig>();

            zenjector.UseLogger(logger);
            zenjector.Install<AppInstaller>(Location.App);
            zenjector.Install<MenuInstaller>(Location.Menu);
            zenjector.Install<PlayerInstaller>(Location.StandardPlayer);

            Log.Info($"{metadata.Name} {metadata.HVersion} initialized.");
        }
    }
}
