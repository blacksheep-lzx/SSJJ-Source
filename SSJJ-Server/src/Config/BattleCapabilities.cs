using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SSJJ.Server.Config;

internal sealed record BattleModeCapability(
    int Id,
    string Key,
    string[] Aliases,
    [property: JsonPropertyName("requires_bombsites")] bool RequiresBombsites,
    [property: JsonPropertyName("only_scene")] int? OnlyScene)
{
    [JsonPropertyName("sub_race_type")] public int SubRaceType { get; init; }
    [JsonPropertyName("default_scene")] public int? DefaultScene { get; init; }
    [JsonPropertyName("win_score")] public int? WinScore { get; init; }
    [JsonPropertyName("player_num")] public int? PlayerNum { get; init; }
    [JsonPropertyName("melee_weapons")] public string[] MeleeWeapons { get; init; } = [];
}

internal sealed record BattleEntryCapability(
    [property: JsonPropertyName("only_mode")] int? OnlyMode,
    [property: JsonPropertyName("only_scene")] int? OnlyScene);

internal sealed record BattleCoverage(
    string Entry,
    [property: JsonPropertyName("race_type")] int RaceType,
    [property: JsonPropertyName("scene_id")] int SceneId,
    string Status,
    string Evidence);

internal sealed class BattleCapabilities
{
    public int Version { get; init; }
    public BattleModeCapability[] Modes { get; init; } = [];
    [JsonPropertyName("restricted_scenes")] public Dictionary<int, int> RestrictedScenes { get; init; } = [];
    [JsonPropertyName("scene_entries")] public Dictionary<int, string> SceneEntries { get; init; } = [];
    public Dictionary<string, BattleEntryCapability> Entries { get; init; } = [];
    public BattleCoverage[] Coverage { get; init; } = [];

    private static readonly Lazy<BattleCapabilities> Catalog = new(Read);
    public static BattleCapabilities Current => Catalog.Value;

    public BattleModeCapability? FindMode(int id, int subRaceType = 0) => Modes.FirstOrDefault(mode =>
        mode.Id == id && (subRaceType == 0 || mode.SubRaceType == subRaceType));

    public BattleModeCapability? FindMode(string? name)
    {
        name = name?.Trim();
        if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
            return FindMode(id);

        return Modes.FirstOrDefault(mode =>
            string.Equals(mode.Key, name, StringComparison.OrdinalIgnoreCase)
            || mode.Aliases.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    public string? CheckPair(string entry, BattleModeCapability mode, int scene)
    {
        if (!Entries.TryGetValue(entry, out var policy))
            return $"Unknown battle entry {entry}.";
        if ((policy.OnlyMode is int onlyMode && onlyMode != mode.Id)
            || (policy.OnlyScene is int onlyScene && onlyScene != scene))
            return $"Entry {entry} does not support race_type={mode.Id}, scene_id={scene}.";
        if (SceneEntries.TryGetValue(scene, out var requiredEntry) && requiredEntry != entry)
            return $"map{scene} is reserved for the {requiredEntry} entry.";
        if ((mode.OnlyScene is int requiredScene && requiredScene != scene)
            || (RestrictedScenes.TryGetValue(scene, out int requiredMode) && requiredMode != mode.Id))
            return $"Mode {mode.Key} (race_type={mode.Id}) is incompatible with map{scene}.";
        return Coverage.FirstOrDefault(row => row.Entry == entry && row.RaceType == mode.Id
            && row.SceneId == scene && row.Status == "unavailable")?.Evidence;
    }

    private static BattleCapabilities Read()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Data", "battle_capabilities.json");
        var catalog = JsonSerializer.Deserialize<BattleCapabilities>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (catalog is not { Version: 1 } || catalog.Modes.Length == 0)
            throw new InvalidDataException($"Incompatible battle capability catalog: {path}.");
        return catalog;
    }
}
