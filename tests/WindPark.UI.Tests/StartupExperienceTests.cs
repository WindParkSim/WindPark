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
        public FakeLiveSessionHost(ScadaSnapshot? snapshot = null)
        {
            CurrentSnapshot = snapshot ?? StandbySimulationSessionHost.BuildEmptyStandbySnapshot();
        }

        public bool IsStandbyMode => false;
        public string MapTitle => "Texas - Southern High Plains Wind Station";
        public string MapId => "texas-high-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; }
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
        Assert.Equal(System.Windows.Visibility.Visible, vm.StandbyStatusBannerVisibility);
        Assert.Equal("OFFLINE STANDBY", vm.StandbyStatusBannerBadgeText);
        Assert.Contains("OFFLINE STANDBY", vm.StandbyStatusBannerText);
        Assert.Equal("$0", vm.CashDisplay);
        Assert.Equal("STANDBY // OFFLINE", vm.TickDisplay);
        Assert.Empty(vm.Turbines);
        Assert.Empty(vm.ActiveAlarms);
    }

    [Fact]
    public void BootHydrationSequencer_RevealsSectionsInOrder_StaysWithin2To4Seconds_AndSupportsSkip()
    {
        // Build a 6-turbine snapshot with an active saved alarm so we verify alarms arrive at t=0 and matrix streams 1..6!
        var baseSnap = StandbySimulationSessionHost.BuildEmptyStandbySnapshot();
        var sixTurbines = Enumerable.Range(1, 6).Select(i => new TurbineUnitState(
            TurbineId: $"TUR-{i:D3}",
            ModelId: "ge-2.8-127",
            Archetype: DrivetrainArchetype.GEARED_DFIG,
            FeederId: "FDR-001",
            Position: new Point2D(i * 400.0, 400.0),
            OperationalState: TurbineOperationalState.NOMINAL,
            ActivePowerMw: 1.9,
            DerateCapPct: 100.0,
            LotoLocked: false,
            BreakerClosed: true,
            HousingSealIntegrityPct: 98.0,
            GroundFaultAlarm: false,
            PlcHeartbeatOk: true,
            NacelleMoistureAlert: false)).ToList();
        var savedAlarm = new EventEnvelope(
            EventId: "saved-alm-1",
            Tick: 42,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-002",
            EventType: "GEARBOX_OIL_LOW",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GEAR-201",
            Summary: "TUR-002: Gearbox oil level low.");
        var richSnap = baseSnap with
        {
            Tick = 42,
            TurbineFleet = baseSnap.TurbineFleet with { Turbines = sixTurbines },
            ActiveAlarms = [savedAlarm]
        };

        var session = new FakeLiveSessionHost(richSnap);
        var vm = new ScadaMainViewModel(session, false);
        long initialTick = session.CurrentSnapshot.Tick;
        int initialAlarmCount = session.CurrentSnapshot.ActiveAlarms.Count;

        // Verify total duration is strictly between 2.0 s and 4.0 s for 0, 1, 6, 12, and 48 turbines!
        foreach (int fleetSize in new[] { 0, 1, 6, 12, 48 })
        {
            var plan = ScadaBootHydrationSequencer.BuildStepSchedule(fleetSize);
            int totalMs = plan.Sum(static s => s.HoldMs);
            Assert.InRange(totalMs, ScadaBootHydrationSequencer.MinTotalDurationMs, ScadaBootHydrationSequencer.MaxTotalDurationMs - 1);
        }

        var observedWaves = new List<ScadaBootHydrationWave>();
        bool completedFired = false;

        using var sequencer = new ScadaBootHydrationSequencer(session, resumeRunningOnComplete: true, useDispatcherTimer: false);
        sequencer.StepChanged += step =>
        {
            if (observedWaves.Count == 0 || observedWaves[^1] != step.Wave)
            {
                observedWaves.Add(step.Wave);
            }
            if (step.Wave == ScadaBootHydrationWave.STAGE_1_ALARMS)
            {
                vm.SetBootVisibleTurbineLimit(0);
                vm.SetBootHydrationBannerState(true, step.StatusMessage);
            }
            else if (step.Wave == ScadaBootHydrationWave.STAGE_2_TURBINE_MATRIX)
            {
                vm.SetBootVisibleTurbineLimit(step.VisibleTurbineCount);
                vm.SetBootHydrationBannerState(true, step.StatusMessage);
            }
            else if (step.Wave == ScadaBootHydrationWave.ONLINE)
            {
                vm.SetBootVisibleTurbineLimit(null);
                vm.SetBootHydrationBannerState(false);
            }
            else
            {
                vm.SetBootHydrationBannerState(true, step.StatusMessage);
            }
        };
        sequencer.Completed += () => completedFired = true;

        // Live/screenshot sessions without hydration hide the standby banner completely.
        Assert.Equal(System.Windows.Visibility.Collapsed, vm.StandbyStatusBannerVisibility);

        // Pre-hydration loading banner shows immediately after Proceed / Load Map with "PLEASE WAIT" cue!
        vm.SetLoadingBannerState(true, isResuming: false);
        Assert.Equal(System.Windows.Visibility.Visible, vm.StandbyStatusBannerVisibility);
        Assert.Equal("LOADING", vm.StandbyStatusBannerBadgeText);
        Assert.Contains("INITIALIZING DATA ACQUISITION SYSTEMS", vm.StandbyStatusBannerText);
        Assert.Contains("PLEASE WAIT", vm.StandbyStatusBannerText);

        vm.SetLoadingBannerState(true, isResuming: true);
        Assert.Contains("SAVED WIND POWER PLANT", vm.StandbyStatusBannerText);
        Assert.Contains("INITIALIZING DATA ACQUISITION SYSTEMS", vm.StandbyStatusBannerText);
        Assert.Contains("PLEASE WAIT", vm.StandbyStatusBannerText);

        // Stage 1 (t = 0 ms): Alarms immediately visible with zero delay; top informational banner transitions to LINKING ONLINE!
        sequencer.Begin();
        Assert.Equal(System.Windows.Visibility.Visible, vm.StandbyStatusBannerVisibility);
        Assert.Equal("LINKING ONLINE", vm.StandbyStatusBannerBadgeText);
        Assert.True(sequencer.IsHydrating);
        Assert.True(session.IsPaused);
        Assert.Equal(ScadaBootHydrationWave.STAGE_1_ALARMS, sequencer.CurrentWave);
        Assert.True(sequencer.IsAlarmsOnline);
        Assert.Single(vm.ActiveAlarms);
        Assert.Empty(vm.Turbines);
        Assert.False(sequencer.IsOverviewOnline);
        Assert.False(sequencer.IsTurbineDetailsOnline);
        Assert.False(sequencer.IsSiteMapOnline);

        // Stage 2: First turbine arrives -> auto-selected in matrix!
        sequencer.AdvanceStep();
        Assert.Equal(ScadaBootHydrationWave.STAGE_2_TURBINE_MATRIX, sequencer.CurrentWave);
        Assert.Single(vm.Turbines);
        Assert.Equal("TUR-001", vm.SelectedTurbineId);
        Assert.NotNull(vm.SelectedTurbine);
        Assert.Equal("TUR-001", vm.SelectedTurbine!.TurbineId);

        // Step through remaining matrix, overview, details, and map stages to ONLINE.
        int safetyGuard = 0;
        while (!sequencer.IsOnline && safetyGuard++ < 40)
        {
            sequencer.AdvanceStep();
        }

        Assert.True(sequencer.IsOnline);
        Assert.False(sequencer.IsHydrating);
        Assert.True(completedFired);
        Assert.False(session.IsPaused);
        Assert.Equal(System.Windows.Visibility.Collapsed, vm.StandbyStatusBannerVisibility);
        Assert.Equal(6, vm.Turbines.Count);
        Assert.Single(vm.ActiveAlarms);

        // Exact ordered stage progression!
        Assert.Equal(
            [
                ScadaBootHydrationWave.STAGE_1_ALARMS,
                ScadaBootHydrationWave.STAGE_2_TURBINE_MATRIX,
                ScadaBootHydrationWave.STAGE_3_OVERVIEW_PANELS,
                ScadaBootHydrationWave.STAGE_4_TURBINE_DETAILS,
                ScadaBootHydrationWave.STAGE_5_SITE_MAP,
                ScadaBootHydrationWave.ONLINE
            ],
            observedWaves);

        // Purely UI-only: zero commands submitted, zero simulation state mutation, zero fake alarms!
        Assert.Equal(0, session.SubmittedCommandCount);
        Assert.Equal(initialTick, session.CurrentSnapshot.Tick);
        Assert.Equal(initialAlarmCount, session.CurrentSnapshot.ActiveAlarms.Count);

        // Verify instant Skip() transitions immediately from Stage 1 -> ONLINE and unpauses!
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

    [Fact]
    public void StandbyMainWindow_And_GameMenuWindow_InstantiateCleanlyOnStaThread()
    {
        Exception? staException = null;
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-sta-startup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var thread = new Thread(() =>
            {
                try
                {
                    if (System.Windows.Application.Current is null)
                    {
                        var app = new System.Windows.Application
                        {
                            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                        };
                        app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/WindPark.UI;component/Theme/ScadaTheme.xaml", UriKind.Absolute)
                        });
                    }

                    var store = new UserSettingsStore(Path.Combine(tempDir, "user-settings.json"));
                    var resolver = new ScadaAudioAssetResolver(
                        Path.Combine(tempDir, "u"),
                        Path.Combine(tempDir, "p"),
                        Path.Combine(tempDir, "c"));
                    using var audio = new ScadaAudioService(store, resolver, new RecordingAudioBackend(), enableDispatcherTimer: false);
                    var repo = new WindPark.Persistence.SaveSlotRepository(Path.Combine(tempDir, "saves"));
                    var standby = new StandbySimulationSessionHost(false);

                    var main = new MainWindow(standby, enableDebugTags: false, saveRepository: repo, audioService: audio);
                    var placement = MainWindowPlacementHelper.ResolveInitialPlacement(
                        store.Load().Window,
                        null,
                        null,
                        new System.Windows.Rect(0, 0, 1920, 1040),
                        new System.Windows.Rect(0, 0, 1920, 1040));
                    MainWindowPlacementHelper.ApplyToWindow(main, placement);

                    var menu = new GameMenuWindow(repo, activeSlotId: null, isStartupLaunch: true, audioService: audio, showFirstRunWelcome: true);
                    Assert.NotNull(menu);
                    main.Close();
                    menu.Close();
                }
                catch (Exception ex)
                {
                    staException = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (staException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staException).Throw();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
