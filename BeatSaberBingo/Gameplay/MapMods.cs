using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using IPA.Loader;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>Which mods a tile's map needs (from the server, DESIGN 3.1), and whether this game has them.</summary>
    internal static class MapMods
    {
        private static readonly Dictionary<MapMod, bool> Installed = new Dictionary<MapMod, bool>();

        /// <summary>The BSIPA plugin id of each mod.</summary>
        private static string PluginId(MapMod mod)
        {
            switch (mod)
            {
                case MapMod.NoodleExtensions: return "NoodleExtensions";
                case MapMod.MappingExtensions: return "MappingExtensions";
                default: return "Vivify";
            }
        }

        public static string ShortName(MapMod mod)
        {
            switch (mod)
            {
                case MapMod.NoodleExtensions: return "Noodle";
                case MapMod.MappingExtensions: return "Mapping Ext.";
                default: return "Vivify";
            }
        }

        /// <summary>Mods don't load or unload while the game runs, so each answer is kept.</summary>
        public static bool IsInstalled(MapMod mod)
        {
            if (!Installed.TryGetValue(mod, out bool installed))
            {
                installed = PluginManager.GetPluginFromId(PluginId(mod)) != null;
                Installed[mod] = installed;
            }
            return installed;
        }

        public static bool AnyMissing(IEnumerable<MapMod> mods) => mods != null && mods.Any(m => !IsInstalled(m));
    }
}
