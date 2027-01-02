using System.Text.Json;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class CrewBurnoutAndResignationTests
{
    private static SimulationWorldState LoadWorld(
        string mapId = "texas-high-plains",
        IReadOnlyDictionary<string, double>? burnoutOverrides = null,
        IReadOnlyList<string>? installedUpgrades = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(
            bundle,
            initialWindSpeedMps: 8.0,
            initialCrewBurnoutOverrides: burnoutOverrides);

        if (installedUpgrades is { Count: > 0 })
        {
            world = world with
            {
                PlantBessGrid = world.PlantBessGrid with
                {
                    InstalledPlantUpgrades = installedUpgrades
                }
            };
        }

        return world;
    }

    private static CrewUnitState GetPrimaryPlantCrew(SimulationWorldState world) =>
        world.WorkEmergency.CrewRoster!.First(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid);

    private static SimulationWorldState WithCrewState(
        SimulationWorldState world,
        string crewId,
        CrewOperationalStatus status,
        double staminaPct,
        double burnoutPct,
        int cooldownMin = 0,
        bool warningEmitted = false,
        int lastRollDay = 0,
        string? assignedWoId = null)
    {
        var updatedRoster = world.WorkEmergency.CrewRoster!
            .Select(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase)
                ? c with { Status = status, FatiguePct = staminaPct, CooldownTicksRemaining = cooldownMin, AssignedWorkOrderId = assignedWoId }
                : c)
            .ToList();
        var nextWorkInternal = world.SafeDomainInternal.SafeWorkEmergency.WithCrewBurnout(
            crewId,
            new CrewBurnoutInternalState(burnoutPct, warningEmitted, lastRollDay));
        return world with
        {
            WorkEmergency = world.WorkEmergency with { CrewRoster = updatedRoster },
            DomainInternal = world.SafeDomainInternal with { WorkEmergency = nextWorkInternal }
        };
    }

    [Fact]
    public async Task BurnoutGrowsUnderWork_AcceleratesBelow40PctStamina_AndRecoversOnStandbyAndCrewRest()
    {
        var baseWorld = LoadWorld();
        string crewId = GetPrimaryPlantCrew(baseWorld).CrewId;

        var restedWorking = WithCrewState(baseWorld, crewId, CrewOperationalStatus.WORKING, staminaPct: 90.0, burnoutPct: 20.0);
        var tiredWorking = WithCrewState(baseWorld, crewId, CrewOperationalStatus.WORKING, staminaPct: 30.0, burnoutPct: 20.0);
        var standby = WithCrewState(baseWorld, crewId, CrewOperationalStatus.NOMINAL, staminaPct: 90.0, burnoutPct: 50.0);
        var onRest = WithCrewState(baseWorld, crewId, CrewOperationalStatus.CREW_REST, staminaPct: 30.0, burnoutPct: 50.0, cooldownMin: 1440);

        double restedGain, tiredGain, standbyDrop, restDrop;

        await using (var orch = new SimulationOrchestrator(101UL, 60, restedWorking, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            restedGain = r.WorldState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewId).BurnoutPct - 20.0;
        }
        await using (var orch = new SimulationOrchestrator(101UL, 60, tiredWorking, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            tiredGain = r.WorldState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewId).BurnoutPct - 20.0;
        }
        await using (var orch = new SimulationOrchestrator(101UL, 60, standby, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            standbyDrop = 50.0 - r.WorldState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewId).BurnoutPct;
        }
        await using (var orch = new SimulationOrchestrator(101UL, 60, onRest, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            restDrop = 50.0 - r.WorldState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewId).BurnoutPct;
        }

        Assert.True(restedGain > 0.5, $"Expected positive work burnout gain, got {restedGain}");
        Assert.True(tiredGain > restedGain * 1.5, $"Expected <40% stamina to accelerate burnout (tired={tiredGain}, rested={restedGain})");
        Assert.True(standbyDrop > 0.1, $"Expected slow standby recovery, got {standbyDrop}");
        Assert.True(restDrop > standbyDrop * 4.0, $"Expected CREW_REST to recover strongly vs standby (rest={restDrop}, standby={standbyDrop})");
    }

    [Fact]
    public async Task OffshoreIsolationDrift_AndWorkforceUpgrades_ScaleBurnoutAndApplyCommissioningPulse()
    {
        var onshoreBase = LoadWorld("texas-high-plains");
        var offshoreBase = LoadWorld("virginia-atlantic-offshore");
        var offshoreRec = LoadWorld("virginia-atlantic-offshore", installedUpgrades:
        [
            "CREW_UTV_FLEET",
            "CREW_HYDRAULIC_TORQUE",
            "CREW_PPE_REST_TRAILER",
            "BAY_BREAKROOM_BUNKS",
            "BAY_CREW_REC_WELLNESS"
        ]);

        string crewOn = GetPrimaryPlantCrew(onshoreBase).CrewId;
        string crewOff = GetPrimaryPlantCrew(offshoreBase).CrewId;

        double onshoreEnd, offshoreEnd, offshoreRecEnd;

        await using (var orch = new SimulationOrchestrator(202UL, 60,
            WithCrewState(onshoreBase, crewOn, CrewOperationalStatus.WORKING, 80.0, 20.0),
            [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            onshoreEnd = r.WorldState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewOn).BurnoutPct;
        }

        await using (var orch = new SimulationOrchestrator(202UL, 60,
            WithCrewState(offshoreBase, crewOff, CrewOperationalStatus.WORKING, 80.0, 20.0),
            [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            offshoreEnd = r.WorldState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewOff).BurnoutPct;
        }

        await using (var orch = new SimulationOrchestrator(202UL, 60,
            WithCrewState(offshoreRec, crewOff, CrewOperationalStatus.WORKING, 80.0, 20.0),
            [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            offshoreRecEnd = r.WorldState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewOff).BurnoutPct;
        }

        Assert.True(offshoreEnd > onshoreEnd, $"Offshore should accumulate burnout faster than onshore ({offshoreEnd} vs {onshoreEnd})");
        Assert.True(offshoreRecEnd < offshoreEnd, $"BAY_CREW_REC_WELLNESS + workforce upgrades should reduce offshore burnout ({offshoreRecEnd} vs {offshoreEnd})");

        // Verify one-time morale relief pulse when BAY_CREW_REC_WELLNESS completes commissioning.
        var withProj = WithCrewState(onshoreBase, crewOn, CrewOperationalStatus.NOMINAL, 80.0, 70.0) with
        {
            WorkEmergency = onshoreBase.WorkEmergency with
            {
                ActivePlantUpgrades =
                [
                    new PlantUpgradeProjectRecord(
                        "UPGRD-BAY-REC", "BAY_CREW_REC_WELLNESS", "Crew Recreation Lounge",
                        "WORKFORCE_BAY", "BAY-001", 52_000.0, TicksRemaining: 30, TotalTicks: 2880,
                        UpgradeLotoGateKind.NONE, null)
                ]
            }
        };
        await using (var orch = new SimulationOrchestrator(203UL, 60, withProj, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            double afterPulse = r.WorldState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewOn).BurnoutPct;
            Assert.True(afterPulse <= 50.5, $"Expected ~20% relief pulse from 70% burnout on commissioning, got {afterPulse}");
        }
    }

    [Fact]
    public async Task AdvisoryCrew208_FiresOnceAt80Pct_WithHysteresis_AndZeroBurnoutLeakageInScadaSnapshot()
    {
        var baseWorld = LoadWorld();
        string crewId = GetPrimaryPlantCrew(baseWorld).CrewId;
        var world = WithCrewState(baseWorld, crewId, CrewOperationalStatus.WORKING, staminaPct: 50.0, burnoutPct: 79.8);

        await using var orch = new SimulationOrchestrator(303UL, 60, world, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false);
        var r1 = await orch.StepTickAsync();
        var r2 = await orch.StepTickAsync();

        var adv1 = Assert.Single(r1.EmittedEvents, e => e.EventType == "CREW_TIME_OFF_REQUESTED" && e.AlarmCode == "CREW-208");
        Assert.Equal(EventChannel.MESSAGE, adv1.Channel);
        Assert.NotNull(adv1.Message);
        Assert.Equal(MessageUrgency.PRIORITY, adv1.Message!.Urgency);
        Assert.DoesNotContain("%", adv1.Summary);
        Assert.DoesNotContain(r2.EmittedEvents, e => e.EventType == "CREW_TIME_OFF_REQUESTED");

        // Visibility Firewall: ScadaSnapshot JSON MUST NEVER contain hidden burnout fields or numeric values.
        var snap = ScadaSnapshotProjector.Project(r1.WorldState, r1.EmittedEvents, r1.SupervisionRecords);
        string snapJson = JsonSerializer.Serialize(snap);
        Assert.DoesNotContain("burnout", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lastResignationRollDay", snapJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HighBurnoutResignation_VacatesLastCrewSlot_RequeuesOrders_AllowsRehire_AndMigratesSaves()
    {
        var baseWorld = LoadWorld();
        var crew = GetPrimaryPlantCrew(baseWorld);
        string crewId = crew.CrewId;

        var activeWo = new WorkOrderRecord(
            WorkOrderId: "WO-PIN-001",
            TargetEntityId: "TUR-001",
            TargetSubsystem: WorkOrderSubsystem.YAW_TOWER_NACELLE,
            WorkType: WorkOrderType.PREVENTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.IN_PROGRESS,
            RequiresLoto: true,
            RemainingWorkTicks: 120,
            EstimatedCostUsd: 500,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            Priority: DispatchPriority.NORMAL,
            AssignedCrewId: crewId,
            AssignedCrewName: crew.DisplayName,
            AssignedUnitCallsign: crew.EffectiveUnitCode,
            RequestedCrewId: crewId);

        // Find a deterministic seed/day where burnout=99% triggers resignation on day 2.
        var lotoTurbine = baseWorld.TurbineFleet.Turbines[0] with
        {
            ParkedByOperator = true,
            BreakerClosed = false,
            LotoLocked = true,
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
            Telemetry = baseWorld.TurbineFleet.Turbines[0].SafeTelemetry with
            {
                RotorRpm = 0.0,
                PitchAngleDeg = 88.0,
                HoldingBrakeEngaged = true
            }
        };
        var startWorld = WithCrewState(baseWorld, crewId, CrewOperationalStatus.NOMINAL, staminaPct: 20.0, burnoutPct: 99.5, lastRollDay: 0, assignedWoId: activeWo.WorkOrderId) with
        {
            WeatherSite = baseWorld.WeatherSite with { DayNumber = 2 },
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines.Select((t, i) => i == 0 ? lotoTurbine : t).ToList()
            },
            WorkEmergency = baseWorld.WorkEmergency with
            {
                CrewRoster = baseWorld.WorkEmergency.CrewRoster!
                    .Select(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase)
                        ? c with { Status = CrewOperationalStatus.NOMINAL, FatiguePct = 20.0, AssignedWorkOrderId = activeWo.WorkOrderId }
                        : c)
                    .ToList(),
                WorkOrders = [activeWo]
            }
        };

        await using var orch = new SimulationOrchestrator(404UL, 1, startWorld, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false);
        TickExecutionReport? resignedReport = null;
        for (int day = 2; day <= 20; day++)
        {
            var r = await orch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.EventType == "CREW_RESIGNED"))
            {
                resignedReport = r;
                break;
            }
            // Advance day counter to trigger next daily roll if unlucky on first roll.
            var nextDay = r.WorldState.WeatherSite with { DayNumber = day + 1 };
            orch.EnqueueCommand(new CommandEnvelope($"noop-{day}", r.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, null, CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string>()));
            await using var stepOrch = new SimulationOrchestrator(404UL + (ulong)day, 1,
                r.WorldState with { WeatherSite = nextDay },
                [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false);
            var rd = await stepOrch.StepTickAsync();
            if (rd.EmittedEvents.Any(e => e.EventType == "CREW_RESIGNED"))
            {
                resignedReport = rd;
                break;
            }
        }

        Assert.NotNull(resignedReport);
        var ev = Assert.Single(resignedReport!.EmittedEvents, e => e.EventType == "CREW_RESIGNED" && e.AlarmCode == "CREW-209");
        Assert.Equal(AlarmSeverity.WARNING, ev.Severity);
        Assert.NotNull(resignedReport.WorldState.WorkEmergency.PendingCrewResignation);
        Assert.Contains("resigned due to low work satisfaction", resignedReport.WorldState.WorkEmergency.PendingCrewResignation!.Message);

        // Even the last remaining plant crew resigned cleanly!
        Assert.DoesNotContain(resignedReport.WorldState.WorkEmergency.CrewRoster!, c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(resignedReport.WorldState.WorkEmergency.CrewRoster!, c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid);

        // Active & pinned WO was cleanly unpinned and requeued.
        var wo = Assert.Single(resignedReport.WorldState.WorkEmergency.WorkOrders!, w => w.WorkOrderId == "WO-PIN-001");
        Assert.Equal(WorkOrderStatus.QUEUED, wo.Status);
        Assert.Null(wo.AssignedCrewId);
        Assert.Null(wo.RequestedCrewId);

        // Acknowledge notice & re-hire into vacated PLT-01 slot!
        var rehireWorld = resignedReport.WorldState with
        {
            PlantBessGrid = resignedReport.WorldState.PlantBessGrid with { CashBalanceUsd = 500_000.0 }
        };
        await using var rehireOrch = new SimulationOrchestrator(505UL, 1, rehireWorld, [new WorkFleetEmergencyEngine()], enforceWallClockWatchdog: false);
        rehireOrch.EnqueueCommand(new CommandEnvelope("ack-res", rehireWorld.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null, CommandType.ACKNOWLEDGE_CREW_RESIGNATION, new Dictionary<string, string>()));
        rehireOrch.EnqueueCommand(new CommandEnvelope("hire-1", rehireWorld.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null, CommandType.HIRE_PLANT_CREW, new Dictionary<string, string>()));
        var afterRehire = await rehireOrch.StepTickAsync();
        Assert.Null(afterRehire.WorldState.WorkEmergency.PendingCrewResignation);
        Assert.Contains(afterRehire.WorldState.WorkEmergency.CrewRoster!, c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && c.EffectiveUnitCode == "PLT-01");

        // Save/Load migration preserves burnout state cleanly.
        var saveDoc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "burnout-test",
            MapId: "texas-high-plains",
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 404UL,
            CurrentTick: startWorld.Tick,
            State: WithCrewState(baseWorld, crewId, CrewOperationalStatus.NOMINAL, 80.0, 62.5, warningEmitted: true, lastRollDay: 3),
            HistorianSummary: new SaveHistorianSummary(60, 0));
        var migrated = SaveGameMigrator.MigrateToCurrent(saveDoc);
        var restored = migrated.State.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crewId);
        Assert.Equal(62.5, restored.BurnoutPct);
        Assert.True(restored.BurnoutWarningEmitted);
        Assert.Equal(3, restored.LastResignationRollDay);
    }
}
