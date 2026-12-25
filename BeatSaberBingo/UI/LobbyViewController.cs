using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.Parser;
using BeatSaberMarkupLanguage.ViewControllers;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The room's teams: a panel each with its players and a Join button, and the host's Start / End buttons.
    /// Everything shown comes from the server's latest snapshot; buttons only ask the server.
    /// </summary>
    [ViewDefinition("BeatSaberBingo.UI.LobbyView.bsml")]
    internal class LobbyViewController : BSMLAutomaticViewController
    {
        private readonly List<TeamPanel> _teams = Enumerable.Range(0, RoomSettings.MaxTeams).Select(i => new TeamPanel(i)).ToList();
        private BingoClient _client;
        private string _message;
        private bool _parsed;

#pragma warning disable CS0649 // assigned by BSML
        [UIParams] private BSMLParserParams _params;
        [UIComponent("end-modal")] private HMUI.ModalView _endModal;
        [UIComponent("code-modal")] private HMUI.ModalView _codeModal;
        [UIObject("caster-row")] private GameObject _casterRow;
        [UIComponent("caster-link")] private Button _casterLink;
        [UIComponent("code")] private TextMeshProUGUI _code;
        [UIComponent("teams")] private RectTransform _teamsRow;
        [UIComponent("spectators-title")] private TextMeshProUGUI _spectatorsTitle;
        [UIComponent("spectators")] private TextMeshProUGUI _spectators;
        [UIComponent("spectate")] private Button _spectate;
        [UIComponent("status-panel")] private RectTransform _statusPanel;
        [UIComponent("status")] private TextMeshProUGUI _status;
        [UIComponent("start")] private Button _start;
        [UIComponent("end")] private Button _end;
        [UIComponent("buttons")] private RectTransform _buttons;
        [UIComponent("start-slot")] private RectTransform _startSlot;
        [UIComponent("end-slot")] private RectTransform _endSlot;
#pragma warning restore CS0649

        [UIValue("team-panels")] private List<object> TeamPanels => _teams.Cast<object>().ToList();

        public void Setup(BingoClient client)
        {
            _client = client;
            foreach (var team in _teams) team.JoinClicked = index => Act(() => _client.SetTeam(index));
        }

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
            UiLayout.CloseModal(_endModal);
            UiLayout.CloseModal(_codeModal);
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
            UiLayout.CloseModal(_endModal);   // the screen can change while it is still closing
            UiLayout.CloseModal(_codeModal);
        }

        [UIAction("#post-parse")]
        private void PostParse()
        {
            foreach (var team in _teams) team.PostParse();
            _spectators.richText = false;   // player names are shown as typed, never as markup
            _parsed = true;
            Refresh();
        }

        [UIAction("spectate")] private void Spectate() => Act(() => _client.SetTeam(null));
        [UIAction("start")] private void StartGame() => Act(_client.StartGame);
        [UIAction("leave")] private void Leave() => Act(_client.LeaveRoom);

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

        [UIAction("end")]
        private void End()
        {
            if (_client.Room?.Phase == RoomPhase.Running) _params.EmitEvent("show-end");
            else Act(_client.ReturnToLobby);
        }

        [UIAction("confirm-end")]
        private void ConfirmEnd()
        {
            _params.EmitEvent("hide-end");
            Act(_client.ReturnToLobby);
        }

        /// <summary>A refusal from the server, shown in the status line until the player's next action.</summary>
        public void ShowMessage(string text)
        {
            _message = text;
            Refresh();
        }

        private void Act(Action action)
        {
            _message = null;
            action();
            Refresh();
        }

        public void Refresh()
        {
            var room = _client?.Room;
            if (!_parsed || room == null) return;

            var me = _client.Me;
            int teams = room.Settings.TeamCount;
            bool lobby = room.Phase == RoomPhase.Lobby;
            bool running = room.Phase == RoomPhase.Running;

            for (int i = 0; i < _teams.Count; i++)
            {
                var members = room.Players.Where(p => p.Team == i).ToList();
                bool mine = me?.Team == i;
                // In a game, a team can only be picked by someone without one (teams are fixed once picked),
                // and only when the host allows hot joins
                bool canJoin = !mine && (lobby || (running && room.Settings.HotJoin == HotJoin.Yes && me != null && !me.Team.HasValue));
                _teams[i].SetWidth(teams);
                _teams[i].Set(i < teams, members.Select(NameList.NameText).ToList(), canJoin, mine);
            }

            LayoutRebuilder.MarkLayoutForRebuild(_teamsRow);

            var spectators = room.Players.Where(p => !p.Team.HasValue).Select(NameList.NameText).ToList();
            _spectatorsTitle.text = $"Spectators ({spectators.Count})";
            _spectators.text = spectators.Count == 0 ? NameList.Nobody : string.Join(", ", spectators);
            _spectators.color = spectators.Count == 0 ? UiLayout.Muted : Color.white;
            _spectate.interactable = lobby && me?.Team != null;

            bool host = _client.IsHost;
            _startSlot.gameObject.SetActive(host && lobby);
            _start.interactable = room.Players.Any(p => p.Team.HasValue) && !room.Preparing;
            _endSlot.gameObject.SetActive(host && !lobby);
            _end.SetButtonText(running ? "End Game" : "Back to Lobby");
            LayoutRebuilder.MarkLayoutForRebuild(_buttons);   // Leave Room kept its place when a button beside it hid

            if (_message != null)
            {
                _status.text = _message;
                _status.color = UiLayout.Warning;
            }
            else
            {
                _status.text = _client.State == ConnectionState.Reconnecting ? "Reconnecting..." : StatusText(room, host);
                _status.color = UiLayout.Muted;
            }
            _statusPanel.gameObject.SetActive(!string.IsNullOrEmpty(_status.text));
        }

        private static string StatusText(RoomSnapshot room, bool host)
        {
            switch (room.Phase)
            {
                case RoomPhase.Lobby:
                    if (room.Preparing) return "Picking maps...";
                    return host ? "" : "Waiting for the host to start.";
                case RoomPhase.Running:
                    return "The game has started.";
                default:
                    var result = room.Result;
                    if (result == null || !result.WinningTeam.HasValue) return "The game ended in a draw.";
                    return $"{TeamStyle.Name(result.WinningTeam.Value)} wins!";
            }
        }

        /// <summary>
        /// One team's panel, built by macro.for-each: the team and its size, its Join button and a scrolling list of names.
        /// </summary>
        private sealed class TeamPanel
        {
            /// <summary>Matches the list's visible-cells in LobbyView.bsml.</summary>
            private const int VisibleNames = 5;

            /// <summary>The team panels share this width, with a gap between them (LobbyView.bsml).</summary>
            private const float TotalWidth = 112f, Gap = 2f;

            private readonly int _team;
            private NameList _names;

#pragma warning disable CS0649 // assigned by BSML
            [UIComponent("panel")] private RectTransform _panel;
            [UIComponent("name")] private TextMeshProUGUI _name;
            [UIComponent("members")] private CustomListTableData _members;
            [UIComponent("join")] private Button _join;
#pragma warning restore CS0649

            public TeamPanel(int team) { _team = team; }

            public Action<int> JoinClicked;

            [UIAction("join")] private void Join() => JoinClicked?.Invoke(_team);

            public void PostParse()
            {
                _name.color = TeamStyle.Color(_team);
                _names = new NameList(_members, VisibleNames);
            }

            /// <summary>Fits the panel to the number of teams. With four, "Yellow (12)" and Join need smaller sizes.</summary>
            public void SetWidth(int teams)
            {
                if (_panel == null || teams < 1) return;
                bool tight = teams > 3;
                _panel.GetComponent<LayoutElement>().preferredWidth = (TotalWidth - Gap * (teams - 1)) / teams;
                var group = _panel.GetComponent<VerticalLayoutGroup>();
                group.padding = tight ? new RectOffset(1, 1, 2, 2) : new RectOffset(3, 3, 2, 2);
                _name.fontSize = tight ? 3.6f : 4.2f;
                var join = _join.GetComponent<LayoutElement>() ?? _join.gameObject.AddComponent<LayoutElement>();
                join.preferredWidth = tight ? 11f : 18f;
            }

            public void Set(bool visible, List<string> names, bool canJoin, bool mine)
            {
                if (_panel == null) return;
                _panel.gameObject.SetActive(visible);
                _name.text = $"{TeamStyle.Name(_team)} ({names.Count})";
                _join.interactable = canJoin;
                _join.SetButtonText(mine ? "Joined" : "Join");
                _names.Set(names);
            }
        }
    }
}
