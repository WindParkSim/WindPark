using System.IO;
using System.Windows;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Contracts.Supervision;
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
using WindPark.UI.ViewModels;

namespace WindPark.App;

public partial class App : Application
{
    private SaveSlotRepository? _saveRepository;
    private ScadaAudioService? _audioService;
    private LaunchOptions _launchOptions = new(false);
    private bool _debugUiModeEnabled;
    private ISimulationSessionHost? _sessionHost;
    private MainWindow? _activeMainWindow;
    private bool _isSwitchingSlots;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            _launchOptions = LaunchOptions.Parse(e.Args);
            if (_launchOptions.CleanStart && !_launchOptions.DemoMode)
            {
                LocalUserDataCleaner.Purge();
            }

            _saveRepository = new SaveSlotRepository();
            bool automatedHeadlessAudio = _launchOptions.CaptureScreenshots || _launchOptions.ListCaptureTargets;
            _audioService = new ScadaAudioService(
                enableDispatcherTimer: !automatedHeadlessAudio,
                suppressAllPlayback: automatedHeadlessAudio);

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

            if (_launchOptions.DemoMode)
            {
                StartInteractiveDemoSave();
                return;
            }

            var savedSettings = _audioService.SettingsStore.Load();
            _debugUiModeEnabled = _launchOptions.DebugUiOverride ?? savedSettings.Developer.DebugAndTestModeEnabled;
            DebugTag.SetEnabled(_debugUiModeEnabled);

            var menu = new GameMenuWindow(
                _saveRepository,
                activeSlotId: null,
                isStartupLaunch: true,
                audioService: _audioService,
                onDebugModeChanged: enabled => _debugUiModeEnabled = enabled);
            if (menu.ShowDialog() != true || menu.Result.Action == GameMenuAction.EXIT_APP)
            {
                Shutdown(0);
                return;
            }

            StartOrResumeSlot(menu.Result);
        }
        catch (Exception ex)
        {
            if (_launchOptions.CaptureScreenshots || _launchOptions.ListCaptureTargets)
            {
                Console.Error.WriteLine($"WindPark capture startup error: {ex}");
            }
            else
            {
                MessageBox.Show(
                    $"WindPark failed to initialize critical kernel services:\n\n{ex.Message}",
                    "WindPark — Critical Startup Failure",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            Shutdown(1);
        }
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
        int minutesPerTick)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: minutesPerTick,
            initialState: worldState,
            engines: engines,
            enforceWallClockWatchdog: true);
    }

    private void StartOrResumeSlot(GameMenuSelection selection)
    {
        if (selection.Action == GameMenuAction.EXIT_APP)
        {
            Shutdown(0);
            return;
        }

        string dataDir = MapPresetLoader.LocateDataDirectory();
        var saveRepo = _saveRepository ??= new SaveSlotRepository();
        SaveGameDocument? loadedDoc = selection.Action == GameMenuAction.RESUME_SLOT
            ? saveRepo.LoadSlot(selection.SlotId)
            : null;

        string mapId = loadedDoc?.MapId ?? selection.MapId;
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var worldState = loadedDoc?.State ?? MapPresetLoader.CreateInitialWorld(bundle);
        ulong seed = loadedDoc?.MasterSeed ?? selection.CustomSeed ?? bundle.Map.DefaultSeed;
        int minutesPerTick = loadedDoc?.SimulatedMinutesPerTick ?? bundle.Map.SimulatedMinutesPerTick;

        var orchestrator = CreateOrchestrator(bundle, worldState, seed, minutesPerTick);

        var session = new SimulationSessionHost(
            mapTitle: loadedDoc?.MapTitle ?? bundle.Map.DisplayName,
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId,
            saveRepository: saveRepo,
            activeSaveSlotId: selection.SlotId,
            restoredBuffers: loadedDoc?.SessionBuffers,
            debugUiEnabled: _debugUiModeEnabled,
            customPlantName: loadedDoc?.CustomPlantName);

        session.DebugUiEnabledChanged += enabled => _debugUiModeEnabled = enabled;

        if (_audioService is not null)
        {
            var autosavePrefs = _audioService.SettingsStore.Load().Autosave;
            session.ConfigureAutosave(autosavePrefs.Enabled, autosavePrefs.IntervalHours, autosavePrefs.SaveOnExit);
        }

        if (loadedDoc is null)
        {
            session.SaveNow(selection.SlotId);
        }

        _audioService?.ResetSessionTracking();
        _sessionHost = session;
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

    private async void HandleMenuSelectionFromActiveSession(GameMenuSelection selection)
    {
        if (selection.Action == GameMenuAction.RETURN_TO_CURRENT)
        {
            return;
        }

        _isSwitchingSlots = true;
        try
        {
            var oldWindow = _activeMainWindow;
            var oldSession = _sessionHost;
            _activeMainWindow = null;
            _sessionHost = null;

            oldWindow?.Close();
            if (oldSession is not null)
            {
                await oldSession.DisposeAsync();
            }

            if (selection.Action == GameMenuAction.EXIT_APP)
            {
                Shutdown(0);
                return;
            }

            StartOrResumeSlot(selection);
        }
        finally
        {
            _isSwitchingSlots = false;
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_sessionHost is not null)
        {
            await _sessionHost.DisposeAsync();
            _sessionHost = null;
        }

        _audioService?.Dispose();
        _audioService = null;

        base.OnExit(e);
    }
}
