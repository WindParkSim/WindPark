using System.Text.RegularExpressions;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

public sealed class ScadaAlarmGovernanceAndCompletionTests
{
    [Fact]
    public void NewBl126PhysicalSensors_AreRegisteredSupervisedAndMapped1To1InOemCatalog()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        // Ensure first turbine uses an ACTIVE_HVAC_CHILLER model so both -HVAC-RUN and -DAMP-POS are present
        var desertModel = bundle.TurbineModels.Values.First(m => m.EffectiveCapabilities.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER);
        var hvacTurbine = baseWorld.TurbineFleet.Turbines[0] with
        {
            ModelId = desertModel.ModelId,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors(
                baseWorld.TurbineFleet.Turbines[0].TurbineId,
                desertModel.Archetype,
                1,
                desertModel.EffectiveCapabilities)
        };
        var world = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = [hvacTurbine, .. baseWorld.TurbineFleet.Turbines.Skip(1)]
            }
        };
        var snap = ScadaSnapshotProjector.Project(world, [], []);
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        var byId = allSensors.ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);

        string uid = hvacTurbine.TurbineId;
        Assert.Contains($"{uid}-ICE-DET", byId.Keys);
        Assert.Contains($"{uid}-YAW-ERR", byId.Keys);
        Assert.Contains($"{uid}-DAMP-POS", byId.Keys);
        Assert.Contains($"{uid}-HVAC-RUN", byId.Keys);
        Assert.Contains($"{uid}-HEAT-RLY", byId.Keys);
        Assert.Contains("SUB-001-POI-KV", byId.Keys);
        Assert.Contains("SUB-001-AUX-BUSV", byId.Keys);

        // 1:1 OEM alert mappings
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-HVAC-RUN"), a => a.AlarmCode == "HVAC-401");
        Assert.Empty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-HVAC-HRS"));

        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-DAMP-POS"), a => a.AlarmCode == "HVAC-402");
        Assert.DoesNotContain(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-AIR-FILT"), a => a.AlarmCode == "HVAC-402");

        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-HEAT-RLY"), a => a.AlarmCode == "HTR-401");
        Assert.Empty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-HTR-HRS"));

        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-ICE-DET"), a => a.AlarmCode == "ICE-201");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-ICE-DET"), a => a.AlarmCode == "ICE-401");

        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-YAW-ERR"), a => a.AlarmCode == "YAW-405");
        Assert.Empty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-TWR-VIB"));

        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("SUB-001-POI-KV"), a => a.AlarmCode == "GRID-210");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("SUB-001-AUX-BUSV"), a => a.AlarmCode == "AUX-403");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("SUB-001-XFMR-OIL"), a => a.AlarmCode == "XFMR-401");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("SUB-001-XFMR-DGA"), a => a.AlarmCode == "XFMR-402");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-CONV-TMP"), a => a.AlarmCode == "CONV-201");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-CONV-TMP"), a => a.AlarmCode == "CONV-401");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-PITCH-ASYM"), a => a.AlarmCode == "PITCH-402");
    }

    [Fact]
    public void SensorOemAlertCatalog_HasZeroEmDashesZeroNonIeeeNamingAndZeroProhibitedPhrases()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        var snap = ScadaSnapshotProjector.Project(world, [], []);
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);

        var catalog = WindPark.Adapters.Catalog.MessageCatalog.Default;
        foreach (var sensor in allSensors)
        {
            foreach (var oem in SensorOemAlertCatalog.GetPredefinedAlertsForSensor(sensor.SensorId))
            {
                string desc = catalog.FormatDetail(oem.MessageId) ?? string.Empty;
                Assert.False(string.IsNullOrWhiteSpace(desc), $"Missing detailTemplate for {oem.MessageId}");
                Assert.DoesNotContain("\u2014", desc);
                Assert.False(Regex.IsMatch(desc, @"wind\s+farm|wind\s+park", RegexOptions.IgnoreCase),
                    $"Non-IEEE naming in {oem.AlarmCode}: {desc}");
                Assert.False(Regex.IsMatch(desc, @"\blatched\b|locked\s+out|locked\s+offline", RegexOptions.IgnoreCase),
                    $"Prohibited phrasing in {oem.AlarmCode}: {desc}");
            }
        }
    }

    [Fact]
    public async Task ProtectiveShutdown_EmitsCriticalYaw301AndPairedTur104_AndPlcRebootEmitsPairedTur105()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels);
        string uid = baseWorld.TurbineFleet.Turbines[0].TurbineId;

        // 1. Trigger YAW-301 wrench -> promoted to CRITICAL + emits paired TUR-104 completion INFO!
        var yawWrench = TestEventFactory.Create(
            EventId: "w-yaw-301",
            Tick: 1,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: uid,
            EventType: "INTERNAL_WRENCH_EFFECT",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "internal wrench",
            Metadata: new Dictionary<string, string>
            {
                ["targetEntityId"] = uid,
                ["category"] = "MECHANICAL_ELECTRICAL_GLITCHES",
                ["wrenchId"] = "yaw-cable-twist-limit-hang"
            });

        var tick1 = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 1, baseWorld, [], [yawWrench], new DeterministicRng(93001UL, "engine-turbine-subsystems", 1)),
            CancellationToken.None);

        Assert.Contains(tick1.EmittedEvents, e =>
            e.AlarmCode == "YAW-301"
            && e.Severity == AlarmSeverity.CRITICAL
            && e.Metadata?["sensorId"] == $"{uid}-YAW-TWIST");
        Assert.Contains(tick1.EmittedEvents, e =>
            e.Channel == EventChannel.NOTICE
            && e.EventType == "TURBINE_PROTECTIVE_SHUTDOWN_COMPLETED"
            && MessageCatalog.Default.FormatSummary(e).Contains("Automated protective shutdown complete", StringComparison.Ordinal));

        // 2. Complete PLC reboot -> emits PLC-101 ("grid resync in progress") then next tick emits paired TUR-105 ("Grid resynchronization complete")!
        var patch1 = tick1.StatePatch!;
        var worldAfterTrip = patch1(baseWorld);
        var rebootingUnit = worldAfterTrip.TurbineFleet.Turbines[0] with
        {
            TransitionPhase = TurbineTransitionPhase.PLC_REBOOTING,
            TransitionTicksRemaining = 1,
            TransitionTotalTicks = 0
        };
        var worldRebooting = worldAfterTrip with
        {
            TurbineFleet = worldAfterTrip.TurbineFleet with
            {
                Turbines = [rebootingUnit, .. worldAfterTrip.TurbineFleet.Turbines.Skip(1)]
            }
        };

        var tick2 = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 1, worldRebooting, [], [], new DeterministicRng(93001UL, "engine-turbine-subsystems", 2)),
            CancellationToken.None);

        Assert.Contains(tick2.EmittedEvents, e => e.AlarmCode == "PLC-101" && MessageCatalog.Default.FormatSummary(e).Contains("grid resync in progress", StringComparison.Ordinal));

        // BL-199 preserves real coasting/feathered RPM & pitch across PLC reboot completion, so grid resync can span multiple ticks.
        var patch2 = tick2.StatePatch!;
        var curWorld = patch2(worldRebooting);
        var resyncEvents = new List<EventEnvelope>();
        for (int t = 3; t <= 15 && !resyncEvents.Any(e => e.Channel == EventChannel.NOTICE && e.EventType == "TURBINE_GRID_RESYNC_COMPLETED"); t++)
        {
            var step = await engine.ExecuteTickAsync(
                new EngineTickInput(t, 1, curWorld, [], [], new DeterministicRng(93001UL, "engine-turbine-subsystems", t)),
                CancellationToken.None);
            resyncEvents.AddRange(step.EmittedEvents);
            curWorld = step.StatePatch!(curWorld);
        }

        Assert.Contains(resyncEvents, e =>
            e.Channel == EventChannel.NOTICE
            && e.EventType == "TURBINE_GRID_RESYNC_COMPLETED"
            && MessageCatalog.Default.FormatSummary(e).Contains("Grid resynchronization complete", StringComparison.Ordinal));
    }
}
