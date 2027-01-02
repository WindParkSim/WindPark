using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-176 Wave 4: Permanent automated C# / .NET code-smell, determinism, layering, catalog-parity,
/// financial-settlement parity, and hot-path equivalence guardrails across src/.
/// </summary>
public sealed class CodeSmellAndArchitectureHygieneTests
{
    public const int MaxSourceFileLines = 2200;

    private static readonly Assembly[] AllSimulationAssemblies =
    [
        typeof(SimulationOrchestrator).Assembly,
        typeof(WeatherSiteEngine).Assembly,
        typeof(TurbineSubsystemsEngine).Assembly,
        typeof(PlantBessGridEngine).Assembly,
        typeof(WorkFleetEmergencyEngine).Assembly,
        typeof(ChaosEngine).Assembly
    ];

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate WindPark.sln from test base directory.");
    }

    private static IReadOnlyList<string> EnumerateSourceFiles(string relativeSubDir)
    {
        string targetDir = Path.Combine(LocateRepoRoot(), relativeSubDir);
        return Directory.EnumerateFiles(targetDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string StripLineComment(string line)
    {
        int idx = line.IndexOf("//", StringComparison.Ordinal);
        return idx >= 0 ? line[..idx] : line;
    }

    [Fact]
    public void CsprojBoundaries_EnforcePersistenceIsolationAndSealCoreFromUi()
    {
        string root = LocateRepoRoot();

        XDocument persistenceProj = XDocument.Load(Path.Combine(root, "src", "persistence", "WindPark.Persistence.csproj"));
        var persistenceRefs = persistenceProj.Descendants("ProjectReference")
            .Select(static el => (string?)el.Attribute("Include") ?? string.Empty)
            .ToList();
        Assert.Single(persistenceRefs);
        Assert.Contains("WindPark.Contracts.csproj", persistenceRefs[0], StringComparison.OrdinalIgnoreCase);

        foreach (string engineProjPath in Directory.EnumerateFiles(Path.Combine(root, "src", "engines"), "*.csproj", SearchOption.AllDirectories))
        {
            XDocument engineProj = XDocument.Load(engineProjPath);
            var engineRefs = engineProj.Descendants("ProjectReference")
                .Select(static el => (string?)el.Attribute("Include") ?? string.Empty)
                .ToList();
            Assert.Single(engineRefs);
            Assert.Contains("WindPark.Contracts.csproj", engineRefs[0], StringComparison.OrdinalIgnoreCase);
        }

        XDocument uiProj = XDocument.Load(Path.Combine(root, "src", "ui", "WindPark.UI.csproj"));
        var uiRefs = uiProj.Descendants("ProjectReference")
            .Select(static el => Path.GetFileName((string?)el.Attribute("Include") ?? string.Empty))
            .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Equal(["WindPark.Adapters.csproj", "WindPark.Contracts.csproj", "WindPark.Persistence.csproj"], uiRefs);

        XDocument adaptersProj = XDocument.Load(Path.Combine(root, "src", "adapters", "WindPark.Adapters.csproj"));
        var coreRefInAdapters = adaptersProj.Descendants("ProjectReference")
            .Single(el => ((string?)el.Attribute("Include") ?? string.Empty).Contains("WindPark.Core.csproj", StringComparison.OrdinalIgnoreCase));
        string? privateAssets = (string?)coreRefInAdapters.Attribute("PrivateAssets")
            ?? (string?)coreRefInAdapters.Element("PrivateAssets");
        Assert.Equal("compile", privateAssets);
    }

    [Fact]
    public void SimulationEnginesAndSubsystems_HaveOnlyReadOnlyInstanceFields()
    {
        var violations = new List<string>();
        foreach (var asm in AllSimulationAssemblies)
        {
            foreach (var type in asm.GetTypes())
            {
                if (type.IsAbstract || type.IsInterface) continue;
                bool isEngineOrModule = typeof(ISimulationEngine).IsAssignableFrom(type)
                    || typeof(ISubsystemModule).IsAssignableFrom(type);
                if (!isEngineOrModule) continue;

                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!field.IsInitOnly)
                    {
                        violations.Add($"{type.FullName}.{field.Name} (mutable instance field)");
                    }

                    if (IsMutableCollectionType(field.FieldType))
                    {
                        violations.Add($"{type.FullName}.{field.Name} (mutable collection field type {field.FieldType.Name})");
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "ISimulationEngine and ISubsystemModule implementations must remain stateless across ticks (all instance fields readonly and immutable collections):\n"
            + string.Join('\n', violations));
    }

    private static bool IsMutableCollectionType(Type fieldType)
    {
        if (!fieldType.IsGenericType)
        {
            return false;
        }

        Type genericDef = fieldType.GetGenericTypeDefinition();
        return genericDef == typeof(Dictionary<,>)
            || genericDef == typeof(HashSet<>)
            || genericDef == typeof(List<>)
            || genericDef == typeof(Queue<>)
            || genericDef == typeof(Stack<>)
            || genericDef == typeof(System.Collections.Concurrent.ConcurrentDictionary<,>)
            || genericDef == typeof(System.Collections.Concurrent.ConcurrentBag<>)
            || genericDef == typeof(System.Collections.Concurrent.ConcurrentQueue<>);
    }

    [Fact]
    public void AlarmCodeHygiene_UniqueSemanticMappingConsistentSeverityAndCleanCopy()
    {
        string root = LocateRepoRoot();
        var allowedMultiSeverity = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "YAW-105",
            "EXP-101",
            "EXP-103",
            "WO-106",
            "BRAKE-201", // conditional E-Stop high-wind severity
            "MAINT-104", // conditional compliance-inspection finding severity
            "EVT-000",
            "SCADA-100"
        };

        var bracketEntityRegex = new Regex(@"^\[(?:[A-Z]{2,5}-\d{3}|\{[^}]+\})\]", RegexOptions.Compiled);
        var mojibakeRegex = new Regex(@"Ã.|Â°|Â·|â€|â†|â€”|â€“|â‰|ï»¿", RegexOptions.Compiled);

        var severitiesByCode = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var enginesByCode = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var violations = new List<string>();

        foreach (string file in EnumerateSourceFiles("src"))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (mojibakeRegex.IsMatch(lines[i]))
                {
                    violations.Add($"[mojibake] {rel}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        string registryDir = Path.Combine(root, "data", "messages", "registry");
        foreach (string shardPath in Directory.EnumerateFiles(registryDir, "*.json", SearchOption.TopDirectoryOnly).OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(root, shardPath).Replace('\\', '/');
            string rawJson = File.ReadAllText(shardPath);
            if (mojibakeRegex.IsMatch(rawJson))
            {
                violations.Add($"[mojibake] {rel}");
            }

            using var doc = JsonDocument.Parse(rawJson);
            var rootEl = doc.RootElement;
            string shardName = rootEl.GetProperty("domainShard").GetString() ?? string.Empty;
            var ownerEngines = rootEl.GetProperty("ownerEngines").EnumerateArray()
                .Select(static e => e.GetString() ?? string.Empty)
                .Where(static e => !string.IsNullOrEmpty(e))
                .ToList();

            if (rootEl.TryGetProperty("localeTerms", out var termsEl) && termsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in termsEl.EnumerateObject())
                {
                    string termVal = prop.Value.GetString() ?? string.Empty;
                    if (bracketEntityRegex.IsMatch(termVal))
                    {
                        violations.Add($"[bracket-prefix] {rel} localeTerms.{prop.Name}: {termVal}");
                    }
                }
            }

            foreach (var entry in rootEl.GetProperty("entries").EnumerateArray())
            {
                string messageId = entry.GetProperty("messageId").GetString() ?? string.Empty;
                string channel = entry.GetProperty("channel").GetString() ?? string.Empty;
                var templateEl = entry.GetProperty("template");
                if (templateEl.ValueKind == JsonValueKind.String)
                {
                    string tmpl = templateEl.GetString() ?? string.Empty;
                    if (bracketEntityRegex.IsMatch(tmpl))
                    {
                        violations.Add($"[bracket-prefix] {rel} {messageId}: {tmpl}");
                    }
                }
                else if (templateEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (string branch in new[] { "zero", "one", "two", "few", "many", "other" })
                    {
                        if (templateEl.TryGetProperty(branch, out var brEl) && brEl.ValueKind == JsonValueKind.String)
                        {
                            string tmpl = brEl.GetString() ?? string.Empty;
                            if (bracketEntityRegex.IsMatch(tmpl))
                            {
                                violations.Add($"[bracket-prefix] {rel} {messageId}.{branch}: {tmpl}");
                            }
                        }
                    }
                }

                if (!string.Equals(channel, "ALERT", StringComparison.Ordinal)
                    || string.Equals(shardName, "session-ui", StringComparison.Ordinal))
                {
                    continue;
                }

                var alertDefs = entry.GetProperty("alertDefaults");
                string code = alertDefs.GetProperty("alarmCode").GetString() ?? string.Empty;
                string sev = alertDefs.GetProperty("defaultSeverity").GetString() ?? string.Empty;

                if (!allowedMultiSeverity.Contains(code))
                {
                    if (!severitiesByCode.TryGetValue(code, out var sevSet))
                    {
                        sevSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        severitiesByCode[code] = sevSet;
                    }
                    sevSet.Add(sev);
                }

                if (shardName is not "sensor-oem-turbine" and not "sensor-oem-plant-site")
                {
                    if (!enginesByCode.TryGetValue(code, out var engSet))
                    {
                        engSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        enginesByCode[code] = engSet;
                    }
                    foreach (string ow in ownerEngines)
                    {
                        engSet.Add(ow);
                    }
                }
            }
        }

        foreach (var (code, sevs) in severitiesByCode.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (sevs.Count > 1)
            {
                violations.Add($"[mixed-severity] {code}: {string.Join(", ", sevs.OrderBy(x => x))}");
            }
        }

        // Known shared domain codes intentionally emitted across engines.
        var allowedCrossEngineCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AUX-208",
            "LOTO-202",
            "LOTO-203",
            "SEC-210",
            "SEC-902",
            "SENS-202",
            "SYS-210"
        };
        foreach (var (code, engs) in enginesByCode.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (engs.Count > 1 && !allowedCrossEngineCodes.Contains(code))
            {
                violations.Add($"[cross-engine-code] {code}: {string.Join(", ", engs.OrderBy(x => x))}");
            }
        }

        Assert.True(
            violations.Count == 0,
            "Alarm code hygiene violations detected:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void EnginesAndActionButtonReceipts_NeverUseWallClockTimeGuidsOrUnseededRandom()
    {
        var files = EnumerateSourceFiles(Path.Combine("src", "engines"))
            .Append(Path.Combine(LocateRepoRoot(), "src", "contracts", "Common", "ActionButtonCatalog.cs"))
            .ToList();

        var forbidden = new (string Label, Regex Pattern)[]
        {
            ("Guid.NewGuid", new Regex(@"\bGuid\.NewGuid\s*\(", RegexOptions.Compiled)),
            ("Wall-clock DateTime/DateTimeOffset", new Regex(@"\bDateTime(?:Offset)?\.(?:Now|UtcNow)\b", RegexOptions.Compiled)),
            ("System.Random", new Regex(@"\b(?:new\s+Random\s*\(|Random\.Shared)\b", RegexOptions.Compiled)),
            ("Stopwatch wall-clock timing inside engine", new Regex(@"\bStopwatch\.", RegexOptions.Compiled))
        };

        var violations = new List<string>();
        foreach (string file in files)
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                foreach (var (label, pattern) in forbidden)
                {
                    if (pattern.IsMatch(code))
                    {
                        violations.Add($"{Path.GetRelativePath(LocateRepoRoot(), file)}:{i + 1} [{label}]: {code.Trim()}");
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Simulation engines and deterministic receipt factories must never use wall-clock time, Guid.NewGuid(), or System.Random:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void SimulationEngines_UseIsFreshEventInsteadOfFragileRawTickEqualityOnInboxes()
    {
        var rawTickFilter = new Regex(
            @"(?:\b(?:e|ev|evt|envelope|eventEnvelope)\.Tick\s*==\s*input\.Tick\b|\binput\.Tick\s*==\s*(?:e|ev|evt|envelope|eventEnvelope)\.Tick\b)",
            RegexOptions.Compiled);
        var violations = new List<string>();

        foreach (string file in EnumerateSourceFiles(Path.Combine("src", "engines")))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                if (rawTickFilter.IsMatch(code))
                {
                    violations.Add($"{Path.GetRelativePath(LocateRepoRoot(), file)}:{i + 1}: {code.Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Engines must use input.IsFreshEvent(ev) instead of raw ev.Tick == input.Tick so upstream T+1 inbox deliveries are never dropped:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void ChaosEngine_NeverReferencesPlayerScadaVisibility()
    {
        var violations = new List<string>();
        foreach (string file in EnumerateSourceFiles(Path.Combine("src", "engines", "chaos-engine")))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                if (code.Contains("PLAYER_SCADA", StringComparison.Ordinal))
                {
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {code.Trim()}");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void CommandMetadataCatalog_CoversEveryCommandTypeWithNonChaosOwners()
    {
        foreach (CommandType commandType in Enum.GetValues<CommandType>())
        {
            var allowed = CommandMetadataCatalog.GetAllowedTargetEngines(commandType);
            Assert.NotEmpty(allowed);
            Assert.DoesNotContain(EngineId.CHAOS_ENGINE, allowed);
        }

        var eventTypeConstants = typeof(EventTypes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(static f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(static f => (Name: f.Name, Value: (string)f.GetRawConstantValue()!))
            .ToList();

        Assert.NotEmpty(eventTypeConstants);
        Assert.All(eventTypeConstants, static c => Assert.False(string.IsNullOrWhiteSpace(c.Value)));
        var duplicates = eventTypeConstants
            .GroupBy(static c => c.Value, StringComparer.Ordinal)
            .Where(static g => g.Count() > 1)
            .Select(static g => $"{g.Key} ({string.Join(", ", g.Select(x => x.Name))})")
            .ToList();
        Assert.Empty(duplicates);
    }

    [Fact]
    public void AllDispatchTemplateLiteralsInSource_ExistInDefaultDispatchCatalog()
    {
        var catalog = DispatchCatalog.LoadDefault();
        var knownIds = catalog.DispatchTypes
            .Select(static t => t.TemplateId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Synthetic internal tag attached solely to non-dispatch capital PlantUpgradeProjectRecord work orders.
        knownIds.Add("ec-plant-upgrade");

        var templateLiteralRegex = new Regex(@"""((?:pw|ec|es)-[a-z0-9-]+)""", RegexOptions.Compiled);
        var unknown = new List<string>();

        foreach (string file in EnumerateSourceFiles("src"))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                foreach (Match m in templateLiteralRegex.Matches(code))
                {
                    string id = m.Groups[1].Value;
                    if (!id.EndsWith('-') && !knownIds.Contains(id))
                    {
                        unknown.Add($"{Path.GetRelativePath(LocateRepoRoot(), file)}:{i + 1} -> '{id}'");
                    }
                }
            }
        }

        Assert.True(
            unknown.Count == 0,
            "Every dispatch template ID literal in src/ must exist in data/dispatch/dispatch-catalog.json:\n"
            + string.Join('\n', unknown));
    }

    [Fact]
    public void UpgradeCatalog_HasValidEconomicsAndCapabilitiesForAllItems()
    {
        var items = UpgradeCatalog.LoadDefault().Items;
        Assert.NotEmpty(items);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            Assert.True(seenIds.Add(item.Id), $"Duplicate upgrade ID '{item.Id}'.");
            Assert.False(string.IsNullOrWhiteSpace(item.Name));
            Assert.False(string.IsNullOrWhiteSpace(item.Code));
            Assert.True(item.CapexDynamic || item.CapexUsd >= 0.0, $"Upgrade '{item.Id}' must have non-negative CapexUsd or CapexDynamic.");
            Assert.True(item.DurationTicks >= 0, $"Upgrade '{item.Id}' must have DurationTicks >= 0.");
        }
    }

    [Fact]
    public void AllPlayerOrCrossEngineCostEvents_AreSettledInPlantBessGridEngine()
    {
        string root = LocateRepoRoot();
        string settlementSource = File.ReadAllText(
            Path.Combine(root, "src", "engines", "plant-bess-grid", "PlantBessGridEngine.FinancialSettlement.cs"))
            + "\n"
            + File.ReadAllText(Path.Combine(root, "src", "engines", "plant-bess-grid", "PlantBessGridEngine.cs"));

        var eventTypeValueToConstant = typeof(EventTypes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(static f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(static f => (string)f.GetRawConstantValue()!, static f => f.Name, StringComparer.Ordinal);

        var emitMethodToDefaultEventType = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string shardPath in Directory.EnumerateFiles(Path.Combine(root, "data", "messages", "registry"), "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(shardPath));
            foreach (var entry in doc.RootElement.GetProperty("entries").EnumerateArray())
            {
                string mid = entry.GetProperty("messageId").GetString() ?? string.Empty;
                string pascal = string.Concat(mid.Split('_', StringSplitOptions.RemoveEmptyEntries)
                    .Select(static p => char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
                emitMethodToDefaultEventType["Emit" + pascal] = entry.GetProperty("defaultEventType").GetString() ?? string.Empty;
            }
        }

        // INTERNAL_WILDLIFE_STRIKE_DISCOVERED is translated by WorkFleetEmergencyEngine into WILDLIFE_PROTECTED_SPECIES_FINE.
        var delegatedInternalHandoffs = new HashSet<string>(StringComparer.Ordinal)
        {
            EventTypes.InternalWildlifeStrikeDiscovered,
            nameof(EventTypes.InternalWildlifeStrikeDiscovered)
        };

        var callRegex = new Regex(@"\b(Emit[A-Za-z0-9]+|CreateInternal)\s*\(([\s\S]{0,900}?)\);", RegexOptions.Compiled);
        var costKeyRegex = new Regex(@"(?:\[""(?:costUsd|refundUsd|recoveryUsd)""\]|EventMetadataKeys\.(?:CostUsd|RefundUsd|RecoveryUsd))", RegexOptions.Compiled);
        var eventTypeArgRegex = new Regex(@"(?:eventTypeOverride|eventType)\s*:\s*(?:""([A-Z0-9_]+)""|EventTypes\.(\w+))", RegexOptions.Compiled);

        int verifiedCostEmissions = 0;
        var unsettled = new List<string>();
        foreach (string file in EnumerateSourceFiles(Path.Combine("src", "engines")))
        {
            string text = File.ReadAllText(file);
            foreach (Match m in callRegex.Matches(text))
            {
                string fn = m.Groups[1].Value;
                string body = m.Groups[2].Value;
                if (!costKeyRegex.IsMatch(body))
                {
                    continue;
                }

                verifiedCostEmissions++;
                var ov = eventTypeArgRegex.Match(body);
                string token = ov.Success
                    ? (ov.Groups[1].Success ? ov.Groups[1].Value : ov.Groups[2].Value)
                    : emitMethodToDefaultEventType.GetValueOrDefault(fn, string.Empty);

                if (string.IsNullOrEmpty(token))
                {
                    unsettled.Add($"{Path.GetFileName(file)} -> {fn} (unknown EventType)");
                    continue;
                }

                if (delegatedInternalHandoffs.Contains(token))
                {
                    continue;
                }

                string? constName = eventTypeValueToConstant.GetValueOrDefault(token);
                bool found = settlementSource.Contains(token, StringComparison.Ordinal)
                    || (!string.IsNullOrEmpty(constName) && settlementSource.Contains(constName, StringComparison.Ordinal));
                if (!found)
                {
                    unsettled.Add($"{Path.GetFileName(file)} -> {fn} ({token})");
                }
            }
        }

        Assert.True(verifiedCostEmissions >= 20, $"Expected >= 20 cost-bearing engine emissions to be audited, saw {verifiedCostEmissions}.");
        Assert.True(
            unsettled.Count == 0,
            "Every costUsd/refundUsd/recoveryUsd-bearing event emitted by engines must be settled in PlantBessGridEngine:\n"
            + string.Join('\n', unsettled));
    }

    [Fact]
    public void Bl184_EventTaxonomy_EnforcesTypedEmissionDomainScopingLocaleKeysAndSettlementSeparation()
    {
        string root = LocateRepoRoot();
        var violations = new List<string>();

        // 1. Zero direct `new EventEnvelope(` outside Envelopes.CreateInternal and ScadaEventEmitter.Core.g.cs.
        var newEnvelopeRegex = new Regex(@"\bnew\s+EventEnvelope\s*\(", RegexOptions.Compiled);
        var allowedEnvelopeCtorFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "src/contracts/Common/Envelopes.cs",
            "src/contracts/Common/Generated/ScadaEventEmitter.Core.g.cs"
        };

        foreach (string file in EnumerateSourceFiles("src"))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (allowedEnvelopeCtorFiles.Contains(rel))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (newEnvelopeRegex.IsMatch(StripLineComment(lines[i])))
                {
                    violations.Add($"[raw-event-envelope-ctor] {rel}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        // 2. Strict Engine-to-Domain ScadaEventEmitter.<Shard> scoping (and zero ScadaEventEmitter in ChaosEngine).
        var allowedShardsByEngineDir = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["weather-site"] = new(StringComparer.Ordinal) { "WeatherSite", "SensorOemPlantSite", "EmitFromDirective" },
            ["turbine-subsystems"] = new(StringComparer.Ordinal) { "Turbine", "SensorOemTurbine", "EmitFromDirective" },
            ["plant-bess-grid"] = new(StringComparer.Ordinal) { "PlantBessGrid", "SensorOemPlantSite", "EmitFromDirective" },
            ["work-fleet-emergency"] = new(StringComparer.Ordinal) { "WorkEmergency", "EmitFromDirective" },
            ["chaos-engine"] = new(StringComparer.Ordinal)
        };
        var emitterShardRegex = new Regex(@"\bScadaEventEmitter\.([A-Za-z0-9_]+)\b", RegexOptions.Compiled);

        foreach (string file in EnumerateSourceFiles(Path.Combine("src", "engines")))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            string engineFolder = rel.Split('/')[2];
            var allowedShards = allowedShardsByEngineDir[engineFolder];
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                foreach (Match m in emitterShardRegex.Matches(code))
                {
                    string member = m.Groups[1].Value;
                    if (!allowedShards.Contains(member))
                    {
                        violations.Add($"[engine-domain-scope] {rel}:{i + 1}: engine '{engineFolder}' cannot reference ScadaEventEmitter.{member}");
                    }
                }
            }
        }

        // 3. Collect all valid localeTerms and verify named LOCALE_KEY string-literal call sites in src/ resolve to registered terms.
        var allLocaleTerms = new HashSet<string>(StringComparer.Ordinal);
        var localeKeyParamNamesByMethod = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string shardPath in Directory.EnumerateFiles(Path.Combine(root, "data", "messages", "registry"), "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(shardPath));
            var rootEl = doc.RootElement;
            if (rootEl.TryGetProperty("localeTerms", out var termsEl) && termsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in termsEl.EnumerateObject())
                {
                    allLocaleTerms.Add(prop.Name);
                }
            }

            foreach (var entry in rootEl.GetProperty("entries").EnumerateArray())
            {
                string mid = entry.GetProperty("messageId").GetString() ?? string.Empty;
                string pascal = string.Concat(mid.Split('_', StringSplitOptions.RemoveEmptyEntries)
                    .Select(static p => char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
                var lkParams = new HashSet<string>(StringComparer.Ordinal);
                foreach (var rp in entry.GetProperty("requiredParams").EnumerateArray())
                {
                    if (string.Equals(rp.GetProperty("kind").GetString(), "LOCALE_KEY", StringComparison.Ordinal))
                    {
                        lkParams.Add(rp.GetProperty("name").GetString() ?? string.Empty);
                    }
                }
                if (lkParams.Count > 0)
                {
                    localeKeyParamNamesByMethod["Emit" + pascal] = lkParams;
                }
            }
        }

        var emitCallRegex = new Regex(@"\b(Emit[A-Za-z0-9]+)\s*\(([\s\S]{0,700}?)\)", RegexOptions.Compiled);
        foreach (string file in EnumerateSourceFiles("src"))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.StartsWith("src/contracts/Common/Generated/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string text = File.ReadAllText(file);
            foreach (Match cm in emitCallRegex.Matches(text))
            {
                string method = cm.Groups[1].Value;
                if (!localeKeyParamNamesByMethod.TryGetValue(method, out var lkNames))
                {
                    continue;
                }

                string argsBody = cm.Groups[2].Value;
                foreach (string lkParam in lkNames)
                {
                    var namedLit = Regex.Match(argsBody, $@"\b{Regex.Escape(lkParam)}\s*:\s*""([^""]+)""");
                    if (namedLit.Success && !allLocaleTerms.Contains(namedLit.Groups[1].Value))
                    {
                        violations.Add($"[unregistered-locale-key] {rel} {method}({lkParam}: \"{namedLit.Groups[1].Value}\")");
                    }
                }
            }
        }

        // Verify MessageCatalog default & qps-ploc instances load cleanly with >= 680 entries.
        Assert.True(MessageCatalog.Default.Count >= 680, $"Expected >= 680 catalog entries, got {MessageCatalog.Default.Count}.");

        // 4. Financial settlement and ledger store must key strictly on EventType / Metadata, never on .MessageId.
        string[] financialFiles =
        [
            "src/engines/plant-bess-grid/PlantBessGridEngine.FinancialSettlement.cs",
            "src/adapters/Session/FinancialLedgerStore.cs"
        ];
        foreach (string relFin in financialFiles)
        {
            string fullFin = Path.Combine(root, relFin.Replace('/', Path.DirectorySeparatorChar));
            string[] lines = File.ReadAllLines(fullFin);
            for (int i = 0; i < lines.Length; i++)
            {
                if (StripLineComment(lines[i]).Contains(".MessageId", StringComparison.Ordinal))
                {
                    violations.Add($"[financial-messageid-coupling] {relFin}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "BL-184 Event Taxonomy architectural violations detected:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void SourceFiles_StayWithinCoarsePartialClassLineBudget()
    {
        string root = LocateRepoRoot();
        var oversized = new List<string>();
        foreach (string file in EnumerateSourceFiles("src"))
        {
            int count = File.ReadLines(file).Count();
            if (count > MaxSourceFileLines)
            {
                oversized.Add($"{Path.GetRelativePath(root, file)} ({count} lines > {MaxSourceFileLines})");
            }
        }

        Assert.True(
            oversized.Count == 0,
            $"Split C# files in src/ before exceeding {MaxSourceFileLines} lines (AGENTS.md Rule #7):\n"
            + string.Join('\n', oversized));
    }

    [Fact]
    public void NonUiAssembliesAndViewModels_NeverUseAsyncVoidMethods()
    {
        string root = LocateRepoRoot();
        string[] strictZeroAsyncVoidDirs =
        [
            Path.Combine("src", "contracts"),
            Path.Combine("src", "persistence"),
            Path.Combine("src", "core"),
            Path.Combine("src", "engines"),
            Path.Combine("src", "adapters"),
            Path.Combine("src", "headless"),
            Path.Combine("src", "ui", "ViewModels")
        ];

        var asyncVoidRegex = new Regex(@"\basync\s+(?:override\s+|virtual\s+|static\s+)?void\b", RegexOptions.Compiled);
        var asyncOverrideVoidRegex = new Regex(@"\basync\s+override\s+void\b", RegexOptions.Compiled);
        var violations = new List<string>();

        foreach (string relDir in strictZeroAsyncVoidDirs)
        {
            foreach (string file in EnumerateSourceFiles(relDir))
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    string code = StripLineComment(lines[i]);
                    if (asyncVoidRegex.IsMatch(code))
                    {
                        violations.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {code.Trim()}");
                    }
                }
            }
        }

        foreach (string file in EnumerateSourceFiles("src"))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                if (asyncOverrideVoidRegex.IsMatch(code))
                {
                    violations.Add($"{Path.GetRelativePath(root, file)}:{i + 1} [async override void]: {code.Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Never use 'async void' in non-UI assemblies or ViewModels, and never use 'async override void' on WPF lifecycle methods:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void MultiFilePartialClasses_NeverReferenceSiblingFileStaticReadonlyFieldsInInitializers()
    {
        string root = LocateRepoRoot();
        var partialDeclRegex = new Regex(@"\bpartial\s+(?:class|struct|record)\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled);
        var staticFieldInitRegex = new Regex(
            @"\bstatic\s+readonly\s+[^\s=;]+\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*([^;]+);",
            RegexOptions.Compiled | RegexOptions.Singleline);

        var partialFilesByType = new Dictionary<string, List<(string Path, string Code)>>(StringComparer.Ordinal);
        foreach (string file in EnumerateSourceFiles("src"))
        {
            string stripped = string.Join('\n', File.ReadAllLines(file).Select(StripLineComment));
            foreach (Match m in partialDeclRegex.Matches(stripped))
            {
                string typeName = m.Groups[1].Value;
                if (!partialFilesByType.TryGetValue(typeName, out var list))
                {
                    list = [];
                    partialFilesByType[typeName] = list;
                }
                if (!list.Any(x => string.Equals(x.Path, file, StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add((file, stripped));
                }
            }
        }

        var violations = new List<string>();
        foreach (var (typeName, files) in partialFilesByType)
        {
            if (files.Count < 2)
            {
                continue;
            }

            var declaredByFile = files.ToDictionary(
                static f => f.Path,
                f => staticFieldInitRegex.Matches(f.Code)
                    .Select(static m => m.Groups[1].Value)
                    .ToHashSet(StringComparer.Ordinal),
                StringComparer.OrdinalIgnoreCase);

            foreach (var (filePath, code) in files)
            {
                var siblingFields = declaredByFile
                    .Where(kv => !string.Equals(kv.Key, filePath, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(static kv => kv.Value)
                    .ToHashSet(StringComparer.Ordinal);

                if (siblingFields.Count == 0)
                {
                    continue;
                }

                foreach (Match initMatch in staticFieldInitRegex.Matches(code))
                {
                    string fieldName = initMatch.Groups[1].Value;
                    string initExpr = initMatch.Groups[2].Value;
                    foreach (string siblingField in siblingFields)
                    {
                        if (Regex.IsMatch(initExpr, $@"\b{Regex.Escape(siblingField)}\b"))
                        {
                            violations.Add(
                                $"{typeName} ({Path.GetRelativePath(root, filePath)}): static readonly '{fieldName}' references sibling-file static readonly '{siblingField}'.");
                        }
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "C# static field initialization order across partial files is unspecified (ECMA-334); use a static factory method instead of cross-partial static readonly field references:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void SensorDescriptorAndProjectorHotPaths_UseCachedSensorIdTables()
    {
        string root = LocateRepoRoot();
        var hotFiles = Directory.EnumerateFiles(Path.Combine(root, "src", "contracts", "Domains"), "SensorDescriptors*.cs")
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "adapters", "SnapshotProjector"), "ScadaSensorStatusBuilder*.cs"))
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(hotFiles);
        var perTickIdInterpolation = new Regex(@"TurbineId\}-|RackId\}-", RegexOptions.Compiled);
        var violations = new List<string>();

        foreach (string file in hotFiles)
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                if (perTickIdInterpolation.IsMatch(code))
                {
                    violations.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {code.Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Sensor descriptor and projector hot paths must use cached TurbineSensorIds.For(uid) / BessRackSensorIds.For(rackId) instead of per-tick interpolated ID strings:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void AllThreeOtControllerEngines_DelegateThroughSharedOtControllerPolicy()
    {
        string[] otEngines = ["weather-site", "turbine-subsystems", "plant-bess-grid"];
        var duplicateConstRegex = new Regex(@"\bconst\s+int\s+\w*(?:RebootTicks|RebootDuration|BufferOverflow)\w*", RegexOptions.Compiled);

        foreach (string engineFolder in otEngines)
        {
            var files = EnumerateSourceFiles(Path.Combine("src", "engines", engineFolder));
            string combined = string.Join('\n', files.SelectMany(f => File.ReadAllLines(f).Select(StripLineComment)));

            Assert.Contains("OtControllerPolicy.", combined, StringComparison.Ordinal);
            Assert.DoesNotMatch(duplicateConstRegex, combined);
        }
    }

    [Theory]
    [InlineData(57048UL, "engine-turbine-subsystems", 1440L, new[] { "TUR-001-sensors", "wear" })]
    [InlineData(1UL, "", 0L, new[] { "", "child" })]
    [InlineData(999999999UL, "mod-°C-⚡-漢字", -42L, new[] { "sub-🌬️-αβγ", "leaf-" + "x" })]
    public void DeterministicRng_IncrementalSpanUtf8Hash_IsBitIdenticalToReferenceUtf8GetBytes(
        ulong masterSeed,
        string moduleId,
        long tick,
        string[] childScopes)
    {
        string longTail = new string('Z', 400) + "-⚡-Ω-" + new string('9', 200);
        var scopesToTest = childScopes.Append(longTail).ToArray();

        ISeededRng rng = new DeterministicRng(masterSeed, moduleId, tick);
        ulong[] rootActual = [rng.NextUInt64(), rng.NextUInt64(), rng.NextUInt64()];
        Assert.Equal<ulong>(ReferenceSplitMixFirst3(masterSeed, moduleId, tick), rootActual);

        string currentPath = moduleId;
        ISeededRng derived = new DeterministicRng(masterSeed, moduleId, tick);
        foreach (string scope in scopesToTest)
        {
            currentPath = $"{currentPath}/{scope}";
            derived = derived.DeriveSubstream(scope);
            ulong[] actual = [derived.NextUInt64(), derived.NextUInt64(), derived.NextUInt64()];
            ulong[] expected = ReferenceSplitMixFirst3(masterSeed, currentPath, tick);
            Assert.Equal<ulong>(expected, actual);
        }
    }

    private static ulong[] ReferenceSplitMixFirst3(ulong masterSeed, string fullModulePath, long tick)
    {
        ulong hash = 14695981039346656037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(fullModulePath))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }

        ulong state = masterSeed ^ hash ^ (unchecked((ulong)tick) * 0x9E3779B97F4A7C15UL);
        static ulong Next(ref ulong s)
        {
            ulong z = (s += 0x9E3779B97F4A7C15UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        _ = Next(ref state); // warm-up round
        return [Next(ref state), Next(ref state), Next(ref state)];
    }

    [Fact]
    public void SaveSlotRepository_FastStreamingMetadataReader_MatchesFullDeserializeAndSkipsCorruptFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-bl176-slots-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            var repo = new SaveSlotRepository(tempDir);
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
            var world = MapPresetLoader.CreateInitialWorld(bundle);

            var mutatedTurbines = world.TurbineFleet.Turbines.ToList();
            mutatedTurbines[0] = mutatedTurbines[0] with { OperationalState = TurbineOperationalState.FAULT_TRIP };
            mutatedTurbines[1] = mutatedTurbines[1] with { OperationalState = TurbineOperationalState.LOTO_MAINTENANCE };
            var state = world with
            {
                WeatherSite = world.WeatherSite with { DayNumber = 19, MinuteOfDay = 845 },
                PlantBessGrid = world.PlantBessGrid with { CashBalanceUsd = 1_234_567.89 },
                TurbineFleet = world.TurbineFleet with { Turbines = mutatedTurbines }
            };

            var doc = new SaveGameDocument(
                SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
                SaveId: "slot-1",
                MapId: bundle.Map.MapId,
                SavedAtIso: "2026-06-15T12:30:00Z",
                MasterSeed: 424242UL,
                CurrentTick: 27_365L,
                State: state,
                HistorianSummary: new SaveHistorianSummary(120, 4),
                MapTitle: bundle.Map.DisplayName,
                SimulatedMinutesPerTick: 1,
                CustomPlantName: "Panhandle Ridge Alpha");

            repo.SaveSlot("slot-1", doc);
            File.WriteAllText(Path.Combine(tempDir, "slot-2.save.json"), "{ invalid-corrupt-json ");

            var slots = repo.ListAllSlots();
            Assert.Equal(2, slots.Count); // occupied slot-1 + trailing blank slot-3
            var listed = slots[0];
            var loadedDoc = repo.LoadSlot("slot-1")!;
            var expected = SaveSlotRepository.ExtractMetadata("slot-1", 1, loadedDoc);

            Assert.Equal(expected, listed);
            Assert.False(slots[1].IsOccupied);
            Assert.Equal("slot-3", slots[1].SlotId);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
