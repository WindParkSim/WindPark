using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindPark.Headless.Playtester;

public sealed record PlaytestManifest(
    [property: JsonPropertyName("schemaVersion")] string SchemaVersion,
    [property: JsonPropertyName("procedures")] IReadOnlyList<PlaytestProcedure> Procedures);

public sealed record PlaytestProcedure(
    [property: JsonPropertyName("specType")] string SpecType,
    [property: JsonPropertyName("specId")] string SpecId,
    [property: JsonPropertyName("procedureId")] string ProcedureId,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("setup")] PlaytestSetup Setup,
    [property: JsonPropertyName("steps")] IReadOnlyList<PlaytestStep> Steps);

public sealed record PlaytestSetup(
    [property: JsonPropertyName("mapId")] string MapId,
    [property: JsonPropertyName("seed")] ulong Seed,
    [property: JsonPropertyName("minutesPerTick")] int? MinutesPerTick = null,
    [property: JsonPropertyName("initialWindMps")] double? InitialWindMps = null,
    [property: JsonPropertyName("saveFixture")] string? SaveFixture = null);

public sealed record PlaytestStep(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("targetEntityId")] string? TargetEntityId = null,
    [property: JsonPropertyName("immediate")] bool? Immediate = null,
    [property: JsonPropertyName("ticks")] int? Ticks = null,
    [property: JsonPropertyName("maxTicks")] int? MaxTicks = null,
    [property: JsonPropertyName("alarmCode")] string? AlarmCode = null,
    [property: JsonPropertyName("alarmEverSeen")] bool? AlarmEverSeen = null,
    [property: JsonPropertyName("workOrderCompleted")] bool? WorkOrderCompleted = null,
    [property: JsonPropertyName("commandType")] string? CommandType = null,
    [property: JsonPropertyName("targetEngine")] string? TargetEngine = null,
    [property: JsonPropertyName("issuer")] string? Issuer = null,
    [property: JsonPropertyName("payload")] IReadOnlyDictionary<string, string>? Payload = null,
    [property: JsonPropertyName("path")] string? Path = null,
    [property: JsonPropertyName("op")] string? Op = null,
    [property: JsonPropertyName("value")] JsonElement? Value = null,
    [property: JsonPropertyName("message")] string? Message = null);

public sealed record PlaytestAssertionResult(
    bool Passed,
    string Description,
    string Expected,
    string Actual);

public sealed record PlaytestProcedureResult(
    string ProcedureId,
    string SpecType,
    string SpecId,
    string MapId,
    ulong Seed,
    long FinalTick,
    bool Passed,
    IReadOnlyList<string> Failures,
    IReadOnlyList<string> AlarmsSeen,
    int ActiveAlarmCount,
    int CompletedWorkOrders,
    bool ChaosFirewallIntact,
    bool NoNaNOrInfinity,
    double ElapsedMs);

public static class PlaytestManifestLoader
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static PlaytestManifest Load(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException($"Playtest manifest not found at '{manifestPath}'.", manifestPath);
        }

        string json = File.ReadAllText(manifestPath);
        return JsonSerializer.Deserialize<PlaytestManifest>(json, SerializerOptions)
            ?? throw new InvalidDataException($"Failed to parse playtest manifest '{manifestPath}'.");
    }

    public static string LocateDefaultManifestPath(string repoRoot) =>
        Path.Combine(repoRoot, "tests", "fixtures", "playtest-procedures.json");
}
