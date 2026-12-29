using System.Reflection;
using System.Text.RegularExpressions;
using WindPark.Contracts.Domains;
using WindPark.Core.Presets;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-173 Automated CI Enforcement Gates (Gates 1–4):
/// 1. Uniqueness &amp; 1:1 bijection between OtIdentifiers constants and live catalogs.
/// 2. Descriptor copy-style hygiene across controller and sensor DisplayNames.
/// 3. Full catalog resolution of tier3Controller(s) and tier4Sensors / tier4SensorsAffected.
/// 4. Source-code literal and duplicated formatter ban across src/engines/, src/adapters/, and src/ui/.
/// </summary>
public sealed partial class OtControllerAndSensorIdHygieneTests
{
    private static readonly string[] ForbiddenDiagnosticTerms =
    [
        "chaosInternal", "trueRootCause", "pacingBudget", "causalGraphId",
        "wind farm", "windfarm", "Wind Farm", "WindFarm"
    ];

    // --- GATE 1: UNIQUENESS & 1:1 BIJECTION ---

    [Fact]
    public void Gate1_AllControllerCatalogDefinitions_AreUniqueAndBijectiveWithOtIdentifiers()
    {
        var plantDefs = ControllerModuleCatalog.PlantModules;
        var weatherDefs = ControllerModuleCatalog.WeatherModules;
        var gearedTurDefs = ControllerModuleCatalog.CreateTurbineModules("TUR-001", DrivetrainArchetype.GEARED_DFIG);
        var ddTurDefs = ControllerModuleCatalog.CreateTurbineModules("TUR-002", DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS);
        var rackDef = ControllerModuleCatalog.CreateBessRackModule("BES-101");

        var allDefs = new List<ControllerModuleDefinition>();
        allDefs.AddRange(weatherDefs);
        allDefs.AddRange(plantDefs);
        allDefs.AddRange(gearedTurDefs);
        allDefs.AddRange(ddTurDefs);
        allDefs.Add(rackDef);

        Assert.NotEmpty(allDefs);

        // Zero duplicate ControllerModuleIds and SupervisionModuleId == ControllerModuleId
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNamesPerHost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in allDefs)
        {
            Assert.True(seenIds.Add(def.ControllerModuleId), $"Duplicate ControllerModuleId '{def.ControllerModuleId}'.");
            Assert.Equal(def.ControllerModuleId, def.SupervisionModuleId);

            string nameKey = $"{def.HostEntityId}::{def.DisplayName}";
            Assert.True(seenNamesPerHost.Add(nameKey), $"Duplicate controller DisplayName '{def.DisplayName}' under host '{def.HostEntityId}'.");

            var arch = def.HostEntityId == "TUR-002"
                ? DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
                : DrivetrainArchetype.GEARED_DFIG;
            Assert.NotNull(ControllerModuleCatalog.ResolveByModuleId(def.ControllerModuleId, arch));
        }

        // Exact 1:1 bijection between OtIdentifiers static controller constants and catalog definitions
        var plantCtrlConsts = ReadPublicConstStrings(typeof(PlantControllerIds));
        var catalogPlantCtrlIds = plantDefs.Select(static d => d.ControllerModuleId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AssertSetEquals(plantCtrlConsts, catalogPlantCtrlIds, "PlantControllerIds vs ControllerModuleCatalog.PlantModules");

        var wxCtrlConsts = ReadPublicConstStrings(typeof(WeatherControllerIds));
        var catalogWxCtrlIds = weatherDefs.Select(static d => d.ControllerModuleId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AssertSetEquals(wxCtrlConsts, catalogWxCtrlIds, "WeatherControllerIds vs ControllerModuleCatalog.WeatherModules");
    }

    [Fact]
    public void Gate1_AllSensorDescriptors_AreUniqueAndBijectiveWithOtIdentifiers()
    {
        var plantSensConsts = ReadPublicConstStrings(typeof(PlantSensorIds));
        var plantDescKeys = PlantAndBessSensorDescriptors.PlantSingletonSensors.Select(static d => d.Key).ToList();
        AssertNoDuplicates(plantDescKeys, "PlantAndBessSensorDescriptors.PlantSingletonSensors");
        AssertSetEquals(plantSensConsts, plantDescKeys.ToHashSet(StringComparer.OrdinalIgnoreCase), "PlantSensorIds vs PlantSingletonSensors");

        var wxSensConsts = ReadPublicConstStrings(typeof(WeatherSensorIds));
        var wxDescKeys = WeatherAndSecuritySensorDescriptors.All.Select(static d => d.Key).ToList();
        AssertNoDuplicates(wxDescKeys, "WeatherAndSecuritySensorDescriptors.All");
        AssertSetEquals(wxSensConsts, wxDescKeys.ToHashSet(StringComparer.OrdinalIgnoreCase), "WeatherSensorIds vs WeatherAndSecuritySensorDescriptors.All");

        var turSufConsts = ReadPublicConstStrings(typeof(TurbineSensorSuffix));
        var turDescKeys = TurbineSensorDescriptors.All.Select(static d => d.Key).ToList();
        AssertNoDuplicates(turDescKeys, "TurbineSensorDescriptors.All");
        AssertSetEquals(turSufConsts, turDescKeys.ToHashSet(StringComparer.OrdinalIgnoreCase), "TurbineSensorSuffix vs TurbineSensorDescriptors.All");

        var rackSufConsts = ReadPublicConstStrings(typeof(BessRackSensorSuffix));
        var rackDescKeys = PlantAndBessSensorDescriptors.BessRackSensors.Select(static d => d.Key).ToList();
        AssertNoDuplicates(rackDescKeys, "PlantAndBessSensorDescriptors.BessRackSensors");
        AssertSetEquals(rackSufConsts, rackDescKeys.ToHashSet(StringComparer.OrdinalIgnoreCase), "BessRackSensorSuffix vs BessRackSensors");

        // Zero duplicate DisplayName per static host scope
        var seenHostNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in PlantAndBessSensorDescriptors.PlantSingletonSensors)
        {
            Assert.False(string.IsNullOrWhiteSpace(d.DisplayName), $"Sensor '{d.Key}' missing DisplayName.");
            Assert.True(seenHostNames.Add($"{d.HostEntityId}::{d.DisplayName}"),
                $"Duplicate sensor DisplayName '{d.DisplayName}' under host '{d.HostEntityId}' (key '{d.Key}').");
            Assert.NotNull(ControllerModuleCatalog.ResolveByModuleId(d.ControllerModuleId));
        }

        foreach (var d in WeatherAndSecuritySensorDescriptors.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(d.DisplayName), $"Sensor '{d.Key}' missing DisplayName.");
            Assert.True(seenHostNames.Add($"{d.HostEntityId}::{d.DisplayName}"),
                $"Duplicate sensor DisplayName '{d.DisplayName}' under host '{d.HostEntityId}' (key '{d.Key}').");
            Assert.NotNull(ControllerModuleCatalog.ResolveByModuleId(d.ControllerModuleId));
        }

        // Verify cached per-unit builders produce resolvable display names via OtMetadata
        var turIds = TurbineSensorIds.For("TUR-001");
        Assert.NotNull(OtMetadata.TryResolveSensorDisplayName(turIds.GearSpd, DrivetrainArchetype.GEARED_DFIG));
        Assert.NotEqual(
            OtMetadata.TryResolveSensorDisplayName(turIds.GearSpd, DrivetrainArchetype.GEARED_DFIG),
            OtMetadata.TryResolveSensorDisplayName(turIds.GearSpd, DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS));

        var rackIds = BessRackSensorIds.For("BES-101");
        Assert.Equal("BESS Rack #1 Temperature RTD", OtMetadata.TryResolveSensorDisplayName(rackIds.Temp));
    }

    // --- GATE 2: DESCRIPTOR COPY-STYLE HYGIENE ---

    [Fact]
    public void Gate2_AllControllerAndSensorDisplayNames_FollowCopyStyleHygiene()
    {
        var allNames = new List<(string Scope, string Id, string Name)>();

        foreach (var c in ControllerModuleCatalog.PlantModules.Concat(ControllerModuleCatalog.WeatherModules))
        {
            allNames.Add(("Controller", c.ControllerModuleId, c.DisplayName));
        }
        foreach (var c in ControllerModuleCatalog.CreateTurbineModules("TUR-001", DrivetrainArchetype.GEARED_DFIG))
        {
            allNames.Add(("Controller", c.ControllerModuleId, c.DisplayName));
        }
        foreach (var c in ControllerModuleCatalog.CreateTurbineModules("TUR-002", DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS))
        {
            allNames.Add(("Controller", c.ControllerModuleId, c.DisplayName));
        }
        allNames.Add(("Controller", "BES-101-IO-CELL", ControllerModuleCatalog.CreateBessRackModule("BES-101").DisplayName));

        foreach (var s in PlantAndBessSensorDescriptors.PlantSingletonSensors)
        {
            allNames.Add(("Sensor", s.Key, s.DisplayName));
        }
        foreach (var s in WeatherAndSecuritySensorDescriptors.All)
        {
            allNames.Add(("Sensor", s.Key, s.DisplayName));
        }
        foreach (var s in TurbineSensorDescriptors.All)
        {
            string? geared = OtMetadata.TryResolveSensorDisplayName($"TUR-001-{s.Key}", DrivetrainArchetype.GEARED_DFIG);
            string? dd = OtMetadata.TryResolveSensorDisplayName($"TUR-001-{s.Key}", DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS);
            Assert.False(string.IsNullOrWhiteSpace(geared), $"Geared display name missing for TUR-001-{s.Key}");
            Assert.False(string.IsNullOrWhiteSpace(dd), $"Direct-drive display name missing for TUR-001-{s.Key}");
            allNames.Add(("Sensor", s.Key, geared!));
            if (!string.Equals(geared, dd, StringComparison.Ordinal))
            {
                allNames.Add(("Sensor", $"{s.Key}(DD)", dd!));
            }
        }
        foreach (var s in PlantAndBessSensorDescriptors.BessRackSensors)
        {
            string? name = OtMetadata.TryResolveSensorDisplayName($"BES-101-{s.Key}");
            Assert.False(string.IsNullOrWhiteSpace(name), $"BESS rack display name missing for BES-101-{s.Key}");
            allNames.Add(("Sensor", $"BES-101-{s.Key}", name!));
        }

        foreach (var (scope, id, name) in allNames)
        {
            Assert.False(string.IsNullOrWhiteSpace(name), $"{scope} '{id}' has empty DisplayName.");
            Assert.False(name.Contains('—') || name.Contains('–'),
                $"{scope} '{id}' DisplayName contains prohibited em/en-dash: '{name}'.");

            foreach (string term in ForbiddenDiagnosticTerms)
            {
                Assert.False(name.Contains(term, StringComparison.Ordinal),
                    $"{scope} '{id}' DisplayName contains prohibited term '{term}': '{name}'.");
            }
        }
    }

    // --- GATE 3: FULL CATALOG RESOLUTION (TIER-3 + TIER-4) ---

    [Fact]
    public void Gate3_AllCatalogEventsAndWrenches_ResolveTier3AndTier4Identifiers()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var events = MapPresetLoader.DiscoverAllEvents(dataDir);
        var wrenches = MapPresetLoader.DiscoverAllWrenches(dataDir);

        Assert.NotEmpty(events);
        Assert.NotEmpty(wrenches);

        var validStaticSensors = PlantAndBessSensorDescriptors.PlantSingletonSensors.Select(static d => d.Key)
            .Concat(WeatherAndSecuritySensorDescriptors.All.Select(static d => d.Key))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var validTurbineSuffixes = TurbineSensorDescriptors.All
            .Select(static d => d.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var validRackSuffixes = PlantAndBessSensorDescriptors.BessRackSensors
            .Select(static d => d.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        void AssertValidTier4(string kind, string id, string rawSensor)
        {
            if (string.IsNullOrWhiteSpace(rawSensor) || OtCatalogSentinels.All.Contains(rawSensor))
            {
                return;
            }

            if (rawSensor.StartsWith("{uid}-", StringComparison.Ordinal))
            {
                string suf = rawSensor["{uid}-".Length..];
                Assert.True(validTurbineSuffixes.Contains(suf),
                    $"{kind} '{id}' references non-canonical turbine tier4Sensor '{rawSensor}'.");
                return;
            }

            if (rawSensor.StartsWith("{rackId}-", StringComparison.Ordinal))
            {
                string suf = rawSensor["{rackId}-".Length..];
                Assert.True(validRackSuffixes.Contains(suf),
                    $"{kind} '{id}' references non-canonical BESS rack tier4Sensor '{rawSensor}'.");
                return;
            }

            Assert.True(validStaticSensors.Contains(rawSensor),
                $"{kind} '{id}' references non-canonical static tier4Sensor '{rawSensor}'.");
        }

        foreach (var ev in events)
        {
            foreach (var rawCtrl in ev.OtHierarchyMapping.Tier3Controllers ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(rawCtrl) || OtCatalogSentinels.All.Contains(rawCtrl)) continue;
                string resolved = rawCtrl.Replace("{uid}", "TUR-001", StringComparison.Ordinal);
                Assert.True(ControllerModuleCatalog.ResolveByModuleId(resolved) is not null,
                    $"Event '{ev.EventId}' references non-canonical tier3Controller '{rawCtrl}'.");
            }

            foreach (var rawSens in ev.OtHierarchyMapping.Tier4Sensors ?? Array.Empty<string>())
            {
                AssertValidTier4("Event", ev.EventId, rawSens);
            }
        }

        foreach (var wr in wrenches)
        {
            string? rawCtrl = wr.OtHierarchyMapping.Tier3Controller;
            if (!string.IsNullOrWhiteSpace(rawCtrl) && !OtCatalogSentinels.All.Contains(rawCtrl))
            {
                string resolved = rawCtrl.Replace("{uid}", "TUR-001", StringComparison.Ordinal);
                Assert.True(ControllerModuleCatalog.ResolveByModuleId(resolved) is not null,
                    $"Wrench '{wr.WrenchId}' references non-canonical tier3Controller '{rawCtrl}'.");
            }

            foreach (var rawSens in wr.OtHierarchyMapping.Tier4SensorsAffected ?? Array.Empty<string>())
            {
                AssertValidTier4("Wrench", wr.WrenchId, rawSens);
            }
        }
    }

    // --- GATE 4: SOURCE-CODE LITERAL & DUPLICATE FORMATTER BAN ---

    [Fact]
    public void Gate4_NonContractSourceFiles_ContainZeroRawOtIdLiteralsOrDuplicateFormatters()
    {
        string repoRoot = LocateRepoRoot();
        string[] scanRoots =
        [
            Path.Combine(repoRoot, "src", "engines"),
            Path.Combine(repoRoot, "src", "adapters"),
            Path.Combine(repoRoot, "src", "ui")
        ];

        var dynamicSuffixes = TurbineSensorDescriptors.All.Select(static d => d.Key)
            .Concat(PlantAndBessSensorDescriptors.BessRackSensors.Select(static d => d.Key))
            .Concat(["IO-DRVT", "PLC-PTCH", "IO-GENR", "IO-BRAK", "PLC-YAWN", "IO-NENV", "PLC-CONV", "RTU-CMS", "IO-CELL", "IED"])
            .OrderByDescending(static s => s.Length)
            .Select(Regex.Escape);
        var interpIdRegex = new Regex(
            $@"\{{\s*[^}}]+\s*\}}-({string.Join('|', dynamicSuffixes)})(?![A-Z0-9-])",
            RegexOptions.Compiled);

        var violations = new List<string>();

        foreach (string root in scanRoots)
        {
            foreach (string path in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(repoRoot, path).Replace('\\', '/');
                bool isChaosTemplateFile = rel.EndsWith("src/engines/chaos-engine/ChaosEngine.cs", StringComparison.OrdinalIgnoreCase);

                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    string trimmed = line.TrimStart();
                    if (trimmed.StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // Ban raw static Tier-3/Tier-4 IDs anywhere in code (including parenthetical sensorSource strings)
                    foreach (Match m in RawStaticOtIdRegex().Matches(line))
                    {
                        violations.Add($"{rel}:{i + 1}: raw static OT ID '{m.Groups[1].Value}'");
                    }

                    // Ban known bogus tokens
                    if (line.Contains("MET-001-WSPD", StringComparison.Ordinal)
                        || line.Contains("MET-001-RTU-01", StringComparison.Ordinal)
                        || (line.Contains("sensorSource", StringComparison.Ordinal) && line.Contains("BES-AUX", StringComparison.Ordinal)))
                    {
                        violations.Add($"{rel}:{i + 1}: bogus OT ID token ({trimmed})");
                    }

                    // Ban raw interpolated controller/sensor IDs outside Chaos event template table
                    if (!isChaosTemplateFile)
                    {
                        foreach (Match m in interpIdRegex.Matches(line))
                        {
                            // Only flag matches that occur inside a string literal
                            if (line.Contains('"', StringComparison.Ordinal))
                            {
                                violations.Add($"{rel}:{i + 1}: raw interpolated OT ID '{m.Value}'");
                            }
                        }
                    }

                    // Ban duplicated FormatKind / ClassifyDomain helpers outside OtDisplayNaming
                    if (DuplicateFormatKindRegex().IsMatch(line))
                    {
                        violations.Add($"{rel}:{i + 1}: duplicate FormatKind(ControllerModuleKind) helper — use OtDisplayNaming.FormatControllerKind");
                    }
                    if (DuplicateClassifyDomainRegex().IsMatch(line))
                    {
                        violations.Add($"{rel}:{i + 1}: duplicate ClassifyDomain(ControllerModuleDefinition) helper — use OtDisplayNaming.ClassifyControllerDomain");
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            $"BL-173 Gate 4 violations ({violations.Count}):\n" + string.Join("\n", violations.Take(40)));
    }

    private static HashSet<string> ReadPublicConstStrings(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(static f => f.IsLiteral && !f.IsInitOnly && f.FieldType == typeof(string))
            .Select(static f => (string)f.GetRawConstantValue()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static void AssertNoDuplicates(IReadOnlyCollection<string> values, string label)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string v in values)
        {
            Assert.True(seen.Add(v), $"Duplicate entry '{v}' in {label}.");
        }
    }

    private static void AssertSetEquals(HashSet<string> expected, HashSet<string> actual, string label)
    {
        var missing = expected.Except(actual, StringComparer.OrdinalIgnoreCase).OrderBy(static s => s).ToList();
        var extra = actual.Except(expected, StringComparer.OrdinalIgnoreCase).OrderBy(static s => s).ToList();
        Assert.True(
            missing.Count == 0 && extra.Count == 0,
            $"1:1 bijection mismatch in {label}.\n  Missing in catalog: [{string.Join(", ", missing)}]\n  Missing in OtIdentifiers: [{string.Join(", ", extra)}]");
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

    [GeneratedRegex("(?<![A-Z0-9-])((?:SUB-001|BES-001|GEN-001|UPS-001|ATS-001|MET-001|MET-002|CLV-001|FNC-001|FNC-002|GAT-001|GAT-002|ADM-001|FDR-001|FDR-002)-[A-Z0-9-]+)")]
    private static partial Regex RawStaticOtIdRegex();

    [GeneratedRegex(@"\bFormatKind\s*\(\s*ControllerModuleKind\b")]
    private static partial Regex DuplicateFormatKindRegex();

    [GeneratedRegex(@"\bClassifyDomain\s*\(\s*ControllerModuleDefinition\b")]
    private static partial Regex DuplicateClassifyDomainRegex();
}
