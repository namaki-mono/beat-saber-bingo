using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberPlaylistsLib;
using BeatSaberPlaylistsLib.Types;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// The only code that touches BeatSaberPlaylistsLib, which is optional. Its types appear only inside method bodies
    /// (never in fields or signatures), so this class loads fine without the library; <see cref="LocalPlaylists"/>
    /// calls it only once it knows the library is there.
    /// </summary>
    internal static class PlaylistsLibReader
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static List<PlaylistChoice> Read()
        {
            var choices = new List<PlaylistChoice>();
            foreach (var playlist in PlaylistManager.DefaultManager.GetAllPlaylists(true))
            {
                var usable = playlist.Where(s => MapPool.IsValidHash(s.Hash)).ToList();
                if (usable.Count == 0) continue;
                string title = string.IsNullOrWhiteSpace(playlist.Title) ? "Untitled" : playlist.Title;
                choices.Add(new PlaylistChoice(title, usable.Count, new SetMapPoolMessage
                {
                    Name = title,
                    // Its first MapPool.MaxEntries usable maps
                    Maps = usable.Take(MapPool.MaxEntries).Select(s => new MapPoolEntryDto
                    {
                        Hash = s.Hash.ToLowerInvariant(),
                        Difficulties = (s.Difficulties ?? new List<Difficulty>())
                            .Where(d => string.IsNullOrEmpty(d.Characteristic) || d.Characteristic.Equals("Standard", StringComparison.OrdinalIgnoreCase))
                            .Select(d => (MapDifficulty)(int)d.BeatmapDifficulty)   // same order as the game's enum
                            .Where(d => Enum.IsDefined(typeof(MapDifficulty), d))
                            .Distinct()
                            .ToList()
                    }).ToList()
                }));
            }
            return choices.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
