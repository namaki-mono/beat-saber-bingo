using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.Parser;
using BeatSaberMarkupLanguage.ViewControllers;
using HMUI;
using TMPro;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>Everyone in the room, with their team and whether they're connected. The host can remove a player.</summary>
    [ViewDefinition("BeatSaberBingo.UI.PlayersView.bsml")]
    internal class PlayersViewController : BSMLAutomaticViewController, TableView.IDataSource
    {
        /// <summary>The list's cell size in PlayersView.bsml, and the room a row has inside the 58-wide list.</summary>
        private const float RowHeight = 6f, RowWidth = 54f;
        private const int LongestName = 32, ShortestName = 6;

        private BingoClient _client;
        private List<PlayerDto> _shown = new List<PlayerDto>();
        private string _selectedId;
        private bool _parsed;

#pragma warning disable CS0649 // assigned by BSML
        [UIParams] private BSMLParserParams _params;
        [UIComponent("kick-modal")] private HMUI.ModalView _kickModal;
        [UIComponent("players")] private CustomListTableData _list;
        [UIComponent("kick")] private Button _kick;
        [UIComponent("kick-title")] private TextMeshProUGUI _kickTitle;
#pragma warning restore CS0649

        public void Setup(BingoClient client) => _client = client;

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
            UiLayout.CloseModal(_kickModal);
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
            UiLayout.CloseModal(_kickModal);   // the screen can change while it is still closing
        }

        [UIAction("#post-parse")]
        private void PostParse()
        {
            _kickTitle.richText = false;
            _list.TableView.SetDataSource(this, false);
            _parsed = true;
            Refresh();
        }

        [UIAction("player-selected")]
        private void PlayerSelected(TableView table, int index)
        {
            _selectedId = index >= 0 && index < _shown.Count ? _shown[index].Id : null;
            UpdateKick();
        }

        [UIAction("kick")]
        private void Kick()
        {
            var target = _shown.Find(p => p.Id == _selectedId);
            if (target == null) return;
            _kickTitle.text = $"Remove {target.Name}?";
            _params.EmitEvent("show-kick");
        }

        [UIAction("confirm-kick")]
        private void ConfirmKick()
        {
            _params.EmitEvent("hide-kick");
            if (_selectedId != null) _client.Kick(_selectedId);
        }

        public void Refresh()
        {
            var room = _client?.Room;
            if (!_parsed || room == null) return;

            _shown = room.Players.ToList();
            _list.TableView.ReloadData();

            int selected = _shown.FindIndex(p => p.Id == _selectedId);
            if (selected >= 0) _list.TableView.SelectCellWithIdx(selected, false);
            else
            {
                _selectedId = null;
                _list.TableView.ClearSelection();
            }
            UpdateKick();
        }

        private void UpdateKick()
        {
            if (_kick == null) return;
            _kick.gameObject.SetActive(_client.IsHost);
            _kick.interactable = _selectedId != null && _selectedId != _client.PlayerId;
        }

        public float CellSize(int idx) => RowHeight;

        public int NumberOfCells() => _shown.Count;

        /// <summary>
        /// Our own cells, so a row never wraps: a long name is shortened until the tags and the team fit after it.
        /// </summary>
        public TableCell CellForIdx(TableView tableView, int idx)
        {
            var cell = _list.GetSimpleTextTableCell();
            cell.gameObject.SetActive(true);   // TextMeshPro resets its settings when it first wakes
            var text = cell._text;
            // Team colors are markup we add; names can't carry markup (the server strips < and >)
            text.richText = true;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Overflow;   // Row already fits; Ellipsis could hide it all
            var player = _shown[idx];
            bool host = _client.Room?.HostId == player.Id, me = player.Id == _client.PlayerId;
            int length = LongestName;
            string row = Row(player, length, host, me);
            while (length > ShortestName && !UiLayout.Fits(text, row, RowWidth)) row = Row(player, --length, host, me);
            cell.text = row;
            RowHighlight.Set(text.transform.parent, me, player.Team);
            return cell;
        }

        /// <summary>The player's own row has no colors in its text: they get lost on the panel behind it.</summary>
        private static string Row(PlayerDto p, int nameLength, bool host, bool me)
        {
            if (me) return $"{UiLayout.Cut(p.Name, nameLength)}{(host ? " host" : "")}  ·  {(p.Team.HasValue ? TeamStyle.Name(p.Team.Value) : "Spectator")}";
            string team = p.Team.HasValue ? TeamStyle.Label(p.Team.Value) : "<color=#9fb3c8>Spectator</color>";
            string tags = (host ? " <color=#ffd23f>host</color>" : "") + (p.Connected ? "" : " <color=#9fb3c8>away</color>");
            return $"{UiLayout.Cut(p.Name, nameLength)}{tags}  ·  {team}";
        }
    }
}
