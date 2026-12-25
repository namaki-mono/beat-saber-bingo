using System;

namespace BeatSaberBingo.Core.Protocol
{
    /// <summary>The address of the overlay page casters open, for a room and its caster key.</summary>
    public static class CasterLink
    {
        /// <summary>
        /// The link on the server the game is connected to, or null when there is no key or the address makes no sense.
        /// The code and key come after a #, which browsers never send, so they stay out of web logs.
        /// </summary>
        public static string For(string serverUrl, string code, string key)
        {
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(key) || !Uri.TryCreate(serverUrl, UriKind.Absolute, out var server)) return null;
            string scheme = server.Scheme == "wss" ? "https" : server.Scheme == "ws" ? "http" : null;
            return scheme == null ? null : $"{scheme}://{server.Authority}/overlay/#code={code}&key={key}";
        }
    }
}
