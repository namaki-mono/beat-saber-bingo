using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

/// <summary>
/// Builds the server's map list from a game install's custom levels:
///   dotnet run --project tools/BeatSaberBingo.DevClient -- maplist "D:\...\1.40.8" BeatSaberBingo.Server/maps.dev.json
/// Hashes come from SongCore's own cache (UserData/SongCore/SongHashData.dat), so they match what the game looks up.
/// Keeps Standard difficulties that need no mods (Noodle Extensions, Mapping Extensions, …), each with its maximum score
/// so the board can show percents, and its numbers (notes, bombs, ...) for the tile pop-up. Difficulties with chains are left out: their notes score differently.
/// </summary>
internal static class MapListMaker
{
    private static readonly string[] Difficulties = { "Easy", "Normal", "Hard", "Expert", "ExpertPlus" };

    public static int Run(string gameDir, string outPath)
    {
        string hashFile = Path.Combine(gameDir, "UserData", "SongCore", "SongHashData.dat");
        if (!File.Exists(hashFile))
        {
            Console.WriteLine($"No SongCore hash cache at {hashFile}. Start the game once so SongCore builds it.");
            return 1;
        }

        var cache = JsonNode.Parse(File.ReadAllText(hashFile))?.AsObject();
        // Song lengths are only in SongCore's other cache, by level id ("custom_level_HASH")
        string durationFile = Path.Combine(gameDir, "UserData", "SongCore", "SongDurationCache.dat");
        var durations = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(durationFile))
            foreach (var (_, entry) in JsonNode.Parse(File.ReadAllText(durationFile)).AsObject())
                if (entry?["id"]?.GetValue<string>() is { } id && entry["duration"] is { } seconds) durations[id] = seconds.GetValue<double>();

        var maps = new List<object>();
        int skipped = 0;
        foreach (var (relativePath, entry) in cache)
        {
            string hash = entry?["songHash"]?.GetValue<string>();
            // Paths are stored relative to the game folder (".\Beat Saber_Data\CustomLevels\…")
            string dir = Path.GetFullPath(Path.Combine(gameDir, relativePath.Replace('\\', Path.DirectorySeparatorChar)));
            string info = Directory.Exists(dir) ? Directory.GetFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals("Info.dat", StringComparison.OrdinalIgnoreCase)) : null;
            if (string.IsNullOrEmpty(hash) || info == null) { skipped++; continue; }

            try
            {
                var infoJson = JsonNode.Parse(File.ReadAllText(info));
                var (name, bpm, files, allLabels, jumpSpeeds) = ReadStandardDifficulties(infoJson);
                var (subName, author, mapper) = ReadCredits(infoJson);
                int? duration = durations.TryGetValue("custom_level_" + hash, out double length) ? (int)Math.Round(length) : null;
                var maxScores = new Dictionary<string, int>();
                var stats = new Dictionary<string, object>();
                foreach (var (difficulty, file) in files)
                {
                    if (Read(Path.Combine(dir, file)) is not { } map) continue;
                    maxScores[difficulty] = MaxScore(map.Notes);
                    double seconds = bpm > 0 ? map.Beats * 60 / bpm.Value : 0;
                    stats[difficulty] = new
                    {
                        nps = seconds > 0 ? Math.Round(map.Notes / seconds, 3) : (double?)null,
                        notes = map.Notes, walls = map.Walls, bombs = map.Bombs,
                        njs = jumpSpeeds.TryGetValue(difficulty, out double njs) ? njs : (double?)null
                    };
                }
                if (maxScores.Count == 0) { skipped++; continue; }
                var labels = allLabels.Where(l => maxScores.ContainsKey(l.Key)).ToDictionary(l => l.Key, l => l.Value);
                maps.Add(new { hash = hash.ToLowerInvariant(), name, subName, author, mapper, bpm, duration, characteristic = "Standard", difficulties = maxScores.Keys.ToList(), maxScores, labels, stats });
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException || e is IOException)
            {
                skipped++;
            }
        }

        var json = JsonSerializer.Serialize(new { maps }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(outPath, json);
        Console.WriteLine($"Wrote {maps.Count} maps to {outPath} ({skipped} skipped: missing, no plain Standard difficulty, or unreadable).");
        return 0;
    }

    /// <summary>What a difficulty holds, with the beats from its first note to its last. Null when it has no notes or has chains.</summary>
    private static (int Notes, int Walls, int Bombs, double Beats)? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var map = JsonNode.Parse(File.ReadAllText(path));
        // v2 lists bombs (type 3) with the notes; v3 and v4 keep them apart
        var old = map?["_notes"] as JsonArray;
        var notes = old != null
            ? old.Where(n => n?["_type"]?.GetValue<int>() is 0 or 1).ToList()
            : (map?["colorNotes"] as JsonArray)?.ToList() ?? new List<JsonNode>();
        int chains = ((map?["burstSliders"] ?? map?["chains"]) as JsonArray)?.Count ?? 0;
        if (notes.Count == 0 || chains > 0) return null;

        int bombs = old != null ? old.Count(n => n?["_type"]?.GetValue<int>() == 3) : (map["bombNotes"] as JsonArray)?.Count ?? 0;
        int walls = ((map["_obstacles"] ?? map["obstacles"]) as JsonArray)?.Count ?? 0;
        // v3 and v4 may leave out a beat of 0
        var beats = notes.Select(n => (n?["_time"] ?? n?["b"])?.GetValue<double>() ?? 0).ToList();
        return (notes.Count, walls, bombs, beats.Max() - beats.Min());
    }

    /// <summary>115 a note, with the multiplier at x1 for the first note, x2 for the next 4, x4 for the next 8, then x8.</summary>
    private static int MaxScore(int notes) =>
        115 * (Math.Min(notes, 1) + 2 * Math.Clamp(notes - 1, 0, 4) + 4 * Math.Clamp(notes - 5, 0, 8) + 8 * Math.Max(notes - 13, 0));

    /// <summary>The song's second title, its artist and its mappers, for v2/v3 and v4 Info.dat.</summary>
    private static (string subName, string author, string mapper) ReadCredits(JsonNode info)
    {
        if (info?["song"] is not JsonObject song)
            return (Text(info?["_songSubName"]), Text(info?["_songAuthorName"]), Text(info?["_levelAuthorName"]));
        var mappers = (info["difficultyBeatmaps"] as JsonArray ?? new JsonArray())
            .SelectMany(d => d?["beatmapAuthors"]?["mappers"] as JsonArray ?? new JsonArray()).Select(Text).Where(m => m != null).Distinct();
        return (Text(song["subTitle"]), Text(song["author"]), Text(string.Join(", ", mappers)));

        static string Text(JsonNode node) => string.IsNullOrWhiteSpace(node?.GetValue<string>()) ? null : node.GetValue<string>().Trim();
    }

    /// <summary>
    /// The song name, its tempo and its Standard difficulties without mod requirements, each with its file, note jump speed
    /// and the mapper's name when it has one, for v2/v3 (underscored keys) and v4 Info.dat.
    /// </summary>
    private static (string name, double? bpm, Dictionary<string, string> files, Dictionary<string, string> labels, Dictionary<string, double> jumpSpeeds) ReadStandardDifficulties(JsonNode info)
    {
        var result = new Dictionary<string, string>();
        var labels = new Dictionary<string, string>();
        var speeds = new Dictionary<string, double>();
        if (info?["_difficultyBeatmapSets"] is JsonArray sets)
        {
            string name = info["_songName"]?.GetValue<string>();
            foreach (var set in sets)
            {
                if (set?["_beatmapCharacteristicName"]?.GetValue<string>() != "Standard") continue;
                foreach (var diff in set["_difficultyBeatmaps"]?.AsArray() ?? new JsonArray())
                    Add(diff?["_difficulty"]?.GetValue<string>(), diff?["_beatmapFilename"]?.GetValue<string>(), diff?["_customData"]?["_requirements"] as JsonArray,
                        diff?["_customData"]?["_difficultyLabel"]?.GetValue<string>(), diff?["_noteJumpMovementSpeed"]?.GetValue<double>());
            }
            return (name, info["_beatsPerMinute"]?.GetValue<double>(), result, labels, speeds);
        }
        if (info?["difficultyBeatmaps"] is JsonArray beatmaps)
        {
            string name = info["song"]?["title"]?.GetValue<string>();
            foreach (var diff in beatmaps)
            {
                if (diff?["characteristic"]?.GetValue<string>() != "Standard") continue;
                Add(diff["difficulty"]?.GetValue<string>(), diff["beatmapDataFilename"]?.GetValue<string>(), diff["customData"]?["requirements"] as JsonArray,
                    diff["customData"]?["difficultyLabel"]?.GetValue<string>(), diff["noteJumpMovementSpeed"]?.GetValue<double>());
            }
            return (name, info["audio"]?["bpm"]?.GetValue<double>(), result, labels, speeds);
        }
        return (null, null, result, labels, speeds);

        void Add(string difficulty, string file, JsonArray requirements, string label, double? jumpSpeed)
        {
            if (file == null || difficulty == null || !Difficulties.Contains(difficulty)) return;
            if (requirements != null && requirements.Count > 0) return;   // needs a mod: not for bingo
            if (!result.TryAdd(difficulty, file)) return;
            if (!string.IsNullOrWhiteSpace(label)) labels[difficulty] = label.Trim();
            if (jumpSpeed > 0) speeds[difficulty] = jumpSpeed.Value;
        }
    }
}
