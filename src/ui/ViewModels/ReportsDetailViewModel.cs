using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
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

/// <summary>
/// Standalone ViewModel for ReportsDetailWindow (5 full-column tabs).
/// Holds strictly independent filter state from the left-rail Sensors Summary tab default view.
/// OperationalLog displays ALL canonical entries including crew/contractor/911 messages.
/// </summary>
public sealed class ReportsDetailViewModel : ObservableBase, IDisposable
{
    private readonly ISimulationSessionHost _session;
    private readonly Dispatcher? _ownerDispatcher;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset> _turbineModels;
    private readonly object _collectionSync = new();
    private bool _disposed;
    private int _commandSeq;
    private ScadaSnapshot? _lastSnapshot;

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

    private string _operationalLogFilterText = string.Empty;
    private bool _isLogNoteComposerOpen;
    private string _logNoteDraftText = string.Empty;

    public ObservableCollection<TurbineRowItem> Turbines { get; } = new();
    public ObservableCollection<ScadaSensorRowItem> ScadaSensors { get; } = new();
    public ObservableCollection<WorkOrderRowItem> WorkOrders { get; } = new();
    public ObservableCollection<InspectionTrackerRowItem> Inspections { get; } = new();
    public ObservableCollection<OperationalLogRowItem> OperationalLog { get; } = new();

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
    public ICollectionView OperationalLogView { get; }

    public RelayCommand ToggleWatchSensorCommand { get; }
    public RelayCommand ResetSensorsFiltersCommand { get; }
    public RelayCommand ToggleLogNoteComposerCommand { get; }
    public RelayCommand CancelLogNoteCommand { get; }
    public RelayCommand PostLogNoteCommand { get; }

    public ReportsDetailViewModel(ISimulationSessionHost session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _ownerDispatcher = null;
        _turbineModels = MapCatalogAdapter.LoadTurbineModelsSafe(session.MapId);

        UiDispatcher.EnableSynchronization(
            _collectionSync,
            Turbines,
            ScadaSensors,
            WorkOrders,
            Inspections,
            OperationalLog,
            SensorCategoryFilters,
            SensorLocationFilters,
            SensorComponentFilters);

        ScadaSensorsView = UiDispatcher.CreateSynchronizedView(ScadaSensors, _collectionSync, MatchesSensorFilter);
        WorkOrdersView = UiDispatcher.CreateSynchronizedView(WorkOrders, _collectionSync, MatchesWorkOrderFilter);
        InspectionsView = UiDispatcher.CreateSynchronizedView(Inspections, _collectionSync, MatchesInspectionFilter);
        OperationalLogView = UiDispatcher.CreateSynchronizedView(OperationalLog, _collectionSync, MatchesLogFilter);
        _ownerDispatcher = UiDispatcher.CaptureOwner(ScadaSensorsView, WorkOrdersView, InspectionsView, OperationalLogView);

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

    public string OperationalLogFilterText
    {
        get => _operationalLogFilterText;
        set { if (SetProperty(ref _operationalLogFilterText, value)) UiDispatcher.Marshal(_ownerDispatcher, () => { lock (_collectionSync) OperationalLogView.Refresh(); }, () => _disposed); }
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
            RefreshOperationalLog(snapshot);
        }
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) =>
        UiDispatcher.Marshal(_ownerDispatcher, () => ApplySnapshot(snapshot), () => _disposed);

    private void OnAuxiliaryChanged() =>
        UiDispatcher.Marshal(_ownerDispatcher, () => { if (_lastSnapshot is not null) { lock (_collectionSync) RefreshSensors(_lastSnapshot); } }, () => _disposed);

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(_ownerDispatcher, () => { if (_lastSnapshot is not null) ApplySnapshot(_lastSnapshot); }, () => _disposed);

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
        var p = ScadaThemeManager.CurrentPalette;

        Turbines.Clear();
        foreach (var t in snapshot.TurbineFleet.Turbines)
        {
            snapshot.WeatherSite.TurbineWindSamples.TryGetValue(t.TurbineId, out var sample);
            double wakePct = sample is null ? 0.0 : Math.Clamp(sample.WakeDeficitRatio * 100.0, 0.0, 100.0);
            string arch = t.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "Direct-Drive" : "Geared DFIG";
            bool isLoto = t.LotoLocked || t.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;
            bool isFault = t.OperationalState == TurbineOperationalState.FAULT_TRIP || t.CatastrophicFailure || t.NacelleFireActive || t.EmergencyStopLockout || !t.PlcHeartbeatOk;
            Brush stateBrush = isLoto
                ? p.LotoBadgeTxt
                : (isFault
                    ? p.Priority1Txt
                    : (t.OperationalState is TurbineOperationalState.DERATED or TurbineOperationalState.CURTAILMENT ? p.Priority2Txt : p.TextPrimary));
            string stateLabel = isLoto ? "LOTO" : t.OperationalState.ToString();
            string clues = string.Join(" · ",
                new[]
                {
                    t.NacelleFireActive ? "FIRE" : null,
                    t.EmergencyStopLockout ? "E-STOP" : null,
                    !t.PlcHeartbeatOk ? "PLC OFFLINE" : null,
                    t.LotoLocked ? "LOTO" : null,
                    t.NacelleMoistureAlert ? "MOISTURE" : null
                }.Where(static s => s is not null));
            if (string.IsNullOrEmpty(clues)) clues = "Nominal";

            Turbines.Add(new TurbineRowItem(
                TurbineId: t.TurbineId,
                ModelId: t.ModelId,
                ArchetypeShort: arch,
                FeederId: t.FeederId ?? "--",
                StateLabel: stateLabel,
                PowerDisplay: t.PlcHeartbeatOk ? $"{t.ActivePowerMw:F2} MW" : "---",
                WakeDisplay: $"{wakePct:F1}%",
                DerateDisplay: $"{t.DerateCapPct:F0}%",
                CluesDisplay: clues,
                StatusBrush: stateBrush,
                CluesBrush: isFault ? p.Priority1Txt : p.TextSecondary,
                RawState: t));
        }
    }

    private void RefreshSensors(ScadaSnapshot snapshot)
    {
        var p = ScadaThemeManager.CurrentPalette;
        var watched = _session.GetWatchedSensorIds();
        var userRuleIds = _session.GetUserAlarmRules()
            .Where(static r => !string.IsNullOrWhiteSpace(r.SensorId))
            .Select(static r => r.SensorId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var silencedUserIds = _session.GetUserAlarmRules()
            .Where(static r => !r.Enabled && !string.IsNullOrWhiteSpace(r.SensorId))
            .Select(static r => r.SensorId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var silencedOemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in _session.GetSilencedOemSensorAlertKeys())
        {
            if (SensorOemAlertCatalog.TryParseMonitorKey(key, out string sid, out _))
            {
                silencedOemIds.Add(sid);
            }
        }

        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        ScadaSensors.Clear();
        var cats = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var locs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var comps = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in allSensors)
        {
            cats.Add(s.Category);
            locs.Add(s.LocationDisplay);
            if (!string.IsNullOrWhiteSpace(s.ComponentDisplay)) comps.Add(s.ComponentDisplay);

            bool isWatched = watched.Contains(s.SensorId);
            bool isAlert = s.HealthLevel != ScadaSensorHealthLevel.ONLINE || s.SoftGlitchActive || s.HardwareFaultActive || s.RebootTicksRemaining > 0;
            bool hasOem = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId).Count > 0;
            bool hasUser = userRuleIds.Contains(s.SensorId);
            bool hasSilenced = silencedOemIds.Contains(s.SensorId) || silencedUserIds.Contains(s.SensorId);
            Brush statusBrush = s.HealthLevel switch
            {
                ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => p.Priority1Txt,
                ScadaSensorHealthLevel.WARNING => p.Priority2Txt,
                _ => p.TextSecondary
            };

            ScadaSensors.Add(new ScadaSensorRowItem(
                SensorId: s.SensorId,
                Category: s.Category,
                LocationDisplay: s.LocationDisplay,
                SensorName: s.SensorName,
                StatusLabel: s.StatusLabel,
                StatusBrush: statusBrush,
                IsWatched: isWatched,
                WatchedLabel: isWatched ? "YES" : "-",
                WatchedBrush: isWatched ? p.TextPrimary : p.TextMuted,
                IsAlertOrFault: isAlert,
                HostEntityId: s.HostEntityId,
                ComponentKey: s.ComponentKey,
                ComponentDisplay: s.ComponentDisplay,
                ControllerModuleId: s.ControllerModuleId,
                ControllerDisplayName: s.ControllerDisplayName,
                HasOemAlert: hasOem,
                HasUserAlert: hasUser,
                HasSilencedAlert: hasSilenced,
                LiveValueDisplay: s.CurrentValueDisplay,
                StatusPipBrush: ScadaMainViewModel.ResolveSensorPipBrush(s.HealthLevel)));
        }

        SyncOptions(SensorCategoryFilters, "All Categories", cats);
        SyncOptions(SensorLocationFilters, "All Locations", locs);
        SyncOptions(SensorComponentFilters, "All Components", comps);
        RefreshSensorsView();
    }

    private static void SyncOptions(ObservableCollection<string> target, string allLabel, SortedSet<string> values)
    {
        if (target.Count == values.Count + 1 && string.Equals(target[0], allLabel, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        target.Clear();
        target.Add(allLabel);
        foreach (string v in values) target.Add(v);
    }

    private void RefreshWorkOrders(ScadaSnapshot snapshot)
    {
        var p = ScadaThemeManager.CurrentPalette;
        var wos = snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        WorkOrders.Clear();
        foreach (var wo in wos.OrderByDescending(static w => w.CreatedAtTick))
        {
            var pres = WorkOrderStatusFormatter.Format(wo, snapshot.PlantBessGrid.PlantEmergencyActive);
            bool isTerminal = wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;
            int mobTicks = wo.RemainingStagingTicks + wo.RemainingTravelTicks;
            string eta = wo.Status == WorkOrderStatus.IN_PROGRESS
                ? (wo.RemainingWorkTicks >= 120 ? $"{wo.RemainingWorkTicks / 60.0:F1}h" : $"{wo.RemainingWorkTicks}m")
                : (mobTicks > 0 ? (mobTicks >= 120 ? $"{mobTicks / 60.0:F1}h" : $"{mobTicks}m") : "--");
            string rem = wo.RemainingWorkTicks >= 120
                ? $"{wo.RemainingWorkTicks / 60.0:F1}h"
                : (wo.RemainingWorkTicks > 0 ? $"{wo.RemainingWorkTicks}m" : "--");
            string resLabel = wo.ResourceType switch
            {
                DispatchResourceType.EMERGENCY_SERVICES => "911 EMS",
                DispatchResourceType.EXTERNAL_CONTRACTOR => "Contractor",
                _ => "Plant Crew"
            };
            string priLabel = DispatchPriorityFormatter.FormatGridLabel(wo);
            WorkOrders.Add(new WorkOrderRowItem(
                WorkOrderId: wo.WorkOrderId,
                TitleDisplay: wo.DisplayTitle ?? $"{wo.WorkType} ({wo.TargetSubsystem})",
                TargetEntityId: wo.TargetEntityId,
                ResourceDisplay: resLabel,
                ResourceBrush: p.TextSecondary,
                PriorityDisplay: priLabel,
                PriorityBrush: p.TextSecondary,
                CrewDisplay: string.IsNullOrWhiteSpace(wo.AssignedUnitCallsign) ? "Pending" : wo.AssignedUnitCallsign,
                CrewBrush: p.TextPrimary,
                StatusDisplay: pres.GridLabel,
                StatusBrush: p.TextPrimary,
                EtaDisplay: eta,
                WorkDisplay: rem,
                CostDisplay: wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES ? "$0" : $"${wo.EstimatedCostUsd:N0}",
                IsTerminal: isTerminal,
                StatusTooltip: pres.DetailTooltip));
        }
        RefreshWorkOrdersView();
    }

    private void RefreshInspections(ScadaSnapshot snapshot)
    {
        var p = ScadaThemeManager.CurrentPalette;
        var rows = InspectionTrackerCatalog.BuildRows(
            snapshot,
            _session.GetCustomInspectionTrackers(),
            _turbineModels,
            groupFleetSweeps: _inspectionsGroupFleetSweeps);
        Inspections.Clear();
        foreach (var d in rows)
        {
            Brush dueBrush = d.Urgency switch
            {
                InspectionDueUrgency.OVERDUE => p.Priority1Txt,
                InspectionDueUrgency.DUE_SOON => p.Priority2Txt,
                _ => p.TextSecondary
            };
            Inspections.Add(new InspectionTrackerRowItem(
                RowKey: d.RowKey,
                LocationDisplay: d.LocationDisplay,
                Description: d.Description,
                TypeDisplay: d.TypeDisplay,
                TypeBrush: p.TextSecondary,
                LastTestDisplay: d.LastTestDisplay,
                DueDisplay: d.DueDisplay,
                DueBrush: dueBrush,
                DueFontWeight: d.Urgency == InspectionDueUrgency.NOMINAL ? FontWeights.Normal : FontWeights.Bold,
                UrgencySortKey: d.UrgencySortKey,
                LastTestSortKey: d.LastTestSortKey,
                RowToolTip: $"{d.LocationDisplay}: {d.Description} ({d.DueDisplay})",
                Data: d));
        }
        RefreshInspectionsView();
    }

    private void RefreshOperationalLog(ScadaSnapshot snapshot)
    {
        var p = ScadaThemeManager.CurrentPalette;
        var entries = snapshot.OperationalLog ?? Array.Empty<OperationalLogEntry>();
        OperationalLog.Clear();
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            int mins = Math.Clamp(e.MinuteOfDay, 0, 1439);
            string shortClock = $"{mins / 60:D2}:{mins % 60:D2}";
            var (label, stripe) = e.Category switch
            {
                OperationalLogCategory.EMERGENCY => ("EMERGENCY", p.Priority1Bg),
                OperationalLogCategory.PLANT_POSTURE => ("POSTURE", p.Priority2Bg),
                OperationalLogCategory.WORK_ORDER => ("WORK ORDER", p.AccentSteel),
                OperationalLogCategory.OPERATOR_NOTE => ("OP NOTE", p.NominalBar),
                OperationalLogCategory.SYSTEM_MILESTONE => ("MILESTONE", p.TextMuted),
                _ => ("COMMAND", p.AccentSteel)
            };
            OperationalLog.Add(new OperationalLogRowItem(
                EntryId: e.EntryId,
                CategoryLabel: label,
                CategoryBrush: p.TextPrimary,
                BadgeBackgroundBrush: p.BgToolbar,
                CardBorderBrush: stripe,
                HeaderLineDisplay: $"Day {e.DayNumber} {shortClock}  •  {e.Actor}  •  {e.TargetEntityId}",
                Summary: e.Summary,
                ShowInLeftRailLog: true,
                ShortClockDisplay: shortClock,
                TargetEntityId: e.TargetEntityId));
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

    private bool MatchesLogFilter(object item)
    {
        if (item is not OperationalLogRowItem e || string.IsNullOrWhiteSpace(_operationalLogFilterText)) return true;
        string q = _operationalLogFilterText.Trim();
        return e.CategoryLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
            || e.HeaderLineDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || e.Summary.Contains(q, StringComparison.OrdinalIgnoreCase);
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
        _session.SnapshotUpdated -= OnSnapshotUpdated;
        _session.WatchedSensorsChanged -= OnAuxiliaryChanged;
        _session.UserAlarmRulesChanged -= OnAuxiliaryChanged;
        _session.SilencedSensorAlertsChanged -= OnAuxiliaryChanged;
        ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        UiDispatcher.DisableSynchronization(
            Turbines,
            ScadaSensors,
            WorkOrders,
            Inspections,
            OperationalLog,
            SensorCategoryFilters,
            SensorLocationFilters,
            SensorComponentFilters);
    }
}
