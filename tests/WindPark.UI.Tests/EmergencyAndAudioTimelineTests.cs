using System.IO;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// End-to-end session-to-ViewModel-to-audio timeline tests verifying frame-0 emergency alarms,
/// auto-slowdown from high speed, non-interruption across follow-up ticks and window closes,
/// high-wind FIRE-902 escalation, and mixed-fleet emergency burst coalescing.
/// Uses clean scripted ISimulationEngine doubles to preserve WindPark.UI's zero-engine dependency boundary;
/// real 5-engine event parity is covered in tests/Integration/SessionLoopAndFastForwardTests.cs.
/// </summary>
[Collection("WpfUi")]
public sealed class EmergencyAndAudioTimelineTests
{
    private sealed record PlayRecord(ScadaAudioPlaybackSlot Slot, string FilePath, double Volume01);

    private sealed class RecordingAudioBackend : IScadaAudioBackend
    {
        public List<PlayRecord> Plays { get; } = [];
        public List<ScadaAudioPlaybackSlot> Stops { get; } = [];

        public void Play(ScadaAudioPlaybackSlot slot, string wavFilePath, double volume01) =>
            Plays.Add(new PlayRecord(slot, wavFilePath, volume01));

        public void Stop(ScadaAudioPlaybackSlot slot) => Stops.Add(slot);
        public void StopAll() => Stops.Add(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        public void Dispose() { }
    }

    private sealed class ScriptedEmergencyTurbineEngine(bool igniteFireOnStop = false) : ISimulationEngine
    {
        public string ModuleId => "scripted-turbine";
        public EngineId EngineId => EngineId.TURBINE_SUBSYSTEMS;
        public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
        public int SimulatedLatencyTicks => 0;
        public TimeSpan WatchdogTimeout => TimeSpan.FromSeconds(5);

        public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
        {
            var events = new List<EventEnvelope>();
            var patches = new Dictionary<string, TurbineUnitState>(StringComparer.OrdinalIgnoreCase);

            foreach (var cmd in input.Commands.Where(c => c.CommandType == CommandType.EMERGENCY_STOP_TURBINE))
            {
                var cur = input.ReadOnlyWorld.TurbineFleet.Turbines.FirstOrDefault(t =>
                    string.Equals(t.TurbineId, cmd.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                if (cur is null || cur.LotoLocked || cur.EmergencyStopLockout) continue;

                if (igniteFireOnStop)
                {
                    patches[cur.TurbineId] = cur with
                    {
                        ParkedByOperator = true,
                        BreakerClosed = false,
                        ActivePowerMw = 0.0,
                        EmergencyStopLockout = true,
                        CatastrophicFailure = true,
                        NacelleFireActive = true
                    };
                    events.Add(TestEventFactory.Create(
                        $"fire-902-{cur.TurbineId}-t{input.Tick}", input.Tick, EngineId.TURBINE_SUBSYSTEMS, cur.TurbineId,
                        "EMERGENCY_STOP_NACELLE_FIRE", AlarmSeverity.EMERGENCY, EventVisibility.PLAYER_SCADA, "FIRE-902",
                        "Nacelle fire detected. Dispatch Emergency Services (Fire / 911)."));
                }
                else
                {
                    patches[cur.TurbineId] = cur with
                    {
                        ParkedByOperator = true,
                        BreakerClosed = false,
                        ActivePowerMw = 0.0,
                        EmergencyStopLockout = true
                    };
                    events.Add(TestEventFactory.Create(
                        $"estop-{cur.TurbineId}-t{input.Tick}", input.Tick, EngineId.TURBINE_SUBSYSTEMS, cur.TurbineId,
                        "TURBINE_EMERGENCY_STOP", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "BRAKE-201",
                        "E-Stop activated. Emergency braking engaged."));
                    events.Add(TestEventFactory.Create(
                        $"emerg-401-{cur.TurbineId}-t{input.Tick}", input.Tick, EngineId.TURBINE_SUBSYSTEMS, cur.TurbineId,
                        "TURBINE_EMERGENCY_STOP_LOCKOUT", AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "EMERG-401",
                        "Unit Emergency Stop safety lockout active."));
                }
            }

            return Task.FromResult(new EngineTickOutput(
                ModuleId: ModuleId,
                OwnerEngine: EngineId,
                ProducedAtTick: input.Tick,
                DeliverAtTick: input.Tick,
                StatePatch: patches.Count == 0 ? null : world => world with
                {
                    TurbineFleet = world.TurbineFleet with
                    {
                        Turbines = world.TurbineFleet.Turbines.Select(t => patches.TryGetValue(t.TurbineId, out var u) ? u : t).ToList()
                    }
                },
                EmittedEvents: events));
        }
    }

    private sealed class ScriptedPlantEmergencyEngine : ISimulationEngine
    {
        private static readonly (PlantEmergencyPhase Phase, string Code, AlarmSeverity Severity, string EventType, string Summary)[] Stages =
        [
            (PlantEmergencyPhase.STEP_4_BESS_IDLE, "EMERG-102", AlarmSeverity.INFO, "PLANT_EMERGENCY_BESS_IDLE", "BESS set to idle."),
            (PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN, "EMERG-101", AlarmSeverity.WARNING, "PLANT_EMERGENCY_TURBINES_PARKED", "All turbines parked."),
            (PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD, "EMERG-103", AlarmSeverity.WARNING, "PLANT_EMERGENCY_ELECTRICAL_ISOLATED", "Electrical stations isolated."),
            (PlantEmergencyPhase.STEP_7_NORMALIZE_CONTROLS, "EMERG-104", AlarmSeverity.INFO, "PLANT_EMERGENCY_FLEET_NORMALIZED", "Controls normalized."),
            (PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION, "EMERG-105", AlarmSeverity.INFO, "PLANT_EMERGENCY_SAFETY_INSPECTION_REQUIRED", "Safety inspection required.")
        ];

        private int _stageIdx;

        public string ModuleId => "scripted-plant-emerg";
        public EngineId EngineId => EngineId.PLANT_BESS_GRID;
        public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
        public int SimulatedLatencyTicks => 0;
        public TimeSpan WatchdogTimeout => TimeSpan.FromSeconds(5);

        public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
        {
            var events = new List<EventEnvelope>();
            bool? setActive = null;
            PlantEmergencyPhase? nextPhase = null;

            if (input.Commands.Any(c => c.CommandType == CommandType.PLANT_EMERGENCY_STOP) && !input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyActive)
            {
                setActive = true;
                nextPhase = PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION;
                events.Add(TestEventFactory.Create(
                    $"plant-emerg-t{input.Tick}", input.Tick, EngineId.PLANT_BESS_GRID, "SUB-001",
                    "PLANT_EMERGENCY_SHUTDOWN_INITIATED", AlarmSeverity.EMERGENCY, EventVisibility.PLAYER_SCADA, "EMERG-400",
                    "GENERAL ALARM: ALL CREWS EVACUATE TO SAFETY ZONES. IMMEDIATE PLANT ISOLATION AND SHUTDOWN."));
            }
            else if (input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyActive && _stageIdx < Stages.Length)
            {
                var st = Stages[_stageIdx++];
                nextPhase = st.Phase;
                events.Add(TestEventFactory.Create(
                    $"plant-emerg-stage-{st.Code}-t{input.Tick}", input.Tick, EngineId.PLANT_BESS_GRID, "SUB-001",
                    st.EventType, st.Severity, EventVisibility.PLAYER_SCADA, st.Code, st.Summary));
            }

            return Task.FromResult(new EngineTickOutput(
                ModuleId: ModuleId,
                OwnerEngine: EngineId,
                ProducedAtTick: input.Tick,
                DeliverAtTick: input.Tick,
                StatePatch: nextPhase is null ? null : world => world with
                {
                    PlantBessGrid = world.PlantBessGrid with
                    {
                        PlantEmergencyActive = setActive ?? world.PlantBessGrid.PlantEmergencyActive,
                        PlantEmergencyPhase = nextPhase.Value
                    }
                },
                EmittedEvents: events));
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"windpark-timeline-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static ScadaAudioService CreateAudioService(string root, RecordingAudioBackend backend, Func<DateTimeOffset> clock)
    {
        var store = new UserSettingsStore(Path.Combine(root, "settings.json"));
        var resolver = new ScadaAudioAssetResolver(
            Path.Combine(root, "user"),
            Path.Combine(root, "pack"),
            Path.Combine(root, "cache"));
        return new ScadaAudioService(store, resolver, backend, clock, enableDispatcherTimer: false);
    }

    private static ScadaMainViewModel WireMainViewModel(
        SimulationSessionHost session,
        ScadaAudioService audio,
        int ownerThreadId,
        List<EventEnvelope>? autoSlowEvents = null)
    {
        using var vm = new ScadaMainViewModel(session, debugModeEnabled: false, audioService: audio)
        {
            ConfirmUnitEmergencyStop = (_, _) => true,
            ConfirmFleetEmergencyStop = _ => true
        };
        session.SnapshotUpdated += snap =>
        {
            if (Environment.CurrentManagedThreadId == ownerThreadId)
            {
                vm.ApplySnapshot(snap);
            }
        };
        session.PlaybackStateChanged += () =>
        {
            if (Environment.CurrentManagedThreadId == ownerThreadId)
            {
                vm.SyncPlaybackState();
            }
        };
        session.SpeedAutoResetTo1x += ev =>
        {
            autoSlowEvents?.Add(ev);
            if (Environment.CurrentManagedThreadId == ownerThreadId)
            {
                vm.NotifySpeedAutoResetTo1x(ev);
            }
        };
        return vm;
    }

    private static ScadaSnapshot StepOnBackgroundThread(SimulationSessionHost session) =>
        Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();

    [Fact]
    public void UnitEmergency_FromTurbineDetail_RaisesEmerg401AndSlowsTo1xAtFrame0_WithoutReplayingAfterWindowClose() =>
        WpfTestStaRunner.Run(() =>
    {
        string root = CreateTempDir();
        try
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
            var orch = new SimulationOrchestrator(42050UL, 1, world, [new ScriptedEmergencyTurbineEngine()], enforceWallClockWatchdog: false);
            var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
            try {
            session.SetSpeedMultiplier(50);

            int staThreadId = Environment.CurrentManagedThreadId;
            var now = new DateTimeOffset(2026, 12, 24, 19, 0, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            using var audio = CreateAudioService(root, backend, () => now);
            var autoSlowEvents = new List<EventEnvelope>();
            var mainVm = WireMainViewModel(session, audio, staThreadId, autoSlowEvents);

            var detailVm = new TurbineDetailViewModel(session, "TUR-001")
            {
                ConfirmUnitEmergencyStop = (_, _) => true
            };
            session.SnapshotUpdated += snap =>
            {
                if (Environment.CurrentManagedThreadId == staThreadId)
                {
                    detailVm.ApplySnapshot(snap);
                }
            };

            Assert.Equal(50, session.SpeedMultiplier);
            Assert.Empty(mainVm.ActiveAlarms);
            Assert.Empty(backend.Plays);

            // Confirm UNIT EMERGENCY from Turbine Detail while running at 50X.
            detailVm.UnitEmergencyStopCommand.Execute(null);

            // Frame 0 assertions (before any StepOnceAsync).
            Assert.Single(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-401" && a.RawEvent.TargetEntityId == "TUR-001");
            Assert.Equal(1, session.SpeedMultiplier);
            Assert.Single(autoSlowEvents);
            var channelAPlays = backend.Plays.Where(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR).ToList();
            Assert.Single(channelAPlays);
            Assert.EndsWith("ems_life_safety.wav", channelAPlays[0].FilePath, StringComparison.OrdinalIgnoreCase);

            // Simulate quickly closing Turbine Detail window right after pressing Unit Emergency.
            detailVm.Cleanup();

            // Advance 750 ms (inside clip playback) and step next tick -> engine emits BRAKE-201 + deduped EMERG-401.
            now = now.AddMilliseconds(750);
            mainVm.ApplySnapshot(StepOnBackgroundThread(session));

            Assert.Single(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-401" && a.RawEvent.TargetEntityId == "TUR-001");
            Assert.Contains(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "BRAKE-201" && a.RawEvent.TargetEntityId == "TUR-001");
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);

            // Advance past P9 repeat interval (3800 ms) -> exactly 1 normal repeat pulse.
            now = now.AddMilliseconds(4000);
            audio.EvaluateRepeatingCadence();
            Assert.Equal(2, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));

            // Acknowledge EMERG-401 while leaving BRAKE-201 active -> repeating P9 horn stops cleanly.
            var emergRow = Assert.Single(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-401");
            mainVm.SelectedAlarm = emergRow;
            mainVm.AcknowledgeSelectedAlarmCommand.Execute(null);
            Assert.False(audio.HasActiveUnsilencedHorn);

            now = now.AddSeconds(10);
            audio.EvaluateRepeatingCadence();
            Assert.Equal(2, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                orch.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    });

    [Fact]
    public void PlantEmergency_FullChronology_FiresKlaxonAtFrame0_SlowsFrom100x_AndNeverReTriggersOnIsolationStages() =>
        WpfTestStaRunner.Run(() =>
    {
        string root = CreateTempDir();
        try
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
            var orch = new SimulationOrchestrator(42051UL, 1, world, [new ScriptedPlantEmergencyEngine()], enforceWallClockWatchdog: false);
            var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
            try {
            session.SetSpeedMultiplier(100);

            int staThreadId = Environment.CurrentManagedThreadId;
            var now = new DateTimeOffset(2026, 12, 24, 19, 5, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            using var audio = CreateAudioService(root, backend, () => now);
            var autoSlowEvents = new List<EventEnvelope>();
            var mainVm = WireMainViewModel(session, audio, staThreadId, autoSlowEvents);

            mainVm.PlantEmergencyStopCommand.Execute(null);

            Assert.Single(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-400");
            Assert.Equal(1, session.SpeedMultiplier);
            Assert.Single(autoSlowEvents);
            var channelAPlays = backend.Plays.Where(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR).ToList();
            Assert.Single(channelAPlays);
            Assert.EndsWith("general_evacuation_alarm.wav", channelAPlays[0].FilePath, StringComparison.OrdinalIgnoreCase);

            // Step through isolation stages (EMERG-102, EMERG-101, EMERG-103, EMERG-104, EMERG-105).
            for (int i = 0; i < 6; i++)
            {
                now = now.AddMilliseconds(600);
                mainVm.ApplySnapshot(StepOnBackgroundThread(session));
            }

            Assert.Single(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-400");
            Assert.Contains(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-105");
            // Without EvaluateRepeatingCadence being called, zero follow-up stage alarms re-triggered or interrupted Channel A.
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);

            // Acknowledge EMERG-400 while companion EMERG-10x alarms remain unacknowledged -> klaxon stops cleanly.
            var emerg400 = Assert.Single(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-400");
            mainVm.SelectedAlarm = emerg400;
            mainVm.AcknowledgeSelectedAlarmCommand.Execute(null);
            Assert.False(audio.HasActiveUnsilencedHorn);
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                orch.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    });

    [Fact]
    public void UnitEmergency_HighWindNacelleFire_RaisesEmerg401AtFrame0_EscalatesToFire902_AndCleansPendingTracking() =>
        WpfTestStaRunner.Run(() =>
    {
        string root = CreateTempDir();
        try
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
            var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 18.0);

            var orch = new SimulationOrchestrator(42052UL, 1, baseWorld, [new ScriptedEmergencyTurbineEngine(igniteFireOnStop: true)], enforceWallClockWatchdog: false);
            var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
            try {
            int staThreadId = Environment.CurrentManagedThreadId;
            var now = new DateTimeOffset(2026, 12, 24, 19, 10, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            using var audio = CreateAudioService(root, backend, () => now);
            var mainVm = WireMainViewModel(session, audio, staThreadId);

            // Frame 0: EMERG-401 raises immediately with EMS_LIFE_SAFETY horn.
            session.SubmitCommand(new CommandEnvelope(
                "hw-estop", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));

            Assert.Single(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-401" && a.RawEvent.TargetEntityId == "TUR-001");
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            Assert.EndsWith("ems_life_safety.wav", backend.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);

            // Past EqualPriorityCoalesceMs (450 ms), tick 1 emits FIRE-902 -> surfaces and plays fire_emergency.wav.
            now = now.AddMilliseconds(600);
            var snap = StepOnBackgroundThread(session);
            mainVm.ApplySnapshot(snap);

            var t1 = snap.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
            Assert.True(t1.NacelleFireActive);
            Assert.True(t1.EmergencyStopLockout);
            Assert.Contains(mainVm.ActiveAlarms, a => a.AlarmCodeDisplay == "FIRE-902" && a.RawEvent.TargetEntityId == "TUR-001");
            var channelAPlays = backend.Plays.Where(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR).ToList();
            Assert.Equal(2, channelAPlays.Count);
            Assert.EndsWith("fire_emergency.wav", channelAPlays[1].FilePath, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                orch.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    });

    [Fact]
    public void FleetEmergency_MixedFleetBurst_RaisesEmerg401OnlyForEligibleUnits_AndCoalescesIntoSingleHornPlay() =>
        WpfTestStaRunner.Run(() =>
    {
        string root = CreateTempDir();
        try
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
            var turbines = world.TurbineFleet.Turbines.ToList();
            Assert.True(turbines.Count >= 4);

            // TUR-001 nominal, TUR-002 parked, TUR-003 LOTO-locked, TUR-004 already E-Stopped.
            turbines[1] = turbines[1] with { ParkedByOperator = true, BreakerClosed = false, ActivePowerMw = 0.0 };
            turbines[2] = turbines[2] with { LotoLocked = true, BreakerClosed = false, ActivePowerMw = 0.0 };
            turbines[3] = turbines[3] with { EmergencyStopLockout = true, ParkedByOperator = true, BreakerClosed = false, ActivePowerMw = 0.0 };
            world = world with { TurbineFleet = world.TurbineFleet with { Turbines = turbines } };

            var orch = new SimulationOrchestrator(42053UL, 1, world, [new ScriptedEmergencyTurbineEngine()], enforceWallClockWatchdog: false);
            var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
            try {
            int staThreadId = Environment.CurrentManagedThreadId;
            var now = new DateTimeOffset(2026, 12, 24, 19, 15, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            using var audio = CreateAudioService(root, backend, () => now);
            var mainVm = WireMainViewModel(session, audio, staThreadId);

            // Issue unit E-Stop burst across all 4 turbines on the same instant (mirroring fleet emergency dispatch).
            foreach (string id in new[] { "TUR-001", "TUR-002", "TUR-003", "TUR-004" })
            {
                session.SubmitCommand(new CommandEnvelope(
                    $"fleet-estop-{id}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, id,
                    CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
            }

            // Frame 0: EMERG-401 raised ONLY for eligible TUR-001 & TUR-002; single coalesced horn play.
            var emergIds = mainVm.ActiveAlarms
                .Where(a => a.AlarmCodeDisplay == "EMERG-401")
                .Select(a => a.RawEvent.TargetEntityId)
                .OrderBy(id => id)
                .ToList();
            Assert.Equal(["TUR-001", "TUR-002"], emergIds);
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            Assert.EndsWith("ems_life_safety.wav", backend.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);

            // Step 1 tick -> zero duplicate EMERG-401 entries.
            now = now.AddMilliseconds(700);
            mainVm.ApplySnapshot(StepOnBackgroundThread(session));
            var emergIdsAfterTick = mainVm.ActiveAlarms
                .Where(a => a.AlarmCodeDisplay == "EMERG-401")
                .Select(a => a.RawEvent.TargetEntityId)
                .OrderBy(id => id)
                .ToList();
            Assert.Equal(["TUR-001", "TUR-002"], emergIdsAfterTick);
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                orch.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    });
}
