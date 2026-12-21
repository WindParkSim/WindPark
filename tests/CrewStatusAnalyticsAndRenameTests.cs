using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class CrewStatusAnalyticsAndRenameTests
{
    private static SimulationOrchestrator CreateOrchestrator(string mapId = "texas-high-plains", ulong seed = 87001UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var initial = MapPresetLoader.CreateInitialWorld(bundle);
        var engines = new ISimulationEngine[]
        {
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        };
        return new SimulationOrchestrator(seed, 1, initial, engines, enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task RenamePlantCrew_UpdatesCustomName_LocksUnitCode_RevertsOnBlank_AndRejectsContractorsAnd911()
    {
        var orch = CreateOrchestrator();

        // 1. Rename starter Plant Field Crew Alpha -> custom name (PLT-01 stays locked)
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "rename-alpha-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "plant-crew-alpha",
            CommandType: CommandType.RENAME_PLANT_CREW,
            Payload: new Dictionary<string, string>
            {
                ["crewId"] = "plant-crew-alpha",
                ["customName"] = "  Torque Wizards\t  "
            }));
        var r1 = await orch.StepTickAsync();

        var alpha = Assert.Single(r1.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == "plant-crew-alpha");
        Assert.Equal("PLT-01", alpha.EffectiveUnitCode);
        Assert.Equal("Torque Wizards", alpha.CustomName);
        Assert.Equal("Torque Wizards", alpha.EffectiveDisplayName);
        Assert.Equal("CREW PLT-01 // ", alpha.HeaderPrefix);
        Assert.Contains(r1.EmittedEvents, e => e.EventType == "PLANT_CREW_RENAMED" && e.AlarmCode == "CREW-105");

        // 2. Blank customName reverts to default DisplayName
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "rename-alpha-clear",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "plant-crew-alpha",
            CommandType: CommandType.RENAME_PLANT_CREW,
            Payload: new Dictionary<string, string>
            {
                ["crewId"] = "plant-crew-alpha",
                ["customName"] = "   "
            }));
        var r2 = await orch.StepTickAsync();

        var alphaReverted = Assert.Single(r2.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == "plant-crew-alpha");
        Assert.Null(alphaReverted.CustomName);
        Assert.Equal("Plant Field Crew Alpha", alphaReverted.EffectiveDisplayName);
        Assert.Equal("PLT-01", alphaReverted.EffectiveUnitCode);

        // 3. Attempting to rename External Contractor or 911 unit MUST be rejected cleanly
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "rename-cnt-rej",
            IssuedAtTick: 2,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "contractor-crane-1",
            CommandType: CommandType.RENAME_PLANT_CREW,
            Payload: new Dictionary<string, string>
            {
                ["crewId"] = "contractor-crane-1",
                ["customName"] = "Unauthorized Name"
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "rename-911-rej",
            IssuedAtTick: 2,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "pol-squad-1",
            CommandType: CommandType.RENAME_PLANT_CREW,
            Payload: new Dictionary<string, string>
            {
                ["crewId"] = "pol-squad-1",
                ["customName"] = "Unauthorized Police Name"
            }));
        var r3 = await orch.StepTickAsync();

        var crane = Assert.Single(r3.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == "contractor-crane-1");
        var police = Assert.Single(r3.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == "pol-squad-1");
        Assert.Null(crane.CustomName);
        Assert.Null(police.CustomName);
        Assert.Equal("EXT-01", crane.EffectiveUnitCode);
        Assert.Equal("PD-01", police.EffectiveUnitCode);
        Assert.Equal(2, r3.EmittedEvents.Count(e => e.EventType == "PLANT_CREW_RENAME_REJECTED" && e.AlarmCode == "CREW-208"));
    }

    [Fact]
    public async Task HirePlantCrew_AssignsSequentialUniquePltUnitCodes_WithoutDuplicatingPlt01()
    {
        var orch = CreateOrchestrator();
        for (int i = 0; i < 3; i++)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                CommandId: $"hire-seq-{i}",
                IssuedAtTick: i,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: null,
                CommandType: CommandType.HIRE_PLANT_CREW,
                Payload: new Dictionary<string, string>()));
            await orch.StepTickAsync();
        }

        var plantCrews = orch.CurrentState.WorkEmergency.CrewRoster!
            .Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
            .ToList();

        Assert.Equal(4, plantCrews.Count);
        var codes = plantCrews.Select(static c => c.EffectiveUnitCode).ToList();
        Assert.Equal(["PLT-01", "PLT-02", "PLT-03", "PLT-04"], codes);
        Assert.Equal("Plant Field Crew Bravo", plantCrews[1].DisplayName);
        Assert.Equal("Plant Field Crew Charlie", plantCrews[2].DisplayName);
        Assert.Equal("Plant Field Crew Delta", plantCrews[3].DisplayName);
    }

    [Fact]
    public void CrewAnalyticsStore_ComputesRolling7DayLoad_Caps50JobsPerCrew_AccruesSpendAndAuthorityFines()
    {
        var store = new CrewAnalyticsStore();
        var alpha = new CrewUnitState(
            CrewId: "plant-crew-alpha",
            DisplayName: "Plant Field Crew Alpha",
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            EmergencyAgency: EmergencyAgencyType.NONE,
            EmergencyRole: EmergencyUnitRole.NONE,
            HomeStation: "On-Site Maintenance Bay",
            BaseEtaMin: 10,
            IsRemoteMutualAid: false,
            WeatherWindLimitMps: 24.0,
            Status: CrewOperationalStatus.WORKING,
            FatiguePct: 80.0,
            UnitCode: "PLT-01");
        var bravo = alpha with
        {
            CrewId = "plant-crew-2",
            DisplayName = "Plant Field Crew Bravo",
            Status = CrewOperationalStatus.NOMINAL,
            UnitCode = "PLT-02"
        };

        // Day 1: 60 ticks (Alpha WORKING, Bravo NOMINAL => 50% plant load, 100% Alpha, 0% Bravo; Bravo accrues $145 payroll)
        var hireEvent = new EventEnvelope(
            EventId: "hire-bravo",
            Tick: 1,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "plant-crew-2",
            EventType: "PLANT_CREW_HIRED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-101",
            Summary: "Hired Bravo",
            Metadata: new Dictionary<string, string> { ["crewId"] = "plant-crew-2", ["costUsd"] = "35000" });

        var oshaEvent = new EventEnvelope(
            EventId: "osha-1",
            Tick: 2,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "OSHA_LOTO_PROCEDURAL_VIOLATION",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOTO-401",
            Summary: "OSHA LOTO fine",
            Metadata: new Dictionary<string, string> { ["costUsd"] = "15000" });

        var false911Event = new EventEnvelope(
            EventId: "fine-911",
            Tick: 3,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "GAT-001",
            EventType: "AUTHORITY_FALSE_DISPATCH_FINE",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "AUTH-401",
            Summary: "False 911 fine",
            Metadata: new Dictionary<string, string> { ["costUsd"] = "25000", ["crewId"] = "pol-squad-1" });

        var baseWork = new WorkEmergencyState("0.4.0", 1, 90.0, 1, 1, 0, CrewRoster: [alpha, bravo]);
        store.RecordTick(1, 60, 60, baseWork, [hireEvent, oshaEvent, false911Event]);

        var plantLoad = store.GetPlantCrewLoadSummary(1);
        Assert.Equal(50.0, plantLoad.Rolling7DayLoadPct);
        Assert.Equal(40_000.0, plantLoad.AuthorityFinesTotalUsd);

        var bravoPerf = store.GetCrewPerformanceSummary("plant-crew-2", 1);
        Assert.Equal(0.0, bravoPerf.Rolling7DayLoadPct);
        Assert.Equal(35_000.0, bravoPerf.Spend.OnboardingUsd);
        Assert.Equal(145.0, bravoPerf.Spend.ShiftPayrollUsd);

        var polPerf = store.GetCrewPerformanceSummary("pol-squad-1", 1);
        Assert.Equal(25_000.0, polPerf.Spend.FinesUsd);

        // Verify 50-job FIFO cap per crew
        for (int i = 1; i <= 55; i++)
        {
            var doneOrder = new WorkOrderRecord(
                WorkOrderId: $"WO-{i:D4}",
                TargetEntityId: "TUR-001",
                TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
                WorkType: WorkOrderType.CORRECTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.COMPLETED,
                RequiresLoto: true,
                RemainingWorkTicks: 0,
                EstimatedCostUsd: 1000.0,
                AssignedCrewId: "plant-crew-alpha",
                DisplayTitle: $"Job #{i}");
            store.RecordTick(1, 60 + i, 1, baseWork with { WorkOrders = [doneOrder] }, Array.Empty<EventEnvelope>());
        }

        var alphaPerf = store.GetCrewPerformanceSummary("plant-crew-alpha", 1);
        Assert.Equal(CrewAnalyticsStore.MaxJobHistoryPerCrew, alphaPerf.JobHistory.Count);
        Assert.Equal("WO-0055", alphaPerf.JobHistory[0].WorkOrderId);
        Assert.Equal("WO-0006", alphaPerf.JobHistory[^1].WorkOrderId);
        Assert.Equal(55_000.0, alphaPerf.Spend.WorkOrderSpendUsd);
    }

    [Fact]
    public void SaveGameMigrator_BackfillsUnitCodes_AndSanitizesCrewCustomNames_BackwardCompatibly()
    {
        var orch = CreateOrchestrator();
        var legacyRoster = orch.CurrentState.WorkEmergency.CrewRoster!
            .Select(c => c.CrewId switch
            {
                "plant-crew-alpha" => c with { UnitCode = null, CustomName = "  Alpha\tSquad  " },
                "contractor-crane-1" => c with { UnitCode = null, CustomName = "ShouldBeStripped" },
                _ => c with { UnitCode = null }
            })
            .ToList();

        var legacyDoc = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "legacy-test",
            MapId: "texas-high-plains",
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 12345UL,
            CurrentTick: 100,
            State: orch.CurrentState with { WorkEmergency = orch.CurrentState.WorkEmergency with { CrewRoster = legacyRoster } },
            HistorianSummary: new SaveHistorianSummary(60, 0),
            SessionBuffers: null);

        var migrated = SaveGameMigrator.MigrateToCurrent(legacyDoc);
        var migratedRoster = migrated.State.WorkEmergency.CrewRoster!;
        var alpha = Assert.Single(migratedRoster, c => c.CrewId == "plant-crew-alpha");
        var crane = Assert.Single(migratedRoster, c => c.CrewId == "contractor-crane-1");
        var mutual = Assert.Single(migratedRoster, c => c.CrewId == "remote-ems-pool");

        Assert.Equal("PLT-01", alpha.UnitCode);
        Assert.Equal("AlphaSquad", alpha.CustomName);
        Assert.Equal("EXT-01", crane.UnitCode);
        Assert.Null(crane.CustomName);
        Assert.Equal("MA-01", mutual.UnitCode);
        Assert.NotNull(migrated.SessionBuffers);
        Assert.Equal(0.0, migrated.SessionBuffers!.AuthorityFinesTotalUsd);
    }

    [Fact]
    public async Task SimulationSessionHost_CrewAnalytics_RoundTripsAcrossSaveAndLoad()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        await using var orch = CreateOrchestrator("texas-high-plains", 87055UL);
        await using var host1 = new SimulationSessionHost(bundle.Map.DisplayName, orch, mapId: bundle.Map.MapId);

        host1.SubmitCommand(new CommandEnvelope(
            CommandId: "hire-rt-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: null,
            CommandType: CommandType.HIRE_PLANT_CREW,
            Payload: new Dictionary<string, string>()));
        await host1.StepOnceAsync();
        await host1.StepOnceAsync();

        var saveDoc = host1.BuildSaveDocument("slot-1");
        Assert.NotNull(saveDoc.SessionBuffers);
        Assert.NotNull(saveDoc.SessionBuffers!.CrewDailyUtilization);
        Assert.NotEmpty(saveDoc.SessionBuffers.CrewDailyUtilization!);
        Assert.True(saveDoc.SessionBuffers.CrewSpendTotals!.ContainsKey("plant-crew-2"));

        await using var orch2 = new SimulationOrchestrator(
            saveDoc.MasterSeed,
            1,
            saveDoc.State,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine()
            ],
            enforceWallClockWatchdog: false);
        await using var host2 = new SimulationSessionHost(bundle.Map.DisplayName, orch2, mapId: bundle.Map.MapId, restoredBuffers: saveDoc.SessionBuffers);

        var restoredSpend = host2.GetCrewPerformanceSummary("plant-crew-2").Spend;
        Assert.Equal(35_000.0, restoredSpend.OnboardingUsd);
        Assert.True(restoredSpend.ShiftPayrollUsd > 0.0);
    }
}
