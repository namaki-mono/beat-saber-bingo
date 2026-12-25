using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberMarkupLanguage.Components;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// A scrolling list of player names in a BSML list with list-style='Simple'. It is the list's data source itself,
    /// because BSML's own turns word wrapping back on whenever it builds a cell.
    /// </summary>
    internal sealed class NameList : TableView.IDataSource
    {
        /// <summary>What an empty list, or an empty line of names, says.</summary>
        public const string Nobody = "Nobody";
        /// <summary>Matches the lists' cell-size in the views.</summary>
        internal const float RowHeight = 5.5f;
        private const float NameSize = 3.6f;
        /// <summary>BSML puts the scroll bar's 8-wide strip outside the list, over whatever is beside it; this moves it in.</summary>
        private const float ScrollBarShift = 5.5f;
        /// <summary>Space the names leave for the scroll bar while it shows.</summary>
        internal const float ScrollBarRoom = 4f;

        private readonly CustomListTableData _list;
        private readonly int _visible;
        private readonly GameObject _scrollBar;
        private List<string> _names = new List<string>();

        /// <param name="visible">How many names show before the list scrolls: its visible-cells.</param>
        public NameList(CustomListTableData list, int visible)
        {
            _list = list;
            _visible = visible;
            var table = list.TableView;
            table.selectionType = TableViewSelectionType.None;
            _scrollBar = MoveScrollBarIn(table);
            table.SetDataSource(this, true);
        }

        /// <summary>Moves the scroll bar from beside the list to over its right edge, and hides it until it is needed.</summary>
        internal static GameObject MoveScrollBarIn(TableView table)
        {
            var strip = (RectTransform)table._scrollView._verticalScrollIndicator.transform.parent;
            strip.offsetMin -= new Vector2(ScrollBarShift, 0f);
            strip.offsetMax -= new Vector2(ScrollBarShift, 0f);
            strip.gameObject.SetActive(false);
            return strip.gameObject;
        }

        /// <summary>A player as the lists show them.</summary>
        public static string NameText(PlayerDto p) => p.Connected ? p.Name : $"{p.Name} (away)";

        /// <summary>
        /// Snapshots come after every change in the room, so the list is left alone unless its names changed, and keeps its
        /// place when they did. <paramref name="fresh"/> is for a list about something else: it starts at the top.
        /// </summary>
        public void Set(List<string> names, bool fresh = false)
        {
            if (!fresh && names.SequenceEqual(_names)) return;
            _names = names;
            _scrollBar.SetActive(Scrolls);
            if (fresh) _list.TableView.ReloadData();
            else _list.TableView.ReloadDataKeepingPosition();
        }

        private bool Scrolls => _names.Count > _visible;

        public float CellSize(int idx) => RowHeight;

        /// <summary>An empty list still has one row, saying so.</summary>
        public int NumberOfCells() => Math.Max(1, _names.Count);

        public TableCell CellForIdx(TableView tableView, int idx)
        {
            var cell = _list.GetSimpleTextTableCell();
            StyleCell(cell, Scrolls ? ScrollBarRoom : 0f);
            // Names are shown as typed, never as markup. Our own gray is markup, since the cell may set its label's color.
            cell._text.richText = _names.Count == 0;
            cell.text = _names.Count == 0 ? $"<color=#9fb3c8>{Nobody}</color>" : _names[idx];
            return cell;
        }

        /// <summary>A left-aligned line of text filling the cell, with some room kept free on the right.</summary>
        internal static void StyleCell(SimpleTextTableCell cell, float rightRoom)
        {
            cell.gameObject.SetActive(true);   // TextMeshPro resets the alignment when it first wakes, so wake it before styling
            var text = cell._text;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            text.alignment = TextAlignmentOptions.Left;
            text.fontStyle = FontStyles.Normal;   // the game's cell is italic
            text.enableAutoSizing = false;
            text.fontSize = NameSize;
            text.margin = new Vector4(0f, 0f, rightRoom, 0f);
            // Names aren't clickable, so they shouldn't light up under the pointer; the list itself still scrolls
            foreach (var graphic in cell.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
            // Fill the cell, so names start at the list's left edge
            var rect = text.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }
    }
}
