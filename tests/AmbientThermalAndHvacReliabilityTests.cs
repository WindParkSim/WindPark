using WindPark.Adapters.Catalog;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic tests for BL-064: OEM Ambient Thermal Envelopes (&gt;30 C smooth derating),
/// Nacelle Cooling Classes (PASSIVE_VENT vs. FORCED_AIR_FANS vs. ACTIVE_HVAC_CHILLER),
/// mild-weather AUTO chiller trap vs. ECO_OFF, 1.75x fouled-filter wear acceleration,
/// single-value TUR-XXX-HVAC-HRS sensor &amp; firewall stripping, 90d/720h-2160h failure curves,
/// and HVAC-401 / HVAC-402 recovery.
/// </summary>
public sealed class AmbientThermalAndHvacReliabilityTests
{
    [Fact]
    public async Task AmbientHeatwave_DeratesSmoothlyByCoolingClassAndEnvelope_AndActiveAutoMitigatesVsEcoOff()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.5);
        var template = baseWorld.TurbineFleet.Turbines[0];

        var v52Model = bundle.TurbineModels["compact-starter-0p85mw"]; // PASSIVE_VENT, derateStart 28, max 40
        var desertModel = bundle.TurbineModels["desert-high-temp-4mw"]; // ACTIVE_HVAC_CHILLER, derateStart 35, max 48
        var megaModel = bundle.TurbineModels["mega-onshore-7p5mw"]; // ACTIVE_HVAC_CHILLER, derateStart 30, max 45

        var tPassive = template with { TurbineId = "TUR-001", ModelId = v52Model.ModelId, RatedPowerMw = v52Model.RatedPowerMw, HvacLastCheckedDay = 10 };
        var tDesert = template with { TurbineId = "TUR-002", ModelId = desertModel.ModelId, RatedPowerMw = desertModel.RatedPowerMw, HvacCoolingMode = HvacCoolingMode.AUTO, HvacLastCheckedDay = 10 };
        var tMegaAuto = template with { TurbineId = "TUR-003", ModelId = megaModel.ModelId, RatedPowerMw = megaModel.RatedPowerMw, HvacCoolingMode = HvacCoolingMode.AUTO, HvacLastCheckedDay = 10 };
        var tMegaEco = template with { TurbineId = "TUR-004", ModelId = megaModel.ModelId, RatedPowerMw = megaModel.RatedPowerMw, RemoteFleetControl = false, HvacCoolingMode = HvacCoolingMode.ECO_OFF, HvacLastCheckedDay = 10 };

        // 38 C summer heatwave
        var hotWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                AmbientTempC = 38.0,
                DayNumber = 10,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(11.5, 0.0, 0.05, 0.0),
                    ["TUR-002"] = new(11.5, 0.0, 0.05, 0.0),
                    ["TUR-003"] = new(11.5, 0.0, 0.05, 0.0),
                    ["TUR-004"] = new(11.5, 0.0, 0.05, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [tPassive, tDesert, tMegaAuto, tMegaEco] }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var res = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 60, hotWorld, [], [], new DeterministicRng(64001UL, "engine-turbine-subsystems", 1)),
            CancellationToken.None);
        var next = res.StatePatch!(hotWorld).TurbineFleet.Turbines;

        // Passive vent (starts derating at 28 C) suffers heaviest derating at 38 C
        Assert.True(next[0].AmbientThermalDeratePct > 40.0);
        Assert.Equal(0.0, next[0].HvacDrawMw);

        // Desert 4 MW (starts at 35 C) with Active HVAC AUTO suffers minimal derating (< 10%)
        Assert.InRange(next[1].AmbientThermalDeratePct, 1.0, 10.0);
        Assert.True(next[1].HvacDrawMw >= 0.05);

        // Mega 7.5 MW AUTO chiller cuts ambient derating nearly in half vs ECO_OFF
        Assert.True(next[2].AmbientThermalDeratePct < next[3].AmbientThermalDeratePct);
        Assert.True(next[2].ActivePowerMw > next[3].ActivePowerMw);
        Assert.Equal(0.0, next[3].HvacDrawMw);
    }

    [Fact]
    public async Task MildWeatherAutoTrap_DrawsPowerAndAccumulatesFouledWearAt1p75x_WhileSnapshotStripsHiddenHours()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        var megaModel = bundle.TurbineModels["mega-onshore-7p5mw"];
        var t1 = baseWorld.TurbineFleet.Turbines[0] with
        {
            ModelId = megaModel.ModelId,
            RatedPowerMw = megaModel.RatedPowerMw,
            HvacCoolingMode = HvacCoolingMode.AUTO,
            HvacLastCheckedDay = 10,
            IntakeFilterFoulingPct = 55.0, // >= 45% -> 1.75x chiller wear!
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", megaModel.Archetype, 1, megaModel.EffectiveCapabilities).ToList()
        };
        var t2 = t1 with
        {
            TurbineId = "TUR-002",
            RemoteFleetControl = false,
            HvacCoolingMode = HvacCoolingMode.ECO_OFF,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-002", megaModel.Archetype, 1, megaModel.EffectiveCapabilities).ToList()
        };

        var mildWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                AmbientTempC = 23.0, // Mild day >= 22 C triggers AUTO chiller trap!
                DayNumber = 10,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(8.5, 0.0, 0.05, 0.0),
                    ["TUR-002"] = new(8.5, 0.0, 0.05, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1, t2] }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var res = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 60, mildWorld, [], [], new DeterministicRng(64002UL, "engine-turbine-subsystems", 1)),
            CancellationToken.None);
        var nextWorld = res.StatePatch!(mildWorld);
        var uAuto = nextWorld.TurbineFleet.Turbines[0];
        var uEco = nextWorld.TurbineFleet.Turbines[1];

        Assert.True(uAuto.HvacDrawMw >= 0.05);
        Assert.Equal(1.0, uAuto.HvacRuntimeHours, precision: 3);
        Assert.Equal(1.75, uAuto.HvacHoursSinceLastService, precision: 3);

        Assert.Equal(0.0, uEco.HvacDrawMw);
        Assert.Equal(0.0, uEco.HvacRuntimeHours, precision: 3);
        Assert.Equal(0.0, uEco.HvacHoursSinceLastService, precision: 3);

        // BL-135 Phase 2: HvacHoursSinceLastService remains a public CMMS runtime hour-meter for InspectionTrackerCatalog
        var snap = ScadaSnapshotProjector.Project(nextWorld, res.EmittedEvents, []);
        Assert.Equal(1.75, snap.TurbineFleet.Turbines[0].HvacHoursSinceLastService, precision: 3);
        var hvacSensor = ScadaSensorStatusBuilder.FindSensorById(snap, "TUR-001-HVAC-HRS");
        Assert.NotNull(hvacSensor);
        Assert.Equal("1.0 hr", hvacSensor!.CurrentValueDisplay);
        Assert.Equal("TUR-001-IO-NENV", hvacSensor.ControllerModuleId);
    }

    [Fact]
    public async Task Overdue90DayDamperSwitch_TriggersHvac402Jam_AndFilterServiceClearsBothHvacFaults()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        var megaModel = bundle.TurbineModels["mega-onshore-7p5mw"];
        var t1 = baseWorld.TurbineFleet.Turbines[0] with
        {
            ModelId = megaModel.ModelId,
            RatedPowerMw = megaModel.RatedPowerMw,
            HvacRecirculationMode = HvacRecirculationMode.FRESH_AIR,
            HvacLastCheckedDay = 1,
            HvacDamperJammed = false
        };
        var wx = baseWorld.WeatherSite with
        {
            AmbientTempC = 25.0,
            DayNumber = 110, // > 90 days untested
            TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
            {
                [t1.TurbineId] = new(9.0, 0.0, 0.05, 0.0)
            }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        int jammedCount = 0;
        TurbineUnitState? jammedUnit = null;
        for (int seed = 1; seed <= 200; seed++)
        {
            var w = baseWorld with { WeatherSite = wx, TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1] } };
            var cmd = new CommandEnvelope($"cmd-jam-{seed}", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, t1.TurbineId,
                CommandType.SET_TURBINE_HVAC_MODE, new Dictionary<string, string> { ["mode"] = "SMOKE_RECIRC" });
            var res = await engine.ExecuteTickAsync(
                new EngineTickInput(1, 5, w, [cmd], [], new DeterministicRng((ulong)(91000 + seed), "engine-turbine-subsystems", 1)),
                CancellationToken.None);
            var u = res.StatePatch!(w).TurbineFleet.Turbines[0];
            if (u.HvacDamperJammed)
            {
                jammedCount++;
                jammedUnit ??= u;
                Assert.Contains(res.EmittedEvents, e => e.AlarmCode == "HVAC-402");
            }
        }

        Assert.InRange(jammedCount / 200.0, 0.20, 0.42);
        Assert.NotNull(jammedUnit);

        // Completing pw-cooling-filter-service clears HvacDamperJammed, HvacCoolingFaulted, and HvacHoursSinceLastService!
        var svcEvent = TestEventFactory.Create(
            EventId: "wo-hvac-svc-1",
            Tick: 2,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: jammedUnit!.TurbineId,
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Cooling filter & HVAC service complete",
            Metadata: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.GENERATOR_STATOR),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE),
                ["templateId"] = "pw-cooling-filter-service"
            });

        var svcWorld = baseWorld with
        {
            WeatherSite = wx,
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = [jammedUnit with { HvacCoolingFaulted = true, HvacHoursSinceLastService = 880.0 }]
            }
        };
        var svcOut = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 5, svcWorld, [], [svcEvent], new DeterministicRng(64099UL, "engine-turbine-subsystems", 2)),
            CancellationToken.None);
        var restored = svcOut.StatePatch!(svcWorld).TurbineFleet.Turbines[0];
        Assert.False(restored.HvacDamperJammed);
        Assert.False(restored.HvacCoolingFaulted);
        Assert.Equal(110, restored.HvacLastCheckedDay);
        Assert.True(restored.HvacHoursSinceLastService < 1.0);
    }

    [Fact]
    public async Task ThermalDerates_EmitFactBasedSensorAlarms_WithoutHeatwaveWording()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.5);
        var desertModel = bundle.TurbineModels["desert-high-temp-4mw"]; // derateStart 35 C
        var t1 = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-001",
            ModelId = desertModel.ModelId,
            RatedPowerMw = desertModel.RatedPowerMw,
            HvacCoolingMode = HvacCoolingMode.ECO_OFF,
            AmbientThermalDeratePct = 0.0,
            IntakeFilterFoulingPct = 0.0,
            Telemetry = (baseWorld.TurbineFleet.Turbines[0].Telemetry ?? TurbineComponentTelemetry.Default) with
            {
                StatorWindingTempC = 90.0,
                ConverterTempC = 75.0
            }
        };

        var hotWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                AmbientTempC = 39.0,
                DayNumber = 12,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(11.5, 0.0, 0.05, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1] }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var res = await engine.ExecuteTickAsync(
            new EngineTickInput(10, 5, hotWorld, [], [], new DeterministicRng(64101UL, "engine-turbine-subsystems", 10)),
            CancellationToken.None);

        var ambAlarm = Assert.Single(res.EmittedEvents, e => e.AlarmCode == "THERM-203");
        Assert.Equal(AlarmSeverity.WARNING, ambAlarm.Severity);
        Assert.Equal(EventVisibility.PLAYER_SCADA, ambAlarm.Visibility);
        string ambText = MessageCatalog.Default.FormatSummary(ambAlarm);
        Assert.Contains(TurbineSensorIds.For("TUR-001").NacEnv, ambText, StringComparison.Ordinal);
        Assert.Contains("35.0", ambText, StringComparison.Ordinal);
        Assert.DoesNotContain("heatwave", ambText, StringComparison.OrdinalIgnoreCase);

        // Rising edge past StatorTempDerateC (102 C) & ConverterTempDerateC (88 C) emits THERM-202 & CONV-203.
        var tHotInternal = t1 with
        {
            IntakeFilterFoulingPct = 100.0,
            HvacCoolingMode = HvacCoolingMode.ECO_OFF,
            Telemetry = t1.SafeTelemetry with
            {
                StatorWindingTempC = TurbineSensorDescriptors.StatorTempDerateC - 2.0,
                ConverterTempC = TurbineSensorDescriptors.ConverterTempDerateC - 2.0
            }
        };
        var hotInternalWorld = hotWorld with
        {
            WeatherSite = hotWorld.WeatherSite with { AmbientTempC = 45.0 },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [tHotInternal] }
        };
        var res2 = await engine.ExecuteTickAsync(
            new EngineTickInput(11, 5, hotInternalWorld, [], [], new DeterministicRng(64102UL, "engine-turbine-subsystems", 11)),
            CancellationToken.None);
        var nextUnit = res2.StatePatch!(hotInternalWorld).TurbineFleet.Turbines[0];
        if (nextUnit.SafeTelemetry.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempDerateC
            && nextUnit.SafeTelemetry.StatorWindingTempC < 112.0)
        {
            var statorAlarm = Assert.Single(res2.EmittedEvents, e => e.AlarmCode == "THERM-202");
            string statorText = MessageCatalog.Default.FormatSummary(statorAlarm);
            Assert.Contains(TurbineSensorIds.For("TUR-001").StatRtd, statorText, StringComparison.Ordinal);
            Assert.Contains("102.0", statorText, StringComparison.Ordinal);
            Assert.DoesNotContain("heatwave", statorText, StringComparison.OrdinalIgnoreCase);
        }
        if (nextUnit.SafeTelemetry.ConverterTempC >= TurbineSensorDescriptors.ConverterTempDerateC
            && nextUnit.SafeTelemetry.ConverterTempC < TurbineSensorDescriptors.ConverterTempTripC)
        {
            var convAlarm = Assert.Single(res2.EmittedEvents, e => e.AlarmCode == "CONV-203");
            string convText = MessageCatalog.Default.FormatSummary(convAlarm);
            Assert.Contains(TurbineSensorIds.For("TUR-001").ConvTmp, convText, StringComparison.Ordinal);
            Assert.Contains("88.0", convText, StringComparison.Ordinal);
            Assert.DoesNotContain("heatwave", convText, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task PlantBessGridEngine_ExcludesManualDerateFromFaultAndCurtailmentLosses_WhileCountingThermalDerate()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 12.0);
        var template = baseWorld.TurbineFleet.Turbines[0];

        var tManual = template with
        {
            TurbineId = "TUR-001",
            OperationalState = TurbineOperationalState.DERATED,
            DerateCapPct = 70.0,
            ThermalDerateActive = false,
            ActivePowerMw = template.RatedPowerMw * 0.70,
            BreakerClosed = true,
            ParkedByOperator = false,
            LotoLocked = false
        };
        var manualWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                ActiveCurtailmentCause = CurtailmentCause.NONE,
                LostMwhByFaultDerate = 0.0,
                LostMwhByAgcCurtailment = 0.0,
                LostMwhByTransmissionCongestion = 0.0,
                LostMwhByEconomicCurtailment = 0.0
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [tManual] }
        };

        var plantEngine = new WindPark.Engines.PlantBessGrid.PlantBessGridEngine();
        var manualOut = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(5, 60, manualWorld, [], [], new DeterministicRng(64201UL, "engine-plant-bess-grid", 5)),
            CancellationToken.None);
        var manualPlant = manualOut.StatePatch!(manualWorld).PlantBessGrid;
        Assert.Equal(0.0, manualPlant.LostMwhByFaultDerate);
        Assert.Equal(0.0, manualPlant.LostMwhByAgcCurtailment);

        var tThermal = tManual with
        {
            ThermalDerateActive = true,
            AmbientThermalDeratePct = 20.0
        };
        var thermalWorld = manualWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [tThermal] }
        };
        var thermalOut = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(6, 60, thermalWorld, [], [], new DeterministicRng(64202UL, "engine-plant-bess-grid", 6)),
            CancellationToken.None);
        var thermalPlant = thermalOut.StatePatch!(thermalWorld).PlantBessGrid;
        Assert.True(thermalPlant.LostMwhByFaultDerate > 0.0);
    }
}
