using Microsoft.Extensions.Options;

namespace BeatSaberBingo.Server
{
    /// <summary>
    /// Per-address limits: open connections, wrong room codes and room creation. Addresses are kept only in memory,
    /// and only while a limit needs them (DESIGN 7.5: keep little data).
    /// </summary>
    public sealed class AddressLimits
    {
        private readonly BingoServerOptions _options;
        private readonly object _gate = new object();
        private readonly Dictionary<string, int> _connections = new Dictionary<string, int>();
        private readonly Dictionary<string, Queue<DateTime>> _failedJoins = new Dictionary<string, Queue<DateTime>>();
        private readonly Dictionary<string, Queue<DateTime>> _roomCreations = new Dictionary<string, Queue<DateTime>>();
        private int _total;

        public AddressLimits(IOptions<BingoServerOptions> options)
        {
            _options = options.Value;
        }

        public int OpenConnections { get { lock (_gate) return _total; } }

        public bool TryOpenConnection(string address)
        {
            lock (_gate)
            {
                if (_total >= _options.MaxConnections) return false;
                _connections.TryGetValue(address, out int count);
                if (count >= _options.MaxConnectionsPerAddress) return false;
                _connections[address] = count + 1;
                _total++;
                return true;
            }
        }

        public void CloseConnection(string address)
        {
            lock (_gate)
            {
                if (!_connections.TryGetValue(address, out int count)) return;
                if (count <= 1) _connections.Remove(address);
                else _connections[address] = count - 1;
                _total--;
            }
        }

        public bool CanTryJoin(string address, DateTime now) => UnderLimit(_failedJoins, address, now, _options.FailedJoinsPerMinute);
        public void RecordFailedJoin(string address, DateTime now) => Record(_failedJoins, address, now);

        public bool TryCreateRoom(string address, DateTime now)
        {
            lock (_gate)
            {
                if (!UnderLimit(_roomCreations, address, now, _options.RoomsCreatedPerAddressPerMinute)) return false;
                Record(_roomCreations, address, now);
                return true;
            }
        }

        /// <summary>Forgets addresses whose last minute of history is over.</summary>
        public void Prune(DateTime now)
        {
            lock (_gate)
            {
                PruneAll(_failedJoins, now);
                PruneAll(_roomCreations, now);
            }
        }

        private bool UnderLimit(Dictionary<string, Queue<DateTime>> log, string address, DateTime now, int perMinute)
        {
            lock (_gate)
            {
                if (!log.TryGetValue(address, out var times)) return true;
                Trim(times, now);
                return times.Count < perMinute;
            }
        }

        private void Record(Dictionary<string, Queue<DateTime>> log, string address, DateTime now)
        {
            lock (_gate)
            {
                if (!log.TryGetValue(address, out var times)) log[address] = times = new Queue<DateTime>();
                times.Enqueue(now);
            }
        }

        private static void Trim(Queue<DateTime> times, DateTime now)
        {
            while (times.Count > 0 && now - times.Peek() >= TimeSpan.FromMinutes(1)) times.Dequeue();
        }

        private static void PruneAll(Dictionary<string, Queue<DateTime>> log, DateTime now)
        {
            foreach (var address in log.Keys.ToList())
            {
                Trim(log[address], now);
                if (log[address].Count == 0) log.Remove(address);
            }
        }
    }

    /// <summary>A client's message allowance: refills at a steady rate up to a burst size.</summary>
    public sealed class TokenBucket
    {
        private readonly double _perSecond;
        private readonly double _capacity;
        private double _tokens;
        private DateTime _last;

        public TokenBucket(double perSecond, int burst, DateTime now)
        {
            _perSecond = perSecond;
            _capacity = burst;
            _tokens = burst;
            _last = now;
        }

        public bool TryTake(DateTime now)
        {
            _tokens = Math.Min(_capacity, _tokens + (now - _last).TotalSeconds * _perSecond);
            _last = now;
            if (_tokens < 1) return false;
            _tokens -= 1;
            return true;
        }
    }
}
