using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using IPA.Utilities;
using UnityEngine.Networking;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// BeatSaver's file hosts. Addresses are built here from a map's hash, never taken from the server or anywhere
    /// else (DESIGN 7.5), so a server can't point players at other downloads.
    /// </summary>
    internal static class BeatSaverFiles
    {
        public static string ZipUrl(string hash) => $"https://r2cdn.beatsaver.com/{hash.ToLowerInvariant()}.zip";
        public static string CoverUrl(string hash) => $"https://cfcdn.beatsaver.com/{hash.ToLowerInvariant()}.jpg";
        public static string UserAgent => $"BeatSaberBingo/{Plugin.Metadata.HVersion}";
    }

    /// <summary>
    /// Downloads tiles' maps from BeatSaver into CustomLevels and waits for SongCore to load them (DESIGN 8.2), one at a
    /// time per map. Extraction follows BeatFisher's (and BetterSongSearch's) safety rules: root-level files only, a size
    /// cap, Info.dat required. Main thread only.
    /// </summary>
    internal sealed class MapDownloader
    {
        private const long MaxZipBytes = 100L * 1024 * 1024;
        private const long MaxExtractedBytes = 200L * 1024 * 1024;
        private static readonly TimeSpan SongCoreTimeout = TimeSpan.FromSeconds(60);

        private readonly Dictionary<string, float> _progress = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A download started, moved on, or ended (the map's hash).</summary>
        public event Action<string> Changed;

        private static string CustomLevelsPath => Path.Combine(UnityGame.InstallPath, "Beat Saber_Data", "CustomLevels");

        /// <summary>Progress 0..1 of a running download of this map, or null when none is running.</summary>
        public float? Progress(string hash) => hash != null && _progress.TryGetValue(hash, out var p) ? p : (float?)null;

        /// <summary>Downloads the tile's map unless it's installed or already downloading. Returns null when done, or what went wrong.</summary>
        public async Task<string> DownloadAsync(TileDto tile, CancellationToken token = default)
        {
            string hash = tile?.MapHash;
            if (!MapPool.IsValidHash(hash)) return "This tile's map can't be downloaded.";
            if (TileLauncher.FindLevel(tile) != null) return null;
            if (_progress.ContainsKey(hash)) return null;   // already on its way

            _progress[hash] = 0f;
            Changed?.Invoke(hash);
            try
            {
                byte[] zip = await DownloadBytes(BeatSaverFiles.ZipUrl(hash), p => SetProgress(hash, p * 0.8f), token);
                string folder = UniqueFolder(FolderName(tile));
                await Task.Run(() => Extract(zip, folder), token);
                SetProgress(hash, 0.9f);
                Plugin.Log.Info($"Downloaded {hash} to {folder}");

                await RefreshSongCore(token);
                if (TileLauncher.FindLevel(tile) == null)
                {
                    // BeatSaver served a map whose files don't hash to the tile's: don't leave it pretending to be the tile
                    Plugin.Log.Warn($"SongCore didn't load {hash} after downloading it.");
                    return "The download didn't match this tile's map.";
                }
                return null;
            }
            catch (OperationCanceledException)
            {
                return "Download cancelled.";
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Couldn't download {hash}: {e.Message}");
                return e is InvalidDataException ? "The downloaded map was broken." : "Couldn't download the map from BeatSaver.";
            }
            finally
            {
                _progress.Remove(hash);
                Changed?.Invoke(hash);
            }
        }

        private void SetProgress(string hash, float value)
        {
            _progress[hash] = value;
            Changed?.Invoke(hash);
        }

        /// <summary>"1a2b3 (Song - Mapper)", like BeatSaver's own downloads, or the hash when the names are unknown.</summary>
        private static string FolderName(TileDto tile)
        {
            string name = tile.SongName != null
                ? $"{tile.Key ?? tile.MapHash.Substring(0, 8)} ({tile.SongName} - {tile.Mapper ?? "unknown"})"
                : tile.MapHash;
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c.ToString(), "");
            name = name.Trim().TrimEnd('.');
            if (name.Length > 80) name = name.Substring(0, 80).TrimEnd();
            return name.Length == 0 ? tile.MapHash : name;
        }

        private static string UniqueFolder(string name)
        {
            string path = Path.Combine(CustomLevelsPath, name);
            for (int i = 1; Directory.Exists(path); i++) path = Path.Combine(CustomLevelsPath, $"{name} ({i})");
            return path;
        }

        private static async Task<byte[]> DownloadBytes(string url, Action<float> progress, CancellationToken token)
        {
            using (var request = UnityWebRequest.Get(url))
            {
                request.SetRequestHeader("User-Agent", BeatSaverFiles.UserAgent);
                request.timeout = 120;
                var operation = request.SendWebRequest();
                while (!operation.isDone)
                {
                    if (token.IsCancellationRequested)
                    {
                        request.Abort();
                        token.ThrowIfCancellationRequested();
                    }
                    if (request.downloadedBytes > (ulong)MaxZipBytes)
                    {
                        request.Abort();
                        throw new InvalidDataException("Map download is too large.");
                    }
                    progress(request.downloadProgress);
                    await Task.Delay(50);
                }
                if (request.result != UnityWebRequest.Result.Success)
                    throw new Exception($"GET {url} failed: {request.responseCode} {request.error}");
                return request.downloadHandler.data;
            }
        }

        private static void Extract(byte[] zipBytes, string folder)
        {
            using (var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
            {
                // Root-level files only: no folders, so no path can climb out of the map's folder
                var entries = archive.Entries
                    .Where(e => !string.IsNullOrEmpty(e.Name) && e.FullName == e.Name && e.Name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                    .ToList();

                if (!entries.Any(e => e.Name.Equals("info.dat", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Map zip has no Info.dat.");
                if (entries.Sum(e => e.Length) > MaxExtractedBytes)
                    throw new InvalidDataException("Map zip is too large.");

                Directory.CreateDirectory(folder);
                try
                {
                    foreach (var entry in entries)
                    {
                        using (var source = entry.Open())
                        using (var target = File.Create(Path.Combine(folder, entry.Name)))
                            source.CopyTo(target);
                    }
                }
                catch
                {
                    try { Directory.Delete(folder, recursive: true); } catch { /* best effort */ }
                    throw;
                }
            }
        }

        /// <summary>Asks SongCore to pick up new folders and waits for it to finish.</summary>
        private static async Task RefreshSongCore(CancellationToken token)
        {
            var loaded = new TaskCompletionSource<bool>();
            void OnLoaded(SongCore.Loader _, System.Collections.Concurrent.ConcurrentDictionary<string, BeatmapLevel> __) => loaded.TrySetResult(true);

            SongCore.Loader.SongsLoadedEvent += OnLoaded;
            try
            {
                // A refresh already running may have started before our folder existed: let it finish, then refresh again
                if (SongCore.Loader.AreSongsLoading)
                {
                    await WithTimeout(loaded.Task, token);
                    loaded = new TaskCompletionSource<bool>();
                }
                SongCore.Loader.Instance.RefreshSongs(fullRefresh: false);
                await WithTimeout(loaded.Task, token);
            }
            finally
            {
                SongCore.Loader.SongsLoadedEvent -= OnLoaded;
            }
        }

        private static async Task WithTimeout(Task task, CancellationToken token)
        {
            var finished = await Task.WhenAny(task, Task.Delay(SongCoreTimeout, token));
            token.ThrowIfCancellationRequested();
            if (finished != task) throw new TimeoutException("Timed out waiting for SongCore to load songs.");
        }
    }
}
