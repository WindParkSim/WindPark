using System.Text.RegularExpressions;
using WindPark.Adapters.Catalog;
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

public sealed class ModularDispatchSystemTests
{
    [Fact]
    public void DispatchCatalog_LoadsExactLocalEmergencyRoster_StarterPlantCrew_AndSiteLocations()
    {
        var catalog = DispatchCatalog.LoadDefault();
        var roster = DispatchCatalog.CreateInitialCrewRoster(catalog);

        // 1 Starter Plant Crew (scalable up to MaxHireablePlantCrews = 5 on Tier 1 Nebraska baseline)
        Assert.Single(roster, c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        Assert.True(catalog.MaxHireablePlantCrews >= 5);

        // Local Police: 2 Squads, 1 K9, 1 Investigative
        Assert.Equal(2, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.POLICE_SQUAD));
        Assert.Equal(1, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.POLICE_K9));
        Assert.Equal(1, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.POLICE_INVESTIGATIVE));

        // Local Fire: 1 Wildfire, 1 Pumper, 1 Ladder, 1 High-Rise Aerial
        Assert.Equal(1, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.FIRE_WILDFIRE_TRUCK));
        Assert.Equal(1, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.FIRE_PUMPER_TRUCK));
        Assert.Equal(1, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.FIRE_LADDER_COMPANY));
        Assert.Equal(1, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.FIRE_HIGH_RISE_AERIAL));

        // Local EMS: 2 Ambulances
        Assert.Equal(2, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.EMS_AMBULANCE));

        // Local SAR: 1 High-Angle Harness, 1 Aerial Helicopter
        Assert.Equal(1, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.SAR_HIGH_ANGLE_HARNESS));
        Assert.Equal(1, roster.Count(c => c.EmergencyRole == EmergencyUnitRole.SAR_AERIAL_HELICOPTER));

        // Single Remote Emergency Services infinite mutual-aid pool
        Assert.Single(roster, c => c.IsRemoteMutualAid);

        // Verify oriented non-LOTO site locations vs LOTO electrical assets
        Assert.Contains(catalog.Locations, l => l.LocationId == "GAT-001" && !l.RequiresLoto);
        Assert.Contains(catalog.Locations, l => l.LocationId == "FNC-001" && !l.RequiresLoto);
        Assert.Contains(catalog.Locations, l => l.LocationId == "CLV-001" && !l.RequiresLoto);
        Assert.Contains(catalog.Locations, l => l.LocationId == "ADM-001" && !l.RequiresLoto);
        Assert.Contains(catalog.Locations, l => l.LocationId == "BES-001" && l.RequiresLoto && l.LotoScope == LotoScope.ELECTRICAL_ASSET);
        Assert.Contains(catalog.Locations, l => l.LocationId == "SUB-001" && l.RequiresLoto && l.LotoScope == LotoScope.ELECTRICAL_ASSET);
    }

    [Fact]
    public async Task ScheduledMaintenance_Enforces3DayLead_LowestCost_TwoHourHeadsUp_AndArrivalLotoWarning()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ];

        // 60 simulated minutes per tick -> 24 ticks per game day!
        await using var orch = new SimulationOrchestrator(42019UL, 60, initial, engines, enforceWallClockWatchdog: false);

        // Request scheduled maintenance with 1 day (below min 3 days) -> engine clamps to >= 3 days (4320 ticks) and applies 0.80x discount!
        orch.EnqueueCommand(new CommandEnvelope(
            "sched-gear", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE),
                ["scheduledLeadDays"] = "1"
            }));

        var r1 = await orch.StepTickAsync();
        var wo = Assert.Single(r1.WorldState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.SCHEDULED, wo.Status);
        Assert.Equal(1_300.0, wo.EstimatedCostUsd); // $1,625 * 0.80 (-75% reduced base)
        Assert.DoesNotContain(r1.EmittedEvents, e => e.AlarmCode == "LOTO-200"); // Does NOT ask for LOTO 3 days early!

        // Turbine stays online generating power during the 3-day scheduled wait!
        Assert.True(r1.WorldState.TurbineFleet.Turbines[0].ActivePowerMw > 0.0);

        // Step across 3 days (note: tick increments by 1 per StepTickAsync, scheduledArrivalTick is in ticks = 1 + 3*1440 = 4321).
        // Use a dedicated fast-step test with scheduledArrivalTick directly checked via tick progression!
        bool sawHeadsUp = false;
        bool sawArrivalLotoWarning = false;
        for (int t = 0; t < 4325; t++)
        {
            var r = await orch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode == "DISP-101")) sawHeadsUp = true;
            if (r.EmittedEvents.Any(e => e.AlarmCode == "LOTO-200"))
            {
                sawArrivalLotoWarning = true;
                break;
            }
        }

        Assert.True(sawHeadsUp, "Expected DISP-101 2-hour heads-up alert before scheduled crew arrival.");
        Assert.True(sawArrivalLotoWarning, "Expected LOTO-200 WARNING when scheduled crew arrives and unit is not yet LOTO'd.");
    }

    [Fact]
    public async Task EmergencyOverride_PreemptsWorkingCrew_AbortsJobWithPenalty_AndTriggersFatiguedLockout()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        // Put both TUR-001 and TUR-002 in LOTO so crews can work immediately.
        var t1Loto = baseWorld.TurbineFleet.Turbines[0] with { ParkedByOperator = true, LotoLocked = true, BreakerClosed = false, OperationalState = TurbineOperationalState.LOTO_MAINTENANCE };
        var t2Loto = baseWorld.TurbineFleet.Turbines[1] with { ParkedByOperator = true, LotoLocked = true, BreakerClosed = false, OperationalState = TurbineOperationalState.LOTO_MAINTENANCE };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1Loto, t2Loto] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Start a normal job on TUR-001 -> Plant Field Crew Alpha becomes WORKING!
        orch.EnqueueCommand(new CommandEnvelope(
            "job-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW)
            }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        var crewWorking = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, c => c.CrewId == "plant-crew-alpha");
        Assert.Equal(CrewOperationalStatus.WORKING, crewWorking.Status);

        double cashBeforeOverride = orch.CurrentState.PlantBessGrid.CashBalanceUsd;

        // 2. Dispatch EMERGENCY maintenance on TUR-002 -> preempts Crew Alpha, aborts TUR-001 job (ABORTED_FAILED + WO-301 penalty), leaves TUR-001 in LOTO!
        orch.EnqueueCommand(new CommandEnvelope(
            "emg-override", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-002",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-brake-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        var rOverride = await orch.StepTickAsync();
        var rSettled = await orch.StepTickAsync();

        Assert.Contains(rOverride.EmittedEvents, e => e.AlarmCode == "WO-301" && e.EventType == "WORK_ORDER_ABORTED_PENALTY");
        Assert.Contains(rOverride.WorldState.WorkEmergency.WorkOrders!, w => w.TargetEntityId == "TUR-001" && w.Status == WorkOrderStatus.ABORTED_FAILED);
        Assert.True(rOverride.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").LotoLocked, "Interrupted unit must remain safely in LOTO.");
        Assert.True(rSettled.WorldState.PlantBessGrid.CashBalanceUsd <= cashBeforeOverride - DispatchPricingPolicy.MinAbortedWorkPenaltyUsd, "Abort financial penalty should be deducted.");

        // 3. Push crew to CREW_REST lockout -> strictly locked out even from EMERGENCY dispatches until rest finishes!
        var tiredCrew = orch.CurrentState.WorkEmergency.CrewRoster!.Select(c =>
            c.CrewId == "plant-crew-alpha"
                ? c with { Status = CrewOperationalStatus.CREW_REST, FatiguePct = 16.0, CooldownTicksRemaining = 60, AssignedWorkOrderId = null }
                : c).ToList();

        var fatiguedWorld = initial with
        {
            WorkEmergency = orch.CurrentState.WorkEmergency with { CrewRoster = tiredCrew, WorkOrders = Array.Empty<WorkOrderRecord>() }
        };
        await using var orchFatigued = new SimulationOrchestrator(42019UL, 1, fatiguedWorld, engines, enforceWallClockWatchdog: false);

        orchFatigued.EnqueueCommand(new CommandEnvelope(
            "emg-blocked", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-002",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-brake-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        var rLocked = await orchFatigued.StepTickAsync();
        Assert.Contains(rLocked.EmittedEvents, e => e.AlarmCode == "CREW-201");
        var fatiguedStill = Assert.Single(rLocked.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == "plant-crew-alpha");
        Assert.Equal(CrewOperationalStatus.CREW_REST, fatiguedStill.Status);
    }

    [Fact]
    public async Task EmergencyServices_AssignNearestLocalFirst_OverflowToEscalatingRemote_AndFineOnRepeatNeedlessCalls()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // Dispatch 4 Police Squads simultaneously -> 1st = pol-squad-1 (5m), 2nd = pol-squad-2 (6m), 3rd = remote (20m), 4th = remote (30m)!
        for (int k = 1; k <= 4; k++)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                $"pol-{k}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
                CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string>
                {
                    ["templateId"] = "es-police-squad",
                    ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
                }));
        }

        var r1 = await orch.StepTickAsync();
        var orders = r1.WorldState.WorkEmergency.WorkOrders!;
        Assert.Equal(4, orders.Count);
        Assert.All(orders, o => Assert.Equal(0.0, o.EstimatedCostUsd)); // Public emergency services are always $0!
        Assert.Equal("pol-squad-1", orders[0].AssignedCrewId);
        Assert.Equal("pol-squad-2", orders[1].AssignedCrewId);
        Assert.Equal("remote-ems-pool", orders[2].AssignedCrewId);
        Assert.Equal("remote-ems-pool", orders[3].AssignedCrewId);
        // After 1 elapsed tick, initial 5m / 6m / 20m / 30m ETAs have ticked down by 1 minute (4 / 5 / 19 / 29)!
        Assert.InRange(orders[0].RemainingTravelTicks, 4, 6);
        Assert.InRange(orders[1].RemainingTravelTicks, 4, 6);
        Assert.Equal(19, orders[2].RemainingTravelTicks);
        Assert.Equal(29, orders[3].RemainingTravelTicks);

        // Advance 10 ticks so pol-squad-1 (5m) and pol-squad-2 (6m) arrive to NO emergency while remote (20m/30m) remain en route
        // -> 1st = AUTH-201 warning, 2nd = AUTH-401 $25,000 fine + PendingAuthorityFine popup!
        double cashBeforeFines = r1.WorldState.PlantBessGrid.CashBalanceUsd;
        bool sawFirstWarning = false;
        bool sawSecondFine = false;

        for (int t = 0; t < 10; t++)
        {
            var r = await orch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode == "AUTH-201" && e.Severity == AlarmSeverity.WARNING)) sawFirstWarning = true;
            if (r.EmittedEvents.Any(e => e.AlarmCode == "AUTH-401" && e.Severity == AlarmSeverity.CRITICAL)) sawSecondFine = true;
        }

        Assert.True(sawFirstWarning, "Expected 1st needless emergency dispatch to issue free AUTH-201 warning.");
        Assert.True(sawSecondFine, "Expected 2nd needless emergency dispatch within 30 days to levy serious AUTH-401 municipal fine.");
        Assert.NotNull(orch.CurrentState.WorkEmergency.PendingAuthorityFine);
        Assert.Equal(25_000.0, orch.CurrentState.WorkEmergency.PendingAuthorityFine!.FineAmountUsd);
        Assert.True(orch.CurrentState.PlantBessGrid.CashBalanceUsd <= cashBeforeFines - 24_000.0);

        // Acknowledging the fine modal clears PendingAuthorityFine!
        orch.EnqueueCommand(new CommandEnvelope(
            "ack-fine", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.ACKNOWLEDGE_AUTHORITY_FINE, new Dictionary<string, string>()));
        var rAck = await orch.StepTickAsync();
        Assert.Null(rAck.WorldState.WorkEmergency.PendingAuthorityFine);
    }

    [Fact]
    public async Task ElectricalAssetIsolationAndLoto_ControlsExport_AndBreachDuringBessWorkTriggersFire904()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Baseline export > 0 MW; isolating SUB-001 drops export to 0 MW, then restoring resumes export.
        var rBase = await orch.StepTickAsync();
        Assert.True(rBase.WorldState.PlantBessGrid.PoiExportMw > 0.0);

        orch.EnqueueCommand(new CommandEnvelope(
            "iso-sub", rBase.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        var rSubIso = await orch.StepTickAsync();
        Assert.Equal(0.0, rSubIso.WorldState.PlantBessGrid.PoiExportMw);

        orch.EnqueueCommand(new CommandEnvelope(
            "rest-sub", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        // Wait for turbines that tripped via GRID-209 load-rejection to finish SPINNING_DOWN_*, then restart them.
        for (int i = 0; i < 12; i++)
        {
            if (orch.CurrentState.TurbineFleet.Turbines.All(t => t.TransitionPhase == TurbineTransitionPhase.NONE)) break;
            await orch.StepTickAsync();
        }
        foreach (var t in orch.CurrentState.TurbineFleet.Turbines)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                $"rest-t-{t.TurbineId}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, t.TurbineId,
                CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        }
        TickExecutionReport? rSubRestored = null;
        for (int i = 0; i < 20; i++)
        {
            rSubRestored = await orch.StepTickAsync();
            if (rSubRestored.WorldState.PlantBessGrid.PoiExportMw > 0.0) break;
        }
        Assert.True(rSubRestored!.WorldState.PlantBessGrid.PoiExportMw > 0.0);

        // 2. Isolate & lock out BESS Battery Storage Yard + dedicated BES-AUX isolator under Electrical LOTO.
        orch.EnqueueCommand(new CommandEnvelope(
            "iso-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "iso-besaux", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "loto-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-besaux", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        var bessLocked = Assert.Single(orch.CurrentState.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "BES-001");
        Assert.True(bessLocked.LotoLocked);
        Assert.Equal(BessPcsMode.FAULT_ISOLATED, orch.CurrentState.PlantBessGrid.BessPcsMode);

        // 3. Dispatch BESS OEM crew -> enters IN_PROGRESS under Electrical LOTO -> careless removal triggers FIRE-904 BESS thermal runaway!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.BESS_PCS),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["resourceType"] = nameof(DispatchResourceType.EXTERNAL_CONTRACTOR)
            }));
        await orch.StepTickAsync(); // QUEUED -> LOTO_ISOLATION
        await orch.StepTickAsync(); // LOTO_ISOLATION -> IN_PROGRESS

        orch.EnqueueCommand(new CommandEnvelope(
            "breach-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync(); // Tick 1 of 3-tick electrical LOTO removal
        await orch.StepTickAsync(); // Tick 2 of 3-tick electrical LOTO removal
        await orch.StepTickAsync(); // Tick 3: PlantBessGrid removes LOTO
        var rBreach = await orch.StepTickAsync(); // Stage 3 WorkFleetEmergency detects LOTO removal while crew is inside -> emits FIRE-904
        var rDamage = await orch.StepTickAsync(); // Stage 3 PlantBessGrid applies FIRE-904 BESS thermal runaway damage & lockout

        var fireEvent = Assert.Single(rBreach.EmittedEvents, e => e.EventType == "LOTO_BREACH_EMERGENCY");
        Assert.Equal("FIRE-904", fireEvent.AlarmCode);
        var damagedBess = Assert.Single(rDamage.WorldState.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "BES-001");
        Assert.True(damagedBess.FireActive);
        Assert.True(damagedBess.EmergencyLockout);
    }

    [Fact]
    public void StandardizedIndustrialIdentifiers_EnforceTypeRoleLocationPatterns_AndRemoveLegacyT001()
    {
        var typeRegex = new Regex("^[A-Z]{3}$", RegexOptions.Compiled);
        var roleRegex = new Regex("^[A-Z]{4}$", RegexOptions.Compiled);
        var locationRegex = new Regex("^[A-Z]{3}-[0-9]{3}$", RegexOptions.Compiled);
        var prefixedDeviceRegex = new Regex("^[A-Z]{3}-[0-9]{3}-[A-Z0-9-]+$", RegexOptions.Compiled);

        var catalog = DispatchCatalog.LoadDefault();
        Assert.NotEmpty(catalog.DispatchTypes);

        // 1. Every dispatch template has a valid 3-letter WorkOrderTypeCode, 4-letter WorkOrderRoleCode, and coded dropdown display.
        foreach (var t in catalog.DispatchTypes)
        {
            Assert.Matches(typeRegex, t.EffectiveWorkOrderTypeCode);
            Assert.Matches(roleRegex, t.EffectiveWorkOrderRoleCode);
            Assert.StartsWith($"[{t.EffectiveWorkOrderTypeCode}-{t.EffectiveWorkOrderRoleCode}] ", t.CodedDisplayName);
        }

        // 2. Every turbine, location, sensor, and controller uses XXX-000 naming with zero legacy t-001 / T-001 IDs.
        var world = TestWorldFactory.Create();
        var locations = DispatchCatalog.BuildAllLocations(world.TurbineFleet.Turbines, catalog);
        Assert.NotEmpty(locations);
        foreach (var loc in locations)
        {
            Assert.Matches(locationRegex, loc.LocationId);
            Assert.StartsWith($"[{loc.LocationId}] ", loc.CodedDisplayName);
            Assert.False(Regex.IsMatch(loc.LocationId, "^T-[0-9]", RegexOptions.IgnoreCase));
        }

        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            Assert.Matches(locationRegex, t.TurbineId);
            Assert.StartsWith("TUR-", t.TurbineId, StringComparison.Ordinal);
        });

        var snapshot = ScadaSnapshotProjector.Project(
            world,
            Array.Empty<EventEnvelope>(),
            Array.Empty<SubsystemSupervisionRecord>());
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        Assert.NotEmpty(allSensors);
        foreach (var s in allSensors)
        {
            Assert.Matches(locationRegex, s.HostEntityId);
            Assert.Matches(prefixedDeviceRegex, s.SensorId);
            Assert.StartsWith($"{s.HostEntityId}-", s.SensorId, StringComparison.Ordinal);
            Assert.Matches(prefixedDeviceRegex, s.ControllerModuleId);
        }
    }

    [Fact]
    public async Task DispatchWorkOrderIds_FollowStandardizedTypeRoleLocationSequenceFormat()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42099UL, 1, initial, engines, enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "disp-sec-patrol", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "FNC-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "disp-mnt-gear", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE),
                ["scheduledLeadDays"] = "5"
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "disp-pol-k9", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "ADM-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string>
            {
                ["templateId"] = "es-police-k9",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        var res = await orch.StepTickAsync();
        var orders = res.WorldState.WorkEmergency.WorkOrders;
        Assert.NotNull(orders);
        Assert.Equal(3, orders!.Count);

        Assert.Contains(orders, o => o.WorkOrderId == "SEC-PTRL-FNC-001-001");
        Assert.Contains(orders, o => o.WorkOrderId == "MNT-GEAR-TUR-001-002");
        Assert.Contains(orders, o => o.WorkOrderId == "POL-KNIN-ADM-001-003");
    }

    [Fact]
    public async Task MandatoryCrewRest_Enforces24hUnavailability_5xStaminaRecovery_AndHoldsFull24hAt100Pct()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var catalog = DispatchCatalog.LoadDefault();
        var roster = DispatchCatalog.CreateInitialCrewRoster(catalog)
            .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? c with { FatiguePct = 40.0 } // 40% stamina
                : c)
            .ToList();
        var initial = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { CrewRoster = roster }
        };

        // Use 60 simulated minutes per tick so 24 hours = 24 ticks (fast deterministic integration check).
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new WorkFleetEmergencyEngine(catalog: catalog)
        ];

        await using var orch = new SimulationOrchestrator(42019UL, simulatedMinutesPerTick: 60, initial, engines, enforceWallClockWatchdog: false);
        var alpha = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        string originalStation = alpha.HomeStation;

        // 1. Order mandatory 24-hour CREW REST
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-crew-rest", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, alpha.CrewId,
            CommandType.ORDER_CREW_REST, new Dictionary<string, string> { ["crewId"] = alpha.CrewId }));
        var rOrder = await orch.StepTickAsync();

        var resting = Assert.Single(rOrder.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == alpha.CrewId);
        double staminaAtRestStart = resting.FatiguePct;
        Assert.Equal(CrewOperationalStatus.CREW_REST, resting.Status);
        Assert.Equal(WorkFleetEmergencyEngine.MandatoryCrewRestMinutes, resting.CooldownTicksRemaining);
        Assert.Equal(originalStation, resting.HomeStation); // HomeStation preserved!
        Assert.Contains(rOrder.EmittedEvents, e => e.AlarmCode == "CREW-103" && e.Severity == AlarmSeverity.INFO && MessageCatalog.Default.FormatSummary(e).Contains(alpha.DisplayName));

        // 2. Dispatching an EMERGENCY Plant Workforce task MUST NOT assign or override a crew on CREW REST!
        orch.EnqueueCommand(new CommandEnvelope(
            "emg-while-resting", rOrder.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        var rEmg = await orch.StepTickAsync();
        var stillResting = Assert.Single(rEmg.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == alpha.CrewId);
        Assert.Equal(CrewOperationalStatus.CREW_REST, stillResting.Status);
        Assert.Null(stillResting.AssignedWorkOrderId);
        Assert.Contains(rEmg.EmittedEvents, e => e.EventType == "CREW_FATIGUED_OR_UNAVAILABLE");

        // 3. Advance remaining 23 hours (total 24 hours elapsed since rest started) -> stamina recovers by EXACTLY +50.0% and crew returns to NOMINAL!
        var finalRestTick = rEmg;
        for (int h = 0; h < 23; h++)
        {
            finalRestTick = await orch.StepTickAsync();
        }

        var recovered = Assert.Single(finalRestTick.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == alpha.CrewId);
        Assert.Equal(CrewOperationalStatus.NOMINAL, recovered.Status);
        Assert.Equal(0, recovered.CooldownTicksRemaining);
        Assert.InRange(recovered.FatiguePct - staminaAtRestStart, 49.99, 50.01);
        Assert.Contains(finalRestTick.EmittedEvents, e => e.AlarmCode == "CREW-104" && e.Severity == AlarmSeverity.INFO && MessageCatalog.Default.FormatSummary(e).Contains(alpha.DisplayName));

        // 4. Now order another 24h CREW REST starting from ~90% stamina -> hits 100% rested early,
        //    yet MUST remain in CREW_REST until the entire 24-hour countdown finishes!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-crew-rest-high", finalRestTick.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, alpha.CrewId,
            CommandType.ORDER_CREW_REST, new Dictionary<string, string> { ["crewId"] = alpha.CrewId }));
        await orch.StepTickAsync(); // Enters CREW_REST (1440 min)

        // Advance 12 hours -> already at 100% rested, MUST still be in CREW_REST with 720 min remaining!
        for (int h = 0; h < 12; h++)
        {
            await orch.StepTickAsync();
        }
        var midHold = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, c => c.CrewId == alpha.CrewId);
        Assert.Equal(CrewOperationalStatus.CREW_REST, midHold.Status);
        Assert.Equal(100.0, midHold.FatiguePct);
        Assert.Equal(720, midHold.CooldownTicksRemaining);

        // Advance remaining 12 hours -> now exits CREW_REST back to NOMINAL!
        for (int h = 0; h < 12; h++)
        {
            await orch.StepTickAsync();
        }
        var afterFullHold = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, c => c.CrewId == alpha.CrewId);
        Assert.Equal(CrewOperationalStatus.NOMINAL, afterFullHold.Status);
        Assert.Equal(0, afterFullHold.CooldownTicksRemaining);
    }

    [Fact]
    public async Task AutomaticCrewRest_TriggersBelow10PctOnJobCompletion_EmitsInfoScadaAlertsOnStartAndReturnToStandby()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var catalog = DispatchCatalog.LoadDefault();
        // Start Plant Field Crew Alpha at 22% stamina so a NORMAL job (-18% drain) drops stamina to ~4% (< 10%) on completion!
        var roster = DispatchCatalog.CreateInitialCrewRoster(catalog)
            .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? c with { FatiguePct = 22.0 }
                : c)
            .ToList();
        var initial = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { CrewRoster = roster }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new WorkFleetEmergencyEngine(catalog: catalog)
        ];

        await using var orch = new SimulationOrchestrator(42019UL, simulatedMinutesPerTick: 1, initial, engines, enforceWallClockWatchdog: false);
        var alpha = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);

        // Dispatch a no-LOTO NORMAL patrol job (0-1h staging, 6 ticks duration) so Alpha completes it cleanly.
        orch.EnqueueCommand(new CommandEnvelope(
            "auto-rest-job", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "FNC-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));

        bool sawAutoRestInfoAlert = false;
        for (int t = 0; t < 120; t++)
        {
            var report = await orch.StepTickAsync();
            if (report.EmittedEvents.Any(e =>
                e.AlarmCode == "CREW-103"
                && e.Severity == AlarmSeverity.INFO
                && e.EventType == "CREW_REST_STARTED"
                && MessageCatalog.Default.FormatSummary(e).Contains(alpha.DisplayName)))
            {
                sawAutoRestInfoAlert = true;
                break;
            }
        }

        Assert.True(sawAutoRestInfoAlert, "Expected INFO SCADA alert CREW-103 naming the specific crew when automatic CREW REST starts below 10%.");
        var restingAlpha = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, c => c.CrewId == alpha.CrewId);
        Assert.Equal(CrewOperationalStatus.CREW_REST, restingAlpha.Status);
        Assert.True(restingAlpha.FatiguePct < 10.0);
        Assert.Equal(WorkFleetEmergencyEngine.MandatoryCrewRestMinutes, restingAlpha.CooldownTicksRemaining);

        // Advance 24 simulated hours (1440 1-minute ticks) -> verify INFO SCADA alert CREW-104 when crew returns to standby!
        bool sawReturnToStandbyAlert = false;
        for (int m = 0; m < WorkFleetEmergencyEngine.MandatoryCrewRestMinutes; m++)
        {
            var report = await orch.StepTickAsync();
            if (report.EmittedEvents.Any(e =>
                e.AlarmCode == "CREW-104"
                && e.Severity == AlarmSeverity.INFO
                && e.EventType == "CREW_REST_COMPLETED"
                && MessageCatalog.Default.FormatSummary(e).Contains(alpha.DisplayName)))
            {
                sawReturnToStandbyAlert = true;
            }
        }

        Assert.True(sawReturnToStandbyAlert, "Expected INFO SCADA alert CREW-104 naming the specific crew when returning to standby.");
        var backOnline = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, c => c.CrewId == alpha.CrewId);
        Assert.Equal(CrewOperationalStatus.NOMINAL, backOnline.Status);
        Assert.Equal(0, backOnline.CooldownTicksRemaining);
        Assert.InRange(backOnline.FatiguePct - restingAlpha.FatiguePct, 49.99, 50.01);
    }

    [Fact]
    public async Task StandbyStaminaRecovery_Recovers50PercentOver5Days_OneMinuteTicksNoRoundingStall()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var catalog = DispatchCatalog.LoadDefault();
        var roster = DispatchCatalog.CreateInitialCrewRoster(catalog)
            .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? c with { FatiguePct = 40.0 }
                : c)
            .ToList();
        var initial = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { CrewRoster = roster }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new WorkFleetEmergencyEngine(catalog: catalog)
        ];

        // Verify at 1-minute tick granularity over 5 full days (7200 ticks): 40% -> 90% (exact +50% recovered, no rounding stall!).
        await using var orch = new SimulationOrchestrator(42019UL, simulatedMinutesPerTick: 1, initial, engines, enforceWallClockWatchdog: false);
        for (int m = 0; m < 7200; m++)
        {
            await orch.StepTickAsync();
        }

        var alpha = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        Assert.Equal(CrewOperationalStatus.NOMINAL, alpha.Status);
        Assert.InRange(alpha.FatiguePct, 89.99, 90.01);
    }

    [Fact]
    public async Task ExternalContractor_RecoversAt2Point5xOnStandby_AndAutoEnters12hCrewRestAt10PctWith10xRecovery()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var catalog = DispatchCatalog.LoadDefault();
        // Start contractor-civil-1 at 40% stamina so we can verify 2.5x standby recovery (+50% over 2 days = 2880 min -> 90%).
        var roster = DispatchCatalog.CreateInitialCrewRoster(catalog)
            .Select(c => c.CrewId == "contractor-civil-1"
                ? c with { FatiguePct = 40.0 }
                : c)
            .ToList();
        var initial = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { CrewRoster = roster }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new WorkFleetEmergencyEngine(catalog: catalog)
        ];

        // 1. Verify automatic 2.5x standby recovery at 1-minute tick granularity over 2 days (2880 ticks): 40% -> 90% (+50.0% exact).
        await using var orchStandby = new SimulationOrchestrator(42019UL, simulatedMinutesPerTick: 1, initial, engines, enforceWallClockWatchdog: false);
        for (int m = 0; m < 2880; m++)
        {
            await orchStandby.StepTickAsync();
        }
        var civilRecovered = Assert.Single(orchStandby.CurrentState.WorkEmergency.CrewRoster!, c => c.CrewId == "contractor-civil-1");
        Assert.Equal(CrewOperationalStatus.NOMINAL, civilRecovered.Status);
        Assert.InRange(civilRecovered.FatiguePct, 89.99, 90.01);

        // 2. Start contractor-civil-1 at 26% stamina and dispatch an EMERGENCY civil repair job (-34% drain -> drops to 0% <= 10%)
        //    so it completes quickly and automatically enters 12-hour CREW_REST with CREW-103 INFO alert!
        var lowStaminaRoster = DispatchCatalog.CreateInitialCrewRoster(catalog)
            .Select(c => c.CrewId == "contractor-civil-1"
                ? c with { FatiguePct = 26.0 }
                : c)
            .ToList();
        var lowStaminaWorld = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { CrewRoster = lowStaminaRoster }
        };

        await using var orchRest = new SimulationOrchestrator(42019UL, simulatedMinutesPerTick: 1, lowStaminaWorld, engines, enforceWallClockWatchdog: false);
        orchRest.EnqueueCommand(new CommandEnvelope(
            "ec-civil-job", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "CLV-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "ec-civil-culvert-earthworks",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        bool sawAutoRestAlert = false;
        for (int t = 0; t < 600; t++)
        {
            var r = await orchRest.StepTickAsync();
            if (r.EmittedEvents.Any(e =>
                e.AlarmCode == "CREW-103"
                && e.Severity == AlarmSeverity.INFO
                && e.EventType == "CREW_REST_STARTED"
                && MessageCatalog.Default.FormatSummary(e).Contains("Civil Earthworks")))
            {
                sawAutoRestAlert = true;
                break;
            }
        }

        Assert.True(sawAutoRestAlert, "Expected INFO SCADA alert CREW-103 when external contractor enters automatic 12-hour CREW_REST at <= 10% stamina.");
        var restingCivil = Assert.Single(orchRest.CurrentState.WorkEmergency.CrewRoster!, c => c.CrewId == "contractor-civil-1");
        Assert.Equal(CrewOperationalStatus.CREW_REST, restingCivil.Status);
        Assert.True(restingCivil.FatiguePct <= 10.0);
        Assert.Equal(WorkFleetEmergencyEngine.ContractorCrewRestMinutes, restingCivil.CooldownTicksRemaining); // 720 min = 12h

        // 3. Contractor MUST NOT be assignable even for an EMERGENCY job while in 12h CREW_REST!
        orchRest.EnqueueCommand(new CommandEnvelope(
            "ec-civil-blocked", orchRest.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "CLV-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "ec-civil-culvert-earthworks",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        var rBlocked = await orchRest.StepTickAsync();
        var stillResting = Assert.Single(rBlocked.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == "contractor-civil-1");
        Assert.Equal(CrewOperationalStatus.CREW_REST, stillResting.Status);
        Assert.Null(stillResting.AssignedWorkOrderId);
        Assert.Contains(rBlocked.EmittedEvents, e => e.EventType == "CREW_FATIGUED_OR_UNAVAILABLE");

        // Cancel the blocked queued work order so we can verify clean return to NOMINAL standby upon rest completion.
        var queuedBlockedOrder = Assert.Single(rBlocked.WorldState.WorkEmergency.WorkOrders!, o => o.Status == WorkOrderStatus.QUEUED);
        orchRest.EnqueueCommand(new CommandEnvelope(
            "ec-civil-cancel-blocked", orchRest.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, queuedBlockedOrder.WorkOrderId,
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = queuedBlockedOrder.WorkOrderId }));

        // 4. Advance remaining 719 minutes (total 12 hours = 720 min) -> recovers +50.0% (10x baseline rate) and emits CREW-104 INFO alert!
        bool sawRestCompleteAlert = false;
        for (int m = 0; m < WorkFleetEmergencyEngine.ContractorCrewRestMinutes - 1; m++)
        {
            var r = await orchRest.StepTickAsync();
            if (r.EmittedEvents.Any(e =>
                e.AlarmCode == "CREW-104"
                && e.Severity == AlarmSeverity.INFO
                && e.EventType == "CREW_REST_COMPLETED"
                && MessageCatalog.Default.FormatSummary(e).Contains("Civil Earthworks")))
            {
                sawRestCompleteAlert = true;
            }
        }

        Assert.True(sawRestCompleteAlert, "Expected INFO SCADA alert CREW-104 when external contractor completes 12-hour CREW_REST and returns to standby.");
        var backOnline = Assert.Single(orchRest.CurrentState.WorkEmergency.CrewRoster!, c => c.CrewId == "contractor-civil-1");
        Assert.Equal(CrewOperationalStatus.NOMINAL, backOnline.Status);
        Assert.Equal(0, backOnline.CooldownTicksRemaining);
        Assert.InRange(backOnline.FatiguePct - restingCivil.FatiguePct, 49.99, 50.01);
    }

    [Fact]
    public async Task DispatchTimings_TwoStageStagingToEnRoute_BoundsAndExternalContractorMultiplier()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var baselineRoster = DispatchCatalog.CreateInitialCrewRoster(DispatchCatalog.LoadDefault())
            .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE ? c with { FatiguePct = 75.0 } : c)
            .ToList();
        var initial = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { CrewFatiguePct = 75.0, CrewRoster = baselineRoster }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42065UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Plant Workforce EMERGENCY: stages within 15 min, arrives on-site within 45 min total, transitions STAGING -> EN_ROUTE_STAGING!
        orch.EnqueueCommand(new CommandEnvelope(
            "plt-emg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        // 2. Plant Workforce NORMAL (baseline 75% stamina): stages within 2h (120m), on-site within 4h (240m)!
        orch.EnqueueCommand(new CommandEnvelope(
            "plt-norm", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-brake-service",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));
        // 3. External Contractor NORMAL (~1.5x of Plant): stages <= 180m, total <= 360m!
        orch.EnqueueCommand(new CommandEnvelope(
            "ext-norm", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "CLV-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "ec-civil-culvert-earthworks",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));
        // 4. Scheduled job clamps to 2..7 days (9 -> 7 days)
        orch.EnqueueCommand(new CommandEnvelope(
            "plt-sched", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-nacelle-inspection",
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE),
                ["scheduledLeadDays"] = "9"
            }));

        var r1 = await orch.StepTickAsync();
        var orders = r1.WorldState.WorkEmergency.WorkOrders!;

        // Note: 1 tick has already elapsed during StepTickAsync(), so RemainingStagingTicks has decremented by 1!
        var pltEmg = orders.Single(o => o.TemplateId == "pw-gearbox-oil-service");
        Assert.Equal(WorkOrderStatus.STAGING, pltEmg.Status);
        Assert.InRange(pltEmg.RemainingStagingTicks, 4, 14);
        Assert.InRange(pltEmg.RemainingStagingTicks + pltEmg.RemainingTravelTicks, 14, 44);

        var pltNorm = orders.Single(o => o.TemplateId == "pw-brake-service");
        Assert.Equal(WorkOrderStatus.STAGING, pltNorm.Status);
        Assert.InRange(pltNorm.RemainingStagingTicks, 29, 119);
        Assert.InRange(pltNorm.RemainingStagingTicks + pltNorm.RemainingTravelTicks, 89, 239);

        var extNorm = orders.Single(o => o.TemplateId == "ec-civil-culvert-earthworks");
        Assert.Equal(WorkOrderStatus.STAGING, extNorm.Status);
        Assert.InRange(extNorm.RemainingStagingTicks, 44, 179);
        Assert.InRange(extNorm.RemainingStagingTicks + extNorm.RemainingTravelTicks, 134, 359);

        var pltSched = orders.Single(o => o.TemplateId == "pw-nacelle-inspection");
        Assert.Equal(WorkOrderStatus.SCHEDULED, pltSched.Status);
        Assert.Equal(7, pltSched.ScheduledLeadDays);

        // Advance past pltEmg's staging duration -> must cleanly enter EN_ROUTE_STAGING before arriving on site!
        int stageDuration = pltEmg.RemainingStagingTicks;
        for (int t = 0; t < stageDuration; t++) await orch.StepTickAsync();
        var pltEmgEnRoute = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == pltEmg.WorkOrderId);
        Assert.Equal(WorkOrderStatus.EN_ROUTE_STAGING, pltEmgEnRoute.Status);
        Assert.Equal(0, pltEmgEnRoute.RemainingStagingTicks);
        Assert.True(pltEmgEnRoute.RemainingTravelTicks > 0);
    }
}
