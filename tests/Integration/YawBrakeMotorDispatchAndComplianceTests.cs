using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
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
/// BL-111 Step 2C deterministic regression tests verifying dedicated dispatch templates
/// (pw-yaw-brake-service, pw-fleet-yaw-brake-service, pw-yaw-motor-replacement),
/// isolated repair scopes, routine compliance findings with zero INTERNAL_ONLY leakage,
/// and Tier-1 plant-wide fleet sweep expansion.
/// </summary>
public sealed class YawBrakeMotorDispatchAndComplianceTests
{
    private static (SimulationWorldState World, TurbineSubsystemsEngine Engine) CreateSetup(
        int dayNumber = 190,
        double ambientTempC = 20.0,
        double padDepthMm = 18.0,
        int lastServicedDay = 1,
        bool dragActive = false,
        bool depletedLockout = false,
        double dragMult = 1.0,
        double motorTempC = 26.0,
        double motorWearPct = 0.0,
        bool motorThermalLockout = false,
        bool motorFailed = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var template = baseWorld.TurbineFleet.Turbines[0];
        var model = bundle.TurbineModels[template.ModelId];

        var unit = template with
        {
            TurbineId = "TUR-001",
            ModelId = model.ModelId,
            Archetype = model.Archetype,
            RatedPowerMw = model.RatedPowerMw,
            RotorDiameterM = model.RotorDiameterM,
            OperationalState = TurbineOperationalState.NOMINAL,
            YawBrakeDragActive = dragActive,
            YawBrakeDepletedLockout = depletedLockout,
            YawMotorThermalLockout = motorThermalLockout,
            YawMotorFailed = motorFailed,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", model.Archetype, 1, model.EffectiveCapabilities).ToList(),
            Telemetry = template.SafeTelemetry with
            {
                YawAngleDeg = 180.0,
                YawErrorDeg = 0.0,
                YawBrakePadDepthMm = padDepthMm,
                YawBrakeLastServicedDay = lastServicedDay,
                YawMotorTempC = motorTempC,
                GearboxOilLevelPct = 95.0
            },
            HousingSealIntegrityPct = 95.0
        };

        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = 9.5,
                WindDirectionDeg = 180.0,
                AmbientTempC = ambientTempC,
                DayNumber = dayNumber,
                MinuteOfDay = 600,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(9.5, 0.0, 0.12, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] },
            DomainInternal = baseWorld.SafeDomainInternal.WithTurbine(
                "TUR-001",
                TurbineInternalState.Default with
                {
                    YawMotorWearPct = motorWearPct,
                    YawBrakeDragMultiplier = dragMult
                })
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        return (world, engine);
    }

    private static async Task<(SimulationWorldState State, IReadOnlyList<EventEnvelope> Events)> StepWithEventAsync(
        TurbineSubsystemsEngine engine,
        SimulationWorldState world,
        long tick,
        EventEnvelope ev)
    {
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(
                tick,
                1,
                world,
                [],
                [ev],
                new DeterministicRng(111280UL + (ulong)tick, "engine-turbine-subsystems", tick)),
            CancellationToken.None);
        return (output.StatePatch!(world), output.EmittedEvents);
    }

    [Fact]
    public async Task YawBrakeService_RestoresPadDepthClearsDragAndResetsTimer_PreservesMotorFailure()
    {
        var (world, engine) = CreateSetup(
            dayNumber: 190,
            padDepthMm: 2.2,
            lastServicedDay: 1,
            dragActive: true,
            depletedLockout: true,
            dragMult: 3.0,
            motorTempC: 92.0,
            motorWearPct: 95.0,
            motorThermalLockout: true,
            motorFailed: true);

        var woEv = TestEventFactory.Create(
            EventId: "wo-ybrk-1",
            Tick: 1,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Yaw brake service complete",
            Metadata: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE),
                ["templateId"] = "pw-yaw-brake-service"
            });

        var (after, events) = await StepWithEventAsync(engine, world, 1, woEv);
        var t = after.TurbineFleet.Turbines[0];
        var internalState = after.SafeDomainInternal.GetTurbine("TUR-001");

        Assert.Equal(18.0, t.SafeTelemetry.YawBrakePadDepthMm, precision: 2);
        Assert.Equal(190, t.SafeTelemetry.YawBrakeLastServicedDay);
        Assert.False(t.YawBrakeDragActive);
        Assert.False(t.YawBrakeDepletedLockout);
        Assert.Equal(1.0, internalState.YawBrakeDragMultiplier, precision: 2);
        Assert.Contains(events, e => e.AlarmCode == "YAW-106" && e.EventType == "YAW_BRAKE_SERVICE_COMPLETED");

        // Motor burnout state must remain untouched; requires pw-yaw-motor-replacement.
        Assert.True(t.YawMotorFailed);
        Assert.True(t.YawMotorThermalLockout);
        Assert.Equal(95.0, internalState.YawMotorWearPct, precision: 2);
    }

    [Fact]
    public async Task YawMotorReplacement_ClearsMotorFaultAndWear_PreservesPadDepthAndDrag()
    {
        var (world, engine) = CreateSetup(
            dayNumber: 120,
            ambientTempC: 20.0,
            padDepthMm: 3.1,
            lastServicedDay: 15,
            dragActive: true,
            depletedLockout: false,
            dragMult: 2.8,
            motorTempC: 112.0,
            motorWearPct: 100.0,
            motorThermalLockout: true,
            motorFailed: true);

        var woEv = TestEventFactory.Create(
            EventId: "wo-ymot-1",
            Tick: 1,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Yaw motor replacement complete",
            Metadata: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["templateId"] = "pw-yaw-motor-replacement"
            });

        var (after, events) = await StepWithEventAsync(engine, world, 1, woEv);
        var t = after.TurbineFleet.Turbines[0];
        var internalState = after.SafeDomainInternal.GetTurbine("TUR-001");

        Assert.False(t.YawMotorFailed);
        Assert.False(t.YawMotorThermalLockout);
        Assert.True(t.SafeTelemetry.YawMotorTempC < 40.0);
        Assert.Equal(0.0, internalState.YawMotorWearPct, precision: 2);
        Assert.Contains(events, e => e.AlarmCode == "YAW-107" && e.EventType == "YAW_MOTOR_REPLACED");

        // Yaw brake pads and caliper drag must remain untouched; requires pw-yaw-brake-service.
        Assert.Equal(3.1, t.SafeTelemetry.YawBrakePadDepthMm, precision: 2);
        Assert.Equal(15, t.SafeTelemetry.YawBrakeLastServicedDay);
        Assert.True(t.YawBrakeDragActive);
        Assert.Equal(2.8, internalState.YawBrakeDragMultiplier, precision: 2);
    }

    [Fact]
    public async Task RoutineCompliance_ReportsYawBrakeAndMotorFindings_WithoutLeakingInternalFields()
    {
        var (degradedWorld, engine) = CreateSetup(
            dayNumber: 30,
            padDepthMm: 3.8,
            dragActive: false,
            dragMult: 2.9,
            motorTempC: 96.4,
            motorWearPct: 68.5,
            motorThermalLockout: true);

        var (nominalWorld, _) = CreateSetup(
            dayNumber: 30,
            padDepthMm: 16.5,
            dragActive: false,
            dragMult: 1.0,
            motorTempC: 31.2,
            motorWearPct: 4.0,
            motorThermalLockout: false);

        var complianceEv = TestEventFactory.Create(
            EventId: "wo-comp-1",
            Tick: 1,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Routine compliance inspection complete",
            Metadata: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.ROUTINE_COMPLIANCE),
                ["templateId"] = "pw-routine-compliance"
            });

        var (_, degEvents) = await StepWithEventAsync(engine, degradedWorld, 1, complianceEv);
        var degReport = Assert.Single(degEvents, e => e.EventType == "ROUTINE_COMPLIANCE_PASSED");
        Assert.Equal(AlarmSeverity.WARNING, degReport.Severity);
        Assert.Equal("MAINT-104", degReport.AlarmCode);
        string degReportText = MessageCatalog.Default.FormatSummary(degReport);
        Assert.Contains("3.8/18.0 mm", degReportText);
        Assert.Contains("96.4", degReportText);
        Assert.Contains("THERMAL HOLD", degReportText);
        Assert.Equal("3.8", degReport.Metadata!["yawBrakePadDepthMm"]);
        Assert.Equal("96.4", degReport.Metadata["yawMotorTempC"]);
        AssertNoInternalLeakage(degEvents);

        var (_, nomEvents) = await StepWithEventAsync(engine, nominalWorld, 1, complianceEv);
        var nomReport = Assert.Single(nomEvents, e => e.EventType == "ROUTINE_COMPLIANCE_PASSED");
        Assert.Equal(EventChannel.MESSAGE, nomReport.Channel);
        Assert.Equal("MAINT-104", nomReport.AlarmCode);
        string nomReportText = MessageCatalog.Default.FormatSummary(nomReport);
        Assert.Contains("16.5/18.0 mm (OK)", nomReportText);
        Assert.Contains("31.2", nomReportText);
        AssertNoInternalLeakage(nomEvents);

        var longevityEv = TestEventFactory.Create(
            EventId: "wo-longev-1",
            Tick: 1,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Nacelle longevity inspection complete",
            Metadata: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.LONGEVITY_INSPECTION),
                ["templateId"] = "pw-nacelle-inspection"
            });

        var (_, degLongEvents) = await StepWithEventAsync(engine, degradedWorld, 1, longevityEv);
        var degLongReport = Assert.Single(degLongEvents, e => e.EventType == "INSPECTION_REPORT_READY");
        Assert.Equal(AlarmSeverity.WARNING, degLongReport.Severity);
        Assert.Equal("CMS-305", degLongReport.AlarmCode);
        string degLongText = MessageCatalog.Default.FormatSummary(degLongReport);
        Assert.Contains("3.8/18.0 mm", degLongText);
        Assert.Contains("96.4", degLongText);
        Assert.Contains("THERMAL HOLD", degLongText);
        Assert.Equal("3.8", degLongReport.Metadata!["yawBrakePadDepthMm"]);
        Assert.Equal("96.4", degLongReport.Metadata["yawMotorTempC"]);
        AssertNoInternalLeakage(degLongEvents);

        var (_, nomLongEvents) = await StepWithEventAsync(engine, nominalWorld, 1, longevityEv);
        var nomLongReport = Assert.Single(nomLongEvents, e => e.EventType == "INSPECTION_REPORT_READY");
        Assert.Equal(EventChannel.MESSAGE, nomLongReport.Channel);
        Assert.Equal("CMS-100", nomLongReport.AlarmCode);
        string nomLongText = MessageCatalog.Default.FormatSummary(nomLongReport);
        Assert.Contains("16.5/18.0 mm (OK)", nomLongText);
        Assert.Contains("31.2", nomLongText);
        AssertNoInternalLeakage(nomLongEvents);
    }

    private static void AssertNoInternalLeakage(IReadOnlyList<EventEnvelope> events)
    {
        foreach (var ev in events)
        {
            string rendered = MessageCatalog.Default.FormatSummary(ev);
            Assert.DoesNotContain("yawMotorWearPct", rendered, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("yawBrakeDragMultiplier", rendered, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("wearPct", rendered, StringComparison.OrdinalIgnoreCase);
            if (ev.Metadata is not null)
            {
                foreach (var key in ev.Metadata.Keys)
                {
                    Assert.DoesNotContain("yawMotorWearPct", key, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("yawBrakeDragMultiplier", key, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("wearPct", key, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    [Fact]
    public async Task FleetYawBrakeService_SpawnsLinkedChildTicketsForAllTurbines()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 7.5);
        int turbineCount = world.TurbineFleet.Turbines.Count;
        Assert.True(turbineCount >= 4);

        await using var orch = new SimulationOrchestrator(
            111290UL, 1, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-pw-fleet-yaw-brake", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE-WIDE",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-fleet-yaw-brake-service",
                ["targetTier"] = "PLANT_WIDE",
                ["responderGroup"] = "PLANT_WORKFORCE",
                ["jobActionType"] = "SERV",
                ["dispatchPriority"] = "SCHEDULE",
                ["scheduledLeadDays"] = "3"
            }));

        var r1 = await orch.StepTickAsync();
        var orders = r1.WorldState.WorkEmergency.WorkOrders!;
        var master = orders.Single(o => o.IsMasterWorkOrder && o.TemplateId == "pw-fleet-yaw-brake-service");
        var children = orders.Where(o => string.Equals(o.ParentWorkOrderId, master.WorkOrderId, StringComparison.OrdinalIgnoreCase)).ToList();

        Assert.Equal("SITE-WIDE", master.TargetEntityId);
        Assert.Equal(DispatchTargetTier.PLANT_WIDE, master.TargetTier);
        Assert.Equal(turbineCount, children.Count);
        Assert.All(children, c => Assert.Equal("pw-yaw-brake-service", c.TemplateId));
    }
}
