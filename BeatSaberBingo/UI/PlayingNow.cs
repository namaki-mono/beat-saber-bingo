using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Core.Protocol;
using UnityEngine;

namespace BeatSaberBingo.UI
{
    /// <summary>Who is playing a tile right now, as far as the server lets this player know, and how it glows.</summary>
    internal static class PlayingNow
    {
        /// <summary>Seconds for an outline to dim and light up again.</summary>
        private const float Cycle = 3f;

        /// <summary>The players on a tile, by team, without the player reading this.</summary>
        public static List<PlayerDto> Others(RoomSnapshot room, string me, int tile) =>
            room.Players.Where(p => p.Playing == tile && p.Team.HasValue && p.Id != me).OrderBy(p => p.Team.Value).ToList();

        /// <summary>The teams those players are on, in order.</summary>
        public static int[] Teams(RoomSnapshot room, string me, int tile) =>
            Others(room, me, tile).Select(p => p.Team.Value).Distinct().ToArray();

        /// <summary>"Alice, Bob +2": the first few names, and how many more.</summary>
        public static string Names(List<PlayerDto> players, int most, Func<PlayerDto, string> format)
        {
            string text = string.Join(", ", players.Take(most).Select(format));
            return players.Count > most ? $"{text} +{players.Count - most}" : text;
        }

        /// <summary>How bright the outlines are now, 0 to 1. The same everywhere, so all of them glow together.</summary>
        public static float Glow => 0.5f - 0.5f * Mathf.Cos(Time.unscaledTime / Cycle * 2f * Mathf.PI);
    }
}
