using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using BeatSaberBingo.Core.Maps;

namespace BeatSaberBingo.Server.BeatSaver
{
    // The small part of the BeatSaver API (https://api.beatsaver.com/docs) that board building needs.

    public sealed class BsMap
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("metadata")] public BsMetadata Metadata { get; set; }
        [JsonPropertyName("stats")] public BsStats Stats { get; set; }
        [JsonPropertyName("ranked")] public bool Ranked { get; set; }
        [JsonPropertyName("blRanked")] public bool BlRanked { get; set; }
        [JsonPropertyName("automapper")] public bool Automapper { get; set; }
        /// <summary>When a BeatSaver curator picked the map; null if never.</summary>
        [JsonPropertyName("curatedAt")] public string CuratedAt { get; set; }
        [JsonPropertyName("versions")] public List<BsVersion> Versions { get; set; }

        /// <summary>The version players download today.</summary>
        public BsVersion Published => Versions?.LastOrDefault(v => v.State == "Published");

        public BsVersion VersionWithHash(string hash) =>
            Versions?.FirstOrDefault(v => string.Equals(v.Hash, hash, StringComparison.OrdinalIgnoreCase));
    }

    public sealed class BsMetadata
    {
        [JsonPropertyName("songName")] public string SongName { get; set; }
        [JsonPropertyName("songSubName")] public string SongSubName { get; set; }
        [JsonPropertyName("songAuthorName")] public string SongAuthorName { get; set; }
        [JsonPropertyName("levelAuthorName")] public string LevelAuthorName { get; set; }
        /// <summary>Song length in seconds.</summary>
        [JsonPropertyName("duration")] public int Duration { get; set; }
        [JsonPropertyName("bpm")] public double Bpm { get; set; }
    }

    public sealed class BsStats
    {
        /// <summary>The rating, 0 to 1.</summary>
        [JsonPropertyName("score")] public double Score { get; set; }
    }

    public sealed class BsVersion
    {
        [JsonPropertyName("hash")] public string Hash { get; set; }
        [JsonPropertyName("state")] public string State { get; set; }
        [JsonPropertyName("diffs")] public List<BsDifficulty> Diffs { get; set; }
    }

    public sealed class BsDifficulty
    {
        [JsonPropertyName("characteristic")] public string Characteristic { get; set; }
        /// <summary>"Easy" … "ExpertPlus".</summary>
        [JsonPropertyName("difficulty")] public string Difficulty { get; set; }
        [JsonPropertyName("nps")] public double Nps { get; set; }
        [JsonPropertyName("njs")] public double? Njs { get; set; }
        [JsonPropertyName("notes")] public int? Notes { get; set; }
        [JsonPropertyName("bombs")] public int? Bombs { get; set; }
        [JsonPropertyName("obstacles")] public int? Obstacles { get; set; }
        /// <summary>Needs Noodle Extensions. (BeatSaver also has Chroma and Cinema flags; those maps play fine without them.)</summary>
        [JsonPropertyName("ne")] public bool NoodleExtensions { get; set; }
        /// <summary>Needs Mapping Extensions.</summary>
        [JsonPropertyName("me")] public bool MappingExtensions { get; set; }
        /// <summary>Needs Vivify.</summary>
        [JsonPropertyName("vivify")] public bool Vivify { get; set; }
        /// <summary>The highest score possible with no modifiers.</summary>
        [JsonPropertyName("maxScore")] public int MaxScore { get; set; }
        /// <summary>The mapper's name for the difficulty; missing when it has none.</summary>
        [JsonPropertyName("label")] public string Label { get; set; }

        public bool TryGetDifficulty(out MapDifficulty difficulty) =>
            Enum.TryParse(Difficulty, ignoreCase: false, out difficulty) && Enum.IsDefined(typeof(MapDifficulty), difficulty);

        public bool IsStandard => Characteristic == "Standard";

        /// <summary>The mods this difficulty needs; empty for a plain one.</summary>
        public List<MapMod> RequiredMods()
        {
            var mods = new List<MapMod>();
            if (NoodleExtensions) mods.Add(MapMod.NoodleExtensions);
            if (MappingExtensions) mods.Add(MapMod.MappingExtensions);
            if (Vivify) mods.Add(MapMod.Vivify);
            return mods;
        }
    }

    public sealed class BsSearchResponse
    {
        [JsonPropertyName("docs")] public List<BsMap> Docs { get; set; }
        [JsonPropertyName("info")] public BsSearchInfo Info { get; set; }
    }

    public sealed class BsSearchInfo
    {
        [JsonPropertyName("total")] public int Total { get; set; }
        [JsonPropertyName("pages")] public int Pages { get; set; }
    }

    /// <summary>One page of search results and how many pages the search has.</summary>
    public sealed class BsSearchPage
    {
        public BsSearchPage(IReadOnlyList<BsMap> maps, int pages)
        {
            Maps = maps;
            Pages = pages;
        }

        public IReadOnlyList<BsMap> Maps { get; }
        public int Pages { get; }
    }

    /// <summary>The map searches and lookups board building needs. Faked in tests.</summary>
    public interface IBeatSaverApi
    {
        /// <summary>
        /// One page (about 20) of the search in random order. BeatSaver caches by URL, so the same page returns the
        /// same maps for a while; ask for different pages to get different maps.
        /// </summary>
        Task<BsSearchPage> RandomMapsAsync(MapFilters filters, int page, CancellationToken token);

        /// <summary>Maps by version hash (at most <see cref="BeatSaverApi.MaxHashesPerLookup"/>), keyed by lowercase hash. Unknown hashes are missing.</summary>
        Task<IReadOnlyDictionary<string, BsMap>> MapsByHashAsync(IReadOnlyList<string> hashes, CancellationToken token);
    }

    /// <summary>
    /// Talks to BeatSaver over HTTPS. Only ever calls the configured API host. Responses are size-capped, and the
    /// User-Agent names the server software, never a player.
    /// </summary>
    public sealed class BeatSaverApi : IBeatSaverApi
    {
        public const int MaxHashesPerLookup = 50;
        private const long MaxResponseBytes = 4 * 1024 * 1024;

        private readonly HttpClient _http;

        public BeatSaverApi(HttpClient http)
        {
            _http = http;
        }

        /// <summary>Sets up the shared HttpClient: base address, timeout, size cap, User-Agent.</summary>
        public static void Configure(HttpClient http, string baseUrl)
        {
            http.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            http.Timeout = TimeSpan.FromSeconds(10);
            http.MaxResponseContentBufferSize = MaxResponseBytes;
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"BeatSaberBingoServer/{typeof(BeatSaverApi).Assembly.GetName().Version}");
        }

        public async Task<BsSearchPage> RandomMapsAsync(MapFilters filters, int page, CancellationToken token)
        {
            var response = await GetAsync<BsSearchResponse>($"search/text/{Math.Max(0, page)}?{SearchQuery(filters)}", token);
            return new BsSearchPage((IReadOnlyList<BsMap>)response?.Docs ?? Array.Empty<BsMap>(), response?.Info?.Pages ?? 0);
        }

        public async Task<IReadOnlyDictionary<string, BsMap>> MapsByHashAsync(IReadOnlyList<string> hashes, CancellationToken token)
        {
            if (hashes.Count == 0) return new Dictionary<string, BsMap>();
            if (hashes.Count > MaxHashesPerLookup) throw new ArgumentException($"At most {MaxHashesPerLookup} hashes per lookup.", nameof(hashes));

            using var response = await _http.GetAsync($"maps/hash/{string.Join(",", hashes.Select(h => h.ToLowerInvariant()))}", token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return new Dictionary<string, BsMap>();
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));

            var result = new Dictionary<string, BsMap>(StringComparer.OrdinalIgnoreCase);
            // One hash returns that map; several return an object keyed by hash (null for unknown ones)
            if (hashes.Count == 1)
            {
                var map = json.RootElement.Deserialize<BsMap>();
                if (map != null) result[hashes[0].ToLowerInvariant()] = map;
                return result;
            }
            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object) continue;
                var map = property.Value.Deserialize<BsMap>();
                if (map != null) result[property.Name.ToLowerInvariant()] = map;
            }
            return result;
        }

        /// <summary>The search's own filters narrow the pool; board building checks every map and difficulty again.</summary>
        public static string SearchQuery(MapFilters f)
        {
            // Leaving out "automapper" excludes AI-generated maps
            var parts = new List<string>
            {
                "q=",
                "order=Random",
                "minRating=" + f.MinRating.ToString("0.###", CultureInfo.InvariantCulture),
                "minDuration=" + f.MinLengthSeconds.ToString(CultureInfo.InvariantCulture),
                "minNps=" + f.MinNps.ToString("0.##", CultureInfo.InvariantCulture),
            };
            // A maximum of 0 is no limit
            if (f.MaxLengthSeconds > 0) parts.Add("maxDuration=" + f.MaxLengthSeconds.ToString(CultureInfo.InvariantCulture));
            if (f.MaxNps > 0) parts.Add("maxNps=" + f.MaxNps.ToString("0.##", CultureInfo.InvariantCulture));
            if (f.Curated) parts.Add("curated=true");
            // Without mod maps, leave out maps with Noodle, Mapping Extensions or Vivify difficulties; with them, ask for
            // no flag at all, so plain maps still come too
            if (!f.ModMaps) parts.Add("noodle=false&me=false&vivify=false");
            switch (f.Leaderboard)
            {
                case LeaderboardFilter.Ranked: parts.Add("leaderboard=Ranked"); break;
                case LeaderboardFilter.ScoreSaber: parts.Add("leaderboard=ScoreSaber"); break;
                case LeaderboardFilter.BeatLeader: parts.Add("leaderboard=BeatLeader"); break;
            }
            return string.Join("&", parts);
        }

        private async Task<T> GetAsync<T>(string path, CancellationToken token)
        {
            using var response = await _http.GetAsync(path, token);
            response.EnsureSuccessStatusCode();
            return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(token));
        }
    }
}
