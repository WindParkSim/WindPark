using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindPark.Adapters.Demo;

public enum ScreenshotTargetKind
{
    MAIN_WINDOW,
    DIALOG,
    ELEMENT
}

public sealed record ScreenshotManifestDocument(
    string SchemaVersion,
    string ManifestId,
    string Description,
    IReadOnlyList<ScreenshotShotSpec> Shots);

public sealed record ScreenshotShotSpec(
    string Id,
    string DemoScenarioId,
    string CategoryFolder,
    string Filename,
    ScreenshotTargetKind TargetKind,
    string Description,
    IReadOnlyList<string> Tags,
    string? DialogKey = null,
    string? ElementName = null,
    int PaddingPx = 8,
    ScreenshotWindowSetup? WindowSetup = null,
    IReadOnlyList<ScreenshotAnnotationSpec>? Annotations = null,
    IReadOnlyList<string>? FeaturedControls = null,
    string? ReadmeOutputPath = null,
    string? SiteOutputPath = null,
    int? RenderScaleOverride = null);

public sealed record ScreenshotWindowSetup(
    int Width = 1920,
    int Height = 1080,
    string? MapTab = null,
    string? BottomTab = null,
    string? WakeMode = null,
    string? SelectedTurbineId = null,
    int? SelectedAlarmIndex = null,
    string? DialogTargetId = null,
    string? DialogSubTab = null,
    bool EnableDebugTags = false,
    string? Theme = null);

public sealed record ScreenshotAnnotationSpec(
    string TargetElement,
    string Style = "BOX",
    string ColorToken = "ACCENT_TEAL",
    string? BadgeText = null,
    string? Label = null,
    string LabelPosition = "TOP_LEFT");

public static class ScreenshotManifestLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static ScreenshotManifestDocument LoadFile(string filePath)
    {
        string json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize<ScreenshotManifestDocument>(json, JsonOptions)
            ?? throw new InvalidDataException($"Screenshot manifest '{filePath}' deserialized to null.");
    }

    public static IReadOnlyList<ScreenshotShotSpec> LoadAllShots(string fileOrDirectoryPath, string? onlyFilter = null)
    {
        var allShots = new List<ScreenshotShotSpec>();
        if (File.Exists(fileOrDirectoryPath))
        {
            allShots.AddRange(LoadFile(fileOrDirectoryPath).Shots);
        }
        else if (Directory.Exists(fileOrDirectoryPath))
        {
            foreach (string file in Directory.GetFiles(fileOrDirectoryPath, "*.json", SearchOption.TopDirectoryOnly)
                         .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
            {
                allShots.AddRange(LoadFile(file).Shots);
            }
        }
        else
        {
            throw new FileNotFoundException($"Screenshot manifest path not found: '{fileOrDirectoryPath}'.");
        }

        if (!string.IsNullOrWhiteSpace(onlyFilter))
        {
            string[] tokens = onlyFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            allShots = allShots
                .Where(shot => tokens.Any(tok =>
                    string.Equals(shot.Id, tok, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(shot.DemoScenarioId, tok, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(shot.CategoryFolder, tok, StringComparison.OrdinalIgnoreCase)
                    || shot.Tags.Any(t => string.Equals(t, tok, StringComparison.OrdinalIgnoreCase))))
                .ToList();
        }

        return allShots;
    }
}
