using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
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

public sealed class PlantEmergencyShutdownTests
{
    private static SimulationOrchestrator BuildFullPlantOrchestrator(
        string mapId = MapPresetLoader.DefaultMapId,
        double dieselFuelPct = 92.0,
        bool dieselLocked = false,
        bool seedTurbineFire = true,
        int simulatedMinutesPerTick = 1)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        // Configure diverse pre-emergency state on turbines & compliance & diesel to verify full normalization + LOTO preservation!
        var turbines = world.TurbineFleet.Turbines.ToList();
        turbines[0] = turbines[0] with
        {
            BladeHeaterMode = BladeHeaterMode.MANUAL_ON,
            HvacRecirculationMode = HvacRecirculationMode.FRESH_AIR,
            HvacCoolingMode = HvacCoolingMode.AUTO,
            PitchAlgorithm = PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT,
            WakeSteeringOffsetDeg = -15.0,
            LotoLocked = false
        };
        if (turbines.Count > 1)
        {
            turbines[1] = turbines[1] with
            {
                LotoLocked = true,
                ParkedByOperator = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
            };
        }
        if (seedTurbineFire && turbines.Count > 4)
        {
            turbines[4] = turbines[4] with
            {
                NacelleFireActive = true,
                CatastrophicFailure = true,
                ParkedByOperator = true,
                BreakerClosed = false
            };
            // Keep an active unextinguished fire in Wind Turbine Field so Step 8 safety inspection
            // fails on active life-safety hazard (SAFE-301), not solely on contained CatastrophicFailure.
            turbines[3] = turbines[3] with
            {
                NacelleFireActive = true,
                ParkedByOperator = true,
                BreakerClosed = false
            };
        }

        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                IceThrowExclusionActive = true,
                AvianCurtailmentEnabled = true,
                BatCurtailmentEnabled = true
            },
            TurbineFleet = world.TurbineFleet with { Turbines = turbines },
            PlantBessGrid = world.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.AUTO_PLANT_BALANCE,
                DieselFuelReservePct = dieselFuelPct,
                DieselFailedToStartLocked = dieselLocked
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new ChaosEngine(events: [], wrenches: [], map: bundle.Map)
        ];

        return new SimulationOrchestrator(
            masterSeed: 76001UL,
            simulatedMinutesPerTick: simulatedMinutesPerTick,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task PlantEmergencyShutdownV2_EnforcesStrict8StepChronology_GlobalInterlocks_And7AreaSafetyInspection()
    {
        await using var orch = BuildFullPlantOrchestrator(seedTurbineFire: true);

        // Seed 3 active work orders: Plant Crew (in field), External Contractor, and 911 Fire response on burning TUR-005.
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-plt", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "ADMIN-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-grounds-facility-check",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD),
                ["workType"] = nameof(WorkOrderType.CIVIL_REPAIR)
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-ext", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-004",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "ec-blade-drone-inspect",
                ["resourceType"] = nameof(DispatchResourceType.EXTERNAL_CONTRACTOR),
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-911", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-005",
            CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string>
            {
                ["emergencyAgency"] = nameof(EmergencyAgencyType.FIRE),
                ["emergencyRole"] = nameof(EmergencyUnitRole.FIRE_PUMPER_TRUCK)
            }));

        // Advance until Plant Crew is dispatched in the field (EN_ROUTE_STAGING or IN_PROGRESS).
        for (int i = 0; i < 20; i++)
        {
            await orch.StepTickAsync();
            var plt = orch.CurrentState.WorkEmergency.WorkOrders!.FirstOrDefault(o => o.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
            if (plt is not null && plt.Status is WorkOrderStatus.EN_ROUTE_STAGING or WorkOrderStatus.IN_PROGRESS)
            {
                break;
            }
        }

        var preOrders = orch.CurrentState.WorkEmergency.WorkOrders!;
        string plantWoId = Assert.Single(preOrders, o => o.ResourceType == DispatchResourceType.PLANT_WORKFORCE).WorkOrderId;
        string contractorWoId = Assert.Single(preOrders, o => o.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR).WorkOrderId;
        string ems911WoId = Assert.Single(preOrders, o => o.ResourceType == DispatchResourceType.EMERGENCY_SERVICES).WorkOrderId;
        double tur0WakeBefore = orch.CurrentState.TurbineFleet.Turbines[0].WakeSteeringOffsetDeg;

        // 1. Initiate Plant Emergency Shutdown V2!
        orch.EnqueueCommand(new CommandEnvelope(
            "plant-emerg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));

        var step1Tick = await orch.StepTickAsync();
        var allEmitted = new List<EventEnvelope>(step1Tick.EmittedEvents);

        // Immediately on Step 1: EMERGENCY EMERG-400 fires.
        Assert.Contains(step1Tick.EmittedEvents, e =>
            e.AlarmCode == "EMERG-400"
            && e.Severity == AlarmSeverity.EMERGENCY
            && WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(e) == "GENERAL ALARM: ALL CREWS EVACUATE TO SAFETY ZONES. IMMEDIATE PLANT ISOLATION AND SHUTDOWN.");

        // Next tick (Steps 2 & 3 execute first in WorkFleetEmergencyEngine):
        // Dispatched Plant Crew immediately shows RETURNING to maintenance bay,
        // External Contractor immediately enters EMERGENCY_HOLD (CONTRACTOR_SHELTER_IN_PLACE), and 911 continues untouched!
        var step2Tick = await orch.StepTickAsync();
        allEmitted.AddRange(step2Tick.EmittedEvents);

        var plantAfterEvac = step2Tick.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == plantWoId);
        Assert.Equal(WorkOrderStatus.RETURNING, plantAfterEvac.Status);
        Assert.True(plantAfterEvac.StatusReasonCode is WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION or WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE);

        var contractorAfterEvac = step2Tick.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == contractorWoId);
        Assert.Equal(WorkOrderStatus.EMERGENCY_HOLD, contractorAfterEvac.Status);
        Assert.Equal(WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE, contractorAfterEvac.StatusReasonCode);

        var ems911AfterEvac = step2Tick.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == ems911WoId);
        Assert.NotEqual(WorkOrderStatus.CANCELLED, ems911AfterEvac.Status);
        Assert.NotEqual(WorkOrderStatus.EMERGENCY_HOLD, ems911AfterEvac.Status);

        // Step through the ordered isolation sequence (Steps 4 -> 5 -> 6 -> 7 -> 8).
        for (int i = 0; i < 16; i++)
        {
            var r = await orch.StepTickAsync();
            allEmitted.AddRange(r.EmittedEvents);
        }

        var step1Ev = allEmitted.First(e => e.AlarmCode == "EMERG-400");
        var step4Ev = allEmitted.First(e => e.AlarmCode == "EMERG-102" && e.Severity == AlarmSeverity.INFO);
        var step5Ev = allEmitted.First(e => e.AlarmCode == "EMERG-101" && e.Severity == AlarmSeverity.WARNING);
        var step6Ev = allEmitted.First(e => e.AlarmCode == "EMERG-103" && e.Severity == AlarmSeverity.WARNING);
        var step7Ev = allEmitted.First(e => e.AlarmCode == "EMERG-104" && e.Severity == AlarmSeverity.INFO);
        var step8Ev = allEmitted.First(e => e.AlarmCode == "EMERG-105" && e.Severity == AlarmSeverity.INFO);

        // Strict chronological ordering across all steps!
        Assert.True(step1Ev.Tick < step4Ev.Tick, "Step 4 (BESS IDLE) must occur strictly after Step 1.");
        Assert.True(step4Ev.Tick < step5Ev.Tick, "Step 5 (Turbines Park) must wait for Step 4 (BESS IDLE).");
        Assert.True(step5Ev.Tick < step6Ev.Tick, "Step 6 (Isolate Switchyard) must wait for all turbines to finish spinning down.");
        Assert.True(step6Ev.Tick < step7Ev.Tick, "Step 7 (Normalize Controls) must wait for all breakers to open.");
        Assert.True(step7Ev.Tick < step8Ev.Tick, "Step 8 (Safety Inspection Required) must follow Step 7.");

        Assert.Equal("BESS set to idle due to GENERAL ALARM.", WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(step4Ev));
        Assert.Equal("All turbines set to Spin-Down / Park due to GENERAL ALARM.", WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(step5Ev));
        Assert.Equal("Isolate all electrical stations due to GENERAL ALARM.", WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(step6Ev));
        Assert.Equal("Normalizing all turbine controls.", WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(step7Ev));
        Assert.Equal("Plant-wide safety inspection required.", WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(step8Ev));

        var stateAfterIso = orch.CurrentState;
        Assert.True(stateAfterIso.PlantBessGrid.PlantEmergencyActive);
        Assert.Equal(PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION, stateAfterIso.PlantBessGrid.PlantEmergencyPhase);
        Assert.False(stateAfterIso.PlantBessGrid.PlantSafetyInspectionPassed);
        Assert.Equal(BessPcsMode.IDLE, stateAfterIso.PlantBessGrid.BessPcsMode);
        Assert.All(
            stateAfterIso.PlantBessGrid.ElectricalAssets!.Where(static a => a.AssetId is not ("GEN-001" or "UPS-001" or "ATS-001")),
            a => Assert.False(a.BreakerClosed));
        Assert.True(
            Assert.Single(stateAfterIso.PlantBessGrid.ElectricalAssets!, static a => a.AssetId == "GEN-001").BreakerClosed,
            "GEN-001 tie breaker must remain closed during Plant Emergency Step 6 so ATS can energize station emergency aux power.");
        Assert.True(
            Assert.Single(stateAfterIso.PlantBessGrid.ElectricalAssets!, static a => a.AssetId == "UPS-001").BreakerClosed,
            "UPS-001 breaker must remain closed during Plant Emergency Step 6 to preserve blackout ride-through.");
        Assert.True(
            Assert.Single(stateAfterIso.PlantBessGrid.ElectricalAssets!, static a => a.AssetId == "ATS-001").BreakerClosed,
            "ATS-001 breaker must remain closed during Plant Emergency Step 6 to keep station auxiliary bus fed.");

        // Verify natural UPS -> ATS backup diesel startup (NEVER explicitly forced on Step 1; naturally transfers after Step 6 opens SUB-001).
        Assert.True(stateAfterIso.PlantBessGrid.AuxBusSource is AuxBusSource.UPS_BATTERY or AuxBusSource.BACKUP_DIESEL_GENERATOR);
        if (stateAfterIso.PlantBessGrid.AuxBusSource == AuxBusSource.UPS_BATTERY)
        {
            for (int i = 0; i < 20 && orch.CurrentState.PlantBessGrid.AuxBusSource == AuxBusSource.UPS_BATTERY; i++)
            {
                var r = await orch.StepTickAsync();
                allEmitted.AddRange(r.EmittedEvents);
            }
        }
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Contains(allEmitted, e => e.AlarmCode == "GRID-205");

        // Verify controlled Spin-Down / Park, fleet normalization, zero yaw change, and LOTO preservation!
        var t0 = orch.CurrentState.TurbineFleet.Turbines[0];
        var t1 = orch.CurrentState.TurbineFleet.Turbines[1];
        Assert.False(t0.EmergencyStopLockout);
        Assert.False(t0.NacelleFireActive);
        Assert.False(t0.LotoLocked);
        Assert.True(t0.ParkedByOperator);
        Assert.Equal(BladeHeaterMode.OFF, t0.BladeHeaterMode);
        Assert.Equal(HvacCoolingMode.ECO_OFF, t0.HvacCoolingMode);
        Assert.Equal(PitchFeatherAlgorithm.BALANCED_NOMINAL, t0.PitchAlgorithm);
        Assert.Equal(tur0WakeBefore, t0.WakeSteeringOffsetDeg);
        Assert.True(t1.LotoLocked);
        Assert.Equal(TurbineOperationalState.LOTO_MAINTENANCE, t1.OperationalState);
        Assert.False(orch.CurrentState.WeatherSite.IceThrowExclusionActive);
        Assert.False(orch.CurrentState.WeatherSite.AvianCurtailmentEnabled);
        Assert.False(orch.CurrentState.WeatherSite.BatCurtailmentEnabled);

        // Verify evacuated Plant Crew finished returning and finalized as ABORTED_FAILED!
        Assert.Equal(WorkOrderStatus.ABORTED_FAILED, orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == plantWoId).Status);

        // 2. Global Emergency Interlock ("Global LOTO"): turbine start, breaker close, and BESS energize fail with INFO alert!
        orch.EnqueueCommand(new CommandEnvelope(
            "blk-tur-start", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "blk-brk-close", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "blk-bess-mode", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));
        orch.EnqueueCommand(new CommandEnvelope(
            "blk-early-reset", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESET_PLANT_EMERGENCY, new Dictionary<string, string>()));

        var interlockTick = await orch.StepTickAsync();
        Assert.Contains(interlockTick.EmittedEvents, e => e.AlarmCode == "EMERG-202" && e.Severity == AlarmSeverity.INFO);
        Assert.Contains(interlockTick.EmittedEvents, e => e.AlarmCode == "EMERG-203" && e.Severity == AlarmSeverity.INFO && e.TargetEntityId == "SUB-001");
        Assert.Contains(interlockTick.EmittedEvents, e => e.AlarmCode == "EMERG-203" && e.Severity == AlarmSeverity.INFO && e.TargetEntityId == "BES-001");
        Assert.Contains(interlockTick.EmittedEvents, e => e.AlarmCode == "EMERG-204" && e.Severity == AlarmSeverity.WARNING);
        Assert.True(orch.CurrentState.PlantBessGrid.PlantEmergencyActive);

        // 3. Dispatch 7-Area Safety Inspection while catastrophic TUR-005 remains active -> fails at Wind Turbine Field (SAFE-301)!
        orch.EnqueueCommand(new CommandEnvelope(
            "safe-insp-fail", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "PLANT",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-plant-emergency-safety-inspection",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD),
                ["workType"] = nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION)
            }));

        bool sawInspFail = false;
        for (int i = 0; i < 120; i++)
        {
            var r = await orch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode == "SAFE-301" && e.Severity == AlarmSeverity.WARNING))
            {
                sawInspFail = true;
                break;
            }
        }
        Assert.True(sawInspFail, "Safety inspection must fail with SAFE-301 when catastrophic failure/fire remains in Wind Turbine Field.");
        Assert.Equal(PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION, orch.CurrentState.PlantBessGrid.PlantEmergencyPhase);
        Assert.False(orch.CurrentState.PlantBessGrid.PlantSafetyInspectionPassed);
    }

    [Fact]
    public async Task PlantEmergencyShutdownV2_Clean7AreaInspection_UnlocksReset_AndResumesContractors()
    {
        await using var orch = BuildFullPlantOrchestrator(seedTurbineFire: false);

        // Seed an External Contractor order so we verify shelter-in-place -> resume after clean inspection + reset!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-ext-clean", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-004",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "ec-blade-drone-inspect",
                ["resourceType"] = nameof(DispatchResourceType.EXTERNAL_CONTRACTOR),
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        await orch.StepTickAsync();
        string contractorWoId = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!, o => o.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR).WorkOrderId;

        // Trigger Plant Emergency Shutdown and advance to Step 8.
        orch.EnqueueCommand(new CommandEnvelope(
            "plant-emerg-clean", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));
        for (int i = 0; i < 16; i++)
        {
            await orch.StepTickAsync();
        }
        Assert.Equal(PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION, orch.CurrentState.PlantBessGrid.PlantEmergencyPhase);

        // Dispatch Plant-Wide Safety Inspection (normal priority works cleanly too!).
        orch.EnqueueCommand(new CommandEnvelope(
            "safe-insp-pass", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "PLANT",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-plant-emergency-safety-inspection",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD),
                ["workType"] = nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION)
            }));

        var visitedZones = new List<string>();
        var pacsEntryEvents = new List<EventEnvelope>();
        var zoneClearEvents = new List<EventEnvelope>();
        bool sawPassed = false;
        WorkOrderStatus? statusOnUnlock = null;
        int returnTicksOnUnlock = 0;
        for (int i = 0; i < 180; i++)
        {
            var r = await orch.StepTickAsync();
            foreach (var ev in r.EmittedEvents)
            {
                if (ev.EventType == "AUTHORIZED_CREW_PACS_ENTRY" && ev.Channel == EventChannel.NOTICE)
                {
                    pacsEntryEvents.Add(ev);
                }
                if (ev.EventType == "PLANT_SAFETY_INSPECTION_ZONE_CLEAR" && ev.Metadata is not null && ev.Metadata.TryGetValue("zoneLabel", out var lbl))
                {
                    visitedZones.Add(lbl);
                    zoneClearEvents.Add(ev);
                }
                if (ev.AlarmCode == "SAFE-100")
                {
                    sawPassed = true;
                }
            }
            if (sawPassed && orch.CurrentState.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_READY_FOR_RESET)
            {
                var inspWo = orch.CurrentState.WorkEmergency.WorkOrders!
                    .Single(o => o.TemplateId == "pw-plant-emergency-safety-inspection");
                statusOnUnlock = inspWo.Status;
                returnTicksOnUnlock = inspWo.RemainingReturnTicks;
                break;
            }
        }

        Assert.True(sawPassed, "Clean 7-area Plant-Wide Safety Inspection must emit SAFE-100.");
        Assert.Equal(
            [
                "Main Access Gate",
                "Administrative Building",
                "Central Switchyard",
                "BESS Yard",
                "Collector Feeders",
                "Wind Turbine Field",
                "Auxiliary Access Gate"
            ],
            visitedZones);

        // BL-106: Exact per-location PACS mapping (5 gated zones emit SEC-101; zero generic PLANT/SITE-WIDE; zero PACS on open field zones).
        Assert.Equal(["GAT-001", "ADM-001", "SUB-001", "BES-001", "GAT-002"], pacsEntryEvents.Select(e => e.TargetEntityId ?? string.Empty).ToArray());
        Assert.DoesNotContain(pacsEntryEvents, e => e.TargetEntityId is "PLANT" or "SITE-WIDE" or "FEEDERS" or "TURBINE-FIELD");
        Assert.Contains("entry code", MessageCatalog.Default.FormatSummary(pacsEntryEvents.Single(e => e.TargetEntityId == "ADM-001")), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("badge", MessageCatalog.Default.FormatSummary(pacsEntryEvents.Single(e => e.TargetEntityId == "GAT-001")), StringComparison.OrdinalIgnoreCase);

        // BL-106: Balanced 12 zone INFO entries (5 gated arrival SEC-101 + 7 zone clear SAFE-101..107), all non-silenciable.
        Assert.Equal(12, pacsEntryEvents.Count + zoneClearEvents.Count);
        Assert.Contains("drive-through patrol", MessageCatalog.Default.FormatSummary(zoneClearEvents.Single(e => e.TargetEntityId == "FEEDERS")), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exited", MessageCatalog.Default.FormatSummary(zoneClearEvents.Single(e => e.TargetEntityId == "SUB-001")), StringComparison.OrdinalIgnoreCase);
        Assert.All(pacsEntryEvents.Concat(zoneClearEvents), ev =>
            Assert.False(SensorOemAlertCatalog.CanSilence(ev.TargetEntityId ?? "PLANT", ev.AlarmCode ?? string.Empty)));

        // BL-106: SYS ARM unlocks immediately when Zone 7 clears while crew is physically RETURNING to BAY-001!
        Assert.Equal(PlantEmergencyPhase.STEP_8_READY_FOR_RESET, orch.CurrentState.PlantBessGrid.PlantEmergencyPhase);
        Assert.True(orch.CurrentState.PlantBessGrid.PlantSafetyInspectionPassed);
        Assert.Equal(WorkOrderStatus.RETURNING, statusOnUnlock);
        Assert.True(returnTicksOnUnlock > 0, "Crew must physically transit back to BAY-001 after unlocking SYS ARM.");

        // Execute RESET_PLANT_EMERGENCY (SYS ARM) -> enters 6-tick STEP_9_SYS_ARMING before clearing emergency mode and resuming contractor work order!
        orch.EnqueueCommand(new CommandEnvelope(
            "valid-reset", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESET_PLANT_EMERGENCY, new Dictionary<string, string>()));
        var r1 = await orch.StepTickAsync();
        Assert.Equal(PlantEmergencyPhase.STEP_9_SYS_ARMING, orch.CurrentState.PlantBessGrid.PlantEmergencyPhase);
        Assert.True(orch.CurrentState.PlantBessGrid.PlantEmergencyActive);

        var resetEvs = r1.EmittedEvents.ToList();
        for (int i = 0; i < 20; i++)
        {
            var rNext = await orch.StepTickAsync();
            resetEvs.AddRange(rNext.EmittedEvents);
        }

        Assert.Contains(resetEvs, e => e.AlarmCode == "EMERG-100");
        Assert.Contains(resetEvs, e => e.AlarmCode == "EMERG-106");
        Assert.False(orch.CurrentState.PlantBessGrid.PlantEmergencyActive);
        Assert.Equal(PlantEmergencyPhase.NONE, orch.CurrentState.PlantBessGrid.PlantEmergencyPhase);
        Assert.Equal(PlantPosture.NORMAL_AUTO_DISPATCH, orch.CurrentState.PlantBessGrid.PlantPosture);
        Assert.NotEqual(WorkOrderStatus.EMERGENCY_HOLD, orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == contractorWoId).Status);

        // Inspection work order finishes bay return and releases crew to COMPLETED cleanly!
        var completedInsp = orch.CurrentState.WorkEmergency.WorkOrders!
            .Single(o => o.TemplateId == "pw-plant-emergency-safety-inspection");
        Assert.Equal(WorkOrderStatus.COMPLETED, completedInsp.Status);
        Assert.Equal(0, completedInsp.RemainingReturnTicks);
    }

    [Fact]
    public async Task PlantEmergencyShutdownV2_WhenDieselUnfueled_NaturalAtsCausesStationAuxBlackout()
    {
        await using var orch = BuildFullPlantOrchestrator(dieselFuelPct: 0.0, dieselLocked: false, seedTurbineFire: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "plant-emerg-blk", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));

        // On Step 1, diesel is NOT started directly; aux stays on grid until Step 6 opens SUB-001 -> UPS -> ATS blackout.
        var step1 = await orch.StepTickAsync();
        Assert.True(step1.WorldState.PlantBessGrid.PlantEmergencyActive);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, step1.WorldState.PlantBessGrid.AuxBusSource);

        bool sawUps = false;
        var events = new List<EventEnvelope>();
        for (int i = 0; i < 40; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
            if (r.WorldState.PlantBessGrid.AuxBusSource == AuxBusSource.UPS_BATTERY) sawUps = true;
        }

        Assert.True(sawUps, "Opening SUB-001 on Step 6 must naturally transition aux bus to 125 V UPS before ATS attempts diesel start.");
        Assert.Contains(events, e => e.AlarmCode == "AUX-401");
        Assert.Equal(AuxBusSource.UPS_BATTERY, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.True(orch.CurrentState.PlantBessGrid.UpsChargePct > 80.0, $"Expected healthy UPS to continue riding through unfueled diesel failure, got {orch.CurrentState.PlantBessGrid.UpsChargePct:F2}%.");

        // Continuing through natural UPS depletion (18%/hr) transitions to DE_ENERGIZED at <= 0.1%
        for (int i = 0; i < 360 && orch.CurrentState.PlantBessGrid.AuxBusSource != AuxBusSource.DE_ENERGIZED; i++)
        {
            await orch.StepTickAsync();
        }
        Assert.Equal(AuxBusSource.DE_ENERGIZED, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.True(orch.CurrentState.PlantBessGrid.UpsChargePct <= 0.1, $"Expected UPS depleted (<= 0.1%), got {orch.CurrentState.PlantBessGrid.UpsChargePct:F2}%.");
    }

    [Fact]
    public async Task PlantEmergencySafetyInspection_OffshoreMapUsesOffshore7AreaRoute()
    {
        await using var orch = BuildFullPlantOrchestrator(mapId: "virginia-atlantic-offshore", seedTurbineFire: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "plant-emerg-offshore", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));
        for (int i = 0; i < 16; i++)
        {
            await orch.StepTickAsync();
        }
        Assert.Equal(PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION, orch.CurrentState.PlantBessGrid.PlantEmergencyPhase);

        orch.EnqueueCommand(new CommandEnvelope(
            "safe-insp-offshore", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "PLANT",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-plant-emergency-safety-inspection",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD),
                ["workType"] = nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION)
            }));

        var visitedZones = new List<string>();
        var offshorePacsEntries = new List<EventEnvelope>();
        var offshoreZoneClears = new List<EventEnvelope>();
        for (int i = 0; i < 220; i++)
        {
            var r = await orch.StepTickAsync();
            foreach (var ev in r.EmittedEvents)
            {
                if (ev.EventType == "AUTHORIZED_CREW_PACS_ENTRY" && ev.Channel == EventChannel.NOTICE)
                {
                    offshorePacsEntries.Add(ev);
                }
                if (ev.EventType == "PLANT_SAFETY_INSPECTION_ZONE_CLEAR" && ev.Metadata is not null && ev.Metadata.TryGetValue("zoneLabel", out var lbl))
                {
                    visitedZones.Add(lbl);
                    offshoreZoneClears.Add(ev);
                }
            }
            if (orch.CurrentState.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_READY_FOR_RESET)
            {
                break;
            }
        }

        Assert.Equal(
            [
                "Main Marine Pier & Access",
                "Onshore Admin & Marine Control",
                "Onshore BESS & Cable Landing",
                "Auxiliary Helideck & Staging",
                "Offshore Substation Platform",
                "Subsea Collector Feeders",
                "Offshore Wind Turbine Field"
            ],
            visitedZones);
        Assert.Equal(["GAT-001", "ADM-001", "BES-001", "GAT-002", "SUB-001"], offshorePacsEntries.Select(e => e.TargetEntityId ?? string.Empty).ToArray());
        Assert.Equal(12, offshorePacsEntries.Count + offshoreZoneClears.Count);
        Assert.Contains("entry code", MessageCatalog.Default.FormatSummary(offshorePacsEntries.Single(e => e.TargetEntityId == "ADM-001")), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("vessel patrol sweep", MessageCatalog.Default.FormatSummary(offshoreZoneClears.Single(e => e.TargetEntityId == "TURBINE-FIELD")), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(PlantEmergencyPhase.STEP_8_READY_FOR_RESET, orch.CurrentState.PlantBessGrid.PlantEmergencyPhase);

        // Offshore crew enters RETURNING to BAY-001 upon Zone 7 clear while SYS ARM is already unlocked, then completes bay return cleanly.
        var offshoreWo = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.TemplateId == "pw-plant-emergency-safety-inspection");
        Assert.Equal(WorkOrderStatus.RETURNING, offshoreWo.Status);
        Assert.True(offshoreWo.RemainingReturnTicks > 0);
        for (int i = 0; i < 30; i++)
        {
            await orch.StepTickAsync();
            offshoreWo = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.TemplateId == "pw-plant-emergency-safety-inspection");
            if (offshoreWo.Status == WorkOrderStatus.COMPLETED) break;
        }
        Assert.Equal(WorkOrderStatus.COMPLETED, offshoreWo.Status);
    }

    [Fact]
    public async Task PlantEmergencyShutdown_SessionHostRaisesEmerg400ImmediatelyOnSubmit_WithoutDuplicatingOnNextTick()
    {
        var orch = BuildFullPlantOrchestrator(seedTurbineFire: false);
        await using var session = new SimulationSessionHost("West Texas", orch, MapPresetLoader.DefaultMapId);
        session.SetSpeedMultiplier(10);

        Assert.Empty(session.CurrentSnapshot.ActiveAlarms);

        // Submitting PLANT_EMERGENCY_STOP must immediately raise EMERG-400 in ActiveAlarms (t = 0 ms, before any tick executes)
        // and immediately return speed to 1X.
        var res = session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-emerg-instant",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.PLANT_EMERGENCY_STOP,
            Payload: new Dictionary<string, string>()));
        Assert.True(res.IsValid);
        Assert.Equal(1, session.SpeedMultiplier);

        var immediateAlarm = Assert.Single(session.CurrentSnapshot.ActiveAlarms, a => a.AlarmCode == "EMERG-400");
        Assert.Equal(AlarmSeverity.EMERGENCY, immediateAlarm.Severity);
        Assert.Equal("GENERAL ALARM: ALL CREWS EVACUATE TO SAFETY ZONES. IMMEDIATE PLANT ISOLATION AND SHUTDOWN.", WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(immediateAlarm));
        Assert.Equal(1, session.CurrentSnapshot.PlantKpis.CriticalAlarmCount);

        // Stepping tick 1 processes the engine command without inserting a duplicate EMERG-400 alarm.
        var tick1 = await session.StepOnceAsync();
        Assert.True(tick1.PlantBessGrid.PlantEmergencyActive);
        Assert.Single(tick1.ActiveAlarms, a => a.AlarmCode == "EMERG-400");
    }

    [Fact]
    public async Task PlantEmergencyStep8_AllowsBessReconnect_BlackStartAndDieselCharge_WhileBlockingSubstationFeedersAutoAndDischarge()
    {
        await using var orch = BuildFullPlantOrchestrator(seedTurbineFire: false, simulatedMinutesPerTick: 10);

        // Trigger Plant Emergency Shutdown and advance to Step 8 (all breakers open, aux transferred to backup diesel).
        orch.EnqueueCommand(new CommandEnvelope(
            "plant-emerg-bess-bs", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));
        for (int i = 0; i < 20; i++)
        {
            await orch.StepTickAsync();
            if (orch.CurrentState.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                && orch.CurrentState.PlantBessGrid.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR)
            {
                break;
            }
        }

        Assert.Equal(PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION, orch.CurrentState.PlantBessGrid.PlantEmergencyPhase);
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.False(orch.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "BES-001").BreakerClosed);

        // 1. Reconnecting BES-001 and BES-AUX is allowed in Step 8, while SUB-001 and FDR-001 remain strictly blocked (EMERG-203).
        orch.EnqueueCommand(new CommandEnvelope("close-bes", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("close-bes-aux", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("close-sub", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("close-fdr1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        var rClose = await orch.StepTickAsync();

        Assert.True(orch.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "BES-001").BreakerClosed);
        Assert.False(orch.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "SUB-001").BreakerClosed);
        Assert.False(orch.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "FDR-001").BreakerClosed);
        Assert.Contains(rClose.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "ELECTRICAL_ASSET_RESTORED" && e.TargetEntityId == "BES-001");
        Assert.Contains(rClose.EmittedEvents, e => e.AlarmCode == "EMERG-203" && e.TargetEntityId == "SUB-001");
        Assert.Contains(rClose.EmittedEvents, e => e.AlarmCode == "EMERG-203" && e.TargetEntityId == "FDR-001");

        // 2. With BES-001 closed on backup diesel, Charge is allowed (charging from diesel surplus) while Auto & Discharge stay blocked.
        double socBefore = orch.CurrentState.PlantBessGrid.BessSocPct;
        orch.EnqueueCommand(new CommandEnvelope("bess-chg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) }));
        await orch.StepTickAsync();
        Assert.Equal(BessPcsMode.CHARGE_ARBITRAGE, orch.CurrentState.PlantBessGrid.BessPcsMode);
        Assert.True(orch.CurrentState.PlantBessGrid.BessSocPct > socBefore, "Expected BESS to charge from backup diesel surplus during Plant Emergency.");

        orch.EnqueueCommand(new CommandEnvelope("bess-dis", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.DISCHARGE_FIRM) }));
        orch.EnqueueCommand(new CommandEnvelope("bess-auto", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));
        var rBlockedModes = await orch.StepTickAsync();
        Assert.Equal(2, rBlockedModes.EmittedEvents.Count(e => e.AlarmCode == "EMERG-203" && e.TargetEntityId == "BES-001"));
        Assert.Equal(BessPcsMode.CHARGE_ARBITRAGE, orch.CurrentState.PlantBessGrid.BessPcsMode);

        // 3. Switching to BESS Islanded Black-Start (Blk-Start) works cleanly and transfers Aux Bus off diesel!
        orch.EnqueueCommand(new CommandEnvelope("bess-blk", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.ISLANDED_BLACK_START) }));
        await orch.StepTickAsync();
        Assert.Equal(BessPcsMode.ISLANDED_BLACK_START, orch.CurrentState.PlantBessGrid.BessPcsMode);
        Assert.Equal(AuxBusSource.BESS_ISLANDED_PCS, orch.CurrentState.PlantBessGrid.AuxBusSource);
    }

    [Fact]
    public async Task PlantEmergencyShutdown_Steps1To5KeepGridEnergized_AndStep6UsesInstantUpsWithOptionAAtsTiming()
    {
        await using var orch = BuildFullPlantOrchestrator(seedTurbineFire: false, simulatedMinutesPerTick: 1);
        orch.EnqueueCommand(new CommandEnvelope(
            "plant-emerg-bl139", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));

        var step6Tick = -1L;
        var allEvents = new List<EventEnvelope>();

        for (int i = 0; i < 30; i++)
        {
            var report = await orch.StepTickAsync();
            allEvents.AddRange(report.EmittedEvents);
            var plant = report.WorldState.PlantBessGrid;
            var snap = WindPark.Adapters.SnapshotProjector.ScadaSnapshotProjector.Project(
                report.WorldState, report.EmittedEvents, report.SupervisionRecords);
            var consumer = WindPark.Adapters.SnapshotProjector.ConsumerGridPowerEvaluator.Evaluate(snap);
            var poiMwSensor = WindPark.Adapters.SnapshotProjector.ScadaSensorStatusBuilder
                .BuildAllSensors(snap)
                .Single(s => s.SensorId == "SUB-001-POI-MW");

            if (plant.PlantEmergencyPhase is PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION
                or PlantEmergencyPhase.STEP_4_BESS_IDLE
                or PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN)
            {
                Assert.True(plant.ElectricalAssets!.Single(a => a.AssetId == "SUB-001").BreakerClosed);
                Assert.All(plant.ElectricalAssets!.Where(a => a.AssetId.StartsWith("FDR-", StringComparison.Ordinal)), a => Assert.True(a.BreakerClosed));
                Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, plant.AuxBusSource);
                Assert.Equal(0.01, plant.SafeSubstationTelemetry.PoiSyncDeltaHz);
                Assert.Equal("ONLINE", poiMwSensor.StatusLabel);
                Assert.NotEqual(WindPark.Adapters.SnapshotProjector.ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE, consumer.VisualState);
            }
            else if (step6Tick < 0 && plant.PlantEmergencyPhase == PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD)
            {
                step6Tick = report.Tick;
                Assert.False(plant.ElectricalAssets!.Single(a => a.AssetId == "SUB-001").BreakerClosed);
                Assert.False(plant.ElectricalAssets!.Single(a => a.AssetId == "BES-001").BreakerClosed);
                Assert.All(plant.ElectricalAssets!.Where(a => a.AssetId.StartsWith("FDR-", StringComparison.Ordinal)), a => Assert.False(a.BreakerClosed));
                Assert.True(plant.ElectricalAssets!.Single(a => a.AssetId == "GEN-001").BreakerClosed);
                Assert.Equal(AuxBusSource.UPS_BATTERY, plant.AuxBusSource);
                Assert.Equal(DispatchPricingPolicy.DieselAtsStartDelayMinutes, plant.DieselAtsStartDelayTicksRemaining);
                Assert.Equal(0, plant.DieselSpoolUpTicksRemaining);
                Assert.Equal(0.38, plant.SafeSubstationTelemetry.PoiSyncDeltaHz);
                Assert.Equal("TRIPPED", poiMwSensor.StatusLabel);
                Assert.Equal(WindPark.Adapters.SnapshotProjector.ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE, consumer.VisualState);
            }
            else if (step6Tick >= 0)
            {
                long sinceStep6 = report.Tick - step6Tick;
                if (sinceStep6 == 1)
                {
                    Assert.Equal(AuxBusSource.UPS_BATTERY, plant.AuxBusSource);
                    Assert.Equal(3, plant.DieselSpoolUpTicksRemaining);
                    Assert.True(plant.DieselAtsAutoStarted);
                    Assert.Contains(report.EmittedEvents, e => e.AlarmCode == "GRID-205");
                }
                else if (sinceStep6 is 2 or 3)
                {
                    Assert.Equal(AuxBusSource.UPS_BATTERY, plant.AuxBusSource);
                    Assert.Equal((int)(4 - sinceStep6), plant.DieselSpoolUpTicksRemaining);
                }
                else if (sinceStep6 == 4)
                {
                    Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, plant.AuxBusSource);
                    Assert.Equal(0, plant.DieselSpoolUpTicksRemaining);
                    Assert.Equal(0, plant.DieselAtsStartDelayTicksRemaining);
                    break;
                }
            }
        }

        Assert.True(step6Tick > 0, "Expected Step 6 switchyard isolation to occur.");
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Contains(allEvents, e => e.AlarmCode == "GRID-205");
    }

    [Theory]
    [InlineData(100.0, false)]
    [InlineData(100.0, true)]
    [InlineData(85.0, false)]
    public async Task AtsStartTiming_IsConsistentWithUpgradedOrPreDischargedUps_AndGridRestoreCancelsAutoSpoolUp(
        double initialUpsPct,
        bool hasStationUpsUpgrade)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 6.0);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                UpsChargePct = initialUpsPct,
                DieselFuelReservePct = 95.0,
                InstalledPlantUpgrades = hasStationUpsUpgrade ? ["INF_STATION_UPS_UPGRADE"] : Array.Empty<string>()
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        await using var orch = new SimulationOrchestrator(76139UL, 1, world, engines, enforceWallClockWatchdog: false);

        // Trigger utility blackout -> instant UPS ride-through on Tick 1 even when pre-discharged below 96.5%.
        orch.EnqueueCommand(new CommandEnvelope(
            "blk-start", 0, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
        var t1 = await orch.StepTickAsync();
        Assert.Equal(AuxBusSource.UPS_BATTERY, t1.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(1, t1.WorldState.PlantBessGrid.DieselAtsStartDelayTicksRemaining);
        Assert.Equal(0, t1.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);

        // Tick 2: 1-min confirm window completes -> ATS cranks diesel (3-tick spool-up) while UPS continues bridging.
        var t2 = await orch.StepTickAsync();
        Assert.Equal(AuxBusSource.UPS_BATTERY, t2.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(3, t2.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.True(t2.WorldState.PlantBessGrid.DieselAtsAutoStarted);
        Assert.Contains(t2.EmittedEvents, e => e.AlarmCode == "GRID-205");

        // Tick 3: manual diesel transfer command while ATS is already spooling must NOT double-crank or reset spool-up timer.
        orch.EnqueueCommand(new CommandEnvelope(
            "manual-dsl-during-ats", t2.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.SET_AUX_BLACK_START_SOURCE, new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
        var t3 = await orch.StepTickAsync();
        Assert.Equal(2, t3.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.DoesNotContain(t3.EmittedEvents, e => e.EventType == "DIESEL_GEN_STARTING");

        // Restore grid mid-spool-up on a fresh ATS-auto-started run to confirm clean auto-cancel.
        await using var cancelOrch = new SimulationOrchestrator(76140UL, 1, world, engines, enforceWallClockWatchdog: false);
        cancelOrch.EnqueueCommand(new CommandEnvelope(
            "blk-cancel", 0, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
        await cancelOrch.StepTickAsync();
        var atsCrank = await cancelOrch.StepTickAsync();
        Assert.Equal(3, atsCrank.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.True(atsCrank.WorldState.PlantBessGrid.DieselAtsAutoStarted);

        cancelOrch.EnqueueCommand(new CommandEnvelope(
            "grid-restore-mid-crank", atsCrank.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "RESTORE_GRID" }));
        var restored = await cancelOrch.StepTickAsync();
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, restored.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(0, restored.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.Equal(0, restored.WorldState.PlantBessGrid.DieselAtsStartDelayTicksRemaining);
        Assert.False(restored.WorldState.PlantBessGrid.DieselAtsAutoStarted);
    }
}
