using System;
using System.Collections.Generic;
using System.IO;
using BeatSaberBingo.Core.Protocol;
using IPA.Utilities;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>A playlist the host can pick, with how many of its maps a room could use.</summary>
    internal sealed class PlaylistChoice
    {
        public PlaylistChoice(string title, int usable, SetMapPoolMessage pool)
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Untitled" : title;
            Usable = usable;
            Pool = pool;
        }

        public string Title { get; }
        /// <summary>Entries with a map hash; maps known only by level id (some local maps) can't be used.</summary>
        public int Usable { get; }
        /// <summary>The message that makes this playlist the room's pool.</summary>
        public SetMapPoolMessage Pool { get; }
    }

    /// <summary>
    /// The player's own playlists, for playlist rooms (DESIGN 3.2). Only map hashes and highlighted Standard
    /// difficulties leave the game; the server never sees the files. BeatSaberPlaylistsLib is optional: without it
    /// there are no playlists, and rooms can only use BeatSaver.
    /// </summary>
    internal static class LocalPlaylists
    {
        private static bool? _available;

        /// <summary>Whether BeatSaberPlaylistsLib is installed and loads.</summary>
        public static bool Available => _available ?? (_available = DetectLibrary()).Value;

        /// <summary>
        /// The DLL must be in Libs and its main type must load: a plugin id alone can outlive the DLL. The file check
        /// comes first because asking for a missing assembly makes BSIPA log a Critical "No library ... found".
        /// </summary>
        private static bool DetectLibrary()
        {
            try
            {
                bool found = File.Exists(Path.Combine(UnityGame.LibraryPath, "BeatSaberPlaylistsLib.dll"))
                    && Type.GetType("BeatSaberPlaylistsLib.PlaylistManager, BeatSaberPlaylistsLib", false) != null;
                if (!found) Plugin.Log.Info("BeatSaberPlaylistsLib isn't installed, so rooms can only use BeatSaver.");
                return found;
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"BeatSaberPlaylistsLib couldn't be loaded: {e.Message}");
                return false;
            }
        }

        public static List<PlaylistChoice> All()
        {
            if (!Available) return new List<PlaylistChoice>();
            try
            {
                return PlaylistsLibReader.Read();
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Couldn't read playlists: {e.Message}");
                return new List<PlaylistChoice>();
            }
        }
    }
}
