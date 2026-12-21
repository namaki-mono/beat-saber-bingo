using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Configuration;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.GameplaySetup;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// Bingo's tab under Mods in the game's settings panel, which sits left of the board. For custom menus only, so
    /// it stays out of Solo.
    /// </summary>
    internal sealed class BingoTab
    {
        private const string Name = "Bingo";
        private readonly PluginConfig _config;

        public BingoTab(PluginConfig config) { _config = config; }

        [UIValue("placements")]
        private List<object> Placements => Enum.GetValues(typeof(TileInfoPlacement)).Cast<object>().ToList();

        [UIValue("tile-info")]
        private TileInfoPlacement TileInfo { get => _config.TileInfo; set => _config.TileInfo = value; }

        [UIValue("status-window")]
        private bool StatusWindow { get => _config.StatusWindow; set => _config.StatusWindow = value; }

        [UIValue("status-window-draggable")]
        private bool StatusWindowDraggable { get => _config.StatusWindowDraggable; set => _config.StatusWindowDraggable = value; }

        [UIAction("reset-status-window")]
        private void ResetStatusWindow()
        {
            _config.StatusWindowX = PluginConfig.DefaultStatusWindowX;
            _config.StatusWindowY = PluginConfig.DefaultStatusWindowY;
            _config.StatusWindowZ = PluginConfig.DefaultStatusWindowZ;
        }

        public void Add() => GameplaySetup.Instance.AddTab(Name, "BeatSaberBingo.UI.BingoTab.bsml", this, MenuType.Custom);

        public void Remove() => GameplaySetup.Instance?.RemoveTab(Name);
    }
}
