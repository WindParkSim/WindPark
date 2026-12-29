using System.Text.RegularExpressions;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Permanent architectural audit tests enforcing the Zero Multi-Value Sensors invariant
/// and rigid 4-tier OT/SCADA containment across Onshore, Offshore, and Greenfield maps.
/// </summary>
public sealed partial class SingleValueSensorAuditTests
{
    [Theory]
    [InlineData("nebraska-great-plains")]
    [InlineData("virginia-atlantic-offshore")]
    [InlineData("nevada-mojave-desert")]
    [InlineData("california-coastal-basin")]
    public async Task AllPlantSensors_ObeySingleValueInvariant_FourTierSupervision_AndOneToOneOemAlerts(string mapId)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);

        await using var orch = new SimulationOrchestrator(
            93001UL, 1, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(
                    economyProfile: bundle.Map.EconomyProfile,
                    marketProfile: bundle.Map.SafeMarketProfile,
                    mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost($"Audit {mapId}", orch);

        var snap = await session.StepOnceAsync();
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        Assert.NotEmpty(allSensors);

        var supervisedIds = snap.SystemHealth
            .Select(static h => h.ModuleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var turbineArchetypes = snap.TurbineFleet.Turbines
            .ToDictionary(static t => t.TurbineId, static t => t.Archetype, StringComparer.OrdinalIgnoreCase);

        // 1. ZERO multi-value sensors anywhere in the plant (SensorName AND CurrentValueDisplay)!
        var forbiddenNameFragments = new[] { " & ", "V/I", "Min/Max", "H₂/CO", "H2/CO", "DE/NDE", "Baro / Temp", "Door, Hatch" };
        var seenOemPerScope = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var s in allSensors)
        {
            // A. Rigid 4-tier OT/SCADA controller supervision
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerModuleId), $"[{mapId}] Sensor {s.SensorId} missing ControllerModuleId");
            var archetype = turbineArchetypes.TryGetValue(s.HostEntityId, out var a) ? a : DrivetrainArchetype.GEARED_DFIG;
            var ctrlDef = ControllerModuleCatalog.ResolveByModuleId(s.ControllerModuleId, archetype);
            Assert.NotNull(ctrlDef);
            Assert.True(
                supervisedIds.Contains(ctrlDef!.SupervisionModuleId) || supervisedIds.Contains(ctrlDef.ControllerModuleId),
                $"[{mapId}] Controller '{ctrlDef.ControllerModuleId}' for sensor '{s.SensorId}' is not tracked in SystemHealth.");

            // B. Permanent Single-Value Sensor Invariant on SensorName
            foreach (string frag in forbiddenNameFragments)
            {
                Assert.False(
                    s.SensorName.Contains(frag, StringComparison.OrdinalIgnoreCase),
                    $"[{mapId}] Multi-value SensorName detected on '{s.SensorId}': '{s.SensorName}' (matched '{frag}')");
            }

            // B2. BL-156 Format A Canonical Sensor Display Name Invariant
            Assert.False(
                s.SensorName.Contains('—') || s.SensorName.Contains('–'),
                $"[{mapId}] Dash character prohibited in Format A SensorName on '{s.SensorId}': '{s.SensorName}'");
            Assert.False(
                AssetOrUnitSuffixRegex().IsMatch(s.SensorName),
                $"[{mapId}] Redundant asset-ID or unit suffix in SensorName on '{s.SensorId}': '{s.SensorName}'");
            string lastWord = s.SensorName.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
            Assert.True(
                ApprovedInstrumentNouns.Contains(lastWord),
                $"[{mapId}] SensorName '{s.SensorName}' on '{s.SensorId}' must end with an approved Format A instrument noun (got '{lastWord}').");

            // C. Permanent Single-Value Sensor Invariant on CurrentValueDisplay
            Assert.False(
                s.CurrentValueDisplay.Contains(" • ", StringComparison.Ordinal),
                $"[{mapId}] Multi-value bullet separator detected on '{s.SensorId}': '{s.CurrentValueDisplay}'");
            Assert.False(
                s.CurrentValueDisplay.Contains(" @ ", StringComparison.Ordinal),
                $"[{mapId}] Multi-value '@' separator detected on '{s.SensorId}': '{s.CurrentValueDisplay}'");
            Assert.False(
                DualNumericValueRegex().IsMatch(s.CurrentValueDisplay),
                $"[{mapId}] Multiple numeric physical quantities detected on '{s.SensorId}': '{s.CurrentValueDisplay}'");

            // D. Strict 1:1 OEM alert alignment per equipment unit scope (zero duplicates!)
            string scope = s.HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
                || s.HostEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)
                ? s.HostEntityId
                : "PLANT";
            foreach (var oem in SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId))
            {
                string key = $"{scope}::{oem.AlarmCode}";
                Assert.False(
                    seenOemPerScope.ContainsKey(key),
                    $"[{mapId}] Duplicate OEM alert {oem.AlarmCode} in scope '{scope}': linked to both '{seenOemPerScope.GetValueOrDefault(key)}' and '{s.SensorId}'!");
                seenOemPerScope[key] = s.SensorId;
            }
        }
    }

    private static readonly HashSet<string> ApprovedInstrumentNouns = new(StringComparer.OrdinalIgnoreCase)
    {
        "RTD", "Probe", "Resolver", "Encoder", "Tachometer", "CT", "Meter", "Sensor", "Contact",
        "Counter", "Detector", "Relay", "Transmitter", "Gauge", "Monitor", "Array", "Switch",
        "Interlock", "Radar", "Profiler", "Vane", "Anemometer", "Hygrometer"
    };

    // Detects trailing redundant asset-ID or unit suffixes like "(TUR-001)", "(MW)", "(°C)", "(90m)".
    [GeneratedRegex(@"\([^)]+\)\s*$", RegexOptions.Compiled)]
    private static partial Regex AssetOrUnitSuffixRegex();

    // Detects two distinct unit-bearing numeric quantities in one display string (e.g., "12.0 MW (200 A)" or "52.0°C (61.0°C)").
    [GeneratedRegex(@"\d\s*(?:°C|%|MW|kW|kWh|V|A|Hz|m/s|RPM|bar|ppm|mm|mV|dBA|Pa|PF|turns|ns|MΩ|kg/m³|hPa).*\(\s*[^)]*\d", RegexOptions.Compiled)]
    private static partial Regex DualNumericValueRegex();
}
