using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rules;
using BeatSaberBingo.Gameplay;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.ViewControllers;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// The bingo board: each tile is a square in the holding team's color (neutral when unclaimed), with
    /// the cover inset at the top and the top score on the band below. Clicking a tile selects it and opens its details
    /// in a pop-up over the board. After a win, "Red Wins!" stands above the board; after a line win, a line in the team's
    /// color also runs through the winning tiles and the other tiles dim. Confetti goes up behind the board now and then.
    /// </summary>
    [ViewDefinition("BeatSaberBingo.UI.BoardView.bsml")]
    internal class BoardViewController : BSMLAutomaticViewController
    {
        private const int MaxCells = 49;
        private const float AreaWidth = 92f, AreaHeight = 76f;
        /// <summary>The gap between cells, with room for the selection outline.</summary>
        private const float Spacing = 1.6f;
        /// <summary>The frame around the cover (the cell's padding), the score band below it, and the outline.</summary>
        private const float Inset = 1f, BandHeight = 3.2f, OutlineWidth = 0.7f;
        /// <summary>The least space between a tile's score and its modifier.</summary>
        private const float TagGap = 0.8f;
        /// <summary>The "Red Wins!" row above the board, which takes its height from the grid; matches BoardView.bsml.</summary>
        private const float BannerHeight = 14f;
        /// <summary>The winning line's thickness and how far it passes the end tiles' centers (both in cells), and its dark edge.</summary>
        private const float LineWidth = 0.18f, LineOverhang = 0.35f, LineEdge = 0.4f;
        /// <summary>Seconds for the banner to pop in and for the line to draw itself.</summary>
        private const float BannerTime = 0.4f, LineTime = 0.6f;
        /// <summary>
        /// Seconds for a taken tile's pop, how far its edges move out at most (less than <see cref="Spacing"/>, so it
        /// never covers its neighbors), and the most it grows.
        /// </summary>
        private const float PopTime = 0.4f, PopReach = 1.3f, PopGrowth = 0.2f;
        /// <summary>
        /// The glowing outline of a tile being played: how far it pokes out (neighbors share <see cref="Spacing"/>), how thick it
        /// is, and how bright it stays at its dimmest. The rest of the gap to the tile is dark, so red shows on red.
        /// </summary>
        private const float GlowReach = 0.78f, GlowWidth = 0.55f, GlowLow = 0.15f;
        /// <summary>White, since yellow would look like Yellow playing the tile.</summary>
        private static readonly Color Selected = Color.white;
        private static readonly Color Modified = new Color(1f, 0.82f, 0.25f);
        private static readonly Color MissingCover = new Color(0.22f, 0.26f, 0.32f);
        private static readonly Color Unclaimed = new Color(0.09f, 0.11f, 0.14f);
        private static readonly Color OnTeamColor = new Color(0.05f, 0.07f, 0.09f);

        private readonly List<TileCell> _cells = Enumerable.Range(0, MaxCells).Select(i => new TileCell(i)).ToList();
        private BingoClient _client;
        private CoverCache _covers;
        private TilePreview _preview;
        /// <summary>The song was asked for since the pop-up opened, so it has to stop when the pop-up closes.</summary>
        private bool _songRequested;
        private bool _parsed;
        /// <summary>The pop-up was asked for while this view was off screen (a run ended): open it on activation.</summary>
        private bool _openWhenShown;
        private ImageView _lineEdge, _line;
        private WinConfetti _confetti;
        /// <summary>The winning line's full length, or 0 for none.</summary>
        private float _lineLength;
        /// <summary>The game whose win was already animated, so later refreshes don't play it again.</summary>
        private string _celebrated;
        /// <summary>When the win animation started, or null when none is running.</summary>
        private float? _winStart;
        /// <summary>Each tile's holder as the player last saw it, and the game that was; a difference makes the tile pop.</summary>
        private int?[] _seenTeams = new int?[0];
        private string _seenGame;

#pragma warning disable CS0649 // assigned by BSML
        [UIComponent("grid")] private GridLayoutGroup _grid;
        [UIComponent("win-row")] private RectTransform _winRow;
        [UIComponent("win-panel")] private RectTransform _winPanel;
        [UIComponent("win-text")] private TextMeshProUGUI _winText;
        [UIComponent("tile-modal")] private ModalView _tileModal;
        [UIParams] private BeatSaberMarkupLanguage.Parser.BSMLParserParams _params;
#pragma warning restore CS0649

        [UIValue("cells")] private List<object> Cells => _cells.Cast<object>().ToList();

        /// <summary>The selected tile's details, shown in the pop-up over the board.</summary>
        [UIValue("detail")] public TileDetailPanel Detail { get; private set; }

        /// <summary>The selected tile's index, or -1.</summary>
        public int SelectedTile { get; private set; } = -1;

        public void Setup(BingoClient client, CoverCache covers, MapDownloader downloader, TilePreview preview)
        {
            _client = client;
            _covers = covers;
            _preview = preview;
            Detail = new TileDetailPanel(client, covers, downloader);
            Detail.CloseClicked += ClosePopup;
            foreach (var cell in _cells) cell.Clicked = OnTileClicked;
        }

        [UIAction("#post-parse")]
        private void PostParse()
        {
            foreach (var cell in _cells) cell.PostParse();
            Detail.PostParse();
            _grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            _lineEdge = CreateLine("WinLineEdge");
            _line = CreateLine("WinLine");
            _lineEdge.color = OnTeamColor;
            _confetti = WinConfetti.Create(transform, gameObject.layer);
            _parsed = true;
            Refresh();
        }

        protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
        {
            base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
            UiLayout.CloseModal(_tileModal);
            if (_openWhenShown) OpenPopup();
            Celebrate();   // a win that came while the board was off screen (during a song)
        }

        protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
        {
            base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
            StopSong();
            // Play or a screen change deactivates the view, maybe mid-animation: that would strand the pop-up
            UiLayout.CloseModal(_tileModal);
            // A pending open belongs to this showing only; the flow asks again after a run (once the song is over)
            if (removedFromHierarchy) _openWhenShown = false;
        }

        private void OnTileClicked(int tile)
        {
            Select(tile, open: true);
            PlaySongIfOpen(tile);
        }

        /// <summary>
        /// Plays the tile's song if its pop-up is open and its map is installed: on a click, and when its download ends. Not
        /// when the pop-up comes back after a run.
        /// </summary>
        public void PlaySongIfOpen(int tile)
        {
            var tiles = _client?.Room?.Board?.Tiles;
            if (!isActivated || tile != SelectedTile || tiles == null || tile < 0 || tile >= tiles.Count || !_tileModal.isShown) return;
            var level = TileLauncher.FindLevel(tiles[tile]);
            if (level == null) return;
            _songRequested = true;
            _preview.Play(level);
        }

        private void StopSong()
        {
            if (!_songRequested) return;
            _songRequested = false;
            _preview.Stop();
        }

        /// <summary>Selects a tile; with <paramref name="open"/>, also shows its details over the board.</summary>
        public void Select(int tile, bool open)
        {
            SelectedTile = tile;
            Refresh();
            Detail.Show(tile);
            if (open) OpenPopup();
        }

        private void OpenPopup()
        {
            if (!isActivated || !_parsed)
            {
                _openWhenShown = true;
                return;
            }
            _openWhenShown = false;
            _params.EmitEvent("show-tile");
            Detail.Refresh();   // texts can only be measured once they have been on screen
        }

        private void ClosePopup()
        {
            _openWhenShown = false;
            _params?.EmitEvent("hide-tile");
        }

        public void Refresh()
        {
            var board = _client?.Room?.Board;
            if (!_parsed || board == null) return;

            int size = board.Size;
            if (SelectedTile < 0 || SelectedTile >= board.Tiles.Count) SelectedTile = board.Tiles.Count / 2;   // the center tile

            // Cells sized to the board: a frame Inset wide around the cover, plus the score band below it
            float gaps = Spacing * (size - 1);
            int? winner = _client.Room.Result?.WinningTeam;
            float areaHeight = winner.HasValue ? AreaHeight - BannerHeight : AreaHeight;
            float cell = Mathf.Min((AreaWidth - gaps) / size, (areaHeight - gaps) / size - (BandHeight - Inset));
            cell = Mathf.Min(cell, 20f);
            _grid.constraintCount = size;
            _grid.cellSize = new Vector2(cell, cell + BandHeight - Inset);
            _grid.spacing = new Vector2(Spacing, Spacing);

            var line = _client.Room.Result?.Line?.Tiles;
            for (int i = 0; i < _cells.Count; i++)
            {
                if (i >= board.Tiles.Count)
                {
                    _cells[i].Hide();
                    continue;
                }
                var tile = board.Tiles[i];
                bool dim = line != null && !line.Contains(i);
                _cells[i].Show(cell - 2 * Inset, tile, _covers.Get(tile), i == SelectedTile, dim);
                _cells[i].ShowPlaying(PlayingNow.Teams(_client.Room, _client.PlayerId, i), _grid.cellSize);
            }

            ShowWin(winner, line, size);
            Celebrate();
        }

        // ---- The win ----

        /// <summary>Sets up the banner and the line for the current result, or hides them without a winner.</summary>
        private void ShowWin(int? winner, List<int> tiles, int size)
        {
            _winRow.gameObject.SetActive(winner.HasValue);
            bool hasLine = winner.HasValue && tiles != null && tiles.Count > 1;
            _line.gameObject.SetActive(hasLine);
            _lineEdge.gameObject.SetActive(hasLine);
            _lineLength = 0f;
            if (!winner.HasValue)
            {
                _winStart = null;
                return;
            }

            var color = TeamStyle.Color(winner.Value);
            _winText.text = $"{TeamStyle.Name(winner.Value)} Wins!";
            _winText.color = color;
            if (hasLine)
            {
                // The tiles come in order from one end to the other. Their places are worked out here rather than read
                // from the cells, since the grid hasn't laid out its new size yet.
                Vector2 first = CellCenter(tiles[0], size), last = CellCenter(tiles[tiles.Count - 1], size);
                Vector2 step = (last - first) / (tiles.Count - 1);
                Vector2 start = first - step * LineOverhang, end = last + step * LineOverhang;
                _lineLength = (end - start).magnitude;
                _line.color = color;
                var turn = Quaternion.Euler(0f, 0f, Mathf.Atan2(step.y, step.x) * Mathf.Rad2Deg);
                _line.rectTransform.anchoredPosition = start;
                _lineEdge.rectTransform.anchoredPosition = start - step.normalized * LineEdge;
                _line.rectTransform.localRotation = _lineEdge.rectTransform.localRotation = turn;
            }
            ApplyWinProgress();
        }

        /// <summary>A tile's center, measured from the grid's center.</summary>
        private Vector2 CellCenter(int tile, int size)
        {
            Vector2 pitch = _grid.cellSize + _grid.spacing;
            float middle = (size - 1) / 2f;
            return new Vector2((tile % size - middle) * pitch.x, (middle - tile / size) * pitch.y);
        }

        /// <summary>Plays the win animation once per game, as soon as the board is on screen.</summary>
        private void Celebrate()
        {
            var room = _client?.Room;
            if (!_parsed || !isActivated || room?.Board == null || room.Result?.WinningTeam == null) return;
            string game = GameKey(room);
            if (game == _celebrated) return;
            _celebrated = game;
            ClosePopup();   // it covers most of the board
            _winStart = Time.unscaledTime;
            ApplyWinProgress();
        }

        /// <summary>Tells one game from the next, also in the same room.</summary>
        private static string GameKey(RoomSnapshot room) => $"{room.Code} {room.StartedAt?.Ticks}";

        private void Update()
        {
            if (_songRequested && !_tileModal.isShown) StopSong();   // however the pop-up closed
            if (_winStart.HasValue) ApplyWinProgress();
            PopTakenTiles();
            float glow = Mathf.Lerp(GlowLow, 1f, PlayingNow.Glow);
            foreach (var cell in _cells) cell.Animate(glow);
            int? winner = _client?.Room?.Result?.WinningTeam;
            if (_confetti != null) _confetti.Run(winner.HasValue ? TeamStyle.Color(winner.Value) : (Color?)null, hold: !BoardIsClear);
        }

        /// <summary>
        /// The board is on screen with nothing over it. The modal's object stays active until its closing animation ends.
        /// </summary>
        private bool BoardIsClear => isActivated && !isInTransition && !_openWhenShown && !_tileModal.gameObject.activeSelf;

        /// <summary>
        /// Pops the tiles that changed hands since the player last saw the board. Changes during a song or behind the
        /// pop-up wait until the board is clear: the player's own claim always arrives while the pop-up is open.
        /// </summary>
        private void PopTakenTiles()
        {
            var room = _client?.Room;
            if (!_parsed || room?.Board == null) return;
            var tiles = room.Board.Tiles;
            string game = GameKey(room);
            if (game != _seenGame || tiles.Count != _seenTeams.Length)
            {
                // A board the player hasn't seen yet: nothing on it is news
                _seenGame = game;
                _seenTeams = tiles.Select(t => t.Team).ToArray();
                return;
            }
            if (!BoardIsClear) return;

            float growth = Mathf.Min(PopGrowth, 2 * PopReach / _grid.cellSize.y);
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i].Team == _seenTeams[i]) continue;
                _seenTeams[i] = tiles[i].Team;
                if (tiles[i].Team.HasValue) _cells[i].Pop(growth);
            }
        }

        /// <summary>Puts the banner and the line where the animation is now, or at their final state without one.</summary>
        private void ApplyWinProgress()
        {
            float elapsed = _winStart.HasValue ? Time.unscaledTime - _winStart.Value : float.MaxValue;
            if (elapsed >= Mathf.Max(BannerTime, LineTime)) _winStart = null;

            // Ease out past full size and settle back
            float t = Mathf.Clamp01(elapsed / BannerTime) - 1f;
            float pop = 1f + 2.7f * t * t * t + 1.7f * t * t;
            _winPanel.localScale = Vector3.one * Mathf.LerpUnclamped(0.6f, 1f, pop);

            float length = _lineLength * Mathf.SmoothStep(0f, 1f, elapsed / LineTime);
            float width = LineWidth * _grid.cellSize.x;
            _line.rectTransform.sizeDelta = new Vector2(length, width);
            _lineEdge.rectTransform.sizeDelta = new Vector2(length + 2 * LineEdge, width + 2 * LineEdge);
        }

        /// <summary>
        /// A bar over the tiles that grows from its left end. Its long side is its own x axis, the one ImageView splits
        /// to follow the curved screen.
        /// </summary>
        private ImageView CreateLine(string name)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = _grid.gameObject.layer };
            go.SetActive(false);
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            var image = go.AddComponent<ImageView>();
            image.material = _cells[0].FrameMaterial;
            image.sprite = BeatSaberMarkupLanguage.Utilities.ImageResources.WhitePixel;
            image.raycastTarget = false;   // the tiles under it stay clickable
            var rect = image.rectTransform;
            rect.SetParent(_grid.transform, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            return image;
        }

        /// <summary>
        /// A tile's modifiers on the board: the first one's two letters and how many more ("FS+2"), or null for none.
        /// Every tag side by side ran into the score (user, 2026-12-14); the pop-up names them all.
        /// </summary>
        public static string ModifierTags(System.Collections.Generic.IReadOnlyList<Core.Maps.GameModifier> modifiers)
        {
            if (modifiers == null || modifiers.Count == 0) return null;
            string first = ModifierTag(modifiers[0]);
            return modifiers.Count > 1 ? $"{first}+{modifiers.Count - 1}" : first;
        }

        /// <summary>Two letters for a modifier, or null for none.</summary>
        public static string ModifierTag(Core.Maps.GameModifier modifier)
        {
            switch (modifier)
            {
                case Core.Maps.GameModifier.FasterSong: return "FS";
                case Core.Maps.GameModifier.SuperFastSong: return "SF";
                case Core.Maps.GameModifier.SlowerSong: return "SS";
                case Core.Maps.GameModifier.GhostNotes: return "GN";
                case Core.Maps.GameModifier.DisappearingArrows: return "DA";
                case Core.Maps.GameModifier.SmallNotes: return "SN";
                case Core.Maps.GameModifier.ProMode: return "PM";
                default: return null;
            }
        }

        private sealed class TileCell
        {
            private readonly int _index;

#pragma warning disable CS0649 // assigned by BSML
            [UIComponent("cell")] private RectTransform _cell;
            [UIComponent("outline")] private ImageView _outline;
            [UIComponent("frame")] private ImageView _frame;
            [UIComponent("cover")] private ClickableImage _cover;
            [UIComponent("label-row")] private LayoutElement _labelRow;
            [UIComponent("label")] private TextMeshProUGUI _label;
            [UIComponent("modifier")] private TextMeshProUGUI _modifier;
#pragma warning restore CS0649

            /// <summary>When the pop started, or null when none is running, and how much the cell grows in it.</summary>
            private float? _popStart;
            private float _popGrowth;

            /// <summary>The glowing outline's bars, made when first needed, and the teams they show now.</summary>
            private readonly List<ImageView> _bars = new List<ImageView>();
            private int[] _playing = new int[0];
            private Vector2 _playingSize;
            private bool _selected;

            public TileCell(int index) { _index = index; }

            public Action<int> Clicked;

            public Material FrameMaterial => _frame.material;

            [UIAction("clicked")] private void OnClicked() => Clicked?.Invoke(_index);

            public void PostParse()
            {
                _label.richText = true;   // only our own markup: scores and underlines
                foreach (var text in new[] { _label, _modifier })
                {
                    text.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                    Stretch(text.rectTransform, 0f);
                }
                // The outline pokes out around the cell (it shows on the selected tile only); the frame fills the cell
                Stretch(_outline.rectTransform, OutlineWidth);
                Stretch(_frame.rectTransform, 0f);
                _outline.sprite = _frame.sprite = BeatSaberMarkupLanguage.Utilities.ImageResources.WhitePixel;
                _outline.raycastTarget = _frame.raycastTarget = false;
                _outline.color = Selected;
            }

            private static void Stretch(RectTransform rect, float outside)
            {
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(2 * outside, 2 * outside);
            }

            public void Hide()
            {
                if (_cell == null) return;
                _popStart = null;
                _cell.localScale = Vector3.one;
                _cell.gameObject.SetActive(false);
            }

            /// <summary>
            /// An outline in the colors of the teams playing this tile, shared evenly. It takes the place of the selection's,
            /// whose layer becomes the dark edge under it.
            /// </summary>
            public void ShowPlaying(int[] teams, Vector2 cellSize)
            {
                if (_cell == null) return;
                bool on = teams.Length > 0;
                _outline.gameObject.SetActive(on || _selected);
                _outline.color = on ? OnTeamColor : Selected;
                if (teams.SequenceEqual(_playing) && cellSize == _playingSize) return;
                _playing = teams;
                _playingSize = cellSize;

                Stretch(_outline.rectTransform, on ? GlowReach : OutlineWidth);
                Vector2 box = cellSize + 2 * GlowReach * Vector2.one;
                var bars = on ? OutlineSplit.Bars(box.x, box.y, GlowWidth, teams.Length) : new List<OutlineBar>();
                while (_bars.Count < bars.Count) _bars.Add(CreateBar());
                for (int i = 0; i < _bars.Count; i++)
                {
                    _bars[i].gameObject.SetActive(i < bars.Count);
                    if (i >= bars.Count) continue;
                    _bars[i].rectTransform.anchoredPosition = new Vector2(bars[i].X, bars[i].Y);
                    _bars[i].rectTransform.sizeDelta = new Vector2(bars[i].Width, bars[i].Height);
                    _bars[i].color = TeamStyle.Color(teams[bars[i].Part]);
                }
            }

            private ImageView CreateBar()
            {
                var go = new GameObject("PlayingBar", typeof(RectTransform)) { layer = _cell.gameObject.layer };
                go.AddComponent<LayoutElement>().ignoreLayout = true;
                var image = go.AddComponent<ImageView>();
                image.material = _frame.material;
                image.sprite = BeatSaberMarkupLanguage.Utilities.ImageResources.WhitePixel;
                image.raycastTarget = false;
                var rect = image.rectTransform;
                rect.SetParent(_cell, false);
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
                return image;
            }

            /// <summary>Grows the cell and shrinks it back, once.</summary>
            public void Pop(float growth)
            {
                _popStart = Time.unscaledTime;
                _popGrowth = growth;
            }

            /// <summary>Moves a running pop along and sets the outline's glow; called every frame.</summary>
            public void Animate(float glow)
            {
                if (_playing.Length > 0)
                {
                    foreach (var bar in _bars)
                    {
                        var color = bar.color;
                        color.a = glow;
                        bar.color = color;
                    }
                }
                if (!_popStart.HasValue) return;
                float t = (Time.unscaledTime - _popStart.Value) / PopTime;
                if (t >= 1f) _popStart = null;
                float bump = t < 1f ? Mathf.Sin(t * Mathf.PI) : 0f;
                _cell.localScale = Vector3.one * (1f + _popGrowth * bump);
            }

            public void Show(float coverSize, TileDto tile, Sprite cover, bool selected, bool dim)
            {
                if (_cell == null) return;
                _cell.gameObject.SetActive(true);

                var layout = _cover.GetComponent<LayoutElement>() ?? _cover.gameObject.AddComponent<LayoutElement>();
                layout.preferredWidth = layout.preferredHeight = layout.minWidth = layout.minHeight = coverSize;
                _labelRow.preferredWidth = coverSize;

                bool held = tile.Team.HasValue;
                Color frame = held ? TeamStyle.Color(tile.Team.Value) : Unclaimed;
                Color art = cover != null ? Color.white : MissingCover;
                _cover.sprite = cover != null ? cover : BeatSaberMarkupLanguage.Utilities.ImageResources.WhitePixel;
                if (dim)
                {
                    frame = Color.Lerp(frame, Color.black, 0.6f);
                    art = Color.Lerp(art, Color.black, 0.6f);
                }
                _frame.color = frame;
                // Set the image's own color too: ClickableImage applies DefaultColor only on its next hover change
                _cover.DefaultColor = art;
                _cover.HighlightColor = Color.Lerp(art, Color.white, 0.35f);
                _cover.color = art;
                _selected = selected;   // ShowPlaying draws the outline

                // On a team's color the score reads best in near-black; an unclaimed tile has none.
                // A modifier shows as a short tag on the right (yellow on the neutral frame), so players can spot them
                // across the board.
                string text = held ? Core.Maps.ScoreFormat.Short(tile.TopScore, tile.MaxScore) : "";
                string tag = ModifierTags(tile.Modifiers);
                _modifier.text = tag ?? "";
                _label.text = selected && held ? $"<u>{text}</u>" : text;
                // Dimmed frames are dark, so their score goes light; the line's tiles keep the near-black ink
                Color ink = held && !dim ? OnTeamColor : Color.white;
                if (dim) ink.a = 0.6f;
                _label.color = ink;
                Color tagInk = held ? ink : Modified;
                tagInk.a = ink.a;
                _modifier.color = tagInk;
                // The texts line up with the cover's edges. A percent with a modifier ("107.2% FS") is wider than a small
                // cell: use the frame's width too, then shrink both rather than let them meet or run into the next tile
                float size = coverSize < 9f ? 2.6f : 3f;
                _label.fontSize = _modifier.fontSize = size;
                float width = _label.GetPreferredValues(_label.text).x;
                if (tag != null) width += TagGap + _modifier.GetPreferredValues(tag).x;
                float outside = width > coverSize ? Inset - 0.3f : 0f;
                float room = coverSize + 2 * outside;
                if (width > room) _label.fontSize = _modifier.fontSize = Mathf.Max(1.6f, size * room / width);
                Stretch(_label.rectTransform, outside);
                Stretch(_modifier.rectTransform, outside);
            }
        }
    }
}
