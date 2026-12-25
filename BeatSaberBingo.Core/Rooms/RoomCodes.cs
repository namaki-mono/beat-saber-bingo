using System;
using System.Linq;
using System.Text;

namespace BeatSaberBingo.Core.Rooms
{
    /// <summary>
    /// Room codes: 4 characters from an alphabet without look-alikes (no 0/O, 1/I/L, U/V),
    /// 29⁴ ≈ 700,000 codes. Players may type them in any case, with or without spaces and dashes.
    /// </summary>
    public static class RoomCodes
    {
        public const int Length = 4;
        public const string Alphabet = "23456789ABCDEFGHJKMNPQRSTWXYZ";

        /// <summary>A new random code, drawn without bias from <paramref name="randomBytes"/> (a cryptographic source on the server).</summary>
        public static string Generate(Action<byte[]> randomBytes) => Generate(randomBytes, Length);

        /// <summary>A code of another length in the same alphabet, such as a room's caster key.</summary>
        public static string Generate(Action<byte[]> randomBytes, int length)
        {
            var sb = new StringBuilder(length);
            var buffer = new byte[1];
            int limit = 256 - 256 % Alphabet.Length;   // reject bytes past the last whole multiple, so every letter is equally likely
            while (sb.Length < length)
            {
                randomBytes(buffer);
                if (buffer[0] < limit) sb.Append(Alphabet[buffer[0] % Alphabet.Length]);
            }
            return sb.ToString();
        }

        /// <summary>Uppercases and drops spaces and dashes. Returns null when the result is not a well-formed code.</summary>
        public static string Normalize(string typed) => Normalize(typed, Length);

        public static string Normalize(string typed, int length)
        {
            if (typed == null) return null;
            var code = new string(typed.Where(c => c != ' ' && c != '-').Select(char.ToUpperInvariant).ToArray());
            return code.Length == length && code.All(c => Alphabet.IndexOf(c) >= 0) ? code : null;
        }
    }
}
