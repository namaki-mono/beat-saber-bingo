using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components.Settings;
using BeatSaberMarkupLanguage.ViewControllers;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The room's settings, in three tabs: Room (teams, board, time limit, joining), Maps (source, filters, playlist)
    /// and Modifiers.
    /// Everyone sees them; only the host can change them, in the lobby. A change shows at once and is sent after a pause in
    /// clicking; once the server answers, the controls show its snapshot again, so a refused change snaps back.
    /// </summary>
    [ViewDefinition("BeatSaberBingo.UI.RoomSettingsView.bsml")]
    internal class RoomSettingsViewController : BSMLAutomaticViewController
    {
        private static readonly List<object> TimeLimits = new List<object> { 0, 10, 15, 20, 30, 45, 60, 90, 120, 180 };
        private static readonly List<object> HotJoins = Enum.GetValues(typeof(HotJoin)).Cast<object>().ToList();
        private static readonly List<object> Ratings = new List<object> { 0.0, 0.5, 0.6, 0.7, 0.8, 0.9 };
        private static readonly List<object> Leaderboards = Enum.GetValues(typeof(LeaderboardFilter)).Cast<object>().ToList();
        private static readonly List<object> YesNo = new List<object> { false, true };
        // 0 is "Any": no minimum first, no maximum last
        private static readonly List<object> MinLengths = new List<object> { 0, 60, 90, 120, 180, 240, 300, 360, 480, 600, 900, 1200 };
        private static readonly List<object> MaxLengths = new List<object> { 60, 90, 120, 180, 240, 300, 360, 480, 600, 900, 1200, 0 };
        private static readonly List<object> Difficulties = Enum.GetValues(typeof(MapDifficulty)).Cast<object>().ToList();
        private static readonly List<object> MinNpsValues = new List<object> { 0.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0, 12.0, 15.0 };
        private static readonly List<object> MaxNpsValues = new List<object> { 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0, 12.0, 15.0, 20.0, 0.0 };

        private BingoClient _client;
        private List<object> _playlists = new List<object>();
        /// <summary>The room the first playlist was sent for automatically, so it happens once.</summary>
        private string _autoPickedFor;

#pragma warning disable CS0649 // assigned by BSML
        [UIComponent("playlist")] private DropDownListSetting _playlistDropdown;
        [UIComponent("source")] private ListSetting _sourceSetting;
#pragma warning restore CS0649

        public void Setup(BingoClient client) => _client = client;

        private SettingsDto Current => _client?.Settings ?? SettingsDto.From(RoomSettings.Default);
        private FiltersDto Filters => Current.Filters ?? FiltersDto.From(MapFilters.Default);

        // ---- State for bindings ----

        [UIValue("can-edit")] private bool CanEdit => _client != null && _client.IsHost && _client.Room?.Phase == RoomPhase.Lobby && !_client.Room.Preparing;
        [UIValue("is-beatsaver")] private bool IsBeatSaver => Current.Source == MapSource.BeatSaver;
        [UIValue("is-playlist")] private bool IsPlaylist => Current.Source == MapSource.Playlist;
        /// <summary>Only the host picks from their own playlists; everyone else sees the pool's name.</summary>
        [UIValue("show-playlist-picker")] private bool ShowPlaylistPicker => IsPlaylist && _client != null && _client.IsHost;

        [UIValue("note")]
        private string Note => _client?.Room == null ? "" : !_client.IsHost ? "Only the host can change these." :
            _client.Room.Phase != RoomPhase.Lobby ? "Settings are locked during a game." : "";

        [UIValue("pool-text")]
        private string PoolText
        {
            get
            {
                var room = _client?.Room;
                if (room?.MapPoolName == null) return _client != null && _client.IsHost ? "Pick one of your playlists." : "The host hasn't picked a playlist yet.";
                return $"{room.MapPoolName}: {room.MapPoolSize} {(room.MapPoolSize == 1 ? "map" : "maps")}";
            }
        }

        // ---- Room tab ----

        [UIValue("team-count")]
        private int TeamCount
        {
            get => Current.TeamCount;
            set => Change(s => s.TeamCount = value, value == Current.TeamCount);
        }

        [UIValue("grid-size")]
        private int GridSize
        {
            get => Current.GridSize;
            set => Change(s => s.GridSize = value, value == Current.GridSize);
        }

        [UIValue("time-limits")] private List<object> TimeLimitOptions => TimeLimits;

        [UIValue("time-limit")]
        private object TimeLimit
        {
            get => Nearest(TimeLimits, Current.TimeLimitMinutes ?? 0);
            set
            {
                int minutes = Convert.ToInt32(value);
                int? limit = minutes == 0 ? (int?)null : minutes;
                Change(s => s.TimeLimitMinutes = limit, limit == Current.TimeLimitMinutes);
            }
        }

        [UIValue("grace-minutes")]
        private int GraceMinutes
        {
            get => CurrentGraceMinutes;
            set => Change(s => s.GraceMinutes = value, value == CurrentGraceMinutes);
        }

        private int CurrentGraceMinutes => Current.GraceMinutes ?? (int)RoomSettings.DefaultGracePeriod.TotalMinutes;

        [UIValue("hot-joins")] private List<object> HotJoinOptions => HotJoins;

        [UIValue("hot-join")]
        private object HotJoinChoice
        {
            get => Current.HotJoin;
            set => Change(s => s.HotJoin = (HotJoin)value, (HotJoin)value == Current.HotJoin);
        }

        // ---- Maps tab ----

        /// <summary>
        /// Playlist only with BeatSaberPlaylistsLib installed, or while the room already uses one (another host picked
        /// it), so the control never holds a value outside its list.
        /// </summary>
        [UIValue("sources")]
        private List<object> SourceOptions => LocalPlaylists.Available || Current.Source == MapSource.Playlist
            ? new List<object> { MapSource.BeatSaver, MapSource.Playlist }
            : new List<object> { MapSource.BeatSaver };

        [UIValue("yes-no")] private List<object> YesNoOptions => YesNo;

        [UIValue("mod-maps")]
        private object ModMaps
        {
            get => Filters.ModMaps;
            set => ChangeFilters(f => f.ModMaps = (bool)value, (bool)value == Filters.ModMaps);
        }

        [UIValue("curated")]
        private object Curated
        {
            get => Filters.Curated;
            set => ChangeFilters(f => f.Curated = (bool)value, (bool)value == Filters.Curated);
        }

        [UIValue("source")]
        private object Source
        {
            get => Current.Source;
            set => Change(s => s.Source = (MapSource)value, (MapSource)value == Current.Source);
        }

        [UIValue("ratings")] private List<object> RatingOptions => Ratings;

        [UIValue("min-rating")]
        private object MinRating
        {
            get => Nearest(Ratings, Filters.MinRating);
            set => ChangeFilters(f => f.MinRating = Convert.ToDouble(value), Math.Abs(Convert.ToDouble(value) - Filters.MinRating) < 0.001);
        }

        [UIValue("leaderboards")] private List<object> LeaderboardOptions => Leaderboards;

        [UIValue("leaderboard")]
        private object Leaderboard
        {
            get => Filters.Leaderboard;
            set => ChangeFilters(f => f.Leaderboard = (LeaderboardFilter)value, (LeaderboardFilter)value == Filters.Leaderboard);
        }

        [UIValue("min-lengths")] private List<object> MinLengthOptions => MinLengths;
        [UIValue("max-lengths")] private List<object> MaxLengthOptions => MaxLengths;

        [UIValue("min-length")]
        private object MinLength
        {
            get => Nearest(MinLengths, Filters.MinLengthSeconds);
            set
            {
                int seconds = Convert.ToInt32(value);
                // Keep the range valid: pushing the shortest past the longest drags the longest along (unless it is Any)
                ChangeFilters(f => { f.MinLengthSeconds = seconds; if (f.MaxLengthSeconds > 0) f.MaxLengthSeconds = Math.Max(f.MaxLengthSeconds, seconds); }, seconds == Filters.MinLengthSeconds);
            }
        }

        [UIValue("max-length")]
        private object MaxLength
        {
            get => Nearest(MaxLengths, Filters.MaxLengthSeconds);
            set
            {
                int seconds = Convert.ToInt32(value);
                ChangeFilters(f => { f.MaxLengthSeconds = seconds; if (seconds > 0) f.MinLengthSeconds = Math.Min(f.MinLengthSeconds, seconds); }, seconds == Filters.MaxLengthSeconds);
            }
        }

        [UIValue("difficulties")] private List<object> DifficultyOptions => Difficulties;

        [UIValue("min-difficulty")]
        private object MinDifficulty
        {
            get => Filters.MinDifficulty;
            set
            {
                var d = (MapDifficulty)value;
                ChangeFilters(f => { f.MinDifficulty = d; if (f.MaxDifficulty < d) f.MaxDifficulty = d; }, d == Filters.MinDifficulty);
            }
        }

        [UIValue("max-difficulty")]
        private object MaxDifficulty
        {
            get => Filters.MaxDifficulty;
            set
            {
                var d = (MapDifficulty)value;
                ChangeFilters(f => { f.MaxDifficulty = d; if (f.MinDifficulty > d) f.MinDifficulty = d; }, d == Filters.MaxDifficulty);
            }
        }

        [UIValue("min-nps-values")] private List<object> MinNpsOptions => MinNpsValues;
        [UIValue("max-nps-values")] private List<object> MaxNpsOptions => MaxNpsValues;

        [UIValue("min-nps")]
        private object MinNps
        {
            get => Nearest(MinNpsValues, Filters.MinNps);
            set
            {
                double nps = Convert.ToDouble(value);
                ChangeFilters(f => { f.MinNps = nps; if (f.MaxNps > 0) f.MaxNps = Math.Max(f.MaxNps, nps); }, Math.Abs(nps - Filters.MinNps) < 0.001);
            }
        }

        [UIValue("max-nps")]
        private object MaxNps
        {
            get => Nearest(MaxNpsValues, Filters.MaxNps);
            set
            {
                double nps = Convert.ToDouble(value);
                ChangeFilters(f => { f.MaxNps = nps; if (nps > 0) f.MinNps = Math.Min(f.MinNps, nps); }, Math.Abs(nps - Filters.MaxNps) < 0.001);
            }
        }

        // ---- Modifiers tab ----

        private static readonly List<object> Chances = new List<object> { 0.0, 0.1, 0.25, 0.5, 1.0 };

        [UIValue("chances")] private List<object> ChanceOptions => Chances;

        [UIValue("modifier-chance")]
        private object ModifierChance
        {
            get => Nearest(Chances, Current.ModifierChance ?? RoomSettings.DefaultModifierChance);
            set
            {
                double chance = Convert.ToDouble(value);
                Change(s => s.ModifierChance = chance, Math.Abs(chance - (Current.ModifierChance ?? RoomSettings.DefaultModifierChance)) < 0.001);
            }
        }

        [UIValue("max-modifiers")]
        private int MaxModifiers
        {
            get => Current.MaxModifiers ?? 1;
            set => Change(s => s.MaxModifiers = value, value == (Current.MaxModifiers ?? 1));
        }

        [UIValue("is-public")]
        private bool IsPublic
        {
            get => Current.Public;
            set => Change(s => s.Public = value, value == Current.Public);
        }

        [UIValue("fog-of-war")]
        private bool FogOfWar
        {
            get => Current.FogOfWar ?? true;
            set => Change(s => s.FogOfWar = value, value == (Current.FogOfWar ?? true));
        }

        private IReadOnlyList<GameModifier> Allowed => (IReadOnlyList<GameModifier>)Current.Modifiers ?? Modifiers.Pool;

        private bool Allows(GameModifier modifier) => Allowed.Contains(modifier);

        /// <summary>Switches one modifier on or off, keeping the pool's order.</summary>
        private void Allow(GameModifier modifier, bool on)
        {
            if (on == Allows(modifier)) return;
            var next = Modifiers.Pool.Where(m => m == modifier ? on : Allows(m)).ToList();
            Change(s => s.Modifiers = next, unchanged: false);
        }

        [UIValue("mod-faster")] private bool ModFaster { get => Allows(GameModifier.FasterSong); set => Allow(GameModifier.FasterSong, value); }
        [UIValue("mod-superfast")] private bool ModSuperFast { get => Allows(GameModifier.SuperFastSong); set => Allow(GameModifier.SuperFastSong, value); }
        [UIValue("mod-slower")] private bool ModSlower { get => Allows(GameModifier.SlowerSong); set => Allow(GameModifier.SlowerSong, value); }
        [UIValue("mod-ghost")] private bool ModGhost { get => Allows(GameModifier.GhostNotes); set => Allow(GameModifier.GhostNotes, value); }
        [UIValue("mod-arrows")] private bool ModArrows { get => Allows(GameModifier.DisappearingArrows); set => Allow(GameModifier.DisappearingArrows, value); }
        [UIValue("mod-small")] private bool ModSmall { get => Allows(GameModifier.SmallNotes); set => Allow(GameModifier.SmallNotes, value); }
        [UIValue("mod-pro")] private bool ModPro { get => Allows(GameModifier.ProMode); set => Allow(GameModifier.ProMode, value); }

        [UIAction("chance-format")]
        private string ChanceFormat(object value) { double c = Convert.ToDouble(value); return c <= 0 ? "None" : c >= 1 ? "All" : $"{c * 100:0}%"; }

        [UIValue("playlists")] private List<object> PlaylistOptions => _playlists;

        [UIValue("playlist")]
        private object Playlist
        {
            // The pool the room has, if it's one of ours; else nothing picked yet
            get => _playlists.Cast<PlaylistChoice>().FirstOrDefault(p => p.Title == _client?.Room?.MapPoolName) ?? _playlists.FirstOrDefault();
            set
            {
                if (!(value is PlaylistChoice choice) || !CanEdit) return;
                _client.SetMapPool(choice.Pool);
                _client.RememberPlaylist(choice.Title);
            }
        }

        // ---- Formatters ----

        [UIAction("grid-format")] private string GridFormat(object value) { int n = Convert.ToInt32(value); return $"{n} x {n}"; }
        [UIAction("time-format")] private string TimeFormat(object value) { int m = Convert.ToInt32(value); return m == 0 ? "Off" : $"{m} min"; }
        [UIAction("source-format")] private string SourceFormat(object value) => (MapSource)value == MapSource.Playlist ? "Playlist" : "BeatSaver";
        [UIAction("hot-join-format")] private string HotJoinFormat(object value) => value.ToString();
        [UIAction("rating-format")] private string RatingFormat(object value) { double r = Convert.ToDouble(value); return r <= 0 ? "Any" : $"{r * 100:0}%+"; }
        [UIAction("leaderboard-format")] private string LeaderboardFormat(object value) => (LeaderboardFilter)value == LeaderboardFilter.Any ? "Any map" : value.ToString();
        [UIAction("length-format")] private string LengthFormat(object value) { int s = Convert.ToInt32(value); return s == 0 ? "Any" : s % 60 == 0 ? $"{s / 60} min" : $"{s / 60}:{s % 60:D2}"; }
        [UIAction("difficulty-format")] private string DifficultyFormat(object value) => TileDetailPanel.DifficultyName((MapDifficulty)value);
        [UIAction("nps-format")] private string NpsFormat(object value) { double n = Convert.ToDouble(value); return n <= 0 ? "Any" : $"{n:0}"; }
        [UIAction("yes-no-format")] private string YesNoFormat(object value) => (bool)value ? "Yes" : "No";
        [UIAction("curated-format")] private string CuratedFormat(object value) => (bool)value ? "Curated" : "Any map";
        [UIAction("playlist-format")] private string PlaylistFormat(object value) => value is PlaylistChoice c ? $"{c.Title} ({c.Usable})" : "";

        // ---- Sending changes ----

        /// <summary>
        /// Sends the settings with one change: it shows at once and goes to the server after a pause in clicking.
        /// Skipped when nothing changed, so redrawing from a snapshot never echoes back.
        /// </summary>
        private void Change(Action<SettingsDto> edit, bool unchanged)
        {
            if (unchanged || !CanEdit) return;
            var next = Current.Copy();
            if (next.Filters == null) next.Filters = FiltersDto.From(MapFilters.Default);
            edit(next);
            _client.ChangeSettings(next);
        }

        private void ChangeFilters(Action<FiltersDto> edit, bool unchanged) => Change(s => edit(s.Filters), unchanged);

        private static object Nearest(List<object> options, double value) =>
            options.OrderBy(o => Math.Abs(Convert.ToDouble(o) - value)).First();

        /// <summary>Re-reads the player's playlists (they may have made one since), for the host's picker.</summary>
        public void ReloadPlaylists()
        {
            _playlists = LocalPlaylists.All().Cast<object>().ToList();
            if (_playlistDropdown == null) return;
            _playlistDropdown.Values = _playlists;
            _playlistDropdown.UpdateChoices();
            _playlistDropdown.ReceiveValue();
        }

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
            ReloadPlaylists();
            Refresh();
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
            _client?.FlushSettings();   // a change still waiting for its pause is not lost
        }

        /// <summary>Shows the latest snapshot's values.</summary>
        public void Refresh()
        {
            // Switching to Playlist shows a playlist as picked (the one picked last time, else the first); send it, or
            // the host could never pick that one
            var room = _client?.Room;
            if (CanEdit && IsPlaylist && room.MapPoolName == null && _playlists.Count > 0 && _autoPickedFor != room.Code)
            {
                _autoPickedFor = room.Code;
                var pick = _playlists.Cast<PlaylistChoice>().FirstOrDefault(p => p.Title == _client.SavedPlaylist) ?? (PlaylistChoice)_playlists[0];
                _client.SetMapPool(pick.Pool);
            }

            // Playlist comes and goes from Maps From with the room's source when the library is missing
            var sources = SourceOptions;
            if (_sourceSetting != null && _sourceSetting.Values.Count != sources.Count)
            {
                _sourceSetting.Values = sources;
                _sourceSetting.ReceiveValue();
            }

            foreach (var name in new[]
            {
                nameof(CanEdit), nameof(IsBeatSaver), nameof(IsPlaylist), nameof(ShowPlaylistPicker), nameof(Note), nameof(PoolText),
                nameof(TeamCount), nameof(GridSize), nameof(TimeLimit), nameof(GraceMinutes), nameof(Source), nameof(ModMaps), nameof(Curated), nameof(MinRating), nameof(Leaderboard),
                nameof(MinLength), nameof(MaxLength), nameof(MinDifficulty), nameof(MaxDifficulty), nameof(MinNps), nameof(MaxNps), nameof(Playlist),
                nameof(IsPublic), nameof(HotJoinChoice), nameof(FogOfWar), nameof(ModifierChance), nameof(MaxModifiers), nameof(ModFaster), nameof(ModSuperFast), nameof(ModSlower), nameof(ModGhost), nameof(ModArrows), nameof(ModSmall), nameof(ModPro)
            })
                NotifyPropertyChanged(name);

            // BSML's active= on a dropdown-list-setting switches only the dropdown, leaving its "Playlist" label behind
            // (seen in game): switch the whole row
            var row = _playlistDropdown != null ? _playlistDropdown.transform.parent : null;
            if (row != null && row.name.StartsWith("BSMLDropdownList")) row.gameObject.SetActive(ShowPlaylistPicker);
        }
    }
}
