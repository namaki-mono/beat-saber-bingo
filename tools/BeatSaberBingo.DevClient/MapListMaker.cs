using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

/// <summary>
/// Builds the server's map list from a game install's custom levels:
///   dotnet run --project tools/BeatSaberBingo.DevClient -- maplist "D:\...\1.40.8" BeatSaberBingo.Server/maps.dev.json
/// Hashes come from SongCore's own cache (UserData/SongCore/SongHashData.dat), so they match what the game looks up.
/// Keeps Standard difficulties that need no mods (Noodle Extensions, Mapping Extensions, …), each with its maximum score
/// so the board can show percents. Difficulties with chains are left out: their notes score differently.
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
                var (name, files, allLabels) = ReadStandardDifficulties(JsonNode.Parse(File.ReadAllText(info)));
                var maxScores = new Dictionary<string, int>();
                foreach (var (difficulty, file) in files)
                    if (MaxScore(Path.Combine(dir, file)) is int max) maxScores[difficulty] = max;
                if (maxScores.Count == 0) { skipped++; continue; }
                var labels = allLabels.Where(l => maxScores.ContainsKey(l.Key)).ToDictionary(l => l.Key, l => l.Value);
                maps.Add(new { hash = hash.ToLowerInvariant(), name, characteristic = "Standard", difficulties = maxScores.Keys.ToList(), maxScores, labels });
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

    /// <summary>A difficulty's unmodified maximum score, or null when it has no notes or has chains.</summary>
    private static int? MaxScore(string path)
    {
        if (!File.Exists(path)) return null;
        var map = JsonNode.Parse(File.ReadAllText(path));
        // v2 lists bombs (type 3) with the notes; v3 and v4 keep them apart
        int notes = map?["_notes"] is JsonArray old
            ? old.Count(n => n?["_type"]?.GetValue<int>() is 0 or 1)
            : (map?["colorNotes"] as JsonArray)?.Count ?? 0;
        int chains = ((map?["burstSliders"] ?? map?["chains"]) as JsonArray)?.Count ?? 0;
        return notes == 0 || chains > 0 ? null : MaxScore(notes);
    }

    /// <summary>115 a note, with the multiplier at x1 for the first note, x2 for the next 4, x4 for the next 8, then x8.</summary>
    private static int MaxScore(int notes) =>
        115 * (Math.Min(notes, 1) + 2 * Math.Clamp(notes - 1, 0, 4) + 4 * Math.Clamp(notes - 5, 0, 8) + 8 * Math.Max(notes - 13, 0));

    /// <summary>
    /// The song name and its Standard difficulties without mod requirements, each with its file, and the mapper's
    /// names for those that have one, for v2/v3 (underscored keys) and v4 Info.dat.
    /// </summary>
    private static (string name, Dictionary<string, string> files, Dictionary<string, string> labels) ReadStandardDifficulties(JsonNode info)
    {
        var result = new Dictionary<string, string>();
        var labels = new Dictionary<string, string>();
        if (info?["_difficultyBeatmapSets"] is JsonArray sets)
        {
            string name = info["_songName"]?.GetValue<string>();
            foreach (var set in sets)
            {
                if (set?["_beatmapCharacteristicName"]?.GetValue<string>() != "Standard") continue;
                foreach (var diff in set["_difficultyBeatmaps"]?.AsArray() ?? new JsonArray())
                    Add(diff?["_difficulty"]?.GetValue<string>(), diff?["_beatmapFilename"]?.GetValue<string>(), diff?["_customData"]?["_requirements"] as JsonArray,
                        diff?["_customData"]?["_difficultyLabel"]?.GetValue<string>());
            }
            return (name, result, labels);
        }
        if (info?["difficultyBeatmaps"] is JsonArray beatmaps)
        {
            string name = info["song"]?["title"]?.GetValue<string>();
            foreach (var diff in beatmaps)
            {
                if (diff?["characteristic"]?.GetValue<string>() != "Standard") continue;
                Add(diff["difficulty"]?.GetValue<string>(), diff["beatmapDataFilename"]?.GetValue<string>(), diff["customData"]?["requirements"] as JsonArray,
                    diff["customData"]?["difficultyLabel"]?.GetValue<string>());
            }
            return (name, result, labels);
        }
        return (null, result, labels);

        void Add(string difficulty, string file, JsonArray requirements, string label)
        {
            if (file == null || difficulty == null || !Difficulties.Contains(difficulty)) return;
            if (requirements != null && requirements.Count > 0) return;   // needs a mod: not for bingo
            if (result.TryAdd(difficulty, file) && !string.IsNullOrWhiteSpace(label)) labels[difficulty] = label.Trim();
        }
    }
}
