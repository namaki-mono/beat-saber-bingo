using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberBingo.Core.Maps;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Server;
using BeatSaberBingo.Server.BeatSaver;
using Microsoft.Extensions.Options;
using Xunit;

namespace BeatSaberBingo.Tests
{
    /// <summary>A pretend BeatSaver: search page N is <c>Pages[N]</c>; hash lookups come from <see cref="ByHash"/>.</summary>
    internal sealed class FakeBeatSaverApi : IBeatSaverApi
    {
        public readonly List<List<BsMap>> Pages = new List<List<BsMap>>();
        public readonly Dictionary<string, BsMap> ByHash = new Dictionary<string, BsMap>(StringComparer.OrdinalIgnoreCase);
        public readonly List<int> SearchedPages = new List<int>();
        public int Searches => SearchedPages.Count;
        public int Lookups;
        /// <summary>Searches after this many answer like BeatSaver's rate limit ("429 Too Many Requests").</summary>
        public int? RateLimitAfter;

        public Task<BsSearchPage> RandomMapsAsync(MapFilters filters, int page, CancellationToken token)
        {
            SearchedPages.Add(page);
            if (SearchedPages.Count > RateLimitAfter)
                return Task.FromException<BsSearchPage>(new HttpRequestException("429 (Too Many Requests)", null, System.Net.HttpStatusCode.TooManyRequests));
            var maps = page >= 0 && page < Pages.Count ? Pages[page] : new List<BsMap>();
            return Task.FromResult(new BsSearchPage(maps, Pages.Count));
        }

        public Task<IReadOnlyDictionary<string, BsMap>> MapsByHashAsync(IReadOnlyList<string> hashes, CancellationToken token)
        {
            Lookups++;
            Assert.True(hashes.Count <= BeatSaverApi.MaxHashesPerLookup);
            IReadOnlyDictionary<string, BsMap> found = hashes.Where(ByHash.ContainsKey).ToDictionary(h => h, h => ByHash[h]);
            return Task.FromResult(found);
        }

        public static string Hash(int i) => i.ToString("x40");

        /// <summary>A plain, well-rated, 2-minute map with Hard (5 NPS) and Expert (8 NPS) Standard difficulties.</summary>
        public static BsMap Map(int i, Action<BsMap> edit = null)
        {
            var map = new BsMap
            {
                Id = $"k{i}",
                Metadata = new BsMetadata { SongName = $"Song {i}", SongAuthorName = "Artist", LevelAuthorName = "Mapper", Duration = 120, Bpm = 174.5 },
                Stats = new BsStats { Score = 0.9 },
                Versions = new List<BsVersion>
                {
                    new BsVersion
                    {
                        Hash = Hash(i), State = "Published",
                        Diffs = new List<BsDifficulty>
                        {
                            new BsDifficulty { Characteristic = "Standard", Difficulty = "Hard", Nps = 5, MaxScore = 400000 },
                            new BsDifficulty { Characteristic = "Standard", Difficulty = "Expert", Nps = 8, MaxScore = 600000 },
                        }
                    }
                }
            };
            edit?.Invoke(map);
            return map;
        }
    }

    public class TileSourceTests
    {
        private static TileRequest Request(int gridSize = 3, MapFilters filters = null, MapSource source = MapSource.BeatSaver, MapPool pool = null) =>
            new TileRequest(new RoomSettings(2, gridSize, null, source, filters), pool);

        // ---- BeatSaver ----

        [Fact]
        public async Task BeatSaver_maps_become_tiles_with_names_and_max_scores()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 20).Select(i => FakeBeatSaverApi.Map(i)).ToList());

            var result = await new BeatSaverTileSource(api, new Random(3)).GetTilesAsync(Request(), default);

            Assert.Equal(9, result.Tiles.Count);
            Assert.Equal(9, result.Tiles.Select(t => t.MapHash).Distinct().Count());
            var tile = result.Tiles[0];
            Assert.StartsWith("Song ", tile.Info.SongName);
            Assert.Equal(("Mapper", 120, 174.5), (tile.Info.Mapper, tile.Info.DurationSeconds, tile.Info.Bpm));
            Assert.Equal(tile.Difficulty == MapDifficulty.Hard ? 400000 : 600000, tile.MaxScore);
            Assert.Equal(1, api.Searches);
        }

        [Theory]
        [InlineData("Chaos", "Chaos")]
        [InlineData("  Chaos ", "Chaos")]
        [InlineData("   ", null)]
        [InlineData(null, null)]
        public async Task A_tile_carries_its_difficultys_label_from_BeatSaver(string label, string expected)
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 20).Select(i => FakeBeatSaverApi.Map(i, m => m.Versions[0].Diffs.ForEach(d => d.Label = label))).ToList());

            var result = await new BeatSaverTileSource(api, new Random(3)).GetTilesAsync(Request(), default);

            Assert.All(result.Tiles, t => Assert.Equal(expected, t.Info.DifficultyLabel));
        }

        [Fact]
        public async Task A_tile_carries_its_difficultys_numbers_to_the_snapshot()
        {
            const string json = "{\"characteristic\":\"Standard\",\"difficulty\":\"Hard\",\"nps\":8.35,\"njs\":20.0,\"notes\":1818,\"bombs\":0,\"obstacles\":769}";
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 25).Select(i => FakeBeatSaverApi.Map(i, m =>
                m.Versions[0].Diffs = new List<BsDifficulty> { System.Text.Json.JsonSerializer.Deserialize<BsDifficulty>(json) })).ToList());
            var result = await new BeatSaverTileSource(api, new Random(3)).GetTilesAsync(Request(5), default);
            var room = TestData.LobbyWithTwoTeams();
            // The numbers have to survive the modifier roll, which rebuilds the tile
            Assert.True(room.Start("a", result.Tiles.Select(t => t.WithModifiers(new[] { GameModifier.FasterSong })).ToList()).Ok);

            Assert.True(ProtocolCodec.TryDecode(ProtocolCodec.Encode(new RoomMessage { Room = RoomSnapshot.From(room, _ => true) }), out var decoded, out _));

            var stats = ((RoomMessage)decoded).Room.Board.Tiles[0].Stats;
            Assert.Equal((8.35, 1818, 769, 0, 20.0), (stats.Nps, stats.Notes, stats.Walls, stats.Bombs, stats.Njs));
        }

        [Fact]
        public void Unknown_or_impossible_numbers_stay_empty()
        {
            var stats = new MapStats(double.NaN, null, -1, 0, double.PositiveInfinity);
            Assert.Null(stats.NotesPerSecond);
            Assert.Null(stats.Notes);
            Assert.Null(stats.Walls);
            Assert.Equal(0, stats.Bombs);
            Assert.Null(stats.NoteJumpSpeed);
        }

        [Fact]
        public async Task A_map_list_gives_its_numbers_and_an_older_one_gives_none()
        {
            var with = new MapListEntry { Hash = FakeBeatSaverApi.Hash(1), Difficulties = { MapDifficulty.Hard } };
            with.Stats[MapDifficulty.Hard] = new MapListStats { Notes = 500, Njs = 16 };
            var maps = Enumerable.Range(2, 8).Select(i => new MapListEntry { Hash = FakeBeatSaverApi.Hash(i), Difficulties = { MapDifficulty.Hard } }).Append(with).ToList();

            var result = await new MapListTileSource(maps, new Random(3)).GetTilesAsync(Request(), default);

            var stats = result.Tiles.Single(t => t.MapHash == with.Hash).Info.Stats;
            Assert.Equal((500, 16.0), (stats.Notes, stats.NoteJumpSpeed));
            Assert.Null(stats.Bombs);
            Assert.Equal(8, result.Tiles.Count(t => t.Info.Stats == null));
        }

        [Fact]
        public void A_long_label_is_capped()
        {
            var info = new MapInfo(null, null, null, null, null, difficultyLabel: new string('x', 300));
            Assert.Equal(MapInfo.MaxTextLength, info.DifficultyLabel.Length);
        }

        [Fact]
        public async Task Difficulties_outside_the_filters_or_needing_mods_are_never_picked()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 9).Select(i => FakeBeatSaverApi.Map(i, m =>
            {
                m.Versions[0].Diffs.Add(new BsDifficulty { Characteristic = "Standard", Difficulty = "ExpertPlus", Nps = 6, NoodleExtensions = true });
                m.Versions[0].Diffs.Add(new BsDifficulty { Characteristic = "OneSaber", Difficulty = "Expert", Nps = 6 });
            })).ToList());
            var onlyExpert = new MapFilters(minDifficulty: MapDifficulty.Expert, maxDifficulty: MapDifficulty.ExpertPlus);

            var result = await new BeatSaverTileSource(api).GetTilesAsync(Request(filters: onlyExpert), default);

            Assert.All(result.Tiles, t => Assert.Equal(MapDifficulty.Expert, t.Difficulty));
            Assert.All(result.Tiles, t => Assert.Equal("Standard", t.Characteristic));
        }

        [Fact]
        public async Task Maps_failing_the_filters_are_skipped_and_more_pages_are_searched()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(new List<BsMap>
            {
                FakeBeatSaverApi.Map(100, m => m.Automapper = true),
                FakeBeatSaverApi.Map(101, m => m.Stats.Score = 0.2),
                FakeBeatSaverApi.Map(102, m => m.Metadata.Duration = 30),
                FakeBeatSaverApi.Map(103, m => m.Versions[0].Diffs.ForEach(d => d.Nps = 15)),
                FakeBeatSaverApi.Map(0), FakeBeatSaverApi.Map(0),   // a duplicate counts once
            });
            api.Pages.Add(Enumerable.Range(1, 8).Select(i => FakeBeatSaverApi.Map(i)).ToList());

            var result = await new BeatSaverTileSource(api).GetTilesAsync(Request(filters: new MapFilters(maxNps: 12, minLengthSeconds: 60)), default);   // map 102 is too short, 103 too dense

            var expected = Enumerable.Range(0, 9).Select(FakeBeatSaverApi.Hash).ToHashSet();
            Assert.True(expected.SetEquals(result.Tiles.Select(t => t.MapHash)));
            Assert.Equal(2, api.Searches);
        }

        [Fact]
        public async Task A_minimum_nps_leaves_out_slower_maps()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(1, 9).Select(i => FakeBeatSaverApi.Map(i, m => m.Versions[0].Diffs.ForEach(d => d.Nps = 9)))
                .Prepend(FakeBeatSaverApi.Map(100, m => m.Versions[0].Diffs.ForEach(d => d.Nps = 7.9))).ToList());
            var filters = new MapFilters(minNps: 8);

            var result = await new BeatSaverTileSource(api).GetTilesAsync(Request(filters: filters), default);

            Assert.True(Enumerable.Range(1, 9).Select(FakeBeatSaverApi.Hash).ToHashSet().SetEquals(result.Tiles.Select(t => t.MapHash)));
            Assert.Contains("minNps=8", BeatSaverApi.SearchQuery(filters));
        }

        [Fact]
        public async Task Leaderboard_filters_check_where_a_map_is_ranked()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 18).Select(i => FakeBeatSaverApi.Map(i, m => { m.Ranked = i % 2 == 0; m.BlRanked = i % 3 == 0; })).ToList());

            var scoreSaber = await new BeatSaverTileSource(api).GetTilesAsync(Request(filters: new MapFilters(leaderboard: LeaderboardFilter.ScoreSaber)), default);

            // Exactly the 9 even-numbered maps are ScoreSaber-ranked
            var expected = Enumerable.Range(0, 18).Where(i => i % 2 == 0).Select(FakeBeatSaverApi.Hash).ToHashSet();
            Assert.True(expected.SetEquals(scoreSaber.Tiles.Select(t => t.MapHash)));
        }

        [Fact]
        public async Task Too_few_matching_maps_is_reported_not_padded()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 5).Select(i => FakeBeatSaverApi.Map(i)).ToList());

            var result = await new BeatSaverTileSource(api).GetTilesAsync(Request(), default);

            Assert.Null(result.Tiles);
            Assert.Equal(ErrorCodes.NotEnoughMaps, result.ErrorCode);
            Assert.Contains("5 of the 9", result.Message);
            Assert.Equal(1, api.Searches);   // the search has one page, so there was nothing more to ask for
        }

        [Fact]
        public async Task Boards_come_from_random_later_pages_before_the_cached_first_one()
        {
            var api = new FakeBeatSaverApi();
            for (int page = 0; page < 30; page++)
                api.Pages.Add(Enumerable.Range(page * 20, 20).Select(i => FakeBeatSaverApi.Map(i)).ToList());

            var result = await new BeatSaverTileSource(api, new Random(5)).GetTilesAsync(Request(), default);

            var firstPage = Enumerable.Range(0, 20).Select(FakeBeatSaverApi.Hash).ToHashSet();
            Assert.DoesNotContain(result.Tiles, t => firstPage.Contains(t.MapHash));
            Assert.Equal(0, api.SearchedPages[0]);   // only to learn the page count
            Assert.Equal(2, api.Searches);           // one later page had 20 maps for 9 tiles
        }

        /// <summary>Pages of 20 maps where only every sixth has a Normal, as on BeatSaver; the rest are Hard and Expert.</summary>
        private static FakeBeatSaverApi SparseNormals(int pageCount)
        {
            var api = new FakeBeatSaverApi();
            for (int page = 0; page < pageCount; page++)
                api.Pages.Add(Enumerable.Range(page * 20, 20).Select(i => FakeBeatSaverApi.Map(i, m =>
                {
                    if (i % 6 == 0) m.Versions[0].Diffs.Add(new BsDifficulty { Characteristic = "Standard", Difficulty = "Normal", Nps = 2, MaxScore = 200000 });
                })).ToList());
            return api;
        }

        private static readonly MapFilters NormalOnly = new MapFilters(minDifficulty: MapDifficulty.Normal, maxDifficulty: MapDifficulty.Normal);

        [Fact]
        public async Task A_narrow_difficulty_range_keeps_searching_until_the_board_is_full()
        {
            var api = SparseNormals(40);

            var result = await new BeatSaverTileSource(api, new Random(7)).GetTilesAsync(Request(gridSize: 7, filters: NormalOnly), default);

            Assert.Equal(49, result.Tiles.Count);
            Assert.All(result.Tiles, t => Assert.Equal(MapDifficulty.Normal, t.Difficulty));
            Assert.InRange(api.Searches, 16, 1 + BeatSaverTileSource.MaxSearches);   // about 3 usable maps a page
        }

        [Fact]
        public async Task The_search_budget_ends_a_board_that_cannot_fill()
        {
            var api = SparseNormals(200);
            var tooNarrow = new MapFilters(minDifficulty: MapDifficulty.Easy, maxDifficulty: MapDifficulty.Easy);   // no map has Easy

            var result = await new BeatSaverTileSource(api, new Random(7)).GetTilesAsync(Request(filters: tooNarrow), default);

            Assert.Equal(ErrorCodes.NotEnoughMaps, result.ErrorCode);
            Assert.Equal(1 + BeatSaverTileSource.MaxSearches, api.Searches);
        }

        [Fact]
        public async Task A_rate_limited_search_keeps_the_maps_already_found()
        {
            var api = SparseNormals(40);
            api.RateLimitAfter = 12;   // page 0 and 11 later pages: about 30 Normals for a 5x5

            var result = await new BeatSaverTileSource(api, new Random(7)).GetTilesAsync(Request(gridSize: 5, filters: NormalOnly), default);

            Assert.Equal(25, result.Tiles.Count);
        }

        [Fact]
        public async Task A_rate_limited_search_that_falls_short_is_a_BeatSaver_failure_not_too_few_maps()
        {
            var api = SparseNormals(40);
            api.RateLimitAfter = 3;

            await Assert.ThrowsAsync<HttpRequestException>(() =>
                new BeatSaverTileSource(api, new Random(7)).GetTilesAsync(Request(gridSize: 7, filters: NormalOnly), default));
            Assert.Equal(4, api.Searches);   // stopped at the first refusal
        }

        // ---- Playlists ----

        private static MapPool Pool(int count, Func<int, IReadOnlyList<MapDifficulty>> highlighted = null) =>
            MapPool.TryCreate("My Playlist", Enumerable.Range(0, count).Select(i => (FakeBeatSaverApi.Hash(i), highlighted?.Invoke(i))).ToList());

        [Fact]
        public async Task A_playlist_board_uses_its_maps_and_highlighted_difficulties()
        {
            var api = new FakeBeatSaverApi();
            for (int i = 0; i < 12; i++) api.ByHash[FakeBeatSaverApi.Hash(i)] = FakeBeatSaverApi.Map(i);

            var result = await new PlaylistTileSource(api).GetTilesAsync(
                Request(source: MapSource.Playlist, pool: Pool(12, _ => new[] { MapDifficulty.Hard })), default);

            Assert.Equal(9, result.Tiles.Count);
            Assert.All(result.Tiles, t => Assert.Equal(MapDifficulty.Hard, t.Difficulty));
        }

        // ---- Defaults, limits, curation and mod maps (settings pass 2, 2026-12-14) ----

        [Fact]
        public void The_default_filters_are_wide()
        {
            var f = MapFilters.Default;
            Assert.Equal((0.5, MapDifficulty.Easy, MapDifficulty.ExpertPlus, 0.0, 0, 360, false, false),
                (f.MinRating, f.MinDifficulty, f.MaxDifficulty, f.MaxNps, f.MinLengthSeconds, f.MaxLengthSeconds, f.Curated, f.ModMaps));
        }

        [Fact]
        public void A_maximum_of_zero_is_no_limit_and_a_missing_field_means_that_too()
        {
            var open = new MapFilters(minNps: 9, maxNps: 0, minLengthSeconds: 600, maxLengthSeconds: 0);
            Assert.True(open.IsValid);
            Assert.True(open.AllowsDifficulty(MapDifficulty.Expert, 50));
            Assert.True(open.AllowsLength(5000));
            Assert.False(open.AllowsLength(30));
            Assert.False(new MapFilters(maxNps: -1).IsValid);

            Assert.True(ProtocolCodec.TryDecode("{\"v\":" + ProtocolCodec.Version + ",\"t\":\"setSettings\",\"d\":{\"settings\":{\"teamCount\":2,\"gridSize\":5,\"filters\":{\"minRating\":0.5}}}}", out var old, out _));
            var filters = ((SetSettingsMessage)old).Settings.ToSettings().Filters;
            Assert.True(filters.IsValid);
            Assert.Equal((0, 0.0, false, false), (filters.MaxLengthSeconds, filters.MaxNps, filters.Curated, filters.ModMaps));
        }

        [Fact]
        public void The_search_asks_for_curation_and_leaves_out_mod_maps_and_missing_limits()
        {
            string plain = BeatSaverApi.SearchQuery(MapFilters.Default);
            Assert.Contains("noodle=false&me=false&vivify=false", plain);
            Assert.Contains("maxDuration=360", plain);
            Assert.DoesNotContain("maxNps", plain);
            Assert.DoesNotContain("curated", plain);

            string wide = BeatSaverApi.SearchQuery(new MapFilters(maxLengthSeconds: 0, maxNps: 12, curated: true, modMaps: true));
            Assert.Contains("curated=true", wide);
            Assert.Contains("maxNps=12", wide);
            Assert.DoesNotContain("maxDuration", wide);
            Assert.DoesNotContain("noodle", wide);
        }

        [Fact]
        public async Task Curated_rooms_only_get_curated_maps()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 20).Select(i => FakeBeatSaverApi.Map(i, m => m.CuratedAt = i % 2 == 0 ? "2026-01-01T00:00:00Z" : null)).ToList());

            var result = await new BeatSaverTileSource(api).GetTilesAsync(Request(filters: new MapFilters(curated: true)), default);

            Assert.Equal(9, result.Tiles.Count);
            Assert.All(result.Tiles, t => Assert.Equal(0, Convert.ToInt32(t.MapHash, 16) % 2));
        }

        private static BsMap NoodleOnly(int i) => FakeBeatSaverApi.Map(i, m => m.Versions[0].Diffs =
            new List<BsDifficulty> { new BsDifficulty { Characteristic = "Standard", Difficulty = "Expert", Nps = 6, NoodleExtensions = true, Vivify = true } });

        [Fact]
        public async Task Mod_maps_are_picked_only_when_allowed_and_tiles_name_their_mods()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 9).Select(NoodleOnly).ToList());

            var without = await new BeatSaverTileSource(api).GetTilesAsync(Request(), default);
            Assert.Equal(ErrorCodes.NotEnoughMaps, without.ErrorCode);

            var with = await new BeatSaverTileSource(api).GetTilesAsync(Request(filters: new MapFilters(modMaps: true)), default);
            Assert.Equal(9, with.Tiles.Count);
            Assert.All(with.Tiles, t => Assert.Equal(new[] { MapMod.NoodleExtensions, MapMod.Vivify }, t.RequiredMods));
            Assert.Equal(new[] { MapMod.NoodleExtensions, MapMod.Vivify }, t(with.Tiles[0]).Mods);

            static TileDto t(TileSpec spec)
            {
                var room = TestData.LobbyWithTwoTeams();
                room.SetSettings("a", new RoomSettings(2, 3, null));
                room.Start("a", Enumerable.Repeat(spec, 1).Concat(TestData.Tiles(8)).ToList());
                return RoomSnapshot.From(room, _ => true).Board.Tiles.First(x => x.MapHash == spec.MapHash);
            }
        }

        [Fact]
        public async Task With_mod_maps_allowed_plain_difficulties_still_count()
        {
            var api = new FakeBeatSaverApi();
            api.Pages.Add(Enumerable.Range(0, 9).Select(i => FakeBeatSaverApi.Map(i)).ToList());

            var result = await new BeatSaverTileSource(api).GetTilesAsync(Request(filters: new MapFilters(modMaps: true)), default);

            Assert.Equal(9, result.Tiles.Count);
            Assert.All(result.Tiles, t => Assert.Empty(t.RequiredMods));
        }

        [Fact]
        public async Task A_playlist_ignores_every_filter_but_still_needs_maps_BeatSaver_publishes()
        {
            var api = new FakeBeatSaverApi();
            for (int i = 0; i < 9; i++)
                api.ByHash[FakeBeatSaverApi.Hash(i)] = FakeBeatSaverApi.Map(i, m =>
                {
                    m.Stats.Score = 0.1;
                    m.Metadata.Duration = 30;
                    m.Versions[0].Diffs.ForEach(d => { d.Nps = 19; d.NoodleExtensions = true; });
                });
            api.ByHash[FakeBeatSaverApi.Hash(9)] = FakeBeatSaverApi.Map(9, m => m.Versions[0].State = "Unpublished");
            var strict = new MapFilters(minRating: 0.9, minDifficulty: MapDifficulty.ExpertPlus, maxNps: 3, minLengthSeconds: 600, maxLengthSeconds: 900, curated: true);
            var settings = new RoomSettings(2, 3, null, MapSource.Playlist, strict);

            var result = await new PlaylistTileSource(api).GetTilesAsync(new TileRequest(settings, Pool(10)), default);

            Assert.Equal(9, result.Tiles.Count);
            Assert.DoesNotContain(result.Tiles, t => t.MapHash == FakeBeatSaverApi.Hash(9));
            Assert.All(result.Tiles, t => Assert.Contains(MapMod.NoodleExtensions, t.RequiredMods));
        }

        [Fact]
        public async Task Playlist_maps_unknown_to_BeatSaver_are_dropped()
        {
            var api = new FakeBeatSaverApi();
            for (int i = 0; i < 6; i++) api.ByHash[FakeBeatSaverApi.Hash(i)] = FakeBeatSaverApi.Map(i);

            var result = await new PlaylistTileSource(api).GetTilesAsync(Request(source: MapSource.Playlist, pool: Pool(20)), default);

            Assert.Equal(ErrorCodes.NotEnoughMaps, result.ErrorCode);
            Assert.Contains("My Playlist", result.Message);
        }

        [Fact]
        public async Task Large_playlists_are_looked_up_in_batches_until_the_board_is_full()
        {
            var api = new FakeBeatSaverApi();
            for (int i = 0; i < 400; i++) api.ByHash[FakeBeatSaverApi.Hash(i)] = FakeBeatSaverApi.Map(i);

            var result = await new PlaylistTileSource(api).GetTilesAsync(Request(gridSize: 7, source: MapSource.Playlist, pool: Pool(400)), default);

            Assert.Equal(49, result.Tiles.Count);
            Assert.Equal(1, api.Lookups);   // 50 hashes per lookup cover 49 tiles
        }

        [Fact]
        public async Task A_playlist_room_without_a_pool_is_told_to_pick_one()
        {
            var result = await new PlaylistTileSource(new FakeBeatSaverApi()).GetTilesAsync(Request(source: MapSource.Playlist), default);
            Assert.Equal(ErrorCodes.NoMapPool, result.ErrorCode);
        }

        // ---- Map pools ----

        [Fact]
        public void Pools_with_bad_hashes_or_too_many_maps_are_refused()
        {
            Assert.Null(MapPool.TryCreate("x", new List<(string, IReadOnlyList<MapDifficulty>)> { ("not-a-hash", null) }));
            Assert.Null(MapPool.TryCreate("x", new List<(string, IReadOnlyList<MapDifficulty>)>()));
            Assert.Null(MapPool.TryCreate("x", Enumerable.Range(0, MapPool.MaxEntries + 1).Select(i => (FakeBeatSaverApi.Hash(i), (IReadOnlyList<MapDifficulty>)null)).ToList()));

            var pool = MapPool.TryCreate("<b>Mine</b>", new List<(string, IReadOnlyList<MapDifficulty>)>
            {
                (FakeBeatSaverApi.Hash(1).ToUpperInvariant(), null), (FakeBeatSaverApi.Hash(1), new[] { MapDifficulty.Expert })
            });
            Assert.Equal("bMine/b", pool.Name);
            Assert.Equal(MapDifficulty.Expert, Assert.Single(Assert.Single(pool.Entries).Difficulties));
        }

        [Fact]
        public void Only_the_host_sets_the_pool_and_everyone_sees_its_name()
        {
            var room = TestData.LobbyWithTwoTeams();
            Assert.Equal(RoomError.NotHost, room.SetMapPool("b", Pool(3)).Error);
            Assert.Equal(RoomError.InvalidMapPool, room.SetMapPool("a", null).Error);

            Assert.True(room.SetMapPool("a", Pool(3)).Ok);
            var snapshot = RoomSnapshot.From(room, _ => true);
            Assert.Equal(("My Playlist", 3), (snapshot.MapPoolName, snapshot.MapPoolSize));
        }

        [Fact]
        public void Filters_outside_their_ranges_make_settings_invalid()
        {
            Assert.False(new RoomSettings(2, 5, null, filters: new MapFilters(minRating: 1.5)).IsValid);
            Assert.False(new RoomSettings(2, 5, null, filters: new MapFilters(minDifficulty: MapDifficulty.Expert, maxDifficulty: MapDifficulty.Hard)).IsValid);
            Assert.False(new RoomSettings(2, 5, null, filters: new MapFilters(minNps: 9, maxNps: 3)).IsValid);
            Assert.False(new RoomSettings(2, 5, null, filters: new MapFilters(maxLengthSeconds: 5000)).IsValid);
            Assert.True(new RoomSettings(2, 5, null, MapSource.Playlist, new MapFilters(leaderboard: LeaderboardFilter.Ranked)).IsValid);
        }

        [Fact]
        public void Settings_with_filters_round_trip_through_the_protocol()
        {
            var settings = new RoomSettings(3, 4, TimeSpan.FromMinutes(20), MapSource.Playlist,
                new MapFilters(0.5, LeaderboardFilter.BeatLeader, MapDifficulty.Normal, MapDifficulty.Expert, 2, 9, 90, 240));
            var json = ProtocolCodec.Encode(new SetSettingsMessage { Settings = SettingsDto.From(settings) });
            Assert.True(ProtocolCodec.TryDecode(json, out var decoded, out _));

            var back = ((SetSettingsMessage)decoded).Settings.ToSettings();
            Assert.Equal(MapSource.Playlist, back.Source);
            Assert.Equal((0.5, LeaderboardFilter.BeatLeader, MapDifficulty.Normal, 9.0, 240),
                (back.Filters.MinRating, back.Filters.Leaderboard, back.Filters.MinDifficulty, back.Filters.MaxNps, back.Filters.MaxLengthSeconds));
        }

        // ---- The real BeatSaver client's parsing ----

        private sealed class CannedHandler : HttpMessageHandler
        {
            private readonly string _body;
            public Uri LastUri;
            public CannedHandler(string body) { _body = body; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                LastUri = request.RequestUri;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_body) });
            }
        }

        private const string MapJson = "{\"id\":\"1a2b\",\"metadata\":{\"songName\":\"Song\",\"duration\":120},\"stats\":{\"score\":0.9},\"ranked\":true," +
            "\"curatedAt\":\"2026-12-14T18:23:27Z\",\"versions\":[{\"hash\":\"ABCDEF0123456789ABCDEF0123456789ABCDEF01\",\"state\":\"Published\",\"diffs\":[{\"characteristic\":\"Standard\",\"difficulty\":\"ExpertPlus\",\"nps\":7.5,\"ne\":false,\"me\":false,\"vivify\":true,\"maxScore\":812345}]}]}";

        private static BeatSaverApi Api(CannedHandler handler)
        {
            var http = new HttpClient(handler);
            BeatSaverApi.Configure(http, "https://api.example.test");
            return new BeatSaverApi(http);
        }

        [Fact]
        public async Task Search_results_parse_into_maps()
        {
            var handler = new CannedHandler("{\"docs\":[" + MapJson + "]}");
            var page = await Api(handler).RandomMapsAsync(MapFilters.Default, 3, default);

            var diff = Assert.Single(page.Maps).Published.Diffs.Single();
            Assert.Contains("/search/text/3", handler.LastUri.AbsolutePath);
            Assert.True(diff.TryGetDifficulty(out var d) && d == MapDifficulty.ExpertPlus);
            Assert.Equal(812345, diff.MaxScore);
            Assert.Equal(new[] { MapMod.Vivify }, diff.RequiredMods());
            Assert.Equal("2026-12-14T18:23:27Z", page.Maps[0].CuratedAt);
            Assert.Contains("order=Random", handler.LastUri.Query);
            Assert.Equal("api.example.test", handler.LastUri.Host);
        }

        [Fact]
        public async Task A_single_hash_lookup_returns_the_map_itself_and_several_return_a_keyed_object()
        {
            const string hash = "abcdef0123456789abcdef0123456789abcdef01";
            var single = await Api(new CannedHandler(MapJson)).MapsByHashAsync(new[] { hash }, default);
            Assert.Equal("1a2b", single[hash].Id);

            string other = new string('0', 40);
            var several = await Api(new CannedHandler("{\"" + hash + "\":" + MapJson + ",\"" + other + "\":null}"))
                .MapsByHashAsync(new[] { hash, other }, default);
            Assert.Equal("1a2b", Assert.Single(several).Value.Id);
        }
    }

    public class MapListTests
    {
        private const string Hash = "c423aabb9fdb13a22a0296aab3066355ce2be7cf";

        [Theory]
        [InlineData(@"{ ""Hard"": 351555 }", 351555)]
        [InlineData(@"{ ""Expert"": 465635 }", null)]   // another difficulty's
        [InlineData("null", null)]
        public async Task Tiles_carry_their_difficultys_maximum_score(string maxScores, int? expected)
        {
            var file = System.Text.Json.JsonSerializer.Deserialize<MapListFile>(
                $@"{{ ""maps"": [ {{ ""hash"": ""{Hash}"", ""name"": ""Song"", ""difficulties"": [ ""Hard"" ], ""maxScores"": {maxScores} }} ] }}",
                MapListFile.Json);
            // A board needs many maps: the same entry under different hashes
            var maps = Enumerable.Range(0, 49).Select(i => new MapListEntry
            {
                Hash = FakeBeatSaverApi.Hash(i), Name = file.Maps[0].Name, Difficulties = file.Maps[0].Difficulties, MaxScores = file.Maps[0].MaxScores
            }).ToList();

            var result = await new MapListTileSource(maps).GetTilesAsync(new TileRequest(new RoomSettings(teamCount: 2, gridSize: 3, timeLimit: null), null), CancellationToken.None);

            Assert.All(result.Tiles, t => Assert.Equal((MapDifficulty.Hard, expected), (t.Difficulty, t.MaxScore)));
        }

        [Theory]
        [InlineData(@", ""labels"": { ""Hard"": ""Chaos"" }", "Chaos")]
        [InlineData(@", ""labels"": { ""Expert"": ""Chaos"" }", null)]   // another difficulty's
        [InlineData("", null)]                                           // a list made before labels
        public async Task Map_list_tiles_carry_their_difficultys_label(string labels, string expected)
        {
            var file = System.Text.Json.JsonSerializer.Deserialize<MapListFile>(
                $@"{{ ""maps"": [ {{ ""hash"": ""{Hash}"", ""difficulties"": [ ""Hard"" ]{labels} }} ] }}", MapListFile.Json);
            var maps = Enumerable.Range(0, 49).Select(i => new MapListEntry
            {
                Hash = FakeBeatSaverApi.Hash(i), Difficulties = file.Maps[0].Difficulties, Labels = file.Maps[0].Labels
            }).ToList();

            var result = await new MapListTileSource(maps).GetTilesAsync(new TileRequest(new RoomSettings(teamCount: 2, gridSize: 3, timeLimit: null), null), CancellationToken.None);

            Assert.All(result.Tiles, t => Assert.Equal(expected, t.Info.DifficultyLabel));
        }
    }

    public class AsyncStartTests
    {
        /// <summary>A tile source the test finishes by hand.</summary>
        private sealed class ManualTileSource : ITileSource
        {
            public TaskCompletionSource<TileResult> Next = new TaskCompletionSource<TileResult>();
            public int Calls;

            public Task<TileResult> GetTilesAsync(TileRequest request, CancellationToken token)
            {
                Calls++;
                return Next.Task;
            }
        }

        private readonly ManualTileSource _tiles = new ManualTileSource();
        private readonly BingoServer _server;
        private readonly ClientSession _host;
        private readonly FakeLink _link = new FakeLink();

        public AsyncStartTests()
        {
            var options = Options.Create(new BingoServerOptions());
            _server = new BingoServer(new FakeClock(), options, new AddressLimits(options), _tiles);
            _host = _server.Connect(_link);
            _server.Receive(_host, new HelloMessage { PlayerId = "a", Name = "Alice" });
            _server.Receive(_host, new CreateRoomMessage());
            _server.Receive(_host, new SetTeamMessage { Team = 0 });
        }

        private static IReadOnlyList<TileSpec> Tiles(int n) => TestData.Tiles(n);

        [Fact]
        public async Task The_room_shows_preparing_until_the_tiles_arrive_then_starts()
        {
            _server.Receive(_host, new StartGameMessage());
            Assert.True(_link.Room.Preparing);
            Assert.Equal(RoomPhase.Lobby, _link.Room.Phase);

            _tiles.Next.SetResult(TileResult.Of(Tiles(25)));
            await _server.PendingStart.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(_link.Room.Preparing);
            Assert.Equal(RoomPhase.Running, _link.Room.Phase);
        }

        [Fact]
        public void While_preparing_another_start_settings_and_pools_wait()
        {
            _server.Receive(_host, new StartGameMessage());

            _server.Receive(_host, new StartGameMessage());
            Assert.Equal(ErrorCodes.Preparing, _link.LastError.Code);
            _server.Receive(_host, new SetSettingsMessage { Settings = SettingsDto.From(new RoomSettings(2, 3, null)) });
            Assert.Equal(ErrorCodes.Preparing, _link.LastError.Code);
            Assert.Equal(1, _tiles.Calls);
        }

        [Fact]
        public async Task A_failed_pick_tells_the_host_and_leaves_the_room_in_the_lobby()
        {
            _server.Receive(_host, new StartGameMessage());
            _tiles.Next.SetException(new HttpRequestException("BeatSaver is down"));
            await _server.PendingStart.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(ErrorCodes.BeatSaverUnavailable, _link.LastError.Code);
            Assert.False(_link.Room.Preparing);
            Assert.Equal(RoomPhase.Lobby, _link.Room.Phase);
        }

        [Fact]
        public void A_start_refused_up_front_never_asks_for_maps()
        {
            _server.Receive(_host, new SetTeamMessage { Team = null });
            _server.Receive(_host, new StartGameMessage());

            Assert.Equal("noPlayersOnTeams", _link.LastError.Code);
            Assert.Equal(0, _tiles.Calls);
        }

        [Fact]
        public async Task Tiles_that_arrive_after_the_room_closed_are_dropped()
        {
            _server.Receive(_host, new StartGameMessage());
            _server.Receive(_host, new LeaveRoomMessage());
            _link.Clear();

            _tiles.Next.SetResult(TileResult.Of(Tiles(25)));
            await _server.PendingStart.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Empty(_link.Received);
            Assert.Equal(0, _server.RoomCount);
        }

        [Fact]
        public void The_host_sends_a_playlist_and_everyone_sees_it()
        {
            _server.Receive(_host, new SetMapPoolMessage
            {
                Name = "Favorites",
                Maps = Enumerable.Range(0, 30).Select(i => new MapPoolEntryDto { Hash = FakeBeatSaverApi.Hash(i) }).ToList()
            });
            Assert.Equal(("Favorites", 30), (_link.Room.MapPoolName, _link.Room.MapPoolSize));

            _server.Receive(_host, new SetMapPoolMessage { Name = "Bad", Maps = new List<MapPoolEntryDto> { new MapPoolEntryDto { Hash = "zz" } } });
            Assert.Equal("invalidMapPool", _link.LastError.Code);
            Assert.Equal("Favorites", _link.Room.MapPoolName);
        }
    }
}
