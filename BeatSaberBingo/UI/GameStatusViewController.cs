using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Core.Rules;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.Parser;
using BeatSaberMarkupLanguage.ViewControllers;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// Right of the board: the game at a glance (who's winning, time left, tiles per team, and after the game the top
    /// tile holders), where a click on a team lists its players, the host ends the game and anyone leaves, and beside it the events
    /// (<see cref="EventsPanel"/>). One view for both, since a screen holds one view controller.
    /// </summary>
    [ViewDefinition("BeatSaberBingo.UI.GameStatusView.bsml")]
    internal class GameStatusViewController : BSMLAutomaticViewController
    {
        /// <summary>Lines in the results area: a heading and the top holders.</summary>
        private const int ResultLines = 4;
        /// <summary>The width inside the status panel; matches GameStatusView.bsml.</summary>
        private const float PanelWidth = 42f;
        /// <summary>A team row; lower after the game, when no row has a Join button, so the results and three buttons fit.</summary>
        private const float RowHeight = 6f, EndedRowHeight = 5.5f;
        private const int LongestName = 32, ShortestName = 6;

        private readonly List<TeamRow> _rows = Enumerable.Range(0, RoomSettings.MaxTeams).Select(i => new TeamRow(i)).ToList();
        private BingoClient _client;
        private float _nextClockUpdate;
        private bool _parsed;
        /// <summary>Matches the list's visible-cells in GameStatusView.bsml.</summary>
        private const int VisibleNames = 8;
        /// <summary>The team whose players the pop-up lists.</summary>
        private int _listedTeam;
        private NameList _teamNames;

#pragma warning disable CS0649 // assigned by BSML
        [UIParams] private BSMLParserParams _params;
        [UIComponent("end-modal")] private HMUI.ModalView _endModal;
        [UIComponent("code-modal")] private HMUI.ModalView _codeModal;
        [UIObject("caster-row")] private GameObject _casterRow;
        [UIComponent("caster-link")] private Button _casterLink;
        [UIComponent("code")] private TextMeshProUGUI _code;
        [UIComponent("team-modal")] private HMUI.ModalView _teamModal;
        [UIComponent("team-title")] private TextMeshProUGUI _teamTitle;
        [UIComponent("team-members")] private CustomListTableData _teamMembers;
        [UIComponent("headline")] private TextMeshProUGUI _headline;
        [UIComponent("clock-row")] private RectTransform _clockRow;
        [UIComponent("clock")] private TextMeshProUGUI _clock;
        [UIComponent("results-row")] private RectTransform _resultsRow;
        [UIComponent("results")] private TextMeshProUGUI _resultsText;
        [UIComponent("end")] private Button _end;
#pragma warning restore CS0649

        [UIValue("team-rows")] private List<object> TeamRows => _rows.Cast<object>().ToList();

        [UIValue("events")] public EventsPanel Events { get; private set; }

        public void Setup(BingoClient client)
        {
            _client = client;
            Events = new EventsPanel(client);
            foreach (var row in _rows)
            {
                row.JoinClicked = team => _client.SetTeam(team);
                row.NameClicked = ShowTeam;
            }
        }

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
            UiLayout.CloseModal(_endModal);
            UiLayout.CloseModal(_codeModal);
            UiLayout.CloseModal(_teamModal);
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
            UiLayout.CloseModal(_endModal);   // the screen can change while it is still closing
            UiLayout.CloseModal(_codeModal);
            UiLayout.CloseModal(_teamModal);
        }

        [UIAction("#post-parse")]
        private void PostParse()
        {
            foreach (var row in _rows) row.PostParse();
            Events.PostParse();
            UiLayout.PinWidth(_resultsText, PanelWidth);   // one holder per line
            _parsed = true;
            Refresh();
        }

        [UIAction("leave")] private void Leave() => _client.LeaveRoom();

        [UIAction("show-code")]
        private void ShowCode()
        {
            var room = _client.Room;
            if (room == null) return;
            _code.text = room.Code;
            _casterRow.SetActive(_client.CasterLink != null);
            _casterLink.SetButtonText("Copy Caster Link");
            _params.EmitEvent("show-code");
        }

        /// <summary>Only copied, never shown: anyone who sees the key can look through the fog of war.</summary>
        [UIAction("copy-caster-link")]
        private void CopyCasterLink()
        {
            string link = _client.CasterLink;
            if (link == null) return;
            GUIUtility.systemCopyBuffer = link;
            _casterLink.SetButtonText("Copied");
        }

        private void ShowTeam(int team)
        {
            if (_client.Room == null) return;
            _listedTeam = team;
            _params.EmitEvent("show-team");
            RefreshTeam(fresh: true);
        }

        /// <summary>The pop-up's title and names. It follows the room while it is open.</summary>
        private void RefreshTeam(bool fresh)
        {
            var names = _client.Room.Players.Where(p => p.Team == _listedTeam).Select(NameList.NameText).ToList();
            _teamTitle.text = $"{TeamStyle.Name(_listedTeam)} ({names.Count})";
            _teamTitle.color = TeamStyle.Color(_listedTeam);
            // Set up on the first showing, since a list needs its size
            if (_teamNames == null) _teamNames = new NameList(_teamMembers, VisibleNames);
            _teamNames.Set(names, fresh);
        }

        [UIAction("end")]
        private void End()
        {
            if (_client.Room?.Phase == RoomPhase.Running) _params.EmitEvent("show-end");
            else _client.ReturnToLobby();
        }

        [UIAction("confirm-end")]
        private void ConfirmEnd()
        {
            _params.EmitEvent("hide-end");
            _client.ReturnToLobby();
        }

        public void Refresh()
        {
            var room = _client?.Room;
            if (!_parsed || room == null) return;

            var me = _client.Me;
            bool running = room.Phase == RoomPhase.Running;
            int teams = room.Settings.TeamCount;
            for (int i = 0; i < _rows.Count; i++)
            {
                int tiles = room.Board?.Tiles.Count(t => t.Team == i) ?? 0;
                bool canJoin = running && room.Settings.HotJoin == HotJoin.Yes && me != null && !me.Team.HasValue;
                _rows[i].Set(i < teams, $"{tiles} {(tiles == 1 ? "tile" : "tiles")}", canJoin, me?.Team == i);
            }

            _headline.text = _client.State == ConnectionState.Reconnecting ? "Reconnecting..." : Headline(room, me);
            // After the game, who held how many tiles
            bool ended = room.Phase == RoomPhase.Ended;
            _resultsRow.gameObject.SetActive(ended);
            _clockRow.gameObject.SetActive(!ended);   // empty by then, and the results need the space
            foreach (var row in _rows) row.SetHeight(ended ? EndedRowHeight : RowHeight);
            _resultsText.text = ended ? Results(room) : "";
            _end.gameObject.SetActive(_client.IsHost);
            _end.SetButtonText(running ? "End Game" : "Back to Lobby");
            if (_teamModal.isShown) RefreshTeam(fresh: false);
            UpdateClock();
        }

        /// <summary>
        /// The top tile holders at the end, under a "Most tiles" heading: "Alice  6 tiles", in their team's color, a long
        /// name shortened to stay on its line. From the tiles themselves, so players who left still count. Names can't carry markup (the server strips &lt; and &gt;).
        /// </summary>
        private string Results(RoomSnapshot room)
        {
            var holders = room.Board?.Tiles
                .Where(t => t.Team.HasValue && t.TopPlayerId != null)
                .GroupBy(t => t.TopPlayerId)
                .Select(g => (name: g.First().TopPlayerName ?? "Someone", team: g.First().Team.Value, count: g.Count()))
                .OrderByDescending(h => h.count)
                .Take(ResultLines - 1)   // one line goes to the heading
                .ToList();
            if (holders == null || holders.Count == 0) return "Nobody claimed a tile.";
            return "<color=#9fb3c8>Most tiles</color>\n" + string.Join("\n", holders.Select(h => HolderLine(h.name, h.team, h.count)));
        }

        private string HolderLine(string name, int team, int count)
        {
            string Line(int length) => $"<color={TeamStyle.HexColor(team)}>{UiLayout.Cut(name, length)}</color>  {count} {(count == 1 ? "tile" : "tiles")}";
            int length = LongestName;
            while (length > ShortestName && !UiLayout.Fits(_resultsText, Line(length), PanelWidth)) length--;
            return Line(length);
        }

        private static string Headline(RoomSnapshot room, PlayerDto me)
        {
            if (room.Phase == RoomPhase.Running)
            {
                if (me?.Team != null) return $"You're on {TeamStyle.Label(me.Team.Value)}";
                return room.Settings.HotJoin == HotJoin.Yes ? "Pick a team to play" : "You're spectating";
            }
            var result = room.Result;
            if (result?.WinningTeam == null)
                return result?.Reason == GameEndReason.Line ? "Tied lines: a draw" : "It's a draw";
            string how = result.Reason == GameEndReason.Line ? "with a line" : "on time";
            return $"{TeamStyle.Label(result.WinningTeam.Value)} wins {how}!";
        }

        private void Update()
        {
            if (Time.unscaledTime < _nextClockUpdate) return;
            _nextClockUpdate = Time.unscaledTime + 0.5f;
            UpdateClock();
        }

        private void UpdateClock()
        {
            var room = _client?.Room;
            if (_clock == null || room == null) return;
            if (room.Phase != RoomPhase.Running) { _clock.text = ""; return; }   // the headline has the result

            // The server's clock decides; this is only a countdown for the player.
            // During the grace period, say when lines start to win (unless the time limit comes first).
            var now = DateTime.UtcNow;
            bool inGrace = room.GraceEndsAt.HasValue && room.GraceEndsAt.Value > now &&
                           !(room.EndsAt.HasValue && room.EndsAt.Value <= room.GraceEndsAt.Value);
            string grace = inGrace ? $"Lines win in {RoomStatusText.Countdown(room.GraceEndsAt.Value - now)}" : null;
            string time = RoomStatusText.TimeLeft(room.Phase, room.EndsAt, now);
            _clock.text = grace != null && time != null ? $"{grace}, {time}" : grace ?? time ?? "No time limit";
        }

        private sealed class TeamRow
        {
            private readonly int _team;

#pragma warning disable CS0649 // assigned by BSML
            [UIComponent("row")] private RectTransform _row;
            [UIComponent("name")] private ClickableText _name;
            [UIComponent("count")] private TextMeshProUGUI _count;
            [UIComponent("join")] private Button _join;
#pragma warning restore CS0649

            public TeamRow(int team) { _team = team; }

            public Action<int> JoinClicked;
            public Action<int> NameClicked;

            [UIAction("join")] private void Join() => JoinClicked?.Invoke(_team);
            [UIAction("players")] private void Players() => NameClicked?.Invoke(_team);

            public void PostParse()
            {
                _name.text = TeamStyle.Name(_team);
                _name.DefaultColor = TeamStyle.Color(_team);
                _name.HighlightColor = Color.Lerp(_name.DefaultColor, Color.white, 0.6f);
            }

            public void SetHeight(float height)
            {
                if (_row != null) _row.GetComponent<LayoutElement>().preferredHeight = height;
            }

            public void Set(bool visible, string count, bool canJoin, bool mine)
            {
                if (_row == null) return;
                _row.gameObject.SetActive(visible);
                _count.text = count;
                RowHighlight.Set(_row, mine, _team, -1f, -1f);
                _name.DefaultColor = mine ? Color.white : TeamStyle.Color(_team);
                _name.color = _name.DefaultColor;   // the default alone waits for the next hover
                _join.gameObject.SetActive(canJoin);
            }
        }
    }
}
