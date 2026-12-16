using System.Text;

namespace BeatSaberBingo.Core.Rooms
{
    /// <summary>
    /// Cleans display names before anyone else sees them. Names come from platform accounts, but a modified client
    /// could send anything, so the server never trusts them as given (DESIGN 7.3).
    /// </summary>
    public static class PlayerNames
    {
        public const int MaxLength = 32;

        /// <summary>
        /// Drops control characters and the angle brackets of TextMeshPro rich-text tags (so a name like
        /// "&lt;size=500&gt;" cannot restyle other players' screens), collapses whitespace and caps the length.
        /// Returns null when nothing usable is left.
        /// </summary>
        public static string Clean(string name)
        {
            if (name == null) return null;

            var sb = new StringBuilder(name.Length);
            bool pendingSpace = false;
            foreach (char c in name)
            {
                if (char.IsWhiteSpace(c)) { pendingSpace = sb.Length > 0; continue; }
                if (char.IsControl(c) || c == '<' || c == '>') continue;
                if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                sb.Append(c);
            }

            if (sb.Length > MaxLength)
            {
                int cut = MaxLength;
                if (char.IsHighSurrogate(sb[cut - 1])) cut--;   // don't split an emoji in half
                sb.Length = cut;
                while (sb.Length > 0 && sb[sb.Length - 1] == ' ') sb.Length--;
            }

            return sb.Length == 0 ? null : sb.ToString();
        }
    }
}
