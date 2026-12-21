using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Zenject;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// The level APIs that differ between the supported game versions (1.40, 1.44, 1.47). The mod compiles against 1.40 and
    /// looks the newer ones up by name, so one DLL runs on all of them. Nothing outside <see cref="Start140"/> may name a type
    /// that a newer version lacks: the runtime fails to load the whole method or class that does.
    /// </summary>
    internal static class GameCompat
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // ---- Map keys

        // 1.47 made the characteristic an enum, whose value names differ from the map files' names ("Degree360", not
        // "360Degree"). The game's own extension gives the file name, also for the characteristics SongCore adds.
        private static readonly MethodInfo SerializedName = FindSerializedName();

        private static MethodInfo FindSerializedName()
        {
            var type = Find(typeof(BeatmapKey), "characteristic") is FieldInfo field ? field.FieldType : null;
            return type == null ? null : Type.GetType("BeatmapCharacteristicExtensions, DataModels", false)?.GetMethod("SerializedName", new[] { type });
        }

        /// <summary>The characteristic's name as map files write it, such as "Standard" or "360Degree".</summary>
        public static string CharacteristicName(BeatmapKey key) => SerializedName != null
            ? (string)SerializedName.Invoke(null, new[] { Read(key, "characteristic") })
            : (string)Read(Read(key, "beatmapCharacteristic"), "serializedName");

        // ---- Starting a level

        // From 1.44 the game takes the back-button text and flags as a GameplayAdditionalInformation and works out the
        // level's color scheme itself.
        private static readonly Type AdditionalInfoType = Type.GetType("GameplayAdditionalInformation, DataModels", false);
        private static readonly MethodInfo Start144 = AdditionalInfoType == null ? null :
            typeof(MenuTransitionsHelper).GetMethods().FirstOrDefault(m =>
                m.Name == "StartStandardLevel"
                && m.GetParameters().Length > 10 && m.GetParameters()[10].ParameterType == AdditionalInfoType);

        /// <summary>Starts a solo level with the player's own settings and these modifiers.</summary>
        /// <param name="finished">Gets the level's setup data, for <see cref="ReadResult"/>, and its results.</param>
        public static void StartLevel(MenuTransitionsHelper transitions, BeatmapKey key, BeatmapLevel level, GameplayModifiers modifiers,
            PlayerData player, EnvironmentsListModel environments, string backButtonText, Action<object, LevelCompletionResults> finished)
        {
            if (Start144 == null)
            {
                Start140.Start(transitions, key, level, modifiers, player, environments, backButtonText, finished);
                return;
            }

            // (game mode, in key, level, environment, color scheme, lightshow colors, modifiers, player settings, practice,
            // environments, additional info, before, after, finished, restarted, and optional ones)
            var parameters = Start144.GetParameters();
            var mode = parameters[0].ParameterType;   // a string, or an enum from 1.47
            var infoConstructor = AdditionalInfoType.GetConstructors()[0];
            var info = infoConstructor.Invoke(WithDefaults(infoConstructor, backButtonText, false, false));
            var colors = player.colorSchemesSettings;
            Start144.Invoke(transitions, WithDefaults(Start144,
                mode.IsEnum ? Enum.Parse(mode, "Solo") : "Solo", key, level, player.overrideEnvironmentSettings,
                colors.GetOverrideColorScheme(), colors.ShouldOverrideLightshowColors(),
                modifiers, player.playerSpecificSettings, null, environments, info,
                null, null,
                // The setup data's type was renamed in 1.47, so the callback is made for whichever type the game asks for
                Delegate.CreateDelegate(parameters[13].ParameterType, finished.Target, finished.Method), null));
        }

        /// <summary>The arguments, with the rest of the parameters left at their defaults.</summary>
        private static object[] WithDefaults(MethodBase method, params object[] args) =>
            args.Concat(Enumerable.Repeat(Type.Missing, method.GetParameters().Length - args.Length)).ToArray();

        /// <summary>1.40's direct call, in its own class so newer versions never load it.</summary>
        private static class Start140
        {
            public static void Start(MenuTransitionsHelper transitions, BeatmapKey key, BeatmapLevel level, GameplayModifiers modifiers,
                PlayerData player, EnvironmentsListModel environments, string backButtonText, Action<object, LevelCompletionResults> finished)
            {
                var colors = player.colorSchemesSettings;
                transitions.StartStandardLevel(
                    "Solo", in key, level,
                    player.overrideEnvironmentSettings,
                    colors.GetOverrideColorScheme(), colors.ShouldOverrideLightshowColors(),
                    level.GetColorScheme(key.beatmapCharacteristic, key.difficulty),
                    modifiers, player.playerSpecificSettings, practiceSettings: null, environments,
                    backButtonText, useTestNoteCutSoundEffects: false, startPaused: false,
                    beforeSceneSwitchToGameplayCallback: null, afterSceneSwitchToGameplayCallback: null,
                    levelFinishedCallback: finished,
                    levelRestartedCallback: null);
            }
        }

        // ---- Finished levels

        /// <summary>The parts of a finished level that are read differently between versions.</summary>
        internal struct LevelResult
        {
            /// <summary>"Cleared", "Failed" or "Incomplete".</summary>
            public string EndState;
            /// <summary>The score before modifiers.</summary>
            public int Score;
            public bool Practice;
        }

        /// <summary>Reads a finished level. Throws if this game version keeps these somewhere else.</summary>
        public static LevelResult ReadResult(object setup, LevelCompletionResults results) => new LevelResult
        {
            EndState = Read(results, "levelEndStateType").ToString(),
            Score = (int)(Find(typeof(LevelCompletionResults), "multipliedScore") != null
                ? Read(results, "multipliedScore")
                : Read(Read(results, "score"), "multiplied")),   // 1.47
            Practice = Read(setup, "practiceSettings") != null,
        };

        // ---- Loudness

        /// <summary>What the game uses for a level it has no loudness for, which is every custom one.</summary>
        private const float DefaultLoudnessCorrection = -5f;

        // Moved to another assembly in 1.47. The old home first: asking for a missing assembly makes BSIPA log an error.
        private static readonly Type LoudnessType = Type.GetType("PerceivedLoudnessPerLevelModel, DataModels", false)
            ?? Type.GetType("PerceivedLoudnessPerLevelModel, BeatSaber.Audio.Common", false);
        private static bool _loudnessReported;

        /// <summary>The volume correction the game's song list plays this level with, in decibels.</summary>
        public static float LoudnessCorrection(DiContainer container, string levelId)
        {
            try
            {
                var model = (LoudnessType == null ? null : container.TryResolve(LoudnessType)) ?? throw new InvalidOperationException("no loudness model");
                return (float)LoudnessType.GetMethod("GetLoudnessCorrectionByLevelId").Invoke(model, new object[] { levelId });
            }
            catch (Exception e)
            {
                if (!_loudnessReported) Plugin.Log.Warn($"Can't read song loudness on game {Application.version}, so previews play at the default volume: {e.Message}");
                _loudnessReported = true;
                return DefaultLoudnessCorrection;
            }
        }

        // ---- Lookups

        private static MemberInfo Find(Type type, string name)
        {
            // Base types one by one: private members aren't inherited in reflection
            for (var t = type; t != null; t = t.BaseType)
            {
                var member = (MemberInfo)t.GetProperty(name, Instance | BindingFlags.DeclaredOnly) ?? t.GetField(name, Instance | BindingFlags.DeclaredOnly);
                if (member != null) return member;
            }
            return null;
        }

        private static object Read(object target, string name)
        {
            switch (Find(target.GetType(), name))
            {
                case PropertyInfo property: return property.GetValue(target);
                case FieldInfo field: return field.GetValue(target);
                default: throw new MissingMemberException(target.GetType().Name, name);
            }
        }
    }
}
