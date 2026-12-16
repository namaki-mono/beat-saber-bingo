using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// How teams look. Each team has a name as well as a color, so players who can't tell the colors apart can still
    /// tell the teams apart.
    /// </summary>
    internal static class TeamStyle
    {
        private static readonly string[] Names = { "Red", "Blue", "Green", "Yellow" };
        private static readonly string[] Hex = { "#ff5a5a", "#4fa3ff", "#4fd17a", "#ffd23f" };

        public static string Name(int team) => team >= 0 && team < Names.Length ? Names[team] : $"Team {team + 1}";
        public static string HexColor(int team) => team >= 0 && team < Hex.Length ? Hex[team] : "#ffffff";

        public static Color Color(int team) =>
            ColorUtility.TryParseHtmlString(HexColor(team), out var color) ? color : UnityEngine.Color.white;

        /// <summary>The team's name in its color, as rich text.</summary>
        public static string Label(int team) => $"<color={HexColor(team)}>{Name(team)}</color>";
    }

    internal static class UiLayout
    {
        public static readonly Color Muted = new Color(0.62f, 0.7f, 0.78f);
        public static readonly Color Warning = new Color(1f, 0.5f, 0.5f);

        /// <summary>
        /// Closes a modal at once, even one stuck half-closed. HMUI's ModalView.Hide marks the modal hidden and then
        /// animates it out; if the view deactivates mid-animation (a join switches screens right after the keyboard's
        /// Enter), the animation never finishes and the modal stays on screen, while further Hide calls do nothing.
        /// Every view with a modal calls this in both DidActivate and DidDeactivate.
        /// </summary>
        public static void CloseModal(HMUI.ModalView modal)
        {
            if (modal == null || !modal.gameObject.activeSelf) return;
            modal.Hide(false);                       // a modal still shown: the normal instant hide
            modal.gameObject.SetActive(false);       // a stuck one: Hide did nothing, so switch it off
            // The modal fades the view behind it, and a cut-off animation leaves it faded
            var view = modal.GetComponentInParent<HMUI.ViewController>(true);
            var group = view != null ? view.GetComponent<CanvasGroup>() : null;
            if (group != null) group.alpha = 1f;
        }

        /// <summary>The text, cut to a number of characters with "..." when it is longer.</summary>
        public static string Cut(string text, int length)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= length) return text;
            int keep = Mathf.Max(1, length - 3);
            if (char.IsHighSurrogate(text[keep - 1]) && keep > 1) keep--;   // don't split an emoji in half
            return text.Substring(0, keep).TrimEnd() + "...";
        }

        /// <summary>Whether a line fits a width in this label's font and size. The label must have been active once.</summary>
        public static bool Fits(TextMeshProUGUI label, string line, float width) => label.GetPreferredValues(line).x <= width;

        /// <summary>
        /// Pins a text's width above TextMeshPro's own preferred width, so long or wrapped text can't stretch its row
        /// over nearby controls (BeatFisher CLAUDE.md, BSML gotchas).
        /// </summary>
        public static void PinWidth(TextMeshProUGUI text, float width)
        {
            if (text == null) return;
            var layout = text.GetComponent<LayoutElement>() ?? text.gameObject.AddComponent<LayoutElement>();
            layout.layoutPriority = 2;
            layout.minWidth = layout.preferredWidth = width;
            layout.flexibleWidth = 0f;
        }
    }
}
