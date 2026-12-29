using System.Text.RegularExpressions;
using WindPark.Contracts.Domains;
using WindPark.Core.Presets;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Permanent guardrails ensuring Tier-3 OT controller IDs, SupervisionModuleIds, catalog presets,
/// and hardcoded engine metadata strings remain aligned with ControllerModuleCatalog and SensorCatalog.
/// </summary>
public sealed partial class OtControllerAndSensorIdHygieneTests
{
    [Fact]
    public void AllControllerCatalogDefinitions_UseUnifiedCanonicalSupervisionModuleIds()
    {
        var allDefs = new List<ControllerModuleDefinition>();
        allDefs.AddRange(ControllerModuleCatalog.WeatherModules);
        allDefs.AddRange(ControllerModuleCatalog.BuildPlantModules(
            isSubstationBuilt: true,
            isBessBuilt: true,
            isUpsBuilt: true,
            isAtsBuilt: true,
            isDieselBuilt: true,
            activeFeederIds: ["FDR-001", "FDR-002"]));
        allDefs.AddRange(ControllerModuleCatalog.CreateTurbineModules("TUR-001", DrivetrainArchetype.GEARED_DFIG));
        allDefs.AddRange(ControllerModuleCatalog.CreateTurbineModules("TUR-002", DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS));

        Assert.NotEmpty(allDefs);
        foreach (var def in allDefs)
        {
            Assert.Equal(def.ControllerModuleId, def.SupervisionModuleId);
            Assert.NotNull(ControllerModuleCatalog.ResolveByModuleId(
                def.ControllerModuleId,
                def.HostEntityId == "TUR-002"
                    ? DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
                    : DrivetrainArchetype.GEARED_DFIG));
        }
    }

    [Fact]
    public void AllCatalogEventsAndWrenches_UseCanonicalResolvableTier3ControllerIds()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var events = MapPresetLoader.DiscoverAllEvents(dataDir);
        var wrenches = MapPresetLoader.DiscoverAllWrenches(dataDir);

        Assert.NotEmpty(events);
        Assert.NotEmpty(wrenches);

        foreach (var ev in events)
        {
            foreach (var rawCtrl in ev.OtHierarchyMapping.Tier3Controllers ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(rawCtrl) || string.Equals(rawCtrl, "NONE", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string resolvedId = rawCtrl.Replace("{uid}", "TUR-001", StringComparison.Ordinal);
                Assert.True(
                    ControllerModuleCatalog.ResolveByModuleId(resolvedId) is not null,
                    $"Event '{ev.EventId}' references non-canonical tier3Controller '{rawCtrl}' (resolved '{resolvedId}').");
            }
        }

        foreach (var wr in wrenches)
        {
            string? rawCtrl = wr.OtHierarchyMapping.Tier3Controller;
            if (string.IsNullOrWhiteSpace(rawCtrl) || string.Equals(rawCtrl, "NONE", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string resolvedId = rawCtrl.Replace("{uid}", "TUR-001", StringComparison.Ordinal);
            Assert.True(
                ControllerModuleCatalog.ResolveByModuleId(resolvedId) is not null,
                $"Wrench '{wr.WrenchId}' references non-canonical tier3Controller '{rawCtrl}' (resolved '{resolvedId}').");
        }
    }

    [Fact]
    public void AllEngineHardcodedControllerAndSensorIds_ResolveToCanonicalCatalog()
    {
        string repoRoot = LocateRepoRoot();
        string enginesDir = Path.Combine(repoRoot, "src", "engines");
        string domainsDir = Path.Combine(repoRoot, "src", "contracts", "Domains");

        var staticSensorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dynamicSensorSuffixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string path in Directory.GetFiles(domainsDir, "Sensor*.cs"))
        {
            string text = File.ReadAllText(path);
            foreach (Match m in StaticSensorIdRegex().Matches(text))
            {
                staticSensorIds.Add(m.Groups[1].Value);
            }
            foreach (Match m in DynamicSensorSuffixRegex().Matches(text))
            {
                string suf = m.Groups[1].Success
                    ? m.Groups[1].Value
                    : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                dynamicSensorSuffixes.Add(suf);
            }
        }

        foreach (string path in Directory.GetFiles(enginesDir, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(repoRoot, path);
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];

                Assert.False(line.Contains("MET-001-RTU-01", StringComparison.Ordinal),
                    $"{rel}:{i + 1} contains non-canonical 'MET-001-RTU-01'. Use 'MET-001-RTU'.");

                foreach (Match cm in ControllerMetadataRegex().Matches(line))
                {
                    string raw = cm.Groups[1].Value;
                    string norm = PlaceholderRegex().Replace(raw, m =>
                        raw.Contains("RackId", StringComparison.OrdinalIgnoreCase) ? "BES-101" : "TUR-001");
                    Assert.True(
                        ControllerModuleCatalog.ResolveByModuleId(norm) is not null,
                        $"{rel}:{i + 1} references non-canonical controllerModuleId '{raw}' (normalized '{norm}').");
                }

                foreach (Match sm in SensorMetadataRegex().Matches(line))
                {
                    string raw = sm.Groups[1].Value;
                    if (PlaceholderRegex().IsMatch(raw))
                    {
                        var sufMatch = DynamicSuffixTailRegex().Match(raw);
                        Assert.True(
                            sufMatch.Success && dynamicSensorSuffixes.Contains(sufMatch.Groups[1].Value),
                            $"{rel}:{i + 1} references non-canonical dynamic sensorId '{raw}'.");
                    }
                    else
                    {
                        Assert.True(
                            staticSensorIds.Contains(raw),
                            $"{rel}:{i + 1} references non-canonical static sensorId '{raw}'.");
                    }
                }
            }
        }
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "engines"))
                && Directory.Exists(Path.Combine(dir.FullName, "data")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate WindPark repository root.");
    }

    [GeneratedRegex("\"((?:SUB-001|BES-001|GEN-001|UPS-001|ATS-001|MET-001|MET-002|CLV-001|FNC-001|FNC-002|GAT-001|ADM-001|FDR-001|FDR-002)-[A-Z0-9-]+)\"")]
    private static partial Regex StaticSensorIdRegex();

    [GeneratedRegex("\\}-([A-Z0-9-]+)\"|Suffix\\s*=\\s*\"([A-Z0-9-]+)\"|BuildSensorId\\([^,]+,\\s*\"([A-Z0-9-]+)\"")]
    private static partial Regex DynamicSensorSuffixRegex();

    [GeneratedRegex("\\[\"controllerModuleId\"\\]\\s*=\\s*\\$?\"([^\"]+)\"")]
    private static partial Regex ControllerMetadataRegex();

    [GeneratedRegex("\\[\"sensorId\"\\]\\s*=\\s*\\$?\"([^\"]+)\"")]
    private static partial Regex SensorMetadataRegex();

    [GeneratedRegex("\\{[^}]+\\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex("\\}-([A-Z0-9-]+)$")]
    private static partial Regex DynamicSuffixTailRegex();
}
