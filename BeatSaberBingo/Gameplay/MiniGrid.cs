using System.Collections.Generic;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.UI;
using HMUI;
using UnityEngine;
using ImageResources = BeatSaberMarkupLanguage.Utilities.ImageResources;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// The whole board as small colored squares, beside the tile info during a song (DESIGN 8.2): the holder's team
    /// color, gray for nobody, and a white outline around the tile being played.
    /// </summary>
    internal sealed class MiniGrid : MonoBehaviour
    {
        /// <summary>The grid's side in canvas units; the canvas is scaled to the size in meters.</summary>
        private const float Side = 100f;
        /// <summary>Between squares, as a part of a square. The outline takes half of it, so it never touches a neighbor.</summary>
        private const float Gap = 0.18f;
        private const float SquareAlpha = 0.85f;
        private static readonly Color Unclaimed = new Color(0.45f, 0.48f, 0.52f);

        private readonly List<ImageView> _squares = new List<ImageView>();

        /// <summary>A grid for this board, centered on a point of the parent, with sides of this many meters.</summary>
        public static MiniGrid Create(Transform parent, int layer, Vector3 center, float meters, BoardDto board, int current)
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
            grid.Build(board.Size, current);
            grid.Show(board);
            return grid;
        }

        private void Build(int size, int current)
        {
            float square = Side / (size + Gap * (size - 1));
            float step = square * (1f + Gap);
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

        public void Show(BoardDto board)
        {
            for (int i = 0; i < _squares.Count && i < board.Tiles.Count; i++)
            {
                int? team = board.Tiles[i].Team;
                // A canvas in a song gets its colors unconverted, so they came out pale (measured from screenshots).
                // Text needs one step more: TileHud.InSong.
                var color = (team.HasValue ? TeamStyle.Color(team.Value) : Unclaimed).linear;
                color.a = SquareAlpha;
                _squares[i].color = color;
            }
        }
    }
}
