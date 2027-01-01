using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Core.Presets;

namespace WindPark.Adapters.Demo;

public sealed record DemoScenarioRecipe(
    string SchemaVersion,
    string ScenarioId,
    string DisplayName,
    string Description,
    string MapId,
    ulong Seed,
    ScenarioBuildoutPreset BuildoutPreset,
    IReadOnlyList<DemoScenarioAction> Actions,
    string? CustomPlantName = null,
    double? CashOverrideUsd = null,
    int? HireTargetCrewCount = null,
    int? TargetSubstationTier = null,
    int? TargetBessRackCount = null,
    int? TargetTurbineCount = null,
    int PrewarmTicks = 0,
    bool StageOverdueInspections = false,
    bool StageDiverseCrewRoster = false,
    IReadOnlyList<string>? Tags = null);

public sealed record DemoScenarioAction(
    string ActionType,
    string? Note = null,
    int? Ticks = null,
    string? TargetEntityId = null,
    string? WeatherPreset = null,
    double? WindSpeedMps = null,
    double? WindDirectionDeg = null,
    double? PrecipitationMmph = null,
    double? AmbientTempC = null,
    double? IcingSeverityPct = null,
    double? DustSmokeIndex = null,
    double? LightningRiskPct = null,
    string? BessMode = null,
    double? CurtailmentLimitMw = null,
    double? YawOffsetDeg = null,
    double? DeratePct = null,
    string? FaultCode = null,
    string? FaultType = null,
    string? SensorState = null,
    string? Mode = null,
    double? ValueNumber = null,
    string? JobActionId = null,
    string? ResponderPool = null,
    string? PriorityTier = null,
    string? Notes = null,
    string? PadId = null,
    string? ModelId = null,
    string? SensorId = null,
    string? Condition = null,
    double? Threshold = null,
    string? Severity = null,
    string? Label = null,
    string? Kind = null,
    string? TargetId = null,
    string? Posture = null,
    string? ContractId = null);

public static class DemoScenarioLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static DemoScenarioRecipe LoadFile(string filePath)
    {
        string json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize<DemoScenarioRecipe>(json, JsonOptions)
            ?? throw new InvalidDataException($"Demo scenario file '{filePath}' deserialized to null.");
    }

    public static IReadOnlyList<DemoScenarioRecipe> LoadAll(string fileOrDirectoryPath, string? onlyScenarioId = null)
    {
        var recipes = new List<DemoScenarioRecipe>();
        if (File.Exists(fileOrDirectoryPath))
        {
            recipes.Add(LoadFile(fileOrDirectoryPath));
        }
        else if (Directory.Exists(fileOrDirectoryPath))
        {
            foreach (string file in Directory.GetFiles(fileOrDirectoryPath, "*.json", SearchOption.TopDirectoryOnly)
                         .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
            {
                recipes.Add(LoadFile(file));
            }
        }
        else
        {
            throw new FileNotFoundException($"Demo scenarios path not found: '{fileOrDirectoryPath}'.");
        }

        if (!string.IsNullOrWhiteSpace(onlyScenarioId))
        {
            string filter = onlyScenarioId.Trim();
            recipes = recipes
                .Where(r => string.Equals(r.ScenarioId, filter, StringComparison.OrdinalIgnoreCase)
                    || (r.Tags is not null && r.Tags.Any(t => string.Equals(t, filter, StringComparison.OrdinalIgnoreCase))))
                .ToList();
        }

        return recipes;
    }
}
