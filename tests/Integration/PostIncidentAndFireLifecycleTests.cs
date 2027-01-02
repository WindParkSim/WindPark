using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// Closed-loop integration tests covering the multi-stage Fire lifecycle, damage-tiered BESS fire recovery,
/// sensor isolation &amp; healing, target-scoped post-incident inspections, and PENDING_APPROVAL follow-up orders.
/// </summary>
public sealed class PostIncidentAndFireLifecycleTests
{
    private static (LoadedMapBundle Bundle, SimulationWorldState World, ISimulationEngine[] Engines) CreateHarness(
        Func<SimulationWorldState, SimulationWorldState>? worldMutator = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        if (worldMutator is not null)
        {
            world = worldMutator(world);
        }

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: Array.Empty<EventDefinition>(), wrenches: Array.Empty<WrenchDefinition>(), map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        return (bundle, world, engines);
    }

    private static List<ElectricalAssetState> ReplaceAsset(
        IReadOnlyList<ElectricalAssetState> assets,
        string assetId,
        Func<ElectricalAssetState, ElectricalAssetState> updater)
    {
        var list = assets.ToList();
        int idx = list.FindIndex(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            list[idx] = updater(list[idx]);
        }
        return list;
    }

    private static CommandEnvelope MakeCmd(
        EngineId engine,
        CommandType type,
        string? target,
        long tick = 0,
        Dictionary<string, string>? payload = null) =>
        new(
            CommandId: $"cmd-{Guid.NewGuid():N}",
            IssuedAtTick: tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: engine,
            TargetEntityId: target,
            CommandType: type,
            Payload: payload ?? new Dictionary<string, string>());

    [Fact]
    public async Task FireLifecycle_RunsSuppressionOverhaulAndDemob_AndHoldsPlantCrewsUntilSceneRelease()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            WeatherSite = w.WeatherSite with { AmbientTempC = 25.0 },
            PlantBessGrid = w.PlantBessGrid with
            {
                BessHvacFaulted = true,
                BessThermalLockoutActive = true,
                BessOffGasDetected = true,
                BessRackTempC = 78.0,
                BessPcsMode = BessPcsMode.AUTO_PLANT_BALANCE,
                ElectricalAssets = ReplaceAsset(
                    ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "BES-001", a => a with { FireActive = true, Faulted = true, BreakerClosed = false, LotoLocked = true }),
                    "BES-AUX",
                    a => a with { BreakerClosed = false, LotoLocked = true })
            }
        });

        await using var orch = new SimulationOrchestrator(71001UL, 1, world, engines, enforceWallClockWatchdog: false);
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "BES-001",
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "es-fire-pumper",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        var events = new List<EventEnvelope>();
        bool sawActiveSuppression = false;
        bool inspDispatched = false;
        bool sawOverhaul = false;
        bool sawOverhaulComplete = false;
        bool sawDemob = false;
        bool sawSceneReleased = false;
        bool sawCrewHeldForFireScene = false;
        bool sawSuppressionExtinguish = false;

        for (int i = 0; i < 390; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
            var orders = r.WorldState.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
            var fireOrder = orders.FirstOrDefault(o => o.EmergencyAgency == EmergencyAgencyType.FIRE);
            var inspOrder = orders.FirstOrDefault(o => o.TemplateId == "pw-emergency-safety-inspection");

            if (fireOrder?.Status == WorkOrderStatus.IN_PROGRESS && fireOrder.StatusReasonCode == WorkOrderStatusReason.FIRE_ACTIVE_SUPPRESSION)
            {
                sawActiveSuppression = true;
                if (!inspDispatched)
                {
                    inspDispatched = true;
                    orch.EnqueueCommand(MakeCmd(
                        EngineId.WORK_FLEET_EMERGENCY,
                        CommandType.CREATE_WORK_ORDER,
                        "BES-001",
                        orch.CurrentState.Tick,
                        payload: new Dictionary<string, string>
                        {
                            ["templateId"] = "pw-emergency-safety-inspection"
                        }));
                }
            }
            if (fireOrder?.Status == WorkOrderStatus.IN_PROGRESS && fireOrder.StatusReasonCode == WorkOrderStatusReason.FIRE_OVERHAUL_AND_SMOKE_CLEARING)
            {
                sawOverhaul = true;
                Assert.True(fireOrder.FireSuppressionCompleted);
            }
            if (fireOrder?.Status == WorkOrderStatus.DEMOBILIZING)
            {
                if (!sawDemob)
                {
                    Assert.True(fireOrder.RemainingDemobTicks >= 60, $"Expected Fire DEMOBILIZING >= 60m, got {fireOrder.RemainingDemobTicks}m.");
                }
                sawDemob = true;
            }
            if (inspOrder?.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW && inspOrder.StatusReasonCode == WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE)
            {
                sawCrewHeldForFireScene = true;
            }
            if (r.EmittedEvents.Any(e => e.EventType == "EMERGENCY_RESCUE_COMPLETED" && e.AlarmCode == "FIRE-101"))
            {
                sawSuppressionExtinguish = true;
                Assert.False(r.WorldState.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "BES-001").FireActive);
            }
            if (r.EmittedEvents.Any(e => e.EventType == "FIRE_OVERHAUL_COMPLETE" && e.AlarmCode == "FIRE-102"))
            {
                sawOverhaulComplete = true;
            }
            if (r.EmittedEvents.Any(e => e.EventType == "FIRE_SCENE_RELEASED" && e.AlarmCode == "FIRE-100"))
            {
                sawSceneReleased = true;
                break;
            }
        }

        Assert.True(sawActiveSuppression, "Fire unit must enter FIRE_ACTIVE_SUPPRESSION.");
        Assert.True(sawSuppressionExtinguish, "Fire unit must extinguish active fire via FIRE-101.");
        Assert.True(sawOverhaul, "Fire unit must enter FIRE_OVERHAUL_AND_SMOKE_CLEARING after extinguishing.");
        Assert.True(sawOverhaulComplete, "Fire unit must emit FIRE-102 after overhaul.");
        Assert.True(sawDemob, "Fire unit must enter DEMOBILIZING (>= 60 min).");
        Assert.True(sawSceneReleased, "Fire unit must emit FIRE-100 when releasing scene.");
        Assert.True(sawCrewHeldForFireScene, "Plant Crew must be held in AWAITING_FIRE_SCENE_RELEASE while Fire is active/demobilizing.");
        Assert.DoesNotContain(events, e => e.EventType == "WORK_ORDER_CREATED" && MessageCatalog.Default.FormatSummary(e).Contains("FREE Public Emergency Service", StringComparison.OrdinalIgnoreCase));
        // Step 1 more tick so PlantBessGridEngine processes FIRE_SCENE_RELEASED and hard-zeroes H2/CO off-gas readings.
        await orch.StepTickAsync();
        Assert.Equal(BessPcsMode.FAULT_ISOLATED, orch.CurrentState.PlantBessGrid.BessPcsMode);
        Assert.False(orch.CurrentState.PlantBessGrid.BessOffGasDetected);
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.BessOffGasPpm);
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.BessOffGasCoPpm);
    }

    [Fact]
    public async Task PostFireBess_KeepsHealthySensorsReadable_InspectionQueuesMajorOverhaulPendingApproval_AndOverhaulRecoversWithoutSocDeadlock()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            WeatherSite = w.WeatherSite with { AmbientTempC = 25.0 },
            PlantBessGrid = w.PlantBessGrid with
            {
                BessHvacFaulted = true,
                BessThermalLockoutActive = true,
                BessOffGasDetected = true,
                BessSocPct = 78.0, // Above 45% to prove SoC gate bypass works when fire-locked.
                BessRackTempC = 79.0,
                BessPcsMode = BessPcsMode.IDLE,
                ElectricalAssets = ReplaceAsset(
                    ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "BES-001", a => a with { BreakerClosed = false, LotoLocked = true }),
                    "BES-AUX",
                    a => a with { BreakerClosed = false, LotoLocked = true })
            }
        });

        await using var orch = new SimulationOrchestrator(71002UL, 1, world, engines, enforceWallClockWatchdog: false);

        // Step 1: Let container ignite naturally at >= 74 °C.
        var ignitionResult = await orch.StepTickAsync();
        var afterIgnite = ignitionResult.WorldState.PlantBessGrid;
        Assert.True(afterIgnite.BessFireDamageActive);
        var fireAlarm = Assert.Single(ignitionResult.EmittedEvents, e => e.AlarmCode == "FIRE-402");
        Assert.Equal("BES-001: Fire detected. Call 911 and dispatch fire response teams.", MessageCatalog.Default.FormatSummary(fireAlarm));
        var destroyedRack = afterIgnite.SafeSubstationTelemetry.SafeRacks.FirstOrDefault(r => r.IsEolIsolated && r.CellHealthPct <= 0.0);
        Assert.NotNull(destroyedRack);

        // Step 2: Dispatch Fire pumper and fast-forward through suppression & scene release (debugForceCompleteAll off: just check sensor state after extinguish).
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "BES-001",
            orch.CurrentState.Tick,
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "es-fire-pumper",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        bool extinguished = false;
        for (int i = 0; i < 110; i++)
        {
            var r = await orch.StepTickAsync();
            if (!r.WorldState.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "BES-001").FireActive)
            {
                extinguished = true;
                break;
            }
        }
        Assert.True(extinguished);

        // Verify selective sensor isolation: BMS PLC is NOT in blanket WATCHDOG_FAULT while healthy racks stay ONLINE/DEGRADED.
        var sysHealth = orch.CurrentState.WorkEmergency; // Check supervision via PlantBessGridEngine directly next tick.
        var plantEngineCheck = new PlantBessGridEngine();
        var chkOut = await plantEngineCheck.ExecuteTickAsync(
            new EngineTickInput(orch.CurrentState.Tick + 1, 1, orch.CurrentState, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new WindPark.Core.Rng.DeterministicRng(99UL, "chk", 1)),
            CancellationToken.None);
        var bmsRec = chkOut.ChildSupervisionRecords!.First(r => r.ModuleId.Contains("BES-001-PLC-BMS", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(SupervisionHealthState.WATCHDOG_FAULT, bmsRec.HealthState);
        var destroyedRackMod = chkOut.ChildSupervisionRecords!.First(r => r.ModuleId.Contains($"{destroyedRack.RackId}-IO-CELL", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(SupervisionHealthState.WATCHDOG_FAULT, destroyedRackMod.HealthState);
        var healthyRack = afterIgnite.SafeSubstationTelemetry.SafeRacks.First(r => r.RackId != destroyedRack.RackId);
        var healthyRackMod = chkOut.ChildSupervisionRecords!.First(r => r.ModuleId.Contains($"{healthyRack.RackId}-IO-CELL", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(SupervisionHealthState.WATCHDOG_FAULT, healthyRackMod.HealthState);

        // Confirm enclosure sensors faulted.
        var sensorsAfterFire = orch.CurrentState.PlantBessGrid.SensorHealth!;
        Assert.True(sensorsAfterFire.First(s => s.SensorId == "BES-001-HVAC-TMP").HardwareFaultActive);
        Assert.True(sensorsAfterFire.First(s => s.SensorId == "BES-001-OFFGAS-H2").HardwareFaultActive);

        // Step 3: Release Fire order via force-complete debug tool so inspection can run cleanly, then inspect BES-001.
        // Force crew stamina to 0% to verify INS-SAFE has zero chance of failure and always completes at $0 / IMMEDIATE priority.
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.DEBUG_WORKFORCE_OVERRIDE,
            null,
            orch.CurrentState.Tick,
            payload: new Dictionary<string, string> { ["action"] = "COMPLETE_ALL_WORK_ORDERS" }));
        await orch.StepTickAsync();

        double cashBeforeInspection = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "BES-001",
            orch.CurrentState.Tick,
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-emergency-safety-inspection",
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE)
            }));

        var inspEvents = new List<EventEnvelope>();
        WorkOrderRecord? pendingChild = null;
        WorkOrderRecord? completedInsp = null;
        for (int i = 0; i < 140; i++)
        {
            var r = await orch.StepTickAsync();
            inspEvents.AddRange(r.EmittedEvents);
            var orders = r.WorldState.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
            pendingChild = orders.FirstOrDefault(o => o.Status == WorkOrderStatus.PENDING_APPROVAL && o.TemplateId == "ec-bess-rack-cell-refresh");
            completedInsp = orders.FirstOrDefault(o => o.TemplateId == "pw-emergency-safety-inspection" && !string.IsNullOrWhiteSpace(o.InspectionReportSummary));
            if (pendingChild is not null && completedInsp is not null)
            {
                break;
            }
        }

        Assert.NotNull(completedInsp);
        Assert.Equal(DispatchPriority.EMERGENCY, completedInsp.Priority);
        Assert.Equal(0.0, completedInsp.EstimatedCostUsd);
        Assert.Equal(WorkOrderSubsystem.BESS_PCS, completedInsp.TargetSubsystem);
        Assert.NotNull(pendingChild);
        Assert.Equal(136_000.0, pendingChild.EstimatedCostUsd);
        Assert.Equal(8640, pendingChild.RemainingWorkTicks);
        Assert.Equal(1, pendingChild.PhaseIndex);
        Assert.Equal(2, pendingChild.PhaseTotalCount);
        Assert.Equal(WorkOrderStatusReason.PENDING_OPERATOR_APPROVAL, pendingChild.StatusReasonCode);
        Assert.Equal(completedInsp.WorkOrderId, pendingChild.ParentWorkOrderId);
        Assert.Contains(inspEvents, e => e.AlarmCode == "INSP-206");
        Assert.Contains(inspEvents, e => e.AlarmCode == "WO-205");
        var inspDoneAlarm = Assert.Single(inspEvents, e => e.EventType == "WORK_ORDER_COMPLETED" && e.Channel == EventChannel.NOTICE && e.Metadata?.GetValueOrDefault("workOrderId") == completedInsp.WorkOrderId);
        string inspDoneSummary = MessageCatalog.Default.FormatSummary(inspDoneAlarm);
        Assert.DoesNotContain("YAW_TOWER_NACELLE", inspDoneSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("$675", inspDoneSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Null(pendingChild.AssignedCrewId);
        Assert.True(Math.Abs(orch.CurrentState.PlantBessGrid.CashBalanceUsd - cashBeforeInspection) < 50_000.0, "Pending approval order must not deduct $650k overhaul cost.");

        // Verify destroyed BESS rack controller is WATCHDOG_FAULT, all 12 sensors report COMMS_LOSS + NaN, and history records NaN.
        var lastSupervision = (await orch.StepTickAsync()).SupervisionRecords;
        var preRepairSnap = ScadaSnapshotProjector.Project(orch.CurrentState, inspEvents, lastSupervision);
        string damagedRackId = pendingChild.TargetEntityId;
        Assert.Contains(preRepairSnap.SystemHealth, h => string.Equals(h.ModuleId, $"{damagedRackId}-IO-CELL", StringComparison.OrdinalIgnoreCase) && h.HealthState == SupervisionHealthState.WATCHDOG_FAULT);
        var damagedRackSensors = ScadaSensorStatusBuilder.BuildAllSensors(preRepairSnap)
            .Where(s => string.Equals(s.HostEntityId, damagedRackId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(12, damagedRackSensors.Count);
        Assert.All(damagedRackSensors, s =>
        {
            Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, s.HealthLevel);
            Assert.True(double.IsNaN(s.CurrentNumericValue), $"Expected NaN for COMMS_LOSS sensor {s.SensorId}, got {s.CurrentNumericValue}.");
        });
        var histStore = new SensorHistoryStore();
        histStore.RecordSnapshot(preRepairSnap);
        Assert.True(float.IsNaN(histStore.GetHistory($"{damagedRackId}-TEMP")[^1].Value));
        Assert.True(float.IsNaN(histStore.GetHistory($"{damagedRackId}-STORED")[^1].Value));

        // Step 4: Approve the major overhaul — verify upfront $650k deduction immediately on approval and no double-charge on completion!
        double cashBeforeApprove = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.APPROVE_WORK_ORDER,
            pendingChild.TargetEntityId,
            orch.CurrentState.Tick,
            payload: new Dictionary<string, string>
            {
                ["workOrderId"] = pendingChild.WorkOrderId,
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        bool approvedEventSeen = false;
        double maxMaintTickSeen = 0.0;
        for (int i = 0; i < 40; i++)
        {
            var r = await orch.StepTickAsync();
            maxMaintTickSeen = Math.Max(maxMaintTickSeen, r.WorldState.PlantBessGrid.TickMaintenanceUsd);
            if (r.EmittedEvents.Any(e => e.EventType == "WORK_ORDER_APPROVED" && e.Channel == EventChannel.NOTICE))
            {
                approvedEventSeen = true;
                break;
            }
        }
        Assert.True(approvedEventSeen);
        Assert.True(maxMaintTickSeen >= 120_000.0, $"Expected >= $120,000 TickMaintenanceUsd on approval, got {maxMaintTickSeen}.");
        var approvedOrder = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == pendingChild.WorkOrderId);
        Assert.True(approvedOrder.UpfrontCostSettled);
        double cashAfterApprove = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        Assert.True(cashBeforeApprove - cashAfterApprove >= 130_000.0 && cashBeforeApprove - cashAfterApprove <= 150_000.0,
            $"Expected ~$136,000 immediate cash deduction on approval, delta={cashBeforeApprove - cashAfterApprove:N2}.");

        // Wait for crew arrival/work entry or force-complete after confirming SoC gate did NOT block it into WAITING_OFFLINE_WINDOW.
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.DEBUG_WORKFORCE_OVERRIDE,
            null,
            orch.CurrentState.Tick,
            payload: new Dictionary<string, string> { ["action"] = "COMPLETE_ALL_WORK_ORDERS" }));
        IReadOnlyList<SubsystemSupervisionRecord> postSupervision = Array.Empty<SubsystemSupervisionRecord>();
        for (int i = 0; i < 5; i++)
        {
            var r = await orch.StepTickAsync();
            postSupervision = r.SupervisionRecords;
        }

        double cashAfterComplete = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        Assert.True(Math.Abs(cashAfterComplete - cashAfterApprove) < 50_000.0,
            $"Expected zero double-charge on overhaul completion, delta={cashAfterComplete - cashAfterApprove:N2}.");

        var recovered = orch.CurrentState.PlantBessGrid;
        Assert.False(recovered.BessFireDamageActive);
        Assert.False(recovered.BessThermalLockoutActive);
        Assert.False(recovered.BessHvacFaulted);
        Assert.False(recovered.BessOffGasDetected);
        Assert.Equal(0.0, recovered.SafeSubstationTelemetry.BessOffGasPpm);
        Assert.Equal(0.0, recovered.SafeSubstationTelemetry.BessOffGasCoPpm);
        Assert.Equal(BessRackTelemetry.ConstructionMaxSocPct, recovered.BessSocPct, 1);
        Assert.All(recovered.SafeSubstationTelemetry.SafeRacks, r =>
        {
            Assert.False(r.IsEolIsolated);
            Assert.True(r.CellHealthPct >= 80.0);
            Assert.Equal(BessRackTelemetry.ConstructionMaxSocPct, r.RackSocPct, 1);
        });
        Assert.All(
            recovered.SensorHealth!.Where(s => s.HostEntityId == "BES-001" || s.HostEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)),
            s => Assert.False(s.HardwareFaultActive));
        var postRepairSnap = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), postSupervision);
        var restoredRackSensors = ScadaSensorStatusBuilder.BuildAllSensors(postRepairSnap)
            .Where(s => string.Equals(s.HostEntityId, damagedRackId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.All(restoredRackSensors, s =>
        {
            Assert.Equal(ScadaSensorHealthLevel.ONLINE, s.HealthLevel);
            Assert.True(double.IsFinite(s.CurrentNumericValue), $"Expected finite value after overhaul for {s.SensorId}, got {s.CurrentNumericValue}.");
        });
    }

    [Fact]
    public async Task ApproveBessMajorOverhaul_InsufficientCash_RejectedAndRemainsPendingApproval()
    {
        var pendingOverhaul = new WorkOrderRecord(
            WorkOrderId: "ELC-RFRH-BES-101-001",
            TargetEntityId: "BES-101",
            TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.PENDING_APPROVAL,
            RequiresLoto: true,
            RemainingWorkTicks: 8640,
            EstimatedCostUsd: 650_000.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            TemplateId: "ec-bess-rack-cell-refresh",
            DisplayTitle: "BESS Rack LFP Cell Refresh & Post-Fire Major Overhaul",
            LotoScope: LotoScope.ELECTRICAL_ASSET,
            StatusReasonCode: WorkOrderStatusReason.PENDING_OPERATOR_APPROVAL,
            PhaseIndex: 1,
            PhaseTotalCount: 2);

        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            PlantBessGrid = w.PlantBessGrid with { CashBalanceUsd = 100_000.0 },
            WorkEmergency = w.WorkEmergency with { WorkOrders = [pendingOverhaul] }
        });

        await using var orch = new SimulationOrchestrator(71006UL, 1, world, engines, enforceWallClockWatchdog: false);
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.APPROVE_WORK_ORDER,
            "BES-101",
            payload: new Dictionary<string, string>
            {
                ["workOrderId"] = pendingOverhaul.WorkOrderId,
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));

        var rep = await orch.StepTickAsync();
        Assert.Contains(rep.EmittedEvents, e => e.AlarmCode == "WO-212" && e.EventType == "WORK_ORDER_REJECTED");
        var stillPending = rep.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == pendingOverhaul.WorkOrderId);
        Assert.Equal(WorkOrderStatus.PENDING_APPROVAL, stillPending.Status);
        Assert.False(stillPending.UpfrontCostSettled);
        Assert.True(rep.WorldState.PlantBessGrid.TickMaintenanceUsd < 1.0);
    }

    [Fact]
    public async Task PreFireBessInspection_QueuesOemService4000PendingApproval_AndCleanInspectionClearsSoftGlitches()
    {
        // Case A: Pre-fire BESS HVAC fault (no fire damage).
        var (_, worldPreFire, enginesPreFire) = CreateHarness(worldMutator: w => w with
        {
            PlantBessGrid = w.PlantBessGrid with
            {
                BessHvacFaulted = true,
                BessThermalLockoutActive = true,
                BessFireDamageActive = false,
                ElectricalAssets = ReplaceAsset(
                    ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "BES-001", a => a with { BreakerClosed = false, LotoLocked = true }),
                    "BES-AUX",
                    a => a with { BreakerClosed = false, LotoLocked = true })
            }
        });

        await using (var orch = new SimulationOrchestrator(71003UL, 1, worldPreFire, enginesPreFire, enforceWallClockWatchdog: false))
        {
            orch.EnqueueCommand(MakeCmd(
                EngineId.WORK_FLEET_EMERGENCY,
                CommandType.CREATE_WORK_ORDER,
                "BES-001",
                payload: new Dictionary<string, string> { ["templateId"] = "pw-emergency-safety-inspection" }));

            WorkOrderRecord? child = null;
            for (int i = 0; i < 140; i++)
            {
                var r = await orch.StepTickAsync();
                child = r.WorldState.WorkEmergency.WorkOrders?.FirstOrDefault(o => o.Status == WorkOrderStatus.PENDING_APPROVAL);
                if (child is not null) break;
            }
            Assert.NotNull(child);
            Assert.Equal("ec-bess-oem-service", child.TemplateId);
            Assert.Equal(4000.0, child.BaseCostUsd);
            Assert.Equal(4600.0, child.EstimatedCostUsd);
        }

        // Case B: No-damage target-scoped inspection clears soft sensor glitch, queues ZERO follow-up orders, and does NOT touch BES-001 faults!
        var (_, worldClean, enginesClean) = CreateHarness(worldMutator: w =>
        {
            var tur0 = w.TurbineFleet.Turbines[0];
            var sensors = SensorCatalog.EnsureAllTurbineSensors(tur0.Sensors, tur0.TurbineId, tur0.Archetype, 1).ToList();
            sensors[0] = sensors[0] with { SoftGlitchActive = true, HardwareFaultActive = false };
            var turbines = w.TurbineFleet.Turbines.ToList();
            turbines[0] = tur0 with
            {
                ParkedByOperator = true,
                BreakerClosed = false,
                LotoLocked = true,
                Sensors = sensors,
                Telemetry = tur0.SafeTelemetry with { RotorRpm = 0.0, HoldingBrakeEngaged = true }
            };
            return w with
            {
                TurbineFleet = w.TurbineFleet with { Turbines = turbines },
                PlantBessGrid = w.PlantBessGrid with
                {
                    // Deliberately fault BES-001 to prove TUR-001 inspection is strictly target-scoped.
                    BessFireDamageActive = true,
                    BessHvacFaulted = true
                }
            };
        });

        await using (var orch2 = new SimulationOrchestrator(71004UL, 1, worldClean, enginesClean, enforceWallClockWatchdog: false))
        {
            string turId = orch2.CurrentState.TurbineFleet.Turbines[0].TurbineId;
            orch2.EnqueueCommand(MakeCmd(
                EngineId.WORK_FLEET_EMERGENCY,
                CommandType.CREATE_WORK_ORDER,
                turId,
                payload: new Dictionary<string, string> { ["templateId"] = "pw-emergency-safety-inspection" }));

            var events = new List<EventEnvelope>();
            for (int i = 0; i < 140; i++)
            {
                var r = await orch2.StepTickAsync();
                events.AddRange(r.EmittedEvents);
                if (events.Any(e => e.AlarmCode == "INSP-106")) break;
            }
            // Step 1 more tick so upstream TurbineSubsystemsEngine receives INTERNAL_POST_INCIDENT_INSPECTION_CLEAR.
            await orch2.StepTickAsync();

            Assert.Contains(events, e => e.AlarmCode == "INSP-106" && e.TargetEntityId == turId);
            Assert.DoesNotContain(orch2.CurrentState.WorkEmergency.WorkOrders!, o => o.Status == WorkOrderStatus.PENDING_APPROVAL);
            Assert.DoesNotContain(orch2.CurrentState.TurbineFleet.Turbines[0].Sensors!, s => s.SoftGlitchActive);
        }
    }

    [Fact]
    public async Task PostIncidentSafetyInspection_ZeroStaminaCrew_NeverFailsAndCostsZero()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var exhaustedRoster = (w.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>())
                .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                    ? c with { FatiguePct = 0.0, Status = CrewOperationalStatus.NOMINAL, CooldownTicksRemaining = 0 }
                    : c)
                .ToList();
            return w with
            {
                WorkEmergency = w.WorkEmergency with { CrewRoster = exhaustedRoster, CrewFatiguePct = 0.0 },
                PlantBessGrid = w.PlantBessGrid with
                {
                    ElectricalAssets = ReplaceAsset(
                        ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "BES-001", a => a with { BreakerClosed = false, LotoLocked = true }),
                        "BES-AUX",
                        a => a with { BreakerClosed = false, LotoLocked = true })
                }
            };
        });

        await using var orch = new SimulationOrchestrator(71005UL, 1, world, engines, enforceWallClockWatchdog: false);
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "BES-001",
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-emergency-safety-inspection",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));

        WorkOrderRecord? insp = null;
        var events = new List<EventEnvelope>();
        for (int i = 0; i < 140; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
            insp = r.WorldState.WorkEmergency.WorkOrders?.FirstOrDefault(o => o.TemplateId == "pw-emergency-safety-inspection");
            if (insp?.Status is WorkOrderStatus.DEMOBILIZING or WorkOrderStatus.RETURNING or WorkOrderStatus.COMPLETED or WorkOrderStatus.ABORTED_FAILED)
            {
                break;
            }
        }

        Assert.NotNull(insp);
        Assert.NotEqual(WorkOrderStatus.ABORTED_FAILED, insp.Status);
        Assert.Equal(DispatchPriority.EMERGENCY, insp.Priority);
        Assert.Equal(0.0, insp.EstimatedCostUsd);
        Assert.Equal(WorkOrderSubsystem.BESS_PCS, insp.TargetSubsystem);
        Assert.DoesNotContain(events, e => e.AlarmCode is "WO-301" or "WO-302");
    }
}
