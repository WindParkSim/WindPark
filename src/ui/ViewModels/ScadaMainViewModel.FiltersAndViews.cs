using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed partial class ScadaMainViewModel
{
    private string _mapTitle = string.Empty;

    public string MapTitle { get => _mapTitle; private set => SetProperty(ref _mapTitle, value); }
    public Visibility HasCommissionedTurbinesVisibility => _session.CurrentSnapshot.TurbineFleet.Turbines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility EmptyFleetPlaceholderVisibility => _session.CurrentSnapshot.TurbineFleet.Turbines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private Visibility _debugControlsVisibility = Visibility.Collapsed;

    public Visibility DebugControlsVisibility
    {
        get => _debugControlsVisibility;
        private set => SetProperty(ref _debugControlsVisibility, value);
    }

    public void SetDebugModeEnabled(bool enabled)
    {
        _debugModeEnabled = enabled;
        DebugControlsVisibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        OnPropertyChanged(nameof(IsDebugUiEnabled));
        OnPropertyChanged(nameof(DebugUiVisibility));
        if (_lastAppliedSnapshot is not null)
        {
            ApplySnapshot(_lastAppliedSnapshot);
        }
    }

    public IReadOnlyList<WorkOrderSubsystem> WorkSubsystems { get; }
    public IReadOnlyList<WorkSchedulingMode> WorkSchedulingModes { get; }

    public ObservableCollection<TurbineRowItem> Turbines { get; } = new();

    public ObservableCollection<AlarmRowItem> ActiveAlarms { get; } = new();

    public ObservableCollection<AlarmHistoryRowItem> AcknowledgedAlarms { get; } = new();

    public ObservableCollection<OperationalLogRowItem> OperationalLog { get; } = new();

    public ObservableCollection<WorkOrderRowItem> WorkOrders { get; } = new();

    public ObservableCollection<InspectionTrackerRowItem> Inspections { get; } = new();

    public ObservableCollection<ElectricalAssetRowItem> ElectricalAssets { get; } = new();

    public ObservableCollection<ScadaSensorRowItem> ScadaSensors { get; } = new();

    public ObservableCollection<WatchlistRowItem> Watchlist { get; } = new();

    public Visibility WatchlistEmptyVisibility => Watchlist.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string WatchlistCountDisplay => $"{Watchlist.Count} Pinned";

    private string _turbineMatrixCountDisplay = "0 Turbines";

    public string TurbineMatrixCountDisplay { get => _turbineMatrixCountDisplay; private set => SetProperty(ref _turbineMatrixCountDisplay, value); }

    private string _workOrdersMatchCountDisplay = "0 / 0";

    public string WorkOrdersMatchCountDisplay { get => _workOrdersMatchCountDisplay; private set => SetProperty(ref _workOrdersMatchCountDisplay, value); }

    private Visibility _workOrdersEmptyVisibility = Visibility.Collapsed;

    public Visibility WorkOrdersEmptyVisibility { get => _workOrdersEmptyVisibility; private set => SetProperty(ref _workOrdersEmptyVisibility, value); }

    private string _inspectionsMatchCountDisplay = "0 / 0";

    public string InspectionsMatchCountDisplay { get => _inspectionsMatchCountDisplay; private set => SetProperty(ref _inspectionsMatchCountDisplay, value); }

    private Visibility _inspectionsEmptyVisibility = Visibility.Collapsed;

    public Visibility InspectionsEmptyVisibility { get => _inspectionsEmptyVisibility; private set => SetProperty(ref _inspectionsEmptyVisibility, value); }

    public ICollectionView ActiveAlarmsView { get; private set; } = null!;

    public ICollectionView ScadaSensorsView { get; private set; } = null!;

    public ICollectionView OperationalLogView { get; private set; } = null!;

    public ICollectionView WorkOrdersView { get; private set; } = null!;

    public ICollectionView InspectionsView { get; private set; } = null!;

    public ICollectionView AcknowledgedAlarmsView { get; private set; } = null!;

    public IReadOnlyList<string> InspectionTypeFilters { get; } = ["All Types", "Safety", "Maintenance", "Other"];

    public const string SensorAlertFilterOff = "Alert Filter: Off";
    public const string SensorAlertFilterAnySet = "Alert Filter: Any Set";
    public const string SensorAlertFilterOem = "Alert Filter: OEM";
    public const string SensorAlertFilterUser = "Alert Filter: User";
    public const string SensorAlertFilterSilenced = "Alert Filter: Silenced";
    public const string SensorAlertFilterNotSet = "Alert Filter: Not Set";

    public IReadOnlyList<string> SensorAlertFilters { get; } =
    [
        SensorAlertFilterOff,
        SensorAlertFilterAnySet,
        SensorAlertFilterOem,
        SensorAlertFilterUser,
        SensorAlertFilterSilenced,
        SensorAlertFilterNotSet
    ];

    public ObservableCollection<string> SensorCategoryFilters { get; } = ["All Categories"];

    public ObservableCollection<string> SensorLocationFilters { get; } = ["All Locations"];

    public ObservableCollection<string> SensorComponentFilters { get; } = ["All Components"];

    private bool HasActiveSensorFilters =>
        !string.Equals(_selectedSensorCategory, "All Categories", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(_selectedSensorLocation, "All Locations", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(_selectedSensorComponent, "All Components", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(_selectedSensorAlertFilter, SensorAlertFilterOff, StringComparison.OrdinalIgnoreCase)
        || _sensorsAlertsOnly
        || _sensorsWatchedOnly
        || !string.IsNullOrWhiteSpace(_sensorsFilterText);

    public string SensorsFilterText
    {
        get => _sensorsFilterText;
        set
        {
            if (SetProperty(ref _sensorsFilterText, value))
            {
                ClearSensorsFilterCommand.RaiseCanExecuteChanged();
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public string SelectedSensorCategory
    {
        get => _selectedSensorCategory;
        set
        {
            if (SetProperty(ref _selectedSensorCategory, string.IsNullOrWhiteSpace(value) ? "All Categories" : value))
            {
                UpdateCascadingSensorFilterOptions(resetInvalidChildren: true);
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public string SelectedSensorLocation
    {
        get => _selectedSensorLocation;
        set
        {
            if (SetProperty(ref _selectedSensorLocation, string.IsNullOrWhiteSpace(value) ? "All Locations" : value))
            {
                UpdateCascadingSensorFilterOptions(resetInvalidChildren: true);
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public string SelectedSensorComponent
    {
        get => _selectedSensorComponent;
        set
        {
            if (SetProperty(ref _selectedSensorComponent, string.IsNullOrWhiteSpace(value) ? "All Components" : value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public string SelectedSensorAlertFilter
    {
        get => _selectedSensorAlertFilter;
        set
        {
            if (SetProperty(ref _selectedSensorAlertFilter, string.IsNullOrWhiteSpace(value) ? SensorAlertFilterOff : value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public bool SensorsAlertsOnly
    {
        get => _sensorsAlertsOnly;
        set
        {
            if (SetProperty(ref _sensorsAlertsOnly, value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public bool SensorsWatchedOnly
    {
        get => _sensorsWatchedOnly;
        set
        {
            if (SetProperty(ref _sensorsWatchedOnly, value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public void ResetAllSensorFilters()
    {
        SelectedSensorCategory = "All Categories";
        SelectedSensorLocation = "All Locations";
        SelectedSensorComponent = "All Components";
        SelectedSensorAlertFilter = SensorAlertFilterOff;
        SensorsAlertsOnly = false;
        SensorsWatchedOnly = false;
        SensorsFilterText = string.Empty;
    }

    /// <summary>
    /// Applies an equipment-and-component sensor filter emitted by TurbineDetailWindow or any
    /// future equipment detail dialog so WP-TAB-SENSORS immediately focuses on those sensors.
    /// </summary>
    private bool _isSensorsTabVisible = true;
    private bool _sensorsRefreshDeferred;
    private bool _isWatchlistTabVisible = true;
    private bool _watchlistRefreshDeferred;
    private bool _isOperationalLogTabVisible = true;
    private bool _operationalLogRefreshDeferred;
    private bool _isWorkOrdersTabVisible = true;
    private bool _workOrdersRefreshDeferred;
    private bool _isInspectionsTabVisible = true;
    private bool _inspectionsRefreshDeferred;
    private bool _isAlarmsHistoryTabVisible = true;
    private bool _alarmsHistoryRefreshDeferred;
    private bool _isMatrixTabVisible = true;
    private bool _matrixRefreshDeferred;

    private readonly Dictionary<string, ScadaSensorRowItem> _sensorRowsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WatchlistRowItem> _watchlistRowsByEntryId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ScadaSensorStatusItem> _watchlistSensorLookup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TurbineUnitState> _watchlistTurbineLookup = new(StringComparer.OrdinalIgnoreCase);

    public void SetSensorsTabVisible(bool visible)
    {
        if (_isSensorsTabVisible == visible)
        {
            return;
        }

        _isSensorsTabVisible = visible;
        if (visible && _sensorsRefreshDeferred)
        {
            _sensorsRefreshDeferred = false;
            RefreshScadaSensors(_lastAppliedSnapshot ?? _session.CurrentSnapshot);
        }
    }

    public void SetOperationalTabsVisibility(
        bool sensors,
        bool watchlist,
        bool operationalLog,
        bool workOrders,
        bool inspections,
        bool alarmsHistory,
        bool fleetMatrix = true)
    {
        var snap = _lastAppliedSnapshot ?? _session.CurrentSnapshot;

        bool sensorsBecameVisible = !_isSensorsTabVisible && sensors;
        _isSensorsTabVisible = sensors;
        if (sensorsBecameVisible && _sensorsRefreshDeferred)
        {
            _sensorsRefreshDeferred = false;
            RefreshScadaSensors(snap);
        }

        bool watchlistBecameVisible = !_isWatchlistTabVisible && watchlist;
        _isWatchlistTabVisible = watchlist;
        if (watchlistBecameVisible && _watchlistRefreshDeferred)
        {
            _watchlistRefreshDeferred = false;
            RefreshWatchlist(snap);
        }

        bool opLogBecameVisible = !_isOperationalLogTabVisible && operationalLog;
        _isOperationalLogTabVisible = operationalLog;
        if (opLogBecameVisible && _operationalLogRefreshDeferred)
        {
            _operationalLogRefreshDeferred = false;
            RefreshOperationalLog(snap);
        }

        bool workOrdersBecameVisible = !_isWorkOrdersTabVisible && workOrders;
        _isWorkOrdersTabVisible = workOrders;
        if (workOrdersBecameVisible && _workOrdersRefreshDeferred)
        {
            _workOrdersRefreshDeferred = false;
            RefreshWorkOrders(snap);
        }

        bool inspectionsBecameVisible = !_isInspectionsTabVisible && inspections;
        _isInspectionsTabVisible = inspections;
        if (inspectionsBecameVisible && _inspectionsRefreshDeferred)
        {
            _inspectionsRefreshDeferred = false;
            RefreshInspections(snap);
        }

        bool alarmsHistBecameVisible = !_isAlarmsHistoryTabVisible && alarmsHistory;
        _isAlarmsHistoryTabVisible = alarmsHistory;
        if (alarmsHistBecameVisible && _alarmsHistoryRefreshDeferred)
        {
            _alarmsHistoryRefreshDeferred = false;
            RefreshAcknowledgedAlarms(snap);
        }

        bool matrixBecameVisible = !_isMatrixTabVisible && fleetMatrix;
        _isMatrixTabVisible = fleetMatrix;
        if (matrixBecameVisible && _matrixRefreshDeferred)
        {
            _matrixRefreshDeferred = false;
            RefreshTurbineMatrix(snap);
        }
    }

    public void ApplyEquipmentSensorFilter(SensorFilterNavigationRequest request)
    {
        _isSensorsTabVisible = true;
        if (_sensorsRefreshDeferred)
        {
            _sensorsRefreshDeferred = false;
            RefreshScadaSensors(_lastAppliedSnapshot ?? _session.CurrentSnapshot);
        }
        string targetCategory = string.IsNullOrWhiteSpace(request.Category)
            ? "All Categories"
            : request.Category.Trim();
        string targetLocation = string.IsNullOrWhiteSpace(request.HostEntityId)
            ? "All Locations"
            : ScadaSensorStatusBuilder.ResolveLocationDisplay(request.HostEntityId);
        string targetComponent = string.IsNullOrWhiteSpace(request.ComponentKey)
            ? "All Components"
            : SensorCatalog.ResolveComponentDisplay(request.ComponentKey);

        _selectedSensorCategory = targetCategory;
        _selectedSensorLocation = targetLocation;
        _selectedSensorComponent = targetComponent;
        _selectedSensorAlertFilter = SensorAlertFilterOff;
        UpdateCascadingSensorFilterOptions(resetInvalidChildren: false);
        EnsureFilterOptionPresent(SensorCategoryFilters, targetCategory);
        EnsureFilterOptionPresent(SensorLocationFilters, targetLocation);
        EnsureFilterOptionPresent(SensorComponentFilters, targetComponent);
        OnPropertyChanged(nameof(SelectedSensorCategory));
        OnPropertyChanged(nameof(SelectedSensorLocation));
        OnPropertyChanged(nameof(SelectedSensorComponent));
        OnPropertyChanged(nameof(SelectedSensorAlertFilter));
        SensorsAlertsOnly = false;
        SensorsWatchedOnly = false;
        SensorsFilterText = !string.IsNullOrWhiteSpace(request.ControllerModuleId)
            ? request.ControllerModuleId.Trim()
            : (request.SearchText?.Trim() ?? string.Empty);
        ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
        RefreshSensorsViewAndCount();

        string scopeLabel = !string.IsNullOrWhiteSpace(request.ControllerModuleId)
            ? request.ControllerModuleId.Trim().ToUpperInvariant()
            : (string.Equals(targetComponent, "All Components", StringComparison.OrdinalIgnoreCase)
                ? targetLocation
                : $"{targetLocation} / {targetComponent}");
        LastCommandStatus = $"Opened Sensors tab filtered to {scopeLabel} ({SensorsMatchCountDisplay}).";
    }

    private static void EnsureFilterOptionPresent(ObservableCollection<string> options, string value)
    {
        if (!options.Any(o => string.Equals(o, value, StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(value);
        }
    }

    public string SensorsMatchCountDisplay
    {
        get => _sensorsMatchCountDisplay;
        private set => SetProperty(ref _sensorsMatchCountDisplay, value);
    }

    private void RefreshSensorsViewAndCount(bool forceViewRefresh = true)
    {
        if (_disposed) return;
        if (UiDispatcher.IsOnOwnerThread(_ownerDispatcher))
        {
            RefreshSensorsViewAndCountCore(forceViewRefresh);
            return;
        }
        UiDispatcher.Marshal(_ownerDispatcher, () => RefreshSensorsViewAndCountCore(forceViewRefresh), () => _disposed);
    }

    private void RefreshSensorsViewAndCountCore(bool forceViewRefresh)
    {
        lock (_collectionSync)
        {
            if (forceViewRefresh)
            {
                ScadaSensorsView?.Refresh();
            }

            if (!HasActiveSensorFilters)
            {
                SensorsMatchCountDisplay = $"{ScadaSensors.Count} / {ScadaSensors.Count}";
                SensorsEmptyStateVisibility = ScadaSensors.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            int visible = ScadaSensorsView?.Cast<object>().Count() ?? ScadaSensors.Count;
            SensorsMatchCountDisplay = $"{visible} / {ScadaSensors.Count}";
            SensorsEmptyStateVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public string OperationalLogFilterText
    {
        get => _operationalLogFilterText;
        set
        {
            if (SetProperty(ref _operationalLogFilterText, value))
            {
                UiDispatcher.Marshal(_ownerDispatcher, () =>
                {
                    lock (_collectionSync)
                    {
                        OperationalLogView?.Refresh();
                    }
                }, () => _disposed);
            }
        }
    }

    public string WorkOrdersFilterText
    {
        get => _workOrdersFilterText;
        set
        {
            if (SetProperty(ref _workOrdersFilterText, value))
            {
                ClearWorkOrdersFilterCommand.RaiseCanExecuteChanged();
                RefreshWorkOrdersViewAndCount();
            }
        }
    }

    public bool WorkOrdersHideCompleted
    {
        get => _workOrdersHideCompleted;
        set
        {
            if (SetProperty(ref _workOrdersHideCompleted, value))
            {
                RefreshWorkOrdersViewAndCount();
            }
        }
    }

    private void RefreshWorkOrdersViewAndCount()
    {
        if (_disposed) return;
        if (UiDispatcher.IsOnOwnerThread(_ownerDispatcher))
        {
            RefreshWorkOrdersViewAndCountCore();
            return;
        }
        UiDispatcher.Marshal(_ownerDispatcher, RefreshWorkOrdersViewAndCountCore, () => _disposed);
    }

    private void RefreshWorkOrdersViewAndCountCore()
    {
        lock (_collectionSync)
        {
            WorkOrdersView?.Refresh();
            int visible = WorkOrdersView?.Cast<object>().Count() ?? WorkOrders.Count;
            WorkOrdersMatchCountDisplay = $"{visible} / {WorkOrders.Count}";
            WorkOrdersEmptyVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public string InspectionsFilterText
    {
        get => _inspectionsFilterText;
        set
        {
            if (SetProperty(ref _inspectionsFilterText, value))
            {
                ClearInspectionsFilterCommand.RaiseCanExecuteChanged();
                RefreshInspectionsViewAndCount();
            }
        }
    }

    public string InspectionsTypeFilter
    {
        get => _inspectionsTypeFilter;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "All Types" : value;
            if (SetProperty(ref _inspectionsTypeFilter, normalized))
            {
                RefreshInspectionsViewAndCount();
            }
        }
    }

    public bool InspectionsGroupFleetSweeps
    {
        get => _inspectionsGroupFleetSweeps;
        set
        {
            if (SetProperty(ref _inspectionsGroupFleetSweeps, value))
            {
                RefreshInspections(_session.CurrentSnapshot);
            }
        }
    }

    public bool InspectionsDueSoonOnly
    {
        get => _inspectionsDueSoonOnly;
        set
        {
            if (SetProperty(ref _inspectionsDueSoonOnly, value))
            {
                RefreshInspectionsViewAndCount();
            }
        }
    }

    private void RefreshInspectionsViewAndCount()
    {
        if (_disposed) return;
        if (UiDispatcher.IsOnOwnerThread(_ownerDispatcher))
        {
            RefreshInspectionsViewAndCountCore();
            return;
        }
        UiDispatcher.Marshal(_ownerDispatcher, RefreshInspectionsViewAndCountCore, () => _disposed);
    }

    private void RefreshInspectionsViewAndCountCore()
    {
        lock (_collectionSync)
        {
            InspectionsView?.Refresh();
            int visible = InspectionsView?.Cast<object>().Count() ?? Inspections.Count;
            InspectionsMatchCountDisplay = $"{visible} / {Inspections.Count}";
            InspectionsEmptyVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public string AlarmsHistoryFilterText
    {
        get => _alarmsHistoryFilterText;
        set
        {
            if (SetProperty(ref _alarmsHistoryFilterText, value))
            {
                UiDispatcher.Marshal(_ownerDispatcher, () =>
                {
                    lock (_collectionSync)
                    {
                        AcknowledgedAlarmsView?.Refresh();
                    }
                }, () => _disposed);
            }
        }
    }

    private void InitializeCollectionViews()
    {
        UiDispatcher.EnableSynchronization(
            _collectionSync,
            Turbines,
            ElectricalAssets,
            Watchlist,
            SensorCategoryFilters,
            SensorLocationFilters,
            SensorComponentFilters);

        ActiveAlarmsView = UiDispatcher.CreateSynchronizedView(ActiveAlarms, _collectionSync, item =>
        {
            if (item is not AlarmRowItem alarm) return true;
            return MatchesActiveAlarmBuckets(alarm);
        });

        ScadaSensorsView = UiDispatcher.CreateSynchronizedView(ScadaSensors, _collectionSync, item =>
        {
            if (item is not ScadaSensorRowItem s) return true;

            if (!string.Equals(_selectedSensorCategory, "All Categories", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.Category, _selectedSensorCategory, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.Equals(_selectedSensorLocation, "All Locations", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.LocationDisplay, _selectedSensorLocation, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.Equals(_selectedSensorComponent, "All Components", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.ComponentDisplay, _selectedSensorComponent, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.ComponentKey, _selectedSensorComponent, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.Equals(_selectedSensorAlertFilter, SensorAlertFilterAnySet, StringComparison.OrdinalIgnoreCase)
                && !s.HasOemAlert && !s.HasUserAlert)
            {
                return false;
            }
            if (string.Equals(_selectedSensorAlertFilter, SensorAlertFilterOem, StringComparison.OrdinalIgnoreCase)
                && !s.HasOemAlert)
            {
                return false;
            }
            if (string.Equals(_selectedSensorAlertFilter, SensorAlertFilterUser, StringComparison.OrdinalIgnoreCase)
                && !s.HasUserAlert)
            {
                return false;
            }
            if (string.Equals(_selectedSensorAlertFilter, SensorAlertFilterSilenced, StringComparison.OrdinalIgnoreCase)
                && !s.HasSilencedAlert)
            {
                return false;
            }
            if (string.Equals(_selectedSensorAlertFilter, SensorAlertFilterNotSet, StringComparison.OrdinalIgnoreCase)
                && (s.HasOemAlert || s.HasUserAlert))
            {
                return false;
            }

            if (_sensorsAlertsOnly && !s.IsAlertOrFault)
            {
                return false;
            }

            if (_sensorsWatchedOnly && !s.IsWatched)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(_sensorsFilterText)) return true;
            string q = _sensorsFilterText.Trim();
            return s.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.LocationDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ComponentDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ComponentKey.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ControllerModuleId.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ControllerDisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.SensorName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.SensorId.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.StatusLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (s.IsWatched && "watched".Contains(q, StringComparison.OrdinalIgnoreCase));
        });

        OperationalLogView = UiDispatcher.CreateSynchronizedView(OperationalLog, _collectionSync, item =>
        {
            if (string.IsNullOrWhiteSpace(_operationalLogFilterText)) return true;
            if (item is not OperationalLogRowItem e) return true;
            string q = _operationalLogFilterText.Trim();
            return e.CategoryLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
                || e.HeaderLineDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || e.Summary.Contains(q, StringComparison.OrdinalIgnoreCase);
        });

        WorkOrdersView = UiDispatcher.CreateSynchronizedView(WorkOrders, _collectionSync, item =>
        {
            if (item is not WorkOrderRowItem w) return true;
            if (_workOrdersHideCompleted && w.IsTerminal) return false;
            if (string.IsNullOrWhiteSpace(_workOrdersFilterText)) return true;
            string q = _workOrdersFilterText.Trim();
            return w.WorkOrderId.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.TitleDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.TargetEntityId.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.ResourceDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.PriorityDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.CrewDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.StatusDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
        });

        AcknowledgedAlarmsView = UiDispatcher.CreateSynchronizedView(AcknowledgedAlarms, _collectionSync, item =>
        {
            if (string.IsNullOrWhiteSpace(_alarmsHistoryFilterText)) return true;
            if (item is not AlarmHistoryRowItem a) return true;
            string q = _alarmsHistoryFilterText.Trim();
            return a.AlarmCode.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Severity.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Unit.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.SensorSource.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Summary.Contains(q, StringComparison.OrdinalIgnoreCase);
        });

        InspectionsView = UiDispatcher.CreateSynchronizedView(Inspections, _collectionSync, item =>
        {
            if (item is not InspectionTrackerRowItem row) return true;
            if (!string.Equals(_inspectionsTypeFilter, "All Types", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(row.TypeDisplay, _inspectionsTypeFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (_inspectionsDueSoonOnly && row.Data.Urgency == InspectionDueUrgency.NOMINAL)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(_inspectionsFilterText)) return true;
            string q = _inspectionsFilterText.Trim();
            return row.LocationDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.TypeDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.LastTestDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.DueDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (row.Data.IsCustom && "custom".Contains(q, StringComparison.OrdinalIgnoreCase));
        });
    }

    public void RefreshScadaSensors(ScadaSnapshot snapshot)
    {
        if (!_isSensorsTabVisible && ScadaSensors.Count > 0)
        {
            _sensorsRefreshDeferred = true;
            return;
        }

        lock (_collectionSync)
        {
            RefreshScadaSensorsCore(snapshot);
        }
    }

    private void OnSensorAlertConfigChanged() =>
        UiDispatcher.Marshal(
            _ownerDispatcher,
            () => RefreshScadaSensors(_lastAppliedSnapshot ?? _session.CurrentSnapshot),
            () => _disposed);

    private void RefreshScadaSensorsCore(ScadaSnapshot snapshot)
    {
        _sensorsRefreshDeferred = false;
        var watched = _session.GetWatchedSensorIds();
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);

        HashSet<string>? userRuleSensorIds = null;
        HashSet<string>? silencedUserSensorIds = null;
        var userRules = _session.GetUserAlarmRules();
        for (int i = 0; i < userRules.Count; i++)
        {
            var rule = userRules[i];
            if (string.IsNullOrWhiteSpace(rule.SensorId)) continue;
            userRuleSensorIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            userRuleSensorIds.Add(rule.SensorId);
            if (!rule.Enabled)
            {
                silencedUserSensorIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                silencedUserSensorIds.Add(rule.SensorId);
            }
        }

        HashSet<string>? silencedOemSensorIds = null;
        var silencedOemKeys = _session.GetSilencedOemSensorAlertKeys();
        if (silencedOemKeys.Count > 0)
        {
            foreach (var key in silencedOemKeys)
            {
                if (SensorOemAlertCatalog.TryParseMonitorKey(key, out string sid, out _))
                {
                    silencedOemSensorIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    silencedOemSensorIds.Add(sid);
                }
            }
        }

        bool structuralChanged = false;
        bool anyStatusChanged = false;
        bool anyWatchedChanged = false;
        bool anyAlertChanged = false;
        bool anyMonitorChanged = false;

        bool sameOrder = ScadaSensors.Count == allSensors.Count;
        if (sameOrder)
        {
            for (int i = 0; i < allSensors.Count; i++)
            {
                if (!string.Equals(ScadaSensors[i].SensorId, allSensors[i].SensorId, StringComparison.OrdinalIgnoreCase))
                {
                    sameOrder = false;
                    break;
                }
            }
        }

        if (sameOrder)
        {
            var palette = ScadaThemeManager.CurrentPalette;
            for (int i = 0; i < allSensors.Count; i++)
            {
                var sensor = allSensors[i];
                Brush statusBrush = ResolveSensorStatusBrush(sensor.HealthLevel);
                bool isWatched = watched.Contains(sensor.SensorId);
                bool isAlertOrFault = sensor.HealthLevel != ScadaSensorHealthLevel.ONLINE
                    || sensor.SoftGlitchActive
                    || sensor.HardwareFaultActive
                    || sensor.RebootTicksRemaining > 0;
                bool hasOemAlert = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(sensor.SensorId).Count > 0;
                bool hasUserAlert = userRuleSensorIds is not null && userRuleSensorIds.Contains(sensor.SensorId);
                bool hasSilencedAlert = (silencedOemSensorIds is not null && silencedOemSensorIds.Contains(sensor.SensorId))
                    || (silencedUserSensorIds is not null && silencedUserSensorIds.Contains(sensor.SensorId));
                var (pipFill, pipStroke) = ResolveSensorPipFillAndStroke(sensor.HealthLevel, palette);
                var delta = ScadaSensors[i].UpdateLiveState(
                    statusLabel: sensor.StatusLabel,
                    statusBrush: statusBrush,
                    isWatched: isWatched,
                    watchedLabel: isWatched ? "★ YES" : "-",
                    watchedBrush: isWatched ? NominalBrush : MutedTickBrush,
                    isAlertOrFault: isAlertOrFault,
                    hasOemAlert: hasOemAlert,
                    hasUserAlert: hasUserAlert,
                    hasSilencedAlert: hasSilencedAlert,
                    liveValueDisplay: sensor.CurrentValueDisplay,
                    statusPipBrush: ResolveSensorPipBrush(sensor.HealthLevel, palette),
                    statusPipFillBrush: pipFill,
                    statusPipStrokeBrush: pipStroke);
                anyStatusChanged |= delta.StatusChanged;
                anyWatchedChanged |= delta.WatchedChanged;
                anyAlertChanged |= delta.AlertChanged;
                anyMonitorChanged |= delta.MonitorChanged;
            }
        }
        else
        {
            structuralChanged = true;
            var desiredIds = new HashSet<string>(allSensors.Count, StringComparer.OrdinalIgnoreCase);
            var uniqueSensors = new List<ScadaSensorStatusItem>(allSensors.Count);
            for (int i = 0; i < allSensors.Count; i++)
            {
                var s = allSensors[i];
                if (desiredIds.Add(s.SensorId))
                {
                    uniqueSensors.Add(s);
                }
            }

            for (int i = ScadaSensors.Count - 1; i >= 0; i--)
            {
                string existingId = ScadaSensors[i].SensorId;
                if (!desiredIds.Contains(existingId))
                {
                    ScadaSensors.RemoveAt(i);
                    _sensorRowsById.Remove(existingId);
                }
            }

            var palette = ScadaThemeManager.CurrentPalette;
            for (int i = 0; i < uniqueSensors.Count; i++)
            {
                var sensor = uniqueSensors[i];
                Brush statusBrush = ResolveSensorStatusBrush(sensor.HealthLevel);
                bool isWatched = watched.Contains(sensor.SensorId);
                bool isAlertOrFault = sensor.HealthLevel != ScadaSensorHealthLevel.ONLINE
                    || sensor.SoftGlitchActive
                    || sensor.HardwareFaultActive
                    || sensor.RebootTicksRemaining > 0;
                bool hasOemAlert = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(sensor.SensorId).Count > 0;
                bool hasUserAlert = userRuleSensorIds is not null && userRuleSensorIds.Contains(sensor.SensorId);
                bool hasSilencedAlert = (silencedOemSensorIds is not null && silencedOemSensorIds.Contains(sensor.SensorId))
                    || (silencedUserSensorIds is not null && silencedUserSensorIds.Contains(sensor.SensorId));

                if (_sensorRowsById.TryGetValue(sensor.SensorId, out var existingRow))
                {
                    var (pipFill, pipStroke) = ResolveSensorPipFillAndStroke(sensor.HealthLevel, palette);
                    var delta = existingRow.UpdateLiveState(
                        statusLabel: sensor.StatusLabel,
                        statusBrush: statusBrush,
                        isWatched: isWatched,
                        watchedLabel: isWatched ? "★ YES" : "-",
                        watchedBrush: isWatched ? NominalBrush : MutedTickBrush,
                        isAlertOrFault: isAlertOrFault,
                        hasOemAlert: hasOemAlert,
                        hasUserAlert: hasUserAlert,
                        hasSilencedAlert: hasSilencedAlert,
                        liveValueDisplay: sensor.CurrentValueDisplay,
                        statusPipBrush: ResolveSensorPipBrush(sensor.HealthLevel, palette),
                        statusPipFillBrush: pipFill,
                        statusPipStrokeBrush: pipStroke);
                    anyStatusChanged |= delta.StatusChanged;
                    anyWatchedChanged |= delta.WatchedChanged;
                    anyAlertChanged |= delta.AlertChanged;
                    anyMonitorChanged |= delta.MonitorChanged;

                    int currentIdx = -1;
                    for (int j = i; j < ScadaSensors.Count; j++)
                    {
                        if (ReferenceEquals(ScadaSensors[j], existingRow))
                        {
                            currentIdx = j;
                            break;
                        }
                    }

                    if (currentIdx < 0)
                    {
                        ScadaSensors.Insert(i, existingRow);
                    }
                    else if (currentIdx != i)
                    {
                        ScadaSensors.Move(currentIdx, i);
                    }
                }
                else
                {
                    var (pipFill, pipStroke) = ResolveSensorPipFillAndStroke(sensor.HealthLevel, palette);
                    var created = new ScadaSensorRowItem(
                        SensorId: sensor.SensorId,
                        Category: sensor.Category,
                        LocationDisplay: sensor.LocationDisplay,
                        SensorName: sensor.SensorName,
                        StatusLabel: sensor.StatusLabel,
                        StatusBrush: statusBrush,
                        IsWatched: isWatched,
                        WatchedLabel: isWatched ? "★ YES" : "-",
                        WatchedBrush: isWatched ? NominalBrush : MutedTickBrush,
                        IsAlertOrFault: isAlertOrFault,
                        HostEntityId: sensor.HostEntityId,
                        ComponentKey: sensor.ComponentKey,
                        ComponentDisplay: sensor.ComponentDisplay,
                        ControllerModuleId: sensor.ControllerModuleId,
                        ControllerDisplayName: sensor.ControllerDisplayName,
                        HasOemAlert: hasOemAlert,
                        HasUserAlert: hasUserAlert,
                        HasSilencedAlert: hasSilencedAlert,
                        LiveValueDisplay: sensor.CurrentValueDisplay,
                        StatusPipBrush: ResolveSensorPipBrush(sensor.HealthLevel, palette),
                        StatusPipFillBrush: pipFill,
                        StatusPipStrokeBrush: pipStroke);
                    _sensorRowsById[sensor.SensorId] = created;
                    ScadaSensors.Insert(i, created);
                }
            }

            while (ScadaSensors.Count > uniqueSensors.Count)
            {
                string removedId = ScadaSensors[^1].SensorId;
                ScadaSensors.RemoveAt(ScadaSensors.Count - 1);
                _sensorRowsById.Remove(removedId);
            }
        }

        if (structuralChanged || SensorCategoryFilters.Count <= 1)
        {
            UpdateCascadingSensorFilterOptions(resetInvalidChildren: false);
            RefreshSensorsViewAndCount(forceViewRefresh: HasActiveSensorFilters);
        }
        else if ((_sensorsAlertsOnly && anyAlertChanged)
            || (_sensorsWatchedOnly && anyWatchedChanged)
            || (!string.Equals(_selectedSensorAlertFilter, SensorAlertFilterOff, StringComparison.OrdinalIgnoreCase) && anyMonitorChanged)
            || (!string.IsNullOrWhiteSpace(_sensorsFilterText) && (anyStatusChanged || anyWatchedChanged || anyMonitorChanged)))
        {
            RefreshSensorsViewAndCount(forceViewRefresh: true);
        }
    }

    internal static ScadaSensorRowItem BuildScadaSensorRow(
        ScadaSensorStatusItem sensor,
        bool isWatched,
        bool hasOemAlert,
        bool hasUserAlert,
        bool hasSilencedAlert)
    {
        bool isAlertOrFault = sensor.HealthLevel != ScadaSensorHealthLevel.ONLINE
            || sensor.SoftGlitchActive
            || sensor.HardwareFaultActive
            || sensor.RebootTicksRemaining > 0;
        var (pipFill, pipStroke) = ResolveSensorPipFillAndStroke(sensor.HealthLevel);
        return new ScadaSensorRowItem(
            SensorId: sensor.SensorId,
            Category: sensor.Category,
            LocationDisplay: sensor.LocationDisplay,
            SensorName: sensor.SensorName,
            StatusLabel: sensor.StatusLabel,
            StatusBrush: ResolveSensorStatusBrush(sensor.HealthLevel),
            IsWatched: isWatched,
            WatchedLabel: isWatched ? "★ YES" : "-",
            WatchedBrush: isWatched ? NominalBrush : MutedTickBrush,
            IsAlertOrFault: isAlertOrFault,
            HostEntityId: sensor.HostEntityId,
            ComponentKey: sensor.ComponentKey,
            ComponentDisplay: sensor.ComponentDisplay,
            ControllerModuleId: sensor.ControllerModuleId,
            ControllerDisplayName: sensor.ControllerDisplayName,
            HasOemAlert: hasOemAlert,
            HasUserAlert: hasUserAlert,
            HasSilencedAlert: hasSilencedAlert,
            LiveValueDisplay: sensor.CurrentValueDisplay,
            StatusPipBrush: ResolveSensorPipBrush(sensor.HealthLevel),
            StatusPipFillBrush: pipFill,
            StatusPipStrokeBrush: pipStroke);
    }

    internal static (bool StatusChanged, bool WatchedChanged, bool AlertChanged, bool MonitorChanged) UpdateScadaSensorRow(
        ScadaSensorRowItem row,
        ScadaSensorStatusItem sensor,
        bool isWatched,
        bool hasOemAlert,
        bool hasUserAlert,
        bool hasSilencedAlert)
    {
        bool isAlertOrFault = sensor.HealthLevel != ScadaSensorHealthLevel.ONLINE
            || sensor.SoftGlitchActive
            || sensor.HardwareFaultActive
            || sensor.RebootTicksRemaining > 0;
        var (pipFill, pipStroke) = ResolveSensorPipFillAndStroke(sensor.HealthLevel);
        return row.UpdateLiveState(
            statusLabel: sensor.StatusLabel,
            statusBrush: ResolveSensorStatusBrush(sensor.HealthLevel),
            isWatched: isWatched,
            watchedLabel: isWatched ? "★ YES" : "-",
            watchedBrush: isWatched ? NominalBrush : MutedTickBrush,
            isAlertOrFault: isAlertOrFault,
            hasOemAlert: hasOemAlert,
            hasUserAlert: hasUserAlert,
            hasSilencedAlert: hasSilencedAlert,
            liveValueDisplay: sensor.CurrentValueDisplay,
            statusPipBrush: ResolveSensorPipBrush(sensor.HealthLevel),
            statusPipFillBrush: pipFill,
            statusPipStrokeBrush: pipStroke);
    }

    private static Brush ResolveSensorStatusBrush(ScadaSensorHealthLevel healthLevel) => healthLevel switch
    {
        ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => CriticalBrush,
        ScadaSensorHealthLevel.WARNING => WarningBrush,
        _ => NominalBrush
    };

    /// <summary>
    /// Refreshes Category -> Location -> Component cascading sensor filter dropdowns (BL-115).
    /// When a parent filter changes, invalid child selections automatically reset to "All ...".
    /// </summary>
    private void UpdateCascadingSensorFilterOptions(bool resetInvalidChildren)
    {
        var allRows = ScadaSensors;

        var categoryOptions = allRows
            .Select(static r => r.Category)
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        SyncFilterOptions(SensorCategoryFilters, "All Categories", categoryOptions, resetInvalidChildren ? null : _selectedSensorCategory);

        bool hasCatFilter = !string.Equals(_selectedSensorCategory, "All Categories", StringComparison.OrdinalIgnoreCase);
        IEnumerable<ScadaSensorRowItem> catFiltered = hasCatFilter
            ? allRows.Where(r => string.Equals(r.Category, _selectedSensorCategory, StringComparison.OrdinalIgnoreCase))
            : allRows;

        var locationOptions = catFiltered
            .Select(static r => r.LocationDisplay)
            .Where(static l => !string.IsNullOrWhiteSpace(l))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static l => l, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (resetInvalidChildren
            && !string.Equals(_selectedSensorLocation, "All Locations", StringComparison.OrdinalIgnoreCase)
            && !locationOptions.Any(l => string.Equals(l, _selectedSensorLocation, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedSensorLocation = "All Locations";
            OnPropertyChanged(nameof(SelectedSensorLocation));
        }

        SyncFilterOptions(SensorLocationFilters, "All Locations", locationOptions, resetInvalidChildren ? null : _selectedSensorLocation);

        bool hasLocFilter = !string.Equals(_selectedSensorLocation, "All Locations", StringComparison.OrdinalIgnoreCase);
        IEnumerable<ScadaSensorRowItem> locFiltered = hasLocFilter
            ? catFiltered.Where(r => string.Equals(r.LocationDisplay, _selectedSensorLocation, StringComparison.OrdinalIgnoreCase))
            : catFiltered;

        var componentOptions = locFiltered
            .Select(static r => r.ComponentDisplay)
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (resetInvalidChildren
            && !string.Equals(_selectedSensorComponent, "All Components", StringComparison.OrdinalIgnoreCase)
            && !componentOptions.Any(c => string.Equals(c, _selectedSensorComponent, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedSensorComponent = "All Components";
            OnPropertyChanged(nameof(SelectedSensorComponent));
        }

        SyncFilterOptions(SensorComponentFilters, "All Components", componentOptions, resetInvalidChildren ? null : _selectedSensorComponent);
    }

    private static void SyncFilterOptions(ObservableCollection<string> target, string allLabel, IEnumerable<string> values, string? preservedSelection = null)
    {
        var desired = new List<string> { allLabel };
        desired.AddRange(values);
        if (!string.IsNullOrWhiteSpace(preservedSelection)
            && !desired.Any(v => string.Equals(v, preservedSelection, StringComparison.OrdinalIgnoreCase)))
        {
            desired.Add(preservedSelection);
        }
        if (target.Count == desired.Count && target.SequenceEqual(desired, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }
        // Sync incrementally instead of Clear() so WPF ComboBox SelectedItem bindings do not reset to null mid-tick.
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Any(v => string.Equals(v, target[i], StringComparison.OrdinalIgnoreCase)))
            {
                target.RemoveAt(i);
            }
        }
        for (int i = 0; i < desired.Count; i++)
        {
            int existing = -1;
            for (int j = i; j < target.Count; j++)
            {
                if (string.Equals(target[j], desired[i], StringComparison.OrdinalIgnoreCase))
                {
                    existing = j;
                    break;
                }
            }
            if (existing < 0)
            {
                target.Insert(i, desired[i]);
            }
            else if (existing != i)
            {
                target.Move(existing, i);
            }
        }
    }

    public void RefreshWatchlist(ScadaSnapshot snapshot)
    {
        if (!_isWatchlistTabVisible)
        {
            _watchlistRefreshDeferred = true;
            return;
        }

        _watchlistRefreshDeferred = false;
        int prevCount = Watchlist.Count;
        var entries = _session.GetWatchlistEntries();
        if (entries.Count == 0)
        {
            if (Watchlist.Count > 0)
            {
                Watchlist.Clear();
                _watchlistRowsByEntryId.Clear();
                OnPropertyChanged(nameof(WatchlistEmptyVisibility));
                OnPropertyChanged(nameof(WatchlistCountDisplay));
            }
            return;
        }

        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        _watchlistSensorLookup.Clear();
        for (int i = 0; i < allSensors.Count; i++)
        {
            _watchlistSensorLookup.TryAdd(allSensors[i].SensorId, allSensors[i]);
        }

        var turbines = snapshot.TurbineFleet.Turbines;
        _watchlistTurbineLookup.Clear();
        for (int i = 0; i < turbines.Count; i++)
        {
            _watchlistTurbineLookup.TryAdd(turbines[i].TurbineId, turbines[i]);
        }

        var alertCounts = _session.GetSensorAlertCounts();

        bool sameOrder = Watchlist.Count == entries.Count;
        if (sameOrder)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (!string.Equals(Watchlist[i].EntryId, entries[i].EntryId, StringComparison.OrdinalIgnoreCase))
                {
                    sameOrder = false;
                    break;
                }
            }
        }

        if (sameOrder)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var fields = ResolveWatchlistEntryFields(entries[i], alertCounts);
                Watchlist[i].UpdateLiveState(
                    fields.LocationDisplay,
                    fields.ItemName,
                    fields.LiveReadingDisplay,
                    fields.StatusLabel,
                    fields.StatusBrush,
                    fields.AlertCountDisplay);
            }
        }
        else
        {
            var desiredIds = new HashSet<string>(entries.Count, StringComparer.OrdinalIgnoreCase);
            var uniqueEntries = new List<WatchlistEntry>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (desiredIds.Add(e.EntryId))
                {
                    uniqueEntries.Add(e);
                }
            }

            for (int i = Watchlist.Count - 1; i >= 0; i--)
            {
                string existingId = Watchlist[i].EntryId;
                if (!desiredIds.Contains(existingId))
                {
                    Watchlist.RemoveAt(i);
                    _watchlistRowsByEntryId.Remove(existingId);
                }
            }

            for (int i = 0; i < uniqueEntries.Count; i++)
            {
                var entry = uniqueEntries[i];
                var fields = ResolveWatchlistEntryFields(entry, alertCounts);
                if (_watchlistRowsByEntryId.TryGetValue(entry.EntryId, out var existingRow))
                {
                    existingRow.UpdateLiveState(
                        fields.LocationDisplay,
                        fields.ItemName,
                        fields.LiveReadingDisplay,
                        fields.StatusLabel,
                        fields.StatusBrush,
                        fields.AlertCountDisplay);

                    int currentIdx = -1;
                    for (int j = i; j < Watchlist.Count; j++)
                    {
                        if (ReferenceEquals(Watchlist[j], existingRow))
                        {
                            currentIdx = j;
                            break;
                        }
                    }

                    if (currentIdx < 0)
                    {
                        Watchlist.Insert(i, existingRow);
                    }
                    else if (currentIdx != i)
                    {
                        Watchlist.Move(currentIdx, i);
                    }
                }
                else
                {
                    var created = new WatchlistRowItem(
                        EntryId: entry.EntryId,
                        Kind: entry.Kind,
                        TargetId: entry.TargetId,
                        HostEntityId: fields.HostEntityId,
                        TypeLabel: entry.Kind == WatchlistEntryKind.SENSOR ? "Sensor" : "Component",
                        LocationDisplay: fields.LocationDisplay,
                        ItemName: fields.ItemName,
                        LiveReadingDisplay: fields.LiveReadingDisplay,
                        StatusLabel: fields.StatusLabel,
                        StatusBrush: fields.StatusBrush,
                        AlertCountDisplay: fields.AlertCountDisplay);
                    _watchlistRowsByEntryId[entry.EntryId] = created;
                    Watchlist.Insert(i, created);
                }
            }

            while (Watchlist.Count > uniqueEntries.Count)
            {
                string removedId = Watchlist[^1].EntryId;
                Watchlist.RemoveAt(Watchlist.Count - 1);
                _watchlistRowsByEntryId.Remove(removedId);
            }
        }

        if (Watchlist.Count != prevCount)
        {
            OnPropertyChanged(nameof(WatchlistEmptyVisibility));
            OnPropertyChanged(nameof(WatchlistCountDisplay));
        }
    }

    private (string HostEntityId, string LocationDisplay, string ItemName, string LiveReadingDisplay, string StatusLabel, Brush StatusBrush, string AlertCountDisplay)
        ResolveWatchlistEntryFields(WatchlistEntry entry, IReadOnlyDictionary<string, int> alertCounts)
    {
        if (entry.Kind == WatchlistEntryKind.SENSOR)
        {
            _watchlistSensorLookup.TryGetValue(entry.TargetId, out var s);
            Brush sb = s is null ? NominalBrush : ResolveSensorStatusBrush(s.HealthLevel);
            int alertCount = alertCounts.TryGetValue(entry.TargetId, out int count) ? count : 0;
            return (
                HostEntityId: s?.HostEntityId ?? entry.HostEntityId,
                LocationDisplay: s?.LocationDisplay ?? ScadaSensorStatusBuilder.ResolveLocationDisplay(entry.HostEntityId),
                ItemName: s?.SensorName ?? entry.DisplayName,
                LiveReadingDisplay: s?.CurrentValueDisplay ?? "--",
                StatusLabel: s?.StatusLabel ?? "ONLINE",
                StatusBrush: sb,
                AlertCountDisplay: alertCount.ToString(CultureInfo.InvariantCulture));
        }

        _watchlistTurbineLookup.TryGetValue(entry.HostEntityId, out var u);
        var tel = u?.SafeTelemetry ?? TurbineComponentTelemetry.Default;
        var (reading, status, brush) = ResolveWatchedComponentSummary(entry.TargetId, u, tel);
        return (
            HostEntityId: entry.HostEntityId,
            LocationDisplay: entry.HostEntityId,
            ItemName: entry.DisplayName,
            LiveReadingDisplay: reading,
            StatusLabel: status,
            StatusBrush: brush,
            AlertCountDisplay: "--");
    }

    private static (string Reading, string Status, Brush Brush) ResolveWatchedComponentSummary(
        string componentKey,
        TurbineUnitState? unit,
        TurbineComponentTelemetry tel)
    {
        if (unit is null) return ("--", "OFFLINE", OfflineBrush);
        return componentKey switch
        {
            "drivetrain" => (
                $"Oil {tel.GearboxOilLevelPct:F1}% • {tel.GearboxOilTempC:F1}°C • {tel.GearboxVibrationMmS:F2} mm/s",
                unit.CatastrophicFailure || tel.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct ? "CRITICAL" : (tel.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct ? "LOW OIL" : "NOMINAL"),
                unit.CatastrophicFailure || tel.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct ? CriticalBrush : (tel.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct ? WarningBrush : NominalBrush)),
            "rotor" => (
                $"{tel.RotorRpm:F1} RPM • Pitch {tel.PitchAngleDeg:F1}° • {tel.AcousticNoiseDba:F1} dBA",
                tel.LeadingEdgeErosionPct >= 45.0 ? "EROSION" : "NOMINAL",
                tel.LeadingEdgeErosionPct >= 45.0 ? WarningBrush : NominalBrush),
            "generator" => (
                $"Stator {tel.StatorWindingTempC:F1}°C • Brg {tel.MainBearingTempC:F1}°C",
                tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempCriticalC ? "OVER-TEMP" : "NOMINAL",
                tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempCriticalC ? CriticalBrush : NominalBrush),
            "braking" => (
                $"Pads {tel.BrakePadWearPct:F0}% • Disc {tel.BrakeDiscTempC:F0}°C",
                tel.BrakePadWearPct >= TurbineSensorDescriptors.BrakePadWearWarningPct ? "PADS WORN" : (tel.HoldingBrakeEngaged ? "ENGAGED" : "NOMINAL"),
                tel.BrakePadWearPct >= TurbineSensorDescriptors.BrakePadWearWarningPct ? WarningBrush : NominalBrush),
            "yaw" => (
                $"Yaw {tel.YawAngleDeg:F0}° • Twist {tel.CableTwistTurns:F2}t",
                unit.NacelleFireActive || tel.SmokeDetected ? "FIRE/SMOKE" : "NOMINAL",
                unit.NacelleFireActive || tel.SmokeDetected ? CriticalBrush : NominalBrush),
            "seal" => (
                $"Humidity {tel.NacelleHumidityPct:F0}% • Moisture {(unit.NacelleMoistureAlert ? "WET" : "DRY")}",
                unit.NacelleMoistureAlert ? "MOISTURE" : "NOMINAL",
                unit.NacelleMoistureAlert ? WarningBrush : NominalBrush),
            "converter" => (
                $"Conv {tel.ConverterTempC:F1}°C • PLC {(unit.PlcHeartbeatOk ? "OK" : "LOSS")}",
                unit.GroundFaultAlarm || !unit.PlcHeartbeatOk ? "ELEC FAULT" : "NOMINAL",
                unit.GroundFaultAlarm || !unit.PlcHeartbeatOk ? CriticalBrush : NominalBrush),
            _ => (
                $"Tower Vib {tel.TowerVibrationMmS:F2} mm/s • LPS {(tel.LpsIntact ? "OK" : "CHECK")}",
                !tel.LpsIntact ? "LPS FAULT" : "NOMINAL",
                !tel.LpsIntact ? WarningBrush : NominalBrush)
        };
    }

    private static Brush InspectionOtherBrush => ScadaThemeManager.CurrentPalette.TextSecondary;

    public void RefreshInspectionsFromCurrentSnapshot()
    {
        RefreshInspections(_session.CurrentSnapshot);
    }

    public int AddCustomInspectionTracker(
        string locationId,
        bool applyToAllTurbines,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId,
        string? notes,
        int? initialLastCompletedDay)
    {
        int added = 0;
        if (applyToAllTurbines)
        {
            var turbineIds = _session.CurrentSnapshot.TurbineFleet.Turbines
                .Select(static t => t.TurbineId)
                .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var turId in turbineIds)
            {
                if (_session.AddCustomInspectionTracker(turId, description, type, intervalDays, linkedTemplateId, notes, initialLastCompletedDay) is not null)
                {
                    added++;
                }
            }
        }
        else
        {
            if (_session.AddCustomInspectionTracker(locationId, description, type, intervalDays, linkedTemplateId, notes, initialLastCompletedDay) is not null)
            {
                added = 1;
            }
        }

        if (added > 0)
        {
            RefreshInspections(_session.CurrentSnapshot);
            LastCommandStatus = added == 1
                ? $"Added custom inspection tracker for {locationId}: {description}."
                : $"Added {added} custom inspection trackers across commissioned turbines: {description}.";
        }
        return added;
    }

    public bool UpdateCustomInspectionTracker(
        string trackerId,
        string locationId,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId,
        string? notes)
    {
        bool ok = _session.UpdateCustomInspectionTracker(trackerId, locationId, description, type, intervalDays, linkedTemplateId, notes);
        if (ok)
        {
            RefreshInspections(_session.CurrentSnapshot);
            LastCommandStatus = $"Updated custom inspection tracker {trackerId} ({locationId}).";
        }
        return ok;
    }

    public bool MarkCustomInspectionCompletedToday(string trackerId)
    {
        int today = Math.Max(1, _session.CurrentSnapshot.WeatherSite.DayNumber);
        bool ok = _session.MarkCustomInspectionCompleted(trackerId, today);
        if (ok)
        {
            RefreshInspections(_session.CurrentSnapshot);
            LastCommandStatus = $"Recorded inspection tracker {trackerId} completed on Day {today}.";
        }
        return ok;
    }

    public bool DeleteCustomInspectionTracker(string trackerId)
    {
        bool ok = _session.DeleteCustomInspectionTracker(trackerId);
        if (ok)
        {
            RefreshInspections(_session.CurrentSnapshot);
            LastCommandStatus = $"Deleted custom inspection tracker {trackerId}.";
        }
        return ok;
    }

    private void RefreshInspections(ScadaSnapshot snapshot)
    {
        if (!_isInspectionsTabVisible)
        {
            _inspectionsRefreshDeferred = true;
            return;
        }

        _inspectionsRefreshDeferred = false;
        var customTrackers = _session.GetCustomInspectionTrackers();
        var dataRows = InspectionTrackerCatalog.BuildRows(
            snapshot,
            customTrackers,
            _turbineModels,
            groupFleetSweeps: _inspectionsGroupFleetSweeps);

        var nextRows = new List<InspectionTrackerRowItem>(dataRows.Count);
        foreach (var d in dataRows)
        {
            nextRows.Add(BuildInspectionRow(d));
        }

        lock (_collectionSync)
        {
            SyncCollectionInPlace(Inspections, nextRows);
        }
        RefreshInspectionsViewAndCount();
    }

    internal static InspectionTrackerRowItem BuildInspectionRow(InspectionTrackerRowData d)
    {
        Brush typeBrush = d.TrackerType switch
        {
            InspectionTrackerType.SAFETY => InfoAccentBrush,
            InspectionTrackerType.MAINTENANCE => NominalBrush,
            _ => InspectionOtherBrush
        };
        Brush dueBrush = d.Urgency switch
        {
            InspectionDueUrgency.OVERDUE => CriticalBrush,
            InspectionDueUrgency.DUE_SOON => WarningBrush,
            _ => PrimaryTextBrush
        };
        FontWeight dueWeight = d.Urgency == InspectionDueUrgency.NOMINAL
            ? FontWeights.Normal
            : FontWeights.Bold;

        string tip = $"{d.LocationDisplay} | {d.Description}\nCycle: {d.CycleWindowDisplay}";
        if (!string.IsNullOrWhiteSpace(d.ActiveWorkOrderSummary))
        {
            tip += $"\nOpen Work Order: {d.ActiveWorkOrderSummary}";
        }
        tip += d.IsCustom
            ? "\nDouble-click to edit, log completion, or dispatch crew."
            : "\nDouble-click to inspect details or dispatch crew.";

        return new InspectionTrackerRowItem(
            RowKey: d.RowKey,
            LocationDisplay: d.LocationDisplay,
            Description: d.Description,
            TypeDisplay: d.TypeDisplay,
            TypeBrush: typeBrush,
            LastTestDisplay: d.LastTestDisplay,
            DueDisplay: d.DueDisplay,
            DueBrush: dueBrush,
            DueFontWeight: dueWeight,
            UrgencySortKey: d.UrgencySortKey,
            LastTestSortKey: d.LastTestSortKey,
            RowToolTip: tip,
            Data: d);
    }

    private static bool SyncCollectionInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next) =>
        ObservableCollectionSync.SyncInPlace(target, next);

    internal static bool SyncNewestFirstInPlace<TSource, TRow>(
        ObservableCollection<TRow> target,
        IReadOnlyList<TSource> source,
        Func<TSource, string> getSourceKey,
        Func<TRow, string> getRowKey,
        Func<TSource, TRow> buildRow,
        Func<TRow, TSource, bool>? isRowUpToDate = null)
    {
        if (source.Count == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
                return true;
            }
            return false;
        }

        if (target.Count == 0)
        {
            for (int i = 0; i < source.Count; i++)
            {
                target.Add(buildRow(source[i]));
            }
            return true;
        }

        // Fast Path A: unchanged list (0 allocations, 0 collection events).
        if (target.Count == source.Count)
        {
            bool identical = true;
            for (int i = 0; i < source.Count; i++)
            {
                if (!string.Equals(getRowKey(target[i]), getSourceKey(source[i]), StringComparison.OrdinalIgnoreCase)
                    || (isRowUpToDate is not null && !isRowUpToDate(target[i], source[i])))
                {
                    identical = false;
                    break;
                }
            }
            if (identical)
            {
                return false;
            }
        }

        // Fast Path B: pure prepend of k new entries with optional bounded tail trim.
        string existingHeadKey = getRowKey(target[0]);
        int prependCount = -1;
        for (int k = 0; k < source.Count; k++)
        {
            if (string.Equals(getSourceKey(source[k]), existingHeadKey, StringComparison.OrdinalIgnoreCase))
            {
                prependCount = k;
                break;
            }
        }

        if (prependCount >= 0)
        {
            int overlap = source.Count - prependCount;
            if (overlap <= target.Count)
            {
                bool suffixMatches = true;
                for (int j = 0; j < overlap; j++)
                {
                    if (!string.Equals(getRowKey(target[j]), getSourceKey(source[prependCount + j]), StringComparison.OrdinalIgnoreCase)
                        || (isRowUpToDate is not null && !isRowUpToDate(target[j], source[prependCount + j])))
                    {
                        suffixMatches = false;
                        break;
                    }
                }

                if (suffixMatches)
                {
                    while (target.Count > overlap)
                    {
                        target.RemoveAt(target.Count - 1);
                    }
                    for (int i = prependCount - 1; i >= 0; i--)
                    {
                        target.Insert(0, buildRow(source[i]));
                    }
                    return true;
                }
            }
        }

        // General keyed reconciliation (middle removal / single ack / reorder, zero Reset events).
        var desiredKeys = new HashSet<string>(source.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < source.Count; i++)
        {
            desiredKeys.Add(getSourceKey(source[i]));
        }

        bool changed = false;
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredKeys.Contains(getRowKey(target[i])))
            {
                target.RemoveAt(i);
                changed = true;
            }
        }

        for (int i = 0; i < source.Count; i++)
        {
            string srcKey = getSourceKey(source[i]);
            int existingIdx = -1;
            for (int j = i; j < target.Count; j++)
            {
                if (string.Equals(getRowKey(target[j]), srcKey, StringComparison.OrdinalIgnoreCase))
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                if (existingIdx != i)
                {
                    target.Move(existingIdx, i);
                    changed = true;
                }
                if (isRowUpToDate is not null && !isRowUpToDate(target[i], source[i]))
                {
                    target[i] = buildRow(source[i]);
                    changed = true;
                }
            }
            else
            {
                target.Insert(i, buildRow(source[i]));
                changed = true;
            }
        }

        while (target.Count > source.Count)
        {
            target.RemoveAt(target.Count - 1);
            changed = true;
        }

        return changed;
    }
}
