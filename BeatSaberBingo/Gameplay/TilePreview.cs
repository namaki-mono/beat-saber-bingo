using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// Plays a tile's song through the menu's music player (DESIGN 8.1): the whole song file from the point where its
    /// preview starts, until <see cref="Stop"/> or the end of the song, when the player goes back to the menu music by
    /// itself. Same player and volume as the game's song list. Main thread only.
    /// </summary>
    internal sealed class TilePreview : IDisposable
    {
        private readonly SongPreviewPlayer _player;
        private readonly BeatmapLevelsModel _levels;
        private readonly AudioClipAsyncLoader _audio;
        private readonly PerceivedLoudnessPerLevelModel _loudness;
        private CancellationTokenSource _loading;
        /// <summary>The clip we handed to the player, until we stop it.</summary>
        private AudioClip _clip;

        public TilePreview(SongPreviewPlayer player, BeatmapLevelsModel levels, AudioClipAsyncLoader audio, PerceivedLoudnessPerLevelModel loudness)
        {
            _player = player;
            _levels = levels;
            _audio = audio;
            _loudness = loudness;
        }

        /// <summary>Loads the level's song and crosses over to it. A later call or <see cref="Stop"/> wins over one still loading.</summary>
        public async void Play(BeatmapLevel level)
        {
            CancelLoading();
            var loading = _loading = new CancellationTokenSource();
            try
            {
                await PlayAsync(level, loading.Token);
            }
            catch (OperationCanceledException)
            {
                // Another tile, or the pop-up closed
            }
            catch (Exception e)
            {
                Plugin.Log.Warn($"Couldn't play the song of {level.levelID}: {e.Message}");
            }
        }

        private async Task PlayAsync(BeatmapLevel level, CancellationToken token)
        {
            var result = await _levels.LoadBeatmapLevelDataAsync(level.levelID, BeatmapLevelDataVersion.Original, token);
            token.ThrowIfCancellationRequested();
            // Only the data: isError is a field up to 1.40 and a property from 1.44, so reading it breaks one of them.
            if (result.beatmapLevelData == null) throw new Exception("its files didn't load.");

            var data = result.beatmapLevelData;
            var clip = await _audio.LoadSong(data);
            if (clip == null) throw new Exception("it has no song file.");
            if (token.IsCancellationRequested || _player == null)
            {
                _audio.UnloadSong(data);   // too late: nobody will play it
                return;
            }

            // Custom maps can give a start outside the song
            float start = level.previewStartTime;
            if (!(start >= 0f && start < clip.length)) start = 0f;
            _clip = clip;
            _player.CrossfadeTo(clip, _loudness.GetLoudnessCorrectionByLevelId(level.levelID), start, clip.length - start, () => _audio.UnloadSong(data));
            Plugin.Log.Debug($"Song preview: playing {level.songName} from {start:0.0} of {clip.length:0.0} s.");
        }

        /// <summary>Back to the menu music, unless it is already playing or nothing of ours is.</summary>
        public void Stop()
        {
            CancelLoading();
            var clip = _clip;
            _clip = null;
            if (clip == null || _player == null || _player.activeAudioClip != clip) return;
            _player.CrossfadeToDefault();
            Plugin.Log.Debug("Song preview: stopped.");
        }

        public void Dispose() => CancelLoading();

        private void CancelLoading()
        {
            _loading?.Cancel();
            _loading = null;
        }
    }
}
