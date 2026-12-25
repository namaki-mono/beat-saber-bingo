using BeatSaberMarkupLanguage.Components;
using HMUI;
using UnityEngine;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>A panel behind a row that marks it as the player's own, in their team's color, or gray without a team.</summary>
    internal static class RowHighlight
    {
        private const string ObjectName = "BingoOwnRow";
        /// <summary>Dark enough for white text on every team's color.</summary>
        private const float Brightness = 0.5f, Alpha = 0.8f;

        /// <summary>
        /// Shows or hides the panel behind a row's contents. Rows are reused, so call it for every row, not just the
        /// player's. <paramref name="left"/> and <paramref name="right"/> are how far it stays inside the row's edges;
        /// negative reaches past them.
        /// </summary>
        public static void Set(Transform row, bool own, int? team, float left = 0f, float right = 0f)
        {
            var existing = row.Find(ObjectName);
            if (!own)
            {
                if (existing != null) existing.gameObject.SetActive(false);
                return;
            }

            var panel = existing != null ? existing.gameObject : Create(row);
            var rect = (RectTransform)panel.transform;
            rect.offsetMin = new Vector2(left, 0f);
            rect.offsetMax = new Vector2(-right, 0f);
            // Menu images come out paler than their color, so convert it first
            var color = (team.HasValue ? TeamStyle.Color(team.Value) : UiLayout.Muted).linear * Brightness;
            color.a = Alpha;
            var image = panel.GetComponent<ImageView>();
            if (image != null) image.color = color;
            panel.SetActive(true);
        }

        private static GameObject Create(Transform row)
        {
            var go = new GameObject(ObjectName, typeof(RectTransform)) { layer = row.gameObject.layer };
            go.transform.SetParent(row, false);
            go.transform.SetAsFirstSibling();   // behind the text
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            var rect = (RectTransform)go.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            go.AddComponent<Backgroundable>().ApplyBackground("round-rect-panel");
            var image = go.GetComponent<ImageView>();
            if (image != null)
            {
                // The game's panel material ignores the image's color, so only the rounded shape is kept
                image.material = BeatSaberMarkupLanguage.Utilities.ImageResources.NoGlowMat;
                image.gradient = false;
                image.raycastTarget = false;
            }
            return go;
        }
    }
}
