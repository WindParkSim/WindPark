using System.IO;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Matrix tests covering pause suppression across every repeating alarm priority tier (P7-P11),
/// rapid unpause cycle protection for EMERG-400 & EMERG-401, and queued-while-paused cross-window
/// lockout synchronization across Main, TurbineDetail, and GlobalFeathering ViewModels.
/// </summary>
[Collection("WpfUi")]
public sealed class PauseStateMatrixTests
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

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"windpark-pause-matrix-{Guid.NewGuid():N}");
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

    private sealed class ScriptedLotoEngine : ISimulationEngine
    {
        public string ModuleId => "scripted-loto";
        public EngineId EngineId => EngineId.TURBINE_SUBSYSTEMS;
        public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
        public int SimulatedLatencyTicks => 0;
        public TimeSpan WatchdogTimeout => TimeSpan.FromSeconds(5);

        public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
        {
            var updates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var cmd in input.Commands)
            {
                if (cmd.CommandType is CommandType.ENGAGE_TURBINE_LOTO or CommandType.REMOVE_TURBINE_LOTO
                    && !string.IsNullOrWhiteSpace(cmd.TargetEntityId))
                {
                    updates[cmd.TargetEntityId] = cmd.CommandType == CommandType.ENGAGE_TURBINE_LOTO;
                }
            }

            return Task.FromResult(new EngineTickOutput(
                ModuleId: ModuleId,
                OwnerEngine: EngineId,
                ProducedAtTick: input.Tick,
                DeliverAtTick: input.Tick,
                StatePatch: updates.Count == 0 ? null : world => world with
                {
                    TurbineFleet = world.TurbineFleet with
                    {
                        Turbines = world.TurbineFleet.Turbines.Select(t =>
                            updates.TryGetValue(t.TurbineId, out bool loto)
                                ? t with { LotoLocked = loto, RemoteFleetControl = loto ? false : t.RemoteFleetControl }
                                : t).ToList()
                    }
                },
                EmittedEvents: []));
        }
    }

    private static SimulationOrchestrator CreateOrchestrator(LoadedMapBundle bundle, SimulationWorldState world) =>
        new(42060UL, 1, world, [new ScriptedLotoEngine()], enforceWallClockWatchdog: false);

    [Theory]
    [InlineData("EMERG-400", AlarmSeverity.CRITICAL, "PLANT_EMERGENCY_SHUTDOWN_INITIATED")]
    [InlineData("SEC-902", AlarmSeverity.EMERGENCY, "SECURITY_ARMED_INTRUDER_LOCKDOWN")]
    [InlineData("FIRE-902", AlarmSeverity.EMERGENCY, "EMERGENCY_STOP_NACELLE_FIRE")]
    [InlineData("EMERG-401", AlarmSeverity.CRITICAL, "TURBINE_EMERGENCY_STOP_LOCKOUT")]
    [InlineData("GRID-401", AlarmSeverity.CRITICAL, "GRID_POI_BLACKOUT_DEBUG")]
    [InlineData("GEAR-401", AlarmSeverity.CRITICAL, "GEARBOX_FAILURE")]
    public void AllRepeatingPriorityTiers_SuppressCadenceWhilePaused_AndRespectSilenceMuteAckOnUnpause(
        string alarmCode,
        AlarmSeverity severity,
        string eventType)
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 24, 19, 30, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            using var audio = CreateAudioService(root, backend, () => now);
            audio.ProcessSnapshotAlarms([]);

            var alarm = new EventEnvelope(
                EventId: $"ev-{alarmCode}-1",
                Tick: 10,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                EventType: eventType,
                Severity: severity,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: alarmCode,
                Summary: $"Test {alarmCode}");

            // 1. Alarm arrives while running -> 1 Channel A play.
            audio.ProcessSnapshotAlarms([alarm]);
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);

            // 2. Manual pause -> stops Channel A and suppresses cadence across 60 seconds.
            audio.SetSimulationPaused(true);
            Assert.Contains(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR, backend.Stops);
            for (int i = 0; i < 12; i++)
            {
                now = now.AddSeconds(5);
                audio.EvaluateRepeatingCadence();
            }
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);

            // 3. Menu auto-pause layered on top while paused -> closing menu must NOT wake horn while still paused.
            audio.SetMenuHornSuspended(true);
            audio.SetMenuHornSuspended(false, resumeUnsilencedHorn: true);
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);

            // 4. Silence while paused -> unpausing stays silent.
            audio.SilenceActiveHorns();
            audio.SetSimulationPaused(false);
            now = now.AddSeconds(10);
            audio.EvaluateRepeatingCadence();
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);

            // 5. Brand-new alarm rings, mute while paused -> unpausing stays muted until unmuted.
            var alarm2 = alarm with { EventId = $"ev-{alarmCode}-2" };
            audio.ProcessSnapshotAlarms([alarm2, alarm]);
            Assert.Equal(2, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));
            audio.SetSimulationPaused(true);
            audio.SetIncidentMuted(true);
            audio.SetSimulationPaused(false);
            now = now.AddSeconds(10);
            audio.EvaluateRepeatingCadence();
            Assert.Equal(2, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));

            // 6. ACK while muted & paused -> unmuting and unpausing stays cleared.
            audio.SetSimulationPaused(true);
            audio.NotifyAlarmsAcknowledged([alarm.EventId, alarm2.EventId]);
            audio.ProcessSnapshotAlarms([]);
            audio.SetIncidentMuted(false);
            audio.SetSimulationPaused(false);
            Assert.False(audio.HasActiveUnsilencedHorn);
            Assert.Equal(2, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("EMERG-400", "PLANT_EMERGENCY_SHUTDOWN_INITIATED", "general_evacuation_alarm.wav", 500, false)]
    [InlineData("EMERG-400", "PLANT_EMERGENCY_SHUTDOWN_INITIATED", "general_evacuation_alarm.wav", 2000, false)]
    [InlineData("EMERG-400", "PLANT_EMERGENCY_SHUTDOWN_INITIATED", "general_evacuation_alarm.wav", 3900, false)]
    [InlineData("EMERG-400", "PLANT_EMERGENCY_SHUTDOWN_INITIATED", "general_evacuation_alarm.wav", 4500, true)]
    [InlineData("EMERG-401", "TURBINE_EMERGENCY_STOP_LOCKOUT", "ems_life_safety.wav", 500, false)]
    [InlineData("EMERG-401", "TURBINE_EMERGENCY_STOP_LOCKOUT", "ems_life_safety.wav", 1400, false)]
    [InlineData("EMERG-401", "TURBINE_EMERGENCY_STOP_LOCKOUT", "ems_life_safety.wav", 3700, false)]
    [InlineData("EMERG-401", "TURBINE_EMERGENCY_STOP_LOCKOUT", "ems_life_safety.wav", 4200, true)]
    public void RapidUnpauseAfterPausedEmergencyConfirm_RespectsClipCycle(
        string alarmCode,
        string eventType,
        string expectedWav,
        int unpauseOffsetMs,
        bool expectImmediateRestart)
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 24, 19, 35, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            using var audio = CreateAudioService(root, backend, () => now);
            audio.ProcessSnapshotAlarms([]);
            audio.SetSimulationPaused(true, resumeUnsilencedHorn: false);

            var alarm = new EventEnvelope(
                EventId: $"ev-{alarmCode}-paused",
                Tick: 0,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                EventType: eventType,
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: alarmCode,
                Summary: $"Paused confirm {alarmCode}");

            audio.ProcessSnapshotAlarms([alarm]);
            Assert.Single(backend.Plays);
            Assert.EndsWith(expectedWav, backend.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);

            now = now.AddMilliseconds(unpauseOffsetMs);
            audio.SetSimulationPaused(false);
            Assert.Equal(expectImmediateRestart ? 2 : 1, backend.Plays.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void QueuedWhilePausedLotoTransitions_PropagateLockoutsAcrossAll3ViewModels_AndFreezeEngineState() =>
        WpfTestStaRunner.Run(() =>
    {
        string root = CreateTempDir();
        try
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
            var turbines = world.TurbineFleet.Turbines.ToList();
            turbines[0] = turbines[0] with
            {
                TurbineId = "TUR-001",
                ParkedByOperator = true,
                BreakerClosed = false,
                ActivePowerMw = 0.0,
                LotoLocked = false,
                TransitionPhase = TurbineTransitionPhase.NONE
            };
            world = world with { TurbineFleet = world.TurbineFleet with { Turbines = turbines } };

            var orch = CreateOrchestrator(bundle, world);
            var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
            try {
            session.SetPaused(true);

            int staThreadId = Environment.CurrentManagedThreadId;
            var now = new DateTimeOffset(2026, 12, 24, 19, 40, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            using var audio = CreateAudioService(root, backend, () => now);
            using var mainVm = new ScadaMainViewModel(session, false, audio);
            var detailVm = new TurbineDetailViewModel(session, "TUR-001") { ConfirmRemoveLoto = _ => true };
            var globalVm = new GlobalFeatheringViewModel(session, new FeatheringProfileStore(Path.Combine(root, "profiles.json")));

            session.SnapshotUpdated += snap =>
            {
                if (Environment.CurrentManagedThreadId != staThreadId) return;
                mainVm.ApplySnapshot(snap);
                detailVm.ApplySnapshot(snap);
                globalVm.ApplySnapshot(snap);
            };

            long initialTick = session.CurrentSnapshot.Tick;

            // 1. Queue LOTO ON while paused -> engine stays frozen; all 3 VMs lock out Spin-Up / Derate / LOTO toggle.
            detailVm.EngageLotoCommand.Execute(null);
            Assert.Equal(initialTick, session.CurrentSnapshot.Tick);
            Assert.False(session.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").LotoLocked);
            Assert.False(detailVm.CanRestart);
            Assert.False(detailVm.CanDerate70);
            Assert.False(detailVm.CanEngageLoto);
            Assert.False(detailVm.CanRemoveLoto);
            Assert.False(mainVm.CanRestartSelectedUnit);
            Assert.False(mainVm.CanToggleLoto);

            // 2. Unpause & step 1 tick -> engine confirms LOTO ON.
            session.SetPaused(false);
            var snapLocked = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
            mainVm.ApplySnapshot(snapLocked);
            detailVm.ApplySnapshot(snapLocked);
            globalVm.ApplySnapshot(snapLocked);
            Assert.True(snapLocked.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").LotoLocked);

            // 3. Pause again & queue LOTO OFF while paused -> Spin-Up stays disabled across all 3 VMs until engine confirms OFF.
            session.SetPaused(true);
            long lockedTick = session.CurrentSnapshot.Tick;
            detailVm.RemoveLotoCommand.Execute(null);

            Assert.Equal(lockedTick, session.CurrentSnapshot.Tick);
            Assert.True(session.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").LotoLocked);
            Assert.False(detailVm.CanRestart);
            Assert.False(detailVm.CanDerate70);
            Assert.False(detailVm.CanRemoveLoto);
            Assert.False(mainVm.CanRestartSelectedUnit);
            Assert.False(mainVm.CanToggleLoto);
            var globalRow = Assert.Single(globalVm.FleetRows, r => r.TurbineId == "TUR-001");
            Assert.False(globalRow.IsEditable);

            // 4. Unpause & step 1 tick -> engine confirms LOTO OFF -> Spin-Up unlocks cleanly.
            session.SetPaused(false);
            var snapUnlocked = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
            mainVm.ApplySnapshot(snapUnlocked);
            detailVm.ApplySnapshot(snapUnlocked);
            globalVm.ApplySnapshot(snapUnlocked);
            Assert.False(snapUnlocked.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").LotoLocked);
            Assert.True(detailVm.CanRestart);
            Assert.True(mainVm.CanRestartSelectedUnit);

            detailVm.Cleanup();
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
