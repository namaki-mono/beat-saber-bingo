using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rules;
using BeatSaberBingo.UI;
using HMUI;
using UnityEngine;
using ImageResources = BeatSaberMarkupLanguage.Utilities.ImageResources;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// The whole board as small colored squares, beside the tile info during a song: the holder's team
    /// color, gray for nobody, and a white outline around the tile being played. Tiles
    /// others are playing shrink a little inside a glowing outline in their teams' colors.
    /// </summary>
    internal sealed class MiniGrid : MonoBehaviour
    {
        /// <summary>The grid's side in canvas units; the canvas is scaled to the size in meters.</summary>
        private const float Side = 100f;
        /// <summary>Between squares, as a part of a square. The outline takes half of it, so it never touches a neighbor.</summary>
        private const float Gap = 0.18f;
        private const float SquareAlpha = 0.85f;
        private static readonly Color Unclaimed = new Color(0.45f, 0.48f, 0.52f);

        /// <summary>A square inside a glowing outline, and the outline's thickness, as parts of a square; and its dimmest alpha.</summary>
        private const float PlayedSquare = 0.6f, GlowWidth = 0.22f, GlowLow = 0.4f;

        private readonly List<ImageView> _squares = new List<ImageView>();
        /// <summary>Each tile's teams playing it, as shown now, and their bars.</summary>
        private readonly Dictionary<int, (int[] Teams, List<ImageView> Bars)> _playing = new Dictionary<int, (int[], List<ImageView>)>();
        private float _square;
        private int _current;

        /// <summary>A grid for this board, centered on a point of the parent, with sides of this many meters.</summary>
        public static MiniGrid Create(Transform parent, int layer, Vector3 center, float meters, RoomSnapshot room, string me, int current)
        {
            var go = new GameObject("MiniGrid") { layer = layer };
            var canvas = go.AddComponent<Canvas>();   // gives the object its RectTransform
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2;
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.sizeDelta = new Vector2(Side, Side);
            rect.localPosition = center;
            rect.localScale = Vector3.one * (meters / Side);

            var grid = go.AddComponent<MiniGrid>();
            grid.Build(room.Board.Size, current);
            grid.Show(room, me);
            return grid;
        }

        private void Build(int size, int current)
        {
            float square = Side / (size + Gap * (size - 1));
            float step = square * (1f + Gap);
            _square = square;
            _current = current;
            for (int i = 0; i < size * size; i++)
            {
                // Row by row from the top left, like the board
                var center = new Vector2(-Side / 2f + square / 2f + i % size * step, Side / 2f - square / 2f - i / size * step);
                _squares.Add(AddImage("Square", center, new Vector2(square, square)));
                if (i == current) AddOutline(center, square, square * Gap / 2f);
            }
        }

        /// <summary>Four bars just outside the square.</summary>
        private void AddOutline(Vector2 center, float square, float thickness)
        {
            float offset = (square + thickness) / 2f;
            var across = new Vector2(square + 2f * thickness, thickness);
            var down = new Vector2(thickness, square);
            AddImage("Outline", center + Vector2.up * offset, across).color = Color.white;
            AddImage("Outline", center + Vector2.down * offset, across).color = Color.white;
            AddImage("Outline", center + Vector2.left * offset, down).color = Color.white;
            AddImage("Outline", center + Vector2.right * offset, down).color = Color.white;
        }

        private ImageView AddImage(string objectName, Vector2 center, Vector2 size)
        {
            var go = new GameObject(objectName) { layer = gameObject.layer };
            go.transform.SetParent(transform, false);
            var image = go.AddComponent<ImageView>();
            image.sprite = ImageResources.WhitePixel;
            image.material = ImageResources.NoGlowMat;
            image.raycastTarget = false;
            image.rectTransform.sizeDelta = size;
            image.rectTransform.anchoredPosition = center;
            return image;
        }

        public void Show(RoomSnapshot room, string me)
        {
            var board = room.Board;
            for (int i = 0; i < _squares.Count && i < board.Tiles.Count; i++)
            {
                int? team = board.Tiles[i].Team;
                // A canvas in a song gets its colors unconverted, so they came out pale (measured from screenshots).
                // Text needs one step more: TileHud.InSong.
                var color = (team.HasValue ? TeamStyle.Color(team.Value) : Unclaimed).linear;
                color.a = SquareAlpha;
                _squares[i].color = color;
                // The tile being played keeps its white outline; the text says who else is on it
                if (i != _current) ShowPlaying(i, PlayingNow.Teams(room, me, i));
            }
        }

        private void ShowPlaying(int tile, int[] teams)
        {
            bool known = _playing.TryGetValue(tile, out var shown);
            if (known ? shown.Teams.SequenceEqual(teams) : teams.Length == 0) return;
            if (known) foreach (var bar in shown.Bars) Destroy(bar.gameObject);
            _playing.Remove(tile);

            var square = _squares[tile].rectTransform;
            square.sizeDelta = Vector2.one * _square * (teams.Length > 0 ? PlayedSquare : 1f);
            if (teams.Length == 0) return;
            var bars = new List<ImageView>();
            foreach (var bar in OutlineSplit.Bars(_square * (1f + Gap), _square * (1f + Gap), _square * GlowWidth, teams.Length))
            {
                var image = AddImage("Playing", square.anchoredPosition + new Vector2(bar.X, bar.Y), new Vector2(bar.Width, bar.Height));
                image.color = TeamStyle.Color(teams[bar.Part]).linear;
                bars.Add(image);
            }
            _playing[tile] = (teams, bars);
        }

        private void Update()
        {
            if (_playing.Count == 0) return;
            float alpha = Mathf.Lerp(GlowLow, 1f, PlayingNow.Glow);
            foreach (var shown in _playing.Values)
                foreach (var bar in shown.Bars)
                {
                    var color = bar.color;
                    color.a = alpha;
                    bar.color = color;
                }
        }
    }
}
