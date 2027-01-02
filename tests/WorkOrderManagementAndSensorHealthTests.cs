using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class WorkOrderManagementAndSensorHealthTests
{
    [Fact]
    public void SlidingScheduledLeadDiscount_ScalesFrom2To7Days_CapsAt10PctExtra_AndClampsTo7DaysMax()
    {
        var catalog = DispatchCatalog.LoadDefault();
        var template = DispatchCatalog.FindTemplate("pw-gearbox-oil-service", catalog)!;
        double baseCost = template.BaseCostUsd; // 1625 (-75% from 6500)

        Assert.Equal(2, DispatchPricingPolicy.MinScheduledLeadDays);
        Assert.Equal(7, DispatchPricingPolicy.MaxScheduledLeadDays);
        Assert.Equal(0.0, DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(1));
        Assert.Equal(0.0, DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(2));
        Assert.Equal(0.02, DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(3));
        Assert.Equal(0.04, DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(4));
        Assert.Equal(0.06, DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(5));
        Assert.Equal(0.08, DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(6));
        Assert.Equal(0.10, DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(7));
        Assert.Equal(0.10, DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(10)); // Clamped at 7d max

        Assert.Equal(Math.Round(baseCost * 0.80, 2), DispatchPricingPolicy.ComputeEstimatedCostUsd(template, DispatchPriority.SCHEDULE, 2));
        Assert.Equal(Math.Round(baseCost * 0.80 * 0.96, 2), DispatchPricingPolicy.ComputeEstimatedCostUsd(template, DispatchPriority.SCHEDULE, 4));
        Assert.Equal(Math.Round(baseCost * 0.80 * 0.90, 2), DispatchPricingPolicy.ComputeEstimatedCostUsd(template, DispatchPriority.SCHEDULE, 7));
        Assert.Equal(Math.Round(baseCost * 0.80 * 0.90, 2), DispatchPricingPolicy.ComputeEstimatedCostUsd(template, DispatchPriority.SCHEDULE, 10));
    }

    [Fact]
    public async Task WorkOrderManagement_PriorityChange_FreeScheduledCancel_10PctStagingFee_AndLockedOnceInProgress()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var parkedLoto = baseWorld.TurbineFleet.Turbines[0] with
        {
            ParkedByOperator = true,
            LotoLocked = true,
            BreakerClosed = false,
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
        };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [parkedLoto] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42071UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Schedule 7-day order -> gets 0.72x total cost, then cancel free while SCHEDULED!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-sched-free", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE),
                ["scheduledLeadDays"] = "7"
            }));
        var rCreate1 = await orch.StepTickAsync();
        var wo1 = Assert.Single(rCreate1.WorldState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.SCHEDULED, wo1.Status);
        Assert.Equal(1170.0, wo1.EstimatedCostUsd); // 1625 * 0.80 * 0.90

        double cashBeforeFreeCancel = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        orch.EnqueueCommand(new CommandEnvelope(
            "cxl-free", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = wo1.WorkOrderId }));
        var rFreeCancel = await orch.StepTickAsync();
        await orch.StepTickAsync(); // Settlement tick

        var cancelled1 = Assert.Single(rFreeCancel.WorldState.WorkEmergency.WorkOrders!, o => o.WorkOrderId == wo1.WorkOrderId);
        Assert.Equal(WorkOrderStatus.CANCELLED, cancelled1.Status);
        var freeEv = Assert.Single(rFreeCancel.EmittedEvents, e => e.EventType == "WORK_ORDER_CANCELLED");
        Assert.Equal("0", freeEv.Metadata!["costUsd"]);
        Assert.True(Math.Abs(orch.CurrentState.PlantBessGrid.CashBalanceUsd - cashBeforeFreeCancel) < 100.0);

        // 2. Schedule another order, reprioritize SCHEDULE -> NORMAL (enters EN_ROUTE_STAGING), then cancel -> 10% mobilization fee!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-sched-repri", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE),
                ["scheduledLeadDays"] = "8"
            }));
        await orch.StepTickAsync();
        var wo2 = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.Status == WorkOrderStatus.SCHEDULED);

        orch.EnqueueCommand(new CommandEnvelope(
            "repri-normal", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.UPDATE_WORK_ORDER_PRIORITY, new Dictionary<string, string>
            {
                ["workOrderId"] = wo2.WorkOrderId,
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));
        var rRepri = await orch.StepTickAsync();
        var wo2Normal = rRepri.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == wo2.WorkOrderId);
        Assert.Equal(DispatchPriority.NORMAL, wo2Normal.Priority);
        Assert.Equal(WorkOrderStatus.STAGING, wo2Normal.Status);
        Assert.True(wo2Normal.RemainingStagingTicks > 0);
        Assert.True(wo2Normal.RemainingTravelTicks > 0);
        Assert.Equal(1868.75, wo2Normal.EstimatedCostUsd); // 1625 * 1.15
        Assert.Contains(rRepri.EmittedEvents, e => e.EventType == "WORK_ORDER_PRIORITY_UPDATED" && e.Channel == EventChannel.NOTICE);

        double cashBeforeStagingCancel = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        orch.EnqueueCommand(new CommandEnvelope(
            "cxl-staging", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = wo2.WorkOrderId }));
        var rStageCancel = await orch.StepTickAsync();
        await orch.StepTickAsync(); // PlantBessGrid settles 10% mobilization fee

        var feeEv = Assert.Single(rStageCancel.EmittedEvents, e => e.EventType == "WORK_ORDER_CANCELLED");
        Assert.Equal("186.88", feeEv.Metadata!["costUsd"]);
        Assert.True(orch.CurrentState.PlantBessGrid.CashBalanceUsd < cashBeforeStagingCancel - 150.0);

        // 3. Once a work order reaches IN_PROGRESS, priority changes and cancellation are locked!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-inprog", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        await orch.StepTickAsync(); // QUEUED -> LOTO_ISOLATION
        await orch.StepTickAsync(); // LOTO_ISOLATION -> IN_PROGRESS
        var activeWo = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.Status == WorkOrderStatus.IN_PROGRESS);

        orch.EnqueueCommand(new CommandEnvelope(
            "try-cxl-active", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = activeWo.WorkOrderId }));
        await orch.StepTickAsync();

        var stillActive = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == activeWo.WorkOrderId);
        Assert.Equal(WorkOrderStatus.IN_PROGRESS, stillActive.Status);
    }

    [Fact]
    public async Task PlantCrewNormalStaminaSpeedBoost_MatchesThresholds_AndAcceleratesNormalPlantDispatches()
    {
        // Exact stamina threshold verification: >80% = 0.3x, >90% = 0.4x, >98% = 0.5x.
        Assert.Equal(0.00, DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(50.0));
        Assert.Equal(0.00, DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(80.0));
        Assert.Equal(0.30, DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(80.1));
        Assert.Equal(0.30, DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(90.0));
        Assert.Equal(0.40, DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(90.1));
        Assert.Equal(0.40, DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(98.0));
        Assert.Equal(0.50, DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(98.1));
        Assert.Equal(0.50, DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(100.0));

        async Task<int> DispatchAndReadTravelTicks(string templateId, double plantStaminaPct)
        {
            var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
            var roster = DispatchCatalog.CreateInitialCrewRoster()
                .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                    ? c with { FatiguePct = plantStaminaPct, Status = CrewOperationalStatus.NOMINAL }
                    : c)
                .ToList();
            var initial = baseWorld with
            {
                WorkEmergency = baseWorld.WorkEmergency with
                {
                    CrewFatiguePct = plantStaminaPct,
                    CrewRoster = roster
                }
            };

            await using var orch = new SimulationOrchestrator(
                61234UL, 1, initial, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false);

            orch.EnqueueCommand(new CommandEnvelope(
                "norm-boost-test", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
                CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
                {
                    ["templateId"] = templateId,
                    ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
                }));
            var rep = await orch.StepTickAsync();
            var wo = Assert.Single(rep.WorldState.WorkEmergency.WorkOrders!);
            return wo.RemainingTravelTicks;
        }

        int basePlant = await DispatchAndReadTravelTicks("pw-gearbox-oil-service", 75.0);
        int boost85 = await DispatchAndReadTravelTicks("pw-gearbox-oil-service", 85.0);
        int boost95 = await DispatchAndReadTravelTicks("pw-gearbox-oil-service", 95.0);
        int boost99 = await DispatchAndReadTravelTicks("pw-gearbox-oil-service", 99.0);

        // RemainingTravelTicks decrements by 1 during the ingestion tick, so rawTravel = basePlant + 1.
        int rawBase = basePlant + 1;
        Assert.Equal((int)Math.Round(rawBase * 0.70) - 1, boost85);
        Assert.Equal((int)Math.Round(rawBase * 0.60) - 1, boost95);
        Assert.Equal((int)Math.Round(rawBase * 0.50) - 1, boost99);

        // External contractors are NOT boosted by on-site plant crew stamina.
        int extAt75 = await DispatchAndReadTravelTicks("ec-blade-drone-inspect", 75.0);
        int extAt99 = await DispatchAndReadTravelTicks("ec-blade-drone-inspect", 99.0);
        Assert.Equal(extAt75, extAt99);
    }

    [Fact]
    public void AllCrewWorkCosts_ReducedBy75PercentAcrossCatalogAndEngineConstants()
    {
        var catalog = DispatchCatalog.LoadDefault();
        Assert.Equal(1125.0, DispatchCatalog.FindTemplate("pw-nacelle-inspection", catalog)!.BaseCostUsd);
        Assert.Equal(1625.0, DispatchCatalog.FindTemplate("pw-gearbox-oil-service", catalog)!.BaseCostUsd);
        Assert.Equal(3000.0, DispatchCatalog.FindTemplate("pw-converter-electrical-repair", catalog)!.BaseCostUsd);
        Assert.Equal(450.0, DispatchCatalog.FindTemplate("pw-routine-compliance", catalog)!.BaseCostUsd);
        Assert.Equal(21250.0, DispatchCatalog.FindTemplate("ec-major-drivetrain-overhaul", catalog)!.BaseCostUsd);
        Assert.Equal(46250.0, DispatchCatalog.FindTemplate("ec-heavy-crane-blade-swap", catalog)!.BaseCostUsd);
        Assert.Equal(37.5, DispatchCatalog.FindTemplate("pw-nws-weather-forecast-briefing", catalog)!.BaseCostUsd);
        Assert.Equal(450.0, WorkFleetEmergencyEngine.RoutineComplianceBaseCostUsd);
        Assert.Equal(875.0, DispatchPricingPolicy.MinAbortedWorkPenaltyUsd);
    }

    [Fact]
    public async Task DispatchedUnitCallsigns_StayPendingUntilAssigned_AndNumberSequentiallyPerAgencyIrrespectiveOfSubtype()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = new SimulationOrchestrator(
            72901UL, 1, initial, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false);

        // 1. SCHEDULED plant order -> no unit assigned yet (AssignedUnitCallsign is null / Pending).
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-sched-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE),
                ["scheduledLeadDays"] = "4"
            }));
        var r1 = await orch.StepTickAsync();
        var schedOrder = Assert.Single(r1.WorldState.WorkEmergency.WorkOrders!);
        Assert.Null(schedOrder.AssignedUnitCallsign);
        Assert.Equal(1, schedOrder.ArrivalSequence);

        // 2. Dispatch Police K9 FIRST -> must receive PD-01 (irrespective of subtype).
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-pd-k9", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string>
            {
                ["templateId"] = "es-police-k9",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        var r2 = await orch.StepTickAsync();
        var pd1 = r2.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TemplateId == "es-police-k9");
        Assert.Equal("PD-01", pd1.AssignedUnitCallsign);
        Assert.Equal(2, pd1.ArrivalSequence);

        // 3. Dispatch Police Squad SECOND -> must receive PD-02!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-pd-sq", r2.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "FNC-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string>
            {
                ["templateId"] = "es-police-squad",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        var r3 = await orch.StepTickAsync();
        var pd2 = r3.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TemplateId == "es-police-squad");
        Assert.Equal("PD-02", pd2.AssignedUnitCallsign);
        Assert.Equal(3, pd2.ArrivalSequence);

        // 4. Dispatch SAR Helicopter FIRST -> must receive SAR-01!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-sar-heli", r3.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string>
            {
                ["templateId"] = "es-sar-helicopter",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        var r4 = await orch.StepTickAsync();
        var sar1 = r4.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TemplateId == "es-sar-helicopter");
        Assert.Equal("SAR-01", sar1.AssignedUnitCallsign);
        Assert.Equal(4, sar1.ArrivalSequence);
    }

    [Fact]
    public async Task Emergency911StandDown_IsAlwaysFree_ButPreservesFalseDispatchPenaltyTracking()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42072UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1st needless Police dispatch + immediate stand-down -> $0 stand-down fee, but triggers 1st-offense AUTH-201 warning!
        orch.EnqueueCommand(new CommandEnvelope(
            "pol-sd-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string> { ["templateId"] = "es-police-squad" }));
        await orch.StepTickAsync();
        var pol1 = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!);

        orch.EnqueueCommand(new CommandEnvelope(
            "sd-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = pol1.WorkOrderId }));
        var rSd1 = await orch.StepTickAsync();
        Assert.Contains(rSd1.EmittedEvents, e => e.EventType == "WORK_ORDER_CANCELLED" && e.Channel == EventChannel.NOTICE && e.Metadata!["costUsd"] == "0");
        Assert.Contains(rSd1.EmittedEvents, e => e.AlarmCode == "AUTH-201");
        Assert.Null(rSd1.WorldState.WorkEmergency.PendingAuthorityFine);

        // 2nd needless Police dispatch + stand-down -> $0 stand-down fee, but triggers 2nd-offense $25,000 municipal AUTH-401 fine!
        orch.EnqueueCommand(new CommandEnvelope(
            "pol-sd-2", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string> { ["templateId"] = "es-police-squad" }));
        await orch.StepTickAsync();
        var pol2 = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.Status == WorkOrderStatus.EN_ROUTE_STAGING);

        orch.EnqueueCommand(new CommandEnvelope(
            "sd-2", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = pol2.WorkOrderId }));
        var rSd2 = await orch.StepTickAsync();
        Assert.Contains(rSd2.EmittedEvents, e => e.AlarmCode == "AUTH-401");
        Assert.NotNull(rSd2.WorldState.WorkEmergency.PendingAuthorityFine);
        Assert.Equal(25_000.0, rSd2.WorldState.WorkEmergency.PendingAuthorityFine!.FineAmountUsd);
    }

    [Fact]
    public async Task ScadaSensors_HighStrainAnemometerWearsFaster_RebootClearsSoftGlitchNotHardFault_AndWorkOrderReplacesSensor()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        baseWorld = baseWorld with { WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 11.5 } };
        var sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", DrivetrainArchetype.GEARED_DFIG, startDay: 1).ToList();
        int anemIdx = sensors.FindIndex(s => s.SensorId == "TUR-001-NAC-ANEM");
        int rtdIdx = sensors.FindIndex(s => s.SensorId == "TUR-001-STAT-RTD");
        sensors[anemIdx] = sensors[anemIdx] with { HealthPct = 90.0, SoftGlitchActive = true };
        sensors[rtdIdx] = sensors[rtdIdx] with { HealthPct = 90.0 };

        var unit = baseWorld.TurbineFleet.Turbines[0] with { Sensors = sensors };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42073UL, 60, initial, engines, enforceWallClockWatchdog: false);

        // 1. Reboot sensor clears soft glitch after RebootDurationTicks (3 ticks)!
        orch.EnqueueCommand(new CommandEnvelope(
            "reb-anem", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REBOOT_SENSOR, new Dictionary<string, string> { ["sensorId"] = "TUR-001-NAC-ANEM" }));

        bool glitchClearedEvent = false;
        for (int i = 0; i < 6; i++)
        {
            var r = await orch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.EventType == "SENSOR_REBOOT_COMPLETED" && e.Channel == EventChannel.NOTICE && e.Metadata?["sensorId"] == "TUR-001-NAC-ANEM"))
            {
                glitchClearedEvent = true;
            }
        }
        Assert.True(glitchClearedEvent);

        // Advance 5 game days (120 hours = 120 ticks at 60m/tick) -> high-strain anemometer wears MUCH faster than sheltered RTD!
        for (int i = 0; i < 120; i++)
        {
            await orch.StepTickAsync();
        }
        var agedAnem = orch.CurrentState.TurbineFleet.Turbines[0].Sensors!.Single(s => s.SensorId == "TUR-001-NAC-ANEM");
        var agedRtd = orch.CurrentState.TurbineFleet.Turbines[0].Sensors!.Single(s => s.SensorId == "TUR-001-STAT-RTD");
        Assert.False(agedAnem.SoftGlitchActive);
        Assert.True(agedAnem.HealthPct < agedRtd.HealthPct - 5.0, $"Expected anemometer ({agedAnem.HealthPct}%) to wear significantly faster than RTD ({agedRtd.HealthPct}%)");

        // 2. Hardware failure (0% health) on nacelle anemometer CANNOT be cleared by Reboot, reduces aerodynamic yield,
        //    and IS restored to 100% when a sensor replacement work order completes!
        var failedSensors = orch.CurrentState.TurbineFleet.Turbines[0].Sensors!.ToList();
        int fi = failedSensors.FindIndex(s => s.SensorId == "TUR-001-NAC-ANEM");
        failedSensors[fi] = failedSensors[fi] with { HealthPct = 0.0, HardwareFaultActive = true };

        var hardFailInitial = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = [baseWorld.TurbineFleet.Turbines[0] with { Sensors = failedSensors }]
            }
        };

        // Compare identical wind conditions: healthy anemometer vs hard-failed anemometer (0.86x aero efficiency penalty)
        await using var orchHealthy = new SimulationOrchestrator(42074UL, 1, baseWorld, engines, enforceWallClockWatchdog: false);
        var rHealthy = await orchHealthy.StepTickAsync();
        double healthyPowerMw = rHealthy.WorldState.TurbineFleet.Turbines[0].ActivePowerMw;

        await using var orchFail = new SimulationOrchestrator(42074UL, 1, hardFailInitial, engines, enforceWallClockWatchdog: false);
        var rDegraded = await orchFail.StepTickAsync();
        double degradedPowerMw = rDegraded.WorldState.TurbineFleet.Turbines[0].ActivePowerMw;
        Assert.True(degradedPowerMw < healthyPowerMw * 0.92, $"Expected failed anemometer output ({degradedPowerMw} MW) < healthy output ({healthyPowerMw} MW)");

        // Reboot attempt reports SENS-202 hardware fault persists
        orchFail.EnqueueCommand(new CommandEnvelope(
            "reb-hard", orchFail.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REBOOT_SENSOR, new Dictionary<string, string> { ["sensorId"] = "TUR-001-NAC-ANEM" }));
        bool hardPersistSeen = false;
        for (int i = 0; i < 6; i++)
        {
            var r = await orchFail.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode == "SENS-202")) hardPersistSeen = true;
        }
        Assert.True(hardPersistSeen);
        Assert.True(orchFail.CurrentState.TurbineFleet.Turbines[0].Sensors!.Single(s => s.SensorId == "TUR-001-NAC-ANEM").HardwareFaultActive);

        // Park + engage LOTO, complete sensor replacement work order targeting TUR-001-NAC-ANEM!
        orchFail.EnqueueCommand(new CommandEnvelope("pk", orchFail.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        for (int i = 0; i < 6; i++) await orchFail.StepTickAsync();
        orchFail.EnqueueCommand(new CommandEnvelope("lo", orchFail.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orchFail.StepTickAsync();

        orchFail.EnqueueCommand(new CommandEnvelope(
            "wo-sens", orchFail.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-sensor-service",
                ["targetSensorId"] = "TUR-001-NAC-ANEM"
            }));
        bool replacedEvent = false;
        for (int i = 0; i < 80; i++)
        {
            var r = await orchFail.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.EventType == "SENSOR_SERVICED_REPLACED" && e.Channel == EventChannel.MESSAGE && e.AlarmCode == "SENS-103" && e.Metadata?["sensorId"] == "TUR-001-NAC-ANEM"))
            {
                replacedEvent = true;
                break;
            }
        }
        Assert.True(replacedEvent);
        var restoredAnem = orchFail.CurrentState.TurbineFleet.Turbines[0].Sensors!.Single(s => s.SensorId == "TUR-001-NAC-ANEM");
        Assert.False(restoredAnem.HardwareFaultActive);
        Assert.True(restoredAnem.HealthPct >= 99.5);
    }

    [Fact]
    public async Task SensorHistoryStore_StaysStrictlyBoundedAt64PointsPerSensor_AndResolvesWeatherAliases()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42075UL, 15, initial, engines, enforceWallClockWatchdog: false);
        var store = new SensorHistoryStore();

        for (int i = 0; i < 1_100; i++)
        {
            var r = await orch.StepTickAsync();
            var snap = ScadaSnapshotProjector.Project(r.WorldState, r.EmittedEvents, r.SupervisionRecords);
            store.RecordSnapshot(snap);
        }

        var metHistory = store.GetHistory("MET-001-ANEM-90"); // Weather alias!
        var nacHistory = store.GetHistory("TUR-001-NAC-ANEM");
        Assert.Equal(SensorHistoryStore.MaxSamplesPerSensor, metHistory.Count);
        Assert.Equal(SensorHistoryStore.MaxSamplesPerSensor, nacHistory.Count);
    }

    [Fact]
    public async Task BessPcsModeControls_ChargeDischargeBlackStart_AndRespectElectricalIsolation()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42079UL, 60, initial, engines, enforceWallClockWatchdog: false);
        var rIdle = await orch.StepTickAsync();
        double socStart = rIdle.WorldState.PlantBessGrid.BessSocPct;

        // 1. Charge mode increases SoC
        orch.EnqueueCommand(new CommandEnvelope(
            "bess-chg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) }));
        var rChg = await orch.StepTickAsync();
        Assert.Equal(BessPcsMode.CHARGE_ARBITRAGE, rChg.WorldState.PlantBessGrid.BessPcsMode);
        Assert.True(rChg.WorldState.PlantBessGrid.BessSocPct > socStart);

        // 2. Discharge mode boosts POI export & lowers SoC
        double socAfterChg = rChg.WorldState.PlantBessGrid.BessSocPct;
        orch.EnqueueCommand(new CommandEnvelope(
            "bess-dis", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.DISCHARGE_FIRM) }));
        var rDis = await orch.StepTickAsync();
        Assert.Equal(BessPcsMode.DISCHARGE_FIRM, rDis.WorldState.PlantBessGrid.BessPcsMode);
        Assert.True(rDis.WorldState.PlantBessGrid.BessSocPct < socAfterChg);
        Assert.True(rDis.WorldState.PlantBessGrid.PoiExportMw > rChg.WorldState.PlantBessGrid.PoiExportMw + 3.0);

        // 3. Islanded Black-Start stages BESS as standby feed while Grid stays active (priority #1 in AUTO); Manual: BESS transfers ATS to BESS.
        orch.EnqueueCommand(new CommandEnvelope(
            "bess-bs", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.ISLANDED_BLACK_START) }));
        var rBs = await orch.StepTickAsync();
        Assert.Equal(BessPcsMode.ISLANDED_BLACK_START, rBs.WorldState.PlantBessGrid.BessPcsMode);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, rBs.WorldState.PlantBessGrid.AuxBusSource);

        orch.EnqueueCommand(new CommandEnvelope(
            "ats-man-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "ATS-001",
            CommandType.SET_ATS_TRANSFER_MODE, new Dictionary<string, string> { ["mode"] = nameof(AtsTransferMode.MANUAL_BESS) }));
        rBs = await orch.StepTickAsync();
        Assert.Equal(AuxBusSource.BESS_ISLANDED_PCS, rBs.WorldState.PlantBessGrid.AuxBusSource);

        // Return ATS to AUTO (Grid #1) before isolating BES-001 so the bus stays energized to verify BESS-202 mode rejection.
        orch.EnqueueCommand(new CommandEnvelope(
            "ats-auto-restore", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "ATS-001",
            CommandType.SET_ATS_TRANSFER_MODE, new Dictionary<string, string> { ["mode"] = nameof(AtsTransferMode.AUTO) }));
        await orch.StepTickAsync();

        // 4. Isolating BES-001 forces FAULT_ISOLATED and blocks mode changes with BESS-202
        orch.EnqueueCommand(new CommandEnvelope(
            "iso-bess-2", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        Assert.Equal(BessPcsMode.FAULT_ISOLATED, orch.CurrentState.PlantBessGrid.BessPcsMode);

        orch.EnqueueCommand(new CommandEnvelope(
            "bess-blk", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.DISCHARGE_FIRM) }));
        var rBlocked = await orch.StepTickAsync();
        Assert.Contains(rBlocked.EmittedEvents, e => e.AlarmCode == "BESS-202");
        Assert.Equal(BessPcsMode.FAULT_ISOLATED, rBlocked.WorldState.PlantBessGrid.BessPcsMode);
    }

    [Fact]
    public async Task SensorAlertHistory_WatchedSensors_ServiceIntervals_AndNoHealthPctLeakInAlarms()
    {
        // 1. SensorAlertHistoryStore: explicit sensorId, domain alarm attribution, Chaos Firewall, bounded cap (50) + running total
        var alertStore = new SensorAlertHistoryStore();
        for (int i = 0; i < 65; i++)
        {
            alertStore.RecordEvent(TestEventFactory.Create(
                EventId: $"ev-sens-{i}",
                Tick: i + 1,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                EventType: "SENSOR_SOFT_GLITCH",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-201",
                Summary: "Telemetry timeout",
                Metadata: new Dictionary<string, string> { ["sensorId"] = "TUR-001-NAC-ANEM" }),
                dayNumber: 1,
                minuteOfDay: 360 + i);
        }

        // Chaos event MUST be ignored even if mislabeled PLAYER_SCADA, and internal bus events MUST be ignored
        alertStore.RecordEvent(TestEventFactory.Create(
            EventId: "chaos-secret",
            Tick: 99,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "TUR-001",
            EventType: "CHAOS_INTERNAL_TRIGGER",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CHAOS-999",
            Summary: "Hidden root cause",
            Metadata: new Dictionary<string, string> { ["sensorId"] = "TUR-001-NAC-ANEM" }),
            dayNumber: 1,
            minuteOfDay: 420);

        alertStore.RecordEvent(TestEventFactory.Create(
            EventId: "bus-internal-only",
            Tick: 99,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            EventType: "INTERNAL_SYNC",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: "INT-001",
            Summary: "Internal bus sync",
            Metadata: new Dictionary<string, string> { ["sensorId"] = "TUR-001-NAC-ANEM" }),
            dayNumber: 1,
            minuteOfDay: 421);

        // Domain alarm attribution (GEAR-201 -> TUR-001-OIL-LVL, WX-201 -> MET-001-RAIN)
        alertStore.RecordEvent(TestEventFactory.Create(
            EventId: "ev-oil-1",
            Tick: 100,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            EventType: "LOW_GEAR_OIL",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GEAR-201",
            Summary: "Gearbox oil low"),
            dayNumber: 1,
            minuteOfDay: 430);

        var anemHist = alertStore.GetHistory("TUR-001-NAC-ANEM");
        Assert.Equal(65, anemHist.TotalAlertCount);
        Assert.Equal(SensorAlertHistoryStore.MaxAlertsPerSensor, anemHist.RecentAlerts.Count);
        Assert.DoesNotContain(anemHist.RecentAlerts, r => r.EventId == "chaos-secret");

        var oilHist = alertStore.GetHistory("TUR-001-OIL-LVL");
        Assert.Equal(1, oilHist.TotalAlertCount);
        Assert.Equal("GEAR-201", oilHist.RecentAlerts[0].AlarmCode);

        // 2. Service intervals & hidden strain/health invariants on SensorCatalog & SimulationSessionHost
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", DrivetrainArchetype.GEARED_DFIG, startDay: 1).ToList();
        int anemIdx = sensors.FindIndex(s => s.SensorId == "TUR-001-NAC-ANEM");
        sensors[anemIdx] = sensors[anemIdx] with { HealthPct = 26.0 }; // Crosses 25% threshold on next aged step

        var initial = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = [baseWorld.TurbineFleet.Turbines[0] with { Sensors = sensors }]
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42080UL, 60, initial, engines, enforceWallClockWatchdog: false);
        await using var host = new SimulationSessionHost("Sensor History Test", orch);

        // Watched sensor toggle + weather alias normalization
        int watchChangedCount = 0;
        host.WatchedSensorsChanged += () => watchChangedCount++;
        Assert.False(host.IsSensorWatched("MET-001-ANEM-90"));
        host.SetSensorWatched("MET-001-ANEM-90", true);
        Assert.True(host.IsSensorWatched("MET-001-ANEM-90"));
        Assert.Equal(1, watchChangedCount);

        // Advance until TUR-001-NAC-ANEM crosses degraded threshold & logs SENS-201 without leaking raw health %
        for (int i = 0; i < 48; i++)
        {
            await host.StepOnceAsync();
        }

        var liveAnemHist = host.GetSensorAlertHistory("TUR-001-NAC-ANEM");
        Assert.True(liveAnemHist.TotalAlertCount >= 1);
        Assert.All(liveAnemHist.RecentAlerts, a => Assert.DoesNotContain("%", a.Summary));

        // Verify LocationDisplay and RecommendedServiceIntervalDays on BuildAllSensors
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(host.CurrentSnapshot);
        Assert.All(allSensors, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.LocationDisplay));
            Assert.True(s.RecommendedServiceIntervalDays >= 90);
        });
    }
}
