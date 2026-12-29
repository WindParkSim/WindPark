using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class OtControllerRowItem : ObservableBase
{
    public required string ControllerModuleId { get; init; }
    public required string DisplayName { get; init; }
    public required string KindDisplay { get; init; }
    public required ControllerModuleKind Kind { get; init; }
    public required string DomainDisplay { get; init; }
    public required string HostEntityId { get; init; }
    public required string ComponentKey { get; init; }
    public required SupervisionHealthState HealthState { get; init; }
    public required string StatusDisplay { get; init; }
    public required Brush StatusBrush { get; init; }
    public required Brush RowBorderBrush { get; init; }
    public required int TotalChildSensors { get; init; }
    public required int FaultChildSensors { get; init; }
    public bool HasActiveOverride { get; init; }
    public string ChildSensorsDisplay => FaultChildSensors > 0
        ? $"{TotalChildSensors - FaultChildSensors}/{TotalChildSensors} OK ({FaultChildSensors} ALM)"
        : $"{TotalChildSensors}/{TotalChildSensors} OK";
    public Brush ChildSensorsBrush => FaultChildSensors > 0
        ? ScadaThemeManager.CurrentPalette.AccentWarn
        : ScadaThemeManager.CurrentPalette.TextSecondary;
    public bool IsAbnormal => HealthState != SupervisionHealthState.ONLINE || FaultChildSensors > 0 || HasActiveOverride;
    public bool IsFaultOrOffline => HealthState is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;
}

/// <summary>
/// Read-only projection ViewModel for the BL-153 Tier-3 OT Controllers Console.
/// Joins ControllerModuleCatalog definitions with live ScadaSnapshot.SystemHealth supervision
/// records and child Tier-4 sensor counts from ScadaSensorStatusBuilder.
/// </summary>
public sealed class OtControllersViewModel : ObservableBase, IDisposable
{
    private readonly ISimulationSessionHost _session;
    private readonly object _collectionSync = new();
    private System.Windows.Threading.Dispatcher? _ownerDispatcher;
    private volatile bool _disposed;
    private string _selectedDomain = "All Domains";
    private string _selectedDeviceType = "All Types";
    private bool _abnormalOnly;
    private string _searchText = string.Empty;
    private OtControllerRowItem? _selectedRow;
    private int _totalCount;
    private int _onlineCount;
    private int _faultOfflineCount;
    private int _childAlertSensorCount;
    private string _matchCountDisplay = "0 / 0";
    private string _statusMessage = "Select any controller row to filter its child sensors, open its host asset, or dispatch a field crew.";

    public OtControllersViewModel(ISimulationSessionHost session, string? initialSearchFilter = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));

        ControllersView = UiDispatcher.CreateSynchronizedView(Controllers, _collectionSync, FilterRow);
        _ownerDispatcher = UiDispatcher.CaptureOwner(ControllersView);

        ClearSearchCommand = new RelayCommand(_ => SearchText = string.Empty);

        if (!string.IsNullOrWhiteSpace(initialSearchFilter))
        {
            _searchText = initialSearchFilter.Trim();
        }

        RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    public ObservableCollection<OtControllerRowItem> Controllers { get; } = new();

    public ICollectionView ControllersView { get; }

    public IReadOnlyList<string> DomainFilters { get; } =
    [
        "All Domains",
        "Turbines",
        "Switchyard & Feeders",
        "BESS",
        "Weather & Civil",
        "Site Security"
    ];

    public IReadOnlyList<string> DeviceTypeFilters { get; } =
    [
        "All Types",
        "PLC",
        "RTU",
        "IED",
        "I/O Module",
        "PIDS / PACS",
        "OT Gateway"
    ];

    public RelayCommand ClearSearchCommand { get; }

    public string SelectedDomain
    {
        get => _selectedDomain;
        set
        {
            if (SetProperty(ref _selectedDomain, value))
            {
                RefreshFilterAndCount();
            }
        }
    }

    public string SelectedDeviceType
    {
        get => _selectedDeviceType;
        set
        {
            if (SetProperty(ref _selectedDeviceType, value))
            {
                RefreshFilterAndCount();
            }
        }
    }

    public bool AbnormalOnly
    {
        get => _abnormalOnly;
        set
        {
            if (SetProperty(ref _abnormalOnly, value))
            {
                RefreshFilterAndCount();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RefreshFilterAndCount();
            }
        }
    }

    public OtControllerRowItem? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(HasSelectedRow));
                OnPropertyChanged(nameof(CanOpenHostAsset));
            }
        }
    }

    public bool HasSelectedRow => _selectedRow is not null;

    public bool CanOpenHostAsset => _selectedRow is { HostEntityId.Length: > 0 } r &&
        (r.HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
         || string.Equals(r.HostEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase)
         || string.Equals(r.HostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
         || string.Equals(r.HostEntityId, "ATS-001", StringComparison.OrdinalIgnoreCase)
         || string.Equals(r.HostEntityId, "UPS-001", StringComparison.OrdinalIgnoreCase)
         || string.Equals(r.HostEntityId, "GEN-001", StringComparison.OrdinalIgnoreCase)
         || r.HostEntityId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase));

    public int TotalCount { get => _totalCount; private set => SetProperty(ref _totalCount, value); }
    public int OnlineCount { get => _onlineCount; private set => SetProperty(ref _onlineCount, value); }
    public int FaultOfflineCount { get => _faultOfflineCount; private set => SetProperty(ref _faultOfflineCount, value); }
    public int ChildAlertSensorCount { get => _childAlertSensorCount; private set => SetProperty(ref _childAlertSensorCount, value); }
    public string MatchCountDisplay { get => _matchCountDisplay; private set => SetProperty(ref _matchCountDisplay, value); }
    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }

    public void FocusController(string controllerModuleId)
    {
        if (string.IsNullOrWhiteSpace(controllerModuleId)) return;
        SelectedDomain = "All Domains";
        SelectedDeviceType = "All Types";
        AbnormalOnly = false;
        SearchText = controllerModuleId.Trim();
        var match = Controllers.FirstOrDefault(c =>
            string.Equals(c.ControllerModuleId, controllerModuleId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            SelectedRow = match;
            StatusMessage = $"Focused controller {match.ControllerModuleId} ({match.StatusDisplay}).";
        }
    }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_disposed) return;
        lock (_collectionSync)
        {
            RefreshFromSnapshotCore(snapshot);
        }
    }

    private void RefreshFromSnapshotCore(ScadaSnapshot snapshot)
    {
        string? prevSelectedId = _selectedRow?.ControllerModuleId;

        var sensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        var sensorsByCtrl = sensors
            .Where(static s => !string.IsNullOrWhiteSpace(s.ControllerModuleId))
            .GroupBy(static s => s.ControllerModuleId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                static g => g.Key,
                static g => (Total: g.Count(), Faults: g.Count(static x => x.HealthLevel != ScadaSensorHealthLevel.ONLINE), Sample: g.First()),
                StringComparer.OrdinalIgnoreCase);

        var healthByModule = new Dictionary<string, SupervisionHealthState>(StringComparer.OrdinalIgnoreCase);
        if (snapshot.SystemHealth is { Count: > 0 })
        {
            foreach (var rec in snapshot.SystemHealth)
            {
                if (!string.IsNullOrWhiteSpace(rec.ModuleId))
                {
                    healthByModule[rec.ModuleId] = rec.HealthState;
                }
            }
        }

        // Gather canonical controller definitions active for this plant/map.
        var defsById = new Dictionary<string, ControllerModuleDefinition>(StringComparer.OrdinalIgnoreCase);
        void TryAdd(ControllerModuleDefinition def)
        {
            bool active = sensorsByCtrl.ContainsKey(def.ControllerModuleId)
                || healthByModule.ContainsKey(def.SupervisionModuleId)
                || healthByModule.ContainsKey(def.ControllerModuleId);
            if (active)
            {
                defsById.TryAdd(def.ControllerModuleId, def);
            }
        }

        foreach (var turbine in snapshot.TurbineFleet.Turbines)
        {
            foreach (var mod in ControllerModuleCatalog.CreateTurbineModules(turbine.TurbineId, turbine.Archetype))
            {
                defsById.TryAdd(mod.ControllerModuleId, mod);
            }
        }

        foreach (var mod in ControllerModuleCatalog.PlantModules)
        {
            TryAdd(mod);
        }

        foreach (var mod in ControllerModuleCatalog.WeatherModules)
        {
            TryAdd(mod);
        }

        // Include any dynamic BESS rack or sensor-referenced controller not yet in defsById.
        foreach (var (ctrlId, info) in sensorsByCtrl)
        {
            if (defsById.ContainsKey(ctrlId)) continue;
            var inferredKind = InferKindFromId(ctrlId);
            defsById[ctrlId] = new ControllerModuleDefinition(
                ctrlId,
                ctrlId,
                info.Sample.HostEntityId,
                info.Sample.ComponentKey,
                string.IsNullOrWhiteSpace(info.Sample.ControllerDisplayName) ? ctrlId : info.Sample.ControllerDisplayName,
                inferredKind,
                info.Sample.OwnerEngine);
        }

        var controllerStatesById = new Dictionary<string, OtControllerRuntimeState>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in snapshot.WeatherSite.SafeControllerStates)
        {
            controllerStatesById[st.ControllerModuleId] = st;
        }
        foreach (var st in snapshot.PlantBessGrid.SafeControllerStates)
        {
            controllerStatesById[st.ControllerModuleId] = st;
        }
        foreach (var t in snapshot.TurbineFleet.Turbines)
        {
            foreach (var st in t.SafeControllerStates)
            {
                controllerStatesById[st.ControllerModuleId] = st;
            }
        }

        var pal = ScadaThemeManager.CurrentPalette;
        var rows = new List<OtControllerRowItem>(defsById.Count);
        int online = 0, faultOffline = 0, childAlerts = 0;

        foreach (var def in defsById.Values.OrderBy(static d => d.HostEntityId, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(static d => d.ControllerModuleId, StringComparer.OrdinalIgnoreCase))
        {
            var state = SupervisionHealthState.ONLINE;
            if (healthByModule.TryGetValue(def.SupervisionModuleId, out var supState))
            {
                state = supState;
            }
            else if (healthByModule.TryGetValue(def.ControllerModuleId, out var directState))
            {
                state = directState;
            }

            controllerStatesById.TryGetValue(def.ControllerModuleId, out var ctrlRuntime);
            bool hasActiveOverride = ctrlRuntime?.HasActiveOverride == true;

            sensorsByCtrl.TryGetValue(def.ControllerModuleId, out var sensorStats);
            childAlerts += sensorStats.Faults;

            if (state == SupervisionHealthState.ONLINE) online++;
            if (state is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT) faultOffline++;

            var (statusLabel, statusBrush, borderBrush) = state switch
            {
                SupervisionHealthState.ONLINE when hasActiveOverride => ("OVERRIDE", pal.AccentWarn, pal.AccentWarn),
                SupervisionHealthState.ONLINE => ("ONLINE", pal.AccentNominal, pal.BorderMinor),
                SupervisionHealthState.DEGRADED => ("DEGRADED", pal.AccentWarn, pal.AccentWarn),
                SupervisionHealthState.ISOLATED_RESTARTING => ("RESTARTING", pal.AccentInfo, pal.AccentInfo),
                SupervisionHealthState.WATCHDOG_FAULT => ("WATCHDOG FLT", pal.AccentCrit, pal.AccentCrit),
                SupervisionHealthState.COMMS_LOSS => ("COMMS LOSS", pal.AccentCrit, pal.AccentCrit),
                _ => (state.ToString(), pal.TextMuted, pal.BorderMinor)
            };

            rows.Add(new OtControllerRowItem
            {
                ControllerModuleId = def.ControllerModuleId,
                DisplayName = def.DisplayName,
                Kind = def.Kind,
                KindDisplay = FormatKind(def.Kind),
                DomainDisplay = ClassifyDomain(def),
                HostEntityId = def.HostEntityId,
                ComponentKey = def.ComponentKey,
                HealthState = state,
                StatusDisplay = statusLabel,
                StatusBrush = statusBrush,
                RowBorderBrush = borderBrush,
                TotalChildSensors = sensorStats.Total,
                FaultChildSensors = sensorStats.Faults,
                HasActiveOverride = hasActiveOverride
            });
        }

        Controllers.Clear();
        foreach (var row in rows)
        {
            Controllers.Add(row);
        }

        TotalCount = rows.Count;
        OnlineCount = online;
        FaultOfflineCount = faultOffline;
        ChildAlertSensorCount = childAlerts;

        if (!string.IsNullOrWhiteSpace(prevSelectedId))
        {
            SelectedRow = Controllers.FirstOrDefault(c =>
                string.Equals(c.ControllerModuleId, prevSelectedId, StringComparison.OrdinalIgnoreCase));
        }

        RefreshFilterAndCount();
    }

    public SensorFilterNavigationRequest BuildSensorFilterRequest(OtControllerRowItem row) =>
        new(
            HostEntityId: row.HostEntityId,
            ComponentKey: row.ComponentKey,
            ControllerModuleId: row.ControllerModuleId);

    public DispatchPrepopulateRequest BuildDispatchRequest(OtControllerRowItem row) =>
        new(
            ResourceType: row.Kind == ControllerModuleKind.IED
                ? DispatchResourceType.EXTERNAL_CONTRACTOR
                : DispatchResourceType.PLANT_WORKFORCE,
            TemplateId: row.Kind == ControllerModuleKind.IED
                ? "ec-hv-ied-relay-service"
                : "pw-ot-controller-service",
            LocationId: string.IsNullOrWhiteSpace(row.HostEntityId) ? "SUB-001" : row.HostEntityId,
            TargetTier: DispatchTargetTier.CONTROLLER_SUBSYSTEM,
            TargetControllerModuleId: row.ControllerModuleId);

    private bool FilterRow(object item)
    {
        if (item is not OtControllerRowItem row) return true;

        if (!string.Equals(_selectedDomain, "All Domains", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(row.DomainDisplay, _selectedDomain, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(_selectedDeviceType, "All Types", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(row.KindDisplay, _selectedDeviceType, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_abnormalOnly && !row.IsAbnormal)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_searchText)) return true;
        string q = _searchText.Trim();
        return row.ControllerModuleId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.HostEntityId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.KindDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.DomainDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.StatusDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshFilterAndCount()
    {
        if (_disposed) return;
        if (UiDispatcher.IsOnOwnerThread(_ownerDispatcher))
        {
            RefreshFilterAndCountCore();
            return;
        }
        UiDispatcher.Marshal(_ownerDispatcher, RefreshFilterAndCountCore, () => _disposed);
    }

    private void RefreshFilterAndCountCore()
    {
        lock (_collectionSync)
        {
            ControllersView.Refresh();
            int visible = ControllersView.Cast<object>().Count();
            MatchCountDisplay = $"{visible} / {TotalCount}";
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UiDispatcher.DisableSynchronization(Controllers);
    }

    private static string FormatKind(ControllerModuleKind kind) => kind switch
    {
        ControllerModuleKind.PLC => "PLC",
        ControllerModuleKind.RTU => "RTU",
        ControllerModuleKind.IED => "IED",
        ControllerModuleKind.IO_MODULE => "I/O Module",
        ControllerModuleKind.PIDS_PACS_PANEL => "PIDS / PACS",
        ControllerModuleKind.OT_SECURITY_GATEWAY => "OT Gateway",
        _ => kind.ToString()
    };

    private static ControllerModuleKind InferKindFromId(string ctrlId)
    {
        string upper = ctrlId.ToUpperInvariant();
        if (upper.Contains("PIDS", StringComparison.Ordinal) || upper.Contains("PACS", StringComparison.Ordinal))
            return ControllerModuleKind.PIDS_PACS_PANEL;
        if (upper.Contains("PLC", StringComparison.Ordinal)) return ControllerModuleKind.PLC;
        if (upper.Contains("IED", StringComparison.Ordinal)) return ControllerModuleKind.IED;
        if (upper.Contains("RTU", StringComparison.Ordinal)) return ControllerModuleKind.RTU;
        if (upper.Contains("GW", StringComparison.Ordinal) || upper.Contains("IDS", StringComparison.Ordinal))
            return ControllerModuleKind.OT_SECURITY_GATEWAY;
        return ControllerModuleKind.IO_MODULE;
    }

    private static string ClassifyDomain(ControllerModuleDefinition def)
    {
        if (def.Kind == ControllerModuleKind.PIDS_PACS_PANEL || def.Kind == ControllerModuleKind.OT_SECURITY_GATEWAY)
            return "Site Security";
        if (def.HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
            return "Turbines";
        if (def.HostEntityId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase))
            return "BESS";
        if (def.OwnerEngine == EngineId.WEATHER_SITE
            || def.HostEntityId.StartsWith("MET-", StringComparison.OrdinalIgnoreCase)
            || def.HostEntityId.StartsWith("LIDAR", StringComparison.OrdinalIgnoreCase)
            || def.HostEntityId.Contains("CULVERT", StringComparison.OrdinalIgnoreCase))
            return "Weather & Civil";
        return "Switchyard & Feeders";
    }
}
