using System.Text.Json;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Server.BeatSaver;

namespace BeatSaberBingo.Server
{
    /// <summary>What a board needs: the room's settings and, for playlist rooms, its pool.</summary>
    public sealed class TileRequest
    {
        public TileRequest(RoomSettings settings, MapPool pool)
        {
            Settings = settings;
            Pool = pool;
        }

        public RoomSettings Settings { get; }
        public MapPool Pool { get; }
    }

    /// <summary>A board's tiles, or why there are none (an <see cref="ErrorCodes"/> value and English text).</summary>
    public sealed class TileResult
    {
        private TileResult(IReadOnlyList<TileSpec> tiles, string errorCode, string message)
        {
            Tiles = tiles;
            ErrorCode = errorCode;
            Message = message;
        }

        public IReadOnlyList<TileSpec> Tiles { get; }
        public string ErrorCode { get; }
        public string Message { get; }

        public static TileResult Of(IReadOnlyList<TileSpec> tiles) => new TileResult(tiles, null, null);
        public static TileResult Fail(string code, string message) => new TileResult(null, code, message);

        public static TileResult NotEnough(int found, int needed, string where) =>
            Fail(ErrorCodes.NotEnoughMaps, $"Found {found} of the {needed} maps a board needs {where}.");
    }

    /// <summary>Picks the maps for a new board.</summary>
    public interface ITileSource
    {
        /// <summary>Exactly <see cref="RoomSettings.TileCount"/> tiles on different maps, or why not.</summary>
        Task<TileResult> GetTilesAsync(TileRequest request, CancellationToken token);
    }

    /// <summary>Shared rules for turning a BeatSaver map into a tile.</summary>
    public static class TilePicking
    {
        /// <summary>
        /// A tile on one of the version's Standard difficulties: one of <paramref name="only"/> when given, else one the
        /// filters allow (plain ones only unless <see cref="MapFilters.ModMaps"/>), else, with no filters (a playlist), any.
        /// Null when none qualifies.
        /// </summary>
        public static TileSpec Pick(BsMap map, BsVersion version, MapFilters filters, IReadOnlyList<MapDifficulty> only, Random random)
        {
            if (version?.Hash == null || !MapPool.IsValidHash(version.Hash)) return null;
            var candidates = (version.Diffs ?? new List<BsDifficulty>())
                .Where(d => d.IsStandard && d.TryGetDifficulty(out _))
                .Where(d =>
                {
                    d.TryGetDifficulty(out var difficulty);
                    if (only != null && only.Count > 0) return only.Contains(difficulty);
                    if (filters == null) return true;
                    return (filters.ModMaps || d.RequiredMods().Count == 0) && filters.AllowsDifficulty(difficulty, d.Nps);
                })
                .ToList();
            if (candidates.Count == 0) return null;

            var chosen = candidates[random.Next(candidates.Count)];
            chosen.TryGetDifficulty(out var picked);
            var meta = map.Metadata;
            var info = new MapInfo(map.Id, meta?.SongName, meta?.SongSubName, meta?.SongAuthorName, meta?.LevelAuthorName,
                meta?.Duration, meta?.Bpm, chosen.Label,
                new MapStats(chosen.Nps, chosen.Notes, chosen.Obstacles, chosen.Bombs, chosen.Njs));
            return new TileSpec(version.Hash, "Standard", picked, null,
                chosen.MaxScore > 0 ? chosen.MaxScore : (int?)null, info, chosen.RequiredMods());
        }
    }

    /// <summary>
    /// Random BeatSaver maps that pass the room's filters. BeatSaver's search narrows the pool; every map
    /// and difficulty is checked again here, since the search's filters are coarser (NPS on any difficulty, for one).
    ///
    /// BeatSaver caches searches by URL, so one page returns the same "random" maps for a while. Page 0 only tells how
    /// many pages there are; the board comes from other pages picked at random, so games don't repeat each other.
    /// Page 0's maps are used last, only if the others run short.
    /// </summary>
    public sealed class BeatSaverTileSource : ITileSource
    {
        /// <summary>
        /// Searches per board after the first, at about 20 maps each. Wide filters fill a board from one or two; a
        /// narrow difficulty range needs many more, since only about one map in six has a Normal (sampled 2026-12-15),
        /// so a 7x7 Normal board takes 15 or so.
        /// </summary>
        public const int MaxSearches = 30;

        private readonly IBeatSaverApi _api;
        private readonly Random _random;

        public BeatSaverTileSource(IBeatSaverApi api, Random random = null)
        {
            _api = api;
            _random = random ?? Random.Shared;
        }

        public async Task<TileResult> GetTilesAsync(TileRequest request, CancellationToken token)
        {
            var filters = request.Settings.Filters;
            int needed = request.Settings.TileCount;
            var tiles = new Dictionary<string, TileSpec>();

            var first = await _api.RandomMapsAsync(filters, 0, token);
            var pages = Enumerable.Range(1, Math.Max(0, first.Pages - 1)).OrderBy(_ => _random.Next()).Take(MaxSearches);
            // One page at a time, so a narrow board doesn't burst BeatSaver's rate limit (a second 7x7 Normal board in a
            // row got 429s with four at once, 2026-12-15). A later page that fails ends the search: the maps found so
            // far still make the board if they are enough.
            Exception failure = null;
            foreach (int page in pages)
            {
                if (tiles.Count >= needed) break;
                try { Add((await _api.RandomMapsAsync(filters, page, token)).Maps); }
                catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !token.IsCancellationRequested))
                {
                    failure = e;
                    break;
                }
            }
            Add(first.Maps.OrderBy(_ => _random.Next()));

            void Add(IEnumerable<BsMap> maps)
            {
                foreach (var map in maps)
                {
                    if (tiles.Count >= needed) return;
                    if (!Passes(map, filters)) continue;
                    var tile = TilePicking.Pick(map, map.Published, filters, null, _random);
                    if (tile != null && !tiles.ContainsKey(tile.MapHash)) tiles[tile.MapHash] = tile;
                }
            }

            if (tiles.Count >= needed) return TileResult.Of(tiles.Values.ToList());
            // Short because BeatSaver stopped answering, not because the filters are too narrow: the server logs it
            if (failure != null) throw failure;
            return TileResult.NotEnough(tiles.Count, needed, "on BeatSaver with these filters");
        }

        private static bool Passes(BsMap map, MapFilters filters)
        {
            if (map.Automapper) return false;
            if ((map.Stats?.Score ?? 0) < filters.MinRating) return false;
            if (!filters.AllowsLength(map.Metadata?.Duration ?? 0)) return false;
            if (filters.Curated && string.IsNullOrEmpty(map.CuratedAt)) return false;
            switch (filters.Leaderboard)
            {
                case LeaderboardFilter.Ranked: return map.Ranked || map.BlRanked;
                case LeaderboardFilter.ScoreSaber: return map.Ranked;
                case LeaderboardFilter.BeatLeader: return map.BlRanked;
                default: return true;
            }
        }
    }

    /// <summary>
    /// Random maps from the host's playlist. Each hash is looked up on BeatSaver: unknown maps are dropped
    /// (nobody could download them), as are versions of maps BeatSaver doesn't publish now. The lookup gives the
    /// difficulties and maximum scores. The host's list is trusted: no filters apply. Highlighted difficulties are used
    /// when the playlist has them; otherwise any Standard difficulty, mod maps included.
    /// </summary>
    public sealed class PlaylistTileSource : ITileSource
    {
        private readonly IBeatSaverApi _api;
        private readonly Random _random;

        public PlaylistTileSource(IBeatSaverApi api, Random random = null)
        {
            _api = api;
            _random = random ?? Random.Shared;
        }

        public async Task<TileResult> GetTilesAsync(TileRequest request, CancellationToken token)
        {
            if (request.Pool == null) return TileResult.Fail(ErrorCodes.NoMapPool, "Pick a playlist first.");
            int needed = request.Settings.TileCount;
            var tiles = new List<TileSpec>();

            // Look maps up in random order, a batch at a time, until the board is full
            var shuffled = request.Pool.Entries.OrderBy(_ => _random.Next()).ToList();
            for (int start = 0; start < shuffled.Count && tiles.Count < needed; start += BeatSaverApi.MaxHashesPerLookup)
            {
                var batch = shuffled.Skip(start).Take(BeatSaverApi.MaxHashesPerLookup).ToList();
                var maps = await _api.MapsByHashAsync(batch.Select(e => e.Hash).ToList(), token);
                foreach (var entry in batch)
                {
                    if (tiles.Count >= needed) break;
                    if (!maps.TryGetValue(entry.Hash, out var map) || map.Published == null) continue;
                    var tile = TilePicking.Pick(map, map.VersionWithHash(entry.Hash), null, entry.Difficulties, _random);
                    if (tile != null) tiles.Add(tile);
                }
            }

            return tiles.Count >= needed
                ? TileResult.Of(tiles)
                : TileResult.NotEnough(tiles.Count, needed, $"in \"{request.Pool.Name}\" (maps must be on BeatSaver, with a Standard difficulty)");
        }
    }

    /// <summary>Sends each room to the source its settings name. A configured map list replaces BeatSaver (offline development).</summary>
    public sealed class RoutingTileSource : ITileSource
    {
        private readonly ITileSource _beatSaver;
        private readonly ITileSource _playlist;

        public RoutingTileSource(ITileSource beatSaver, ITileSource playlist)
        {
            _beatSaver = beatSaver;
            _playlist = playlist;
        }

        public Task<TileResult> GetTilesAsync(TileRequest request, CancellationToken token) =>
            (request.Settings.Source == MapSource.Playlist ? _playlist : _beatSaver).GetTilesAsync(request, token);
    }

    /// <summary>One map in a map list file: which characteristic and difficulties a tile may use.</summary>
    public sealed class MapListEntry
    {
        public string Hash { get; set; }
        /// <summary>For people reading the file; the game shows its own name for the map.</summary>
        public string Name { get; set; }
        /// <summary>The rest of what BeatSaver would say about the song. Missing in lists made before 2026-12-25.</summary>
        public string SubName { get; set; }
        public string Author { get; set; }
        public string Mapper { get; set; }
        public double? Bpm { get; set; }
        /// <summary>Song length in seconds.</summary>
        public int? Duration { get; set; }
        public string Characteristic { get; set; } = "Standard";
        public List<MapDifficulty> Difficulties { get; set; } = new List<MapDifficulty>();
        /// <summary>Each difficulty's maximum score, for showing percents. Without one, the raw score shows.</summary>
        public Dictionary<MapDifficulty, int> MaxScores { get; set; } = new Dictionary<MapDifficulty, int>();
        /// <summary>The mapper's names for difficulties that have one; missing in lists made before 2026-12-15.</summary>
        public Dictionary<MapDifficulty, string> Labels { get; set; } = new Dictionary<MapDifficulty, string>();
        /// <summary>Each difficulty in numbers; missing in lists made before 2026-12-21.</summary>
        public Dictionary<MapDifficulty, MapListStats> Stats { get; set; } = new Dictionary<MapDifficulty, MapListStats>();
    }

    /// <summary>A difficulty's numbers in a map list file.</summary>
    public sealed class MapListStats
    {
        public double? Nps { get; set; }
        public int? Notes { get; set; }
        public int? Walls { get; set; }
        public int? Bombs { get; set; }
        public double? Njs { get; set; }
    }

    public sealed class MapListFile
    {
        public List<MapListEntry> Maps { get; set; } = new List<MapListEntry>();

        public static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
    }

    /// <summary>
    /// Offline development: tiles from a hand-made map list (<see cref="BingoServerOptions.MapListPath"/>) instead of
    /// BeatSaver, each on a random listed difficulty. The dev client's <c>maplist</c> command makes one from a game install.
    /// </summary>
    public sealed class MapListTileSource : ITileSource
    {
        private readonly IReadOnlyList<MapListEntry> _maps;
        private readonly Random _random;

        public MapListTileSource(IReadOnlyList<MapListEntry> maps, Random random = null)
        {
            _maps = maps.Where(m => !string.IsNullOrWhiteSpace(m.Hash) && m.Difficulties.Count > 0)
                        .GroupBy(m => m.Hash.Trim().ToLowerInvariant()).Select(g => g.First())
                        .ToList();
            _random = random ?? Random.Shared;
        }

        public int MapCount => _maps.Count;

        public static MapListTileSource Load(string path)
        {
            var file = JsonSerializer.Deserialize<MapListFile>(File.ReadAllText(path), MapListFile.Json);
            return new MapListTileSource(file?.Maps ?? new List<MapListEntry>());
        }

        public Task<TileResult> GetTilesAsync(TileRequest request, CancellationToken token)
        {
            int needed = request.Settings.TileCount;
            if (_maps.Count < needed) return Task.FromResult(TileResult.NotEnough(_maps.Count, needed, "in the server's map list"));
            var tiles = _maps.OrderBy(_ => _random.Next()).Take(needed)
                .Select(ToTile)
                .ToList();
            return Task.FromResult(TileResult.Of(tiles));
        }

        private TileSpec ToTile(MapListEntry map)
        {
            var difficulty = map.Difficulties[_random.Next(map.Difficulties.Count)];
            int? max = map.MaxScores != null && map.MaxScores.TryGetValue(difficulty, out int known) && known > 0 ? known : null;
            string label = map.Labels != null && map.Labels.TryGetValue(difficulty, out string known2) ? known2 : null;
            var stats = map.Stats != null && map.Stats.TryGetValue(difficulty, out var s) && s != null
                ? new MapStats(s.Nps, s.Notes, s.Walls, s.Bombs, s.Njs) : null;
            return new TileSpec(map.Hash, map.Characteristic, difficulty, null, max,
                new MapInfo(null, map.Name, map.SubName, map.Author, map.Mapper, map.Duration, map.Bpm, difficultyLabel: label, stats: stats));
        }
    }

    /// <summary>Made-up map hashes, for tests. Nothing can be played on these.</summary>
    public sealed class PlaceholderTileSource : ITileSource
    {
        public Task<TileResult> GetTilesAsync(TileRequest request, CancellationToken token) =>
            Task.FromResult(TileResult.Of(Enumerable.Range(0, request.Settings.TileCount)
                .Select(i => new TileSpec($"placeholder{i:D4}", "Standard", MapDifficulty.Expert))
                .ToList()));
    }
}
