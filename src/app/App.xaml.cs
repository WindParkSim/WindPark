using System.Windows;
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
            if (_launchOptions.CleanStart)
            {
                LocalUserDataCleaner.Purge();
            }

            _saveRepository = new SaveSlotRepository();
            _audioService = new ScadaAudioService();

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
            MessageBox.Show(
                $"WindPark failed to initialize critical kernel services:\n\n{ex.Message}",
                "WindPark — Critical Startup Failure",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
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

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
        ];

        var orchestrator = new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: minutesPerTick,
            initialState: worldState,
            engines: engines,
            enforceWallClockWatchdog: true);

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
