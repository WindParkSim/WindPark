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

public sealed class RealisticWorkOrderLifecycleTests
{
    private static SimulationOrchestrator CreateOrchestrator(
        ulong seed = 77001UL,
        bool parkAndLotoAllTurbines = false,
        int extraPlantCrews = 0)
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var catalog = DispatchCatalog.LoadDefault();
        var roster = DispatchCatalog.CreateInitialCrewRoster(catalog).ToList();
        for (int i = 0; i < extraPlantCrews; i++)
        {
            roster.Add(new CrewUnitState(
                CrewId: $"plant-crew-extra-{i + 1}",
                DisplayName: $"Plant Field Crew Extra {i + 1}",
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                EmergencyAgency: EmergencyAgencyType.NONE,
                EmergencyRole: EmergencyUnitRole.NONE,
                HomeStation: "On-Site Maintenance Bay",
                BaseEtaMin: 10,
                IsRemoteMutualAid: false,
                WeatherWindLimitMps: 24.0,
                Status: CrewOperationalStatus.NOMINAL,
                FatiguePct: 95.0));
        }

        var baseTurbines = baseWorld.TurbineFleet.Turbines.ToList();
        baseTurbines.Add(baseTurbines[0] with { TurbineId = "TUR-003", Position = new Point2D(450, 0) });

        var turbines = parkAndLotoAllTurbines
            ? baseTurbines.Select(static t => t with
            {
                OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
                ParkedByOperator = true,
                LotoLocked = true,
                BreakerClosed = false,
                ActivePowerMw = 0.0,
                Telemetry = t.SafeTelemetry with { RotorRpm = 0.0, GearboxOilLevelPct = 42.0 },
                OverallHealthPct = 70.0
            }).ToList()
            : baseTurbines;

        var initial = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = turbines },
            WorkEmergency = baseWorld.WorkEmergency with { CrewRoster = roster }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine(catalog: catalog)
        ];

        return new SimulationOrchestrator(seed, simulatedMinutesPerTick: 1, initial, engines, enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task FieldWorkOrder_FollowsFullLifecycle_PacsExitWaitsUntilWorkFinished_RepairAppliesAtDemob_AndLotoSafeOnReturning()
    {
        await using var orch = CreateOrchestrator(seed: 77101UL, parkAndLotoAllTurbines: true);

        orch.EnqueueCommand(new CommandEnvelope(
            "wo-gear-full", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        var observedStatuses = new List<WorkOrderStatus>();
        long? pacsEntryTick = null;
        long? pacsExitTick = null;
        long? workCompletedTick = null;
        long? lotoClearTick = null;
        long? demobEnteredTick = null;
        long? returningEnteredTick = null;
        double? gearboxOilOnDemob = null;
        bool lotoRemovedOnReturning = false;
        var allEvents = new List<EventEnvelope>();

        for (int t = 0; t < 320; t++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);

            var wo = orch.CurrentState.WorkEmergency.WorkOrders?.SingleOrDefault(o => o.TemplateId == "pw-gearbox-oil-service");
            if (wo is not null && (observedStatuses.Count == 0 || observedStatuses[^1] != wo.Status))
            {
                observedStatuses.Add(wo.Status);
            }

            if (r.EmittedEvents.Any(e => e.EventType == "AUTHORIZED_CREW_PACS_ENTRY")) pacsEntryTick ??= r.Tick;
            if (r.EmittedEvents.Any(e => e.EventType == "AUTHORIZED_CREW_PACS_EXIT")) pacsExitTick ??= r.Tick;
            if (r.EmittedEvents.Any(e => e.EventType == "WORK_ORDER_COMPLETED")) workCompletedTick ??= r.Tick;
            if (r.EmittedEvents.Any(e => e.AlarmCode == "LOTO-102")) lotoClearTick ??= r.Tick;

            if (wo?.Status == WorkOrderStatus.DEMOBILIZING && demobEnteredTick is null)
            {
                demobEnteredTick = r.Tick;
                Assert.True(wo.RemainingDemobTicks > 0, "Expected realistic pack-up duration in DEMOBILIZING.");
                Assert.True(wo.RemainingReturnTicks > 0, "Expected realistic return transit queued after DEMOBILIZING.");
                // Crew must remain assigned while packing up!
                var crew = orch.CurrentState.WorkEmergency.CrewRoster!.Single(c => c.CrewId == wo.AssignedCrewId);
                Assert.NotEqual(CrewOperationalStatus.NOMINAL, crew.Status);
            }

            // One tick after WORK_ORDER_COMPLETED, TurbineSubsystemsEngine has applied the repair even while crew is still DEMOBILIZING.
            if (demobEnteredTick.HasValue && r.Tick == demobEnteredTick.Value + 1)
            {
                gearboxOilOnDemob = orch.CurrentState.TurbineFleet.Turbines.Single(u => u.TurbineId == "TUR-001").SafeTelemetry.GearboxOilLevelPct;
            }

            if (wo?.Status == WorkOrderStatus.RETURNING && returningEnteredTick is null)
            {
                returningEnteredTick = r.Tick;
                Assert.True(lotoClearTick.HasValue, "Expected LOTO-102 clear-to-remove notice when entering RETURNING.");
                // Remove LOTO right when crew is RETURNING (en route to bay) -> MUST be 100% safe!
                orch.EnqueueCommand(new CommandEnvelope(
                    "rm-loto-safe", r.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                    CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
                lotoRemovedOnReturning = true;
            }

            if (wo?.Status == WorkOrderStatus.COMPLETED)
            {
                break;
            }
        }

        // Verify complete lifecycle progression
        Assert.Contains(WorkOrderStatus.STAGING, observedStatuses);
        Assert.Contains(WorkOrderStatus.EN_ROUTE_STAGING, observedStatuses);
        Assert.Contains(WorkOrderStatus.LOTO_ISOLATION, observedStatuses);
        Assert.Contains(WorkOrderStatus.IN_PROGRESS, observedStatuses);
        Assert.Contains(WorkOrderStatus.DEMOBILIZING, observedStatuses);
        Assert.Contains(WorkOrderStatus.RETURNING, observedStatuses);
        Assert.Equal(WorkOrderStatus.COMPLETED, observedStatuses[^1]);

        // Verify PACS exit waited for the full realistic Emergency duration (0.75x of 180m = 135m!)
        Assert.NotNull(pacsEntryTick);
        Assert.NotNull(pacsExitTick);
        Assert.NotNull(workCompletedTick);
        Assert.Equal(workCompletedTick, pacsExitTick);
        Assert.True(pacsExitTick!.Value - pacsEntryTick!.Value >= 130,
            $"Expected PACS exit to wait until 135m Emergency job finished, but delta was {pacsExitTick.Value - pacsEntryTick.Value} ticks.");

        // Repair applied immediately when hands-on work finished (during DEMOBILIZING)
        Assert.NotNull(gearboxOilOnDemob);
        Assert.True(gearboxOilOnDemob!.Value > 95.0, $"Expected gearbox oil refill applied on DEMOBILIZING entry, got {gearboxOilOnDemob:F1}%");

        // LOTO-102 waited until DEMOBILIZING -> RETURNING, and removing LOTO during RETURNING had ZERO violation/breach!
        Assert.NotNull(demobEnteredTick);
        Assert.NotNull(returningEnteredTick);
        Assert.True(returningEnteredTick!.Value > demobEnteredTick!.Value);
        Assert.True(lotoClearTick!.Value >= returningEnteredTick.Value);
        Assert.True(lotoRemovedOnReturning);
        Assert.DoesNotContain(allEvents, e => e.EventType == "OSHA_LOTO_PROCEDURAL_VIOLATION");
        Assert.DoesNotContain(allEvents, e => e.EventType == "LOTO_BREACH_EMERGENCY");
        Assert.Null(orch.CurrentState.WorkEmergency.PendingAuthorityFine);
        Assert.False(orch.CurrentState.TurbineFleet.Turbines.Single(u => u.TurbineId == "TUR-001").LotoLocked);

        // Crew returned to NOMINAL standby once RETURNING finished
        var finalCrew = orch.CurrentState.WorkEmergency.CrewRoster!.Single(c => c.CrewId == "plant-crew-alpha");
        Assert.Equal(CrewOperationalStatus.NOMINAL, finalCrew.Status);
        Assert.Null(finalCrew.AssignedWorkOrderId);
    }

    [Fact]
    public async Task VehicleOnlyWorkOrder_FollowsSimplifiedOnSiteFlow_WithZeroPacsAlarms_AndZeroDemob()
    {
        await using var orch = CreateOrchestrator(seed: 77102UL);

        orch.EnqueueCommand(new CommandEnvelope(
            "wo-patrol-veh", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.BOOK_INSPECTION_SERVICE, new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        var observedStatuses = new List<WorkOrderStatus>();
        var allEvents = new List<EventEnvelope>();

        for (int t = 0; t < 180; t++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);

            var wo = orch.CurrentState.WorkEmergency.WorkOrders?.SingleOrDefault(o => o.TemplateId == "pw-security-patrol");
            if (wo is not null && (observedStatuses.Count == 0 || observedStatuses[^1] != wo.Status))
            {
                observedStatuses.Add(wo.Status);
            }

            if (wo?.Status == WorkOrderStatus.COMPLETED)
            {
                break;
            }
        }

        // STANDBY -> STAGING -> EN_ROUTE_STAGING -> IN_PROGRESS (ON_SITE) -> RETURNING -> COMPLETED
        Assert.Contains(WorkOrderStatus.STAGING, observedStatuses);
        Assert.Contains(WorkOrderStatus.EN_ROUTE_STAGING, observedStatuses);
        Assert.Contains(WorkOrderStatus.IN_PROGRESS, observedStatuses);
        Assert.Contains(WorkOrderStatus.RETURNING, observedStatuses);
        Assert.Equal(WorkOrderStatus.COMPLETED, observedStatuses[^1]);

        // Never enters LOTO_ISOLATION or DEMOBILIZING
        Assert.DoesNotContain(WorkOrderStatus.LOTO_ISOLATION, observedStatuses);
        Assert.DoesNotContain(WorkOrderStatus.DEMOBILIZING, observedStatuses);

        // Strictly ZERO PACS door/hatch entry or exit alarms for vehicle-only jobs!
        Assert.DoesNotContain(allEvents, e => e.EventType == "AUTHORIZED_CREW_PACS_ENTRY");
        Assert.DoesNotContain(allEvents, e => e.EventType == "AUTHORIZED_CREW_PACS_EXIT");
        Assert.DoesNotContain(allEvents, e => e.EventType == "CREW_PACS_ACCESS");
        Assert.Contains(allEvents, e => e.EventType == "SECURITY_PATROL_ALL_CLEAR");

        var crew = orch.CurrentState.WorkEmergency.CrewRoster!.Single(c => c.CrewId == "plant-crew-alpha");
        Assert.Equal(CrewOperationalStatus.NOMINAL, crew.Status);
    }

    [Fact]
    public async Task OshaProceduralLotoViolation_RemovingLotoDuringDemobilizing_LeviesEscalatingFinesWithZeroInjuryAndZeroDamage()
    {
        await using var orch = CreateOrchestrator(seed: 77103UL, parkAndLotoAllTurbines: true, extraPlantCrews: 2);

        double[] expectedFines = [15_000.0, 30_000.0, 50_000.0];
        string[] targetTurbines = ["TUR-001", "TUR-002", "TUR-003"];

        for (int offense = 0; offense < 3; offense++)
        {
            string tid = targetTurbines[offense];
            orch.EnqueueCommand(new CommandEnvelope(
                $"wo-osha-{offense + 1}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, tid,
                CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
                {
                    ["templateId"] = "pw-sensor-service",
                    ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
                }));

            // Step until THIS work order reaches DEMOBILIZING
            WorkOrderRecord? demobWo = null;
            for (int t = 0; t < 150; t++)
            {
                await orch.StepTickAsync();
                demobWo = orch.CurrentState.WorkEmergency.WorkOrders?
                    .FirstOrDefault(o => o.TargetEntityId == tid && o.Status == WorkOrderStatus.DEMOBILIZING);
                if (demobWo is not null) break;
            }
            Assert.NotNull(demobWo);

            double cashBeforeViolation = orch.CurrentState.PlantBessGrid.CashBalanceUsd;

            // Operator impatiently removes LOTO while crew is STILL DEMOBILIZING (before RETURNING)!
            orch.EnqueueCommand(new CommandEnvelope(
                $"rm-loto-early-{offense + 1}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));

            // Tick 1: TurbineSubsystemsEngine removes LOTO; Tick 2: WorkFleetEmergencyEngine detects OSHA procedural violation; Tick 3: PlantBessGridEngine settles fine.
            var r1 = await orch.StepTickAsync();
            var r2 = await orch.StepTickAsync();
            var r3 = await orch.StepTickAsync();
            var windowEvents = r1.EmittedEvents.Concat(r2.EmittedEvents).Concat(r3.EmittedEvents).ToList();

            var oshaEv = Assert.Single(windowEvents, e => e.EventType == "OSHA_LOTO_PROCEDURAL_VIOLATION" && e.TargetEntityId == tid);
            Assert.Equal("LOTO-401", oshaEv.AlarmCode);
            Assert.Equal(AlarmSeverity.CRITICAL, oshaEv.Severity);
            Assert.Equal("false", oshaEv.Metadata!["injuryOccurred"]);
            Assert.Equal("false", oshaEv.Metadata!["equipmentDamaged"]);

            // Escalating 30-day AuthorityFineNotice ($15k -> $30k -> $50k)
            var notice = orch.CurrentState.WorkEmergency.PendingAuthorityFine;
            Assert.NotNull(notice);
            Assert.Equal(expectedFines[offense], notice!.FineAmountUsd);
            Assert.Equal(offense + 1, notice.OffenseNumberIn30Days);
            Assert.Equal("OSHA Field Safety Compliance", notice.AgencyName);

            // Fine settled into cash balance
            double cashAfterSettlement = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
            Assert.True(cashBeforeViolation - cashAfterSettlement >= expectedFines[offense] - 500.0,
                $"Expected ~${expectedFines[offense]:N0} OSHA fine deducted on offense #{offense + 1}, cash delta was ${cashBeforeViolation - cashAfterSettlement:N0}");

            // STRICTLY ZERO crew injury, ZERO LOTO breach emergency, ZERO fire/lockout/damage!
            Assert.DoesNotContain(windowEvents, e => e.EventType == "LOTO_BREACH_EMERGENCY");
            Assert.Equal(0, orch.CurrentState.WorkEmergency.InjuredCrewCount);
            var unit = orch.CurrentState.TurbineFleet.Turbines.Single(u => u.TurbineId == tid);
            Assert.False(unit.NacelleFireActive);
            Assert.False(unit.EmergencyStopLockout);
            Assert.False(unit.CatastrophicFailure);

            // Acknowledge modal before next test offense
            orch.EnqueueCommand(new CommandEnvelope(
                $"ack-fine-{offense + 1}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null,
                CommandType.ACKNOWLEDGE_AUTHORITY_FINE, new Dictionary<string, string>()));
            await orch.StepTickAsync();
        }

        Assert.Equal(3, orch.CurrentState.WorkEmergency.OshaProceduralViolationDays?.Count);
    }

    [Fact]
    public void CatalogMetadata_MajorOverhaulsScaleStagingAndDemob_AndEmergencyRunsAtZeroPointSevenFiveDuration()
    {
        var catalog = DispatchCatalog.LoadDefault();
        var sensorSvc = DispatchCatalog.FindTemplate("pw-sensor-service", catalog)!;
        var gearboxSvc = DispatchCatalog.FindTemplate("pw-gearbox-oil-service", catalog)!;
        var overhaul = DispatchCatalog.FindTemplate("ec-major-drivetrain-overhaul", catalog)!;
        var patrol = DispatchCatalog.FindTemplate("pw-security-patrol", catalog)!;
        var sentry = DispatchCatalog.FindTemplate("pw-security-sentry", catalog)!;
        var drone = DispatchCatalog.FindTemplate("ec-blade-drone-inspect", catalog)!;

        // Declarative vehicle-exit and realistic duration verification
        Assert.True(sensorSvc.RequiresVehicleExit);
        Assert.Equal(60, sensorSvc.WorkDurationTicks);
        Assert.Equal(180, gearboxSvc.WorkDurationTicks);
        Assert.Equal(660, overhaul.WorkDurationTicks);
        Assert.Equal(2.5, overhaul.EffectiveStagingDelayMultiplier);

        Assert.False(patrol.RequiresVehicleExit);
        Assert.False(sentry.RequiresVehicleExit);
        Assert.False(drone.RequiresVehicleExit);
        Assert.Equal(0, patrol.EffectiveDemobilizationBaseMinutes);

        // 0.75x Emergency work duration scaling
        Assert.Equal(135, DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(gearboxSvc.WorkDurationTicks, DispatchPriority.EMERGENCY));
        Assert.Equal(495, DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(overhaul.WorkDurationTicks, DispatchPriority.EMERGENCY));
        Assert.Equal(180, DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(gearboxSvc.WorkDurationTicks, DispatchPriority.NORMAL));

        // Staging & Demob multiplier scales heavy crane overhauls significantly higher than standard jobs
        var stdMob = DispatchPricingPolicy.ComputeMobilizationBounds(DispatchResourceType.EXTERNAL_CONTRACTOR, DispatchPriority.NORMAL, 80.0, 1.0, false, 1.0);
        var heavyMob = DispatchPricingPolicy.ComputeMobilizationBounds(DispatchResourceType.EXTERNAL_CONTRACTOR, DispatchPriority.NORMAL, 80.0, 1.0, false, overhaul.EffectiveStagingDelayMultiplier);
        Assert.True(heavyMob.MinStagingMin > stdMob.MinStagingMin * 2);
        Assert.True(heavyMob.MaxStagingMin > stdMob.MaxStagingMin * 2);

        var stdDemob = DispatchPricingPolicy.ComputeDemobAndReturnBounds(DispatchResourceType.PLANT_WORKFORCE, true, 1.0, 12, 1.0);
        var heavyDemob = DispatchPricingPolicy.ComputeDemobAndReturnBounds(DispatchResourceType.EXTERNAL_CONTRACTOR, true, overhaul.EffectiveStagingDelayMultiplier, 15, 1.0);
        var vehDemob = DispatchPricingPolicy.ComputeDemobAndReturnBounds(DispatchResourceType.PLANT_WORKFORCE, false, 1.0, 0, 1.0);

        Assert.InRange(stdDemob.MinDemobMin, 10, 15);
        Assert.InRange(stdDemob.MaxDemobMin, 10, 15);
        Assert.True(heavyDemob.MinDemobMin >= 30);
        Assert.Equal(0, vehDemob.MinDemobMin);
        Assert.Equal(0, vehDemob.MaxDemobMin);
        Assert.InRange(vehDemob.MinReturnMin, 10, 20);
    }
}
