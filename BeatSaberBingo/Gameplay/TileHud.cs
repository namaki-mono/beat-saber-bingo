using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberBingo.Configuration;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Networking;
using BeatSaberBingo.UI;
using BeatSaberMarkupLanguage;
using TMPro;
using UnityEngine;
using Zenject;

namespace BeatSaberBingo.Gameplay
{
    /// <summary>
    /// The tile's state during a bingo song: who holds it and the score to beat, who else is playing it, and under
    /// that a notice when the tile changes, with the whole board as a small grid on the left (<see cref="MiniGrid"/>). Fixed in the world where the player chose (<see cref="TileInfoPlacement"/>), never attached
    /// to the head. Created per song by PlayerInstaller, only for bingo runs.
    /// </summary>
    internal sealed class TileHud : MonoBehaviour
    {
        private const int UiLayer = 5;
        /// <summary>Where the text faces: about a standing player's head.</summary>
        private static readonly Vector3 Head = new Vector3(0f, 1.6f, 0f);
        /// <summary>Font sizes per meter of distance, so the text looks equally big in every placement.</summary>
        private const float HolderSize = 0.34f, NoticeSize = 0.27f;
        /// <summary>
        /// Meters per meter of distance: the grid's side, the space beside it, and the width of typical text, which
        /// centers grid and text together on the placement.
        /// </summary>
        private const float GridSide = 0.085f, GridSpace = 0.02f, TypicalText = 0.165f;
        private const float HolderAlpha = 0.75f, NoticeAlpha = 0.9f;
        private const float FadeIn = 0.25f, Hold = 5f, FadeOut = 0.6f, Pulse = 0.4f;
        private const int LongestName = 14;
        /// <summary>Names on the "Also playing" line before it counts the rest.</summary>
        private const int MostNames = 2;

        private static Material _noGlow;

        private BingoClient _client;
        private BingoRun _run;
        private PluginConfig _config;

        private TextMeshPro _holder, _also, _notice;
        private MiniGrid _grid;
        /// <summary>The height of the line under the holder, and of the one below that.</summary>
        private float _secondY, _thirdY;
        private float _textX, _rise;
        private float _pulseTime = float.MaxValue, _noticeTime = float.MaxValue;
        /// <summary>The game ended: its notice stays up and nothing replaces it.</summary>
        private bool _over;

        [Inject]
        public void Construct(BingoClient client, BingoRun run, PluginConfig config)
        {
            _client = client;
            _run = run;
            _config = config;
        }

        private void Start()
        {
            transform.position = Position(_config.TileInfo);
            transform.rotation = Quaternion.LookRotation(transform.position - Head);
            float distance = Vector3.Distance(transform.position, Head);

            _holder = CreateText("Holder", HolderSize * distance);
            _also = CreateText("Also", NoticeSize * distance);
            _notice = CreateText("Notice", NoticeSize * distance);
            if (_holder == null || _also == null || _notice == null) { enabled = false; return; }
            // A TextMeshPro font size of 10 is one meter
            _secondY = -0.125f * HolderSize * distance;
            _thirdY = _secondY - 0.125f * NoticeSize * distance;
            // At the sides the third line would hang low, so everything moves up. Not above the lanes, where a chat panel
            // may be, nor in front of the platform, where the energy bar is
            if (_config.TileInfo == TileInfoPlacement.Left || _config.TileInfo == TileInfoPlacement.Right)
                transform.position += transform.up * (_secondY - _thirdY);
            _rise = 0.03f * NoticeSize * distance;
            float left = -(GridSide + GridSpace + TypicalText) / 2f * distance;
            _textX = left + (GridSide + GridSpace) * distance;
            _holder.transform.localPosition = new Vector3(_textX, 0f, 0f);
            _holder.alpha = HolderAlpha;
            _also.transform.localPosition = new Vector3(_textX, _secondY, 0f);
            _also.alpha = HolderAlpha;
            _notice.alpha = 0f;
            if (_run.InSameGame(_client.Room))
                _grid = MiniGrid.Create(transform, UiLayer, new Vector3(left + GridSide / 2f * distance, _secondY / 2f, 0f),
                    GridSide * distance, _client.Room, _client.PlayerId, _run.Tile);

            _client.RoomChanged += OnRoomChanged;
            _client.LeftRoom += OnLeftRoom;
            _holder.text = HolderText();
            _also.text = AlsoText();
            CheckGameOver();   // it may have ended while the song loaded
        }

        private void OnDestroy()
        {
            if (_client == null) return;
            _client.RoomChanged -= OnRoomChanged;
            _client.LeftRoom -= OnLeftRoom;
        }

        private static Vector3 Position(TileInfoPlacement placement)
        {
            switch (placement)
            {
                case TileInfoPlacement.Bottom: return new Vector3(0f, 0.1f, 2.8f);
                case TileInfoPlacement.Left: return new Vector3(-2.9f, 0.3f, 4.5f);
                case TileInfoPlacement.Right: return new Vector3(2.6f, 0.3f, 4.5f);
                default: return new Vector3(0f, 3.6f, 12f);   // above the notes, below a chat panel hung over the lanes
            }
        }

        // ---- Following the room ----

        private void OnLeftRoom(string why) => CheckGameOver();

        private void OnRoomChanged(IReadOnlyList<EventDto> events)
        {
            if (_over) return;
            if (_run.InSameGame(_client.Room))
            {
                if (_grid != null) _grid.Show(_client.Room, _client.PlayerId);
                _also.text = AlsoText();
                string holder = HolderText();
                if (holder != _holder.text)
                {
                    _holder.text = holder;
                    _pulseTime = 0f;
                }
            }
            if (CheckGameOver()) return;

            var change = events?.LastOrDefault(e => e.Kind == EventKind.TileUpdated && e.Tile == _run.Tile);
            string notice = change == null ? null : NoticeText(change);
            if (notice != null) ShowNotice(notice);
        }

        private bool CheckGameOver()
        {
            if (_over) return true;
            var room = _client.Room;
            if (_run.StillCounts(room)) return false;
            _over = true;
            _also.text = "";
            int? winner = _run.InSameGame(room) ? room.Result?.WinningTeam : null;
            string what = winner.HasValue ? $"{Colored(TeamStyle.Name(winner.Value), winner.Value)} wins!"
                : room == null ? "You're no longer in the game." : "The game has ended.";
            ShowNotice($"{what} This run no longer counts.");
            return true;
        }

        private string HolderText()
        {
            var room = _client.Room;
            if (!_run.InSameGame(room)) return "";
            var tile = room.Board.Tiles[_run.Tile];
            if (!tile.Team.HasValue) return "<color=#9fb3c8>Unclaimed</color>";
            string name = tile.TopPlayerName ?? room.Players.Find(p => p.Id == tile.TopPlayerId)?.Name ?? "Someone";
            return $"{Colored(name, tile.Team.Value)} <color=#c8d6e5>· {ScoreFormat.Percent(tile.TopScore, tile.MaxScore)}</color>";
        }

        /// <summary>"Also playing: Alice, Bob +1", or nothing when nobody else is on this tile (or the room keeps it secret).</summary>
        private string AlsoText()
        {
            var room = _client.Room;
            if (!_run.InSameGame(room)) return "";
            var others = PlayingNow.Others(room, _client.PlayerId, _run.Tile);
            return others.Count == 0 ? ""
                : "<color=#9fb3c8>Also playing:</color> " + PlayingNow.Names(others, MostNames, p => Colored(p.Name, p.Team.Value));
        }

        private string NoticeText(EventDto change)
        {
            string verb = TileDetailPanel.ClaimVerb(change.Claim);
            if (verb == null || !change.Team.HasValue) return null;
            string name = _client.Room.Players.Find(p => p.Id == change.PlayerId)?.Name ?? "Someone";
            string what = change.Claim == Core.Rules.ClaimKind.Raised ? "the score" : "this tile";
            return $"{Colored(name, change.Team.Value)} {verb} {what}";
        }

        private static string Colored(string name, int team) =>
            $"<color=#{ColorUtility.ToHtmlStringRGB(InSong(TeamStyle.Color(team)))}>{TileDetailPanel.Plain(UiLayout.Cut(name, LongestName))}</color>";

        /// <summary>
        /// The color to give in-song text so it shows as <paramref name="shown"/>. World-space text skips the
        /// conversion to linear color that menu canvases get, and the font's shader then brightens each channel to its
        /// square root (measured from screenshots), which turns team colors pale. This undoes both.
        /// </summary>
        private static Color InSong(Color shown)
        {
            var linear = shown.linear;
            return new Color(linear.r * linear.r, linear.g * linear.g, linear.b * linear.b);
        }

        // ---- Drawing ----

        private void ShowNotice(string text)
        {
            _notice.text = text;
            _noticeTime = 0f;
        }

        private void Update()
        {
            // Unscaled: a notice that comes while paused still plays
            float step = Time.unscaledDeltaTime;
            if (_pulseTime < Pulse)
            {
                _pulseTime += step;
                float bump = Mathf.Sin(Mathf.Clamp01(_pulseTime / Pulse) * Mathf.PI);   // up and back down
                _holder.transform.localScale = Vector3.one * (1f + 0.08f * bump);
                _holder.alpha = Mathf.Lerp(HolderAlpha, 1f, bump);
            }

            float end = FadeIn + Hold + FadeOut;
            if (_noticeTime >= end) return;
            _noticeTime += step;
            if (_over) _noticeTime = Mathf.Min(_noticeTime, FadeIn);   // the last word stays
            float shown = Mathf.SmoothStep(0f, 1f, _noticeTime / FadeIn);
            float gone = Mathf.Clamp01((_noticeTime - FadeIn - Hold) / FadeOut);
            _notice.alpha = NoticeAlpha * shown * (1f - gone);
            // Right under the holder, unless the names of others playing are there
            float y = string.IsNullOrEmpty(_also.text) ? _secondY : _thirdY;
            _notice.transform.localPosition = new Vector3(_textX, y - _rise * (1f - shown), 0f);
        }

        /// <summary>World-space text in the game's font that doesn't bloom, or null if the font isn't there.</summary>
        private TextMeshPro CreateText(string objectName, float size)
        {
            var font = BeatSaberUI.MainTextFont;
            if (font == null) return null;
            var go = new GameObject(objectName) { layer = UiLayer };
            go.transform.SetParent(transform, false);
            var text = go.AddComponent<TextMeshPro>();
            text.font = font;
            if (_noGlow == null && text.fontSharedMaterial != null)
            {
                _noGlow = new Material(text.fontSharedMaterial) { name = "BeatSaberBingo_TextNoGlow" };
                _noGlow.DisableKeyword("CURVED");   // for the menu's curved canvases only
                if (_noGlow.HasProperty("_ColorMask")) _noGlow.SetFloat("_ColorMask", 14f);   // RGB only: alpha is what blooms
            }
            if (_noGlow != null) text.fontSharedMaterial = _noGlow;
            text.fontSize = size;
            // From the left edge, beside the grid: longer text and the pulse grow away from it
            text.rectTransform.pivot = new Vector2(0f, 0.5f);
            text.alignment = TextAlignmentOptions.Left;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Overflow;
            return text;
        }
    }
}
