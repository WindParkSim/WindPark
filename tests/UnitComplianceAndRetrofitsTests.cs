using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.Chaos;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic tests for BL-075: Per-turbine environmental/acoustic compliance overrides
/// (Night Low-Noise, Shadow Flicker override, NOISE-201 acoustic breach -> PublicSentimentScore hit)
/// and installable OEM hardware retrofits (CMMS order -> TURBINE_RETROFIT_INSTALLED -> dynamic
/// sensor registration, Serrated Blades -5.2 dBA, High-Temp Cooling +5 C, Ultrasonic Bat override).
/// </summary>
public sealed class UnitComplianceAndRetrofitsTests
{
    [Fact]
    public async Task OnshoreNightAcousticBreach_EmitsNoise201AndLowersSentiment_WhileNightLowNoiseAndSerratedBladesMitigate()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 14.0);
        var template = baseWorld.TurbineFleet.Turbines[0] with
        {
            PitchAlgorithm = PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT,
            RemoteFleetControl = false
        };

        var tLoud = template with { TurbineId = "TUR-001" };
        var tQuiet = template with
        {
            TurbineId = "TUR-002",
            EnvironmentalOverrides = new TurbineEnvironmentalOverrides(InheritFleet: false, NightLowNoiseEnabled: true)
        };
        var tSerrated = template with
        {
            TurbineId = "TUR-003",
            InstalledRetrofits = ["SERRATED_BLADES"]
        };

        var nightWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                SiteAccessMode = SiteAccessMode.ONSHORE,
                MinuteOfDay = 1380, // 23:00 nighttime
                FreeStreamWindSpeedMps = 14.0,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(14.0, 0.0, 0.08, 0.0),
                    ["TUR-002"] = new(14.0, 0.0, 0.08, 0.0),
                    ["TUR-003"] = new(14.0, 0.0, 0.08, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [tLoud, tQuiet, tSerrated] }
        };

        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var turOut = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 10, nightWorld, [], [], new DeterministicRng(75001UL, "engine-turbine-subsystems", 1)),
            CancellationToken.None);
        var afterTur = turOut.StatePatch!(nightWorld);

        double loudDba = afterTur.TurbineFleet.Turbines[0].SafeTelemetry.AcousticNoiseDba;
        double quietDba = afterTur.TurbineFleet.Turbines[1].SafeTelemetry.AcousticNoiseDba;
        double serratedDba = afterTur.TurbineFleet.Turbines[2].SafeTelemetry.AcousticNoiseDba;

        Assert.True(loudDba > 100.0, $"Expected aggressive onshore night turbine > 100 dBA, got {loudDba:F1} dBA");
        Assert.Contains(turOut.EmittedEvents, e => e.AlarmCode == "NOISE-201" && e.TargetEntityId == "TUR-001");
        Assert.True(quietDba <= loudDba - 7.0, $"Expected Night Low-Noise override to cut dBA by >=7 ({loudDba:F1} -> {quietDba:F1})");
        Assert.True(serratedDba <= loudDba - 5.0, $"Expected SERRATED_BLADES retrofit to cut dBA by ~5.2 ({loudDba:F1} -> {serratedDba:F1})");

        // ChaosEngine lowers PublicSentimentScore upon receiving NIGHTTIME_ACOUSTIC_BREACH
        var chaos = new ChaosEngine(events: [], map: bundle.Map);
        double prevSent = afterTur.ChaosInternal.PublicSentimentScore;
        var chaosOut = await chaos.ExecuteTickAsync(
            new EngineTickInput(2, 10, afterTur, [], turOut.EmittedEvents, new DeterministicRng(75002UL, "engine-chaos", 2)),
            CancellationToken.None);
        double nextSent = chaosOut.StatePatch!(afterTur).ChaosInternal.PublicSentimentScore;
        Assert.True(nextSent < prevSent, $"Expected NOISE-201 to reduce PublicSentimentScore ({prevSent:F1} -> {nextSent:F1})");
    }

    [Fact]
    public async Task OrderTurbineRetrofit_CreatesLotoWorkOrder_InstallsHardware_RegistersDynamicSensorAndActivatesHighTempMargin()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);
        var dfigModel = bundle.TurbineModels["geared-dfig-3mw"]; // No factory yaw battery; eligible for YAW_BACKUP_BATTERY & HIGH_TEMP_COOLING

        var unit = baseWorld.TurbineFleet.Turbines[0] with
        {
            ModelId = dfigModel.ModelId,
            RatedPowerMw = dfigModel.RatedPowerMw,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", dfigModel.Archetype, 1, dfigModel.EffectiveCapabilities).ToList()
        };
        Assert.DoesNotContain(unit.Sensors!, s => s.SensorId == "TUR-001-YAW-BATT");

        var world = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] } };
        var workEngine = new WorkFleetEmergencyEngine();

        // 1. Order YAW_BACKUP_BATTERY retrofit -> creates External Contractor LOTO work order
        var orderCmd = new CommandEnvelope(
            "cmd-rtrf-1", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.ORDER_TURBINE_RETROFIT,
            new Dictionary<string, string> { ["retrofitId"] = "YAW_BACKUP_BATTERY" });
        var workOut = await workEngine.ExecuteTickAsync(
            new EngineTickInput(1, 5, world, [orderCmd], [], new DeterministicRng(75010UL, "engine-work", 1)),
            CancellationToken.None);
        var afterOrder = workOut.StatePatch!(world);
        var wo = afterOrder.WorkEmergency.WorkOrders!.Single(w => w.TemplateId == "ec-turbine-oem-retrofit");
        Assert.True(wo.RequiresLoto);
        Assert.Equal("YAW_BACKUP_BATTERY", wo.MajorComponentName);
        Assert.Equal(32_000.0, wo.EstimatedCostUsd);

        // 2. Deliver TURBINE_RETROFIT_INSTALLED for YAW_BACKUP_BATTERY and HIGH_TEMP_COOLING into TurbineSubsystemsEngine
        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var installEvents = new[]
        {
            new EventEnvelope("ev-rtrf-1", 2, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "TURBINE_RETROFIT_INSTALLED",
                AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Installed YAW_BACKUP_BATTERY",
                new Dictionary<string, string> { ["retrofitId"] = "YAW_BACKUP_BATTERY" }),
            new EventEnvelope("ev-rtrf-2", 2, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "TURBINE_RETROFIT_INSTALLED",
                AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Installed HIGH_TEMP_COOLING",
                new Dictionary<string, string> { ["retrofitId"] = "HIGH_TEMP_COOLING" })
        };

        var hotWorld = afterOrder with
        {
            WeatherSite = afterOrder.WeatherSite with
            {
                AmbientTempC = 34.0, // > 30 C stock derateStart, but <= 35 C with HIGH_TEMP_COOLING (+5 C)!
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(11.0, 0.0, 0.05, 0.0)
                }
            }
        };
        var turOut = await turEngine.ExecuteTickAsync(
            new EngineTickInput(2, 10, hotWorld, [], installEvents, new DeterministicRng(75011UL, "engine-turbine-subsystems", 2)),
            CancellationToken.None);
        var upgraded = turOut.StatePatch!(hotWorld).TurbineFleet.Turbines[0];

        Assert.True(upgraded.HasRetrofit("YAW_BACKUP_BATTERY"));
        Assert.True(upgraded.HasRetrofit("HIGH_TEMP_COOLING"));
        Assert.Contains(upgraded.Sensors!, s => s.SensorId == "TUR-001-YAW-BATT");
        Assert.Equal(0.0, upgraded.AmbientThermalDeratePct); // 34 C <= 30 + 5 = 35 C -> zero ambient derating!

        var snap = ScadaSnapshotProjector.Project(turOut.StatePatch!(hotWorld), turOut.EmittedEvents, []);
        Assert.NotNull(ScadaSensorStatusBuilder.FindSensorById(snap, "TUR-001-YAW-BATT"));
    }
}
