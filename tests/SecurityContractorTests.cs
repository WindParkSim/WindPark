using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class SecurityContractorTests
{
    private static SimulationOrchestrator CreateOrchestrator(ulong seed, SimulationWorldState world, LoadedMapBundle? bundle = null)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(),
            new WorkFleetEmergencyEngine(activeMap: bundle?.Map),
            new PlantBessGridEngine(
                economyProfile: bundle?.Map.EconomyProfile,
                marketProfile: bundle?.Map.SafeMarketProfile,
                mapMaxPads: bundle?.Map.MaxPads ?? 48,
                turbineModels: bundle?.TurbineModels,
                siteAccessMode: world.WeatherSite.SiteAccessMode)
        ];

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    private static string DataRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "data");
                if (Directory.Exists(Path.Combine(candidate, "maps"))) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate data directory.");
        }
    }

    [Fact]
    public void CatalogAndRouting_RegisterExt05_WithoutHijackingToCivilContractor()
    {
        var catalog = DispatchCatalog.LoadDefault();
        var roster = DispatchCatalog.CreateInitialCrewRoster(catalog);
        var ext05 = Assert.Single(roster, static c => CrewExperiencePolicy.IsSecurityContractor(c.CrewId));
        Assert.Equal("EXT-05", ext05.EffectiveUnitCode);
        Assert.Equal(DispatchResourceType.EXTERNAL_CONTRACTOR, ext05.ResourceType);
        Assert.Equal(25, ext05.BaseEtaMin);

        var patrol = DispatchCatalog.FindTemplate("ec-security-patrol", catalog);
        var sentry = DispatchCatalog.FindTemplate("ec-security-sentry", catalog);
        var testInsp = DispatchCatalog.FindTemplate("pw-security-test-inspection", catalog);
        Assert.NotNull(patrol);
        Assert.NotNull(sentry);
        Assert.NotNull(testInsp);
        Assert.True(sentry!.NonRecallable);
        Assert.Equal(180, sentry.WorkDurationTicks);
        Assert.Equal(60, patrol!.WorkDurationTicks);

        Assert.Equal(CrewExperiencePolicy.SecurityContractorCrewId, CrewExperiencePolicy.ResolveBestContractorCrewIdForTemplate(patrol));
        Assert.Equal(CrewExperiencePolicy.SecurityContractorCrewId, CrewExperiencePolicy.ResolveBestContractorCrewIdForTemplate(sentry));
        Assert.True(CrewExperiencePolicy.MatchesContractorForTemplate("contractor-security-1", patrol));
        Assert.True(CrewExperiencePolicy.MatchesContractorForTemplate("contractor-security-1", sentry));
        Assert.True(CrewExperiencePolicy.MatchesContractorForTemplate("contractor-security-1", testInsp!));
        Assert.False(CrewExperiencePolicy.MatchesContractorForTemplate("contractor-civil-1", patrol));
        Assert.False(CrewExperiencePolicy.MatchesContractorForTemplate("contractor-civil-1", sentry));
    }

    [Fact]
    public void SaveGameMigrator_BackfillsExt05_IdempotentlyOnLegacy080Save()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        var legacyRoster = (initial.WorkEmergency.CrewRoster ?? DispatchCatalog.CreateInitialCrewRoster())
            .Where(static c => !CrewExperiencePolicy.IsSecurityContractor(c.CrewId))
            .ToList();
        var legacyWorld = initial with { WorkEmergency = initial.WorkEmergency with { CrewRoster = legacyRoster } };

        var doc = new SaveGameDocument(
            SchemaVersion: "0.8.0",
            SaveId: "ext05-legacy-test",
            MapId: "texas-high-plains",
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: 123UL,
            CurrentTick: 10,
            State: legacyWorld,
            HistorianSummary: new SaveHistorianSummary(60, 0),
            MapTitle: "Texas",
            SimulatedMinutesPerTick: 1);

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        Assert.Contains(migrated.State.WorkEmergency.CrewRoster!, static c => c.CrewId == "contractor-security-1" && c.EffectiveUnitCode == "EXT-05");

        // Second pass must not duplicate EXT-05
        var migratedTwice = SaveGameMigrator.MigrateToCurrent(migrated);
        Assert.Equal(1, migratedTwice.State.WorkEmergency.CrewRoster!.Count(static c => c.CrewId == "contractor-security-1"));
    }

    [Fact]
    public async Task Ext05_PatrolAndSentry_RunIndependently_DeterIntruders_AndEnforce30MinTurnaround()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        double startingPlantStamina = (initial.WorkEmergency.CrewRoster ?? DispatchCatalog.CreateInitialCrewRoster())
            .First(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).FatiguePct;

        await using var orch = CreateOrchestrator(81801UL, initial);
        await using var session = new SimulationSessionHost("BL-180 Patrol+Sentry", orch, debugUiEnabled: true);

        // Dispatch ec-security-patrol to FNC-001
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-ext05-patrol",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "ec-security-patrol",
                ["dispatchPriority"] = "EMERGENCY"
            }));

        bool sawPatrolClear = false;
        bool sawExt05Turnaround = false;
        for (int i = 0; i < 160; i++)
        {
            var snap = await session.StepOnceAsync();
            if (snap.ActiveMessages.Any(static a => a.EventType == "SECURITY_PATROL_ALL_CLEAR" && a.AlarmCode == "SEC-104"))
            {
                sawPatrolClear = true;
            }
            var ext05 = snap.WorkEmergency.CrewRoster!.First(static c => c.CrewId == "contractor-security-1");
            if (sawPatrolClear && ext05.Status == CrewOperationalStatus.UNAVAILABLE && ext05.CooldownTicksRemaining is > 0 and <= 30)
            {
                sawExt05Turnaround = true;
                break;
            }
        }

        Assert.True(sawPatrolClear, "Expected EXT-05 patrol to emit SEC-104 all clear.");
        Assert.True(sawExt05Turnaround, "Expected EXT-05 to enter 30-min turnaround cooldown after patrol.");
        double plantStaminaAfter = session.CurrentSnapshot.WorkEmergency.CrewRoster!
            .First(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).FatiguePct;
        Assert.True(plantStaminaAfter >= startingPlantStamina - 0.1, "EXT-05 patrol must not drain plant crew stamina.");

        // Wait out turnaround, then station EXT-05 on ec-security-sentry at SUB-001
        await session.DebugJumpTicksAsync(35);

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-ext05-sentry",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "ec-security-sentry",
                ["dispatchPriority"] = "EMERGENCY"
            }));

        await session.StepOnceAsync();
        var sentryOrder = session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(static o => o.TemplateId == "ec-security-sentry");
        Assert.Equal("contractor-security-1", sentryOrder.RequestedCrewId);
        Assert.Equal(180, sentryOrder.RemainingWorkTicks);

        // Non-recallable cancel rejection check
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cancel-ext05-sentry",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: sentryOrder.WorkOrderId,
            CommandType: CommandType.CANCEL_WORK_ORDER,
            Payload: new Dictionary<string, string> { ["workOrderId"] = sentryOrder.WorkOrderId }));
        var afterCancel = await session.StepOnceAsync();
        Assert.Contains(afterCancel.ActiveAlerts, static a => a.EventType == "WORK_ORDER_CANCEL_REJECTED" && a.AlarmCode == "WO-202");

        bool sentryActive = false;
        for (int i = 0; i < 65; i++)
        {
            var snap = await session.StepOnceAsync();
            if ((snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>()).Any(static o =>
                o.TemplateId == "ec-security-sentry"
                && o.Status == WorkOrderStatus.IN_PROGRESS
                && o.AssignedCrewId == "contractor-security-1"))
            {
                sentryActive = true;
                break;
            }
        }
        Assert.True(sentryActive, "Expected EXT-05 ec-security-sentry to reach IN_PROGRESS at SUB-001.");

        // Inject an intrusion targeting SUB-001; active EXT-05 sentry must deter it!
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-intrude-ext05-sentry",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string>
            {
                ["action"] = "TRIGGER_INTRUSION",
                ["zoneId"] = "FNC-001",
                ["targetEntityId"] = "SUB-001",
                ["forcedOutcome"] = "VANDALISM"
            }));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Contains(session.CurrentSnapshot.ActiveAlerts, static a => a.EventType == "SENTRY_INTRUDER_DETERRED" && a.AlarmCode == "SEC-210");
        Assert.DoesNotContain(session.CurrentSnapshot.WeatherSite.SafeSiteSecurity.ActiveIncidents, static i => i.Unresolved);
    }

    [Fact]
    public async Task Ext05_ArmedIntruder_TriggersLockdownWithoutClearing_AndPoliceRemainsClearanceAuthority()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(81802UL, initial);
        await using var session = new SimulationSessionHost("BL-180 Armed Lockdown", orch, debugUiEnabled: true);

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-dbg-assault",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "ADM-001",
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string>
            {
                ["action"] = "TRIGGER_ARMED_ASSAULT",
                ["zoneId"] = "ADM-001",
                ["targetEntityId"] = "ADM-001"
            }));
        await session.StepOnceAsync();

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-ext05-armed-patrol",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "ADM-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "ec-security-patrol",
                ["dispatchPriority"] = "EMERGENCY"
            }));

        await session.DebugJumpTicksAsync(140);

        // Lockdown must STILL be active until 911 Police clear it!
        Assert.Contains(session.CurrentSnapshot.WeatherSite.SafeSiteSecurity.ActiveIncidents, static i => i.Unresolved && i.ShelterInPlaceActive);
        Assert.Contains(session.CurrentSnapshot.ActiveAlerts, static a => a.AlarmCode == "SEC-902");
    }

    [Fact]
    public async Task Ext05_OffshoreMap_AllowsOnshorePortAssets_AndRejectsSeaTargets()
    {
        var vaBundle = MapPresetLoader.LoadMap(DataRoot, "virginia-atlantic-offshore");
        var vaWorld = MapPresetLoader.CreateInitialWorld(vaBundle);
        await using var orch = CreateOrchestrator(81803UL, vaWorld, vaBundle);
        await using var session = new SimulationSessionHost("BL-180 Offshore Port Gate", orch, debugUiEnabled: true);

        // Offshore sea target must be rejected
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-ext05-tur-reject",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "ec-security-patrol",
                ["dispatchPriority"] = "NORMAL"
            }));
        var snap1 = await session.StepOnceAsync();
        Assert.Contains(snap1.ActiveAlerts, static a => a.EventType == "WORK_ORDER_REJECTED" && MessageCatalog.Default.FormatSummary(a).Contains("EXT-05"));

        // Onshore port target ADM-001 must succeed
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-ext05-adm-ok",
            IssuedAtTick: snap1.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "ADM-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "ec-security-patrol",
                ["dispatchPriority"] = "NORMAL"
            }));
        var snap2 = await session.StepOnceAsync();
        Assert.Contains(snap2.WorkEmergency.WorkOrders!, static o => o.TemplateId == "ec-security-patrol" && o.TargetEntityId == "ADM-001");
    }

    [Fact]
    public async Task Ext05_CanBeSelectedOnPwSecurityTestInspection_AndTriggersLiveOemTest()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(81804UL, initial);
        await using var session = new SimulationSessionHost("BL-180 Sensor Test", orch, debugUiEnabled: true);

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cmd-ext05-test-insp",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "ADM-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-test-inspection",
                ["requestedCrewId"] = "contractor-security-1",
                ["dispatchPriority"] = "EMERGENCY"
            }));

        bool sawReport = false;
        bool sawExt05Assigned = false;
        for (int i = 0; i < 180; i++)
        {
            var snap = await session.StepOnceAsync();
            if ((snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>()).Any(static o =>
                o.TemplateId == "pw-security-test-inspection"
                && o.AssignedCrewId == "contractor-security-1"))
            {
                sawExt05Assigned = true;
            }
            if (snap.ActiveAlerts.Any(static a => a.EventType == "SECURITY_TEST_INSPECTION_REPORT")
                || snap.ActiveMessages.Any(static a => a.EventType == "SECURITY_TEST_INSPECTION_REPORT"))
            {
                sawReport = true;
                break;
            }
        }

        Assert.True(sawExt05Assigned, "Expected EXT-05 to be assigned to pw-security-test-inspection.");
        Assert.True(sawReport, "Expected pw-security-test-inspection to complete with SECURITY_TEST_INSPECTION_REPORT.");
    }
}
