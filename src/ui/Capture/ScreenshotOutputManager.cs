using System.IO;
using System.Text;
using WindPark.Adapters.Demo;
using WindPark.Contracts.Runtime;

namespace WindPark.UI.Capture;

public sealed record CapturedAssetRecord(
    ScreenshotShotSpec Spec,
    string RelativePngPath,
    string RelativeTxtPath,
    int PixelWidth,
    int PixelHeight,
    int ScaleFactor,
    string MapTitle,
    int DayNumber,
    int MinuteOfDay,
    long Tick,
    int TurbineCount,
    double PoiExportMw,
    int ActiveAlarmCount);

public sealed record PruneSummary(
    int DeletedFileCount,
    int DeletedDirectoryCount);

/// <summary>
/// Manages safe, strictly contained output paths, paired .txt sidecar descriptions,
/// root INDEX.txt catalog generation, and automatic stale-file/empty-folder pruning
/// for BL-053 automated screenshot runs.
/// </summary>
public static class ScreenshotOutputManager
{
    public static string ResolveContainedPath(string outputRootDir, string categoryFolder, string filename)
    {
        if (string.IsNullOrWhiteSpace(outputRootDir))
        {
            throw new ArgumentException("Output root directory is required.", nameof(outputRootDir));
        }

        string rootFull = Path.GetFullPath(outputRootDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        string safeCategory = (categoryFolder ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
        if (safeCategory.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(static s => s is "." or ".."))
        {
            throw new ArgumentException($"Unsafe categoryFolder '{categoryFolder}'.", nameof(categoryFolder));
        }

        string safeFilename = Path.GetFileName((filename ?? string.Empty).Trim());
        if (string.IsNullOrWhiteSpace(safeFilename)
            || !string.Equals(safeFilename, (filename ?? string.Empty).Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException($"Unsafe filename '{filename}'.", nameof(filename));
        }

        string combined = string.IsNullOrEmpty(safeCategory)
            ? Path.Combine(rootFull, safeFilename)
            : Path.Combine(rootFull, safeCategory.Replace('/', Path.DirectorySeparatorChar), safeFilename);

        string fullTarget = Path.GetFullPath(combined);
        string requiredPrefix = rootFull + Path.DirectorySeparatorChar;
        if (!fullTarget.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Target screenshot path '{fullTarget}' escapes output root '{rootFull}'.");
        }

        return fullTarget;
    }

    public static string BuildSidecarText(CapturedAssetRecord record)
    {
        var spec = record.Spec;
        var sb = new StringBuilder();
        sb.AppendLine($"Shot ID          : {spec.Id}");
        sb.AppendLine($"Image File       : {record.RelativePngPath}");
        sb.AppendLine($"Category         : {spec.CategoryFolder}");
        sb.AppendLine($"Capture Target   : {spec.TargetKind}"
            + (string.IsNullOrWhiteSpace(spec.DialogKey) ? "" : $" ({spec.DialogKey})")
            + (string.IsNullOrWhiteSpace(spec.ElementName) ? "" : $" [{spec.ElementName}]"));
        sb.AppendLine($"Resolution       : {record.PixelWidth}x{record.PixelHeight} ({record.ScaleFactor}x / {record.ScaleFactor * 96} DPI)");
        sb.AppendLine($"Demo Scenario    : {spec.DemoScenarioId}");
        sb.AppendLine($"Active Map       : {record.MapTitle}");
        sb.AppendLine($"Sim Timestamp    : Day {record.DayNumber} ({record.MinuteOfDay / 60:D2}:{record.MinuteOfDay % 60:D2}) | Tick {record.Tick}");
        sb.AppendLine($"Plant Telemetry  : {record.TurbineCount} Turbines | POI {record.PoiExportMw:F1} MW | {record.ActiveAlarmCount} Active Alarm(s)");
        sb.AppendLine($"Tags             : {string.Join(", ", spec.Tags)}");
        if (!string.IsNullOrWhiteSpace(spec.ReadmeOutputPath))
        {
            sb.AppendLine($"README Sync Path : {spec.ReadmeOutputPath}");
        }

        sb.AppendLine();
        sb.AppendLine("Description:");
        sb.AppendLine($"  {spec.Description}");

        if (spec.FeaturedControls is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Featured UI Controls & Highlights:");
            foreach (string item in spec.FeaturedControls)
            {
                sb.AppendLine($"  - {item}");
            }
        }

        if (spec.Annotations is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Overlay Callouts:");
            foreach (var ann in spec.Annotations)
            {
                string badge = string.IsNullOrWhiteSpace(ann.BadgeText) ? "*" : $"[{ann.BadgeText}]";
                string label = string.IsNullOrWhiteSpace(ann.Label) ? ann.TargetElement : $"{ann.Label} ({ann.TargetElement})";
                sb.AppendLine($"  {badge} {label} [{ann.Style} / {ann.ColorToken}]");
            }
        }

        return sb.ToString();
    }

    public static string BuildIndexText(IReadOnlyList<CapturedAssetRecord> records, int scaleFactor)
    {
        var sb = new StringBuilder();
        sb.AppendLine("======================================================================");
        sb.AppendLine(" WindPark Automated Screenshot Library — INDEX");
        sb.AppendLine("======================================================================");
        sb.AppendLine($" Total Assets : {records.Count}");
        sb.AppendLine($" Render Scale : {scaleFactor}x ({scaleFactor * 96} DPI)");
        sb.AppendLine($" Categories   : {records.Select(static r => r.Spec.CategoryFolder).Distinct(StringComparer.OrdinalIgnoreCase).Count()}");
        sb.AppendLine("======================================================================");
        sb.AppendLine();

        foreach (var group in records
                     .GroupBy(static r => r.Spec.CategoryFolder, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(static g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine($"[{group.Key}]");
            foreach (var rec in group.OrderBy(static r => r.Spec.Filename, StringComparer.OrdinalIgnoreCase))
            {
                string readmeTag = string.IsNullOrWhiteSpace(rec.Spec.ReadmeOutputPath)
                    ? string.Empty
                    : $"  -> README: {rec.Spec.ReadmeOutputPath}";
                sb.AppendLine($"  - {rec.RelativePngPath} ({rec.PixelWidth}x{rec.PixelHeight}, {rec.Spec.TargetKind})");
                sb.AppendLine($"    ID: {rec.Spec.Id} | Scenario: {rec.Spec.DemoScenarioId} | Tags: {string.Join(", ", rec.Spec.Tags)}{readmeTag}");
                sb.AppendLine($"    {rec.Spec.Description}");
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static void WriteSidecar(string pngFullPath, CapturedAssetRecord record)
    {
        string txtPath = Path.ChangeExtension(pngFullPath, ".txt");
        File.WriteAllText(txtPath, BuildSidecarText(record), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public static void WriteIndex(string outputRootDir, IReadOnlyList<CapturedAssetRecord> records, int scaleFactor)
    {
        Directory.CreateDirectory(outputRootDir);
        string indexPath = Path.Combine(Path.GetFullPath(outputRootDir), "INDEX.txt");
        File.WriteAllText(indexPath, BuildIndexText(records, scaleFactor), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// Removes stale .png and .txt files (and resulting empty directories) under outputRootDir
    /// that are not in expectedRelativePaths. Never touches files outside outputRootDir.
    /// </summary>
    public static PruneSummary PruneStaleAssets(
        string outputRootDir,
        ISet<string> expectedRelativePaths)
    {
        if (!Directory.Exists(outputRootDir))
        {
            return new PruneSummary(0, 0);
        }

        string rootFull = Path.GetFullPath(outputRootDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string requiredPrefix = rootFull + Path.DirectorySeparatorChar;

        var normalizedExpected = expectedRelativePaths
            .Select(static p => p.Replace('\\', '/').TrimStart('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        normalizedExpected.Add("INDEX.txt");

        int deletedFiles = 0;
        foreach (string file in Directory.GetFiles(rootFull, "*", SearchOption.AllDirectories))
        {
            string fullFile = Path.GetFullPath(file);
            if (!fullFile.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string ext = Path.GetExtension(fullFile);
            if (!string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string rel = Path.GetRelativePath(rootFull, fullFile).Replace('\\', '/');
            if (!normalizedExpected.Contains(rel))
            {
                File.Delete(fullFile);
                deletedFiles++;
            }
        }

        int deletedDirs = 0;
        foreach (string dir in Directory.GetDirectories(rootFull, "*", SearchOption.AllDirectories)
                     .OrderByDescending(static d => d.Length))
        {
            string fullDir = Path.GetFullPath(dir);
            if (!fullDir.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!Directory.EnumerateFileSystemEntries(fullDir).Any())
            {
                Directory.Delete(fullDir);
                deletedDirs++;
            }
        }

        return new PruneSummary(deletedFiles, deletedDirs);
    }

    public static CapturedAssetRecord CreateRecord(
        ScreenshotShotSpec spec,
        int pixelWidth,
        int pixelHeight,
        int scaleFactor,
        ScadaSnapshot snapshot,
        string mapTitle)
    {
        string safeCat = spec.CategoryFolder.Trim().Replace('\\', '/').Trim('/');
        string relPng = string.IsNullOrEmpty(safeCat) ? spec.Filename : $"{safeCat}/{spec.Filename}";
        string relTxt = Path.ChangeExtension(relPng, ".txt").Replace('\\', '/');

        return new CapturedAssetRecord(
            Spec: spec,
            RelativePngPath: relPng,
            RelativeTxtPath: relTxt,
            PixelWidth: pixelWidth,
            PixelHeight: pixelHeight,
            ScaleFactor: scaleFactor,
            MapTitle: mapTitle,
            DayNumber: snapshot.WeatherSite.DayNumber,
            MinuteOfDay: snapshot.WeatherSite.MinuteOfDay,
            Tick: snapshot.Tick,
            TurbineCount: snapshot.TurbineFleet.Turbines.Count,
            PoiExportMw: snapshot.PlantKpis.TotalOutputMw,
            ActiveAlarmCount: snapshot.SafeActiveAlerts.Count);
    }
}
