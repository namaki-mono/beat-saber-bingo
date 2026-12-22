using System;
using System.Globalization;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Core.Rules;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using HMUI;
using TMPro;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The selected tile: its map, difficulty, modifier and holder, and Play. Not a view of its own: the
    /// board's pop-up binds it with macro.as-host (BoardView.bsml), and the board calls <see cref="PostParse"/>.
    /// </summary>
    internal class TileDetailPanel
    {
        private readonly BingoClient _client;
        private readonly CoverCache _covers;
        private readonly MapDownloader _downloader;
        private int _tile = -1;
        private bool _parsed;
        private HoverHint _playHint;

#pragma warning disable CS0649 // assigned by BSML
        [UIComponent("cover")] private ImageView _cover;
        [UIComponent("song")] private TextMeshProUGUI _song;
        [UIComponent("length")] private TextMeshProUGUI _length;
        [UIComponent("artist")] private TextMeshProUGUI _artist;
        [UIComponent("bpm")] private TextMeshProUGUI _bpm;
        [UIComponent("difficulty")] private TextMeshProUGUI _difficulty;
        [UIComponent("nps")] private TextMeshProUGUI _nps;
        [UIComponent("notes")] private TextMeshProUGUI _notes;
        [UIComponent("walls")] private TextMeshProUGUI _walls;
        [UIComponent("bombs")] private TextMeshProUGUI _bombs;
        [UIComponent("njs")] private TextMeshProUGUI _njs;
        [UIComponent("top-name")] private TextMeshProUGUI _topName;
        [UIComponent("top-score")] private TextMeshProUGUI _topScore;
        [UIComponent("own-name")] private TextMeshProUGUI _ownName;
        [UIComponent("own-score")] private TextMeshProUGUI _ownScore;
        [UIComponent("playing")] private TextMeshProUGUI _playing;
        [UIComponent("play")] private Button _play;
#pragma warning restore CS0649

        /// <summary>Play pressed on an installed map.</summary>
        public event Action<int> PlayClicked;
        /// <summary>The same button pressed on a map that isn't installed: download it.</summary>
        public event Action<int> DownloadClicked;
        /// <summary>Close pressed: the board hides its pop-up.</summary>
        public event Action CloseClicked;

        public TileDetailPanel(BingoClient client, CoverCache covers, MapDownloader downloader)
        {
            _client = client;
            _covers = covers;
            _downloader = downloader;
        }

        /// <summary>The tile shown, or -1.</summary>
        public int Tile => _tile;

        /// <summary>Called by the board once its view (and this panel inside it) is parsed.</summary>
        public void PostParse()
        {
            if (_parsed) return;
            // Player names come from outside the mod: show them as typed. Map names share a line with our own colors,
            // so those texts keep rich text and wrap the outside parts in <noparse> (Plain).
            _topName.richText = _ownName.richText = false;
            _playHint = _play.GetComponent<HoverHint>();
            // A modifier plus the mods a map needs can outgrow the line (seen in game): shrink rather than cut
            _difficulty.enableAutoSizing = true;
            _difficulty.fontSizeMax = _difficulty.fontSize;
            _difficulty.fontSizeMin = 2.6f;
            _parsed = true;
            Refresh();
        }

        [UIAction("close")] private void Close() => CloseClicked?.Invoke();

        /// <summary>The No Fail toggle, remembered in the config.</summary>
        [UIValue("no-fail")]
        private bool NoFail
        {
            get => Configuration.PluginConfig.Instance?.NoFail ?? false;
            set { if (Configuration.PluginConfig.Instance != null) Configuration.PluginConfig.Instance.NoFail = value; }
        }

        [UIAction("play")]
        private void Play()
        {
            var tile = CurrentTile;
            if (tile == null) return;
            if (TileLauncher.FindLevel(tile) == null) DownloadClicked?.Invoke(_tile);
            else PlayClicked?.Invoke(_tile);
        }

        private TileDto CurrentTile
        {
            get
            {
                var board = _client?.Room?.Board;
                return board != null && _tile >= 0 && _tile < board.Tiles.Count ? board.Tiles[_tile] : null;
            }
        }

        public void Show(int tile)
        {
            _tile = tile;
            Refresh();
        }

        public void Refresh()
        {
            var room = _client?.Room;
            var board = room?.Board;
            if (!_parsed || board == null || _tile < 0 || _tile >= board.Tiles.Count) return;

            var tile = board.Tiles[_tile];
            var level = TileLauncher.FindLevel(tile);

            var cover = _covers.Get(tile);
            _cover.sprite = cover != null ? cover : BeatSaberMarkupLanguage.Utilities.ImageResources.WhitePixel;
            _cover.color = cover != null ? UnityEngine.Color.white : new UnityEngine.Color(0.22f, 0.26f, 0.32f);

            // The installed level's names, else BeatSaver's from the server, else the hash
            string song, sub, author, mappers;
            float? seconds, bpm;
            if (level != null)
            {
                song = level.songName;
                sub = level.songSubName;
                author = level.songAuthorName;
                mappers = level.allMappers != null && level.allMappers.Length > 0 ? string.Join(", ", level.allMappers) : null;
                seconds = level.songDuration > 0 ? level.songDuration : (float?)tile.Duration;
                bpm = level.beatsPerMinute > 0 ? level.beatsPerMinute : (float?)tile.Bpm;
            }
            else
            {
                song = tile.SongName;
                sub = tile.SongSubName;
                author = tile.SongAuthor;
                mappers = tile.Mapper;
                seconds = tile.Duration;
                bpm = (float?)tile.Bpm;
            }
            _song.text = song == null ? "Unknown map"
                : string.IsNullOrEmpty(sub) ? Plain(song) : $"{Plain(song)} <size=75%><color=#9fb3c8>{Plain(sub)}</color></size>";
            string mapperText = string.IsNullOrEmpty(mappers) ? "" : $"<color={MapperColor}>[{Plain(mappers)}]</color>";
            _artist.text = song == null ? Plain(tile.MapHash)
                : string.IsNullOrEmpty(author) ? mapperText : $"{Plain(author)} {mapperText}";
            _length.text = seconds.HasValue ? $"{(int)seconds.Value / 60}:{(int)seconds.Value % 60:00}" : "";
            _bpm.text = bpm.HasValue ? $"{bpm.Value:0.#} BPM" : "";

            _difficulty.text = DifficultyLine(tile);
            _nps.text = Number(tile.Stats?.Nps, "0.00");
            _notes.text = Number(tile.Stats?.Notes, "0");
            _walls.text = Number(tile.Stats?.Walls, "0");
            _bombs.text = Number(tile.Stats?.Bombs, "0");
            _njs.text = Number(tile.Stats?.Njs, "0.0#");

            // The holder, then the player's own best when someone else holds the top score. Names in team colors.
            if (tile.Team.HasValue)
            {
                _topName.text = tile.TopPlayerName ?? room.Players.FirstOrDefault(p => p.Id == tile.TopPlayerId)?.Name ?? "Someone";
                _topName.color = TeamStyle.Color(tile.Team.Value);
                _topScore.text = ScoreFormat.Percent(tile.TopScore, tile.MaxScore);
            }
            else
            {
                _topName.text = "Unclaimed";
                _topName.color = UiLayout.Muted;
                _topScore.text = "";
            }
            var me = _client.Me;
            var mine = me == null ? null : tile.Scores?.FirstOrDefault(s => s.PlayerId == me.Id);
            bool showMine = mine != null && me.Id != tile.TopPlayerId;
            _ownName.text = showMine ? me.Name : "";
            _ownName.color = me?.Team != null ? TeamStyle.Color(me.Team.Value) : UiLayout.Muted;
            _ownScore.text = showMine ? ScoreFormat.Percent(mine.Score, tile.MaxScore) : "";

            _playing.text = PlayingLine(room, me?.Id);

            // One button: Download while the map is missing, then Play (or Needs Mod, without a mod the map needs)
            float? downloading = _downloader.Progress(tile.MapHash);
            bool needsMod = MapMods.AnyMissing(tile.Mods);
            // Without the mod there's no point downloading the map either
            _play.SetButtonText(downloading.HasValue ? $"{downloading.Value * 100:0}%" : needsMod ? "Needs Mod" : level == null ? "Download" : "Play");
            if (_playHint != null) _playHint.enabled = level != null && !downloading.HasValue;   // it is about playing, not downloading
            _play.interactable = CanPress(room, level, tile, downloading.HasValue);
        }

        /// <summary>The playing line's width in BoardView.bsml, and the longest name on it.</summary>
        private const float PlayingWidth = 86f;
        private const int LongestPlayingName = 20;

        /// <summary>"Playing now: Alice, Bob +2", names in team colors, as many as fit.</summary>
        private string PlayingLine(RoomSnapshot room, string me)
        {
            var players = PlayingNow.Others(room, me, _tile);
            if (players.Count == 0) return "";
            string Line(int most) => "<color=#9fb3c8>Playing now:</color> " + PlayingNow.Names(players, most,
                p => $"<color={TeamStyle.HexColor(p.Team.Value)}>{Plain(UiLayout.Cut(p.Name, LongestPlayingName))}</color>");
            int count = players.Count;
            while (count > 1 && !UiLayout.Fits(_playing, Line(count), PlayingWidth)) count--;
            return Line(count);
        }

        /// <summary>A number as the game's song list writes it, or a dash when the server doesn't know it.</summary>
        private static string Number(double? value, string format) => value?.ToString(format, CultureInfo.InvariantCulture) ?? "-";

        /// <summary>Whether the Download / Play button does anything now.</summary>
        private bool CanPress(RoomSnapshot room, BeatmapLevel level, TileDto tile, bool downloading)
        {
            if (downloading) return false;
            if (MapMods.AnyMissing(tile.Mods)) return false;   // it would play wrong, and could still claim the tile
            if (level == null) return true;   // the button downloads it; that's fine even after the game
            return room.Phase == RoomPhase.Running
                && _client.Me?.Team != null
                && _client.State == ConnectionState.Online
                && TileLauncher.TryGetKey(level, tile, out _);
        }

        /// <summary>What a claim did to the tile ("stole"), for events and the in-song notice; null when it changed nothing.</summary>
        public static string ClaimVerb(ClaimKind? claim)
        {
            switch (claim)
            {
                case ClaimKind.Claimed: return "claimed";
                case ClaimKind.Stolen: return "stole";
                case ClaimKind.Raised: return "raised";
                default: return null;
            }
        }

        /// <summary>The mapper's bracket color, like the game's song list.</summary>
        private const string MapperColor = "#7ee08e";

        /// <summary>
        /// "Expert+ [Faster Song, Ghost Notes]": the mapper's name for the difficulty in place of the base one when it
        /// has one, the characteristic only when it isn't Standard, the modifiers in yellow brackets.
        /// </summary>
        public static string DifficultyLine(TileDto tile)
        {
            string text = !string.IsNullOrWhiteSpace(tile.DifficultyLabel) ? Plain(tile.DifficultyLabel) : DifficultyName(tile.Difficulty);
            if (!string.IsNullOrEmpty(tile.Characteristic) && !string.Equals(tile.Characteristic, "Standard", StringComparison.OrdinalIgnoreCase))
                text += " " + Plain(tile.Characteristic);
            if (tile.Modifiers != null && tile.Modifiers.Count > 0)
                text += $" <color=#ffd23f>[{string.Join(", ", tile.Modifiers.Select(ModifierName))}]</color>";
            // Mods the map needs, in brackets like the modifier: gray when installed, red when not
            if (tile.Mods != null)
                foreach (var mod in tile.Mods.Distinct())
                    text += $" <color={(MapMods.IsInstalled(mod) ? "#9fb3c8" : "#ff8080")}>[{MapMods.ShortName(mod)}]</color>";
            return text;
        }

        /// <summary>Outside text for a rich-text line: shown as typed, whatever tags it holds.</summary>
        public static string Plain(string text) =>
            string.IsNullOrEmpty(text) ? "" : "<noparse>" + text.Replace("</noparse>", "") + "</noparse>";

        public static string DifficultyName(MapDifficulty difficulty) => difficulty == MapDifficulty.ExpertPlus ? "Expert+" : difficulty.ToString();

        public static string ModifierName(GameModifier modifier)
        {
            switch (modifier)
            {
                case GameModifier.FasterSong: return "Faster Song";
                case GameModifier.SuperFastSong: return "Super Fast Song";
                case GameModifier.SlowerSong: return "Slower Song";
                case GameModifier.GhostNotes: return "Ghost Notes";
                case GameModifier.DisappearingArrows: return "Disappearing Arrows";
                case GameModifier.SmallNotes: return "Small Notes";
                case GameModifier.ProMode: return "Pro Mode";
                default: return "No modifier";
            }
        }
    }
}
