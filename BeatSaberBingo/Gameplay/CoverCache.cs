using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using UnityEngine;
using UnityEngine.Networking;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// Cover art for the board's maps, loaded once per map: from the installed level, or from BeatSaver's cover host
    /// for maps not downloaded yet. Main thread only.
    /// </summary>
    internal sealed class CoverCache
    {
        private const long MaxCoverBytes = 4 * 1024 * 1024;

        private readonly Dictionary<string, Sprite> _covers = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _loading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Maps whose BeatSaver cover failed, so the board doesn't keep asking.</summary>
        private readonly HashSet<string> _failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A cover finished loading (the map's hash).</summary>
        public event Action<string> Loaded;

        /// <summary>The cover if it's loaded; otherwise starts loading it and returns null.</summary>
        public Sprite Get(TileDto tile)
        {
            if (tile?.MapHash == null) return null;
            if (_covers.TryGetValue(tile.MapHash, out var sprite)) return sprite;
            if (_loading.Add(tile.MapHash)) Load(tile);
            return null;
        }

        private async void Load(TileDto tile)
        {
            string hash = tile.MapHash;
            try
            {
                Sprite sprite = null;
                var level = TileLauncher.FindLevel(tile);
                if (level?.previewMediaData != null) sprite = await level.previewMediaData.GetCoverSpriteAsync();
                else if (MapPool.IsValidHash(hash) && !_failed.Contains(hash)) sprite = await Download(hash);

                if (sprite == null) return;
                _covers[hash] = sprite;
                Loaded?.Invoke(hash);
            }
            catch (Exception e)
            {
                _failed.Add(hash);
                Plugin.Log.Info($"No cover for {hash}: {e.Message}");
            }
            finally
            {
                _loading.Remove(hash);
            }
        }

        private static async Task<Sprite> Download(string hash)
        {
            using (var request = UnityWebRequestTexture.GetTexture(BeatSaverFiles.CoverUrl(hash), nonReadable: true))
            {
                request.SetRequestHeader("User-Agent", BeatSaverFiles.UserAgent);
                request.timeout = 15;
                var operation = request.SendWebRequest();
                while (!operation.isDone)
                {
                    if (request.downloadedBytes > (ulong)MaxCoverBytes) { request.Abort(); throw new Exception("cover too large"); }
                    await Task.Delay(50);
                }
                if (request.result != UnityWebRequest.Result.Success) throw new Exception($"{request.responseCode} {request.error}");

                var texture = DownloadHandlerTexture.GetContent(request);
                return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
            }
        }
    }
}
