using System;
using System.Collections.Generic;

namespace BeatSaberBingo.Core.Rules
{
    /// <summary>One straight piece of an outline: which part it belongs to, its center (y up) and its size.</summary>
    public readonly struct OutlineBar
    {
        public OutlineBar(int part, float x, float y, float width, float height)
        {
            Part = part;
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public int Part { get; }
        public float X { get; }
        public float Y { get; }
        public float Width { get; }
        public float Height { get; }
    }

    /// <summary>
    /// Shares a tile's outline between the teams playing it, in equal lengths clockwise from the middle of the top: two
    /// teams get the right and left halves, four get a corner each.
    /// </summary>
    public static class OutlineSplit
    {
        /// <summary>The most bars a split makes: the top in two halves, three more sides, and a cut per extra part.</summary>
        public static int MaxBars(int parts) => 4 + parts;

        /// <summary>Bars along the inside edge of a box centered on 0, 0. The top and bottom ones own the corners.</summary>
        public static List<OutlineBar> Bars(float width, float height, float thickness, int parts)
        {
            if (parts < 1) throw new ArgumentOutOfRangeException(nameof(parts));
            var bars = new List<OutlineBar>(MaxBars(parts));
            float share = 2f * (width + height) / parts;
            float[] sides = { width / 2f, height, width, height, width / 2f };
            float sideStart = 0f;
            for (int side = 0; side < sides.Length; side++)
            {
                float length = sides[side];
                for (int part = 0; part < parts; part++)
                {
                    // The stretch of this side that belongs to this part, measured from the side's own start
                    float from = Math.Max(0f, part * share - sideStart);
                    float to = part == parts - 1 ? length : Math.Min(length, (part + 1) * share - sideStart);
                    bool upright = side == 1 || side == 3;
                    if (upright)
                    {
                        from = Math.Max(from, thickness);
                        to = Math.Min(to, height - thickness);
                    }
                    if (to - from <= width * 0.0001f) continue;   // nothing, or a rounding crumb

                    float middle = (from + to) / 2f, size = to - from;
                    float right = (width - thickness) / 2f, top = (height - thickness) / 2f;
                    switch (side)
                    {
                        case 0: bars.Add(new OutlineBar(part, middle, top, size, thickness)); break;
                        case 1: bars.Add(new OutlineBar(part, right, height / 2f - middle, thickness, size)); break;
                        case 2: bars.Add(new OutlineBar(part, width / 2f - middle, -top, size, thickness)); break;
                        case 3: bars.Add(new OutlineBar(part, -right, middle - height / 2f, thickness, size)); break;
                        default: bars.Add(new OutlineBar(part, middle - width / 2f, top, size, thickness)); break;
                    }
                }
                sideStart += length;
            }
            return bars;
        }
    }
}
