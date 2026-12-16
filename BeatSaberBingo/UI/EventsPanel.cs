using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Core.Rules;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage.Attributes;
using TMPro;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The game's events, beside the status (DESIGN 8.1): claims, steals, raises, joins and the win, newest first.
    /// A new game starts a fresh feed. Not a view of its own: the status view binds it with macro.as-host
    /// (GameStatusView.bsml) and calls <see cref="PostParse"/>.
    /// </summary>
    internal class EventsPanel
    {
        private const int FeedLines = 12;
        /// <summary>The feed's width in GameStatusView.bsml.</summary>
        private const float FeedWidth = 66f;
        /// <summary>Characters a song and a player's name start from; both shrink until the line fits.</summary>
        private const int LongestSong = 40, LongestName = 32;

        /// <summary>Writes an event's line with the song and the player's name cut to the given lengths.</summary>
        private delegate string LineWriter(int songLength, int nameLength);

        private sealed class FeedLine
        {
            public LineWriter Write;
            /// <summary>The line cut to fit, once the label exists to measure it.</summary>
            public string Fitted;
        }

        private readonly LinkedList<FeedLine> _feed = new LinkedList<FeedLine>();
        /// <summary>Names by player id, kept after players leave so the feed can still name them.</summary>
        private readonly Dictionary<string, string> _names = new Dictionary<string, string>();
        private readonly BingoClient _client;
        /// <summary>The room the feed is about.</summary>
        private string _roomCode;

#pragma warning disable CS0649 // assigned by BSML
        [UIComponent("feed")] private TextMeshProUGUI _feedText;
#pragma warning restore CS0649

        public EventsPanel(BingoClient client) { _client = client; }

        /// <summary>Called by the status view once it (and this panel inside it) is parsed.</summary>
        public void PostParse()
        {
            UiLayout.PinWidth(_feedText, FeedWidth);
            Refresh();
        }

        /// <summary>Adds what just happened to the feed.</summary>
        public void AddEvents(IReadOnlyList<EventDto> events)
        {
            var room = _client.Room;
            if (room == null) return;
            // Another room (joined while its game was running, so no GameStarted came): start fresh
            if (room.Code != _roomCode)
            {
                _feed.Clear();
                _names.Clear();
                _roomCode = room.Code;
            }
            foreach (var p in room.Players) _names[p.Id] = p.Name;

            foreach (var e in events)
            {
                if (e.Kind == EventKind.GameStarted) _feed.Clear();
                var line = Describe(e, room);
                if (line == null) continue;
                _feed.AddFirst(new FeedLine { Write = line });
                while (_feed.Count > FeedLines) _feed.RemoveLast();
            }
            Refresh();
        }

        public void Refresh()
        {
            if (_feedText == null) return;
            foreach (var line in _feed) if (line.Fitted == null) line.Fitted = Fit(line.Write);
            _feedText.text = _feed.Count > 0 ? string.Join("\n", _feed.Select(l => l.Fitted)) : "<color=#9fb3c8>Nothing yet.</color>";
        }

        /// <summary>One event, one line: shortens a long song first, then a long player name, then the song further.</summary>
        private string Fit(LineWriter write)
        {
            int song = LongestSong, name = LongestName;
            string line = write(song, name);
            while (!UiLayout.Fits(_feedText, line, FeedWidth))
            {
                if (song > 16) song--;
                else if (name > 12) name--;
                else if (song > 4) song--;
                else break;
                line = write(song, name);
            }
            return line;
        }

        private LineWriter Describe(EventDto e, RoomSnapshot room)
        {
            var text = DescribeEvent(e, room);
            if (text == null) return null;
            string time = DateTime.Now.ToString("h:mm tt", CultureInfo.InvariantCulture);   // when it happened, not when it is drawn
            return (song, name) => $"<color=#7f8c9a>[{time}]</color> {text(song, name)}";
        }

        /// <summary>One short line per event; players in their team's color (DESIGN 8.1).</summary>
        private LineWriter DescribeEvent(EventDto e, RoomSnapshot room)
        {
            string fullName = e.PlayerId != null && _names.TryGetValue(e.PlayerId, out var known) ? known : "Someone";
            int? playerTeam = e.Team ?? room.Players.Find(p => p.Id == e.PlayerId)?.Team;
            string Who(int length)
            {
                string name = TileDetailPanel.Plain(UiLayout.Cut(fullName, length));
                return playerTeam.HasValue ? $"<color={TeamStyle.HexColor(playerTeam.Value)}>{name}</color>" : name;
            }
            switch (e.Kind)
            {
                case EventKind.GameStarted: return (s, n) => "Game started";
                case EventKind.TileUpdated:
                    string verb = TileDetailPanel.ClaimVerb(e.Claim);
                    if (verb == null) return null;
                    var tile = TileText(room, e.Tile, e.Score);
                    return (s, n) => $"{Who(n)} {verb} {tile(s)}";
                case EventKind.GameEnded:
                    string result = e.Team.HasValue ? $"{TeamStyle.Label(e.Team.Value)} wins!" : "Draw";
                    return (s, n) => result;
                case EventKind.PlayerJoined:
                    if (room.Phase != RoomPhase.Running) return null;
                    return (s, n) => $"{Who(n)} joined";
                case EventKind.PlayerLeft: return (s, n) => $"{Who(n)} left";
                case EventKind.PlayerKicked: return (s, n) => $"{Who(n)} was removed";
                case EventKind.TeamChanged:
                    if (room.Phase != RoomPhase.Running || !e.Team.HasValue) return null;
                    string team = TeamStyle.Label(e.Team.Value);
                    return (s, n) => $"{Who(n)} joined {team}";
                default: return null;
            }
        }

        /// <summary>"tile 3, 4: Song Name (97.43%)": column then row, from 1; the installed level's name, else BeatSaver's.</summary>
        private static Func<int, string> TileText(RoomSnapshot room, int? tile, int? score)
        {
            if (room.Board == null || tile == null || tile < 0 || tile >= room.Board.Tiles.Count) return length => "a tile";
            int size = room.Board.Size;
            var dto = room.Board.Tiles[tile.Value];
            string place = $"tile {tile.Value % size + 1}, {tile.Value / size + 1}";
            string song = TileLauncher.FindLevel(dto)?.songName ?? dto.SongName;
            string percent = score.HasValue ? $" <color=#ffd23f>({ScoreFormat.Percent(score.Value, dto.MaxScore)})</color>" : "";
            if (string.IsNullOrEmpty(song)) return length => place + percent;
            return length => $"{place}: <color=#c8d6e5>{TileDetailPanel.Plain(UiLayout.Cut(song, length))}</color>{percent}";
        }
    }
}
