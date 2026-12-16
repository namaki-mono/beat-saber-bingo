namespace BeatSaberBingo.Core.Protocol
{
    /// <summary>
    /// The host's settings changes on their way to the server (DESIGN 2.1). A change shows at once, the client sends
    /// it after a pause in clicking, and the server's snapshot takes over again once every sent change is answered.
    /// Keeps no clock: the client times the pause.
    /// </summary>
    public sealed class SettingsRequests
    {
        private bool _unsent;
        private int _inFlight;

        /// <summary>The settings the host last chose, or null when the server's snapshot is up to date.</summary>
        public SettingsDto Wanted { get; private set; }

        /// <summary>The settings to show: the host's own choice while it is on its way, else the server's.</summary>
        public SettingsDto Shown(SettingsDto server) => Wanted ?? server;

        public void Change(SettingsDto next)
        {
            Wanted = next;
            _unsent = true;
        }

        /// <summary>The choice to send now, or null if it was already sent.</summary>
        public SettingsDto TakeUnsent()
        {
            if (!_unsent) return null;
            _unsent = false;
            _inFlight++;
            return Wanted;
        }

        /// <summary>
        /// A room snapshot or an error arrived. Once nothing is unsent or unanswered, the server's snapshot shows again,
        /// so a refused change snaps back. An unrelated snapshot may count as an answer: at worst one early redraw.
        /// </summary>
        public void Answered()
        {
            if (_inFlight > 0) _inFlight--;
            if (_inFlight == 0 && !_unsent) Wanted = null;
        }

        /// <summary>Left the room, went offline or reconnected: nothing sent before is waiting any more.</summary>
        public void Reset()
        {
            Wanted = null;
            _unsent = false;
            _inFlight = 0;
        }
    }
}
