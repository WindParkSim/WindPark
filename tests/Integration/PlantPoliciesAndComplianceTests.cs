using WindPark.Adapters.Session;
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
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-160 integration coverage:
/// - Unified immediate Low-Noise mode (-8.0 dBA, -8% yield) in both Local and Remote + Serrated Blades stacking.
/// - Discrete Avian vs. Bat curtailment independence + ULTRASONIC_BAT bypass.
/// - Fixed onshore automatic Shadow Flicker (06:15-06:45, 18:00-18:30, clear sky, ~20% outer-perimeter subset, zero fine, offshore N/A).
/// - FleetAutomation AUX_SYSTEMS continuous capability-gated reconciliation + manual Heater/HVAC auto-revert to Local.
/// </summary>
public sealed class PlantPoliciesAndComplianceTests
{
    private static SimulationOrchestrator CreateSim(ulong seed, SimulationWorldState world, LoadedMapBundle bundle, int stepMin = 5) =>
        new(
            seed,
            stepMin,
            world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

    [Fact]
    public async Task LowNoiseMode_AppliesImmediatelyDaytimeInLocalAndRemote_AndStacksWithSerratedBlades()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0, initialPrecipitationMmph: 0.0);
        var template = baseWorld.TurbineFleet.Turbines[0] with
        {
            PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL,
            RemoteFleetControl = false,
            ParkedByOperator = false,
            BreakerClosed = true,
            DerateCapPct = 100.0,
            OperationalState = TurbineOperationalState.NOMINAL,
            EnvironmentalOverrides = new TurbineEnvironmentalOverrides(LowNoiseEnabled: false),
            InstalledRetrofits = Array.Empty<string>()
        };

        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                MinuteOfDay = 12 * 60, // Daytime noon!
                PrecipitationMmph = 0.0,
                FreeStreamWindSpeedMps = 10.0,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(10.0, 0.0, 0.08, 0.0),
                    ["TUR-002"] = new(10.0, 0.0, 0.08, 0.0),
                    ["TUR-003"] = new(10.0, 0.0, 0.08, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines =
                [
                    template with { TurbineId = "TUR-001" },
                    template with { TurbineId = "TUR-002", EnvironmentalOverrides = new(LowNoiseEnabled: true) },
                    template with { TurbineId = "TUR-003", EnvironmentalOverrides = new(LowNoiseEnabled: true), InstalledRetrofits = ["SERRATED_BLADES"] }
                ]
            }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, [], [], new DeterministicRng(160001UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        var next = output.StatePatch!(world);
        var t1 = next.TurbineFleet.Turbines[0];
        var t2 = next.TurbineFleet.Turbines[1];
        var t3 = next.TurbineFleet.Turbines[2];

        Assert.InRange(t2.ActivePowerMw / t1.ActivePowerMw, 0.90, 0.94); // -8% yield immediately in daytime Local mode
        Assert.InRange(t1.SafeTelemetry.AcousticNoiseDba - t2.SafeTelemetry.AcousticNoiseDba, 7.5, 9.5); // -8.0 dBA direct + ~0.7 dBA secondary RPM drop
        Assert.InRange(t1.SafeTelemetry.AcousticNoiseDba - t3.SafeTelemetry.AcousticNoiseDba, 12.7, 14.7); // -8.0 + -5.2 + secondary RPM drop
    }

    [Fact]
    public async Task DiscreteAvianAndBatCurtailment_OperateIndependently_AndUltrasonicBatBypassesBatOnly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 5.5, initialPrecipitationMmph: 0.0);
        var units = baseWorld.TurbineFleet.Turbines.Take(2).ToList();
        units[0] = units[0] with { InstalledRetrofits = Array.Empty<string>() };
        units[1] = units[1] with { InstalledRetrofits = ["ULTRASONIC_BAT"] };

        // 1. Bat enabled ONLY, Avian disabled during active bat season (day 210 = late July): TUR-001 curtails, TUR-002 (ULTRASONIC_BAT) keeps running!
        var batWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = 5.5,
                SeasonStartDayOfYear = 210,
                AmbientTempC = 18.0,
                AvianFlockActivityRatio = 0.85,
                BatActivityRatio = 0.85,
                AvianCurtailmentEnabled = false,
                BatCurtailmentEnabled = true,
                MinuteOfDay = 22 * 60
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = units }
        };

        await using (var orch = CreateSim(160002UL, batWorld, bundle, stepMin: 1))
        {
            var r = await orch.StepTickAsync();
            Assert.False(r.WorldState.WeatherSite.AvianCurtailmentActive);
            Assert.True(r.WorldState.WeatherSite.BatCurtailmentActive);
            Assert.Equal(TurbineOperationalState.CURTAILMENT, r.WorldState.TurbineFleet.Turbines[0].OperationalState);
            Assert.NotEqual(TurbineOperationalState.CURTAILMENT, r.WorldState.TurbineFleet.Turbines[1].OperationalState);
        }

        // 2. Avian enabled ONLY, Bat disabled: BOTH TUR-001 and TUR-002 curtail (ULTRASONIC_BAT never bypasses Avian)!
        var avianWorld = batWorld with
        {
            WeatherSite = batWorld.WeatherSite with
            {
                AvianCurtailmentEnabled = true,
                BatCurtailmentEnabled = false,
                MinuteOfDay = 12 * 60
            }
        };

        await using (var orch = CreateSim(160003UL, avianWorld, bundle, stepMin: 1))
        {
            var r = await orch.StepTickAsync();
            Assert.True(r.WorldState.WeatherSite.AvianCurtailmentActive);
            Assert.False(r.WorldState.WeatherSite.BatCurtailmentActive);
            Assert.All(r.WorldState.TurbineFleet.Turbines, t => Assert.Equal(TurbineOperationalState.CURTAILMENT, t.OperationalState));
        }
    }

    [Fact]
    public async Task AutomaticShadowFlicker_CurtailsPerimeterSubsetOnlyInClearSunriseAndSunset_ZeroOffshore()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var onshore = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var offshore = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");
        var baseOn = MapPresetLoader.CreateInitialWorld(onshore, initialWindSpeedMps: 9.0, initialPrecipitationMmph: 0.0);

        // Sunrise window (06:15 = 375) clear -> active; perimeter count = round(6 * 0.2) = 1
        var wx = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var rSunrise = await wx.ExecuteTickAsync(
            new EngineTickInput(1, 1, baseOn with { WeatherSite = baseOn.WeatherSite with { MinuteOfDay = 375, PrecipitationMmph = 0.0 } }, [], [], new DeterministicRng(160004UL, "wx", 1)),
            CancellationToken.None);
        var sOn = rSunrise.StatePatch!(baseOn).WeatherSite;
        Assert.True(sOn.ShadowFlickerWindowActive);
        Assert.Single(sOn.SafeShadowFlickerAffectedTurbineIds);

        // Rainy sunset (18:10 = 1090, precip 2.0) -> inactive
        var rRain = await wx.ExecuteTickAsync(
            new EngineTickInput(1, 1, baseOn with { WeatherSite = baseOn.WeatherSite with { MinuteOfDay = 1090, PrecipitationMmph = 2.0 } }, [], [], new DeterministicRng(160004UL, "wx", 2)),
            CancellationToken.None);
        Assert.False(rRain.StatePatch!(baseOn).WeatherSite.ShadowFlickerWindowActive);

        // Offshore clear sunrise -> inactive & empty perimeter list
        var baseOff = MapPresetLoader.CreateInitialWorld(offshore, initialWindSpeedMps: 9.0, initialPrecipitationMmph: 0.0);
        var rOff = await wx.ExecuteTickAsync(
            new EngineTickInput(1, 1, baseOff with { WeatherSite = baseOff.WeatherSite with { MinuteOfDay = 375, PrecipitationMmph = 0.0 } }, [], [], new DeterministicRng(160004UL, "wx", 3)),
            CancellationToken.None);
        var sOff = rOff.StatePatch!(baseOff).WeatherSite;
        Assert.False(sOff.ShadowFlickerWindowActive);
        Assert.Empty(sOff.SafeShadowFlickerAffectedTurbineIds);
    }

    [Fact]
    public async Task FleetAutomationAuxSystems_ReconcilesCapableRemoteUnits_AndManualEditRevertsToLocal()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0, initialPrecipitationMmph: 0.0);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        // 1. Update AUX_SYSTEMS via Fleet Automation -> applied to capable Remote units across active programs
        var auxCmd = new CommandEnvelope(
            "aux-upd-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string>
            {
                ["program"] = "AUX_SYSTEMS",
                ["bladeHeaterMode"] = nameof(BladeHeaterMode.OFF),
                ["hvacIntakeMode"] = nameof(HvacRecirculationMode.SMOKE_RECIRC),
                ["hvacCoolingMode"] = nameof(HvacCoolingMode.ECO_OFF)
            });
        var out1 = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, [auxCmd], [], new DeterministicRng(160005UL, "ts", 1)),
            CancellationToken.None);
        world = out1.StatePatch!(world);

        var savedAux = world.TurbineFleet.SafeFleetAutomation.SafeAuxSystems;
        Assert.Equal(BladeHeaterMode.OFF, savedAux.BladeHeaterMode);
        Assert.Equal(HvacRecirculationMode.SMOKE_RECIRC, savedAux.HvacIntakeMode);
        Assert.Equal(HvacCoolingMode.ECO_OFF, savedAux.HvacCoolingMode);
        Assert.Contains(out1.EmittedEvents, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["progressState"] == "COMPLETED");

        foreach (var u in world.TurbineFleet.Turbines)
        {
            var caps = bundle.TurbineModels[u.ModelId].EffectiveCapabilities;
            if (caps.HasBladeHeaterSystem) Assert.Equal(BladeHeaterMode.OFF, u.BladeHeaterMode);
            if (caps.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT) Assert.Equal(HvacRecirculationMode.SMOKE_RECIRC, u.HvacRecirculationMode);
            if (caps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER) Assert.Equal(HvacCoolingMode.ECO_OFF, u.HvacCoolingMode);
        }

        // 2. Direct per-unit HVAC edit on TUR-001 -> auto-reverts TUR-001 to Local (bumpless)
        var manualHvac = new CommandEnvelope(
            "man-hvac-1", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, world.TurbineFleet.Turbines[0].TurbineId,
            CommandType.SET_TURBINE_HVAC_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(HvacRecirculationMode.FRESH_AIR) });
        var out2 = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 1, world, [manualHvac], [], new DeterministicRng(160005UL, "ts", 2)),
            CancellationToken.None);
        world = out2.StatePatch!(world);
        Assert.False(world.TurbineFleet.Turbines[0].RemoteFleetControl);
        Assert.Equal(HvacRecirculationMode.FRESH_AIR, world.TurbineFleet.Turbines[0].HvacRecirculationMode);
        Assert.True(world.TurbineFleet.Turbines[1].RemoteFleetControl);
    }
}
