using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Presets;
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
    private readonly FeatheringProfileStore _featheringProfileStore = new();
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
    private ScadaBootHydrationSequencer? _bootHydrationSequencer;
    private TurbineDetailWindow? _detailWindow;
    private GlobalFeatheringWindow? _globalFeatheringWindow;
    private BessGridControlWindow? _bessGridControlWindow;
    private BessControlsWindow? _bessControlsWindow;
    private LogisticsStatusWindow? _logisticsStatusWindow;
    private FarmExpansionWindow? _farmExpansionWindow;
    private CrewResourceStatusWindow? _crewStatusWindow;
    private DebugControlsWindow? _debugControlsWindow;
    private AlertsManagementWindow? _alertsManagementWindow;
    private OtControllersWindow? _otControllersWindow;
    private FinancialReportWindow? _financialReportWindow;
    private PlantDashboardsWindow? _plantDashboardsWindow;
    private PlantMimicWindow? _plantMimicWindow;
    private ControlRoomHelpWindow? _helpWindow;
    private SensorDetailWindow? _stressSensorDetailWindow;
    private readonly Dictionary<string, SensorDetailWindow> _openSensorDetailWindows = new(StringComparer.OrdinalIgnoreCase);
    private DispatchOrderWindow? _stressDispatchWindow;
    private readonly Dictionary<string, AlarmStickyNoteWindow> _alarmStickyNotes = new(StringComparer.OrdinalIgnoreCase);
    private int _stickyNoteCascadeIndex;
    private bool _isPanningPlantDiagram;
    private Point _lastPlantDiagramPanPoint;
    private string? _lastShownAuthorityFineId;
    private bool _authorityFineDialogOpen;
    private string? _lastMapClickedTurbineId;
    private DateTime _lastMapClickUtc = DateTime.MinValue;
    private double _mapZoom = 1.0;
    private double _mapPanX;
    private double _mapPanY;
    private bool _isPanningMap;
    private Point _lastPanPoint;
    private int _lastRenderedTurbineCount = -1;
    private int _wakeConeMode; // 0 = All, 1 = Selected Only, 2 = Off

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
        DialogSizeMemory.TrackOwnerWindow(this);
        _session = session;
        _saveRepository = saveRepository;
        _onMenuSelectionRequested = onMenuSelectionRequested;
        _ownsAudioService = audioService is null;
        _audioService = audioService ?? new ScadaAudioService();
        _debugUiEnabled = enableDebugTags;
        _viewModel = CreateBoundViewModel(session, enableDebugTags);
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
            WindParkPerfEventSource.Log.ProfilingStateChanged -= OnProfilingStateChanged;
            SetPerfRenderSamplingAttached(false);
            SetDiagramAnimationAttached(false);
            _snapshotCoalescer.Cancel();
            _hintTracker?.Dispose();
            _hintTracker = null;
            StopAndDisposeBootHydration();
            WindPark.UI.Theme.ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            UnsubscribeFromSession(_session);
            if (!_session.IsStandbyMode)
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
            Dispatcher.BeginInvoke(TryStartMainWalkthrough);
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
                var welcomeAlarm = _viewModel.ActiveAlarms.FirstOrDefault(a =>
                    string.Equals(a.EventId, UiWalkthroughCatalog.WelcomeAlarmEventId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.AlarmCodeDisplay, UiWalkthroughCatalog.WelcomeAlarmCode, StringComparison.OrdinalIgnoreCase));
                if (welcomeAlarm is not null)
                {
                    _viewModel.SelectedAlarm = welcomeAlarm;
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
            OpenTurbineDetailRequested = OpenTurbineDetailWindow
        };
        vm.PropertyChanged += OnViewModelPropertyChanged;
        return vm;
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
    }

    private void UnsubscribeFromSession(ISimulationSessionHost session)
    {
        session.SnapshotUpdated -= OnSnapshotUpdated;
        session.SpeedAutoResetTo1x -= OnSpeedAutoResetTo1x;
        session.WatchedSensorsChanged -= OnWatchedSensorsChanged;
        session.SessionSaved -= OnSessionSaved;
        session.DebugUiEnabledChanged -= OnDebugUiEnabledChanged;
        session.PlaybackStateChanged -= OnPlaybackStateChanged;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            RedrawVisuals();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(RedrawVisuals);
        }
    }

    private void OnPlaybackStateChanged()
    {
        if (Dispatcher.CheckAccess())
        {
            _viewModel.SyncPlaybackState();
            SyncDiagramAnimationHook();
        }
        else
        {
            Dispatcher.BeginInvoke(() =>
            {
                _viewModel.SyncPlaybackState();
                SyncDiagramAnimationHook();
            });
        }
    }

    private void CloseAllChildWindows()
    {
        _detailWindow?.Close();
        _globalFeatheringWindow?.Close();
        _bessGridControlWindow?.Close();
        _bessControlsWindow?.Close();
        _logisticsStatusWindow?.Close();
        _farmExpansionWindow?.Close();
        _crewStatusWindow?.Close();
        _debugControlsWindow?.Close();
        _alertsManagementWindow?.Close();
        _otControllersWindow?.Close();
        _financialReportWindow?.Close();
        _plantDashboardsWindow?.Close();
        _plantMimicWindow?.Close();
        _helpWindow?.Close();
        _stressSensorDetailWindow?.Close();
        foreach (var sensWin in _openSensorDetailWindows.Values.ToList())
        {
            sensWin.Close();
        }
        _openSensorDetailWindows.Clear();
        _stressDispatchWindow?.Close();
        foreach (var note in _alarmStickyNotes.Values.ToList())
        {
            note.Close();
        }
        _alarmStickyNotes.Clear();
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

        var note = new AlarmStickyNoteWindow(rawEvent, _latestSnapshot, HandleAlarmEntityNavigation)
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
        _bootHydrationSequencer.Completed += () =>
        {
            Dispatcher.BeginInvoke(() =>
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
            });
        };
        _bootHydrationSequencer.Begin();
    }

    private void SetBootStandbyState()
    {
        _viewModel.SetBootVisibleTurbineLimit(0);
        SiteWakeCanvas.Children.Clear();
        HistorianSparkCanvas.Children.Clear();
        WP_POWER_BALANCE_CANVAS?.Children.Clear();

        DimBootElement(WP_TABS_CARD, 0.22);
        DimBootElement(WP_PLANT_STATS_CARD, 0.16);
        DimBootElement(WP_PLANT_STAT_GEN, BootStandbyDimOpacity);
        DimBootElement(WP_PLANT_STAT_DEMAND, BootStandbyDimOpacity);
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
            WP_PLANT_STAT_GEN,
            WP_PLANT_STAT_DEMAND,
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
        if (_bootHydrationSequencer is null) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplyBootHydrationStep(step));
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
            RevealBootElement(WP_PLANT_STAT_GEN, 150);
            RevealBootElement(WP_PLANT_STAT_DEMAND, 150);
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

    private void OnSessionSaved(string slotId)
    {
        Dispatcher.BeginInvoke(() => _viewModel.SetStatusMessage($"Session saved cleanly to {slotId.ToUpperInvariant()} (T+{_latestSnapshot.Tick:D4})."));
    }

    private void OnDebugUiEnabledChanged(bool enabled)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyDebugUiMode(enabled, redraw: IsLoaded);
        }
        else
        {
            Dispatcher.BeginInvoke(() => ApplyDebugUiMode(enabled, redraw: IsLoaded));
        }
    }

    private void ApplyDebugUiMode(bool enabled, bool redraw)
    {
        _debugUiEnabled = enabled;
        _viewModel.SetDebugModeEnabled(enabled);
        DebugTag.SetEnabled(enabled);

        if (enabled)
        {
            Title = "WindPark SCADA - Industrial Operations Console [DEBUG UI]";
            WP_FOOTER_DEBUG_BTN.Visibility = Visibility.Visible;
            WP_FOOTER_DEBUG_TOGGLE.Visibility = Visibility.Visible;
            WP_FOOTER_DEBUG_TOGGLE.IsChecked = true;
            if (WP_MENU_DEBUG_TAGS is not null) WP_MENU_DEBUG_TAGS.IsChecked = true;
            WP_TOP_KPI_WATCHDOG.Visibility = Visibility.Visible;
        }
        else
        {
            Title = "WindPark SCADA - Industrial Operations Console";
            WP_FOOTER_DEBUG_BTN.Visibility = Visibility.Collapsed;
            WP_FOOTER_DEBUG_TOGGLE.Visibility = Visibility.Collapsed;
            WP_FOOTER_DEBUG_TOGGLE.IsChecked = false;
            if (WP_MENU_DEBUG_TAGS is not null) WP_MENU_DEBUG_TAGS.IsChecked = false;
            WP_TOP_KPI_WATCHDOG.Visibility = Visibility.Collapsed;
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

    private void OnWatchedSensorsChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _viewModel.RefreshScadaSensors(_latestSnapshot);
            _viewModel.RefreshWatchlist(_latestSnapshot);
        });
    }

    private void OnSpeedAutoResetTo1x(WindPark.Contracts.Common.EventEnvelope triggerAlarm)
    {
        Dispatcher.BeginInvoke(() => _viewModel.NotifySpeedAutoResetTo1x(triggerAlarm));
    }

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
        for (DependencyObject? cur = e.OriginalSource as DependencyObject; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is Button) return;
        }

        if (WP_WATCHLIST_GRID.SelectedItem is not WatchlistRowItem row) return;
        if (row.Kind == WatchlistEntryKind.SENSOR)
        {
            OpenSensorDetailDialog(row.TargetId);
        }
        else
        {
            _viewModel.SelectTurbineById(row.HostEntityId);
            ViewDetailsButton_Click(sender, e);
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
                OpenOtControllersWindow(initialControllerFilter: id);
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

    private void GlobalFeatheringButton_Click(object sender, RoutedEventArgs e)
    {
        if (_globalFeatheringWindow is not null && _globalFeatheringWindow.IsLoaded)
        {
            _globalFeatheringWindow.Activate();
            return;
        }

        _globalFeatheringWindow = new GlobalFeatheringWindow(_session, _featheringProfileStore)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_globalFeatheringWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(_globalFeatheringWindow, UiWalkthroughCatalog.FleetPoliciesSurfaceId, _session, _audioService.SettingsStore);
        _globalFeatheringWindow.Closed += (_, _) => _globalFeatheringWindow = null;
        _globalFeatheringWindow.Show();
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
    }

    private void OnProfilingStateChanged(bool active)
    {
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(() => SetPerfRenderSamplingAttached(active));
        }
    }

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

    private void DebugTooltipsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (WP_FOOTER_DEBUG_TOGGLE is null) return;
        bool enabled = WP_FOOTER_DEBUG_TOGGLE.IsChecked == true;
        DebugTag.SetEnabled(enabled);
        RedrawVisuals();
    }

    private ControlRoomShortcutActions CreateControlRoomShortcutActions(bool includeBootSkip) =>
        new(
            TogglePauseResume: () => _viewModel.TogglePauseResume(),
            SetSpeed: speed => _viewModel.SetSpeedCommand.Execute(speed),
            OpenHelp: () => OpenHelpHandbookButton_Click(this, new RoutedEventArgs()),
            SilenceAlarms: () => _viewModel.SilenceAlarmsCommand.Execute(null),
            OpenDispatch: () => OpenDispatchConsoleButton_Click(this, new RoutedEventArgs()),
            SaveNow: () => SaveNowButton_Click(this, new RoutedEventArgs()),
            ToggleAudioMute: () => _viewModel.ToggleAudioMuteCommand.Execute(null),
            TrySkipBootHydration: includeBootSkip
                ? () =>
                {
                    if (_bootHydrationSequencer?.IsHydrating == true)
                    {
                        _bootHydrationSequencer.Skip();
                        return true;
                    }
                    return false;
                }
                : null);

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        object? focused = Keyboard.FocusedElement ?? e.OriginalSource;
        if (ControlRoomKeyboardShortcuts.TryHandleKeyDown(e.Key, Keyboard.Modifiers, focused, CreateControlRoomShortcutActions(includeBootSkip: true)))
        {
            e.Handled = true;
        }
    }

    private void OpenSettingsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        MenuAutoPauseCoordinator.ExecuteWithAutoPause(
            _session,
            _audioService,
            syncPlaybackUi: () => _viewModel.SyncPlaybackState(),
            showDialog: () =>
            {
                var settings = new SettingsWindow(_audioService, activeSession: _session)
                {
                    Owner = this
                };
                return settings.ShowDialog();
            },
            shouldResumeSession: _ => true);
    }

    private void ExportDiagnosticsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var result = DiagnosticExportHelper.ExportOfflineBundle(_session, includeActiveSaveSlot: !_session.IsStandbyMode);
            _viewModel.SetStatusMessage($"Diagnostic bundle exported: {System.IO.Path.GetFileName(result.ZipFilePath)}");
        }
        catch (Exception ex)
        {
            _viewModel.SetStatusMessage($"Diagnostic export failed: {ex.Message}");
        }
    }

    private void ExitMenuItem_Click(object sender, RoutedEventArgs e) => Close();

    private void SetDarkThemeMenuItem_Click(object sender, RoutedEventArgs e) => ApplyAndPersistTheme(UiThemeMode.GraphiteDark);

    private void SetLightThemeMenuItem_Click(object sender, RoutedEventArgs e) => ApplyAndPersistTheme(UiThemeMode.WinCcLight);

    private void ApplyAndPersistTheme(UiThemeMode mode)
    {
        WindPark.UI.Theme.ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
        try
        {
            var settings = _audioService.SettingsStore.Load();
            settings.Appearance.Theme = mode;
            _audioService.SettingsStore.Save(settings);
        }
        catch
        {
            // Theme applies cleanly in-session even if user settings persistence is unavailable.
        }
        _viewModel.RefreshThemeProperties();
        RedrawVisuals();
        _viewModel.SetStatusMessage(mode == UiThemeMode.WinCcLight
            ? "Display theme switched to WinCC Light."
            : "Display theme switched to Graphite Dark.");
    }

    private void ShowSiteOverviewMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_MAP_TABS_CONTROL.SelectedItem = WP_MAP_TAB_OVERVIEW;

    private void ShowPlantMimicMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_MAP_TABS_CONTROL.SelectedItem = WP_MAP_TAB_PLANT_DIAGRAM;

    private void ShowMarketForecastMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_MAP_TABS_CONTROL.SelectedItem = WP_MAP_TAB_MARKET_FORECAST;

    private void WakeModeAllMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _wakeConeMode = 0;
        WP_MAP_WAKE_TOGGLE.Content = "Wakes: All";
        SyncViewMenuSelectionStates();
        DrawSiteWakeMap();
    }

    private void WakeModeSelectedMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _wakeConeMode = 1;
        WP_MAP_WAKE_TOGGLE.Content = "Wakes: Selected";
        SyncViewMenuSelectionStates();
        DrawSiteWakeMap();
    }

    private void WakeModeOffMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _wakeConeMode = 2;
        WP_MAP_WAKE_TOGGLE.Content = "Wakes: Off";
        SyncViewMenuSelectionStates();
        DrawSiteWakeMap();
    }

    private void SyncViewMenuSelectionStates()
    {
        if (WP_MENU_VIEW_SITE_OVERVIEW is not null) WP_MENU_VIEW_SITE_OVERVIEW.IsChecked = WP_MAP_TAB_OVERVIEW?.IsSelected == true;
        if (WP_MENU_VIEW_PLANT_MIMIC is not null) WP_MENU_VIEW_PLANT_MIMIC.IsChecked = WP_MAP_TAB_PLANT_DIAGRAM?.IsSelected == true;
        if (WP_MENU_VIEW_MARKET_FORECAST is not null) WP_MENU_VIEW_MARKET_FORECAST.IsChecked = WP_MAP_TAB_MARKET_FORECAST?.IsSelected == true;

        if (WP_MENU_VIEW_MATRIX is not null) WP_MENU_VIEW_MATRIX.IsChecked = WP_TAB_MATRIX?.IsSelected == true;
        if (WP_MENU_VIEW_SENSORS is not null) WP_MENU_VIEW_SENSORS.IsChecked = WP_TAB_SENSORS?.IsSelected == true;
        if (WP_MENU_VIEW_WATCHLIST is not null) WP_MENU_VIEW_WATCHLIST.IsChecked = WP_TAB_WATCHLIST?.IsSelected == true;
        if (WP_MENU_VIEW_OPLOG is not null) WP_MENU_VIEW_OPLOG.IsChecked = WP_TAB_OPERATIONAL_LOG?.IsSelected == true;
        if (WP_MENU_VIEW_WORKORDERS is not null) WP_MENU_VIEW_WORKORDERS.IsChecked = WP_TAB_WORKORDERS?.IsSelected == true;
        if (WP_MENU_VIEW_INSPECTIONS is not null) WP_MENU_VIEW_INSPECTIONS.IsChecked = WP_TAB_INSPECTIONS?.IsSelected == true;
        if (WP_MENU_VIEW_ALARM_HISTORY is not null) WP_MENU_VIEW_ALARM_HISTORY.IsChecked = WP_TAB_ALARM_HISTORY?.IsSelected == true;

        if (WP_MENU_WAKE_ALL is not null) WP_MENU_WAKE_ALL.IsChecked = _wakeConeMode == 0;
        if (WP_MENU_WAKE_SELECTED is not null) WP_MENU_WAKE_SELECTED.IsChecked = _wakeConeMode == 1;
        if (WP_MENU_WAKE_OFF is not null) WP_MENU_WAKE_OFF.IsChecked = _wakeConeMode == 2;

        if (WP_MENU_POPOUT_PLANT_MIMIC is not null) WP_MENU_POPOUT_PLANT_MIMIC.IsChecked = _plantMimicWindow is { IsLoaded: true };
    }

    private void ToggleDebugTagsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = WP_MENU_DEBUG_TAGS?.IsChecked == true;
        if (WP_FOOTER_DEBUG_TOGGLE is not null)
        {
            WP_FOOTER_DEBUG_TOGGLE.IsChecked = enabled;
        }
        DebugTag.SetEnabled(enabled);
        RedrawVisuals();
    }

    private void ShowWorkOrdersTabMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_TABS_CONTROL.SelectedItem = WP_TAB_WORKORDERS;

    private void ShowInspectionsTabMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_TABS_CONTROL.SelectedItem = WP_TAB_INSPECTIONS;

    private void ShowOperationalLogTabMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_TABS_CONTROL.SelectedItem = WP_TAB_OPERATIONAL_LOG;

    private void ShowTurbineMatrixTabMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_TABS_CONTROL.SelectedItem = WP_TAB_MATRIX;

    private void ShowSensorsTabMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_TABS_CONTROL.SelectedItem = WP_TAB_SENSORS;

    private void ShowWatchlistTabMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_TABS_CONTROL.SelectedItem = WP_TAB_WATCHLIST;

    private void ShowAlarmsHistoryTabMenuItem_Click(object sender, RoutedEventArgs e) =>
        WP_TABS_CONTROL.SelectedItem = WP_TAB_ALARM_HISTORY;

    private void OpenOtControllersMenuItem_Click(object sender, RoutedEventArgs e) =>
        OpenOtControllersWindow(initialControllerFilter: null);

    public OtControllersWindow OpenOtControllersWindow(string? initialControllerFilter = null)
    {
        if (_otControllersWindow is not null && _otControllersWindow.IsLoaded)
        {
            if (!string.IsNullOrWhiteSpace(initialControllerFilter))
            {
                _otControllersWindow.FocusController(initialControllerFilter);
            }
            _otControllersWindow.Activate();
            return _otControllersWindow;
        }

        _otControllersWindow = new OtControllersWindow(
            _session,
            openSensors: OpenFilteredSensors,
            openHostAsset: hostId => HandleAlarmEntityNavigation(new AlarmEntityLinkRequest(AlarmEntityLinkKind.ASSET, hostId, hostId)),
            initialControllerFilter: initialControllerFilter)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_otControllersWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        _otControllersWindow.Closed += (_, _) => _otControllersWindow = null;
        _otControllersWindow.Show();
        return _otControllersWindow;
    }

    private void ReplayMainWalkthroughMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var def = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.MainConsoleSurfaceId);
        if (def is not null)
        {
            UiWalkthroughCoordinator.StartImmediate(this, def, _session, onBeforeStepDisplay: ApplyMainWalkthroughStepAction);
        }
    }

    private void AboutMenuItem_Click(object sender, RoutedEventArgs e)
    {
        string version = DiagnosticExportHelper.ResolveAppVersion();
        var dialog = new ScadaMessageDialog(
            title: "ABOUT WINDPARK SCADA",
            messageBody: $"WindPark SCADA v{version}\n\nStandalone Windows 11 industrial wind power plant SCADA console.\n\nExperimental Branch: exp/ui-flat-hmi (Flat Clinical Dual-Theme HMI with Graphite Dark and WinCC Light palettes).\n\n100% offline, zero telemetry. WindParkSim Contributors.",
            eyebrow: "OFFLINE HMI",
            dismissButtonLabel: "CLOSE")
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void OpenHelpHandbookButton_Click(object sender, RoutedEventArgs e)
    {
        if (_helpWindow is not null && _helpWindow.IsLoaded)
        {
            _helpWindow.Activate();
            return;
        }

        _helpWindow = new ControlRoomHelpWindow(_session) { Owner = this };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_helpWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        _helpWindow.Closed += (_, _) => _helpWindow = null;
        _helpWindow.Show();
    }

    private void OpenLogisticsStatusButton_Click(object sender, RoutedEventArgs e)
    {
        if (_logisticsStatusWindow is not null && _logisticsStatusWindow.IsLoaded)
        {
            _logisticsStatusWindow.Activate();
            return;
        }

        _logisticsStatusWindow = new LogisticsStatusWindow(_session)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_logisticsStatusWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        _logisticsStatusWindow.Closed += (_, _) => _logisticsStatusWindow = null;
        _logisticsStatusWindow.Show();
    }

    private void OpenFarmExpansionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_farmExpansionWindow is not null && _farmExpansionWindow.IsLoaded)
        {
            _farmExpansionWindow.Activate();
            return;
        }

        _farmExpansionWindow = new FarmExpansionWindow(_session)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_farmExpansionWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(_farmExpansionWindow, UiWalkthroughCatalog.FarmExpansionSurfaceId, _session, _audioService.SettingsStore);
        _farmExpansionWindow.Closed += (_, _) => _farmExpansionWindow = null;
        _farmExpansionWindow.Show();
    }

    private void CycleWakeConeModeButton_Click(object sender, RoutedEventArgs e)
    {
        _wakeConeMode = (_wakeConeMode + 1) % 3;
        WP_MAP_WAKE_TOGGLE.Content = _wakeConeMode switch
        {
            1 => "Wakes: Selected",
            2 => "Wakes: Off",
            _ => "Wakes: All"
        };
        SyncViewMenuSelectionStates();
        DrawSiteWakeMap();
    }

    private void ResetMapViewButton_Click(object sender, RoutedEventArgs e)
    {
        _mapZoom = 1.0;
        _mapPanX = 0.0;
        _mapPanY = 0.0;
        WP_MAP_RESET_VIEW.Content = "Reset View (100%)";
        DrawSiteWakeMap();
    }

    private void SiteWakeCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.15 : (1.0 / 1.15);
        _mapZoom = Math.Clamp(_mapZoom * factor, 0.5, 4.0);
        WP_MAP_RESET_VIEW.Content = $"Reset View ({_mapZoom * 100.0:F0}%)";
        DrawSiteWakeMap();
        e.Handled = true;
    }

    private void SiteWakeCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, SiteWakeCanvas))
        {
            _isPanningMap = true;
            _lastPanPoint = e.GetPosition(SiteWakeCanvas);
            SiteWakeCanvas.CaptureMouse();
        }
    }

    private void SiteWakeCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanningMap) return;
        Point cur = e.GetPosition(SiteWakeCanvas);
        _mapPanX += cur.X - _lastPanPoint.X;
        _mapPanY += cur.Y - _lastPanPoint.Y;
        _lastPanPoint = cur;
        DrawSiteWakeMap();
    }

    private void SiteWakeCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanningMap)
        {
            _isPanningMap = false;
            SiteWakeCanvas.ReleaseMouseCapture();
        }
    }

    private void OpenFinancialReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_financialReportWindow is not null && _financialReportWindow.IsLoaded)
        {
            _financialReportWindow.Activate();
            return;
        }

        _financialReportWindow = new FinancialReportWindow(
            _session,
            openFinancialDashboard: () => OpenPlantDashboards(PlantDashboardTab.Financials))
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_financialReportWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(_financialReportWindow, UiWalkthroughCatalog.FinancialReportSurfaceId, _session, _audioService.SettingsStore);
        _financialReportWindow.Closed += (_, _) => _financialReportWindow = null;
        _financialReportWindow.Show();
    }

    private void OpenPlantDashboardsButton_Click(object sender, RoutedEventArgs e) =>
        OpenPlantDashboards(PlantDashboardTab.Generation);

    private void PlantStatGenCard_Click(object sender, MouseButtonEventArgs e) =>
        OpenPlantDashboards(PlantDashboardTab.Generation);

    private void PlantStatDemandCard_Click(object sender, MouseButtonEventArgs e) =>
        OpenPlantDashboards(PlantDashboardTab.DemandAndBess);

    private void PlantStatCashCard_Click(object sender, MouseButtonEventArgs e) =>
        OpenFinancialReportButton_Click(sender, e);

    private void PlantStatMarketCard_Click(object sender, MouseButtonEventArgs e) =>
        OpenPlantDashboards(PlantDashboardTab.MarketAndPrices);

    private void PlantStatusStrip_Click(object sender, MouseButtonEventArgs e) =>
        OpenBessGridControlButton_Click(sender, e);

    private void ViewDetailsCard_Click(object sender, MouseButtonEventArgs e) =>
        ViewDetailsButton_Click(sender, e);

    private void PlantOverviewCanvas_SizeChanged(object sender, SizeChangedEventArgs e) =>
        DrawPlantOverviewVisuals(force: true);

    private void OpenPlantDashboards(PlantDashboardTab initialTab)
    {
        if (_session is null || _session.IsStandbyMode) return;

        if (_plantDashboardsWindow is not null && _plantDashboardsWindow.IsLoaded)
        {
            _plantDashboardsWindow.SelectTab(initialTab);
            _plantDashboardsWindow.Activate();
            return;
        }

        _plantDashboardsWindow = new PlantDashboardsWindow(
            _session,
            initialTab,
            openFleetPolicies: () => GlobalFeatheringButton_Click(this, new RoutedEventArgs()),
            openBessSwitchyard: () => OpenBessGridControlButton_Click(this, new RoutedEventArgs()),
            openFinancialLedger: () => OpenFinancialReportButton_Click(this, new RoutedEventArgs()))
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_plantDashboardsWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        _plantDashboardsWindow.Closed += (_, _) => _plantDashboardsWindow = null;
        _plantDashboardsWindow.Show();
    }

    private void OpenAlertsManagementButton_Click(object sender, RoutedEventArgs e)
    {
        if (_alertsManagementWindow is not null && _alertsManagementWindow.IsLoaded)
        {
            _alertsManagementWindow.Activate();
            return;
        }

        _alertsManagementWindow = new AlertsManagementWindow(_session, _debugUiEnabled)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_alertsManagementWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(_alertsManagementWindow, UiWalkthroughCatalog.AlertsManagementSurfaceId, _session, _audioService.SettingsStore);
        _alertsManagementWindow.Closed += (_, _) => _alertsManagementWindow = null;
        _alertsManagementWindow.Show();
    }

    private void OpenDebugControlsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_debugUiEnabled)
        {
            return;
        }

        if (_debugControlsWindow is not null && _debugControlsWindow.IsLoaded)
        {
            _debugControlsWindow.Activate();
            return;
        }

        _debugControlsWindow = new DebugControlsWindow(_session, _viewModel)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_debugControlsWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        _debugControlsWindow.Closed += (_, _) => _debugControlsWindow = null;
        _debugControlsWindow.Show();
    }

    private void ViewDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        OpenTurbineDetailWindow(_viewModel.SelectedTurbineId);
    }

    private void OpenTurbineDetailWindow(string turbineId)
    {
        if (string.IsNullOrWhiteSpace(turbineId)) return;

        if (_detailWindow is not null && _detailWindow.IsLoaded)
        {
            _detailWindow.FocusTurbine(turbineId);
            _detailWindow.Activate();
            return;
        }

        _detailWindow = new TurbineDetailWindow(_session, turbineId)
        {
            Owner = this
        };
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_detailWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        UiWalkthroughCoordinator.AttachOnFirstOpen(_detailWindow, UiWalkthroughCatalog.TurbineDetailSurfaceId, _session, _audioService.SettingsStore);
        _detailWindow.OpenFilteredSensorsRequested = req => OpenFilteredSensors(req, _detailWindow);
        _detailWindow.ActiveTurbineChanged = id =>
        {
            _viewModel.SelectTurbineById(id);
            DrawSiteWakeMap();
        };
        _detailWindow.Closed += (_, _) => _detailWindow = null;
        _detailWindow.Show();
    }

    private void HandleMapTurbineClick(string turbineId, MouseButtonEventArgs e)
    {
        var now = DateTime.UtcNow;
        bool isDoubleClick = e.ClickCount >= 2
            || (string.Equals(_lastMapClickedTurbineId, turbineId, StringComparison.OrdinalIgnoreCase)
                && (now - _lastMapClickUtc).TotalMilliseconds <= 500.0);

        _viewModel.SelectTurbineById(turbineId);
        DrawSiteWakeMap();

        if (isDoubleClick)
        {
            _lastMapClickedTurbineId = null;
            _lastMapClickUtc = DateTime.MinValue;
            OpenTurbineDetailWindow(turbineId);
        }
        else
        {
            _lastMapClickedTurbineId = turbineId;
            _lastMapClickUtc = now;
        }

        e.Handled = true;
    }

    /// <summary>
    /// Reusable navigation entry point for TurbineDetailWindow and all future equipment detail dialogs
    /// (BESS, Substation, Feeder, Weather Station). Opens WP-TAB-SENSORS filtered specifically to the
    /// requested unit/equipment and component item.
    /// </summary>
    public void OpenFilteredSensors(SensorFilterNavigationRequest request, Window? sourceDialog = null)
    {
        _viewModel.ApplyEquipmentSensorFilter(request);
        WP_TABS_CONTROL.SelectedItem = WP_TAB_SENSORS;

        if (WP_SCADA_SENSORS_GRID.Items.Count > 0)
        {
            WP_SCADA_SENSORS_GRID.ScrollIntoView(WP_SCADA_SENSORS_GRID.Items[0]);
        }

        // If the source equipment dialog sits over the central tabs panel (typical single-monitor layout),
        // close it so the filtered WP-TAB-SENSORS grid is immediately visible; leave it open if positioned side-by-side.
        if (sourceDialog is not null && sourceDialog.IsLoaded && OverlapsTabsPanel(sourceDialog))
        {
            sourceDialog.Close();
        }

        Activate();
    }

    private bool OverlapsTabsPanel(Window dialog)
    {
        try
        {
            if (WP_TABS_CARD.ActualWidth <= 0 || WP_TABS_CARD.ActualHeight <= 0)
            {
                return true;
            }

            Point tabsTopLeft = WP_TABS_CARD.PointToScreen(new Point(0, 0));
            Point tabsBottomRight = WP_TABS_CARD.PointToScreen(new Point(WP_TABS_CARD.ActualWidth, WP_TABS_CARD.ActualHeight));
            var tabsRect = new Rect(tabsTopLeft, tabsBottomRight);

            Point dlgTopLeft = dialog.PointToScreen(new Point(0, 0));
            Point dlgBottomRight = dialog.PointToScreen(new Point(dialog.ActualWidth, dialog.ActualHeight));
            var dlgRect = new Rect(dlgTopLeft, dlgBottomRight);

            return tabsRect.IntersectsWith(dlgRect);
        }
        catch
        {
            return true;
        }
    }

    private void SiteWakeCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawSiteWakeMap();
    private void HistorianSparkCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawHistorianSparkline();
    private void PlantDiagramCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!WP_MAP_TAB_PLANT_DIAGRAM.IsSelected) return;
        if (PlantDiagramCanvas.Children.Count == 0
            || _plantDiagramRenderer.LatestModel is null
            || _plantDiagramRenderer.NeedsFluidRelayout(PlantDiagramCanvas))
        {
            DrawPlantDiagram();
        }
        else
        {
            _plantDiagramRenderer.UpdateViewportFit(PlantDiagramCanvas);
        }
    }

    private void LeftColumnSplitter_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ResetLeftColumnSplitterRatio();
        e.Handled = true;
    }

    private void ResetLeftColumnSplitterRatio()
    {
        if (WP_LEFT_TOP_ROW is null || WP_LEFT_BOTTOM_ROW is null) return;
        WP_LEFT_TOP_ROW.Height = new GridLength(1.15, GridUnitType.Star);
        WP_LEFT_BOTTOM_ROW.Height = new GridLength(1.0, GridUnitType.Star);
    }

    private void OpenPlantMimicPopoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _session.IsStandbyMode) return;

        if (_plantMimicWindow is not null && _plantMimicWindow.IsLoaded)
        {
            if (_plantMimicWindow.WindowState == WindowState.Minimized)
            {
                _plantMimicWindow.WindowState = WindowState.Normal;
            }
            _plantMimicWindow.Activate();
            return;
        }

        // Intentionally unowned so operators can drag and maximize the wallboard on a second monitor independently.
        _plantMimicWindow = new PlantMimicWindow(_session);
        ControlRoomKeyboardShortcuts.AttachToChildWindow(_plantMimicWindow, CreateControlRoomShortcutActions(includeBootSkip: false));
        _plantMimicWindow.Closed += (_, _) =>
        {
            _plantMimicWindow = null;
            if (WP_PLANT_DIAG_POPOUT_BTN is not null)
            {
                WP_PLANT_DIAG_POPOUT_BTN.Content = "Pop Out";
            }
            SyncViewMenuSelectionStates();
        };
        if (WP_PLANT_DIAG_POPOUT_BTN is not null)
        {
            WP_PLANT_DIAG_POPOUT_BTN.Content = "Focus Pop-Out";
        }
        _plantMimicWindow.Show();
        SyncViewMenuSelectionStates();
    }

    private void PlantDiagramViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!WP_MAP_TAB_PLANT_DIAGRAM.IsSelected || _session is null || _session.IsStandbyMode) return;
        double factor = e.Delta > 0 ? 1.15 : (1.0 / 1.15);
        Point pos = e.GetPosition(PlantDiagramCanvas);
        if (_plantDiagramRenderer.ZoomAt(PlantDiagramCanvas, factor, pos))
        {
            SyncPlantDiagramResetButton();
            e.Handled = true;
        }
    }

    private void PlantDiagramViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_plantDiagramRenderer.ZoomFactor <= 1.005) return;
        _isPanningPlantDiagram = true;
        _lastPlantDiagramPanPoint = e.GetPosition(WP_PLANT_DIAG_VIEWPORT);
        WP_PLANT_DIAG_VIEWPORT.CaptureMouse();
        e.Handled = true;
    }

    private void PlantDiagramViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanningPlantDiagram) return;
        Point cur = e.GetPosition(WP_PLANT_DIAG_VIEWPORT);
        double dx = cur.X - _lastPlantDiagramPanPoint.X;
        double dy = cur.Y - _lastPlantDiagramPanPoint.Y;
        _lastPlantDiagramPanPoint = cur;
        _plantDiagramRenderer.PanBy(PlantDiagramCanvas, dx, dy);
        SyncPlantDiagramResetButton();
    }

    private void PlantDiagramViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanningPlantDiagram) return;
        _isPanningPlantDiagram = false;
        WP_PLANT_DIAG_VIEWPORT.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void ResetPlantDiagramViewButton_Click(object sender, RoutedEventArgs e)
    {
        _plantDiagramRenderer.ResetZoomAndPan(PlantDiagramCanvas);
        SyncPlantDiagramResetButton();
    }

    private void SyncPlantDiagramResetButton()
    {
        if (WP_PLANT_DIAG_RESET_BTN is null) return;
        if (_plantDiagramRenderer.IsZoomedOrPanned)
        {
            WP_PLANT_DIAG_RESET_BTN.Content = $"Reset ({_plantDiagramRenderer.ZoomFactor * 100.0:F0}%)";
            WP_PLANT_DIAG_RESET_BTN.Visibility = Visibility.Visible;
        }
        else
        {
            WP_PLANT_DIAG_RESET_BTN.Visibility = Visibility.Collapsed;
        }
    }
    private void MarketForecastCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMarketForecast();

    private void OperationalTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, WP_TABS_CONTROL) || _viewModel is null) return;
        SyncOperationalTabVisibility();
        SyncViewMenuSelectionStates();
    }

    private void SyncOperationalTabVisibility()
    {
        if (_viewModel is null) return;
        _viewModel.SetOperationalTabsVisibility(
            sensors: WP_TAB_SENSORS?.IsSelected == true,
            watchlist: WP_TAB_WATCHLIST?.IsSelected == true,
            operationalLog: WP_TAB_OPERATIONAL_LOG?.IsSelected == true,
            workOrders: WP_TAB_WORKORDERS?.IsSelected == true,
            inspections: WP_TAB_INSPECTIONS?.IsSelected == true,
            alarmsHistory: WP_TAB_ALARM_HISTORY?.IsSelected == true,
            fleetMatrix: WP_TAB_MATRIX?.IsSelected == true);
    }

    private void SyncDiagramAnimationHook()
    {
        bool shouldAnimate = IsLoaded
            && WP_MAP_TAB_PLANT_DIAGRAM is { IsSelected: true }
            && _session is { IsStandbyMode: false, IsPaused: false }
            && WindowState != WindowState.Minimized;
        SetDiagramAnimationAttached(shouldAnimate);
    }

    private void SetDiagramAnimationAttached(bool attach)
    {
        if (attach && !_diagramAnimHookAttached)
        {
            _lastDiagramAnimTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            _lastDiagramRenderingTime = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnDiagramAnimationFrame;
            _diagramAnimHookAttached = true;
        }
        else if (!attach && _diagramAnimHookAttached)
        {
            CompositionTarget.Rendering -= OnDiagramAnimationFrame;
            _diagramAnimHookAttached = false;
            _lastDiagramRenderingTime = TimeSpan.MinValue;
        }
    }

    private void OnDiagramAnimationFrame(object? sender, EventArgs e)
    {
        if (!WP_MAP_TAB_PLANT_DIAGRAM.IsSelected || _session is null || _session.IsStandbyMode || _session.IsPaused || WindowState == WindowState.Minimized)
        {
            SetDiagramAnimationAttached(false);
            return;
        }

        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastDiagramRenderingTime)
            {
                return;
            }
            _lastDiagramRenderingTime = rea.RenderingTime;
        }

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double dt = System.Diagnostics.Stopwatch.GetElapsedTime(_lastDiagramAnimTimestamp, now).TotalSeconds;
        // Cap cleanly at ~60 FPS on 120Hz/144Hz/240Hz monitors while updating every VSync frame on 60Hz displays.
        if (dt < 0.014)
        {
            return;
        }
        _lastDiagramAnimTimestamp = now;

        using var perfScope = WindParkPerfEventSource.Log.BeginScope(WindParkPerfMetric.TimerMainDiagramMs);
        _plantDiagramRenderer.AdvanceAnimationInPlace(dt, isPaused: false);
    }

    private void MapTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, WP_MAP_TABS_CONTROL)) return;

        SyncViewMenuSelectionStates();
        SyncDiagramAnimationHook();
        if (WP_MAP_TAB_PLANT_DIAGRAM.IsSelected)
        {
            Dispatcher.BeginInvoke(DrawPlantDiagram);
        }
        else if (WP_MAP_TAB_OVERVIEW.IsSelected || WP_MAP_TAB_MARKET_FORECAST.IsSelected)
        {
            Dispatcher.BeginInvoke(RedrawVisuals);
        }
    }

    private void RedrawVisuals()
    {
        if (_session is null || _latestSnapshot is null)
        {
            return;
        }

        if (_session.IsStandbyMode || _bootHydrationSequencer is { IsHydrating: true, IsSiteMapOnline: false })
        {
            SiteWakeCanvas?.Children.Clear();
            HistorianSparkCanvas?.Children.Clear();
            if (_session.IsStandbyMode)
            {
                PlantDiagramCanvas?.Children.Clear();
                WP_POWER_BALANCE_CANVAS?.Children.Clear();
            }
            return;
        }

        DrawPlantOverviewVisuals();
        DrawSiteWakeMap(force: false);
        DrawHistorianSparkline();
        DrawPlantDiagram();
        DrawMarketForecast();
    }

    private void DrawPlantOverviewVisuals(bool force = false)
    {
        if (_session is null || _latestSnapshot is null || _session.IsStandbyMode)
        {
            return;
        }

        long nowStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!force
            && _session.SpeedMultiplier >= 10
            && _lastOverviewVisualsTimestamp != 0
            && System.Diagnostics.Stopwatch.GetElapsedTime(_lastOverviewVisualsTimestamp, nowStamp).TotalMilliseconds < 250.0)
        {
            return;
        }
        _lastOverviewVisualsTimestamp = nowStamp;

        if (WP_POWER_BALANCE_CANVAS is not null && WP_POWER_BALANCE_CANVAS.IsVisible)
        {
            var balance = _viewModel.LatestPowerBalance ?? PlantOverviewMetricsCalculator.ComputePowerBalance(_latestSnapshot);
            PlantOverviewVisualRenderer.RenderPowerBalance(WP_POWER_BALANCE_CANVAS, balance);
        }
    }

    private void DrawMarketForecast()
    {
        if (WP_MAP_TAB_MARKET_FORECAST is null || !WP_MAP_TAB_MARKET_FORECAST.IsSelected) return;
        _marketForecastRenderer.Render(MarketForecastCanvas, _latestSnapshot);
    }

    private void DrawPlantDiagram()
    {
        if (!WP_MAP_TAB_PLANT_DIAGRAM.IsSelected || _session is null || _latestSnapshot is null || _session.IsStandbyMode) return;
        int minNumericIntervalMs = _session.SpeedMultiplier >= 50
            ? 500
            : (_session.SpeedMultiplier >= 10 ? 350 : 120);
        var model = _plantDiagramRenderer.Render(
            PlantDiagramCanvas,
            _latestSnapshot,
            ResolveCachedMimicMapPreset(),
            _session.EffectivePlantName,
            minNumericRebuildIntervalMs: minNumericIntervalMs);
        if (WP_PLANT_DIAG_MAP_PILL is not null)
        {
            WP_PLANT_DIAG_MAP_PILL.Text = model.HeaderMapPillText;
        }
        SyncPlantDiagramResetButton();
    }

    private WindPark.Contracts.Presets.MapPreset? ResolveCachedMimicMapPreset()
    {
        string mapId = _session.MapId;
        if (string.IsNullOrWhiteSpace(mapId)) return null;
        if (string.Equals(_cachedMimicMapId, mapId, StringComparison.OrdinalIgnoreCase))
        {
            return _cachedMimicMapPreset;
        }

        _cachedMimicMapId = mapId;
        try
        {
            _cachedMimicMapPreset = WindPark.Adapters.Catalog.MapCatalogAdapter.LoadMapBundle(mapId).Map;
        }
        catch
        {
            _cachedMimicMapPreset = null;
        }

        return _cachedMimicMapPreset;
    }

    private sealed record WakeMapThemePalette(
        SolidColorBrush EmptyBrush,
        SolidColorBrush GridBrush,
        SolidColorBrush FeederBrush,
        SolidColorBrush LotoBgBrush,
        SolidColorBrush LotoBorderBrush,
        SolidColorBrush LotoStrokeBrush,
        SolidColorBrush LotoTextBrush,
        SolidColorBrush NodeBorderBrush,
        SolidColorBrush NodeSelectedStrokeBrush,
        SolidColorBrush LabelBrush,
        SolidColorBrush BladeActiveBrush,
        SolidColorBrush BladeIdleBrush,
        SolidColorBrush BladeSelectedBrush,
        SolidColorBrush CompassFillBrush,
        SolidColorBrush CompassStrokeBrush,
        SolidColorBrush ArrowBrush,
        SolidColorBrush ReadoutBgBrush,
        SolidColorBrush ReadoutBorderBrush,
        SolidColorBrush ReadoutFgBrush,
        Color WakeNominalRgb,
        Color WakeAggressiveRgb,
        Color WakeQuietRgb,
        SolidColorBrush HistWindLineBrush,
        SolidColorBrush HistMwLineBrush,
        SolidColorBrush HistBandLowFill,
        SolidColorBrush HistBandLowLine,
        SolidColorBrush HistBandNomFill,
        SolidColorBrush HistBandNomLine,
        SolidColorBrush HistBandUpperFill,
        SolidColorBrush HistBandUpperLine,
        SolidColorBrush HistBandCritFill,
        SolidColorBrush HistBandCritLine);

    private static readonly WakeMapThemePalette WakeMapDarkPalette = new(
        EmptyBrush: FreezeWakeBrush(Color.FromRgb(148, 163, 184)),
        GridBrush: FreezeWakeBrush(Color.FromArgb(30, 148, 163, 184)),
        FeederBrush: FreezeWakeBrush(Color.FromArgb(130, 88, 164, 214)),
        LotoBgBrush: FreezeWakeBrush(Color.FromArgb(220, 48, 56, 66)),
        LotoBorderBrush: FreezeWakeBrush(Color.FromRgb(162, 173, 184)),
        LotoStrokeBrush: FreezeWakeBrush(Color.FromRgb(213, 220, 227)),
        LotoTextBrush: FreezeWakeBrush(Color.FromRgb(213, 220, 227)),
        NodeBorderBrush: FreezeWakeBrush(Color.FromRgb(14, 17, 20)),
        NodeSelectedStrokeBrush: FreezeWakeBrush(Color.FromRgb(245, 247, 249)),
        LabelBrush: FreezeWakeBrush(Color.FromRgb(213, 220, 227)),
        BladeActiveBrush: FreezeWakeBrush(Color.FromRgb(226, 232, 240)),
        BladeIdleBrush: FreezeWakeBrush(Color.FromRgb(126, 139, 152)),
        BladeSelectedBrush: FreezeWakeBrush(Color.FromRgb(88, 164, 214)),
        CompassFillBrush: FreezeWakeBrush(Color.FromArgb(215, 23, 27, 32)),
        CompassStrokeBrush: FreezeWakeBrush(Color.FromRgb(93, 107, 123)),
        ArrowBrush: FreezeWakeBrush(Color.FromRgb(224, 154, 43)),
        ReadoutBgBrush: FreezeWakeBrush(Color.FromArgb(225, 14, 17, 20)),
        ReadoutBorderBrush: FreezeWakeBrush(Color.FromRgb(65, 75, 86)),
        ReadoutFgBrush: FreezeWakeBrush(Color.FromRgb(213, 220, 227)),
        WakeNominalRgb: Color.FromRgb(78, 173, 115),
        WakeAggressiveRgb: Color.FromRgb(224, 154, 43),
        WakeQuietRgb: Color.FromRgb(88, 164, 214),
        HistWindLineBrush: FreezeWakeBrush(Color.FromRgb(224, 154, 43)),
        HistMwLineBrush: FreezeWakeBrush(Color.FromRgb(78, 173, 115)),
        HistBandLowFill: FreezeWakeBrush(Color.FromArgb(46, 88, 164, 214)),
        HistBandLowLine: FreezeWakeBrush(Color.FromArgb(72, 88, 164, 214)),
        HistBandNomFill: FreezeWakeBrush(Color.FromArgb(34, 78, 173, 115)),
        HistBandNomLine: FreezeWakeBrush(Color.FromArgb(64, 78, 173, 115)),
        HistBandUpperFill: FreezeWakeBrush(Color.FromArgb(42, 224, 154, 43)),
        HistBandUpperLine: FreezeWakeBrush(Color.FromArgb(74, 224, 154, 43)),
        HistBandCritFill: FreezeWakeBrush(Color.FromArgb(52, 207, 52, 60)),
        HistBandCritLine: FreezeWakeBrush(Color.FromArgb(84, 207, 52, 60)));

    private static readonly WakeMapThemePalette WakeMapLightPalette = new(
        EmptyBrush: FreezeWakeBrush(Color.FromRgb(71, 83, 94)),
        GridBrush: FreezeWakeBrush(Color.FromArgb(45, 133, 145, 158)),
        FeederBrush: FreezeWakeBrush(Color.FromArgb(165, 24, 90, 135)),
        LotoBgBrush: FreezeWakeBrush(Color.FromArgb(230, 223, 228, 232)),
        LotoBorderBrush: FreezeWakeBrush(Color.FromRgb(110, 122, 134)),
        LotoStrokeBrush: FreezeWakeBrush(Color.FromRgb(79, 89, 100)),
        LotoTextBrush: FreezeWakeBrush(Color.FromRgb(30, 38, 46)),
        NodeBorderBrush: FreezeWakeBrush(Color.FromRgb(27, 36, 45)),
        NodeSelectedStrokeBrush: FreezeWakeBrush(Color.FromRgb(24, 90, 135)),
        LabelBrush: FreezeWakeBrush(Color.FromRgb(21, 26, 31)),
        BladeActiveBrush: FreezeWakeBrush(Color.FromRgb(30, 41, 59)),
        BladeIdleBrush: FreezeWakeBrush(Color.FromRgb(110, 122, 134)),
        BladeSelectedBrush: FreezeWakeBrush(Color.FromRgb(24, 90, 135)),
        CompassFillBrush: FreezeWakeBrush(Color.FromArgb(235, 231, 235, 239)),
        CompassStrokeBrush: FreezeWakeBrush(Color.FromRgb(133, 145, 158)),
        ArrowBrush: FreezeWakeBrush(Color.FromRgb(180, 83, 9)),
        ReadoutBgBrush: FreezeWakeBrush(Color.FromArgb(240, 255, 255, 255)),
        ReadoutBorderBrush: FreezeWakeBrush(Color.FromRgb(133, 145, 158)),
        ReadoutFgBrush: FreezeWakeBrush(Color.FromRgb(21, 26, 31)),
        WakeNominalRgb: Color.FromRgb(30, 107, 62),
        WakeAggressiveRgb: Color.FromRgb(180, 83, 9),
        WakeQuietRgb: Color.FromRgb(24, 90, 135),
        HistWindLineBrush: FreezeWakeBrush(Color.FromRgb(180, 83, 9)),
        HistMwLineBrush: FreezeWakeBrush(Color.FromRgb(30, 107, 62)),
        HistBandLowFill: FreezeWakeBrush(Color.FromArgb(34, 24, 90, 135)),
        HistBandLowLine: FreezeWakeBrush(Color.FromArgb(72, 24, 90, 135)),
        HistBandNomFill: FreezeWakeBrush(Color.FromArgb(28, 30, 107, 62)),
        HistBandNomLine: FreezeWakeBrush(Color.FromArgb(62, 30, 107, 62)),
        HistBandUpperFill: FreezeWakeBrush(Color.FromArgb(36, 214, 129, 0)),
        HistBandUpperLine: FreezeWakeBrush(Color.FromArgb(76, 214, 129, 0)),
        HistBandCritFill: FreezeWakeBrush(Color.FromArgb(36, 201, 36, 45)),
        HistBandCritLine: FreezeWakeBrush(Color.FromArgb(76, 201, 36, 45)));

    private static WakeMapThemePalette ActiveWakePalette =>
        WindPark.UI.Theme.ScadaThemeManager.IsLightMode ? WakeMapLightPalette : WakeMapDarkPalette;

    private static readonly FontFamily WakeMapConsolasFont = new("Consolas");
    private static readonly DoubleCollection WakeMapFeederDash = FreezeWakeDash(4, 3);
    private static readonly Dictionary<uint, SolidColorBrush> WakeMapDynamicBrushCache = new();
    private static readonly string[] CardinalDirections = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];

    private long _lastWakeMapDrawTimestamp;
    private string? _lastWakeMapFingerprint;

    private static SolidColorBrush FreezeWakeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static DoubleCollection FreezeWakeDash(double on, double off)
    {
        var d = new DoubleCollection { on, off };
        d.Freeze();
        return d;
    }

    private static SolidColorBrush GetCachedWakeBrush(byte a, byte r, byte g, byte b)
    {
        uint key = ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
        if (!WakeMapDynamicBrushCache.TryGetValue(key, out var brush))
        {
            brush = FreezeWakeBrush(Color.FromArgb(a, r, g, b));
            WakeMapDynamicBrushCache[key] = brush;
        }
        return brush;
    }

    private void DrawSiteWakeMap(bool force = true)
    {
        if (WP_MAP_TAB_OVERVIEW is not null && !WP_MAP_TAB_OVERVIEW.IsSelected) return;
        double w = SiteWakeCanvas.ActualWidth;
        double h = SiteWakeCanvas.ActualHeight;
        if (w < 40 || h < 40) return;

        var turbines = _latestSnapshot.TurbineFleet.Turbines;
        if (turbines.Count != _lastRenderedTurbineCount)
        {
            _lastRenderedTurbineCount = turbines.Count;
            _mapZoom = 1.0;
            _mapPanX = 0.0;
            _mapPanY = 0.0;
            if (WP_MAP_RESET_VIEW is not null)
            {
                WP_MAP_RESET_VIEW.Content = "Reset View (100%)";
            }
            force = true;
        }

        // High-speed numeric redraw throttling: skip steady-state numeric-only rebuilds at 10x-100x,
        // while redrawing immediately on selection, zoom/pan, wake mode, wind direction, or state transitions.
        int minNumericIntervalMs = _session.SpeedMultiplier >= 50
            ? 350
            : (_session.SpeedMultiplier >= 10 ? 150 : 0);
        string structuralFp = BuildWakeMapStructuralFingerprint(w, h, turbines);
        long nowStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!force
            && minNumericIntervalMs > 0
            && SiteWakeCanvas.Children.Count > 0
            && string.Equals(_lastWakeMapFingerprint, structuralFp, StringComparison.Ordinal)
            && _lastWakeMapDrawTimestamp != 0
            && System.Diagnostics.Stopwatch.GetElapsedTime(_lastWakeMapDrawTimestamp, nowStamp).TotalMilliseconds < minNumericIntervalMs)
        {
            return;
        }

        _lastWakeMapFingerprint = structuralFp;
        _lastWakeMapDrawTimestamp = nowStamp;

        var pal = ActiveWakePalette;
        SiteWakeCanvas.Children.Clear();
        if (turbines.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "0 Turbines Commissioned. Open Construction... to build Pad #1.",
                Foreground = pal.EmptyBrush,
                FontFamily = WakeMapConsolasFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center
            };
            emptyText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(emptyText, Math.Max(16, (w - emptyText.DesiredSize.Width) * 0.5));
            Canvas.SetTop(emptyText, Math.Max(16, (h - emptyText.DesiredSize.Height) * 0.5));
            SiteWakeCanvas.Children.Add(emptyText);
            return;
        }

        double minX = turbines.Min(t => t.Position.XM) - 250;
        double maxX = turbines.Max(t => t.Position.XM) + 250;
        double minY = turbines.Min(t => t.Position.YM) - 250;
        double maxY = turbines.Max(t => t.Position.YM) + 250;
        double spanX = Math.Max(1.0, maxX - minX);
        double spanY = Math.Max(1.0, maxY - minY);

        double pad = 34.0;
        double baseScale = Math.Min((w - 2 * pad) / spanX, (h - 2 * pad) / spanY);
        double scale = baseScale * _mapZoom;
        double offsetX = (w - (spanX * scale)) / 2.0 + _mapPanX;
        double offsetY = (h - (spanY * scale)) / 2.0 - _mapPanY;

        Point ToScreen(double xm, double ym) => new(
            offsetX + ((xm - minX) * scale),
            h - (offsetY + ((ym - minY) * scale)));

        // Subtle grid lines.
        for (int i = 1; i < 6; i++)
        {
            SiteWakeCanvas.Children.Add(new Line { X1 = w * i / 6.0, Y1 = 0, X2 = w * i / 6.0, Y2 = h, Stroke = pal.GridBrush, StrokeThickness = 1, IsHitTestVisible = false });
            SiteWakeCanvas.Children.Add(new Line { X1 = 0, Y1 = h * i / 6.0, X2 = w, Y2 = h * i / 6.0, Stroke = pal.GridBrush, StrokeThickness = 1, IsHitTestVisible = false });
        }

        // Draw MV feeder collector lines.
        foreach (var group in turbines.GroupBy(t => t.FeederId))
        {
            var ordered = group.OrderBy(t => t.Position.XM).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                var p1 = ToScreen(ordered[i - 1].Position.XM, ordered[i - 1].Position.YM);
                var p2 = ToScreen(ordered[i].Position.XM, ordered[i].Position.YM);
                var feederLine = new Line
                {
                    X1 = p1.X,
                    Y1 = p1.Y,
                    X2 = p2.X,
                    Y2 = p2.Y,
                    Stroke = pal.FeederBrush,
                    StrokeThickness = 2.0,
                    StrokeDashArray = WakeMapFeederDash
                };
                DebugTag.ApplyDynamicTooltip(
                    feederLine,
                    $"WP-MAP-FEEDER-{group.Key}-{i}",
                    $"MV Collector Segment ({group.Key}: {ordered[i - 1].TurbineId} -> {ordered[i].TurbineId})",
                    showPlayerTipWhenNormal: false);
                SiteWakeCanvas.Children.Add(feederLine);
            }
        }

        // Canonical screen-space projection (+X East, +Y South) of WakeConeGeometry.ComputeWorldWakeBasis
        // so visual wake-cone yaw deflection stays strictly 1:1 aligned with WeatherSiteEngine wake physics.
        var (downX, downYScreen, perpX, perpY) = WakeConeGeometry.ComputeScreenWakeBasis(_latestSnapshot.WeatherSite.WindDirectionDeg);

        // Draw dynamic wake cones for spinning turbines using the exact shared WakeConeGeometry contract!
        if (_wakeConeMode != 2)
        foreach (var t in turbines)
        {
            if (_wakeConeMode == 1 && !string.Equals(t.TurbineId, _viewModel.SelectedTurbineId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!WakeConeGeometry.ProducesWake(t) || t.ActivePowerMw <= 0.01) continue;
            var spec = PitchAlgorithmCatalog.Get(t.PitchAlgorithm);
            var cone = WakeConeGeometry.ComputeCone(t);
            var (sDownX, sDownYScreen, sPerpX, sPerpY) = WakeConeGeometry.ComputeSteeredWakeBasis(
                t.WakeSteeringOffsetDeg,
                downX,
                downYScreen,
                perpX,
                perpY);
            var origin = ToScreen(t.Position.XM, t.Position.YM);
            double coneLenPx = cone.LengthM * scale;
            double halfStart = Math.Max(4.0, cone.StartHalfWidthM * scale);
            double halfEnd = Math.Max(halfStart, cone.EndHalfWidthM * scale);

            byte fillAlpha = (byte)Math.Clamp((int)Math.Round(45.0 * spec.WakeDepthScale), 28, 105);
            byte strokeAlpha = (byte)Math.Clamp((int)Math.Round(88.0 * spec.WakeDepthScale), 58, 180);
            Color baseWakeColor = t.PitchAlgorithm switch
            {
                PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => pal.WakeAggressiveRgb,
                PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR or PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED or PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE => pal.WakeQuietRgb,
                _ => pal.WakeNominalRgb
            };

            var poly = new Polygon
            {
                Fill = GetCachedWakeBrush(fillAlpha, baseWakeColor.R, baseWakeColor.G, baseWakeColor.B),
                Stroke = GetCachedWakeBrush(strokeAlpha, baseWakeColor.R, baseWakeColor.G, baseWakeColor.B),
                StrokeThickness = t.PitchAlgorithm == PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT ? 1.6 : 1.0,
                Points =
                [
                    new Point(origin.X + sPerpX * halfStart, origin.Y + sPerpY * halfStart),
                    new Point(origin.X + sDownX * coneLenPx + sPerpX * halfEnd, origin.Y + sDownYScreen * coneLenPx + sPerpY * halfEnd),
                    new Point(origin.X + sDownX * coneLenPx - sPerpX * halfEnd, origin.Y + sDownYScreen * coneLenPx - sPerpY * halfEnd),
                    new Point(origin.X - sPerpX * halfStart, origin.Y - sPerpY * halfStart)
                ]
            };
            string yawNote = Math.Abs(t.WakeSteeringOffsetDeg) >= 0.5
                ? $" • Yaw Steering {t.WakeSteeringOffsetDeg:+0.#;-0.#}°"
                : string.Empty;
            DebugTag.ApplyDynamicTooltip(
                poly,
                $"WP-MAP-WAKE-{t.TurbineId}",
                $"Downstream Wake Cone for {t.TurbineId} [{spec.DisplayName}]: Reach {cone.LengthM:F0} m ({spec.WakeRangeScale:F2}x), Width {spec.WakeWidthScale:F2}x, Depth {spec.WakeDepthScale:F2}x{yawNote} (Wind {_latestSnapshot.WeatherSite.WindDirectionDeg:F0}°)",
                showPlayerTipWhenNormal: true);
            SiteWakeCanvas.Children.Add(poly);
        }

        // Draw clickable turbine nodes with upwind rotor blade diameter lines scaled to each model's RotorDiameterM.
        foreach (var t in turbines)
        {
            var pt = ToScreen(t.Position.XM, t.Position.YM);
            bool selected = t.TurbineId == _viewModel.SelectedTurbineId;
            bool isLoto = t.LotoLocked || t.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;
            bool isSpinning = WakeConeGeometry.ProducesWake(t) && t.ActivePowerMw > 0.01 && !isLoto;
            const double innerRadius = 8.5;
            const double bladeThickness = 2.2;
            const double selectionRingRadius = 12.0;

            var (sDownX, sDownYScreen, sPerpX, sPerpY) = WakeConeGeometry.ComputeSteeredWakeBasis(
                t.WakeSteeringOffsetDeg,
                downX,
                downYScreen,
                perpX,
                perpY);

            if (isLoto)
            {
                var lotoBackdrop = new Border
                {
                    Background = pal.LotoBgBrush,
                    BorderBrush = pal.LotoBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(0),
                    Width = 114,
                    Height = 24,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(lotoBackdrop, pt.X - innerRadius - 4);
                Canvas.SetTop(lotoBackdrop, pt.Y - 12);
                SiteWakeCanvas.Children.Add(lotoBackdrop);
            }

            if (selected)
            {
                // Draw selection halo outside the fixed inner node so selecting never shifts or recolors the blade plane.
                var selectionRing = new Ellipse
                {
                    Width = selectionRingRadius * 2.0,
                    Height = selectionRingRadius * 2.0,
                    Fill = Brushes.Transparent,
                    Stroke = pal.NodeSelectedStrokeBrush,
                    StrokeThickness = 2.0,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(selectionRing, pt.X - selectionRingRadius);
                Canvas.SetTop(selectionRing, pt.Y - selectionRingRadius);
                SiteWakeCanvas.Children.Add(selectionRing);
            }

            string capturedId = t.TurbineId;

            // Tangent upwind rotor blade span line representing this turbine model's approximate RotorDiameterM
            // and individual compass heading (0 deg = North, 90 deg = East, plus fault misalignment and cable untwist).
            // Locked strictly to the inner node perimeter so selection never pushes or recolors the blade plane.
            double rotorDiamM = t.RotorDiameterM > 1.0 ? t.RotorDiameterM : 110.0;
            double minHalfSpanPx = innerRadius + 2.5 + Math.Clamp((rotorDiamM - 70.0) * 0.14, 1.0, 26.0);
            double halfBladePx = Math.Clamp(Math.Max(rotorDiamM * 0.5 * scale, minHalfSpanPx), 12.0, 76.0);
            double headingDeg = ComputeTurbineMapHeadingDeg(t, _latestSnapshot.WeatherSite.WindDirectionDeg);
            double headingRad = headingDeg * Math.PI / 180.0;
            double frontX = Math.Sin(headingRad);
            double frontY = -Math.Cos(headingRad);
            double bladeDirX = Math.Cos(headingRad);
            double bladeDirY = Math.Sin(headingRad);

            double innerStroke = isLoto ? 1.6 : 1.0;
            const double touchDist = innerRadius + 0.5 + (bladeThickness * 0.5);
            double hubX = pt.X + (frontX * touchDist);
            double hubY = pt.Y + (frontY * touchDist);
            Brush bladeStroke = isSpinning ? pal.BladeActiveBrush : pal.BladeIdleBrush;

            var bladeLine = new Line
            {
                X1 = hubX - (bladeDirX * halfBladePx),
                Y1 = hubY - (bladeDirY * halfBladePx),
                X2 = hubX + (bladeDirX * halfBladePx),
                Y2 = hubY + (bladeDirY * halfBladePx),
                Stroke = bladeStroke,
                StrokeThickness = bladeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Cursor = Cursors.Hand
            };
            bladeLine.MouseLeftButtonDown += (_, args) => HandleMapTurbineClick(capturedId, args);
            DebugTag.ApplyDynamicTooltip(
                bladeLine,
                $"WP-MAP-BLADE-{t.TurbineId}",
                $"Rotor Span for {t.TurbineId}: {rotorDiamM:F0} m diameter | Heading {headingDeg:F0}°",
                showPlayerTipWhenNormal: false);
            SiteWakeCanvas.Children.Add(bladeLine);

            var node = new Ellipse
            {
                Width = innerRadius * 2.0,
                Height = innerRadius * 2.0,
                Fill = ScadaMainViewModel.GetStateBrush(t.OperationalState),
                Stroke = isLoto ? pal.LotoStrokeBrush : pal.NodeBorderBrush,
                StrokeThickness = innerStroke,
                Cursor = Cursors.Hand
            };
            DebugTag.ApplyDynamicTooltip(
                node,
                $"WP-MAP-NODE-{t.TurbineId}",
                $"Turbine {t.TurbineId} ({(isLoto ? "LOTO LOCKED OUT" : t.OperationalState.ToString())}): {t.ActivePowerMw:F2} MW | Rotor {rotorDiamM:F0} m | Feeder: {t.FeederId}",
                showPlayerTipWhenNormal: true);

            node.MouseLeftButtonDown += (_, args) => HandleMapTurbineClick(capturedId, args);

            Canvas.SetLeft(node, pt.X - innerRadius);
            Canvas.SetTop(node, pt.Y - innerRadius);
            SiteWakeCanvas.Children.Add(node);

            var label = new TextBlock
            {
                Text = isLoto ? $"{t.TurbineId} [LOTO]" : $"{t.TurbineId}  {t.ActivePowerMw:F1}MW",
                FontFamily = WakeMapConsolasFont,
                FontSize = 10.5,
                FontWeight = isLoto ? FontWeights.Bold : FontWeights.Normal,
                Foreground = isLoto ? pal.LotoTextBrush : pal.LabelBrush,
                Cursor = Cursors.Hand
            };
            label.MouseLeftButtonDown += (_, args) => HandleMapTurbineClick(capturedId, args);
            DebugTag.ApplyDynamicTooltip(
                label,
                $"WP-MAP-LABEL-{t.TurbineId}",
                $"Map Telemetry Label for {t.TurbineId}",
                showPlayerTipWhenNormal: false);
            Canvas.SetLeft(label, pt.X + selectionRingRadius + 5.0);
            Canvas.SetTop(label, pt.Y - 8);
            SiteWakeCanvas.Children.Add(label);
        }

        // Draw live wind speed & direction readout above the enlarged 62x62 wind compass at top-right.
        double avgWindMps = _latestSnapshot.WeatherSite.TurbineWindSamples.Count > 0
            ? _latestSnapshot.WeatherSite.TurbineWindSamples.Values.Average(s => s.EffectiveWindSpeedMps)
            : _latestSnapshot.WeatherSite.FreeStreamWindSpeedMps;
        double windDirDeg = _latestSnapshot.WeatherSite.WindDirectionDeg;
        string cardinal = ToCardinalDirection(windDirDeg);

        var compassReadout = new Border
        {
            Background = pal.ReadoutBgBrush,
            BorderBrush = pal.ReadoutBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(9, 4, 9, 4),
            Child = new TextBlock
            {
                Text = $"{avgWindMps:F1} m/s • {windDirDeg:F0}° {cardinal}",
                FontFamily = WakeMapConsolasFont,
                FontSize = 14.0,
                FontWeight = FontWeights.Bold,
                Foreground = pal.ReadoutFgBrush
            }
        };
        DebugTag.ApplyDynamicTooltip(
            compassReadout,
            "WP-MAP-COMPASS-READOUT",
            $"Average Fleet Wind Speed ({avgWindMps:F1} m/s) & Wind Direction ({windDirDeg:F0}° {cardinal})",
            showPlayerTipWhenNormal: true);
        compassReadout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double readoutTop = 10.0;
        double readoutLeft = Math.Clamp(w - compassReadout.DesiredSize.Width - 10.0, 4.0, Math.Max(4.0, w - compassReadout.DesiredSize.Width - 6.0));
        Canvas.SetLeft(compassReadout, readoutLeft);
        Canvas.SetTop(compassReadout, readoutTop);
        SiteWakeCanvas.Children.Add(compassReadout);

        double cx = Math.Clamp(readoutLeft + (compassReadout.DesiredSize.Width * 0.5), 36.0, Math.Max(36.0, w - 41.0));
        double cy = readoutTop + compassReadout.DesiredSize.Height + 6.0 + 31.0;

        var compassRing = new Ellipse
        {
            Width = 62,
            Height = 62,
            Fill = pal.CompassFillBrush,
            Stroke = pal.CompassStrokeBrush,
            StrokeThickness = 1.6
        };
        DebugTag.ApplyDynamicTooltip(
            compassRing,
            "WP-MAP-COMPASS",
            $"Wind Flow Direction: From {windDirDeg:F0}° ({cardinal}) | Free-Stream {_latestSnapshot.WeatherSite.FreeStreamWindSpeedMps:F1} m/s | Fleet Avg {avgWindMps:F1} m/s",
            showPlayerTipWhenNormal: true);
        Canvas.SetLeft(compassRing, cx - 31);
        Canvas.SetTop(compassRing, cy - 31);
        SiteWakeCanvas.Children.Add(compassRing);

        // Subtle North reference marker at top of compass ring
        var northMark = new TextBlock
        {
            Text = "N",
            FontFamily = WakeMapConsolasFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = pal.EmptyBrush,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(northMark, cx - 3.8);
        Canvas.SetTop(northMark, cy - 29.5);
        SiteWakeCanvas.Children.Add(northMark);

        // Wind direction shaft + filled arrowhead pointing in the direction the wind blows
        double tailX = cx - (downX * 18);
        double tailY = cy - (downYScreen * 18);
        double tipX = cx + (downX * 21);
        double tipY = cy + (downYScreen * 21);
        double headBaseX = cx + (downX * 9);
        double headBaseY = cy + (downYScreen * 9);

        SiteWakeCanvas.Children.Add(new Line
        {
            X1 = tailX,
            Y1 = tailY,
            X2 = headBaseX,
            Y2 = headBaseY,
            Stroke = pal.ArrowBrush,
            StrokeThickness = 3.2,
            IsHitTestVisible = false
        });
        SiteWakeCanvas.Children.Add(new Polygon
        {
            Fill = pal.ArrowBrush,
            Points =
            [
                new Point(tipX, tipY),
                new Point(headBaseX + (perpX * 7.0), headBaseY + (perpY * 7.0)),
                new Point(headBaseX - (perpX * 7.0), headBaseY - (perpY * 7.0))
            ],
            IsHitTestVisible = false
        });
    }

    public static double ComputeTurbineMapHeadingDeg(TurbineUnitState t, double windDirDeg)
    {
        double rawHeading = t.Telemetry is not null
            ? t.Telemetry.YawAngleDeg
            : (windDirDeg + t.WakeSteeringOffsetDeg);
        if (t.StormBroadsideDamageActive)
        {
            rawHeading += t.SafeTelemetry.YawErrorDeg;
        }
        if (t.IsYawUntwistSequenceActive)
        {
            rawHeading += t.SafeTelemetry.CableTwistTurns * 360.0;
        }
        return ((rawHeading % 360.0) + 360.0) % 360.0;
    }

    private string BuildWakeMapStructuralFingerprint(double w, double h, IReadOnlyList<TurbineUnitState> turbines)
    {
        var sb = new System.Text.StringBuilder(160);
        sb.Append((int)Math.Round(w)).Append('x').Append((int)Math.Round(h))
            .Append('|').Append((int)WindPark.UI.Theme.ScadaThemeManager.CurrentMode)
            .Append('|').Append(turbines.Count)
            .Append('|').Append(_viewModel.SelectedTurbineId)
            .Append('|').Append(_wakeConeMode)
            .Append('|').Append(Math.Round(_mapZoom, 3))
            .Append('|').Append(Math.Round(_mapPanX, 1))
            .Append('|').Append(Math.Round(_mapPanY, 1))
            .Append('|').Append((int)Math.Round(_latestSnapshot.WeatherSite.WindDirectionDeg));
        for (int i = 0; i < turbines.Count; i++)
        {
            var t = turbines[i];
            sb.Append('|').Append((int)t.OperationalState)
                .Append(':').Append(t.LotoLocked ? '1' : '0')
                .Append(':').Append((int)t.PitchAlgorithm)
                .Append(':').Append((int)Math.Round(t.WakeSteeringOffsetDeg))
                .Append(':').Append((int)Math.Round(t.RotorDiameterM))
                .Append(':').Append((int)Math.Round(ComputeTurbineMapHeadingDeg(t, _latestSnapshot.WeatherSite.WindDirectionDeg)));
        }
        return sb.ToString();
    }

    private static string ToCardinalDirection(double deg)
    {
        int idx = (int)Math.Round(((deg % 360.0 + 360.0) % 360.0) / 22.5) % 16;
        return CardinalDirections[idx];
    }

    private void DrawHistorianSparkline()
    {
        if (WP_MAP_TAB_OVERVIEW is not null && !WP_MAP_TAB_OVERVIEW.IsSelected) return;
        double w = HistorianSparkCanvas.ActualWidth;
        double h = HistorianSparkCanvas.ActualHeight;
        if (w < 40 || h < 16) return;

        var pal = ActiveWakePalette;
        HistorianSparkCanvas.Children.Clear();
        var samples = _latestSnapshot.RecentHistorian;

        double maxWind = samples is { Count: > 0 }
            ? Math.Max(28.0, samples.Max(s => s.FreeStreamWindSpeedMps) * 1.10)
            : 28.0;

        // Draw muted horizontal wind-speed operating bands behind the sparklines:
        // Blue = Low/Dead Wind (< 3 m/s cut-in), Green = Nominal (3-14 m/s),
        // Yellow = Upper Power / Caution (14-22 m/s), Red = Critical / Cut-Out (>= 22 m/s).
        double WindToY(double windMps) => h - (Math.Clamp(windMps / maxWind, 0.0, 1.0) * h);

        void DrawWindBand(double lowMps, double highMps, SolidColorBrush fill, SolidColorBrush borderTop, string debugId, string tip)
        {
            double yTop = WindToY(highMps);
            double yBottom = WindToY(lowMps);
            double bandH = Math.Max(0.0, yBottom - yTop);
            if (bandH <= 0.5) return;

            var rect = new Rectangle
            {
                Width = w,
                Height = bandH,
                Fill = fill
            };
            DebugTag.ApplyDynamicTooltip(rect, debugId, tip, showPlayerTipWhenNormal: true);
            Canvas.SetLeft(rect, 0);
            Canvas.SetTop(rect, yTop);
            HistorianSparkCanvas.Children.Add(rect);

            if (lowMps > 0.0)
            {
                HistorianSparkCanvas.Children.Add(new Line
                {
                    X1 = 0,
                    Y1 = yBottom,
                    X2 = w,
                    Y2 = yBottom,
                    Stroke = borderTop,
                    StrokeThickness = 0.8,
                    IsHitTestVisible = false
                });
            }
        }

        DrawWindBand(
            0.0, 3.0,
            pal.HistBandLowFill,
            pal.HistBandLowLine,
            "WP-HIST-BAND-LOW",
            "Low Wind Band (0 to 3 m/s: below turbine cut-in)");
        DrawWindBand(
            3.0, 14.0,
            pal.HistBandNomFill,
            pal.HistBandNomLine,
            "WP-HIST-BAND-NOMINAL",
            "Nominal Wind Band (3 to 14 m/s: standard generation)");
        DrawWindBand(
            14.0, 22.0,
            pal.HistBandUpperFill,
            pal.HistBandUpperLine,
            "WP-HIST-BAND-UPPER",
            "Upper Wind Band (14 to 22 m/s: elevated wear)");
        DrawWindBand(
            22.0, maxWind,
            pal.HistBandCritFill,
            pal.HistBandCritLine,
            "WP-HIST-BAND-CRITICAL",
            "Critical Wind Band (22+ m/s: severe gale and cut-out regime)");

        if (samples is null || samples.Count < 2) return;

        double maxMw = Math.Max(10.0, samples.Max(s => s.PoiExportMw) * 1.15);

        var mwLine = new Polyline { Stroke = pal.HistMwLineBrush, StrokeThickness = 2.0 };
        var windLine = new Polyline { Stroke = pal.HistWindLineBrush, StrokeThickness = 1.7 };

        DebugTag.ApplyDynamicTooltip(mwLine, "WP-HIST-LINE-MW", "Historian Series: Total POI Export Power (MW)", showPlayerTipWhenNormal: false);
        DebugTag.ApplyDynamicTooltip(windLine, "WP-HIST-LINE-WIND", "Historian Series: Free-Stream Wind Speed (m/s)", showPlayerTipWhenNormal: false);

        for (int i = 0; i < samples.Count; i++)
        {
            double x = (i / (double)(samples.Count - 1)) * w;
            double yMw = h - (Math.Clamp(samples[i].PoiExportMw / maxMw, 0.0, 1.0) * h);
            double yWind = WindToY(samples[i].FreeStreamWindSpeedMps);
            mwLine.Points.Add(new Point(x, yMw));
            windLine.Points.Add(new Point(x, yWind));
        }

        HistorianSparkCanvas.Children.Add(windLine);
        HistorianSparkCanvas.Children.Add(mwLine);
    }

    internal ScadaMainViewModel CaptureViewModel => _viewModel;

    public void SelectPlantMimicTab()
    {
        if (WP_MAP_TABS_CONTROL is not null && WP_MAP_TAB_PLANT_DIAGRAM is not null)
        {
            WP_MAP_TABS_CONTROL.SelectedItem = WP_MAP_TAB_PLANT_DIAGRAM;
        }
    }

    public void SelectMapTabByIndex(int index)
    {
        if (WP_MAP_TABS_CONTROL is null) return;
        TabItem? target = (index % 3) switch
        {
            1 => WP_MAP_TAB_PLANT_DIAGRAM,
            2 => WP_MAP_TAB_MARKET_FORECAST,
            _ => WP_MAP_TAB_OVERVIEW
        };
        if (target is not null && !ReferenceEquals(WP_MAP_TABS_CONTROL.SelectedItem, target))
        {
            WP_MAP_TABS_CONTROL.SelectedItem = target;
        }
    }

    public void SelectOperationalTabByIndex(int index)
    {
        if (WP_TABS_CONTROL is null) return;
        TabItem? target = (index % 7) switch
        {
            1 => WP_TAB_SENSORS,
            2 => WP_TAB_WATCHLIST,
            3 => WP_TAB_OPERATIONAL_LOG,
            4 => WP_TAB_WORKORDERS,
            5 => WP_TAB_INSPECTIONS,
            6 => WP_TAB_ALARM_HISTORY,
            _ => WP_TAB_MATRIX
        };
        if (target is not null && !ReferenceEquals(WP_TABS_CONTROL.SelectedItem, target))
        {
            WP_TABS_CONTROL.SelectedItem = target;
        }
    }

    public void ApplyStressSensorFilter(
        string category,
        string location,
        string component,
        bool alertsOnly,
        bool watchedOnly,
        string searchText)
    {
        _viewModel.SelectedSensorCategory = category;
        _viewModel.SelectedSensorLocation = location;
        _viewModel.SelectedSensorComponent = component;
        _viewModel.SensorsAlertsOnly = alertsOnly;
        _viewModel.SensorsWatchedOnly = watchedOnly;
        _viewModel.SensorsFilterText = searchText;
    }

    public void ResetStressSensorFilters() => _viewModel.ResetAllSensorFilters();

    public void OpenStressChildConsole(
        string consoleKey,
        string? targetId = null,
        PlantDashboardTab dashboardTab = PlantDashboardTab.Generation)
    {
        if (_session is null || _session.IsStandbyMode) return;

        switch (consoleKey)
        {
            case "PlantMimic":
                OpenPlantMimicPopoutButton_Click(this, new RoutedEventArgs());
                break;

            case "TurbineDetail":
            {
                string uid = string.IsNullOrWhiteSpace(targetId)
                    ? (_latestSnapshot.TurbineFleet.Turbines.FirstOrDefault()?.TurbineId ?? _viewModel.SelectedTurbineId)
                    : targetId;
                OpenTurbineDetailWindow(uid);
                break;
            }

            case "SensorDetail":
            {
                string sid = string.IsNullOrWhiteSpace(targetId) ? "MET-001-ANEM-90" : targetId;
                if (_stressSensorDetailWindow is not null && _stressSensorDetailWindow.IsLoaded)
                {
                    _stressSensorDetailWindow.Close();
                }
                _stressSensorDetailWindow = new SensorDetailWindow(_session, sid, _debugUiEnabled)
                {
                    Owner = this,
                    OpenAlarmEntityRequested = HandleAlarmEntityNavigation
                };
                _stressSensorDetailWindow.Closed += (_, _) => _stressSensorDetailWindow = null;
                _stressSensorDetailWindow.Show();
                break;
            }

            case "BessGridControl":
                OpenBessGridControlButton_Click(this, new RoutedEventArgs());
                break;

            case "DispatchOrder":
            {
                if (_stressDispatchWindow is not null && _stressDispatchWindow.IsLoaded)
                {
                    _stressDispatchWindow.Activate();
                    return;
                }
                var req = new DispatchPrepopulateRequest(
                    ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                    LocationId: string.IsNullOrWhiteSpace(targetId) ? _viewModel.SelectedTurbineId : targetId,
                    Priority: DispatchPriority.SCHEDULE);
                _stressDispatchWindow = new DispatchOrderWindow(_session, req)
                {
                    Owner = this
                };
                _stressDispatchWindow.Closed += (_, _) => _stressDispatchWindow = null;
                _stressDispatchWindow.Show();
                break;
            }

            case "AlertsManagement":
                OpenAlertsManagementButton_Click(this, new RoutedEventArgs());
                break;

            case "CrewStatus":
                CrewStatusReportButton_Click(this, new RoutedEventArgs());
                break;

            case "FarmExpansion":
                OpenFarmExpansionButton_Click(this, new RoutedEventArgs());
                break;

            case "FinancialReport":
                OpenFinancialReportButton_Click(this, new RoutedEventArgs());
                break;

            case "PlantDashboards":
                OpenPlantDashboards(dashboardTab);
                break;

            case "GlobalFeathering":
                GlobalFeatheringButton_Click(this, new RoutedEventArgs());
                break;
        }
    }

    public void CloseAllStressChildWindows() => CloseAllChildWindows();

    internal void ApplyCaptureWindowSetup(ScreenshotWindowSetup setup)
    {
        Width = Math.Clamp(setup.Width, 800, 3840);
        Height = Math.Clamp(setup.Height, 600, 2160);

        if (!string.IsNullOrWhiteSpace(setup.MapTab))
        {
            WP_MAP_TABS_CONTROL.SelectedItem = setup.MapTab.Trim().ToUpperInvariant() switch
            {
                "PLANT_MIMIC" => WP_MAP_TAB_PLANT_DIAGRAM,
                "MARKET_FORECAST" => WP_MAP_TAB_MARKET_FORECAST,
                _ => WP_MAP_TAB_OVERVIEW
            };
        }

        if (!string.IsNullOrWhiteSpace(setup.BottomTab))
        {
            WP_TABS_CONTROL.SelectedItem = setup.BottomTab.Trim().ToUpperInvariant() switch
            {
                "SENSORS" => WP_TAB_SENSORS,
                "WATCHLIST" => WP_TAB_WATCHLIST,
                "OPERATIONAL_LOG" => WP_TAB_OPERATIONAL_LOG,
                "WORK_ORDERS" => WP_TAB_WORKORDERS,
                "INSPECTIONS" => WP_TAB_INSPECTIONS,
                "ALARM_HISTORY" => WP_TAB_ALARM_HISTORY,
                _ => WP_TAB_MATRIX
            };
        }

        if (!string.IsNullOrWhiteSpace(setup.WakeMode))
        {
            _wakeConeMode = setup.WakeMode.Trim().ToUpperInvariant() switch
            {
                "SELECTED_ONLY" => 1,
                "OFF" => 2,
                _ => 0
            };
            WP_MAP_WAKE_TOGGLE.Content = _wakeConeMode switch
            {
                1 => "Wakes: Selected",
                2 => "Wakes: Off",
                _ => "Wakes: All"
            };
        }

        if (!string.IsNullOrWhiteSpace(setup.SelectedTurbineId))
        {
            _viewModel.SelectTurbineById(setup.SelectedTurbineId);
        }

        if (setup.SelectedAlarmIndex.HasValue)
        {
            int idx = setup.SelectedAlarmIndex.Value;
            _viewModel.SelectedAlarm = (idx >= 0 && idx < _viewModel.ActiveAlarms.Count)
                ? _viewModel.ActiveAlarms[idx]
                : null;
        }

        SyncViewMenuSelectionStates();
        UpdateLayout();
        RedrawVisuals();
    }
}
