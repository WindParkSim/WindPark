using System.IO;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-143: Verifies auto-pause/auto-resume behavior across Game Menu / Settings modal flows,
/// preserving manual pause state, clean slot-switch/exit handling, and Channel A horn suspension
/// while keeping Settings audio previews clear.
/// </summary>
[Collection("WpfUi")]
public sealed class MenuAutoPauseTests
{
    private sealed class RecordingAudioBackend : IScadaAudioBackend
    {
        public readonly List<(ScadaAudioPlaybackSlot Slot, string FilePath, double Volume01)> Plays = [];
        public readonly List<ScadaAudioPlaybackSlot> Stops = [];

        public void Play(ScadaAudioPlaybackSlot slot, string filePath, double volume01) =>
            Plays.Add((slot, filePath, volume01));

        public void Stop(ScadaAudioPlaybackSlot slot) => Stops.Add(slot);
        public void StopAll() => Stops.Add(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        public void Dispose() { }
    }

    private static SimulationSessionHost CreateSession(out SimulationOrchestrator orchestrator)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        orchestrator = new SimulationOrchestrator(
            masterSeed: 143001UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: Array.Empty<ISimulationEngine>(),
            enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orchestrator, bundle.Map.MapId);
    }

    private static ScadaAudioService CreateAudioService(RecordingAudioBackend backend, ref DateTimeOffset nowRef)
    {
        DateTimeOffset LocalNow() => DateTimeOffset.UtcNow;
        var store = new UserSettingsStore(Path.Combine(Path.GetTempPath(), $"wp-settings-{Guid.NewGuid():N}.json"));
        var settings = new UserSettingsDocument();
        settings.Audio.MasterEnabled = true;
        settings.Audio.MasterVolumePct = 80;
        store.Save(settings);

        return new ScadaAudioService(
            settingsStore: store,
            backend: backend,
            clock: LocalNow,
            enableDispatcherTimer: false);
    }

    [Fact]
    public async Task RunningSession_MenuReturn_AutoPausesDuringDialogAndAutoResumesOnReturn()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;
        session.SetPaused(false);

        bool pausedInsideMenu = false;
        int syncCalls = 0;

        MenuAutoPauseCoordinator.ExecuteWithAutoPause(
            session,
            audioService: null,
            syncPlaybackUi: () => syncCalls++,
            showDialog: () =>
            {
                pausedInsideMenu = session.IsPaused;
                return true;
            },
            shouldResumeSession: static _ => true);

        Assert.True(pausedInsideMenu);
        Assert.False(session.IsPaused);
        Assert.Equal(2, syncCalls);
    }

    [Fact]
    public async Task ManuallyPausedSession_MenuReturn_RemainsPaused()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;
        session.SetPaused(true);

        bool pausedInsideMenu = false;
        int syncCalls = 0;

        MenuAutoPauseCoordinator.ExecuteWithAutoPause(
            session,
            audioService: null,
            syncPlaybackUi: () => syncCalls++,
            showDialog: () =>
            {
                pausedInsideMenu = session.IsPaused;
                return true;
            },
            shouldResumeSession: static _ => true);

        Assert.True(pausedInsideMenu);
        Assert.True(session.IsPaused);
        Assert.Equal(0, syncCalls);
    }

    [Fact]
    public async Task RunningSession_MenuThenSettingsThenReturn_StaysPausedThroughSettingsAndResumesOnce()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;
        session.SetPaused(false);

        bool pausedDuringSettings = false;
        MenuAutoPauseCoordinator.ExecuteWithAutoPause(
            session,
            audioService: null,
            syncPlaybackUi: null,
            showDialog: () =>
            {
                // Nested Settings dialog remains paused without resuming early.
                Assert.True(session.IsPaused);
                pausedDuringSettings = session.IsPaused;
                Assert.True(session.IsPaused);
                return "RETURN_TO_CURRENT";
            },
            shouldResumeSession: static r => r == "RETURN_TO_CURRENT");

        Assert.True(pausedDuringSettings);
        Assert.False(session.IsPaused);
    }

    [Fact]
    public async Task RunningSession_SwitchSlotOrExit_DoesNotResumeOutgoingSessionOrHorns()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;
        session.SetPaused(false);

        var backend = new RecordingAudioBackend();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using var audio = CreateAudioService(backend, ref now);

        // Seed session snapshot, then arrive a repeating CRITICAL alarm.
        audio.ProcessSnapshotAlarms(Array.Empty<EventEnvelope>());
        var crit = TestEventFactory.Create(
            "crit-1", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TURBINE_EMERGENCY_STOP_LOCKOUT",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "EMERG-401", "E-Stop lockout.");
        audio.ProcessSnapshotAlarms([crit]);
        int playsBeforeMenu = backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        Assert.True(playsBeforeMenu >= 1);

        MenuAutoPauseCoordinator.ExecuteWithAutoPause(
            session,
            audio,
            syncPlaybackUi: null,
            showDialog: () => "RESUME_SLOT",
            shouldResumeSession: static r => r == "RETURN_TO_CURRENT");

        Assert.True(session.IsPaused);
        Assert.False(audio.IsMenuHornSuspended);
        int playsAfterSlotSwitch = backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        Assert.Equal(playsBeforeMenu, playsAfterSlotSwitch);
    }

    [Fact]
    public async Task MenuAutoPause_SuspendsRepeatingHorn_KeepsSettingsPreviewClear_AndResumesUnsilencedHornOnReturn()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;
        session.SetPaused(false);

        var backend = new RecordingAudioBackend();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using var audio = CreateAudioService(backend, ref now);

        // Seed and trigger repeating CRITICAL alarm.
        audio.ProcessSnapshotAlarms(Array.Empty<EventEnvelope>());
        var crit = TestEventFactory.Create(
            "crit-2", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TURBINE_EMERGENCY_STOP_LOCKOUT",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "EMERG-401", "E-Stop lockout.");
        audio.ProcessSnapshotAlarms([crit]);
        int hornPlaysBefore = backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        Assert.True(hornPlaysBefore >= 1);

        MenuAutoPauseCoordinator.ExecuteWithAutoPause(
            session,
            audio,
            syncPlaybackUi: null,
            showDialog: () =>
            {
                Assert.True(audio.IsMenuHornSuspended);
                Assert.False(audio.IsIncidentMuted);
                Assert.Contains(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR, backend.Stops);

                // Cadence tick while menu is open must NOT replay horn.
                audio.EvaluateRepeatingCadence();
                Assert.Equal(hornPlaysBefore, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));

                // Settings audio preview MUST still play clearly on the PREVIEW slot.
                audio.PreviewSound(ScadaAudioSoundId.CRITICAL_ALARM);
                Assert.Contains(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.PREVIEW);
                return "RETURN_TO_CURRENT";
            },
            shouldResumeSession: static r => r == "RETURN_TO_CURRENT");

        Assert.False(audio.IsMenuHornSuspended);
        Assert.False(session.IsPaused);
        Assert.True(backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR) > hornPlaysBefore);
    }

    [Fact]
    public async Task ManualPause_DuringEmerg401_StopsRepeatingHornImmediately_AndResumesOnlyOnUnpause()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;
        session.SetPaused(false);

        var backend = new RecordingAudioBackend();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using var audio = CreateAudioService(backend, ref now);

        var vm = new WindPark.UI.ViewModels.ScadaMainViewModel(session, false, audio);
        var emerg401 = TestEventFactory.Create(
            "emerg-401-pause", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TURBINE_EMERGENCY_STOP_LOCKOUT",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "EMERG-401", "E-Stop lockout active.");
        audio.ProcessSnapshotAlarms([emerg401]);
        int playsBeforePause = backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        Assert.True(playsBeforePause >= 1);

        vm.SetSpeedCommand.Execute("0");

        Assert.True(session.IsPaused);
        Assert.True(audio.IsSimulationPaused);
        Assert.Contains(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR, backend.Stops);

        // Cadence ticks while paused must NOT replay EMERG-401 horn.
        audio.EvaluateRepeatingCadence();
        Assert.Equal(playsBeforePause, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));

        // Unpausing resumes the unsilenced EMERG-401 horn.
        vm.SetSpeedCommand.Execute("1");
        Assert.False(session.IsPaused);
        Assert.False(audio.IsSimulationPaused);
        Assert.True(backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR) > playsBeforePause);
    }

    [Fact]
    public async Task ManuallyPausedSession_MenuReturn_DuringEmerg401_DoesNotReTriggerHornWhileStillPaused()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;
        session.SetPaused(false);

        var backend = new RecordingAudioBackend();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using var audio = CreateAudioService(backend, ref now);

        audio.ProcessSnapshotAlarms(Array.Empty<EventEnvelope>());
        var emerg401 = TestEventFactory.Create(
            "emerg-401-manual-pause", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TURBINE_EMERGENCY_STOP_LOCKOUT",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "EMERG-401", "E-Stop lockout active.");
        audio.ProcessSnapshotAlarms([emerg401]);
        int playsBeforePause = backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        Assert.True(playsBeforePause >= 1);

        session.SetPaused(true);
        audio.SetSimulationPaused(true);

        MenuAutoPauseCoordinator.ExecuteWithAutoPause(
            session,
            audio,
            syncPlaybackUi: null,
            showDialog: () => "RETURN_TO_CURRENT",
            shouldResumeSession: static r => r == "RETURN_TO_CURRENT");

        Assert.True(session.IsPaused);
        Assert.True(audio.IsSimulationPaused);
        Assert.False(audio.IsMenuHornSuspended);
        audio.EvaluateRepeatingCadence();
        Assert.Equal(playsBeforePause, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));
    }
}
