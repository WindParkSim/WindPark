using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-032 deterministic tests covering heat-wave air-density output scaling, smoke/dust intake
/// filter fouling, HVAC SMOKE_RECIRC trade-off (-80% clogging vs. +6.5°C offset), progressive
/// COOL-201 -> THERM-201 -> Soft Thermal Derate -> THERM-401 trip & filter service cleanup,
/// plus 138 kV main transformer radiator fouling / DGA H2 escalation (XFMR-201/202/401) & service.
/// </summary>
public sealed class Wave3ThermalCoolingAndSmokeTests
{
    [Fact]
    public async Task SmokeAndDustPlume_FoulsFreshAirFiltersToOverTempTrip_WhileSmokeRecircProtectsAndFilterServiceRestores()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var baseNebraska = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(baseNebraska, initialWindSpeedMps: 10.5);

        // Compare baseline 15°C output vs 44°C heat-wave reduced air-density output
        var engine = new TurbineSubsystemsEngine(turbineModels: baseNebraska.TurbineModels, enforceSubmoduleWatchdog: false);
        var coolWorld = world with
        {
            WeatherSite = world.WeatherSite with
            {
                AmbientTempC = 15.0,
                AirDensityKgM3 = 1.225
            }
        };
        var outCool = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, coolWorld, [], [], new DeterministicRng(750321UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        double coolMw = outCool.StatePatch!(coolWorld).TurbineFleet.Turbines[0].ActivePowerMw;

        var heatWaveWorld = world with
        {
            WeatherSite = world.WeatherSite with
            {
                AmbientTempC = 44.0,
                AirDensityKgM3 = Math.Round(1.225 * (288.15 / (273.15 + 44.0)), 4)
            }
        };
        var outHeatWave = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, heatWaveWorld, [], [], new DeterministicRng(750321UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        double hotMw = outHeatWave.StatePatch!(heatWaveWorld).TurbineFleet.Turbines[0].ActivePowerMw;
        Assert.True(hotMw < coolMw, $"Expected reduced air-density power during 44°C heat wave (cool={coolMw} MW, hot={hotMw} MW)");

        // Heat-wave day (42°C) + heavy dust/smoke plume:
        // TUR-001 stays on FRESH_AIR; TUR-002 switches to SMOKE_RECIRC (-80% clogging)!
        var hotDustWorld = world with
        {
            WeatherSite = world.WeatherSite with
            {
                AmbientTempC = 42.0,
                AirDensityKgM3 = Math.Round(1.225 * (288.15 / (273.15 + 42.0)), 4),
                SmokePlumeDensityRatio = 0.85,
                DustStormIntensityRatio = 0.90
            }
        };

        var recircCmd = new CommandEnvelope(
            "cmd-hvac-recirc-2", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-002",
            CommandType.SET_TURBINE_HVAC_MODE, new Dictionary<string, string> { ["mode"] = "SMOKE_RECIRC" });

        var outHot1 = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, hotDustWorld, [recircCmd], [], new DeterministicRng(750322UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        hotDustWorld = outHot1.StatePatch!(hotDustWorld);
        Assert.Equal(HvacRecirculationMode.SMOKE_RECIRC, hotDustWorld.TurbineFleet.Turbines[1].HvacRecirculationMode);

        // Run dust+smoke storm long enough for realistic fouling rates (0.048%/min dust, 0.035%/min smoke)
        // to cross 45% fouling -> COOL-201 -> THERM-201 -> Soft Derate -> THERM-401 trip on TUR-001 (FRESH_AIR),
        // while TUR-002 (SMOKE_RECIRC) fouls 5x slower and stays online!
        var allEvents = new List<EventEnvelope>(outHot1.EmittedEvents);
        for (int t = 2; t <= 160; t++)
        {
            var tickOut = await engine.ExecuteTickAsync(
                new EngineTickInput(t, 10, hotDustWorld, [], [], new DeterministicRng(750322UL, "turbine-subsystems", t)),
                CancellationToken.None);
            hotDustWorld = tickOut.StatePatch!(hotDustWorld);
            allEvents.AddRange(tickOut.EmittedEvents);
            if (hotDustWorld.TurbineFleet.Turbines[0].OperationalState == TurbineOperationalState.FAULT_TRIP) break;
        }

        var tFresh = hotDustWorld.TurbineFleet.Turbines[0];
        var tRecirc = hotDustWorld.TurbineFleet.Turbines[1];

        Assert.True(tFresh.IntakeFilterFoulingPct > tRecirc.IntakeFilterFoulingPct * 3.0,
            $"Expected FRESH_AIR fouling ({tFresh.IntakeFilterFoulingPct}%) >> SMOKE_RECIRC fouling ({tRecirc.IntakeFilterFoulingPct}%)");
        Assert.Contains(allEvents, e => e.AlarmCode == "COOL-201" && e.TargetEntityId == "TUR-001");
        Assert.Contains(allEvents, e => e.AlarmCode == "THERM-201" && e.TargetEntityId == "TUR-001");
        Assert.Contains(allEvents, e => e.AlarmCode is "THERM-401" or "CONV-401" && e.TargetEntityId == "TUR-001");
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, tFresh.OperationalState);
        Assert.NotEqual(TurbineOperationalState.FAULT_TRIP, tRecirc.OperationalState);

        // Completing pw-cooling-filter-service resets fouling, IntakeFilterDeltaPPa, and ThermalDerateActive!
        var filterServiceDone = new EventEnvelope(
            EventId: "wo-cool-done",
            Tick: 21,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Nacelle cooling filter service complete",
            Metadata: new Dictionary<string, string>
            {
                ["templateId"] = "pw-cooling-filter-service",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.GENERATOR_STATOR),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            });

        var outClean = await engine.ExecuteTickAsync(
            new EngineTickInput(21, 5, hotDustWorld, [], [filterServiceDone], new DeterministicRng(750322UL, "turbine-subsystems", 21)),
            CancellationToken.None);
        var cleaned = outClean.StatePatch!(hotDustWorld).TurbineFleet.Turbines[0];
        Assert.Equal(0.0, cleaned.IntakeFilterFoulingPct);
        Assert.Equal(60.0, cleaned.SafeTelemetry.IntakeFilterDeltaPPa);
        Assert.False(cleaned.ThermalDerateActive);
    }

    [Fact]
    public async Task SubstationTransformer_FoulingAndHeatCreep_TriggersXfmr201AndXfmr401Trip_ClearedBySubstationCoolingService()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 12.0);

        // High ambient heat + high fleet output + substation transformer DGA/cooling creep event!
        var spinningTurbines = world.TurbineFleet.Turbines.Select(t => t with { ActivePowerMw = 3.0 }).ToList();
        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                AmbientTempC = 44.0,
                DustStormIntensityRatio = 0.85,
                SmokePlumeDensityRatio = 0.50
            },
            TurbineFleet = world.TurbineFleet with { Turbines = spinningTurbines }
        };

        var plantEngine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile);

        var dgaCreepEv = new EventEnvelope(
            EventId: "ev-xfmr-creep",
            Tick: 1,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "SUB-001",
            EventType: "INTERNAL_EVENT_EFFECT",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Substation XFMR cooling & DGA creep",
            Metadata: new Dictionary<string, string>
            {
                ["eventId"] = "substation-xfmr-cooling-dga-creep"
            });

        var allEvents = new List<EventEnvelope>();
        for (int t = 1; t <= 100; t++)
        {
            var incoming = t == 1 ? new[] { dgaCreepEv } : Array.Empty<EventEnvelope>();
            var tickOut = await plantEngine.ExecuteTickAsync(
                new EngineTickInput(t, 10, world, [], incoming, new DeterministicRng(750325UL, "plant-bess-grid", t)),
                CancellationToken.None);
            world = tickOut.StatePatch!(world);
            allEvents.AddRange(tickOut.EmittedEvents);
            if (allEvents.Any(static e => e.AlarmCode == "XFMR-401")) break;
        }

        Assert.Contains(allEvents, e => e.AlarmCode == "XFMR-201");
        Assert.Contains(allEvents, e => e.AlarmCode == "XFMR-401" && e.Severity == AlarmSeverity.CRITICAL);
        var subAfterTrip = world.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "SUB-001");
        Assert.True(subAfterTrip.Faulted);
        Assert.False(subAfterTrip.BreakerClosed);

        // Completing pw-substation-cooling clears radiator fouling, DGA H2, and thermal derate!
        long svcTick = world.Tick + 1;
        var subCoolingDone = new EventEnvelope(
            EventId: "wo-sub-cool-done",
            Tick: svcTick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SUB-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Substation transformer radiator cooling service complete",
            Metadata: new Dictionary<string, string>
            {
                ["templateId"] = "pw-substation-cooling",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.MV_FEEDER_SUBSTATION),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE)
            });

        var outSvc = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(svcTick, 5, world, [], [subCoolingDone], new DeterministicRng(750325UL, "plant-bess-grid", svcTick)),
            CancellationToken.None);
        var subTelClean = outSvc.StatePatch!(world).PlantBessGrid.SafeSubstationTelemetry;
        Assert.Equal(0.0, subTelClean.MainXfmrCoolingFoulingPct);
        Assert.Equal(22.0, subTelClean.MainXfmrDgaH2Ppm);
        Assert.False(subTelClean.MainXfmrThermalDerateActive);
    }

    [Fact]
    public async Task SubstationTransformer_OnafCooling_ReducesEquilibriumBy8C_AndKeepsDerateAndAlertsAlignedWithSensor()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 12.0);
        var spinningTurbines = baseWorld.TurbineFleet.Turbines.Select(t => t with { ActivePowerMw = 3.0 }).ToList();
        baseWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                AmbientTempC = 38.0,
                DustStormIntensityRatio = 0.0,
                SmokePlumeDensityRatio = 0.0
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = spinningTurbines }
        };

        var worldWithoutOnaf = baseWorld;
        var worldWithOnaf = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                InstalledPlantUpgrades = ["SUB_TX_ONAF_COOLING"]
            }
        };

        var plantEngine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile);

        for (int t = 1; t <= 40; t++)
        {
            var outBase = await plantEngine.ExecuteTickAsync(
                new EngineTickInput(t, 10, worldWithoutOnaf, [], [], new DeterministicRng(910001UL, "plant-bess-grid", t)),
                CancellationToken.None);
            worldWithoutOnaf = outBase.StatePatch!(worldWithoutOnaf);

            var outOnaf = await plantEngine.ExecuteTickAsync(
                new EngineTickInput(t, 10, worldWithOnaf, [], [], new DeterministicRng(910001UL, "plant-bess-grid", t)),
                CancellationToken.None);
            worldWithOnaf = outOnaf.StatePatch!(worldWithOnaf);

            var onafSub = worldWithOnaf.PlantBessGrid.SafeSubstationTelemetry;
            Assert.Equal(onafSub.MainXfmrTopOilTempC >= PlantAndBessSensorDescriptors.MainXfmrThermalDerateC, onafSub.MainXfmrThermalDerateActive);
            if (outOnaf.EmittedEvents.Any(static e => e.AlarmCode == "XFMR-201"))
            {
                Assert.True(onafSub.MainXfmrTopOilTempC >= PlantAndBessSensorDescriptors.MainXfmrTopOilWarningC);
            }
        }

        double diffC = worldWithoutOnaf.PlantBessGrid.SafeSubstationTelemetry.MainXfmrTopOilTempC
            - worldWithOnaf.PlantBessGrid.SafeSubstationTelemetry.MainXfmrTopOilTempC;
        Assert.InRange(diffC, 7.5, 8.5);
    }
}
