using System.IO;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Unit tests for BL-054:
/// - StandbySimulationSessionHost &amp; ScadaMainViewModel offline standby invariants ($0, 0 turbines, paused, zero disk writes),
/// - ScadaBootHydrationSequencer 4-wave progression, pause hold, and instant Click/Esc skip,
/// - STARTUP_CHIME synthesis &amp; PlayStartupChime honoring mute/master volume,
/// - EnableStartupOnlineSequence persistence via PlantSettingsViewModel &amp; UserSettingsStore.
/// </summary>
public sealed class StartupExperienceTests
{
    private sealed class RecordingAudioBackend : IScadaAudioBackend
    {
        public List<(ScadaAudioPlaybackSlot Slot, string Path, double Volume)> Plays { get; } = new();
        public void Play(ScadaAudioPlaybackSlot slot, string wavFilePath, double volume01) => Plays.Add((slot, wavFilePath, volume01));
        public void Stop(ScadaAudioPlaybackSlot slot) { }
        public void StopAll() { }
        public void Dispose() { }
    }

    private sealed class FakeLiveSessionHost : ISimulationSessionHost
    {
        public bool IsStandbyMode => false;
        public string MapTitle => "Texas - Southern High Plains Wind Station";
        public string MapId => "texas-high-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; } = StandbySimulationSessionHost.BuildEmptyStandbySnapshot();
        public int SpeedMultiplier { get; private set; } = 1;
        public bool IsPaused { get; private set; }
        public int SubmittedCommandCount { get; private set; }

        public event Action<ScadaSnapshot>? SnapshotUpdated { add { } remove { } }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
        public event Action? WatchedSensorsChanged { add { } remove { } }
        public event Action? UserAlarmRulesChanged { add { } remove { } }
        public event Action? SilencedSensorAlertsChanged { add { } remove { } }
        public event Action<string>? SessionSaved { add { } remove { } }

        public CommandValidationResult SubmitCommand(CommandEnvelope command)
        {
            SubmittedCommandCount++;
            return new(true);
        }

        public bool SaveNow(string? overrideSlotId = null) => true;
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => Array.Empty<SensorHistoryPoint>();
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => new(sensorId, 0, Array.Empty<SensorAlertRecord>());
        public bool IsSensorWatched(string sensorId) => false;
        public void SetSensorWatched(string sensorId, bool watched) { }
        public IReadOnlySet<string> GetWatchedSensorIds() => new HashSet<string>();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
        public bool RemoveWatchlistEntry(string entryId) => false;
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => Array.Empty<UserSensorAlarmRule>();
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null) =>
            throw new NotSupportedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, string.Empty);
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) => SpeedMultiplier = multiplier;
        public void SetPaused(bool paused) => IsPaused = paused;
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void StandbySessionAndViewModel_RenderOfflineZeroState_WithZeroDiskWrites()
    {
        var standby = new StandbySimulationSessionHost();
        Assert.True(standby.IsStandbyMode);
        Assert.True(standby.IsPaused);
        Assert.Equal(0, standby.SpeedMultiplier);
        Assert.Equal(0.0, standby.CurrentSnapshot.PlantBessGrid.CashBalanceUsd);
        Assert.Empty(standby.CurrentSnapshot.TurbineFleet.Turbines);
        Assert.Empty(standby.CurrentSnapshot.ActiveAlarms);
        Assert.False(standby.SaveNow("slot-1"));

        var vm = new ScadaMainViewModel(standby, false);
        Assert.True(vm.IsStandbyMode);
        Assert.Equal("$0", vm.CashDisplay);
        Assert.Equal("STANDBY // OFFLINE", vm.TickDisplay);
        Assert.Empty(vm.Turbines);
        Assert.Empty(vm.ActiveAlarms);
    }

    [Fact]
    public void BootHydrationSequencer_AdvancesFourDeterministicWaves_HoldsPausedUntilOnline_AndSupportsSkip()
    {
        var session = new FakeLiveSessionHost();
        long initialTick = session.CurrentSnapshot.Tick;
        int initialAlarmCount = session.CurrentSnapshot.ActiveAlarms.Count;

        var observedWaves = new List<ScadaBootHydrationWave>();
        bool completedFired = false;

        using var sequencer = new ScadaBootHydrationSequencer(session, resumeRunningOnComplete: true, useDispatcherTimer: false);
        sequencer.WaveChanged += w => observedWaves.Add(w);
        sequencer.Completed += () => completedFired = true;

        sequencer.Begin();
        Assert.True(sequencer.IsHydrating);
        Assert.True(session.IsPaused);
        Assert.Equal(ScadaBootHydrationWave.WAVE_1_SCADA_MASTER, sequencer.CurrentWave);
        Assert.False(sequencer.IsSubstationLayerVisible);

        sequencer.AdvanceWave();
        Assert.Equal(ScadaBootHydrationWave.WAVE_2_SUBSTATION_POI, sequencer.CurrentWave);
        Assert.True(sequencer.IsSubstationLayerVisible);
        Assert.False(sequencer.IsFeedersBessLayerVisible);
        Assert.True(session.IsPaused);

        sequencer.AdvanceWave();
        Assert.Equal(ScadaBootHydrationWave.WAVE_3_FEEDERS_BESS, sequencer.CurrentWave);
        Assert.True(sequencer.IsFeedersBessLayerVisible);
        Assert.False(sequencer.IsFleetSensorsLayerVisible);
        Assert.True(session.IsPaused);

        sequencer.AdvanceWave();
        Assert.Equal(ScadaBootHydrationWave.WAVE_4_FLEET_SENSORS, sequencer.CurrentWave);
        Assert.True(sequencer.IsFleetSensorsLayerVisible);
        Assert.True(session.IsPaused);

        sequencer.AdvanceWave();
        Assert.Equal(ScadaBootHydrationWave.ONLINE, sequencer.CurrentWave);
        Assert.True(sequencer.IsOnline);
        Assert.False(sequencer.IsHydrating);
        Assert.True(completedFired);
        Assert.False(session.IsPaused);

        Assert.Equal(
            [
                ScadaBootHydrationWave.WAVE_1_SCADA_MASTER,
                ScadaBootHydrationWave.WAVE_2_SUBSTATION_POI,
                ScadaBootHydrationWave.WAVE_3_FEEDERS_BESS,
                ScadaBootHydrationWave.WAVE_4_FLEET_SENSORS,
                ScadaBootHydrationWave.ONLINE
            ],
            observedWaves);

        // Purely UI-only: zero commands submitted, zero simulation state mutation, zero fake alarms!
        Assert.Equal(0, session.SubmittedCommandCount);
        Assert.Equal(initialTick, session.CurrentSnapshot.Tick);
        Assert.Equal(initialAlarmCount, session.CurrentSnapshot.ActiveAlarms.Count);

        // Verify instant Skip() transitions immediately from Wave 1 -> ONLINE and unpauses!
        using var skipSeq = new ScadaBootHydrationSequencer(session, resumeRunningOnComplete: true, useDispatcherTimer: false);
        bool skipCompleted = false;
        skipSeq.Completed += () => skipCompleted = true;
        skipSeq.Begin();
        Assert.True(session.IsPaused);
        skipSeq.Skip();
        Assert.True(skipSeq.IsOnline);
        Assert.True(skipCompleted);
        Assert.False(session.IsPaused);
    }

    [Fact]
    public void StartupChime_SynthesizesValidWav_AndHonorsMasterMutePreferences()
    {
        byte[] wav = ScadaPcmToneSynthesizer.SynthesizeWavBytes(ScadaAudioSoundId.STARTUP_CHIME);
        Assert.True(wav.Length > 80_000, $"Expected ~1.55s PCM startup chime WAV, got {wav.Length} bytes.");
        Assert.Equal((byte)'R', wav[0]);
        Assert.Equal((byte)'I', wav[1]);
        Assert.Equal((byte)'F', wav[2]);
        Assert.Equal((byte)'F', wav[3]);

        string tempRoot = Path.Combine(Path.GetTempPath(), $"windpark-startup-audio-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var store = new UserSettingsStore(Path.Combine(tempRoot, "user-settings.json"));
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(tempRoot, "user-audio"),
                Path.Combine(tempRoot, "pack-audio"),
                Path.Combine(tempRoot, "cache"));
            var backend = new RecordingAudioBackend();

            using var audio = new ScadaAudioService(store, resolver, backend, enableDispatcherTimer: false);
            audio.PlayStartupChime();

            Assert.Single(backend.Plays);
            Assert.Equal(ScadaAudioPlaybackSlot.STARTUP_TITLE, backend.Plays[0].Slot);
            Assert.True(backend.Plays[0].Volume > 0.1);

            // Tactile clicks on CHANNEL_B_TACTILE must not share or overwrite STARTUP_TITLE slot!
            audio.PlayAckClickCue();
            Assert.Equal(2, backend.Plays.Count);
            Assert.Equal(ScadaAudioPlaybackSlot.CHANNEL_B_TACTILE, backend.Plays[1].Slot);

            // Disable master audio -> PlayStartupChime must respect mute!
            var muted = audio.CurrentAudioSettings;
            muted.MasterEnabled = false;
            audio.UpdateAudioSettings(muted);
            audio.PlayStartupChime();
            Assert.Equal(2, backend.Plays.Count);

            // Verify the shipped Tier-2 pack WAV (data/audio/startup_chime.wav) resolves cleanly!
            var defaultResolver = new ScadaAudioAssetResolver(
                userAudioDirectory: Path.Combine(tempRoot, "empty-user-audio"),
                synthCacheDirectory: Path.Combine(tempRoot, "empty-cache"));
            var shipped = defaultResolver.Resolve(ScadaAudioSoundId.STARTUP_CHIME);
            Assert.Equal(ScadaAudioSourceKind.PACK_WAV, shipped.SourceKind);
            Assert.EndsWith("startup_chime.wav", shipped.FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(ScadaPcmToneSynthesizer.TryValidateWavFile(shipped.FilePath, out _));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void StartupOnlineSequencePreference_DefaultsTrue_AndPersistsViaPlantSettingsViewModel()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"windpark-startup-prefs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var store = new UserSettingsStore(Path.Combine(tempRoot, "user-settings.json"));
            var initial = store.Load();
            Assert.True(initial.Startup.EnableStartupOnlineSequence);

            string lastStatus = string.Empty;
            var vm = new PlantSettingsViewModel(session: null, reportStatus: s => lastStatus = s, settingsStore: store);
            Assert.True(vm.EnableStartupOnlineSequence);

            vm.EnableStartupOnlineSequence = false;
            Assert.Contains("disabled", lastStatus, StringComparison.OrdinalIgnoreCase);

            var reloaded = store.Load();
            Assert.False(reloaded.Startup.EnableStartupOnlineSequence);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void WelcomeMessageFlag_DefaultsFalse_PersistsOnce_AndResetsOnCleanStartPurge()
    {
        string tempParent = Path.Combine(Path.GetTempPath(), $"windpark-welcome-test-{Guid.NewGuid():N}");
        string windParkDir = Path.Combine(tempParent, "WindPark");
        Directory.CreateDirectory(windParkDir);
        try
        {
            var store = new UserSettingsStore(Path.Combine(windParkDir, "user-settings.json"));

            // First load: welcome message has not been seen yet.
            var first = store.Load();
            Assert.False(first.Startup.HasSeenWelcomeMessage);

            // Persist after showing once -> subsequent loads do not show it again.
            first.Startup.HasSeenWelcomeMessage = true;
            store.Save(first);
            Assert.True(store.Load().Startup.HasSeenWelcomeMessage);

            // Running --clean-start (LocalUserDataCleaner.Purge) wipes user-settings.json -> resets flag to false!
            var purge = WindPark.Persistence.LocalUserDataCleaner.Purge(windParkDir);
            Assert.True(purge.Succeeded);
            Assert.False(store.Load().Startup.HasSeenWelcomeMessage);

            // Verify canonical welcome copy, structured bullet parsing, sign-off, and postscript.
            var blocks = ScadaMessageDialog.ParseBodyBlocks(ScadaMessageDialog.WelcomeMessageBody);
            Assert.Equal(8, blocks.Count);
            Assert.Equal(5, blocks.Count(b => b.IsBullet));
            Assert.Contains("utility-grade wind power plant control panel", blocks[0].Text);
            Assert.Contains("Supervisory Control and Data Acquisition (SCADA)", blocks[2].Text);
            Assert.Contains("Texas map", blocks[^1].Text);
            Assert.Contains("California", blocks[^1].Text);
            Assert.Contains("-WindPark Dev Team", ScadaMessageDialog.WelcomeMessageSignature);
            Assert.Contains("active development", ScadaMessageDialog.WelcomeMessagePostscript);
        }
        finally
        {
            if (Directory.Exists(tempParent)) Directory.Delete(tempParent, recursive: true);
        }
    }
}
