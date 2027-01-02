using System.Diagnostics;
using WindPark.Adapters.Session;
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
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// Functional integration tests for SimulationSessionHost RunLoopAsync safety,
/// StepOnceAsync vs. DebugJumpTicksAsync parity, auto-slowdown alert tiers,
/// multi-tick pause/resume transition integrity, and save/reload mid-emergency state.
/// </summary>
public sealed class SessionLoopAndFastForwardTests
{
    private static SimulationOrchestrator CreateFiveEngineOrchestrator(
        LoadedMapBundle bundle,
        SimulationWorldState world,
        ulong seed = 42070UL)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: bundle.Events.Values, wrenches: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task StepOnceAsync_And_DebugJumpTicksAsync_MaintainIdenticalAlarmDeduplicationAndKpiParity()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);

        await using var orchSingle = CreateFiveEngineOrchestrator(bundle, world);
        await using var hostSingle = new SimulationSessionHost(bundle.Map.DisplayName, orchSingle, bundle.Map.MapId, debugUiEnabled: true);

        await using var orchBatch = CreateFiveEngineOrchestrator(bundle, world);
        await using var hostBatch = new SimulationSessionHost(bundle.Map.DisplayName, orchBatch, bundle.Map.MapId, debugUiEnabled: true);

        hostSingle.SubmitCommand(new CommandEnvelope(
            "cmd-estop-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        hostBatch.SubmitCommand(new CommandEnvelope(
            "cmd-estop-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));

        for (int i = 0; i < 5; i++)
        {
            await hostSingle.StepOnceAsync();
        }
        await hostBatch.DebugJumpTicksAsync(5);

        Assert.Equal(hostSingle.CurrentSnapshot.Tick, hostBatch.CurrentSnapshot.Tick);
        Assert.Equal(
            hostSingle.CurrentSnapshot.ActiveAlerts.Count(a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001"),
            hostBatch.CurrentSnapshot.ActiveAlerts.Count(a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001"));
        Assert.Equal(1, hostBatch.CurrentSnapshot.ActiveAlerts.Count(a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001"));
        Assert.Equal(hostSingle.CurrentSnapshot.PlantKpis.CriticalAlarmCount, hostBatch.CurrentSnapshot.PlantKpis.CriticalAlarmCount);
        Assert.Equal(hostSingle.CurrentSnapshot.ActiveAlerts.Count, hostBatch.CurrentSnapshot.ActiveAlerts.Count);
    }

    [Fact]
    public async Task RunLoopAsync_StartsAt100x_StopsCleanlyOnPause_AndSurvivesRapidSpeedChurnAndDispose()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);

        await using var orch = CreateFiveEngineOrchestrator(bundle, world);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        session.SetSpeedMultiplier(100);
        session.Start();

        var sw = Stopwatch.StartNew();
        while (session.CurrentSnapshot.Tick < 2 && sw.ElapsedMilliseconds < 4000)
        {
            await Task.Delay(25);
        }
        Assert.True(session.CurrentSnapshot.Tick >= 2, $"Expected RunLoopAsync to advance >= 2 ticks at 100X, got {session.CurrentSnapshot.Tick}.");

        // Pause and allow any in-flight tick to settle, then verify zero ticks execute while paused.
        session.SetPaused(true);
        await Task.Delay(250);
        long tickWhilePaused = session.CurrentSnapshot.Tick;
        await Task.Delay(300);
        Assert.Equal(tickWhilePaused, session.CurrentSnapshot.Tick);

        // Rapid speed/pause churn must never throw SemaphoreFullException or deadlock on DisposeAsync.
        for (int i = 0; i < 15; i++)
        {
            session.SetSpeedMultiplier(100);
            session.SetPaused(true);
            session.SetSpeedMultiplier(50);
            session.SetSpeedMultiplier(1);
            session.SetPaused(true);
            session.SetSpeedMultiplier(0);
        }

        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AutoSlowdownFrom100xTo1x_FiresOnEmergenciesAndUserWarnings_ButSuppressedInStressTestMode()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);

        // 1. EMERG-401 drops 100X -> 1X immediately on SubmitCommand.
        await using (var orch = CreateFiveEngineOrchestrator(bundle, world))
        await using (var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId))
        {
            var triggers = new List<EventEnvelope>();
            session.SpeedAutoResetTo1x += triggers.Add;
            session.SetSpeedMultiplier(100);

            session.SubmitCommand(new CommandEnvelope(
                "slow-emerg-401", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));

            Assert.Equal(1, session.SpeedMultiplier);
            Assert.Contains(Assert.Single(triggers).AlarmCode, new[] { "EMERG-401" });
        }

        // 2. Custom WARNING user sensor alarm (USR-1) drops 100X -> 1X on StepOnceAsync.
        await using (var orch = CreateFiveEngineOrchestrator(bundle, world))
        await using (var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId))
        {
            var triggers = new List<EventEnvelope>();
            session.SpeedAutoResetTo1x += triggers.Add;
            string anySensorId = session.CurrentSnapshot.TurbineFleet.Turbines[0].Sensors![0].SensorId;
            session.AddUserAlarmRule(anySensorId, SensorAlarmComparisonOp.GREATER_OR_EQUAL, -9999.0, AlarmSeverity.WARNING, "Test warn");
            session.SetSpeedMultiplier(100);

            await session.StepOnceAsync();

            Assert.Equal(1, session.SpeedMultiplier);
            Assert.NotEmpty(triggers);
        }

        // 3. Stress-test mode (disableAutoSlowdownOnAlert: true) holds 100X across EMERG-400 and EMERG-401.
        await using (var orch = CreateFiveEngineOrchestrator(bundle, world))
        await using (var session = new SimulationSessionHost(
            bundle.Map.DisplayName, orch, bundle.Map.MapId, disableAutoSlowdownOnAlert: true))
        {
            var triggers = new List<EventEnvelope>();
            session.SpeedAutoResetTo1x += triggers.Add;
            session.SetSpeedMultiplier(100);

            session.SubmitCommand(new CommandEnvelope(
                "stress-emerg-401", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
            session.SubmitCommand(new CommandEnvelope(
                "stress-emerg-400", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
                CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));
            await session.StepOnceAsync();

            Assert.Equal(100, session.SpeedMultiplier);
            Assert.Empty(triggers);
        }
    }

    [Fact]
    public async Task MultiTickSequences_PauseAndResumeMidTransition_VisitIntermediatePhasesWithoutSkippingOrSticking()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);

        await using var orch = CreateFiveEngineOrchestrator(bundle, world);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        // 1. Turbine spin-down with pause/resume toggled between ticks.
        session.SubmitCommand(new CommandEnvelope(
            "seq-spindown", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));

        var seenSpinDownPhases = new List<TurbineTransitionPhase>();
        for (int i = 0; i < 20; i++)
        {
            session.SetPaused(true);
            session.SetPaused(false);
            var snap = await session.StepOnceAsync();
            var t1 = snap.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
            if (t1.TransitionPhase != TurbineTransitionPhase.NONE
                && (seenSpinDownPhases.Count == 0 || seenSpinDownPhases[^1] != t1.TransitionPhase))
            {
                seenSpinDownPhases.Add(t1.TransitionPhase);
            }
            if (t1.ParkedByOperator && t1.TransitionPhase == TurbineTransitionPhase.NONE && t1.SafeTelemetry.RotorRpm <= 0.5)
            {
                break;
            }
        }
        var finalT1 = session.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.NotEmpty(seenSpinDownPhases);
        Assert.True(finalT1.ParkedByOperator);
        Assert.Equal(TurbineTransitionPhase.NONE, finalT1.TransitionPhase);
        Assert.Equal(0, finalT1.TransitionTicksRemaining);

        // 2. Plant emergency 8-step isolation with pause/resume toggled between every tick.
        session.SubmitCommand(new CommandEnvelope(
            "seq-plant-emerg", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));

        var seenPlantPhases = new List<PlantEmergencyPhase>();
        for (int i = 0; i < 30; i++)
        {
            session.SetPaused(true);
            session.SetPaused(false);
            var snap = await session.StepOnceAsync();
            var phase = snap.PlantBessGrid.PlantEmergencyPhase;
            if (seenPlantPhases.Count == 0 || seenPlantPhases[^1] != phase)
            {
                seenPlantPhases.Add(phase);
            }
            if (phase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION)
            {
                break;
            }
        }

        Assert.Contains(PlantEmergencyPhase.STEP_4_BESS_IDLE, seenPlantPhases);
        Assert.Contains(PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN, seenPlantPhases);
        Assert.Contains(PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD, seenPlantPhases);
        Assert.Contains(PlantEmergencyPhase.STEP_7_NORMALIZE_CONTROLS, seenPlantPhases);
        Assert.Equal(PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION, session.CurrentSnapshot.PlantBessGrid.PlantEmergencyPhase);
    }

    [Fact]
    public async Task SaveAndReloadMidEmergency_PreservesLockoutAndRestoresEmerg401InActiveAlarms()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"windpark-emerg-save-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
            var repo = new SaveSlotRepository(tempRoot);

            string savedJson;
            await using (var orch = CreateFiveEngineOrchestrator(bundle, world))
            await using (var session = new SimulationSessionHost(
                bundle.Map.DisplayName, orch, bundle.Map.MapId, saveRepository: repo, activeSaveSlotId: "slot-1"))
            {
                session.SubmitCommand(new CommandEnvelope(
                    "save-estop-t1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                    CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
                await session.StepOnceAsync();
                Assert.True(session.SaveNow("slot-1"));
                savedJson = await File.ReadAllTextAsync(repo.GetSlotFilePath("slot-1"));
            }

            var deserialized = SaveGameSerializer.Deserialize(savedJson);
            Assert.NotNull(deserialized);
            var migrated = SaveGameMigrator.MigrateToCurrent(deserialized!);

            await using var reloadedOrch = CreateFiveEngineOrchestrator(bundle, migrated.State, seed: migrated.MasterSeed);
            await using var reloadedSession = new SimulationSessionHost(
                bundle.Map.DisplayName, reloadedOrch, migrated.MapId, restoredBuffers: migrated.SessionBuffers);

            var t1 = reloadedSession.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
            Assert.True(t1.EmergencyStopLockout);
            Assert.Single(reloadedSession.CurrentSnapshot.ActiveAlerts, a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001");

            // Confirming a new emergency on TUR-002 after reload raises EMERG-401 cleanly alongside TUR-001.
            reloadedSession.SubmitCommand(new CommandEnvelope(
                "reload-estop-t2", reloadedSession.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-002",
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
            Assert.Single(reloadedSession.CurrentSnapshot.ActiveAlerts, a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-002");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task HighWindUnitEmergency_EscalatesToFire902_InBothStepOnceAndDebugJumpModes()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 18.0);

        ulong fireSeed = 0;
        for (ulong candidate = 1; candidate <= 128; candidate++)
        {
            await using var probeOrch = CreateFiveEngineOrchestrator(bundle, baseWorld, seed: candidate);
            probeOrch.EnqueueCommand(new CommandEnvelope(
                "probe-estop", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
            var probeReport = await probeOrch.StepTickAsync();
            if (probeReport.EmittedEvents.Any(e => e.AlarmCode == "FIRE-902" && e.TargetEntityId == "TUR-001"))
            {
                fireSeed = candidate;
                break;
            }
        }
        Assert.True(fireSeed > 0, "Expected at least one deterministic seed in 1..128 to trigger FIRE-902 at 18 m/s.");

        foreach (bool useBatchJump in new[] { false, true })
        {
            await using var orch = CreateFiveEngineOrchestrator(bundle, baseWorld, seed: fireSeed);
            await using var session = new SimulationSessionHost(
                bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: true);

            session.SubmitCommand(new CommandEnvelope(
                $"hw-estop-{useBatchJump}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
            Assert.Single(session.CurrentSnapshot.ActiveAlerts, a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001");

            var snap = useBatchJump ? await session.DebugJumpTicksAsync(1) : await session.StepOnceAsync();
            var t1 = snap.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
            Assert.True(t1.NacelleFireActive);
            Assert.True(t1.EmergencyStopLockout);
            Assert.Contains(snap.ActiveAlerts, a => a.AlarmCode == "FIRE-902" && a.TargetEntityId == "TUR-001");
        }
    }

    [Fact]
    public async Task RunLoopAsync_RepeatedPauseAndResumeAt1x_PreservesRemainingIntervalWithoutSkippingTicks()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);

        await using var orch = CreateFiveEngineOrchestrator(bundle, world);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        session.SetSpeedMultiplier(1);
        session.Start();

        var sw = Stopwatch.StartNew();
        while (session.CurrentSnapshot.Tick < 1 && sw.ElapsedMilliseconds < 4000)
        {
            await Task.Delay(15);
        }

        long tickAfterInitial = session.CurrentSnapshot.Tick;
        Assert.Equal(1, tickAfterInitial);

        for (int i = 0; i < 5; i++)
        {
            session.SetPaused(true);
            await Task.Delay(30);
            session.SetPaused(false);
            await Task.Delay(40);
        }

        session.SetSpeedMultiplier(0);
        await Task.Delay(30);
        session.SetSpeedMultiplier(1);
        await Task.Delay(40);

        Assert.Equal(tickAfterInitial, session.CurrentSnapshot.Tick);

        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RunLoopAsync_SpeedUpAfterPause_StepsPromptlyWithoutStalling()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);

        await using var orch = CreateFiveEngineOrchestrator(bundle, world);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        session.SetSpeedMultiplier(1);
        session.Start();

        var sw = Stopwatch.StartNew();
        while (session.CurrentSnapshot.Tick < 1 && sw.ElapsedMilliseconds < 4000)
        {
            await Task.Delay(15);
        }
        Assert.True(session.CurrentSnapshot.Tick >= 1);

        session.SetPaused(true);
        await Task.Delay(150);
        session.SetSpeedMultiplier(100);

        sw.Restart();
        while (session.CurrentSnapshot.Tick < 3 && sw.ElapsedMilliseconds < 4000)
        {
            await Task.Delay(15);
        }
        Assert.True(session.CurrentSnapshot.Tick >= 3, $"Expected RunLoopAsync to advance >= 3 ticks after 100X resume, got {session.CurrentSnapshot.Tick}.");

        session.SetPaused(true);
        await Task.Delay(150);
        long tickWhilePaused = session.CurrentSnapshot.Tick;
        await Task.Delay(250);
        Assert.Equal(tickWhilePaused, session.CurrentSnapshot.Tick);

        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }
}
