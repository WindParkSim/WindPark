using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

/// <summary>
/// Standalone ViewModel for ReportsDetailWindow (5 full-column tabs).
/// Holds strictly independent filter state from the left-rail Sensors Summary tab default view.
/// MasterHistory displays the unified BL-184 Alert, Notice, and Message history stream with channel &amp; OpLog filters.
/// </summary>
public sealed class ReportsDetailViewModel : ObservableBase, IDisposable
{
    private readonly ISimulationSessionHost _session;
    private readonly Dispatcher? _ownerDispatcher;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset> _turbineModels;
    private readonly object _collectionSync = new();
    private MessageCatalog _messageCatalog;
    private bool _disposed;
    private int _commandSeq;
    private ScadaSnapshot? _lastSnapshot;
    private long _lastRenderedHistoryVersion = -1L;
    private bool _forceHistoryRebuild;

    private string _selectedSensorCategory = "All Categories";
    private string _selectedSensorLocation = "All Locations";
    private string _selectedSensorComponent = "All Components";
    private string _selectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterOff;
    private bool _sensorsAlertsOnly;
    private bool _sensorsWatchedOnly;
    private string _sensorsFilterText = string.Empty;
    private string _sensorsMatchCountDisplay = "0 / 0";

    private bool _workOrdersHideCompleted = true;
    private string _workOrdersFilterText = string.Empty;
    private string _workOrdersMatchCountDisplay = "0 / 0";

    private string _inspectionsTypeFilter = "All Types";
    private bool _inspectionsGroupFleetSweeps;
    private bool _inspectionsDueSoonOnly;
    private string _inspectionsFilterText = string.Empty;
    private string _inspectionsMatchCountDisplay = "0 / 0";

    private MasterHistoryChannelFilter _historyChannelFilter = MasterHistoryChannelFilter.All;
    private bool _historyIncludeOpLog;
    private string _historySearchText = string.Empty;
    private string _masterHistoryMatchCountDisplay = "0 / 0";
    private bool _isLogNoteComposerOpen;
    private string _logNoteDraftText = string.Empty;

    public ObservableCollection<TurbineRowItem> Turbines { get; } = new();
    public ObservableCollection<ScadaSensorRowItem> ScadaSensors { get; } = new();
    public ObservableCollection<WorkOrderRowItem> WorkOrders { get; } = new();
    public ObservableCollection<InspectionTrackerRowItem> Inspections { get; } = new();
    public ObservableCollection<AlarmHistoryRowItem> MasterHistory { get; } = new();

    public ObservableCollection<string> SensorCategoryFilters { get; } = ["All Categories"];
    public ObservableCollection<string> SensorLocationFilters { get; } = ["All Locations"];
    public ObservableCollection<string> SensorComponentFilters { get; } = ["All Components"];
    public IReadOnlyList<string> SensorAlertFilters { get; } =
    [
        ScadaMainViewModel.SensorAlertFilterOff,
        ScadaMainViewModel.SensorAlertFilterAnySet,
        ScadaMainViewModel.SensorAlertFilterOem,
        ScadaMainViewModel.SensorAlertFilterUser,
        ScadaMainViewModel.SensorAlertFilterSilenced,
        ScadaMainViewModel.SensorAlertFilterNotSet
    ];
    public IReadOnlyList<string> InspectionTypeFilters { get; } = ["All Types", "Safety", "Maintenance", "Other"];

    public ICollectionView ScadaSensorsView { get; }
    public ICollectionView WorkOrdersView { get; }
    public ICollectionView InspectionsView { get; }
    public ICollectionView MasterHistoryView { get; }

    public RelayCommand ToggleWatchSensorCommand { get; }
    public RelayCommand ResetSensorsFiltersCommand { get; }
    public RelayCommand SelectHistoryChannelFilterCommand { get; }
    public RelayCommand ToggleLogNoteComposerCommand { get; }
    public RelayCommand CancelLogNoteCommand { get; }
    public RelayCommand PostLogNoteCommand { get; }

    public ReportsDetailViewModel(ISimulationSessionHost session, bool trackOpenConsoleWindow = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _ownerDispatcher = null;
        _messageCatalog = MessageCatalog.ForLocale(session.ActiveLocale);
        _turbineModels = MapCatalogAdapter.LoadTurbineModelsSafe(session.MapId);

        UiDispatcher.EnableSynchronization(
            _collectionSync,
            Turbines,
            ScadaSensors,
            WorkOrders,
            Inspections,
            MasterHistory,
            SensorCategoryFilters,
            SensorLocationFilters,
            SensorComponentFilters);

        ScadaSensorsView = UiDispatcher.CreateSynchronizedView(ScadaSensors, _collectionSync, MatchesSensorFilter);
        WorkOrdersView = UiDispatcher.CreateSynchronizedView(WorkOrders, _collectionSync, MatchesWorkOrderFilter);
        InspectionsView = UiDispatcher.CreateSynchronizedView(Inspections, _collectionSync, MatchesInspectionFilter);
        MasterHistoryView = UiDispatcher.CreateSynchronizedView(MasterHistory, _collectionSync, MatchesMasterHistoryFilter);
        _ownerDispatcher = UiDispatcher.CaptureOwner(ScadaSensorsView, WorkOrdersView, InspectionsView, MasterHistoryView);
        _snapshotCoalescer = new UiSnapshotCoalescer(
            schedule: work => UiDispatcher.Marshal(_ownerDispatcher, work, () => _disposed),
            apply: ApplySnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: trackOpenConsoleWindow);

        ToggleWatchSensorCommand = new RelayCommand(p =>
        {
            string? sid = p is ScadaSensorRowItem row ? row.SensorId : p as string;
            if (!string.IsNullOrWhiteSpace(sid))
            {
                _session.SetSensorWatched(sid, !_session.IsSensorWatched(sid));
                if (_lastSnapshot is not null)
                {
                    lock (_collectionSync)
                    {
                        RefreshSensors(_lastSnapshot);
                    }
                }
            }
        });

        ResetSensorsFiltersCommand = new RelayCommand(_ => ResetAllSensorFilters());
        SelectHistoryChannelFilterCommand = new RelayCommand(p =>
        {
            if (p is MasterHistoryChannelFilter cf)
            {
                HistoryChannelFilter = cf;
            }
            else if (p is string raw && Enum.TryParse<MasterHistoryChannelFilter>(raw, ignoreCase: true, out var parsed))
            {
                HistoryChannelFilter = parsed;
            }
        });
        ToggleLogNoteComposerCommand = new RelayCommand(_ => IsLogNoteComposerOpen = !IsLogNoteComposerOpen);
        CancelLogNoteCommand = new RelayCommand(_ =>
        {
            LogNoteDraftText = string.Empty;
            IsLogNoteComposerOpen = false;
        });
        PostLogNoteCommand = new RelayCommand(_ => PostOperatorNote(), _ => !string.IsNullOrWhiteSpace(LogNoteDraftText));

        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.WatchedSensorsChanged += OnAuxiliaryChanged;
        _session.UserAlarmRulesChanged += OnAuxiliaryChanged;
        _session.SilencedSensorAlertsChanged += OnAuxiliaryChanged;
        _session.ActiveLocaleChanged += OnActiveLocaleChanged;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;

        ApplySnapshot(_session.CurrentSnapshot);
    }

    public string SelectedSensorCategory
    {
        get => _selectedSensorCategory;
        set { if (SetProperty(ref _selectedSensorCategory, string.IsNullOrWhiteSpace(value) ? "All Categories" : value)) RefreshSensorsView(); }
    }
    public string SelectedSensorLocation
    {
        get => _selectedSensorLocation;
        set { if (SetProperty(ref _selectedSensorLocation, string.IsNullOrWhiteSpace(value) ? "All Locations" : value)) RefreshSensorsView(); }
    }
    public string SelectedSensorComponent
    {
        get => _selectedSensorComponent;
        set { if (SetProperty(ref _selectedSensorComponent, string.IsNullOrWhiteSpace(value) ? "All Components" : value)) RefreshSensorsView(); }
    }
    public string SelectedSensorAlertFilter
    {
        get => _selectedSensorAlertFilter;
        set { if (SetProperty(ref _selectedSensorAlertFilter, string.IsNullOrWhiteSpace(value) ? ScadaMainViewModel.SensorAlertFilterOff : value)) RefreshSensorsView(); }
    }
    public bool SensorsAlertsOnly
    {
        get => _sensorsAlertsOnly;
        set { if (SetProperty(ref _sensorsAlertsOnly, value)) RefreshSensorsView(); }
    }
    public bool SensorsWatchedOnly
    {
        get => _sensorsWatchedOnly;
        set { if (SetProperty(ref _sensorsWatchedOnly, value)) RefreshSensorsView(); }
    }
    public string SensorsFilterText
    {
        get => _sensorsFilterText;
        set { if (SetProperty(ref _sensorsFilterText, value)) RefreshSensorsView(); }
    }
    public string SensorsMatchCountDisplay { get => _sensorsMatchCountDisplay; private set => SetProperty(ref _sensorsMatchCountDisplay, value); }

    public bool WorkOrdersHideCompleted
    {
        get => _workOrdersHideCompleted;
        set { if (SetProperty(ref _workOrdersHideCompleted, value)) RefreshWorkOrdersView(); }
    }
    public string WorkOrdersFilterText
    {
        get => _workOrdersFilterText;
        set { if (SetProperty(ref _workOrdersFilterText, value)) RefreshWorkOrdersView(); }
    }
    public string WorkOrdersMatchCountDisplay { get => _workOrdersMatchCountDisplay; private set => SetProperty(ref _workOrdersMatchCountDisplay, value); }

    public string InspectionsTypeFilter
    {
        get => _inspectionsTypeFilter;
        set { if (SetProperty(ref _inspectionsTypeFilter, string.IsNullOrWhiteSpace(value) ? "All Types" : value)) RefreshInspectionsView(); }
    }
    public bool InspectionsGroupFleetSweeps
    {
        get => _inspectionsGroupFleetSweeps;
        set
        {
            if (SetProperty(ref _inspectionsGroupFleetSweeps, value) && _lastSnapshot is not null)
            {
                RefreshInspections(_lastSnapshot);
            }
        }
    }
    public bool InspectionsDueSoonOnly
    {
        get => _inspectionsDueSoonOnly;
        set { if (SetProperty(ref _inspectionsDueSoonOnly, value)) RefreshInspectionsView(); }
    }
    public string InspectionsFilterText
    {
        get => _inspectionsFilterText;
        set { if (SetProperty(ref _inspectionsFilterText, value)) RefreshInspectionsView(); }
    }
    public string InspectionsMatchCountDisplay { get => _inspectionsMatchCountDisplay; private set => SetProperty(ref _inspectionsMatchCountDisplay, value); }

    public MasterHistoryChannelFilter HistoryChannelFilter
    {
        get => _historyChannelFilter;
        set
        {
            if (SetProperty(ref _historyChannelFilter, value))
            {
                OnPropertyChanged(nameof(IsHistoryFilterAllSelected));
                OnPropertyChanged(nameof(IsHistoryFilterAlertsSelected));
                OnPropertyChanged(nameof(IsHistoryFilterNoticesSelected));
                OnPropertyChanged(nameof(IsHistoryFilterMessagesSelected));
                RefreshMasterHistoryView();
            }
        }
    }

    public bool IsHistoryFilterAllSelected => _historyChannelFilter == MasterHistoryChannelFilter.All;
    public bool IsHistoryFilterAlertsSelected => _historyChannelFilter == MasterHistoryChannelFilter.Alerts;
    public bool IsHistoryFilterNoticesSelected => _historyChannelFilter == MasterHistoryChannelFilter.Notices;
    public bool IsHistoryFilterMessagesSelected => _historyChannelFilter == MasterHistoryChannelFilter.Messages;

    public bool HistoryIncludeOpLog
    {
        get => _historyIncludeOpLog;
        set { if (SetProperty(ref _historyIncludeOpLog, value)) RefreshMasterHistoryView(); }
    }

    public string HistorySearchText
    {
        get => _historySearchText;
        set
        {
            if (SetProperty(ref _historySearchText, value))
            {
                OnPropertyChanged(nameof(OperationalLogFilterText));
                RefreshMasterHistoryView();
            }
        }
    }

    public string OperationalLogFilterText
    {
        get => _historySearchText;
        set => HistorySearchText = value;
    }

    public string MasterHistoryMatchCountDisplay
    {
        get => _masterHistoryMatchCountDisplay;
        private set => SetProperty(ref _masterHistoryMatchCountDisplay, value);
    }

    public bool IsLogNoteComposerOpen { get => _isLogNoteComposerOpen; set => SetProperty(ref _isLogNoteComposerOpen, value); }
    public string LogNoteDraftText
    {
        get => _logNoteDraftText;
        set
        {
            if (SetProperty(ref _logNoteDraftText, value))
            {
                PostLogNoteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public void ResetAllSensorFilters()
    {
        SelectedSensorCategory = "All Categories";
        SelectedSensorLocation = "All Locations";
        SelectedSensorComponent = "All Components";
        SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterOff;
        SensorsAlertsOnly = false;
        SensorsWatchedOnly = false;
        SensorsFilterText = string.Empty;
    }

    public void ApplySensorFilter(SensorFilterNavigationRequest request)
    {
        SelectedSensorCategory = string.IsNullOrWhiteSpace(request.Category) ? "All Categories" : request.Category.Trim();
        SelectedSensorLocation = string.IsNullOrWhiteSpace(request.HostEntityId)
            ? "All Locations"
            : ScadaSensorStatusBuilder.ResolveLocationDisplay(request.HostEntityId);
        SelectedSensorComponent = string.IsNullOrWhiteSpace(request.ComponentKey)
            ? "All Components"
            : SensorCatalog.ResolveComponentDisplay(request.ComponentKey);
        SensorsFilterText = !string.IsNullOrWhiteSpace(request.ControllerModuleId)
            ? request.ControllerModuleId.Trim()
            : (request.SearchText?.Trim() ?? string.Empty);
    }

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        if (_disposed) return;
        _lastSnapshot = snapshot;
        lock (_collectionSync)
        {
            RefreshTurbines(snapshot);
            RefreshSensors(snapshot);
            RefreshWorkOrders(snapshot);
            RefreshInspections(snapshot);
            RefreshMasterHistory(snapshot);
        }
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) =>
        _snapshotCoalescer.Post(snapshot);

    private void OnAuxiliaryChanged() =>
        UiDispatcher.Marshal(_ownerDispatcher, () => { if (_lastSnapshot is not null) { lock (_collectionSync) RefreshSensors(_lastSnapshot); } }, () => _disposed);

    private void OnActiveLocaleChanged(string locale) =>
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            _messageCatalog = MessageCatalog.ForLocale(locale);
            _forceHistoryRebuild = true;
            _lastRenderedHistoryVersion = -1L;
            if (_lastSnapshot is not null) ApplySnapshot(_lastSnapshot);
        }, () => _disposed);

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            _forceHistoryRebuild = true;
            _lastRenderedHistoryVersion = -1L;
            if (_lastSnapshot is not null) ApplySnapshot(_lastSnapshot);
        }, () => _disposed);

    private void PostOperatorNote()
    {
        string text = (LogNoteDraftText ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"rep-note-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "PLANT-WIDE",
            CommandType: CommandType.ADD_OPERATIONAL_LOG_NOTE,
            Payload: new Dictionary<string, string>
            {
                ["targetEntityId"] = "PLANT-WIDE",
                ["note"] = text
            }));
        if (res.IsValid)
        {
            LogNoteDraftText = string.Empty;
            IsLogNoteComposerOpen = false;
            ApplySnapshot(_session.CurrentSnapshot);
        }
    }

    private void RefreshTurbines(ScadaSnapshot snapshot)
    {
        var turbines = snapshot.TurbineFleet.Turbines;
        var nextTurbines = new List<TurbineRowItem>(turbines.Count);
        for (int i = 0; i < turbines.Count; i++)
        {
            nextTurbines.Add(ScadaMainViewModel.BuildTurbineRowItem(turbines[i], snapshot));
        }
        ObservableCollectionSync.SyncInPlace(Turbines, nextTurbines);
    }

    private void RefreshSensors(ScadaSnapshot snapshot)
    {
        var watched = _session.GetWatchedSensorIds();
        var userRules = _session.GetUserAlarmRules();
        HashSet<string>? userRuleIds = null;
        HashSet<string>? silencedUserIds = null;
        for (int i = 0; i < userRules.Count; i++)
        {
            var r = userRules[i];
            if (string.IsNullOrWhiteSpace(r.SensorId)) continue;
            userRuleIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            userRuleIds.Add(r.SensorId);
            if (!r.Enabled)
            {
                silencedUserIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                silencedUserIds.Add(r.SensorId);
            }
        }

        HashSet<string>? silencedOemIds = null;
        var silencedOemKeys = _session.GetSilencedOemSensorAlertKeys();
        if (silencedOemKeys.Count > 0)
        {
            foreach (string key in silencedOemKeys)
            {
                if (SensorOemAlertCatalog.TryParseMonitorKey(key, out string sid, out _))
                {
                    silencedOemIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    silencedOemIds.Add(sid);
                }
            }
        }

        var rawSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        var seenIds = new HashSet<string>(rawSensors.Count, StringComparer.OrdinalIgnoreCase);
        var uniqueSensors = new List<ScadaSensorStatusItem>(rawSensors.Count);
        var cats = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var locs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var comps = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rawSensors.Count; i++)
        {
            var s = rawSensors[i];
            if (!seenIds.Add(s.SensorId)) continue;
            uniqueSensors.Add(s);
            cats.Add(s.Category);
            locs.Add(s.LocationDisplay);
            if (!string.IsNullOrWhiteSpace(s.ComponentDisplay)) comps.Add(s.ComponentDisplay);
        }

        ObservableCollectionSync.SyncByKey(
            ScadaSensors,
            uniqueSensors,
            sourceKey: static s => s.SensorId,
            rowKey: static r => r.SensorId,
            createRow: s => ScadaMainViewModel.BuildScadaSensorRow(
                s,
                watched.Contains(s.SensorId),
                SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId).Count > 0,
                userRuleIds is not null && userRuleIds.Contains(s.SensorId),
                (silencedOemIds is not null && silencedOemIds.Contains(s.SensorId))
                    || (silencedUserIds is not null && silencedUserIds.Contains(s.SensorId))),
            updateRow: (row, s) => ScadaMainViewModel.UpdateScadaSensorRow(
                row,
                s,
                watched.Contains(s.SensorId),
                SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId).Count > 0,
                userRuleIds is not null && userRuleIds.Contains(s.SensorId),
                (silencedOemIds is not null && silencedOemIds.Contains(s.SensorId))
                    || (silencedUserIds is not null && silencedUserIds.Contains(s.SensorId))),
            keyComparer: StringComparer.OrdinalIgnoreCase);

        SyncOptions(SensorCategoryFilters, "All Categories", cats);
        SyncOptions(SensorLocationFilters, "All Locations", locs);
        SyncOptions(SensorComponentFilters, "All Components", comps);
        RefreshSensorsView();
    }

    private static void SyncOptions(ObservableCollection<string> target, string allLabel, SortedSet<string> values)
    {
        var desired = new List<string>(values.Count + 1) { allLabel };
        foreach (string v in values) desired.Add(v);
        ObservableCollectionSync.SyncInPlace(target, desired, StringComparer.OrdinalIgnoreCase);
    }

    private void RefreshWorkOrders(ScadaSnapshot snapshot)
    {
        var wos = snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        var nextWorkOrders = new List<WorkOrderRowItem>(wos.Count);
        foreach (var wo in wos
            .OrderByDescending(static w => w.ArrivalSequence)
            .ThenByDescending(static w => w.CreatedAtTick)
            .ThenByDescending(static w => w.WorkOrderId, StringComparer.OrdinalIgnoreCase))
        {
            nextWorkOrders.Add(ScadaMainViewModel.BuildWorkOrderRow(
                wo,
                snapshot.Tick,
                snapshot.PlantBessGrid.PlantEmergencyActive,
                snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining,
                snapshot.WorkEmergency.SafeCraneBookings));
        }
        ObservableCollectionSync.SyncInPlace(WorkOrders, nextWorkOrders);
        RefreshWorkOrdersView();
    }

    private void RefreshInspections(ScadaSnapshot snapshot)
    {
        var rows = InspectionTrackerCatalog.BuildRows(
            snapshot,
            _session.GetCustomInspectionTrackers(),
            _turbineModels,
            groupFleetSweeps: _inspectionsGroupFleetSweeps);
        var nextRows = new List<InspectionTrackerRowItem>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            nextRows.Add(ScadaMainViewModel.BuildInspectionRow(rows[i]));
        }
        ObservableCollectionSync.SyncInPlace(Inspections, nextRows);
        RefreshInspectionsView();
    }

    private void RefreshMasterHistory(ScadaSnapshot snapshot)
    {
        bool forceRebuild = _forceHistoryRebuild;
        if (!forceRebuild
            && snapshot.HistoryVersion > 0
            && snapshot.HistoryVersion == _lastRenderedHistoryVersion)
        {
            return;
        }

        _lastRenderedHistoryVersion = snapshot.HistoryVersion;
        _forceHistoryRebuild = false;

        var master = snapshot.SafeMasterHistory;
        bool changed = ScadaMainViewModel.SyncNewestFirstInPlace(
            MasterHistory,
            master,
            static ev => $"{ev.SequenceId}:{ev.EventId}:{ev.InboxState}:{ev.LastUpdatedTick ?? ev.Tick}",
            static row => $"{row.SequenceId}:{row.EventId}:{row.InboxState}:{row.RawEvent?.LastUpdatedTick ?? row.RawEvent?.Tick ?? 0}",
            ev => MasterHistoryRowBuilder.BuildRow(ev, snapshot, _messageCatalog, ReactivateHistoryItem),
            (_, _) => !forceRebuild);

        if (changed || forceRebuild || MasterHistoryMatchCountDisplay == "0 / 0")
        {
            MasterHistoryView.Refresh();
            MasterHistoryMatchCountDisplay = $"{MasterHistoryView.Cast<object>().Count()} / {MasterHistory.Count}";
        }
    }

    private void ReactivateHistoryItem(string eventId, string _)
    {
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"rep-restore-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: null,
            CommandType: CommandType.REACTIVATE_ALARM,
            Payload: new Dictionary<string, string> { ["eventId"] = eventId }));
        if (res.IsValid)
        {
            ApplySnapshot(_session.CurrentSnapshot);
        }
    }

    private bool MatchesSensorFilter(object item)
    {
        if (item is not ScadaSensorRowItem s) return true;
        if (!string.Equals(_selectedSensorCategory, "All Categories", StringComparison.OrdinalIgnoreCase) && !string.Equals(s.Category, _selectedSensorCategory, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(_selectedSensorLocation, "All Locations", StringComparison.OrdinalIgnoreCase) && !string.Equals(s.LocationDisplay, _selectedSensorLocation, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(_selectedSensorComponent, "All Components", StringComparison.OrdinalIgnoreCase) && !string.Equals(s.ComponentDisplay, _selectedSensorComponent, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(_selectedSensorAlertFilter, ScadaMainViewModel.SensorAlertFilterAnySet, StringComparison.OrdinalIgnoreCase) && !s.HasOemAlert && !s.HasUserAlert) return false;
        if (string.Equals(_selectedSensorAlertFilter, ScadaMainViewModel.SensorAlertFilterOem, StringComparison.OrdinalIgnoreCase) && !s.HasOemAlert) return false;
        if (string.Equals(_selectedSensorAlertFilter, ScadaMainViewModel.SensorAlertFilterUser, StringComparison.OrdinalIgnoreCase) && !s.HasUserAlert) return false;
        if (string.Equals(_selectedSensorAlertFilter, ScadaMainViewModel.SensorAlertFilterSilenced, StringComparison.OrdinalIgnoreCase) && !s.HasSilencedAlert) return false;
        if (string.Equals(_selectedSensorAlertFilter, ScadaMainViewModel.SensorAlertFilterNotSet, StringComparison.OrdinalIgnoreCase) && (s.HasOemAlert || s.HasUserAlert)) return false;
        if (_sensorsAlertsOnly && !s.IsAlertOrFault) return false;
        if (_sensorsWatchedOnly && !s.IsWatched) return false;
        if (string.IsNullOrWhiteSpace(_sensorsFilterText)) return true;
        string q = _sensorsFilterText.Trim();
        return s.SensorId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.SensorName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.LocationDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.ControllerModuleId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.StatusLabel.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesWorkOrderFilter(object item)
    {
        if (item is not WorkOrderRowItem w) return true;
        if (_workOrdersHideCompleted && w.IsTerminal) return false;
        if (string.IsNullOrWhiteSpace(_workOrdersFilterText)) return true;
        string q = _workOrdersFilterText.Trim();
        return w.WorkOrderId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || w.TargetEntityId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || w.TitleDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || w.CrewDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || w.StatusDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesInspectionFilter(object item)
    {
        if (item is not InspectionTrackerRowItem row) return true;
        if (!string.Equals(_inspectionsTypeFilter, "All Types", StringComparison.OrdinalIgnoreCase) && !string.Equals(row.TypeDisplay, _inspectionsTypeFilter, StringComparison.OrdinalIgnoreCase)) return false;
        // "Due Soon" includes BOTH OVERDUE and DUE_SOON (rejects only NOMINAL).
        if (_inspectionsDueSoonOnly && row.Data.Urgency == InspectionDueUrgency.NOMINAL) return false;
        if (string.IsNullOrWhiteSpace(_inspectionsFilterText)) return true;
        string q = _inspectionsFilterText.Trim();
        return row.LocationDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.TypeDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.DueDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesMasterHistoryFilter(object item)
    {
        if (item is not AlarmHistoryRowItem row) return true;
        return MasterHistoryRowBuilder.MatchesFilter(row, _historyChannelFilter, _historyIncludeOpLog, _historySearchText);
    }

    private void RefreshMasterHistoryView()
    {
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            int visible;
            int total;
            lock (_collectionSync)
            {
                MasterHistoryView.Refresh();
                visible = MasterHistoryView.Cast<object>().Count();
                total = MasterHistory.Count;
            }
            MasterHistoryMatchCountDisplay = $"{visible} / {total}";
        }, () => _disposed);
    }

    private void RefreshSensorsView()
    {
        lock (_collectionSync)
        {
            ScadaSensorsView.Refresh();
            SensorsMatchCountDisplay = $"{ScadaSensorsView.Cast<object>().Count()} / {ScadaSensors.Count}";
        }
    }

    private void RefreshWorkOrdersView()
    {
        lock (_collectionSync)
        {
            WorkOrdersView.Refresh();
            WorkOrdersMatchCountDisplay = $"{WorkOrdersView.Cast<object>().Count()} / {WorkOrders.Count}";
        }
    }

    private void RefreshInspectionsView()
    {
        lock (_collectionSync)
        {
            InspectionsView.Refresh();
            InspectionsMatchCountDisplay = $"{InspectionsView.Cast<object>().Count()} / {Inspections.Count}";
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _snapshotCoalescer.Cancel();
        _session.SnapshotUpdated -= OnSnapshotUpdated;
        _session.WatchedSensorsChanged -= OnAuxiliaryChanged;
        _session.UserAlarmRulesChanged -= OnAuxiliaryChanged;
        _session.SilencedSensorAlertsChanged -= OnAuxiliaryChanged;
        _session.ActiveLocaleChanged -= OnActiveLocaleChanged;
        ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        UiDispatcher.DisableSynchronization(
            Turbines,
            ScadaSensors,
            WorkOrders,
            Inspections,
            MasterHistory,
            SensorCategoryFilters,
            SensorLocationFilters,
            SensorComponentFilters);
    }
}
