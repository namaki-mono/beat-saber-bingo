using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberMarkupLanguage.Components;
using HMUI;
using TMPro;
using UnityEngine;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The tile pop-up's scores, best first: names in team colors, percents on the right, the player's own row on a panel in their team's color. A BSML list with
    /// list-style='Simple', and its own data source like <see cref="NameList"/>.
    /// </summary>
    internal sealed class ScoreList : TableView.IDataSource
    {
        private const string ScoreLabel = "BingoScore";
        /// <summary>Room for "100.00%", or a raw score on a map without a known maximum.</summary>
        private const float ScoreWidth = 20f;
        /// <summary>Keeps text off the panel's rounded edge.</summary>
        private const float Edge = 2f;

        private readonly CustomListTableData _list;
        private readonly int _visible;
        private readonly GameObject _scrollBar;
        private List<(string Name, string Score, bool Own, int? Team)> _rows = new List<(string, string, bool, int?)>();

        /// <param name="visible">How many rows show before the list scrolls: its visible-cells.</param>
        public ScoreList(CustomListTableData list, int visible)
        {
            _list = list;
            _visible = visible;
            list.TableView.selectionType = TableViewSelectionType.None;
            _scrollBar = NameList.MoveScrollBarIn(list.TableView);
            list.TableView.SetDataSource(this, true);
        }

        /// <summary>
        /// Shows a tile's scores. The list keeps its place while the room changes; <paramref name="fresh"/> is for a newly
        /// opened tile, and brings the player's own row into view.
        /// </summary>
        public void Set(RoomSnapshot room, TileDto tile, string me, bool fresh)
        {
            var scores = TileScores.Rows(room, tile);
            var rows = scores.Select(s => (NameText(s, s.PlayerId == me), ScoreFormat.Percent(s.Score, tile.MaxScore), s.PlayerId == me, s.Team)).ToList();
            if (rows.Count == 0) rows.Add(("<color=#9fb3c8>Unclaimed</color>", "", false, null));
            if (!fresh && rows.SequenceEqual(_rows)) return;

            _rows = rows;
            _scrollBar.SetActive(Scrolls);
            var table = _list.TableView;
            if (!fresh)
            {
                table.ReloadDataKeepingPosition();
                return;
            }
            table.ReloadData();
            int own = scores.FindIndex(s => s.PlayerId == me);
            table.ScrollToCellWithIdx(own < _visible ? 0 : own, own < _visible ? TableView.ScrollPositionType.Beginning : TableView.ScrollPositionType.Center, false);
        }

        private static string NameText(TileScoreRow row, bool own)
        {
            string name = TileDetailPanel.Plain(row.Name ?? "Someone");
            if (own) return name;   // white, since the panel behind it has the team's color
            string color = row.Team.HasValue ? TeamStyle.HexColor(row.Team.Value) : "#9fb3c8";
            return $"<color={color}>{name}</color>";
        }

        private bool Scrolls => _rows.Count > _visible;

        public float CellSize(int idx) => NameList.RowHeight;

        public int NumberOfCells() => _rows.Count;

        public TableCell CellForIdx(TableView tableView, int idx)
        {
            var cell = _list.GetSimpleTextTableCell();
            float right = Edge + (Scrolls ? NameList.ScrollBarRoom : 0f);
            NameList.StyleCell(cell, right + ScoreWidth);
            cell._text.richText = true;
            cell._text.margin += new Vector4(Edge, 0f, 0f, 0f);
            cell.text = _rows[idx].Name;
            RowHighlight.Set(cell._text.transform.parent, _rows[idx].Own, _rows[idx].Team, 0f, Scrolls ? NameList.ScrollBarRoom : 0f);

            // Cells are reused, so the score's label may already be there
            var existing = cell._text.transform.parent.Find(ScoreLabel);
            var score = existing != null ? existing.GetComponent<TextMeshProUGUI>() : NewScoreLabel(cell._text);
            score.margin = new Vector4(0f, 0f, right, 0f);
            score.text = _rows[idx].Score;
            return cell;
        }

        /// <summary>A label of our own in the cell, filling it like the name does.</summary>
        private static TextMeshProUGUI NewScoreLabel(TextMeshProUGUI name)
        {
            var label = new GameObject(ScoreLabel, typeof(RectTransform)) { layer = name.gameObject.layer }.AddComponent<CurvedTextMeshPro>();
            label.transform.SetParent(name.transform.parent, false);
            label.font = name.font;
            label.fontSharedMaterial = name.fontSharedMaterial;
            label.fontSize = name.fontSize;
            label.richText = false;
            label.raycastTarget = false;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Overflow;
            label.alignment = TextAlignmentOptions.Right;
            var rect = label.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return label;
        }
    }
}
