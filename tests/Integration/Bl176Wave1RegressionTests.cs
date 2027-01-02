using System.IO.Compression;
using System.Text.Json;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class Bl176Wave1RegressionTests
{
    private static (LoadedMapBundle Bundle, SimulationWorldState World) LoadBaseWorld(string mapId = "texas-high-plains")
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        return (bundle, world);
    }

    private static IReadOnlyList<Contracts.Supervision.ISimulationEngine> CreateAllEngines(LoadedMapBundle bundle) =>
    [
        new WeatherSiteEngine(),
        new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map, bypassHoldPeriods: true),
        new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
        new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
        new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.MarketProfile)
    ];

    [Fact]
    public async Task Orchestrator_DeliversSkillLatentDefect_FromWorkEngineToChaosEngineAcrossTickBoundary()
    {
        var (bundle, baseWorld) = LoadBaseWorld();
        var t0 = baseWorld.TurbineFleet.Turbines[0];

        // Put a fatigued WIND_TECH_1 crew 1 tick away from completing a complex drivetrain job on LOTO'd TUR-001.
        var crew = baseWorld.WorkEmergency.CrewRoster!.First(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        var fatiguedCrew = crew with
        {
            ExperienceTier = CrewExperienceTier.WIND_TECH_1,
            FatiguePct = 5.0,
            Status = CrewOperationalStatus.WORKING,
            AssignedWorkOrderId = "WO-SKILL-1"
        };
        var activeWo = new WorkOrderRecord(
            WorkOrderId: "WO-SKILL-1",
            TargetEntityId: t0.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.IN_PROGRESS,
            RequiresLoto: true,
            RemainingWorkTicks: 1,
            EstimatedCostUsd: 4000.0,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            Priority: DispatchPriority.NORMAL,
            TemplateId: "pw-gearbox-bearing-overhaul",
            AssignedCrewId: fatiguedCrew.CrewId,
            AssignedCrewName: fatiguedCrew.DisplayName);

        var world = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select((t, idx) => idx == 0
                        ? t with { LotoLocked = true, BreakerClosed = false, OperationalState = TurbineOperationalState.LOTO_MAINTENANCE }
                        : t)
                    .ToArray()
            },
            WorkEmergency = baseWorld.WorkEmergency with
            {
                WorkOrders = [activeWo],
                ActiveWorkOrderCount = 1,
                CrewRoster = baseWorld.WorkEmergency.CrewRoster!
                    .Select(c => c.CrewId == crew.CrewId ? fatiguedCrew : c)
                    .ToArray()
            }
        };

        bool observedLatentDefectInChaos = false;
        for (ulong seed = 1UL; seed <= 60UL && !observedLatentDefectInChaos; seed++)
        {
            await using var orch = new SimulationOrchestrator(seed, 1, world, CreateAllEngines(bundle), enforceWallClockWatchdog: false);
            var tick1 = await orch.StepTickAsync();
            bool emittedSkillDefect = tick1.EmittedEvents.Any(static e => e.EventType == "INTERNAL_SKILL_LATENT_DEFECT");
            if (!emittedSkillDefect)
            {
                continue;
            }

            // Tick 2 runs CHAOS_ENGINE with the inbox event emitted by WORK_FLEET_EMERGENCY on Tick 1.
            var tick2 = await orch.StepTickAsync();
            var causes = tick2.WorldState.ChaosInternal.ActiveHiddenRootCauses ?? Array.Empty<ActiveHiddenRootCause>();
            observedLatentDefectInChaos = causes.Any(r =>
                string.Equals(r.TargetEntityId, t0.TurbineId, StringComparison.OrdinalIgnoreCase)
                && r.InstanceId.StartsWith("latent-defect:", StringComparison.OrdinalIgnoreCase));
        }

        Assert.True(observedLatentDefectInChaos, "Expected INTERNAL_SKILL_LATENT_DEFECT emitted by WorkFleetEmergencyEngine on Tick T to register in ChaosEngine on Tick T+1.");
    }

    [Fact]
    public async Task WildlifeStrikeFine_SurfacesPlayerVisibleWild301Alarm_WithoutChaosEngineSourceLeak()
    {
        var (bundle, baseWorld) = LoadBaseWorld();
        var seededWorld = baseWorld with
        {
            ChaosInternal = baseWorld.ChaosInternal with
            {
                HiddenProperties =
                [
                    new HiddenPropertyRecord("site-wide", "undiscovered_wildlife_strikes", HiddenPropertyKind.RATE_MODIFIER, NumericValue: 2.0),
                    new HiddenPropertyRecord("site-wide", "wildlife_discovery_timer", HiddenPropertyKind.COUNTDOWN_TIMER, TicksRemaining: 1)
                ]
            }
        };

        await using var orch = new SimulationOrchestrator(42001UL, 1, seededWorld, CreateAllEngines(bundle), enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        double cashBefore = session.CurrentSnapshot.PlantBessGrid.CashBalanceUsd;
        await session.StepOnceAsync();
        // Tick 1: ChaosEngine emits INTERNAL_WILDLIFE_STRIKE_DISCOVERED; Tick 2: WeatherSiteEngine emits WILD-301 & PlantBessGridEngine settles fine.
        var snap = await session.StepOnceAsync();

        Assert.Contains(snap.ActiveAlerts, static a =>
            a.AlarmCode == "WILD-301"
            && a.SourceEngine == EngineId.WEATHER_SITE
            && a.Visibility == EventVisibility.PLAYER_SCADA);
        Assert.DoesNotContain(snap.ActiveAlerts, static a => a.SourceEngine == EngineId.CHAOS_ENGINE);
        Assert.True(snap.PlantBessGrid.CashBalanceUsd <= cashBefore - 30_000.0);
    }

    [Fact]
    public async Task BearingCraneReplacement_ChecksCashBalance_AndSettlesCapexInPlantBessGrid()
    {
        var (bundle, baseWorld) = LoadBaseWorld();
        string tid = baseWorld.TurbineFleet.Turbines[0].TurbineId;
        var lotoWorld = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select((t, i) => i == 0
                        ? t with { LotoLocked = true, BreakerClosed = false, OperationalState = TurbineOperationalState.LOTO_MAINTENANCE }
                        : t)
                    .ToArray()
            },
            PlantBessGrid = baseWorld.PlantBessGrid with { CashBalanceUsd = 50_000.0 }
        };

        // 1. Insufficient cash ($50k < $95k Main Shaft Bearing) rejects cleanly.
        await using (var lowCashOrch = new SimulationOrchestrator(51001UL, 1, lotoWorld, CreateAllEngines(bundle), enforceWallClockWatchdog: false))
        {
            lowCashOrch.EnqueueCommand(new CommandEnvelope(
                "brg-low-cash", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, tid,
                CommandType.ORDER_TURBINE_BEARING_REPLACEMENT,
                new Dictionary<string, string> { ["bearingKind"] = "REPLACE_MAIN_BEARING" }));
            var rejReport = await lowCashOrch.StepTickAsync();
            Assert.Null(rejReport.WorldState.WorkEmergency.ActiveConstructionProject);
            Assert.Contains(rejReport.EmittedEvents, static e => e.AlarmCode == "EXP-201");
        }

        // 2. Sufficient cash ($500k) schedules project and deducts $95k CapEx on the very same tick.
        var fundedWorld = lotoWorld with
        {
            PlantBessGrid = lotoWorld.PlantBessGrid with { CashBalanceUsd = 500_000.0 }
        };
        await using var fundedOrch = new SimulationOrchestrator(51002UL, 1, fundedWorld, CreateAllEngines(bundle), enforceWallClockWatchdog: false);
        fundedOrch.EnqueueCommand(new CommandEnvelope(
            "brg-funded", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, tid,
            CommandType.ORDER_TURBINE_BEARING_REPLACEMENT,
            new Dictionary<string, string> { ["bearingKind"] = "REPLACE_MAIN_BEARING" }));
        var okReport = await fundedOrch.StepTickAsync();
        Assert.NotNull(okReport.WorldState.WorkEmergency.ActiveConstructionProject);
        Assert.Equal(95_000.0, okReport.WorldState.PlantBessGrid.TickCapexUsd, 1);
        Assert.True(okReport.WorldState.PlantBessGrid.CashBalanceUsd < 410_000.0);
    }

    [Fact]
    public async Task PlantWideWorkOrderOn48TurbineFleet_RetainsAll49ActiveOrdersWithoutTruncation()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world48 = ScenarioBuildoutHelper.CreateScaledWorld(
            bundle,
            new ScenarioBuildoutOptions(ScenarioBuildoutPreset.FULL_48_SCALE, TargetTurbineCount: 48, TargetSubstationTier: 4));

        await using var orch = new SimulationOrchestrator(61001UL, 1, world48, CreateAllEngines(bundle), enforceWallClockWatchdog: false);
        orch.EnqueueCommand(new CommandEnvelope(
            "pw-sweep-48", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE-WIDE",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-fleet-compliance-sweep",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));

        await orch.StepTickAsync();
        var r2 = await orch.StepTickAsync();
        var orders = r2.WorldState.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        var activeOrders = orders
            .Where(static o => o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED))
            .ToList();

        Assert.True(activeOrders.Count >= 49, $"Expected 1 Master + 48 child active orders (>=49), got {activeOrders.Count}.");

        var validIds = orders.Select(static o => o.WorkOrderId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var crew in r2.WorldState.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>())
        {
            if (!string.IsNullOrWhiteSpace(crew.AssignedWorkOrderId))
            {
                Assert.Contains(crew.AssignedWorkOrderId, validIds);
            }
        }
    }

    [Fact]
    public async Task PacsDoorHeldOpen_PersistsAcrossTicks_UntilRemoteRelockCommand()
    {
        var (_, baseWorld) = LoadBaseWorld();
        var wxEngine = new WeatherSiteEngine();

        var heldOpenEvent = TestEventFactory.Create(
            "pacs-open-1", 1, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
            "CREW_PACS_ACCESS", AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null,
            "Fatigued crew left gate open.",
            new Dictionary<string, string> { ["doorHeldOpen"] = "true" });

        var t1 = await wxEngine.ExecuteTickAsync(
            new Contracts.Supervision.EngineTickInput(2, 1, baseWorld, [], [heldOpenEvent], new Core.Rng.DeterministicRng(1UL, "wx", 2)),
            CancellationToken.None);
        var worldAfterOpen = t1.StatePatch!(baseWorld) with { Tick = 2 };
        Assert.Equal(SecuritySensorStatus.DOOR_HELD_OPEN, worldAfterOpen.WeatherSite.SafeSiteSecurity.ZoneStatuses[WeatherSensorIds.Gat1Pacs]);

        // Tick 3 with no events: DOOR_HELD_OPEN must persist (not self-erase).
        var t2 = await wxEngine.ExecuteTickAsync(
            new Contracts.Supervision.EngineTickInput(3, 1, worldAfterOpen, [], [], new Core.Rng.DeterministicRng(1UL, "wx", 3)),
            CancellationToken.None);
        var worldStillOpen = t2.StatePatch!(worldAfterOpen) with { Tick = 3 };
        Assert.Equal(SecuritySensorStatus.DOOR_HELD_OPEN, worldStillOpen.WeatherSite.SafeSiteSecurity.ZoneStatuses[WeatherSensorIds.Gat1Pacs]);

        // Tick 4 with RELOCK command: returns cleanly to ARMED.
        var relockCmd = new CommandEnvelope(
            "relock-gat1", 3, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, "GAT-001",
            CommandType.SET_PACS_ACCESS_CONTROL,
            new Dictionary<string, string>
            {
                ["controllerModuleId"] = WeatherControllerIds.Gat1PacsPnl,
                ["action"] = "RELOCK"
            });
        var t3 = await wxEngine.ExecuteTickAsync(
            new Contracts.Supervision.EngineTickInput(4, 1, worldStillOpen, [relockCmd], [], new Core.Rng.DeterministicRng(1UL, "wx", 4)),
            CancellationToken.None);
        var worldRelocked = t3.StatePatch!(worldStillOpen) with { Tick = 4 };
        Assert.Equal(SecuritySensorStatus.ARMED, worldRelocked.WeatherSite.SafeSiteSecurity.ZoneStatuses[WeatherSensorIds.Gat1Pacs]);
    }

    [Fact]
    public void DiagnosticBundleExporter_IncludesOptInActiveSaveSlotWithSaveJsonExtension()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"wp-bl176-diag-{Guid.NewGuid():N}", "WindPark");
        try
        {
            string savesDir = Path.Combine(tempRoot, "saves");
            string outDir = Path.Combine(tempRoot, "out");
            var repo = new SaveSlotRepository(savesDir);
            var (_, world) = LoadBaseWorld();
            var doc = new SaveGameDocument(
                SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
                SaveId: "slot_1",
                MapId: "texas-high-plains",
                SavedAtIso: "2026-12-30T00:00:00Z",
                MasterSeed: 99UL,
                CurrentTick: 12,
                State: world,
                HistorianSummary: new SaveHistorianSummary(120, 0));
            repo.SaveSlot("slot_1", doc);

            var res = DiagnosticBundleExporter.ExportBundle(new DiagnosticBundleOptions(
                UserDataRoot: tempRoot,
                OutputDirectory: outDir,
                IncludeActiveSaveSlot: true,
                SessionMetadata: new DiagnosticSessionMetadata("0.6.0", "texas-high-plains", "Texas", 99UL, 12, "slot_1")));

            Assert.True(res.Succeeded, res.ErrorMessage);
            using var zip = ZipFile.OpenRead(res.ZipFilePath!);
            Assert.NotNull(zip.GetEntry("saves/slot_1.save.json"));
            using var sysStream = zip.GetEntry("system-info.json")!.Open();
            using var jsonDoc = JsonDocument.Parse(sysStream);
            Assert.True(jsonDoc.RootElement.GetProperty("activeSaveSlotIncluded").GetBoolean());
        }
        finally
        {
            var parent = Directory.GetParent(tempRoot)?.FullName;
            if (parent is not null && Directory.Exists(parent))
            {
                Directory.Delete(parent, recursive: true);
            }
        }
    }

    [Fact]
    public void UpgradeCatalog_RecognizesAllSevenFactoryEquippedTurbineCapabilities()
    {
        var (bundle, world) = LoadBaseWorld();
        var unit = world.TurbineFleet.Turbines[0];
        var baseModel = bundle.TurbineModels.Values.First();
        var fullCaps = TurbineModelCapabilities.DefaultFor(DrivetrainArchetype.GEARED_FULL_CONVERTER) with
        {
            HasBladeHeaterSystem = true,
            HighWindRideThroughSupported = true,
            ReactivePowerCapability = ReactivePowerCapability.STOPPED_ROTOR_STATCOM,
            HasYawBackupBattery = true,
            HasOilDebrisMonitor = true,
            HasSpinnerLidarPack = true,
            HasHeatedSonicAnemometer = true
        };
        var model = baseModel with
        {
            Archetype = DrivetrainArchetype.GEARED_FULL_CONVERTER,
            Capabilities = fullCaps
        };

        string[] allSevenIds =
        [
            "BLADE_ANTI_ICE_RETROFIT",
            "HWRT_CONTROL_PACK",
            "STATCOM_REACTIVE_KIT",
            "YAW_BACKUP_BATTERY",
            "OIL_DEBRIS_CMS",
            "SPINNER_LIDAR_PACK",
            "HEATED_SONIC_ANEMOMETER"
        ];

        foreach (string id in allSevenIds)
        {
            var item = UpgradeCatalog.Find(id);
            Assert.NotNull(item);
            Assert.True(UpgradeCatalog.IsFactoryEquippedOnUnit(unit, model, item!), $"Expected '{id}' to be recognized as factory-equipped.");
        }

        string delta = fullCaps.BuildUpgradeDeltaSummary(TurbineModelCapabilities.DefaultFor(DrivetrainArchetype.GEARED_DFIG), 48, 52);
        Assert.Contains("+Spinner LiDAR", delta);
        Assert.Contains("+Heated Sonic Anemometer", delta);
    }

    [Fact]
    public void ActionButtonCatalog_CreateReceiptEvent_ProducesDeterministicEventIdsAcrossRuns()
    {
        var cmd = new CommandEnvelope(
            "cmd-det-42", 15, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>());

        var r1 = ActionButtonCatalog.CreateReceiptEvent(15, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED, "Parked.");
        var r2 = ActionButtonCatalog.CreateReceiptEvent(15, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED, "Parked.");
        Assert.Equal(r1.EventId, r2.EventId);
    }

    [Fact]
    public async Task OptimisticUnitEmergencyAlarm_AppearsAtT0_AndRollsBackCleanlyWhenRejectedOnSameTick()
    {
        var (bundle, baseWorld) = LoadBaseWorld();
        string tid = baseWorld.TurbineFleet.Turbines[0].TurbineId;
        var parkedWorld = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select((t, idx) => idx == 0
                        ? t with
                        {
                            ParkedByOperator = true,
                            BreakerClosed = false,
                            ActivePowerMw = 0.0,
                            OperationalState = TurbineOperationalState.STANDBY
                        }
                        : t)
                    .ToArray()
            }
        };

        await using var orch = new SimulationOrchestrator(71001UL, 1, parkedWorld, CreateAllEngines(bundle), enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        // Queue ENGAGE_TURBINE_LOTO first (snapshot still has LotoLocked == false until the tick executes),
        // then submit EMERGENCY_STOP_TURBINE on the same unit.
        Assert.True(session.SubmitCommand(new CommandEnvelope(
            "loto-first", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>())).IsValid);
        Assert.True(session.SubmitCommand(new CommandEnvelope(
            "estop-second", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>())).IsValid);

        // Optimistic t = 0 ms EMERG-401 alarm appears immediately before the tick runs.
        Assert.Contains(session.CurrentSnapshot.ActiveAlerts, a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == tid);

        // On ticks 1..3, LOTO engages (3-tick verification) and EMERGENCY_STOP_TURBINE is rejected -> optimistic EMERG-401 must roll back cleanly.
        var afterTick = await session.StepOnceAsync();
        Assert.DoesNotContain(afterTick.ActiveAlerts, a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == tid);
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Equal([$"{tid}-LOTO-SW"], session.GetSensorAlertCounts().Keys.ToArray());
    }

    [Fact]
    public async Task BuildSaveDocument_ConcurrentWithRapidSessionStepping_AlwaysCapturesConsistentTickState()
    {
        var (bundle, world) = LoadBaseWorld();
        await using var orch = new SimulationOrchestrator(71002UL, 1, world, CreateAllEngines(bundle), enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        using var cts = new CancellationTokenSource();
        var readerTask = Task.Run(() =>
        {
            var capturedTicks = new List<long>();
            while (!cts.Token.IsCancellationRequested)
            {
                var doc = session.BuildSaveDocument("slot-concurrent");
                Assert.Equal(doc.CurrentTick, doc.State.Tick);
                Assert.NotNull(doc.State.TurbineFleet.Turbines);
                Assert.NotEmpty(doc.State.TurbineFleet.Turbines);
                Assert.NotNull(doc.SessionBuffers);
                capturedTicks.Add(doc.CurrentTick);
            }
            return capturedTicks;
        });

        for (int i = 0; i < 35; i++)
        {
            await session.StepOnceAsync();
        }

        cts.Cancel();
        var ticks = await readerTask;
        Assert.NotEmpty(ticks);
        for (int i = 1; i < ticks.Count; i++)
        {
            Assert.True(ticks[i] >= ticks[i - 1], $"Captured save ticks must be monotonic ({ticks[i - 1]} -> {ticks[i]}).");
        }
    }
}
