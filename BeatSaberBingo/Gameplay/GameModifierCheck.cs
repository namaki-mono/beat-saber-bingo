using System;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using Zenject;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// Logs, once per game start, what the game itself says about our modifiers: each one's score multiplier and which
    /// modifiers it rules out. Core hard-codes the conflicts (<see cref="Modifiers.Conflict"/>), since the server can't
    /// read the game's assets; a warning here means a game update changed them (DESIGN 3.4). The model isn't bound in
    /// the menu's container (seen in game), so it is found among the loaded assets; if it isn't loaded yet at menu
    /// start, the first tile start tries again.
    /// </summary>
    internal sealed class GameModifierCheck : IInitializable
    {
        private static bool _done;
        private readonly DiContainer _container;

        public GameModifierCheck(DiContainer container)
        {
            _container = container;
        }

        public void Initialize() => TryRun(_container.TryResolve<GameplayModifiersModelSO>());

        /// <summary>Runs the check once, with the given model or the one among the loaded assets.</summary>
        public static void TryRun(GameplayModifiersModelSO model = null)
        {
            if (_done) return;
            try
            {
                if (model == null) model = UnityEngine.Resources.FindObjectsOfTypeAll<GameplayModifiersModelSO>().FirstOrDefault();
                if (model == null)
                {
                    Plugin.Log.Debug("Modifier check: the game's modifier model isn't loaded yet.");
                    return;
                }
                _done = true;
                foreach (var modifier in Modifiers.Pool)
                {
                    var param = model.CreateModifierParamsList(TileLauncher.ModifiersFor(new[] { modifier })).FirstOrDefault();
                    if (param == null) { Plugin.Log.Warn($"Modifier check: the game has no entry for {modifier}."); continue; }

                    var excluded = (param.mutuallyExclusives ?? new GameplayModifierParamsSO[0])
                        .Select(p => p.modifierNameLocalizationKey).ToList();
                    Plugin.Log.Info($"Modifier check: {modifier} ({param.modifierNameLocalizationKey}) multiplier {param.multiplier:+0.###;-0.###;0}, rules out [{string.Join(", ", excluded)}]");

                    // Each of our modifiers the game rules out should be one Core rules out too, and the other way round
                    foreach (var other in Modifiers.Pool.Where(o => o != modifier))
                    {
                        var otherParam = model.CreateModifierParamsList(TileLauncher.ModifiersFor(new[] { other })).FirstOrDefault();
                        if (otherParam == null) continue;
                        bool gameSays = param.mutuallyExclusives != null && param.mutuallyExclusives.Contains(otherParam);
                        if (gameSays != Modifiers.Conflict(modifier, other))
                            Plugin.Log.Warn($"Modifier check: the game {(gameSays ? "rules out" : "allows")} {modifier} with {other}, but Core {(gameSays ? "allows" : "rules out")} it.");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Modifier check failed: {e.Message}");
            }
        }
    }
}
