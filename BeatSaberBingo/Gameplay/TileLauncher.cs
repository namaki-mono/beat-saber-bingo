using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BGLib.Polyglot;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>What became of a bingo run once the player is back in the menu.</summary>
    internal sealed class RunOutcome
    {
        public int Tile;
        /// <summary>The final modified score, when the run counts.</summary>
        public int Score;
        public bool Counts;
        /// <summary>Why the run doesn't count, for the player; null when it does.</summary>
        public string Reason;
    }

    /// <summary>
    /// Starts a tile's level and reports how it went. The level always starts with exactly the tile's
    /// modifier: the player's own modifier picks are ignored, while their personal settings (height, colors,
    /// environment, left-handed, …) stay. A run counts only if it was cleared, outside practice, and finished with
    /// exactly the modifiers it started with.
    /// </summary>
    internal sealed class TileLauncher
    {
        private readonly MenuTransitionsHelper _transitions;
        private readonly PlayerDataModel _playerData;
        private readonly EnvironmentsListModel _environments;
        private readonly BingoRun _run;

        public TileLauncher(MenuTransitionsHelper transitions, PlayerDataModel playerData, EnvironmentsListModel environments, BingoRun run)
        {
            _transitions = transitions;
            _playerData = playerData;
            _environments = environments;
            _run = run;
        }

        /// <summary>The installed level for a tile, or null.</summary>
        public static BeatmapLevel FindLevel(TileDto tile) =>
            tile?.MapHash == null ? null : SongCore.Loader.GetLevelByHash(tile.MapHash.ToUpperInvariant());

        /// <summary>The tile's characteristic and difficulty in this level, if the map has them.</summary>
        public static bool TryGetKey(BeatmapLevel level, TileDto tile, out BeatmapKey key)
        {
            var wanted = (BeatmapDifficulty)(int)tile.Difficulty;   // same order as the game's enum
            key = level.GetBeatmapKeys().FirstOrDefault(k =>
                k.difficulty == wanted && string.Equals(GameCompat.CharacteristicName(k), tile.Characteristic, StringComparison.OrdinalIgnoreCase));
            return key.IsValid();
        }

        /// <summary>Forgets a run whose launch was dropped, so a later song isn't taken for it.</summary>
        public void Reset() => _run.End();

        /// <summary>
        /// Starts the level. <paramref name="finished"/> runs back in the menu, unless the player quit to the menu
        /// from the pause screen, which also reports (as not counting).
        /// </summary>
        public bool Launch(int tileIndex, RoomSnapshot room, bool noFail, Action<RunOutcome> finished, out string problem)
        {
            var tile = room.Board.Tiles[tileIndex];
            var level = FindLevel(tile);
            if (level == null) { problem = "This map isn't installed."; return false; }
            if (!TryGetKey(level, tile, out var key)) { problem = "This map doesn't have the tile's difficulty."; return false; }

            GameModifierCheck.TryRun();   // once, if menu start was too early
            var modifiers = ModifiersFor(tile.Modifiers);
            if (noFail) modifiers = modifiers.CopyWith(noFailOn0Energy: true);

            Plugin.Log.Info($"Starting tile {tileIndex}: {level.songName} {key.difficulty} ({(tile.Modifiers == null || tile.Modifiers.Count == 0 ? "no modifiers" : string.Join(", ", tile.Modifiers))}{(noFail ? ", No Fail" : "")}).");
            _run.Begin(tileIndex, room);
            Action<object, LevelCompletionResults> onFinished = (setup, results) =>
            {
                _run.End();
                finished(Judge(tileIndex, modifiers, setup, results));
            };
            try
            {
                GameCompat.StartLevel(_transitions, key, level, modifiers, _playerData.playerData, _environments,
                    Localization.Get("BUTTON_MENU"), onFinished);
            }
            catch (Exception e)
            {
                Plugin.Log.Error($"Couldn't start the level: {e}");
                _run.End();
                problem = "Couldn't start the level.";
                return false;
            }
            problem = null;
            return true;
        }

        private static RunOutcome Judge(int tile, GameplayModifiers started, object setup, LevelCompletionResults results)
        {
            GameCompat.LevelResult result;
            try
            {
                result = GameCompat.ReadResult(setup, results);
            }
            catch (Exception e)
            {
                Plugin.Log.Error($"Couldn't read the result of tile {tile} on this game version: {e}");
                return new RunOutcome { Tile = tile, Reason = "Couldn't read the result, so the run doesn't count." };
            }

            // The score before modifiers: everyone on a tile plays the same ones, and over the map's maximum it gives
            // the game's own accuracy (RelativeScoreAndImmediateRankCounter.relativeScore). modifiedScore is this times
            // the modifiers' multiplier.
            var outcome = new RunOutcome { Tile = tile, Score = result.Score };
            if (result.EndState != "Cleared")
                outcome.Reason = result.EndState == "Failed"
                    ? "Failed runs don't claim tiles." : "The run didn't finish.";
            // With No Fail the level goes on at zero energy and still ends Cleared; the energy stays at zero from then on
            // (GameEnergyCounter stops changing it once it reached 0), so zero energy at the end means a failed run.
            else if (started.noFailOn0Energy && results.energy <= 1e-5f)
                outcome.Reason = "You failed with No Fail on, so the run doesn't count.";
            else if (result.Practice)
                outcome.Reason = "Practice runs don't count.";
            else if (!SameModifiers(started, results.gameplayModifiers))
                outcome.Reason = "The modifiers changed during the run, so it doesn't count.";
            else
                outcome.Counts = true;

            Plugin.Log.Info($"Tile {tile} run: {result.EndState}, score {result.Score}, {(outcome.Counts ? "counts" : outcome.Reason)}");
            return outcome;
        }

        /// <summary>All modifiers off, except the tile's ones. The server never combines two that conflict.</summary>
        public static GameplayModifiers ModifiersFor(IReadOnlyList<GameModifier> tileModifiers)
        {
            var modifiers = new GameplayModifiers();
            if (tileModifiers == null) return modifiers;
            foreach (var modifier in tileModifiers)
            {
                switch (modifier)
                {
                    case GameModifier.FasterSong: modifiers = modifiers.CopyWith(songSpeed: GameplayModifiers.SongSpeed.Faster); break;
                    case GameModifier.SuperFastSong: modifiers = modifiers.CopyWith(songSpeed: GameplayModifiers.SongSpeed.SuperFast); break;
                    case GameModifier.SlowerSong: modifiers = modifiers.CopyWith(songSpeed: GameplayModifiers.SongSpeed.Slower); break;
                    case GameModifier.GhostNotes: modifiers = modifiers.CopyWith(ghostNotes: true); break;
                    case GameModifier.DisappearingArrows: modifiers = modifiers.CopyWith(disappearingArrows: true); break;
                    case GameModifier.SmallNotes: modifiers = modifiers.CopyWith(smallCubes: true); break;
                    case GameModifier.ProMode: modifiers = modifiers.CopyWith(proMode: true); break;
                }
            }
            return modifiers;
        }

        /// <summary>The game has no value equality for modifiers, so compare every field.</summary>
        private static bool SameModifiers(GameplayModifiers a, GameplayModifiers b) =>
            b != null &&
            a.energyType == b.energyType && a.noFailOn0Energy == b.noFailOn0Energy && a.instaFail == b.instaFail &&
            a.failOnSaberClash == b.failOnSaberClash && a.enabledObstacleType == b.enabledObstacleType &&
            a.noBombs == b.noBombs && a.fastNotes == b.fastNotes && a.strictAngles == b.strictAngles &&
            a.disappearingArrows == b.disappearingArrows && a.songSpeed == b.songSpeed && a.noArrows == b.noArrows &&
            a.ghostNotes == b.ghostNotes && a.proMode == b.proMode && a.zenMode == b.zenMode && a.smallCubes == b.smallCubes;
    }
}
