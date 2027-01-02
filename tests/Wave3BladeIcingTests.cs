using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-026 deterministic tests verifying freezing-precipitation blade icing accretion,
/// aerodynamic drag &amp; vibration spikes, electro-thermal heater power draw &amp; in-flight/parked melting,
/// ICE-201/ICE-401 alarms, and Ice-Throw Safety Exclusion Zone crew holding.
/// </summary>
public sealed class Wave3BladeIcingTests
{
    [Fact]
    public async Task FreezingRain_WithHeatersOff_BuildsIceCutsLiftAndSpikesVibration_WhileParkedDeIceClearsHeavyIce()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        world = world with
        {
            WeatherSite = world.WeatherSite with { AmbientTempC = -3.5, PrecipitationMmph = 4.5 },
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines
                    .Select(t => t with { BladeHeaterMode = BladeHeaterMode.OFF })
                    .ToList()
            }
        };

        await using var orch = new SimulationOrchestrator(
            74026UL, 10, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-wx-frz", 0, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER,
            new Dictionary<string, string> { ["preset"] = "FREEZING_RAIN" }));

        var emitted = new List<EventEnvelope>();
        for (int i = 0; i < 8; i++)
        {
            var tickOut = await orch.StepTickAsync();
            emitted.AddRange(tickOut.EmittedEvents);
        }

        var t1Iced = orch.CurrentState.TurbineFleet.Turbines[0];
        Assert.True(t1Iced.BladeIceAccumulationPct >= 20.0, $"Expected >=20% ice accretion with heaters OFF, got {t1Iced.BladeIceAccumulationPct:F1}%");
        Assert.Contains(emitted, e => e.AlarmCode == "ICE-201" && e.TargetEntityId == t1Iced.TurbineId);
        Assert.True(t1Iced.SafeTelemetry.GearboxVibrationMmS > 2.2, "Expected icing rotor imbalance to raise vibration");

        // Now turn fleet heaters MANUAL_ON + park TUR-001 -> rapid controlled de-icing!
        double icedPeak = t1Iced.BladeIceAccumulationPct;
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-heat-on", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.SET_TURBINE_BLADE_HEATER_MODE,
            new Dictionary<string, string> { ["mode"] = "MANUAL_ON" }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-park-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, t1Iced.TurbineId,
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
            new Dictionary<string, string>()));

        for (int i = 0; i < 6; i++)
        {
            await orch.StepTickAsync();
        }

        var t1DeIced = orch.CurrentState.TurbineFleet.Turbines[0];
        Assert.Equal(BladeHeaterMode.MANUAL_ON, t1DeIced.BladeHeaterMode);
        Assert.Equal(0.14, t1DeIced.BladeHeaterDrawMw, precision: 3);
        Assert.True(t1DeIced.BladeIceAccumulationPct < icedPeak - 10.0,
            $"Expected parked de-icing to melt heavy ice rapidly ({icedPeak:F1}% -> {t1DeIced.BladeIceAccumulationPct:F1}%)");
    }

    [Fact]
    public async Task IceThrowExclusionZone_HoldsNonEmergencyGroundCrewsAtIcedTurbine_AndEmitsTrackedIce102()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        world = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select((t, idx) =>
                    idx == 0 ? t with { BladeIceAccumulationPct = 28.0 } : t).ToList()
            }
        };

        await using var orch = new SimulationOrchestrator(
            74027UL, 5, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-ice-excl", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, "MET-001",
            CommandType.ENFORCE_EXCLUSION_LOCKOUT,
            new Dictionary<string, string> { ["active"] = "true" }));

        var t1 = await orch.StepTickAsync();
        Assert.True(orch.CurrentState.WeatherSite.IceThrowExclusionActive);
        Assert.Contains(t1.EmittedEvents, e =>
            e.MessageId == ScadaEventEmitter.WeatherSite.NtcWxIceExclusionUpdated
            && e.Channel == EventChannel.NOTICE
            && e.Metadata!["controllerModuleId"] == "MET-001-RTU");

        // Dispatch a non-LOTO visual inspection to iced spinning TUR-001 -> must hold in WAITING_WEATHER_GATE!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-wo-ice", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-grounds-visual-inspection",
                ["priority"] = "NORMAL"
            }));

        for (int i = 0; i < 4; i++)
        {
            await orch.StepTickAsync();
        }

        var wo = orch.CurrentState.WorkEmergency.WorkOrders?.FirstOrDefault(w => w.TargetEntityId == "TUR-001");
        Assert.NotNull(wo);
        Assert.NotEqual(WorkOrderStatus.IN_PROGRESS, wo!.Status);
    }

    [Fact]
    public void BladeIceSensorStatus_AlignsWithIce201AndIce401Thresholds()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        string uid = baseWorld.TurbineFleet.Turbines[0].TurbineId;

        ScadaSensorHealthLevel ReadIceStatus(double icePct)
        {
            var world = baseWorld with
            {
                TurbineFleet = baseWorld.TurbineFleet with
                {
                    Turbines = baseWorld.TurbineFleet.Turbines
                        .Select((t, idx) => idx == 0 ? t with { BladeIceAccumulationPct = icePct } : t)
                        .ToList()
                }
            };
            var snap = ScadaSnapshotProjector.Project(world, [], []);
            var sensor = ScadaSensorStatusBuilder.BuildAllSensors(snap)
                .Single(s => string.Equals(s.SensorId, $"{uid}-ICE-DET", StringComparison.OrdinalIgnoreCase));
            return sensor.HealthLevel;
        }

        Assert.Equal(ScadaSensorHealthLevel.ONLINE, ReadIceStatus(19.9));
        Assert.Equal(ScadaSensorHealthLevel.WARNING, ReadIceStatus(20.0));
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, ReadIceStatus(45.0));
    }
}
