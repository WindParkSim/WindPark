using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Debug;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class MainWindow : Window
{
    private ISimulationSessionHost _session;
    private SaveSlotRepository? _saveRepository;
    private readonly Action<GameMenuSelection>? _onMenuSelectionRequested;
    private readonly ScadaAudioService _audioService;
    private readonly bool _ownsAudioService;
    private ScadaMainViewModel _viewModel;
    private readonly PlantGridDiagramRenderer _plantDiagramRenderer = new();
    private readonly GridForecastChartRenderer _marketForecastRenderer = new();
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private StatusBarHintTracker? _hintTracker;
    private bool _diagramAnimHookAttached;
    private long _lastDiagramAnimTimestamp;
    private TimeSpan _lastDiagramRenderingTime = TimeSpan.MinValue;
    private long _lastOverviewVisualsTimestamp;
    private bool _perfRenderHookAttached;
    private long _lastPerfRenderTimestamp;
    private long _lastDispatcherProbeTimestamp;
    private int _dispatcherLagProbePending;
    private string? _cachedMimicMapId;
    private WindPark.Contracts.Presets.MapPreset? _cachedMimicMapPreset;
    private ScadaSnapshot _latestSnapshot;
    private bool _isApplyingSnapshot;
    private bool _debugUiEnabled;
    private volatile bool _isClosed;
    private ScadaBootHydrationSequencer? _bootHydrationSequencer;
    private TurbineDetailWindow? _detailWindow;
    private FleetAutomationWindow? _fleetAutomationWindow;
    private PlantPoliciesWindow? _plantPoliciesWindow;
    private BessGridControlWindow? _bessGridControlWindow;
    private BessControlsWindow? _bessControlsWindow;
    private LogisticsStatusWindow? _logisticsStatusWindow;
    private FarmExpansionWindow? _farmExpansionWindow;
    private CrewResourceStatusWindow? _crewStatusWindow;
    private DebugControlsWindow? _debugControlsWindow;
    private AlertsManagementWindow? _alertsManagementWindow;
    private OtControllersWindow? _otControllersWindow;
    private FinancialReportWindow? _financialReportWindow;
    private ContractsWindow? _contractsWindow;
    private PlantDashboardsWindow? _plantDashboardsWindow;
    private PlantMimicWindow? _plantMimicWindow;
    private readonly SiteWakeMapRenderer _wakeMapRenderer = new();
    private ControlRoomHelpWindow? _helpWindow;
    private SensorDetailWindow? _stressSensorDetailWindow;
    private readonly Dictionary<string, SensorDetailWindow> _openSensorDetailWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OtControllerDetailWindow> _openOtControllerDetailWindows = new(StringComparer.OrdinalIgnoreCase);
    private DispatchOrderWindow? _stressDispatchWindow;
    private readonly Dictionary<string, AlarmStickyNoteWindow> _alarmStickyNotes = new(StringComparer.OrdinalIgnoreCase);
    private int _stickyNoteCascadeIndex;
    private bool _isPanningPlantDiagram;
    private Point _lastPlantDiagramPanPoint;
    private string? _lastShownAuthorityFineId;
    private bool _authorityFineDialogOpen;
    private string? _lastShownCrewResignationId;
    private bool _crewResignationDialogOpen;
    private string? _lastMapClickedTurbineId;
    private DateTime _lastMapClickUtc = DateTime.MinValue;
    private double _mapZoom = 1.0;
    private double _mapPanX;
    private double _mapPanY;
    private bool _isPanningMap;
    private Point _lastPanPoint;
    private int _lastRenderedTurbineCount = -1;
    private int _wakeConeMode; // 0 = All, 1 = Selected Only, 2 = Off
    private SiteWindSparkMode _windSparkMode = SiteWindSparkMode.On;

    /// <summary>
    /// When true (interactive launches without --fixed-screen-size=WxH), persists window bounds and
    /// maximized state to user-settings.json on window close (BL-079).
    /// </summary>
    public bool PersistWindowPlacementOnClose { get; set; }

    /// <summary>
    /// When true (automated stress tests), suppresses blocking modal popups such as authority fines
    /// by acknowledging them immediately so scripted runs never stall.
    /// </summary>
    public bool SuppressModalDialogs { get; set; }

    public MainWindow(
        ISimulationSessionHost session,
        bool enableDebugTags = false,
        SaveSlotRepository? saveRepository = null,
        Action<GameMenuSelection>? onMenuSelectionRequested = null,
        ScadaAudioService? audioService = null)
    {
        // Set debug tag mode BEFORE InitializeComponent so every control and lazy TabItem initializes cleanly.
        DebugTag.SetEnabled(enableDebugTags);

        InitializeComponent();
        AppIconHelper.AttachNativeWindowIcon(this);
        DialogSizeMemory.TrackOwnerWindow(this);
        _session = session;
        _saveRepository = saveRepository;
        _onMenuSelectionRequested = onMenuSelectionRequested;
        _ownsAudioService = audioService is null;
        _audioService = audioService ?? new ScadaAudioService();
        _debugUiEnabled = enableDebugTags;
        _viewModel = CreateBoundViewModel(session, enableDebugTags);
        if (!_session.IsStandbyMode)
        {
            var savedPrefs = _audioService.SettingsStore.Load();
            _viewModel.ApplySensorsSummaryDefaultView(savedPrefs.SensorsSummaryDefaultView);
        }
        SyncOperationalTabVisibility();
        _latestSnapshot = session.CurrentSnapshot;
        DataContext = _viewModel;

        ApplyDebugUiMode(enableDebugTags, redraw: false);
        if (_session.IsStandbyMode)
        {
            SetBootStandbyState();
        }

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            ApplyCoalescedSnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshMainMs);
        _lastDiagramAnimTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

        WindParkPerfEventSource.Log.ProfilingStateChanged += OnProfilingStateChanged;
        if (WindParkPerfEventSource.Log.IsProfilingActive)
        {
            SetPerfRenderSamplingAttached(true);
        }

        SubscribeToSession(_session);
        WindPark.UI.Theme.ScadaThemeManager.ThemeChanged += OnThemeChanged;
        PopoutWindowRegistry.PopoutStateChanged += OnPopoutStateChanged;
        _hintTracker = new StatusBarHintTracker(this, hint => _viewModel?.SetContextualHint(hint));
        Loaded += (_, _) =>
        {
            SyncViewMenuSelectionStates();
            RedrawVisuals();
            SyncDiagramAnimationHook();
        };
        StateChanged += (_, _) => SyncDiagramAnimationHook();
        Closing += (_, e) =>
        {
            if (!e.Cancel && PersistWindowPlacementOnClose && IsLoaded)
            {
                try
                {
                    var latest = _audioService.SettingsStore.Load();
                    latest.Window = MainWindowPlacementHelper.CaptureFromWindow(this);
                    _audioService.SettingsStore.Save(latest);
                }
                catch
                {
                    // Best-effort window placement persistence on shutdown.
                }
            }
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            WindParkPerfEventSource.Log.ProfilingStateChanged -= OnProfilingStateChanged;
            SetPerfRenderSamplingAttached(false);
            SetDiagramAnimationAttached(false);
            _snapshotCoalescer.Cancel();
            _hintTracker?.Dispose();
            _hintTracker = null;
            StopAndDisposeBootHydration();
            PopoutWindowRegistry.PopoutStateChanged -= OnPopoutStateChanged;
            WindPark.UI.Theme.ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            UnsubscribeFromSession(_session);
            if (!_session.IsStandbyMode && _session.AutosaveOnExit)
            {
                _session.SaveNow();
            }
            CloseAllChildWindows();
            _viewModel.DetachAudioHandlers();
            _audioService.StopPreview();
            if (_ownsAudioService)
            {
                _audioService.Dispose();
            }
        };
    }

    /// <summary>
    /// Immediately switches the informational top banner to a "LOADING ... PLEASE WAIT" message
    /// right after the player clicks Start New Map / Load Map while map &amp; engine data initialize.
    /// </summary>
    public void ShowLoadingStatusBanner(bool isResuming)
    {
        _viewModel.SetLoadingBannerState(true, isResuming);
    }

    /// <summary>
    /// Reuses this MainWindow cleanly when transitioning from Standby to a career or switching save slots (BL-054).
    /// Eliminates window-close flicker and optionally plays the UI-only staggered "Plant Coming Online" hydration sequence.
    /// </summary>
    public void AttachSession(
        ISimulationSessionHost newSession,
        SaveSlotRepository? saveRepository = null,
        bool runOnlineHydration = false,
        bool autoStartSession = true)
    {
        ArgumentNullException.ThrowIfNull(newSession);

        bool willStartHydration = runOnlineHydration && !newSession.IsStandbyMode;
        StopAndDisposeBootHydration(restoreVisuals: !willStartHydration);
        CloseAllChildWindows();
        UnsubscribeFromSession(_session);
        _viewModel.DetachAudioHandlers();

        _session = newSession;
        if (saveRepository is not null)
        {
            _saveRepository = saveRepository;
        }
        _lastShownAuthorityFineId = null;
        _lastShownCrewResignationId = null;
        _lastRenderedTurbineCount = -1;
        _mapZoom = 1.0;
        _mapPanX = 0.0;
        _mapPanY = 0.0;
        _plantDiagramRenderer.ResetZoomAndPan(PlantDiagramCanvas);
        SyncPlantDiagramResetButton();
        ResetLeftColumnSplitterRatio();

        // Hold simulation paused BEFORE ViewModel creation & session.Start() when hydrating so RunLoopAsync
        // cannot race tick 0->1 and the UI never flashes full-bright "PLANT ONLINE / 1X" for one frame.
        if (willStartHydration)
        {
            _session.SetPaused(true);
        }

        _viewModel = CreateBoundViewModel(newSession, _debugUiEnabled);
        SyncOperationalTabVisibility();
        _latestSnapshot = newSession.CurrentSnapshot;

        if (willStartHydration)
        {
            _bootRevealedElements.Clear();
            SetBootStandbyState();
            _viewModel.SetBootHydrationBannerState(true, "Establishing SCADA telemetry channels...");
        }

        DataContext = _viewModel;
        SubscribeToSession(_session);

        ApplyDebugUiMode(_debugUiEnabled, redraw: false);

        if (autoStartSession && !_session.IsStandbyMode)
        {
            _session.Start();
        }

        if (willStartHydration)
        {
            StartBootHydrationSequence();
        }
        else if (_session.IsStandbyMode)
        {
            SetBootStandbyState();
            RedrawVisuals();
        }
        else
        {
            RedrawVisuals();
            SyncDiagramAnimationHook();
            UiDispatcher.Post(Dispatcher, TryStartMainWalkthrough, () => _isClosed);
        }
    }

    private void TryStartMainWalkthrough()
    {
        UiWalkthroughCoordinator.TryStart(
            this,
            UiWalkthroughCatalog.MainConsoleSurfaceId,
            _session,
            _audioService.SettingsStore,
            onBeforeStepDisplay: ApplyMainWalkthroughStepAction);
    }

    private void ApplyMainWalkthroughStepAction(UiWalkthroughStep step)
    {
        switch (step.StepActionId)
        {
            case UiWalkthroughCatalog.ActionSelectWelcomeAlarm:
                var welcomeMsg = _viewModel.ActiveMessages.FirstOrDefault(a =>
                    string.Equals(a.EventId, UiWalkthroughCatalog.WelcomeAlarmEventId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.AlarmCodeDisplay, UiWalkthroughCatalog.WelcomeAlarmCode, StringComparison.OrdinalIgnoreCase));
                if (welcomeMsg is not null)
                {
                    _viewModel.ActiveBrowserTab = ScadaAlertsBrowserTab.Messages;
                    _viewModel.ToggleAlertRowExpansion(welcomeMsg);
                    UpdateLayout();
                    break;
                }
                var welcomeAlarm = _viewModel.ActiveAlarms.FirstOrDefault(a =>
                    string.Equals(a.EventId, UiWalkthroughCatalog.WelcomeAlarmEventId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.AlarmCodeDisplay, UiWalkthroughCatalog.WelcomeAlarmCode, StringComparison.OrdinalIgnoreCase));
                if (welcomeAlarm is not null)
                {
                    _viewModel.ActiveBrowserTab = ScadaAlertsBrowserTab.Alerts;
                    _viewModel.ToggleAlertRowExpansion(welcomeAlarm);
                    UpdateLayout();
                }
                break;

            case UiWalkthroughCatalog.ActionShowSiteOverviewTab:
                if (!WP_MAP_TAB_OVERVIEW.IsSelected)
                {
                    WP_MAP_TABS_CONTROL.SelectedItem = WP_MAP_TAB_OVERVIEW;
                }
                UpdateLayout();
                RedrawVisuals();
                break;

            case UiWalkthroughCatalog.ActionShowPlantMimicTab:
                if (!WP_MAP_TAB_PLANT_DIAGRAM.IsSelected)
                {
                    WP_MAP_TABS_CONTROL.SelectedItem = WP_MAP_TAB_PLANT_DIAGRAM;
                }
                UpdateLayout();
                DrawPlantDiagram();
                break;

            case UiWalkthroughCatalog.ActionShowDispatchTab:
                UpdateLayout();
                break;
        }
    }

    private ScadaMainViewModel CreateBoundViewModel(ISimulationSessionHost session, bool enableDebugTags)
    {
        var vm = new ScadaMainViewModel(session, enableDebugTags, _audioService)
        {
            ConfirmUnitEmergencyStop = ConfirmUnitEmergencyStop,
            ConfirmFleetEmergencyStop = ConfirmFleetEmergencyStop,
            ConfirmRemoveLoto = ConfirmLotoRemoval,
            ConfirmRemoveElectricalLoto = ConfirmLotoRemoval,
            OpenTurbineDetailRequested = OpenTurbineDetailWindow,
            PopOutAlarmRequested = row => PopOutAlarmStickyNote(row)
        };
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.NewAlertArrived += OnNewAlertArrived;
        vm.NewMessageArrived += OnNewMessageArrived;
        vm.NewLeftRailLogArrived += OnNewLeftRailLogArrived;
        return vm;
    }

    private void OnNewAlertArrived() =>
        UiDispatcher.Marshal(Dispatcher, () => TriggerBrowserTabFlash(WP_ALERTS_TAB_BTN, isAlert: true), () => _isClosed);

    private void OnNewMessageArrived() =>
        UiDispatcher.Marshal(Dispatcher, () => TriggerBrowserTabFlash(WP_MESSAGES_TAB_BTN, isAlert: false), () => _isClosed);

    private void OnNewLeftRailLogArrived() =>
        UiDispatcher.Marshal(Dispatcher, TriggerLeftRailLogTabFlash, () => _isClosed);

    private void TriggerLeftRailLogTabFlash()
    {
        if (WP_TAB_OPERATIONAL_LOG is null || WP_TAB_OPERATIONAL_LOG.IsSelected || !SystemParameters.ClientAreaAnimation) return;
        var pal = WindPark.UI.Theme.ScadaThemeManager.CurrentPalette;
        var baseColor = pal.BgTabInactive.Color;
        var flashColor = pal.AccentSteelBg.Color;
        var brush = new SolidColorBrush(baseColor);
        WP_TAB_OPERATIONAL_LOG.Background = brush;
        var anim = new ColorAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1100) };
        anim.KeyFrames.Add(new LinearColorKeyFrame(flashColor, KeyTime.FromPercent(0.28)));
        anim.KeyFrames.Add(new LinearColorKeyFrame(baseColor, KeyTime.FromPercent(1.0)));
        anim.Completed += (_, _) => WP_TAB_OPERATIONAL_LOG.ClearValue(Control.BackgroundProperty);
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    private static void TriggerBrowserTabFlash(Button? tabBtn, bool isAlert)
    {
        if (tabBtn is null || !SystemParameters.ClientAreaAnimation) return;
        if (tabBtn.Template?.FindName("FlashOverlay", tabBtn) is not Border overlay) return;

        var pal = WindPark.UI.Theme.ScadaThemeManager.CurrentPalette;
        var flashBg = isAlert ? pal.AccentCritBg : pal.AccentSteelBg;
        var flashBar = isAlert ? pal.Priority1Bg : pal.AccentSteel;

        overlay.Background = new SolidColorBrush(Color.FromArgb(0, flashBg.Color.R, flashBg.Color.G, flashBg.Color.B));
        overlay.BorderBrush = new SolidColorBrush(Color.FromArgb(0, flashBar.Color.R, flashBar.Color.G, flashBar.Color.B));

        var bgAnim = new ColorAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1100) };
        bgAnim.KeyFrames.Add(new LinearColorKeyFrame(flashBg.Color, KeyTime.FromPercent(0.28)));
        bgAnim.KeyFrames.Add(new LinearColorKeyFrame(Color.FromArgb(0, flashBg.Color.R, flashBg.Color.G, flashBg.Color.B), KeyTime.FromPercent(1.0)));

        var barAnim = new ColorAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1100) };
        barAnim.KeyFrames.Add(new LinearColorKeyFrame(flashBar.Color, KeyTime.FromPercent(0.28)));
        barAnim.KeyFrames.Add(new LinearColorKeyFrame(Color.FromArgb(0, flashBar.Color.R, flashBar.Color.G, flashBar.Color.B), KeyTime.FromPercent(1.0)));

        ((SolidColorBrush)overlay.Background).BeginAnimation(SolidColorBrush.ColorProperty, bgAnim);
        ((SolidColorBrush)overlay.BorderBrush).BeginAnimation(SolidColorBrush.ColorProperty, barAnim);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ScadaMainViewModel.SelectedTurbineId))
        {
            if (!_isApplyingSnapshot)
            {
                DrawSiteWakeMap();
            }
            _detailWindow?.FocusTurbine(_viewModel.SelectedTurbineId);
        }
    }

    private void SubscribeToSession(ISimulationSessionHost session)
    {
        session.SnapshotUpdated += OnSnapshotUpdated;
        session.SpeedAutoResetTo1x += OnSpeedAutoResetTo1x;
        session.WatchedSensorsChanged += OnWatchedSensorsChanged;
        session.SessionSaved += OnSessionSaved;
        session.DebugUiEnabledChanged += OnDebugUiEnabledChanged;
        session.PlaybackStateChanged += OnPlaybackStateChanged;
        session.ActiveLocaleChanged += OnActiveLocaleChanged;
    }

    private void UnsubscribeFromSession(ISimulationSessionHost session)
    {
        session.SnapshotUpdated -= OnSnapshotUpdated;
        session.SpeedAutoResetTo1x -= OnSpeedAutoResetTo1x;
        session.WatchedSensorsChanged -= OnWatchedSensorsChanged;
        session.SessionSaved -= OnSessionSaved;
        session.DebugUiEnabledChanged -= OnDebugUiEnabledChanged;
        session.PlaybackStateChanged -= OnPlaybackStateChanged;
        session.ActiveLocaleChanged -= OnActiveLocaleChanged;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.NewAlertArrived -= OnNewAlertArrived;
        _viewModel.NewMessageArrived -= OnNewMessageArrived;
        _viewModel.NewLeftRailLogArrived -= OnNewLeftRailLogArrived;
    }

    private void OnActiveLocaleChanged(string _) =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            SyncViewMenuSelectionStates();
            if (_alarmStickyNotes.Count > 0)
            {
                foreach (var note in _alarmStickyNotes.Values.ToList())
                {
                    note.RefreshFromSnapshot(_latestSnapshot);
                }
            }
        }, () => _isClosed);

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            WP_TAB_OPERATIONAL_LOG?.ClearValue(Control.BackgroundProperty);
            RedrawVisuals();
        }, () => _isClosed);

    private void OnPlaybackStateChanged() =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.SyncPlaybackState();
            SyncDiagramAnimationHook();
        }, () => _isClosed);

    private void CloseAllChildWindows()
    {
        _detailWindow?.Close();
        _fleetAutomationWindow?.Close();
        _plantPoliciesWindow?.Close();
        _bessGridControlWindow?.Close();
        _bessControlsWindow?.Close();
        _logisticsStatusWindow?.Close();
        _farmExpansionWindow?.Close();
        _crewStatusWindow?.Close();
        _debugControlsWindow?.Close();
        _alertsManagementWindow?.Close();
        _otControllersWindow?.Close();
        _financialReportWindow?.Close();
        _contractsWindow?.Close();
        _plantDashboardsWindow?.Close();
        _plantMimicWindow?.Close();
        PopoutWindowRegistry.CloseAll();
        _helpWindow?.Close();
        _stressSensorDetailWindow?.Close();
        foreach (var sensWin in _openSensorDetailWindows.Values.ToList())
        {
            sensWin.Close();
        }
        _openSensorDetailWindows.Clear();
        foreach (var ctrlWin in _openOtControllerDetailWindows.Values.ToList())
        {
            ctrlWin.Close();
        }
        _openOtControllerDetailWindows.Clear();
        _stressDispatchWindow?.Close();
        foreach (var note in _alarmStickyNotes.Values.ToList())
        {
            note.Close();
        }
        _alarmStickyNotes.Clear();
        Keyboard.ClearFocus();
        Focus();
    }

    public IReadOnlyCollection<AlarmStickyNoteWindow> OpenAlarmStickyNotes => _alarmStickyNotes.Values;

    private void PopOutSelectedAlarmStickyNote_Click(object sender, RoutedEventArgs e)
    {
        PopOutAlarmStickyNote(_viewModel.SelectedAlarm);
    }

    public AlarmStickyNoteWindow? PopOutAlarmStickyNote(AlarmRowItem? alarm)
    {
        if (alarm is null) return null;
        return PopOutAlarmStickyNote(alarm.RawEvent, alarm.AlarmCodeDisplay);
    }

    public AlarmStickyNoteWindow? PopOutAlarmStickyNote(WindPark.Contracts.Common.EventEnvelope? rawEvent, string? alarmCodeDisplay = null)
    {
        if (rawEvent is null) return null;

        if (_alarmStickyNotes.TryGetValue(rawEvent.EventId, out var existing) && existing.IsLoaded)
        {
            existing.RefreshFromSnapshot(_latestSnapshot);
            existing.Activate();
            return existing;
        }

        var note = new AlarmStickyNoteWindow(
            rawEvent,
            _latestSnapshot,
            HandleAlarmEntityNavigation,
            () => WindPark.Adapters.Catalog.MessageCatalog.ForLocale(_session.ActiveLocale))
        {
            Owner = this
        };

        double offset = (_stickyNoteCascadeIndex % 8) * 26.0;
        _stickyNoteCascadeIndex++;
        note.Left = Left + 324.0 + offset;
        note.Top = Top + 112.0 + offset;

        string eventId = rawEvent.EventId;
        _alarmStickyNotes[eventId] = note;
        note.Closed += (_, _) => _alarmStickyNotes.Remove(eventId);
        note.Show();
        string code = !string.IsNullOrWhiteSpace(alarmCodeDisplay)
            ? alarmCodeDisplay
            : (string.IsNullOrWhiteSpace(rawEvent.AlarmCode) ? "EVT-000" : rawEvent.AlarmCode);
        _viewModel.SetStatusMessage($"Detached alert {code} as a draggable reminder note.");
        return note;
    }

    private void AlarmLongCard_PopOutNoteClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AlarmHistoryRowItem hist && hist.RawEvent is not null)
        {
            PopOutAlarmStickyNote(hist.RawEvent, hist.AlarmCode);
            e.Handled = true;
        }
    }

    private const double BootStandbyDimOpacity = 0.10;
    private readonly HashSet<UIElement> _bootRevealedElements = new();

    private void StartBootHydrationSequence()
    {
        StopAndDisposeBootHydration(restoreVisuals: false);
        _bootRevealedElements.Clear();

        // Start non-alarm sections dimmed like dark standby telemetry channels awaiting network packets.
        // Alarms (WP_ALARMS_PANEL), Top Status Banner & Top/Footer bars stay immediately live (1.0 opacity) with ZERO delay!
        SetBootStandbyState();
        _viewModel.SetBootHydrationBannerState(true, "Establishing SCADA telemetry channels...");

        _bootHydrationSequencer = new ScadaBootHydrationSequencer(
            _session,
            resumeRunningOnComplete: true,
            useDispatcherTimer: true);
        _bootHydrationSequencer.StepChanged += ApplyBootHydrationStep;
        _bootHydrationSequencer.Completed += OnBootHydrationCompleted;
        _bootHydrationSequencer.Begin();
    }

    private void OnBootHydrationCompleted() =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            RestoreAllBootElementsImmediate();
            _viewModel.SetBootVisibleTurbineLimit(null);
            _viewModel.SetBootHydrationBannerState(false);
            _viewModel.SyncPlaybackState();
            _audioService.PlayAckClickCue();
            _viewModel.SetStatusMessage($"SCADA telemetry online for {_session.EffectivePlantName}.");
            RedrawVisuals();
            TryStartMainWalkthrough();
            _viewModel.SyncPlaybackState();
        }, () => _isClosed);

    private void SetBootStandbyState()
    {
        _viewModel.SetBootVisibleTurbineLimit(0);
        SiteWakeCanvas.Children.Clear();
        WP_POWER_BALANCE_CANVAS?.Children.Clear();

        DimBootElement(WP_TABS_CARD, 0.22);
        DimBootElement(WP_PLANT_STATS_CARD, 0.16);
        DimBootElement(WP_PLANT_STAT_CASH, BootStandbyDimOpacity);
        DimBootElement(WP_PLANT_STAT_BALANCE, BootStandbyDimOpacity);
        DimBootElement(WP_PLANT_STAT_MARKET, BootStandbyDimOpacity);
        DimBootElement(WP_GLOBAL_ACTIONS_CARD, BootStandbyDimOpacity);
        DimBootElement(WP_SYS_SWITCHYARD_CARD, BootStandbyDimOpacity);
        DimBootElement(WP_WO_DISPATCH_CARD, BootStandbyDimOpacity);
        DimBootElement(WP_DETAIL_HEADER_BLOCK, BootStandbyDimOpacity);
        DimBootElement(WP_DETAIL_EMPTY_FLEET_CARD, BootStandbyDimOpacity);
        DimBootElement(WP_MAP_CARD, 0.14);
    }

    private static void DimBootElement(UIElement? element, double opacity)
    {
        if (element is null) return;
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = opacity;
    }

    private void RevealBootElement(UIElement? element, int durationMs = 150)
    {
        if (element is null || !_bootRevealedElements.Add(element))
        {
            return;
        }

        double from = element.Opacity;
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = 1.0;
        var anim = new DoubleAnimation(from, 1.0, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        element.BeginAnimation(OpacityProperty, anim);
    }

    private void RestoreAllBootElementsImmediate()
    {
        UIElement?[] all =
        [
            WP_TABS_CARD,
            WP_PLANT_STATS_CARD,
            WP_PLANT_STAT_CASH,
            WP_PLANT_STAT_BALANCE,
            WP_PLANT_STAT_MARKET,
            WP_GLOBAL_ACTIONS_CARD,
            WP_SYS_SWITCHYARD_CARD,
            WP_WO_DISPATCH_CARD,
            WP_DETAIL_HEADER_BLOCK,
            WP_DETAIL_EMPTY_FLEET_CARD,
            WP_MAP_CARD
        ];
        foreach (var el in all)
        {
            if (el is null) continue;
            el.BeginAnimation(OpacityProperty, null);
            el.Opacity = 1.0;
        }
        _bootRevealedElements.Clear();
    }

    private void ApplyBootHydrationStep(ScadaBootHydrationStep step)
    {
        if (_bootHydrationSequencer is null || _isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            UiDispatcher.Marshal(Dispatcher, () => ApplyBootHydrationStep(step), () => _isClosed);
            return;
        }

        _viewModel.SetStatusMessage(step.StatusMessage);

        if (step.Wave == ScadaBootHydrationWave.ONLINE)
        {
            RestoreAllBootElementsImmediate();
            _viewModel.SetBootVisibleTurbineLimit(null);
            _viewModel.SetBootHydrationBannerState(false);
            RedrawVisuals();
            return;
        }

        _viewModel.SetBootHydrationBannerState(true, step.StatusMessage);

        // Stage 2: Turbine Matrix streams in row-by-row/batch-by-batch (auto-selecting first turbine).
        if (step.Wave >= ScadaBootHydrationWave.STAGE_2_TURBINE_MATRIX)
        {
            RevealBootElement(WP_TABS_CARD, 140);
            _viewModel.SetBootVisibleTurbineLimit(step.VisibleTurbineCount);
        }

        // Stage 3: Overview panel parts come alive sequentially.
        if (step.OverviewSubStep >= 1)
        {
            RevealBootElement(WP_PLANT_STATS_CARD, 120);
            RevealBootElement(WP_PLANT_STAT_CASH, 150);
        }
        if (step.OverviewSubStep >= 2)
        {
            RevealBootElement(WP_PLANT_STAT_BALANCE, 150);
            RevealBootElement(WP_PLANT_STAT_MARKET, 150);
            DrawPlantOverviewVisuals(force: true);
        }
        if (step.OverviewSubStep >= 3)
        {
            RevealBootElement(WP_GLOBAL_ACTIONS_CARD, 160);
        }
        if (step.OverviewSubStep >= 4)
        {
            RevealBootElement(WP_WO_DISPATCH_CARD, 160);
        }
        if (step.OverviewSubStep >= 5)
        {
            RevealBootElement(WP_SYS_SWITCHYARD_CARD, 160);
        }

        // Stage 4: Selected Turbine Details panel comes alive.
        if (step.DetailsOnline)
        {
            RevealBootElement(WP_DETAIL_HEADER_BLOCK, 180);
            RevealBootElement(WP_DETAIL_EMPTY_FLEET_CARD, 180);
        }

        // Stage 5: 2D Site Map & Historian render online last!
        if (step.MapOnline)
        {
            bool newlyRevealed = !_bootRevealedElements.Contains(WP_MAP_CARD);
            RevealBootElement(WP_MAP_CARD, 220);
            if (newlyRevealed)
            {
                RedrawVisuals();
            }
        }
    }

    private void StopAndDisposeBootHydration(bool restoreVisuals = true)
    {
        if (_bootHydrationSequencer is not null)
        {
            _bootHydrationSequencer.StepChanged -= ApplyBootHydrationStep;
            _bootHydrationSequencer.Completed -= OnBootHydrationCompleted;
            _bootHydrationSequencer.Dispose();
            _bootHydrationSequencer = null;
        }
        if (restoreVisuals)
        {
            RestoreAllBootElementsImmediate();
        }
        _viewModel?.SetBootVisibleTurbineLimit(null);
        _viewModel?.SetBootHydrationBannerState(false);
    }

    private void OnSessionSaved(string slotId) =>
        UiDispatcher.Marshal(Dispatcher, () => _viewModel.SetStatusMessage($"Session saved cleanly to {slotId.ToUpperInvariant()} (T+{_latestSnapshot.Tick:D4})."), () => _isClosed);

    private void OnDebugUiEnabledChanged(bool enabled) =>
        UiDispatcher.Marshal(Dispatcher, () => ApplyDebugUiMode(enabled, redraw: IsLoaded), () => _isClosed);

    private void ApplyDebugUiMode(bool enabled, bool redraw)
    {
        _debugUiEnabled = enabled;
        _viewModel.SetDebugModeEnabled(enabled);
        DebugTag.SetEnabled(enabled);

        if (enabled)
        {
            Title = "WindPark SCADA - Industrial Operations Console [DEBUG UI]";
            if (WP_MENU_DEBUG_TAGS is not null) WP_MENU_DEBUG_TAGS.IsChecked = true;
        }
        else
        {
            Title = "WindPark SCADA - Industrial Operations Console";
            if (WP_MENU_DEBUG_TAGS is not null) WP_MENU_DEBUG_TAGS.IsChecked = false;
            _debugControlsWindow?.Close();
        }

        if (redraw)
        {
            RedrawVisuals();
        }
    }

    private void SaveNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_session.SaveNow())
        {
            _viewModel.SetStatusMessage("No active save slot bound to this session.");
        }
    }

    private void OpenGameMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (_saveRepository is null)
        {
            _viewModel.SetStatusMessage("Save repository unavailable in standalone preview mode.");
            return;
        }

        GameMenuSelection? pendingSelection = null;
        MenuAutoPauseCoordinator.ExecuteWithAutoPause(
            _session,
            _audioService,
            syncPlaybackUi: () => _viewModel.SyncPlaybackState(),
            showDialog: () =>
            {
                _session.SaveNow();
                var menu = new GameMenuWindow(_saveRepository, _session.ActiveSaveSlotId, isStartupLaunch: false, audioService: _audioService, activeSession: _session)
                {
                    Owner = this
                };
                bool? ok = menu.ShowDialog();
                return (Ok: ok, Result: menu.Result);
            },
            shouldResumeSession: outcome =>
            {
                if (outcome.Ok == true
                    && outcome.Result.Action is GameMenuAction.RESUME_SLOT or GameMenuAction.NEW_GAME_IN_SLOT or GameMenuAction.EXIT_APP)
                {
                    pendingSelection = outcome.Result;
                    return false;
                }
                return true;
            });

        if (pendingSelection is { } sel)
        {
            _onMenuSelectionRequested?.Invoke(sel);
        }
    }

    private void OnWatchedSensorsChanged() =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.RefreshScadaSensors(_latestSnapshot);
            _viewModel.RefreshWatchlist(_latestSnapshot);
        }, () => _isClosed);

    private void OnSpeedAutoResetTo1x(WindPark.Contracts.Common.EventEnvelope triggerAlarm) =>
        UiDispatcher.Marshal(Dispatcher, () => _viewModel.NotifySpeedAutoResetTo1x(triggerAlarm), () => _isClosed);

    private bool ConfirmUnitEmergencyStop(string turbineId, double currentWindMps)
    {
        string windRisk = currentWindMps >= 14.0
            ? $"Site wind: {currentWindMps:F1} m/s. High-wind brake fire risk active (>= 14.0 m/s)."
            : $"Site wind: {currentWindMps:F1} m/s.";

        var dialog = new ConfirmActionDialog(
            title: "CONFIRM UNIT EMERGENCY STOP",
            targetLine: $"UNIT EMERGENCY STOP  ->  {turbineId.ToUpperInvariant()}",
            impactSummary:
                $"Engage mechanical holding brake on {turbineId}. Open unit breaker. Lock out unit until safety inspection and mechanical repair complete. {windRisk}",
            isHighRisk: true)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    private bool ConfirmFleetEmergencyStop(FleetSupervisoryConfirmRequest request)
    {
        var dialog = new ConfirmActionDialog(
            title: request.DialogTitle,
            targetLine: request.TargetLine,
            impactSummary: request.ImpactSummary,
            isHighRisk: request.IsHighRisk)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    private bool ConfirmLotoRemoval(string turbineId)
    {
        // Deliberately neutral confirmation with no spoiler warnings about active crews or outcomes.
        var dialog = new ConfirmActionDialog(
            title: "CONFIRM LOTO REMOVAL",
            targetLine: $"REMOVE LOTO  ->  {turbineId.ToUpperInvariant()}",
            impactSummary: $"Remove LOTO isolation on {turbineId}. Return unit to operational control.",
            isHighRisk: false)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    private void OpenDispatchConsoleButton_Click(object sender, RoutedEventArgs e)
    {
        OpenDispatchConsole(new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            LocationId: _viewModel.SelectedTurbineId,
            Priority: DispatchPriority.SCHEDULE));
    }

    private void OpenEmergencyDispatchButton_Click(object sender, RoutedEventArgs e)
    {
        OpenDispatchConsole(new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.EMERGENCY_SERVICES,
            LocationId: _viewModel.SelectedTurbineId,
            Priority: DispatchPriority.EMERGENCY));
    }

    private void OpenDispatchConsole(DispatchPrepopulateRequest prepopulate)
    {
        var dialog = new DispatchOrderWindow(_session, prepopulate)
        {
            Owner = this
        };
        UiWalkthroughCoordinator.AttachOnFirstOpen(dialog, UiWalkthroughCatalog.DispatchConsoleSurfaceId, _session, _audioService.SettingsStore);
        if (dialog.ShowDialog() == true && dialog.BuiltCommand is not null)
        {
            _viewModel.SubmitBuiltDispatchCommand(dialog.BuiltCommand);
        }
    }

    private void CrewStatusReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_crewStatusWindow is not null && _crewStatusWindow.IsLoaded)
        {
            _crewStatusWindow.Activate();
            return;
        }

        _crewStatusWindow = new CrewResourceStatusWindow(_session)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_crewStatusWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(_crewStatusWindow, UiWalkthroughCatalog.CrewStatusSurfaceId, _session, _audioService.SettingsStore);
        _crewStatusWindow.Closed += (_, _) => _crewStatusWindow = null;
        _crewStatusWindow.Show();
    }

    private void WorkOrdersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_WORKORDERS_GRID.SelectedItem is not WorkOrderRowItem row) return;
        var dialog = new WorkOrderDetailWindow(_session, row.WorkOrderId)
        {
            Owner = this
        };
        dialog.ShowDialog();
        if (!string.IsNullOrWhiteSpace(dialog.LastActionStatus))
        {
            _viewModel.SetStatusMessage(dialog.LastActionStatus);
        }
    }

    private void InspectionsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_INSPECTIONS_GRID.SelectedItem is not InspectionTrackerRowItem row) return;

        if (row.Data.IsCustom && row.Data.CustomTracker is not null)
        {
            var dialog = new InspectionTrackerDialog(
                snapshot: _latestSnapshot,
                defaultLocationId: row.Data.RawLocationId,
                editRow: row.Data,
                onMarkCompletedToday: trackerId => _viewModel.MarkCustomInspectionCompletedToday(trackerId),
                onDispatchRequested: OpenDispatchConsole)
            {
                Owner = this
            };

            if (dialog.ShowDialog() == true && dialog.Result is { } res)
            {
                if (res.IsDeleted)
                {
                    _viewModel.DeleteCustomInspectionTracker(row.Data.CustomTracker.TrackerId);
                }
                else
                {
                    _viewModel.UpdateCustomInspectionTracker(
                        row.Data.CustomTracker.TrackerId,
                        res.LocationId,
                        res.Description,
                        res.Type,
                        res.IntervalDays,
                        res.LinkedTemplateId,
                        res.Notes);
                }
            }
            return;
        }

        var detailDialog = new InspectionDetailWindow(
            row: row.Data,
            onDispatchRequested: OpenDispatchConsole,
            onViewEquipmentRequested: OpenEquipmentDetailFromInspection)
        {
            Owner = this
        };
        detailDialog.ShowDialog();
    }

    private void AddInspectionTrackerButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new InspectionTrackerDialog(
            snapshot: _latestSnapshot,
            defaultLocationId: _viewModel.SelectedTurbineId)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.Result is { IsDeleted: false } res)
        {
            _viewModel.AddCustomInspectionTracker(
                res.LocationId,
                res.ApplyToAllTurbines,
                res.Description,
                res.Type,
                res.IntervalDays,
                res.LinkedTemplateId,
                res.Notes,
                res.InitialLastCompletedDay);
        }
    }

    private void OpenEquipmentDetailFromInspection(string targetEntityId)
    {
        if (string.IsNullOrWhiteSpace(targetEntityId)) return;
        if (targetEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            OpenTurbineDetailWindow(targetEntityId);
        }
        else if (string.Equals(targetEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase)
            || string.Equals(targetEntityId, "BES-001", StringComparison.OrdinalIgnoreCase))
        {
            OpenBessGridControlButton_Click(this, new RoutedEventArgs());
        }
    }

    private void ScadaSensorsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Ignore double-clicks on the inline Watched toggle button so rapid toggling doesn't open the dialog.
        for (DependencyObject? cur = e.OriginalSource as DependencyObject; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is Button) return;
        }

        if (WP_SCADA_SENSORS_GRID.SelectedItem is not ScadaSensorRowItem row) return;
        OpenSensorDetailDialog(row.SensorId);
    }

    private void WatchlistGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ScadaSensorsGrid_MouseDoubleClick(sender, e);
    }

    private void LeftRailTurbineLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id } && !string.IsNullOrWhiteSpace(id))
        {
            _viewModel.SelectTurbineById(id);
            OpenTurbineDetailWindow(id);
        }
    }

    private void LeftRailSensorLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id } && !string.IsNullOrWhiteSpace(id))
        {
            OpenSensorDetailDialog(id);
        }
    }

    private void LeftRailWorkOrderLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id } && !string.IsNullOrWhiteSpace(id))
        {
            OpenWorkOrderDetailDialog(id);
        }
    }

    private void LeftRailInspectionAssetLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InspectionTrackerRowItem row })
        {
            OpenDispatchConsole(row.Data.DispatchRequest);
        }
    }

    private void CrewStatusTile_Click(object sender, MouseButtonEventArgs e) =>
        CrewStatusReportButton_Click(sender, new RoutedEventArgs());

    private void ActiveTicketsTile_Click(object sender, MouseButtonEventArgs e) =>
        WP_TABS_CONTROL.SelectedItem = WP_TAB_WORKORDERS;

    private void OpenReportsDetailButton_Click(object sender, RoutedEventArgs e)
    {
        bool wasOpen = PopoutWindowRegistry.IsReportsDetailOpen;
        int tabIdx = WP_TABS_CONTROL?.SelectedIndex ?? 0;
        var win = PopoutWindowRegistry.OpenOrFocusReportsDetail(
            _session,
            initialTabIndex: Math.Clamp(tabIdx, 0, 4),
            onOpenTurbine: id =>
            {
                _viewModel.SelectTurbineById(id);
                OpenTurbineDetailWindow(id);
            },
            onOpenSensor: OpenSensorDetailDialog,
            onOpenWorkOrder: OpenWorkOrderDetailDialog,
            onOpenDispatch: OpenDispatchConsole,
            onAddInspection: () => AddInspectionTrackerButton_Click(this, new RoutedEventArgs()),
            owner: this);
        if (!wasOpen)
        {
            ControlRoomKeyboardShortcuts.AttachToChildWindow(win, CreateControlRoomShortcutActions(includeBootSkip: false));
        }
    }

    private void OpenSensorsDefaultViewMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var settings = _audioService.SettingsStore.Load();
        var dialog = new SensorsSummaryDefaultViewDialog(
            settings.SensorsSummaryDefaultView,
            _viewModel.SensorCategoryFilters,
            _viewModel.SensorLocationFilters,
            _viewModel.SensorComponentFilters,
            _viewModel.SensorAlertFilters)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true && dialog.ResultPreferences is { } prefs)
        {
            settings.SensorsSummaryDefaultView = prefs.Clone();
            _audioService.SettingsStore.Save(settings);
            _viewModel.ApplySensorsSummaryDefaultView(prefs);
            WP_TABS_CONTROL.SelectedItem = WP_TAB_SENSORS;
        }
    }

    private void TurbineMatrixGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_MATRIX_GRID.SelectedItem is not TurbineRowItem row) return;
        _viewModel.SelectTurbineById(row.TurbineId);
        ViewDetailsButton_Click(sender, e);
    }

    private void OpenSensorDetailDialog(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId)) return;
        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);
        if (_openSensorDetailWindows.TryGetValue(canonical, out var existing) && existing.IsLoaded)
        {
            existing.Activate();
            return;
        }

        var win = new SensorDetailWindow(_session, canonical, _debugUiEnabled)
        {
            Owner = this,
            OpenAlarmEntityRequested = HandleAlarmEntityNavigation
        };
        _openSensorDetailWindows[canonical] = win;
        ControlRoomKeyboardShortcuts.AttachToChildWindow(win, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(win, UiWalkthroughCatalog.SensorDetailSurfaceId, _session, _audioService.SettingsStore);
        win.Closed += (_, _) => _openSensorDetailWindows.Remove(canonical);
        win.Show();
    }

    private void OpenWorkOrderDetailDialog(string workOrderId)
    {
        if (string.IsNullOrWhiteSpace(workOrderId)) return;
        var dialog = new WorkOrderDetailWindow(_session, workOrderId)
        {
            Owner = this
        };
        dialog.ShowDialog();
        if (!string.IsNullOrWhiteSpace(dialog.LastActionStatus))
        {
            _viewModel.SetStatusMessage(dialog.LastActionStatus);
        }
    }

    private void AlarmInfoAssetLink_Click(object sender, RoutedEventArgs e)
    {
        var card = _viewModel.SelectedAlarm?.Card;
        if (card is null || !card.IsAssetClickable) return;
        HandleAlarmEntityNavigation(new AlarmEntityLinkRequest(AlarmEntityLinkKind.ASSET, card.AssetDisplay, card.AssetDisplay));
    }

    private void AlarmInfoControllerLink_Click(object sender, RoutedEventArgs e)
    {
        var card = _viewModel.SelectedAlarm?.Card;
        if (card is null || !card.IsControllerClickable || string.IsNullOrWhiteSpace(card.ControllerModuleId)) return;
        HandleAlarmEntityNavigation(new AlarmEntityLinkRequest(AlarmEntityLinkKind.CONTROLLER, card.ControllerModuleId, card.AssetDisplay));
    }

    private void AlarmInfoSourceLink_Click(object sender, RoutedEventArgs e)
    {
        var card = _viewModel.SelectedAlarm?.Card;
        if (card is null || !card.IsSourceClickable || string.IsNullOrWhiteSpace(card.SourceLinkEntityId)) return;
        HandleAlarmEntityNavigation(new AlarmEntityLinkRequest(card.SourceLinkKind, card.SourceLinkEntityId, card.AssetDisplay));
    }

    private void AlarmLongCard_EntityLinkClicked(object sender, RoutedEventArgs e)
    {
        if (e is AlarmEntityLinkRoutedEventArgs args)
        {
            HandleAlarmEntityNavigation(args.Request);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Option P1 unified power-user shortcut router for clickable Asset, Tier-3 Controller,
    /// Tier-4 Sensor, and Work Order (WO-XXXX) tokens in Info (I2) and Long (L2 + H1) alarm cards.
    /// </summary>
    public void HandleAlarmEntityNavigation(AlarmEntityLinkRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.EntityId)) return;
        string id = request.EntityId.Trim();

        switch (request.Kind)
        {
            case AlarmEntityLinkKind.ASSET:
                if (id.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
                {
                    _viewModel.SelectTurbineById(id);
                    DrawSiteWakeMap();
                    OpenTurbineDetailWindow(id);
                }
                else if (id.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase))
                {
                    OpenBessControlsWindow();
                }
                else if (id.StartsWith("SUB-", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("BES-", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("GEN-", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("UPS-", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("ATS-", StringComparison.OrdinalIgnoreCase))
                {
                    OpenBessGridControlButton_Click(this, new RoutedEventArgs());
                }
                else
                {
                    OpenFilteredSensors(new SensorFilterNavigationRequest(HostEntityId: id));
                }
                break;

            case AlarmEntityLinkKind.CONTROLLER:
                OpenFilteredSensors(new SensorFilterNavigationRequest(
                    HostEntityId: string.Empty,
                    ControllerModuleId: id));
                OpenOtControllerDetailWindow(id);
                break;

            case AlarmEntityLinkKind.SENSOR:
                OpenSensorDetailDialog(id);
                break;

            case AlarmEntityLinkKind.WORK_ORDER:
                OpenWorkOrderDetailDialog(id);
                break;
        }
    }

    private void OpenBessGridControlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bessGridControlWindow is not null && _bessGridControlWindow.IsLoaded)
        {
            _bessGridControlWindow.Activate();
            return;
        }

        _bessGridControlWindow = new BessGridControlWindow(_session, OpenFilteredSensors, OpenBessControlsWindow)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_bessGridControlWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(_bessGridControlWindow, UiWalkthroughCatalog.BessSwitchyardSurfaceId, _session, _audioService.SettingsStore);
        _bessGridControlWindow.Closed += (_, _) => _bessGridControlWindow = null;
        _bessGridControlWindow.Show();
    }

    private void OpenBessControlsButton_Click(object sender, RoutedEventArgs e) => OpenBessControlsWindow();

    private void OpenBessControlsWindow()
    {
        if (_bessControlsWindow is not null && _bessControlsWindow.IsLoaded)
        {
            _bessControlsWindow.Activate();
            return;
        }

        _bessControlsWindow = new BessControlsWindow(_session, OpenFilteredSensors)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_bessControlsWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(
            _bessControlsWindow,
            UiWalkthroughCatalog.BessControlsSurfaceId,
            _session,
            _audioService.SettingsStore,
            onBeforeStepDisplay: _bessControlsWindow.ApplyWalkthroughStepAction);
        _bessControlsWindow.Closed += (_, _) => _bessControlsWindow = null;
        _bessControlsWindow.Show();
    }

    private void OpenFleetAutomationMenuItem_Click(object sender, RoutedEventArgs e)
    {
        OpenFleetAutomationWindow();
    }

    private void OpenFleetAutomationWindow()
    {
        if (_fleetAutomationWindow is not null && _fleetAutomationWindow.IsLoaded)
        {
            _fleetAutomationWindow.Activate();
            return;
        }

        _fleetAutomationWindow = new FleetAutomationWindow(_session)
        {
            Owner = this,
            OpenTurbineDetailRequested = OpenTurbineDetailWindow
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_fleetAutomationWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(
            _fleetAutomationWindow,
            UiWalkthroughCatalog.FleetAutomationSurfaceId,
            _session,
            _audioService.SettingsStore,
            onBeforeStepDisplay: _fleetAutomationWindow.ApplyWalkthroughStepAction);
        _fleetAutomationWindow.Closed += (_, _) => _fleetAutomationWindow = null;
        _fleetAutomationWindow.Show();
    }

    private void OpenPlantPoliciesButton_Click(object sender, RoutedEventArgs e)
    {
        OpenPlantPoliciesWindow(initialTabIndex: 0);
    }

    private void OpenPlantPoliciesWindow(int initialTabIndex = 0)
    {
        if (_plantPoliciesWindow is not null && _plantPoliciesWindow.IsLoaded)
        {
            _plantPoliciesWindow.SelectTab(initialTabIndex);
            _plantPoliciesWindow.Activate();
            return;
        }

        _plantPoliciesWindow = new PlantPoliciesWindow(_session, initialTabIndex)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_plantPoliciesWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(
            _plantPoliciesWindow,
            UiWalkthroughCatalog.PlantPoliciesSurfaceId,
            _session,
            _audioService.SettingsStore,
            onBeforeStepDisplay: _plantPoliciesWindow.ApplyWalkthroughStepAction);
        _plantPoliciesWindow.Closed += (_, _) => _plantPoliciesWindow = null;
        _plantPoliciesWindow.Show();
    }

    private void AddLogNoteButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddLogNoteWindow(_latestSnapshot.TurbineFleet.Turbines, _viewModel.SelectedTurbineId)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true)
        {
            _viewModel.AddOperationalLogNote(dialog.SelectedTargetId, dialog.NoteText);
        }
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot)
    {
        _snapshotCoalescer.Post(snapshot);
    }

    private void ApplyCoalescedSnapshot(ScadaSnapshot snapshot)
    {
        _latestSnapshot = snapshot;
        _isApplyingSnapshot = true;
        try
        {
            _viewModel.ApplySnapshot(snapshot);
        }
        finally
        {
            _isApplyingSnapshot = false;
        }
        RedrawVisuals();
        if (_alarmStickyNotes.Count > 0)
        {
            foreach (var note in _alarmStickyNotes.Values.ToList())
            {
                note.RefreshFromSnapshot(snapshot);
            }
        }
        CheckAndShowAuthorityFineDialog(snapshot.WorkEmergency.PendingAuthorityFine);
        CheckAndShowCrewResignationDialog(snapshot.WorkEmergency.PendingCrewResignation);
    }

    private void OnProfilingStateChanged(bool active) =>
        UiDispatcher.Marshal(Dispatcher, () => SetPerfRenderSamplingAttached(active), () => _isClosed);

    private void SetPerfRenderSamplingAttached(bool attach)
    {
        if (attach && !_perfRenderHookAttached)
        {
            _lastPerfRenderTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            _lastDispatcherProbeTimestamp = _lastPerfRenderTimestamp;
            Volatile.Write(ref _dispatcherLagProbePending, 0);
            CompositionTarget.Rendering += OnPerfRenderFrame;
            _perfRenderHookAttached = true;
        }
        else if (!attach && _perfRenderHookAttached)
        {
            CompositionTarget.Rendering -= OnPerfRenderFrame;
            _perfRenderHookAttached = false;
            _lastPerfRenderTimestamp = 0;
            Volatile.Write(ref _dispatcherLagProbePending, 0);
        }
    }

    private void OnPerfRenderFrame(object? sender, EventArgs e)
    {
        if (!WindParkPerfEventSource.Log.IsProfilingActive)
        {
            SetPerfRenderSamplingAttached(false);
            return;
        }

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_lastPerfRenderTimestamp != 0)
        {
            double frameMs = System.Diagnostics.Stopwatch.GetElapsedTime(_lastPerfRenderTimestamp, now).TotalMilliseconds;
            WindParkPerfEventSource.Log.RecordMetric(WindParkPerfMetric.UiRenderFrameMs, frameMs);
        }
        _lastPerfRenderTimestamp = now;

        if (System.Diagnostics.Stopwatch.GetElapsedTime(_lastDispatcherProbeTimestamp, now).TotalMilliseconds >= 250.0
            && Interlocked.Exchange(ref _dispatcherLagProbePending, 1) == 0)
        {
            _lastDispatcherProbeTimestamp = now;
            long probeSent = now;
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    double lagMs = System.Diagnostics.Stopwatch.GetElapsedTime(probeSent).TotalMilliseconds;
                    Volatile.Write(ref _dispatcherLagProbePending, 0);
                    WindParkPerfEventSource.Log.RecordMetric(WindParkPerfMetric.UiDispatcherLagMs, lagMs);
                });
            }
            else
            {
                Volatile.Write(ref _dispatcherLagProbePending, 0);
            }
        }
    }

    private void CheckAndShowAuthorityFineDialog(AuthorityFineNotice? notice)
    {
        if (notice is null || _authorityFineDialogOpen || notice.NoticeId == _lastShownAuthorityFineId)
        {
            return;
        }

        _lastShownAuthorityFineId = notice.NoticeId;
        if (SuppressModalDialogs)
        {
            _viewModel.AcknowledgeAuthorityFine(notice.NoticeId);
            return;
        }
        _authorityFineDialogOpen = true;
        try
        {
            var dialog = new AuthorityFineDialog(notice) { Owner = this };
            dialog.ShowDialog();
            _viewModel.AcknowledgeAuthorityFine(notice.NoticeId);
        }
        finally
        {
            _authorityFineDialogOpen = false;
        }
    }

    private void CheckAndShowCrewResignationDialog(CrewResignationNotice? notice)
    {
        if (notice is null || _crewResignationDialogOpen || notice.NoticeId == _lastShownCrewResignationId)
        {
            return;
        }

        _lastShownCrewResignationId = notice.NoticeId;
        if (SuppressModalDialogs)
        {
            _viewModel.AcknowledgeCrewResignation(notice.NoticeId);
            return;
        }
        _crewResignationDialogOpen = true;
        bool wasRunning = !_session.IsPaused;
        try
        {
            if (wasRunning)
            {
                _session.SetPaused(true);
            }
            var dialog = new ScadaMessageDialog(
                title: "CREW RESIGNATION NOTICE",
                messageBody: notice.Message,
                eyebrow: "SITE OPERATIONS // WORKFORCE NOTICE",
                dismissButtonLabel: "ACKNOWLEDGED",
                windowTitle: "WindPark - Crew Resignation Notice")
            {
                Owner = this
            };
            dialog.ShowDialog();
            _viewModel.AcknowledgeCrewResignation(notice.NoticeId);
        }
        finally
        {
            if (wasRunning && !_session.IsPaused)
            {
                // Leave paused if user paused separately; otherwise resume below.
            }
            else if (wasRunning)
            {
                _session.SetPaused(false);
            }
            _crewResignationDialogOpen = false;
        }
    }
}
