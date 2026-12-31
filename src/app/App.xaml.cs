using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Diagnostics;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.Capture;
using WindPark.UI.Debug;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.App;

public partial class App : Application
{
    private SaveSlotRepository? _saveRepository;
    private ScadaAudioService? _audioService;
    private SingleInstanceGuard? _singleInstanceGuard;
    private LaunchOptions _launchOptions = new(false);
    private bool _debugUiModeEnabled;
    private ISimulationSessionHost? _sessionHost;
    private MainWindow? _activeMainWindow;
    private bool _isSwitchingSlots;
    private bool _pendingCleanStartWelcomeAlarm;

    private static ImageSource? _sharedAppWindowIcon;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        RegisterGlobalWindowIcon();
        RegisterCrashHandlers();

        try
        {
            _launchOptions = LaunchOptions.Parse(e.Args);
            DiagnosticLogger.Default.LogInfo("STARTUP", $"WindPark starting (version={DiagnosticExportHelper.ResolveAppVersion()}, args={e.Args.Length}).");
            bool isAutomatedCliMode = _launchOptions.CaptureScreenshots
                || _launchOptions.ListCaptureTargets
                || _launchOptions.ReleaseSmokeTest
                || _launchOptions.DemoMode
                || _launchOptions.StressTestMode
                || _launchOptions.HasLoadSlot;
            UiWalkthroughCoordinator.IsSuppressed = isAutomatedCliMode;

            // BL-054 Stage 1: Single-Instance Guard for interactive player launches.
            if (!isAutomatedCliMode)
            {
                _singleInstanceGuard = new SingleInstanceGuard();
                if (!_singleInstanceGuard.IsPrimaryInstance)
                {
                    SingleInstanceGuard.TryBringExistingWindowToFront();
                    MessageBox.Show(
                        "WindPark is already running.\n\nThe existing SCADA control room window has been brought to the foreground.",
                        "WindPark — Already Running",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    Shutdown(0);
                    return;
                }
            }

            if (_launchOptions.CleanStart && !_launchOptions.DemoMode)
            {
                LocalUserDataCleaner.Purge();
                if (!isAutomatedCliMode)
                {
                    _pendingCleanStartWelcomeAlarm = true;
                }
            }

            _saveRepository = new SaveSlotRepository();
            ScadaTooltipController.Initialize();
            bool automatedHeadlessAudio = _launchOptions.CaptureScreenshots
                || _launchOptions.ListCaptureTargets
                || _launchOptions.ReleaseSmokeTest;
            _audioService = new ScadaAudioService(
                enableDispatcherTimer: !automatedHeadlessAudio,
                suppressAllPlayback: automatedHeadlessAudio,
                startMuted: _launchOptions.StartMuted);
            WindPark.UI.Theme.ScadaThemeManager.ApplyTheme(_audioService.SettingsStore.Load().Appearance.Theme, forceBroadcast: true);

            if (_launchOptions.ReleaseSmokeTest)
            {
                _ = RunReleaseSmokeTestAsync();
                return;
            }

            if (_launchOptions.ListCaptureTargets)
            {
                _ = RunListCaptureTargetsAsync();
                return;
            }

            if (_launchOptions.CaptureScreenshots)
            {
                _ = RunAutomatedScreenshotCaptureAsync();
                return;
            }

            if (_launchOptions.StressTestMode)
            {
                StartInteractiveStressTest();
                return;
            }

            if (_launchOptions.DemoMode)
            {
                StartInteractiveDemoSave();
                return;
            }

            if (_launchOptions.HasLoadSlot)
            {
                StartLoadedSaveSlot(_launchOptions.LoadSlotId!);
                return;
            }

            _ = RunPolishedInteractiveStartupAsync();
        }
        catch (Exception ex)
        {
            string? crashFile = CaptureCrashReport("OnStartup", ex);
            if (_launchOptions.CaptureScreenshots || _launchOptions.ListCaptureTargets || _launchOptions.ReleaseSmokeTest)
            {
                Console.Error.WriteLine($"WindPark startup error: {ex}");
            }
            else
            {
                ShowOfflineCrashNotice("WindPark failed to initialize critical kernel services.", ex, crashFile);
            }
            Shutdown(1);
        }
    }

    private static void RegisterGlobalWindowIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/WindPark;component/Assets/WindPark.ico", UriKind.Absolute);
            var decoder = BitmapDecoder.Create(uri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var bestFrame = decoder.Frames.OrderByDescending(static f => f.PixelWidth).FirstOrDefault();
            if (bestFrame is not null)
            {
                bestFrame.Freeze();
                _sharedAppWindowIcon = bestFrame;
                EventManager.RegisterClassHandler(
                    typeof(Window),
                    FrameworkElement.LoadedEvent,
                    new RoutedEventHandler((sender, _) =>
                    {
                        if (sender is Window win && win.Icon is null && _sharedAppWindowIcon is not null)
                        {
                            win.Icon = _sharedAppWindowIcon;
                        }
                    }));
            }
        }
        catch
        {
            // Keep running cleanly in headless/test hosts where pack URI resources may be absent.
        }
    }

    private void RegisterCrashHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            string? crashFile = CaptureCrashReport("DispatcherUnhandledException", args.Exception);
            if (!(_launchOptions.CaptureScreenshots || _launchOptions.ListCaptureTargets || _launchOptions.ReleaseSmokeTest))
            {
                ShowOfflineCrashNotice("WindPark encountered an unexpected user-interface error.", args.Exception, crashFile);
            }
            else
            {
                Console.Error.WriteLine($"RELEASE-SMOKE-FAILED: DispatcherUnhandledException: {args.Exception}");
            }
            args.Handled = true;
            Shutdown(1);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                CaptureCrashReport("AppDomain.UnhandledException", ex);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CaptureCrashReport("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    private string? CaptureCrashReport(string source, Exception exception)
    {
        var metadata = DiagnosticExportHelper.BuildSessionMetadata(_sessionHost);
        return DiagnosticLogger.Default.WriteCrashReport(source, exception, metadata);
    }

    private static void ShowOfflineCrashNotice(string headline, Exception ex, string? crashFilePath)
    {
        string logHint = string.IsNullOrWhiteSpace(crashFilePath)
            ? "Logs folder: %LOCALAPPDATA%\\WindPark\\logs\\"
            : $"Sanitized crash log saved to:\n{crashFilePath}";

        string message =
            $"{headline}\n\n" +
            $"Details: {ex.Message}\n\n" +
            $"{logHint}\n\n" +
            "To create a complete offline diagnostic ZIP even if WindPark will not launch, run Collect-WindParkDiagnostics.ps1 from your WindPark folder.\n\n" +
            $"Report bugs at: {DiagnosticSanitizer.IssuesUrl}\n" +
            $"Or email (no GitHub account required): {DiagnosticSanitizer.MaintainersEmail}";

        MessageBox.Show(
            message,
            "WindPark - Unexpected Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private async Task RunPolishedInteractiveStartupAsync()
    {
        try
        {
            var savedSettings = _audioService!.SettingsStore.Load();
            ScadaTooltipController.Apply(savedSettings.Tooltips);
            _debugUiModeEnabled = _launchOptions.DebugUiOverride ?? savedSettings.Developer.DebugAndTestModeEnabled;
            DebugTag.SetEnabled(_debugUiModeEnabled);

            bool isInitialLaunch = !savedSettings.Startup.HasSeenWelcomeMessage;

            // Play the opening title audio only on initial game launch (tied to the same first-run welcome logic, reset by --clean-start).
            if (isInitialLaunch)
            {
                _audioService.PlayStartupChime();
            }

            // Build read-only Standby / Offline MainWindow backdrop ($0, 0 turbines, paused, zero disk writes).
            var standbySession = new StandbySimulationSessionHost(_debugUiModeEnabled);
            _sessionHost = standbySession;
            var mainWindow = new MainWindow(
                standbySession,
                _debugUiModeEnabled,
                _saveRepository,
                HandleMenuSelectionFromActiveSession,
                _audioService);

            var initialPlacement = MainWindowPlacementHelper.ResolveInitialPlacement(
                saved: savedSettings.Window,
                fixedWidth: _launchOptions.FixedScreenWidth,
                fixedHeight: _launchOptions.FixedScreenHeight,
                primaryWorkArea: MainWindowPlacementHelper.GetPrimaryWorkArea(),
                virtualScreenBounds: MainWindowPlacementHelper.GetVirtualScreenBounds());
            MainWindowPlacementHelper.ApplyToWindow(mainWindow, initialPlacement);
            mainWindow.PersistWindowPlacementOnClose = initialPlacement.ShouldPersistOnClose;

            mainWindow.Closed += (_, _) =>
            {
                if (!_isSwitchingSlots && ReferenceEquals(mainWindow, _activeMainWindow))
                {
                    Shutdown(0);
                }
            };

            _activeMainWindow = mainWindow;
            MainWindow = mainWindow;
            mainWindow.Show();
            mainWindow.Activate();

            // Strict modal GameMenuWindow owned by the standby SCADA backdrop (shows first-run welcome on top once).
            var menu = new GameMenuWindow(
                _saveRepository!,
                activeSlotId: null,
                isStartupLaunch: true,
                audioService: _audioService,
                onDebugModeChanged: enabled =>
                {
                    _debugUiModeEnabled = enabled;
                    standbySession.SetDebugUiEnabled(enabled);
                },
                showFirstRunWelcome: isInitialLaunch)
            {
                Owner = mainWindow
            };

            if (menu.ShowDialog() != true || menu.Result.Action == GameMenuAction.EXIT_APP)
            {
                Shutdown(0);
                return;
            }

            await StartOrResumeSlotAsync(menu.Result);
        }
        catch (Exception ex)
        {
            string? crashFile = CaptureCrashReport("RunPolishedInteractiveStartupAsync", ex);
            ShowOfflineCrashNotice("WindPark failed to initialize critical kernel services.", ex, crashFile);
            Shutdown(1);
        }
    }

    private void StartInteractiveStressTest()
    {
        _debugUiModeEnabled = _launchOptions.DebugUiOverride == true;
        DebugTag.SetEnabled(_debugUiModeEnabled);

        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
        string outputDir = _launchOptions.ScreenshotOutputDir
            ?? Path.Combine(repoRoot, "dist", "stress-reports");
        ulong seed = _launchOptions.StressTestSeed ?? StressTestScenarioBuilder.DefaultStressSeed;

        var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);
        var orchestrator = CreateOrchestrator(
            bundle: bundle,
            worldState: world,
            seed: seed,
            minutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            bypassChaosHolds: true,
            enableTickProfiling: true);

        StressTestScenarioBuilder.EnqueuePeakLoadStressors(orchestrator, baseTick: 0);

        var session = new SimulationSessionHost(
            mapTitle: $"{bundle.Map.DisplayName} [STRESS-TEST 48-UNIT]",
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId,
            saveRepository: null,
            activeSaveSlotId: null,
            autosaveIntervalTicks: 0,
            debugUiEnabled: _debugUiModeEnabled,
            readOnlyDemoMode: true,
            disableAutoSlowdownOnAlert: true);

        bool isPhased = _launchOptions.IsPhasedStressProfile;
        int watchedSensorCount = 0;
        int userRuleCount = 0;
        if (isPhased)
        {
            (watchedSensorCount, userRuleCount) = StressTestScenarioBuilder.SeedUltraHardAlertsAndWatchlist(session, seed);
        }
        else
        {
            userRuleCount = StressTestScenarioBuilder.SeedCustomAlertsAndWatchlist(session);
            watchedSensorCount = userRuleCount;
        }
        session.SetSpeedMultiplier(_launchOptions.StressTestSpeed);

        var profiler = new StressTestProfiler("WPF_UI", bundle.Map.MapId, seed);
        long lastFrameStamp = Stopwatch.GetTimestamp();
        double latestFrameMs = 0.0;
        int cachedSensorCount = ScadaSensorStatusBuilder.BuildAllSensors(session.CurrentSnapshot).Count;

        void OnRenderFrame(object? sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            latestFrameMs = Stopwatch.GetElapsedTime(lastFrameStamp, now).TotalMilliseconds;
            lastFrameStamp = now;
        }

        CompositionTarget.Rendering += OnRenderFrame;
        session.SnapshotUpdated += snap =>
        {
            profiler.RecordSample(
                tick: snap.Tick,
                totalTickMs: 0.0,
                engineTimingsMs: null,
                projectionMs: 0.0,
                turbineCount: snap.TurbineFleet.Turbines.Count,
                sensorCount: cachedSensorCount,
                controllerCount: snap.SystemHealth.Count,
                activeAlarmCount: snap.ActiveAlarms.Count,
                workOrderCount: snap.WorkEmergency.ActiveWorkOrderCount,
                wrenchHistoryCount: 0,
                uiFrameMs: latestFrameMs);
        };

        _audioService?.ResetSessionTracking();
        _sessionHost = session;
        var window = new MainWindow(
            session,
            _debugUiModeEnabled,
            saveRepository: null,
            onMenuSelectionRequested: HandleMenuSelectionFromActiveSession,
            audioService: _audioService)
        {
            SuppressModalDialogs = true
        };

        StressTestUiChurnDriver? churnDriver = isPhased
            ? new StressTestUiChurnDriver(
                mainWindow: window,
                session: session,
                recordPhaseMarker: profiler.RecordPhaseMarker,
                seed: seed,
                warmupSeconds: _launchOptions.StressTestWarmupSeconds,
                durationSeconds: _launchOptions.StressTestDurationSeconds)
            : null;

        if (_launchOptions.HasFixedScreenSize)
        {
            var fixedPlacement = MainWindowPlacementHelper.ResolveInitialPlacement(
                saved: null,
                fixedWidth: _launchOptions.FixedScreenWidth,
                fixedHeight: _launchOptions.FixedScreenHeight,
                primaryWorkArea: MainWindowPlacementHelper.GetPrimaryWorkArea(),
                virtualScreenBounds: MainWindowPlacementHelper.GetVirtualScreenBounds());
            MainWindowPlacementHelper.ApplyToWindow(window, fixedPlacement);
        }

        window.Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= OnRenderFrame;
            int uiChurnActions = 0;
            int serRuns = 0;
            double maxSerMs = 0.0;
            if (churnDriver is not null)
            {
                churnDriver.StopAndCleanup();
                uiChurnActions = churnDriver.ActionsExecuted;
                serRuns = churnDriver.SerializationRuns;
                maxSerMs = churnDriver.MaxSerializationMs;
                churnDriver.Dispose();
            }
            window.CloseAllStressChildWindows();
            int finalOpenChildWindows = WindPark.Contracts.Diagnostics.WindParkPerfEventSource.Log.OpenConsoleWindowCount;
            profiler.RecordStressMetadata(
                stressProfile: _launchOptions.StressTestProfile,
                watchedSensorCount: watchedSensorCount,
                userAlarmRuleCount: userRuleCount,
                uiChurnActionsExecuted: uiChurnActions,
                serializationStressRuns: serRuns,
                maxSerializationMs: maxSerMs,
                finalOpenChildWindowCount: finalOpenChildWindows);
            try
            {
                profiler.ExportReports(outputDir, "stress-ui");
            }
            catch
            {
                // Best-effort telemetry export on interactive stress-test exit.
            }

            if (!_isSwitchingSlots && ReferenceEquals(window, _activeMainWindow))
            {
                Shutdown(0);
            }
        };

        _activeMainWindow = window;
        MainWindow = window;
        window.Show();
        if (_launchOptions.StressTestOpenMimic || isPhased)
        {
            window.SelectPlantMimicTab();
        }
        window.Activate();
        session.Start();
        churnDriver?.Start();
    }

    private void StartInteractiveDemoSave()
    {
        string? savePath = _launchOptions.DemoSavePath;
        if (string.IsNullOrWhiteSpace(savePath) || !File.Exists(savePath))
        {
            throw new FileNotFoundException(
                $"--demo-mode requires an existing --save <path> file (got '{savePath ?? "(none)"}').");
        }

        // Suppress DebugTag overlays in --demo-mode unless explicitly requested on CLI.
        _debugUiModeEnabled = _launchOptions.DebugUiOverride == true;
        DebugTag.SetEnabled(_debugUiModeEnabled);

        string dataDir = MapPresetLoader.LocateDataDirectory();
        var saveDoc = SaveGameSerializer.Deserialize(File.ReadAllText(savePath));
        var session = CreateSessionFromSave(saveDoc, dataDir, readOnlyDemoMode: true, debugUiEnabled: _debugUiModeEnabled);
        session.SetPaused(true);

        _audioService?.ResetSessionTracking();
        _sessionHost = session;
        var window = new MainWindow(
            session,
            _debugUiModeEnabled,
            saveRepository: null,
            onMenuSelectionRequested: HandleMenuSelectionFromActiveSession,
            audioService: _audioService);

        if (_launchOptions.HasFixedScreenSize)
        {
            var fixedPlacement = MainWindowPlacementHelper.ResolveInitialPlacement(
                saved: null,
                fixedWidth: _launchOptions.FixedScreenWidth,
                fixedHeight: _launchOptions.FixedScreenHeight,
                primaryWorkArea: MainWindowPlacementHelper.GetPrimaryWorkArea(),
                virtualScreenBounds: MainWindowPlacementHelper.GetVirtualScreenBounds());
            MainWindowPlacementHelper.ApplyToWindow(window, fixedPlacement);
        }

        window.Closed += (_, _) =>
        {
            if (!_isSwitchingSlots && ReferenceEquals(window, _activeMainWindow))
            {
                Shutdown(0);
            }
        };

        _activeMainWindow = window;
        MainWindow = window;
        window.Show();
        if (_launchOptions.StressTestOpenMimic)
        {
            window.SelectPlantMimicTab();
        }
        window.Activate();
        session.Start();
    }

    private void StartLoadedSaveSlot(string slotId)
    {
        // Suppress DebugTag overlays in dev --load-slot profiling runs unless explicitly requested on CLI.
        _debugUiModeEnabled = _launchOptions.DebugUiOverride == true;
        DebugTag.SetEnabled(_debugUiModeEnabled);

        var saveRepo = _saveRepository ??= new SaveSlotRepository();
        var saveDoc = saveRepo.LoadSlot(slotId);
        if (saveDoc is null)
        {
            throw new FileNotFoundException(
                $"--load-slot could not find save slot '{slotId}' in '{saveRepo.SavesDirectory}'.");
        }

        string dataDir = MapPresetLoader.LocateDataDirectory();
        // Open in read-only benchmark mode (autosave disabled) so repeated profiling runs never mutate the player's save slot.
        var session = CreateSessionFromSave(saveDoc, dataDir, readOnlyDemoMode: true, debugUiEnabled: _debugUiModeEnabled);
        if (_launchOptions.RequestedSpeed.HasValue)
        {
            session.SetSpeedMultiplier(_launchOptions.RequestedSpeed.Value);
        }

        _audioService?.ResetSessionTracking();
        _sessionHost = session;
        var window = new MainWindow(
            session,
            _debugUiModeEnabled,
            saveRepository: null,
            onMenuSelectionRequested: HandleMenuSelectionFromActiveSession,
            audioService: _audioService);

        if (_launchOptions.HasFixedScreenSize)
        {
            var fixedPlacement = MainWindowPlacementHelper.ResolveInitialPlacement(
                saved: null,
                fixedWidth: _launchOptions.FixedScreenWidth,
                fixedHeight: _launchOptions.FixedScreenHeight,
                primaryWorkArea: MainWindowPlacementHelper.GetPrimaryWorkArea(),
                virtualScreenBounds: MainWindowPlacementHelper.GetVirtualScreenBounds());
            MainWindowPlacementHelper.ApplyToWindow(window, fixedPlacement);
        }

        window.Closed += (_, _) =>
        {
            if (!_isSwitchingSlots && ReferenceEquals(window, _activeMainWindow))
            {
                Shutdown(0);
            }
        };

        _activeMainWindow = window;
        MainWindow = window;
        window.Show();
        if (_launchOptions.StressTestOpenMimic)
        {
            window.SelectPlantMimicTab();
        }
        window.Activate();
        session.Start();
    }

    private async Task RunAutomatedScreenshotCaptureAsync()
    {
        try
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
            string manifestPath = _launchOptions.ScreenshotManifestPath
                ?? Path.Combine(repoRoot, "tools", "demo-screenshots", "manifests");
            string savesDir = _launchOptions.DemoSavesDir
                ?? Path.Combine(repoRoot, "dist", "demo-saves");
            string outputDir = _launchOptions.ScreenshotOutputDir
                ?? Path.Combine(repoRoot, "dist", "screenshots");

            var shots = ScreenshotManifestLoader.LoadAllShots(manifestPath, _launchOptions.ScreenshotOnlyFilter);
            if (shots.Count == 0)
            {
                Console.Error.WriteLine($"No screenshots matched filter '{_launchOptions.ScreenshotOnlyFilter ?? "*"}' in '{manifestPath}'.");
                Shutdown(2);
                return;
            }

            DebugTag.SetEnabled(false);
            bool isFiltered = !string.IsNullOrWhiteSpace(_launchOptions.ScreenshotOnlyFilter);
            Directory.CreateDirectory(outputDir);
            string logPath = Path.Combine(outputDir, "capture.log");
            var logLines = new List<string>();
            void WriteLog(string msg)
            {
                logLines.Add(msg);
                Console.WriteLine(msg);
            }

            try
            {
                var report = await ScreenshotCaptureHarness.RunAsync(
                    shots: shots,
                    savesDir: savesDir,
                    outputDir: outputDir,
                    dataDir: dataDir,
                    scaleFactor: _launchOptions.ScreenshotScale,
                    isFilteredRun: isFiltered,
                    createSessionFromSave: doc => CreateSessionFromSave(doc, dataDir, readOnlyDemoMode: true, debugUiEnabled: false),
                    audioService: _audioService!,
                    log: WriteLog);

                WriteLog(
                    $"Screenshot capture complete: {report.CapturedAssets.Count} PNG(s) written to '{outputDir}' " +
                    $"(scale={_launchOptions.ScreenshotScale}x, pruned={report.Pruned.DeletedFileCount} files).");
                File.WriteAllLines(logPath, logLines);
                Shutdown(0);
            }
            catch (Exception innerEx)
            {
                WriteLog($"Automated screenshot capture FAILED: {innerEx}");
                File.WriteAllLines(logPath, logLines);
                Shutdown(1);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Automated screenshot capture FAILED: {ex}");
            Shutdown(1);
        }
    }

    private async Task RunReleaseSmokeTestAsync()
    {
        string? outDir = _launchOptions.ScreenshotOutputDir;
        void WriteSmokeLog(string content, bool isError)
        {
            if (isError)
            {
                Console.Error.WriteLine(content);
            }
            else
            {
                Console.WriteLine(content);
            }

            if (!string.IsNullOrWhiteSpace(outDir))
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "release-smoke-test.log"), content);
            }
        }

        try
        {
            string baseDir = AppContext.BaseDirectory;
            string dataDir = Path.Combine(baseDir, "data");
            string mapsDir = Path.Combine(dataDir, "maps");
            string upgradeCatalogPath = Path.Combine(dataDir, "upgrades", "upgrade-catalog.json");
            string dispatchCatalogPath = Path.Combine(dataDir, "dispatch", "dispatch-catalog.json");

            if (!Directory.Exists(dataDir) || !Directory.Exists(mapsDir))
            {
                throw new DirectoryNotFoundException($"Bundled data/maps directory missing beside executable at '{mapsDir}'.");
            }
            if (!File.Exists(upgradeCatalogPath))
            {
                throw new FileNotFoundException($"Bundled upgrade catalog missing beside executable at '{upgradeCatalogPath}'.");
            }
            if (!File.Exists(dispatchCatalogPath))
            {
                throw new FileNotFoundException($"Bundled dispatch catalog missing beside executable at '{dispatchCatalogPath}'.");
            }

            var discoveredMaps = MapPresetLoader.DiscoverAllMaps(dataDir);
            if (discoveredMaps.Count == 0)
            {
                throw new InvalidOperationException($"No map presets discovered under '{mapsDir}'.");
            }

            WindPark.Contracts.Presets.LoadedMapBundle? defaultBundle = null;
            foreach (var map in discoveredMaps)
            {
                var loaded = MapPresetLoader.LoadMap(dataDir, map.MapId);
                if (string.Equals(map.MapId, MapPresetLoader.DefaultMapId, StringComparison.OrdinalIgnoreCase))
                {
                    defaultBundle = loaded;
                }
            }

            defaultBundle ??= MapPresetLoader.LoadMap(dataDir, discoveredMaps[0].MapId);

            var upgrades = UpgradeCatalog.LoadDefault(baseDir);
            if (upgrades.Items.Count == 0)
            {
                throw new InvalidOperationException("Upgrade catalog loaded zero items.");
            }

            var world = MapPresetLoader.CreateInitialWorld(defaultBundle);
            var orchestrator = CreateOrchestrator(
                bundle: defaultBundle,
                worldState: world,
                seed: defaultBundle.Map.DefaultSeed,
                minutesPerTick: defaultBundle.Map.SimulatedMinutesPerTick,
                bypassChaosHolds: false);

            await using var session = new SimulationSessionHost(
                mapTitle: defaultBundle.Map.DisplayName,
                orchestrator: orchestrator,
                mapId: defaultBundle.Map.MapId,
                saveRepository: null,
                activeSaveSlotId: null,
                autosaveIntervalTicks: 0,
                debugUiEnabled: false,
                readOnlyDemoMode: true);

            for (int i = 0; i < 5; i++)
            {
                await session.StepOnceAsync();
            }

            var snapshot = session.CurrentSnapshot;
            if (snapshot.Tick != 5)
            {
                throw new InvalidOperationException($"Expected tick 5 after smoke stepping, got {snapshot.Tick}.");
            }
            if (snapshot.TurbineFleet.Turbines.Count == 0)
            {
                throw new InvalidOperationException("Default map produced zero turbines.");
            }
            if (snapshot.SystemHealth.Count == 0)
            {
                throw new InvalidOperationException("Snapshot SystemHealth reported zero Tier-3 OT controllers.");
            }

            int sensorCount = ScadaSensorStatusBuilder.BuildAllSensors(snapshot).Count;
            if (sensorCount == 0)
            {
                throw new InvalidOperationException("ScadaSensorStatusBuilder returned zero sensors.");
            }

            int wpElementCount;
            var mainWindow = new MainWindow(session, enableDebugTags: false, audioService: _audioService)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -3200,
                Top = 0,
                ShowInTaskbar = false,
                ShowActivated = false
            };

            try
            {
                mainWindow.Show();
                mainWindow.UpdateLayout();
                wpElementCount = ScreenshotCalloutOverlay.DiscoverWpElementNames(mainWindow).Count;
                if (wpElementCount == 0)
                {
                    throw new InvalidOperationException("MainWindow exposed zero WP_* elements after layout.");
                }
            }
            finally
            {
                mainWindow.Close();
            }

            string summary = string.Join(
                Environment.NewLine,
                "RELEASE-SMOKE-OK",
                $"appVersion={DiagnosticExportHelper.ResolveAppVersion()}",
                $"baseDir={baseDir}",
                $"dataDir={dataDir}",
                $"mapCount={discoveredMaps.Count}",
                $"upgradeCount={upgrades.Items.Count}",
                $"tick={snapshot.Tick}",
                $"turbineCount={snapshot.TurbineFleet.Turbines.Count}",
                $"controllerCount={snapshot.SystemHealth.Count}",
                $"sensorCount={sensorCount}",
                $"wpElementCount={wpElementCount}");

            WriteSmokeLog(summary, isError: false);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            WriteSmokeLog($"RELEASE-SMOKE-FAILED: {ex}", isError: true);
            Shutdown(1);
        }
    }

    private async Task RunListCaptureTargetsAsync()
    {
        try
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle);
            var saveDoc = new SaveGameDocument(
                SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
                SaveId: "demo-list",
                MapId: bundle.Map.MapId,
                SavedAtIso: "2026-01-01T00:00:00Z",
                MasterSeed: bundle.Map.DefaultSeed,
                CurrentTick: 0,
                State: world,
                HistorianSummary: new SaveHistorianSummary(120, 0),
                MapTitle: bundle.Map.DisplayName,
                SimulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick);

            await using var session = CreateSessionFromSave(saveDoc, dataDir, readOnlyDemoMode: true, debugUiEnabled: false);
            var mainWindow = new MainWindow(session, enableDebugTags: false, audioService: _audioService)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -3200,
                Top = 0,
                ShowInTaskbar = false,
                ShowActivated = false
            };

            try
            {
                mainWindow.Show();
                mainWindow.UpdateLayout();
                var wpNames = ScreenshotCalloutOverlay.DiscoverWpElementNames(mainWindow);
                var lines = new List<string> { "=== Supported Dialog Keys (dialogKey) ===" };
                lines.AddRange(CaptureDialogFactory.SupportedDialogKeys.Select(static k => $"  {k}"));
                lines.Add(string.Empty);
                lines.Add($"=== Discovered MainWindow WP_* Elements ({wpNames.Count}) ===");
                lines.AddRange(wpNames.Select(static n => $"  {n}"));

                foreach (string line in lines)
                {
                    Console.WriteLine(line);
                }

                if (!string.IsNullOrWhiteSpace(_launchOptions.ScreenshotOutputDir))
                {
                    Directory.CreateDirectory(_launchOptions.ScreenshotOutputDir);
                    File.WriteAllLines(Path.Combine(_launchOptions.ScreenshotOutputDir, "capture-targets.log"), lines);
                }
            }
            finally
            {
                mainWindow.Close();
            }

            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"--list-targets FAILED: {ex}");
            Shutdown(1);
        }
    }

    private SimulationSessionHost CreateSessionFromSave(
        SaveGameDocument loadedDoc,
        string dataDir,
        bool readOnlyDemoMode,
        bool debugUiEnabled)
    {
        var bundle = MapPresetLoader.LoadMap(dataDir, loadedDoc.MapId);
        var orchestrator = CreateOrchestrator(
            bundle: bundle,
            worldState: loadedDoc.State,
            seed: loadedDoc.MasterSeed,
            minutesPerTick: loadedDoc.SimulatedMinutesPerTick);

        return new SimulationSessionHost(
            mapTitle: loadedDoc.MapTitle ?? bundle.Map.DisplayName,
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId,
            saveRepository: readOnlyDemoMode ? null : _saveRepository,
            activeSaveSlotId: null,
            restoredBuffers: loadedDoc.SessionBuffers,
            autosaveIntervalTicks: readOnlyDemoMode ? 0 : SimulationSessionHost.DefaultAutosaveIntervalTicks,
            debugUiEnabled: debugUiEnabled,
            customPlantName: loadedDoc.CustomPlantName,
            readOnlyDemoMode: readOnlyDemoMode);
    }

    private static SimulationOrchestrator CreateOrchestrator(
        WindPark.Contracts.Presets.LoadedMapBundle bundle,
        WindPark.Contracts.Domains.SimulationWorldState worldState,
        ulong seed,
        int minutesPerTick,
        bool bypassChaosHolds = false,
        bool enableTickProfiling = false)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map,
                bypassHoldPeriods: bypassChaosHolds),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads,
                turbineModels: bundle.TurbineModels,
                siteAccessMode: Enum.TryParse<WindPark.Contracts.Domains.SiteAccessMode>(bundle.Map.SiteAccessMode, true, out var accMode) ? accMode : WindPark.Contracts.Domains.SiteAccessMode.ONSHORE)
        ];

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: minutesPerTick,
            initialState: worldState,
            engines: engines,
            enforceWallClockWatchdog: !bypassChaosHolds,
            enableTickProfiling: enableTickProfiling);
    }

    private async Task StartOrResumeSlotAsync(GameMenuSelection selection)
    {
        if (selection.Action == GameMenuAction.EXIT_APP)
        {
            Shutdown(0);
            return;
        }

        // Immediately show a "LOADING ... PLEASE WAIT" status in the top informational banner
        // and let WPF paint a frame before heavy map/save/engine initialization runs.
        bool isResuming = selection.Action == GameMenuAction.RESUME_SLOT;
        if (_activeMainWindow is not null)
        {
            _activeMainWindow.ShowLoadingStatusBanner(isResuming);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
        }

        string dataDir = MapPresetLoader.LocateDataDirectory();
        var saveRepo = _saveRepository ??= new SaveSlotRepository();
        bool debugUiSnapshot = _debugUiModeEnabled;

        var (loadedDoc, session) = await Task.Run(() =>
        {
            SaveGameDocument? doc = isResuming
                ? saveRepo.LoadSlot(selection.SlotId)
                : null;

            string mapId = doc?.MapId ?? selection.MapId;
            var bundle = MapCatalogAdapter.LoadMapBundle(mapId, dataDir);
            _ = UpgradeCatalog.LoadDefault();
            ulong seed = doc?.MasterSeed ?? selection.CustomSeed ?? bundle.Map.DefaultSeed;
            var worldState = doc?.State ?? MapPresetLoader.CreateInitialWorld(bundle, startupSeed: seed);
            int minutesPerTick = doc?.SimulatedMinutesPerTick ?? bundle.Map.SimulatedMinutesPerTick;

            var orchestrator = CreateOrchestrator(bundle, worldState, seed, minutesPerTick);
            var host = new SimulationSessionHost(
                mapTitle: doc?.MapTitle ?? bundle.Map.DisplayName,
                orchestrator: orchestrator,
                mapId: bundle.Map.MapId,
                saveRepository: saveRepo,
                activeSaveSlotId: selection.SlotId,
                restoredBuffers: doc?.SessionBuffers,
                debugUiEnabled: debugUiSnapshot,
                customPlantName: doc?.CustomPlantName);

            return (doc, host);
        });

        session.DebugUiEnabledChanged += enabled => _debugUiModeEnabled = enabled;

        bool runHydration = true;
        bool walkthroughsEnabled = false;
        bool hasShownInitialScadaAlarm = true;
        if (_audioService is not null)
        {
            var prefs = _audioService.SettingsStore.Load();
            session.ConfigureAutosave(prefs.Autosave.Enabled, prefs.Autosave.IntervalHours, prefs.Autosave.SaveOnExit);
            runHydration = prefs.Startup.EnableStartupOnlineSequence;
            walkthroughsEnabled = prefs.Walkthrough.Enabled;
            hasShownInitialScadaAlarm = prefs.Startup.HasShownInitialScadaAlarm;
        }

        bool shouldEmitWelcomeAlarm = !UiWalkthroughCoordinator.IsSuppressed
            && _audioService is not null
            && (_pendingCleanStartWelcomeAlarm || !hasShownInitialScadaAlarm);
        if (UiWalkthroughCoordinator.ShouldRunFirstStartWarmUpTick(
                isFreshCareer: loadedDoc is null,
                currentTick: session.CurrentSnapshot.Tick,
                shouldEmitWelcomeAlarm: shouldEmitWelcomeAlarm,
                walkthroughsEnabled: walkthroughsEnabled))
        {
            await session.StepOnceAsync();
        }

        if (loadedDoc is null)
        {
            session.SaveNow(selection.SlotId);
        }

        if (shouldEmitWelcomeAlarm)
        {
            var welcomeAlarm = UiWalkthroughCatalog.CreateStartupWelcomeAlarm(session.CurrentSnapshot.Tick);
            session.TryInjectStartupWelcomeAlarm(welcomeAlarm);
            _pendingCleanStartWelcomeAlarm = false;
            try
            {
                var updatedPrefs = _audioService!.SettingsStore.Load();
                updatedPrefs.Startup.HasShownInitialScadaAlarm = true;
                _audioService.SettingsStore.Save(updatedPrefs);
            }
            catch
            {
                // Never block career startup if local settings persistence fails.
            }
        }

        var oldSession = _sessionHost;
        _audioService?.ResetSessionTracking();
        _sessionHost = session;

        // BL-054 Stage 6: Reuse the already-open MainWindow cleanly without window-close flicker!
        if (_activeMainWindow is not null)
        {
            _activeMainWindow.AttachSession(
                session,
                saveRepo,
                runOnlineHydration: runHydration,
                autoStartSession: true);
            _activeMainWindow.Activate();
        }
        else
        {
            var window = new MainWindow(
                session,
                _debugUiModeEnabled,
                saveRepo,
                HandleMenuSelectionFromActiveSession,
                _audioService);

            window.Closed += (_, _) =>
            {
                if (!_isSwitchingSlots && ReferenceEquals(window, _activeMainWindow))
                {
                    Shutdown(0);
                }
            };

            _activeMainWindow = window;
            MainWindow = window;
            window.Show();
            window.Activate();
            session.Start();
        }

        if (oldSession is not null && !ReferenceEquals(oldSession, session))
        {
            await oldSession.DisposeAsync();
        }
    }

    private async void HandleMenuSelectionFromActiveSession(GameMenuSelection selection)
    {
        if (selection.Action == GameMenuAction.RETURN_TO_CURRENT)
        {
            return;
        }

        _isSwitchingSlots = true;
        try
        {
            if (selection.Action == GameMenuAction.EXIT_APP)
            {
                Shutdown(0);
                return;
            }

            await StartOrResumeSlotAsync(selection);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Default.LogError("MENU_SLOT", "Failed to start or resume selected career slot.", ex);
            if (_activeMainWindow is { IsLoaded: true })
            {
                var errDialog = new ScadaMessageDialog(
                    title: "SESSION LOAD FAILED",
                    messageBody: $"Unable to load or initialize the selected plant session.\n\n{ex.Message}",
                    eyebrow: "WINDPARK // SESSION RECOVERY")
                {
                    Owner = _activeMainWindow
                };
                errDialog.ShowDialog();
            }
        }
        finally
        {
            _isSwitchingSlots = false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DiagnosticLogger.Default.LogInfo("SHUTDOWN", $"WindPark shutting down (exitCode={e.ApplicationExitCode}).");

        var host = _sessionHost;
        _sessionHost = null;
        if (host is not null)
        {
            try
            {
                // Execute async teardown off the shutting-down STA DispatcherSynchronizationContext
                // so worker thread continuations and autosave-on-exit complete before process exit.
                Task.Run(async () => await host.DisposeAsync().ConfigureAwait(false)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Default.LogError("SHUTDOWN", "Error while disposing active simulation session host.", ex);
            }
        }

        _audioService?.Dispose();
        _audioService = null;

        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;

        base.OnExit(e);
    }
}
