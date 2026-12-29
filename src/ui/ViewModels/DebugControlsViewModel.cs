using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;

namespace WindPark.UI.ViewModels;

public enum DebugCatalogKind
{
    SCENARIO,
    WRENCH
}

public sealed record DebugCatalogItem(
    DebugCatalogKind Kind,
    string Id,
    string DisplayName,
    string Category,
    string CategoryDisplay,
    string ScopeDisplay,
    string TargetHint,
    string AlarmCodeDisplay,
    string StressDisplay,
    string ReadinessDisplay,
    string Description,
    bool SupportsTurbineTarget,
    string? AssetRequirementNote);

public sealed record DebugTargetOption(
    string TargetId,
    string DisplayLabel);

public sealed record DebugSensorOption(
    string SensorId,
    string DisplayLabel,
    EngineId OwnerEngine,
    string HostEntityId);

public sealed record DebugControllerOption(
    string ControllerModuleId,
    string DisplayLabel,
    EngineId OwnerEngine,
    string HostEntityId,
    ControllerModuleKind Kind);

/// <summary>
/// ViewModel for the -debug-ui-only 6-tab Debug Controls &amp; Simulation Diagnostics Toolbox.
/// Supports triggering any Scenario (Event) or Wrench eligible on the loaded map,
/// deterministic fast-forward, direct condition injection, and hidden Chaos inspection.
/// Never instantiated in production runs without -debug-ui.
/// </summary>
public sealed class DebugControlsViewModel : ObservableBase, IDisposable
{
    public const string AllCategoriesLabel = "All Categories";

    private readonly ISimulationSessionHost _session;
    private readonly ScadaMainViewModel _main;
    private readonly object _refreshSync = new();
    private readonly System.Windows.Threading.Dispatcher? _ownerDispatcher =
        System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);
    private readonly List<DebugCatalogItem> _allScenarioItems = new();
    private readonly List<DebugCatalogItem> _allWrenchItems = new();
    private readonly Random _randomPickRng = new(42);
    private int _cmdSeq;
    private bool _isBusy;
    private bool _isWrenchMode;
    private bool _immediateArrival = true;
    private string _catalogSearchText = string.Empty;
    private string _selectedCatalogCategory = AllCategoriesLabel;
    private string _activeMapSummary = "No map loaded (Standby mode).";
    private string _statusMessage = "Debug toolbox active (-debug-ui). Select a scenario, wrench, or condition to inject.";
    private string _directorSummary = "Loading internal Chaos & hidden telemetry...";
    private DebugCatalogItem? _selectedCatalogItem;
    private DebugTargetOption? _selectedTargetOption;
    private string? _selectedTurbineForCondition;
    private DebugSensorOption? _selectedSensor;
    private DebugControllerOption? _selectedController;
    private string _lastTurbineSignature = string.Empty;
    private bool _disposed;

    public DebugControlsViewModel(ISimulationSessionHost session, ScadaMainViewModel main)
    {
        _session = session;
        _main = main;

        CatalogCategories = Array.Empty<string>();
        FilteredCatalogItems = new ObservableCollection<DebugCatalogItem>();
        TargetOptions = new ObservableCollection<DebugTargetOption>();
        ConditionTurbineIds = new ObservableCollection<string>();
        SensorOptions = new ObservableCollection<DebugSensorOption>();
        ControllerOptions = new ObservableCollection<DebugControllerOption>();
        ActiveRootCauses = new ObservableCollection<DebugHiddenRootCauseRow>();
        HiddenProperties = new ObservableCollection<DebugHiddenPropertyRow>();
        HiddenSensors = new ObservableCollection<DebugHiddenSensorRow>();
        EventTrackers = new ObservableCollection<DebugEventTrackerRow>();
        WrenchHistory = new ObservableCollection<DebugWrenchHistoryRow>();

        SelectCatalogModeCommand = new RelayCommand(SetCatalogMode);
        ClearCatalogSearchCommand = new RelayCommand(_ => CatalogSearchText = string.Empty, _ => !string.IsNullOrEmpty(CatalogSearchText));
        TriggerSelectedCatalogItemCommand = new RelayCommand(_ => TriggerSelectedCatalogItem(), _ => !IsBusy && SelectedCatalogItem is not null);
        TriggerRandomCatalogItemCommand = new RelayCommand(_ => TriggerRandomCatalogItem(), _ => !IsBusy && FilteredCatalogItems.Count > 0);
        JumpTimeCommand = new RelayCommand(async p => await JumpTimeAsync(p), _ => !IsBusy);
        SetWeatherConditionCommand = new RelayCommand(DispatchWeatherCondition, _ => !IsBusy);
        SetWindStyleCommand = new RelayCommand(DispatchWindStyle, _ => !IsBusy);
        InjectTurbineConditionCommand = new RelayCommand(DispatchTurbineCondition, _ => !IsBusy && !string.IsNullOrWhiteSpace(SelectedTurbineForCondition));
        ClearTurbineFaultsCommand = new RelayCommand(DispatchClearTurbineFaults, _ => !IsBusy);
        InjectSensorActionCommand = new RelayCommand(InjectSensorAction, _ => !IsBusy && SelectedSensor is not null);
        InjectControllerActionCommand = new RelayCommand(InjectControllerAction, _ => !IsBusy && SelectedController is not null);
        WorkforceOverrideCommand = new RelayCommand(DispatchWorkforceOverride, _ => !IsBusy);
        SecurityOverrideCommand = new RelayCommand(DispatchSecurityOverride, _ => !IsBusy);
        GridEconomyOverrideCommand = new RelayCommand(DispatchGridEconomyOverride, _ => !IsBusy);
        RefreshInspectorCommand = new RelayCommand(_ => RefreshHiddenInspector());
        ExportDumpCommand = new RelayCommand(_ => ExportDiagnosticDump(), _ => !IsBusy);

        LoadEligibleCatalog(_session.CurrentSnapshot);
        RebuildTargetAndTurbineOptions(_session.CurrentSnapshot, preferMainSelection: true);
        RebuildCatalogCategories();
        RebuildFilteredCatalogItems();
        RebuildSensorOptions(_session.CurrentSnapshot);
        RebuildControllerOptions(_session.CurrentSnapshot);
        RefreshHiddenInspector();

        _session.SnapshotUpdated += OnSnapshotUpdated;
    }

    public ScadaMainViewModel Main => _main;

    private IReadOnlyList<string> _catalogCategories = Array.Empty<string>();
    public IReadOnlyList<string> CatalogCategories
    {
        get => _catalogCategories;
        private set => SetProperty(ref _catalogCategories, value);
    }
    public ObservableCollection<DebugCatalogItem> FilteredCatalogItems { get; }
    public ObservableCollection<DebugTargetOption> TargetOptions { get; }
    public ObservableCollection<string> ConditionTurbineIds { get; }
    public ObservableCollection<DebugSensorOption> SensorOptions { get; }
    public ObservableCollection<DebugControllerOption> ControllerOptions { get; }
    public ObservableCollection<DebugHiddenRootCauseRow> ActiveRootCauses { get; }
    public ObservableCollection<DebugHiddenPropertyRow> HiddenProperties { get; }
    public ObservableCollection<DebugHiddenSensorRow> HiddenSensors { get; }
    public ObservableCollection<DebugEventTrackerRow> EventTrackers { get; }
    public ObservableCollection<DebugWrenchHistoryRow> WrenchHistory { get; }

    public string ActiveMapSummary
    {
        get => _activeMapSummary;
        private set => SetProperty(ref _activeMapSummary, value);
    }

    public bool IsScenarioMode => !_isWrenchMode;
    public bool IsWrenchMode => _isWrenchMode;

    public string TriggerButtonLabel => _isWrenchMode ? "Trigger Selected Wrench" : "Trigger Selected Scenario";

    public string CatalogCountDisplay => _isWrenchMode
        ? $"Showing {FilteredCatalogItems.Count} of {_allWrenchItems.Count} eligible wrenches"
        : $"Showing {FilteredCatalogItems.Count} of {_allScenarioItems.Count} eligible scenarios";

    public string CatalogSearchText
    {
        get => _catalogSearchText;
        set
        {
            if (SetProperty(ref _catalogSearchText, value ?? string.Empty))
            {
                RebuildFilteredCatalogItems();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string SelectedCatalogCategory
    {
        get => _selectedCatalogCategory;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? AllCategoriesLabel : value;
            if (SetProperty(ref _selectedCatalogCategory, normalized))
            {
                RebuildFilteredCatalogItems();
            }
        }
    }

    public DebugCatalogItem? SelectedCatalogItem
    {
        get => _selectedCatalogItem;
        set
        {
            if (SetProperty(ref _selectedCatalogItem, value))
            {
                OnPropertyChanged(nameof(SelectedItemDetailHeader));
                OnPropertyChanged(nameof(SelectedItemMetaLine));
                OnPropertyChanged(nameof(SelectedItemDescription));
                OnPropertyChanged(nameof(SelectedItemAssetNote));
                OnPropertyChanged(nameof(HasSelectedItemAssetNote));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public DebugTargetOption? SelectedTargetOption
    {
        get => _selectedTargetOption;
        set => SetProperty(ref _selectedTargetOption, value);
    }

    public string? SelectedTurbineForCondition
    {
        get => _selectedTurbineForCondition;
        set
        {
            if (SetProperty(ref _selectedTurbineForCondition, value))
            {
                OnPropertyChanged(nameof(TurbineConditionHeader));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string TurbineConditionHeader => string.IsNullOrWhiteSpace(_selectedTurbineForCondition)
        ? "TURBINE CONDITION INJECTION & RESET (NO TURBINE ON MAP)"
        : $"TURBINE CONDITION INJECTION & RESET (TARGET: {_selectedTurbineForCondition})";

    public bool ImmediateArrival
    {
        get => _immediateArrival;
        set => SetProperty(ref _immediateArrival, value);
    }

    public string SelectedItemDetailHeader => _selectedCatalogItem is null
        ? "NO ITEM SELECTED"
        : $"{(_selectedCatalogItem.Kind == DebugCatalogKind.WRENCH ? "WRENCH" : "SCENARIO")}: {_selectedCatalogItem.DisplayName}";

    public string SelectedItemMetaLine => _selectedCatalogItem is null
        ? "Select any eligible scenario or wrench from the table above."
        : $"ID: {_selectedCatalogItem.Id}  |  Category: {_selectedCatalogItem.CategoryDisplay}  |  Target: {_selectedCatalogItem.TargetHint}  |  Alarm: {_selectedCatalogItem.AlarmCodeDisplay}  |  Stress: {_selectedCatalogItem.StressDisplay}  |  {_selectedCatalogItem.ReadinessDisplay}";

    public string SelectedItemDescription => _selectedCatalogItem?.Description ?? string.Empty;

    public string SelectedItemAssetNote => _selectedCatalogItem?.AssetRequirementNote ?? string.Empty;

    public bool HasSelectedItemAssetNote => !string.IsNullOrWhiteSpace(_selectedCatalogItem?.AssetRequirementNote);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string DirectorSummary
    {
        get => _directorSummary;
        private set => SetProperty(ref _directorSummary, value);
    }

    public DebugSensorOption? SelectedSensor
    {
        get => _selectedSensor;
        set
        {
            if (SetProperty(ref _selectedSensor, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public DebugControllerOption? SelectedController
    {
        get => _selectedController;
        set
        {
            if (SetProperty(ref _selectedController, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public ICommand SelectCatalogModeCommand { get; }
    public ICommand ClearCatalogSearchCommand { get; }
    public ICommand TriggerSelectedCatalogItemCommand { get; }
    public ICommand TriggerRandomCatalogItemCommand { get; }
    public ICommand JumpTimeCommand { get; }
    public ICommand SetWeatherConditionCommand { get; }
    public ICommand SetWindStyleCommand { get; }
    public ICommand InjectTurbineConditionCommand { get; }
    public ICommand ClearTurbineFaultsCommand { get; }
    public ICommand InjectSensorActionCommand { get; }
    public ICommand InjectControllerActionCommand { get; }
    public ICommand WorkforceOverrideCommand { get; }
    public ICommand SecurityOverrideCommand { get; }
    public ICommand GridEconomyOverrideCommand { get; }
    public ICommand RefreshInspectorCommand { get; }
    public ICommand ExportDumpCommand { get; }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) =>
        UiDispatcher.Marshal(_ownerDispatcher, () => ApplySnapshotRefresh(snapshot), () => _disposed);

    private void ApplySnapshotRefresh(ScadaSnapshot snapshot)
    {
        lock (_refreshSync)
        {
            if (_disposed) return;
            RebuildTargetAndTurbineOptions(snapshot, preferMainSelection: false);
            if (SensorOptions.Count == 0)
            {
                RebuildSensorOptions(snapshot);
            }
            if (ControllerOptions.Count == 0)
            {
                RebuildControllerOptions(snapshot);
            }
            RefreshHiddenInspector();
        }
    }

    private void LoadEligibleCatalog(ScadaSnapshot snapshot)
    {
        _allScenarioItems.Clear();
        _allWrenchItems.Clear();

        MapEligibleChaosCatalog? catalog = null;
        try
        {
            catalog = MapCatalogAdapter.TryGetEligibleChaosCatalog(_session.MapId);
        }
        catch
        {
            catalog = null;
        }

        if (catalog is null)
        {
            ActiveMapSummary = "No active map loaded (Standby mode) • 0 eligible scenarios • 0 eligible wrenches";
            return;
        }

        bool hasTurbines = snapshot.TurbineFleet.Turbines.Count > 0;
        bool hasBess = snapshot.PlantBessGrid.BessCapacityMwh > 0.01;
        bool hasSubstation = snapshot.PlantBessGrid.SubstationTier >= 1;

        foreach (var ev in catalog.EligibleEvents)
        {
            bool supportsTurbine = string.Equals(ev.ZoneScope, "turbine-unit", StringComparison.OrdinalIgnoreCase)
                || ev.OtHierarchyMapping.Tier2HostTargets.Any(static t => string.Equals(t, "t-XXX", StringComparison.OrdinalIgnoreCase));
            string? note = BuildEventAssetNote(ev, hasTurbines, hasBess, hasSubstation);
            _allScenarioItems.Add(new DebugCatalogItem(
                Kind: DebugCatalogKind.SCENARIO,
                Id: ev.EventId,
                DisplayName: ev.DisplayName,
                Category: ev.Category,
                CategoryDisplay: FormatCategoryLabel(ev.Category),
                ScopeDisplay: FormatScopeLabel(ev.Scope),
                TargetHint: FormatEventTargetHint(ev.ZoneScope),
                AlarmCodeDisplay: string.IsNullOrWhiteSpace(ev.SurfaceSymptom.AlarmCode) ? "-" : ev.SurfaceSymptom.AlarmCode,
                StressDisplay: ev.StressWeight.ToString("F1", CultureInfo.InvariantCulture),
                ReadinessDisplay: FormatReadinessLabel(ev.EngineReadiness),
                Description: ev.Description,
                SupportsTurbineTarget: supportsTurbine,
                AssetRequirementNote: note));
        }

        foreach (var wr in catalog.EligibleWrenches)
        {
            bool supportsTurbine = string.Equals(wr.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wr.OtHierarchyMapping.Tier2HostTarget, "t-XXX", StringComparison.OrdinalIgnoreCase);
            string? note = BuildWrenchAssetNote(wr, hasTurbines, hasBess, hasSubstation);
            _allWrenchItems.Add(new DebugCatalogItem(
                Kind: DebugCatalogKind.WRENCH,
                Id: wr.WrenchId,
                DisplayName: wr.DisplayName,
                Category: wr.Category,
                CategoryDisplay: FormatCategoryLabel(wr.Category),
                ScopeDisplay: FormatScopeLabel(wr.Scope),
                TargetHint: FormatWrenchTargetHint(wr.TargetSelection, wr.OtHierarchyMapping.Tier2HostTarget),
                AlarmCodeDisplay: string.IsNullOrWhiteSpace(wr.SurfaceAlarmCode) ? "-" : wr.SurfaceAlarmCode!,
                StressDisplay: wr.StressWeight.ToString("F1", CultureInfo.InvariantCulture),
                ReadinessDisplay: FormatReadinessLabel(wr.EngineReadiness),
                Description: wr.Description,
                SupportsTurbineTarget: supportsTurbine,
                AssetRequirementNote: note));
        }

        ActiveMapSummary = $"{catalog.Map.DisplayName} ({catalog.Map.SiteAccessMode})";
    }

    private void SetCatalogMode(object? parameter)
    {
        bool nextWrench = string.Equals(parameter as string, "WRENCH", StringComparison.OrdinalIgnoreCase);
        if (_isWrenchMode == nextWrench)
        {
            return;
        }

        _isWrenchMode = nextWrench;
        OnPropertyChanged(nameof(IsScenarioMode));
        OnPropertyChanged(nameof(IsWrenchMode));
        OnPropertyChanged(nameof(TriggerButtonLabel));
        RebuildCatalogCategories();
        RebuildFilteredCatalogItems();
    }

    private void RebuildCatalogCategories()
    {
        var source = _isWrenchMode ? _allWrenchItems : _allScenarioItems;
        var prev = _selectedCatalogCategory;

        var nextCats = new List<string> { AllCategoriesLabel };
        nextCats.AddRange(source
            .Select(static i => i.CategoryDisplay)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static c => c, StringComparer.OrdinalIgnoreCase));

        string targetSelection = nextCats.Contains(prev) ? prev : AllCategoriesLabel;
        CatalogCategories = nextCats;
        _selectedCatalogCategory = string.Empty;
        OnPropertyChanged(nameof(SelectedCatalogCategory));
        _selectedCatalogCategory = targetSelection;
        OnPropertyChanged(nameof(SelectedCatalogCategory));
    }

    private void RebuildFilteredCatalogItems()
    {
        var source = _isWrenchMode ? _allWrenchItems : _allScenarioItems;
        string? prevId = _selectedCatalogItem?.Id;
        string search = _catalogSearchText.Trim();
        bool filterCategory = !string.IsNullOrWhiteSpace(_selectedCatalogCategory)
            && !string.Equals(_selectedCatalogCategory, AllCategoriesLabel, StringComparison.OrdinalIgnoreCase);

        FilteredCatalogItems.Clear();
        foreach (var item in source)
        {
            if (filterCategory && !string.Equals(item.CategoryDisplay, _selectedCatalogCategory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (search.Length > 0
                && !item.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !item.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !item.CategoryDisplay.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !item.AlarmCodeDisplay.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !item.Description.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredCatalogItems.Add(item);
        }

        SelectedCatalogItem = FilteredCatalogItems.FirstOrDefault(i => string.Equals(i.Id, prevId, StringComparison.OrdinalIgnoreCase))
            ?? FilteredCatalogItems.FirstOrDefault();
        OnPropertyChanged(nameof(CatalogCountDisplay));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RebuildTargetAndTurbineOptions(ScadaSnapshot snapshot, bool preferMainSelection)
    {
        var turbineIds = snapshot.TurbineFleet.Turbines
            .Select(static t => t.TurbineId)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        string sig = string.Join("|", turbineIds);
        if (string.Equals(sig, _lastTurbineSignature, StringComparison.Ordinal) && TargetOptions.Count > 0)
        {
            return;
        }
        _lastTurbineSignature = sig;

        string prevTarget = _selectedTargetOption?.TargetId ?? string.Empty;
        TargetOptions.Clear();
        TargetOptions.Add(new DebugTargetOption(string.Empty, "Auto (Scope / Random)"));
        foreach (string id in turbineIds)
        {
            TargetOptions.Add(new DebugTargetOption(id, id));
        }
        SelectedTargetOption = TargetOptions.FirstOrDefault(o => string.Equals(o.TargetId, prevTarget, StringComparison.OrdinalIgnoreCase))
            ?? TargetOptions.FirstOrDefault();

        string? prevCond = preferMainSelection && !string.IsNullOrWhiteSpace(_main.SelectedTurbineId)
            ? _main.SelectedTurbineId
            : _selectedTurbineForCondition;
        ConditionTurbineIds.Clear();
        foreach (string id in turbineIds)
        {
            ConditionTurbineIds.Add(id);
        }
        SelectedTurbineForCondition = ConditionTurbineIds.FirstOrDefault(id => string.Equals(id, prevCond, StringComparison.OrdinalIgnoreCase))
            ?? ConditionTurbineIds.FirstOrDefault();
    }

    private void RebuildSensorOptions(ScadaSnapshot snapshot)
    {
        string? prevId = _selectedSensor?.SensorId;
        var all = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        SensorOptions.Clear();
        foreach (var s in all)
        {
            SensorOptions.Add(new DebugSensorOption(
                s.SensorId,
                $"[{s.Category}] {s.LocationDisplay}: {s.SensorName} ({s.SensorId})",
                s.OwnerEngine,
                s.HostEntityId));
        }

        SelectedSensor = SensorOptions.FirstOrDefault(o => string.Equals(o.SensorId, prevId, StringComparison.OrdinalIgnoreCase))
            ?? SensorOptions.FirstOrDefault();
    }

    private void RebuildControllerOptions(ScadaSnapshot snapshot)
    {
        string? prevId = _selectedController?.ControllerModuleId;
        var items = new List<DebugControllerOption>();
        foreach (var mod in ControllerModuleCatalog.WeatherModules)
        {
            items.Add(new DebugControllerOption(
                mod.ControllerModuleId,
                $"[{mod.Kind}] {mod.HostEntityId}: {mod.DisplayName} ({mod.ControllerModuleId})",
                mod.OwnerEngine,
                mod.HostEntityId,
                mod.Kind));
        }
        foreach (var mod in ControllerModuleCatalog.PlantModules)
        {
            items.Add(new DebugControllerOption(
                mod.ControllerModuleId,
                $"[{mod.Kind}] {mod.HostEntityId}: {mod.DisplayName} ({mod.ControllerModuleId})",
                mod.OwnerEngine,
                mod.HostEntityId,
                mod.Kind));
        }
        foreach (var t in snapshot.TurbineFleet.Turbines)
        {
            foreach (var mod in ControllerModuleCatalog.CreateTurbineModules(t.TurbineId, t.Archetype))
            {
                items.Add(new DebugControllerOption(
                    mod.ControllerModuleId,
                    $"[{mod.Kind}] {mod.HostEntityId}: {mod.DisplayName} ({mod.ControllerModuleId})",
                    mod.OwnerEngine,
                    mod.HostEntityId,
                    mod.Kind));
            }
        }

        ControllerOptions.Clear();
        foreach (var item in items.OrderBy(static c => c.ControllerModuleId, StringComparer.OrdinalIgnoreCase))
        {
            ControllerOptions.Add(item);
        }

        SelectedController = ControllerOptions.FirstOrDefault(o => string.Equals(o.ControllerModuleId, prevId, StringComparison.OrdinalIgnoreCase))
            ?? ControllerOptions.FirstOrDefault();
    }

    private void TriggerSelectedCatalogItem()
    {
        if (SelectedCatalogItem is null)
        {
            return;
        }

        TriggerCatalogItem(SelectedCatalogItem);
    }

    private void TriggerRandomCatalogItem()
    {
        if (FilteredCatalogItems.Count == 0)
        {
            return;
        }

        var chosen = FilteredCatalogItems[_randomPickRng.Next(FilteredCatalogItems.Count)];
        SelectedCatalogItem = chosen;
        TriggerCatalogItem(chosen);
    }

    private void TriggerCatalogItem(DebugCatalogItem item)
    {
        bool isWrench = item.Kind == DebugCatalogKind.WRENCH;
        string? explicitTarget = item.SupportsTurbineTarget && !string.IsNullOrWhiteSpace(SelectedTargetOption?.TargetId)
            ? SelectedTargetOption!.TargetId
            : null;

        var payload = new Dictionary<string, string>
        {
            [isWrench ? "wrenchId" : "eventId"] = item.Id,
            ["immediate"] = ImmediateArrival ? "true" : "false"
        };

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId(isWrench ? "dbg-wr" : "dbg-ev"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: explicitTarget,
            CommandType: isWrench ? CommandType.DEBUG_TRIGGER_WRENCH : CommandType.DEBUG_TRIGGER_EVENT,
            Payload: payload));

        if (!res.IsValid)
        {
            StatusMessage = res.RejectionReason ?? "Chaos debug trigger rejected.";
            return;
        }

        string kindLabel = isWrench ? "wrench" : "scenario";
        string targetLabel = explicitTarget ?? "auto target";
        string pausedNote = _session.IsPaused ? " (Simulation paused — unpause or jump time to execute.)" : string.Empty;
        StatusMessage = $"[DEBUG] Queued {kindLabel} '{item.DisplayName}' ({item.Id}) → {targetLabel}{(ImmediateArrival ? " [immediate]" : "")}.{pausedNote}";
    }

    private void DispatchWeatherCondition(object? parameter)
    {
        if (parameter is not string preset || string.IsNullOrWhiteSpace(preset))
        {
            return;
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-wx"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SET_WEATHER,
            Payload: new Dictionary<string, string> { ["preset"] = preset }));

        string pausedNote = _session.IsPaused ? " (Simulation paused — unpause or jump time to apply.)" : string.Empty;
        StatusMessage = res.IsValid
            ? $"[DEBUG] Weather condition '{preset}' queued.{pausedNote}"
            : (res.RejectionReason ?? "Weather condition override rejected.");
    }

    private void DispatchWindStyle(object? parameter)
    {
        if (parameter is not string style || string.IsNullOrWhiteSpace(style))
        {
            return;
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-ws"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SET_WIND_STYLE,
            Payload: new Dictionary<string, string> { ["style"] = style }));

        string pausedNote = _session.IsPaused ? " (Simulation paused — unpause or jump time to apply.)" : string.Empty;
        StatusMessage = res.IsValid
            ? $"[DEBUG] Wind style transition '{style}' queued.{pausedNote}"
            : (res.RejectionReason ?? "Wind style override rejected.");
    }

    private void DispatchTurbineCondition(object? parameter)
    {
        if (parameter is not string faultType || string.IsNullOrWhiteSpace(faultType) || string.IsNullOrWhiteSpace(SelectedTurbineForCondition))
        {
            return;
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-flt"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: SelectedTurbineForCondition,
            CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
            Payload: new Dictionary<string, string> { ["faultType"] = faultType }));

        string pausedNote = _session.IsPaused ? " (Simulation paused — unpause or jump time to apply.)" : string.Empty;
        StatusMessage = res.IsValid
            ? $"[DEBUG] Turbine condition '{faultType}' queued on {SelectedTurbineForCondition}.{pausedNote}"
            : (res.RejectionReason ?? "Turbine condition override rejected.");
    }

    private void DispatchClearTurbineFaults(object? parameter)
    {
        bool allUnits = string.Equals(parameter as string, "ALL", StringComparison.OrdinalIgnoreCase);
        string? targetId = allUnits ? null : SelectedTurbineForCondition;
        if (!allUnits && string.IsNullOrWhiteSpace(targetId))
        {
            StatusMessage = "No turbine selected to clear.";
            return;
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-clr"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: targetId,
            CommandType: CommandType.DEBUG_CLEAR_TURBINE_FAULTS,
            Payload: new Dictionary<string, string>()));

        StatusMessage = res.IsValid
            ? (allUnits ? "[DEBUG] Cleared all turbine faults & restored 100% health." : $"[DEBUG] Cleared faults & restored 100% health on {targetId}.")
            : (res.RejectionReason ?? "Clear faults command rejected.");
    }

    private async Task JumpTimeAsync(object? parameter)
    {
        if (IsBusy || parameter is not string raw || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ticks) || ticks <= 0)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = $"Fast-forwarding +{ticks:N0} ticks ({ticks / 60.0:F1} simulated hours)...";
        try
        {
            var snap = await Task.Run(() => _session.DebugJumpTicksAsync(ticks));
            UiDispatcher.Marshal(_ownerDispatcher, () =>
            {
                lock (_refreshSync)
                {
                    if (_disposed) return;
                    RefreshHiddenInspector();
                }
                StatusMessage = $"Time jump complete: now Day {snap.WeatherSite.DayNumber} ({snap.WeatherSite.MinuteOfDay / 60:D2}:{snap.WeatherSite.MinuteOfDay % 60:D2}, Tick {snap.Tick:N0}).";
            }, () => _disposed);
        }
        catch (Exception ex)
        {
            UiDispatcher.Marshal(_ownerDispatcher, () =>
            {
                StatusMessage = $"Time jump failed: {ex.Message}";
            }, () => _disposed);
        }
        finally
        {
            UiDispatcher.Marshal(_ownerDispatcher, () => IsBusy = false, () => _disposed);
        }
    }

    private void InjectSensorAction(object? parameter)
    {
        if (SelectedSensor is null || parameter is not string action || string.IsNullOrWhiteSpace(action))
        {
            return;
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-sens"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: SelectedSensor.OwnerEngine,
            TargetEntityId: SelectedSensor.HostEntityId,
            CommandType: CommandType.DEBUG_SET_SENSOR_STATE,
            Payload: new Dictionary<string, string>
            {
                ["sensorId"] = SelectedSensor.SensorId,
                ["action"] = action
            }));

        StatusMessage = res.IsValid
            ? $"[DEBUG] Applied '{action}' to sensor {SelectedSensor.SensorId}."
            : (res.RejectionReason ?? "Sensor debug override rejected.");
    }

    private void InjectControllerAction(object? parameter)
    {
        if (SelectedController is null || parameter is not string action || string.IsNullOrWhiteSpace(action))
        {
            return;
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-ctrl"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: SelectedController.OwnerEngine,
            TargetEntityId: SelectedController.ControllerModuleId,
            CommandType: CommandType.DEBUG_SET_CONTROLLER_STATE,
            Payload: new Dictionary<string, string>
            {
                ["controllerModuleId"] = SelectedController.ControllerModuleId,
                ["action"] = action
            }));

        StatusMessage = res.IsValid
            ? $"[DEBUG] Applied '{action}' to controller {SelectedController.ControllerModuleId}."
            : (res.RejectionReason ?? "Controller debug override rejected.");
    }

    private void DispatchWorkforceOverride(object? parameter)
    {
        if (parameter is not string action || string.IsNullOrWhiteSpace(action))
        {
            return;
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-wf"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_WORKFORCE_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = action }));

        StatusMessage = res.IsValid
            ? $"[DEBUG] Workforce override '{action}' queued."
            : (res.RejectionReason ?? "Workforce override rejected.");
    }

    private void DispatchSecurityOverride(object? parameter)
    {
        if (parameter is not string rawAction || string.IsNullOrWhiteSpace(rawAction))
        {
            return;
        }

        string action = rawAction.Trim().ToUpperInvariant();
        string selectedTurbine = !string.IsNullOrWhiteSpace(SelectedTurbineForCondition)
            ? SelectedTurbineForCondition!
            : (!string.IsNullOrWhiteSpace(_main.SelectedTurbineId) ? _main.SelectedTurbineId : "TUR-001");
        long tick = _session.CurrentSnapshot.Tick;

        if (action == "FORCE_TURBINE_DOOR_TAMPER")
        {
            var res = _session.SubmitCommand(new CommandEnvelope(
                CommandId: NextCmdId("dbg-sec-turb"),
                IssuedAtTick: tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: selectedTurbine,
                CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
                Payload: new Dictionary<string, string> { ["action"] = action }));
            StatusMessage = res.IsValid
                ? $"[DEBUG] Injected 4-input PACS breach & hatch tamper on {selectedTurbine}."
                : (res.RejectionReason ?? "Security debug override rejected.");
            return;
        }

        var wxRes = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-sec-wx"),
            IssuedAtTick: tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string>
            {
                ["action"] = action,
                ["targetEntityId"] = selectedTurbine
            }));

        if (action == "CLEAR_ALL")
        {
            _session.SubmitCommand(new CommandEnvelope(
                CommandId: NextCmdId("dbg-sec-clr-t"),
                IssuedAtTick: tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: null,
                CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
                Payload: new Dictionary<string, string> { ["action"] = "CLEAR_ALL" }));
            _session.SubmitCommand(new CommandEnvelope(
                CommandId: NextCmdId("dbg-sec-clr-p"),
                IssuedAtTick: tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: null,
                CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
                Payload: new Dictionary<string, string> { ["action"] = "CLEAR_ALL" }));
        }

        StatusMessage = wxRes.IsValid
            ? $"[DEBUG] Security override '{action}' queued (target: {selectedTurbine})."
            : (wxRes.RejectionReason ?? "Security override rejected.");
    }

    private void DispatchGridEconomyOverride(object? parameter)
    {
        if (parameter is not string spec || string.IsNullOrWhiteSpace(spec))
        {
            return;
        }

        string[] parts = spec.Split(':', 2, StringSplitOptions.TrimEntries);
        string action = parts[0];
        var payload = new Dictionary<string, string> { ["action"] = action };
        if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[1]))
        {
            payload["value"] = parts[1];
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCmdId("dbg-grid"),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            Payload: payload));

        StatusMessage = res.IsValid
            ? $"[DEBUG] Grid/Economy override '{spec}' queued."
            : (res.RejectionReason ?? "Grid/Economy override rejected.");
    }

    public void RefreshHiddenInspector()
    {
        var diag = _session.GetDebugHiddenDiagnostics();
        if (diag is null)
        {
            DirectorSummary = "Hidden diagnostics unavailable (launch WindPark with -debug-ui to enable).";
            return;
        }

        DirectorSummary =
            $"Day {diag.DayNumber} ({diag.MinuteOfDay / 60:D2}:{diag.MinuteOfDay % 60:D2}) • Tick {diag.Tick:N0}  |  " +
            $"Stress: {diag.CurrentStressScore:F1} / {diag.MaxAllowedStressScore:F1}  |  " +
            $"Calm Streak: {diag.CalmStreakTicks}t  |  Cooldown: {diag.CooldownTicksRemaining}t  |  " +
            $"Hidden Public Sentiment: {diag.PublicSentimentScore:F0}/100";

        ReplaceCollection(ActiveRootCauses, diag.ActiveRootCauses);
        ReplaceCollection(HiddenProperties, diag.HiddenProperties);
        ReplaceCollection(HiddenSensors, diag.HiddenSensors);
        ReplaceCollection(EventTrackers, diag.EventTrackers);
        ReplaceCollection(WrenchHistory, diag.WrenchHistory ?? Array.Empty<DebugWrenchHistoryRow>());
    }

    private void ExportDiagnosticDump()
    {
        try
        {
            string? path = _session.ExportDebugDiagnosticDump();
            StatusMessage = string.IsNullOrWhiteSpace(path)
                ? "Diagnostic export unavailable (requires -debug-ui)."
                : $"Diagnostic dump exported: {path}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Diagnostic dump export failed: {ex.Message}";
        }
    }

    private static string? BuildEventAssetNote(EventDefinition ev, bool hasTurbines, bool hasBess, bool hasSubstation)
    {
        if (!hasBess && string.Equals(ev.EventId, "bess-thermal-runaway-cascade", StringComparison.OrdinalIgnoreCase))
        {
            return "Requires commissioned BESS capacity (0 MWh currently built on this map).";
        }
        if (!hasSubstation && ev.EventId is "substation-sf6-breaker-leak" or "substation-xfmr-cooling-dga-creep")
        {
            return "Requires a commissioned substation (Tier 0 currently built on this map).";
        }
        if (!hasTurbines && string.Equals(ev.ZoneScope, "turbine-unit", StringComparison.OrdinalIgnoreCase))
        {
            return "Requires at least one commissioned turbine (0 turbines currently built on this map).";
        }
        return null;
    }

    private static string? BuildWrenchAssetNote(WrenchDefinition wr, bool hasTurbines, bool hasBess, bool hasSubstation)
    {
        string host = wr.OtHierarchyMapping.Tier2HostTarget;
        if (!hasBess && (host.Contains("bess", StringComparison.OrdinalIgnoreCase) || wr.WrenchId.Contains("bess", StringComparison.OrdinalIgnoreCase)))
        {
            return "Requires commissioned BESS capacity (0 MWh currently built on this map).";
        }
        if (!hasSubstation && (host.Contains("substation", StringComparison.OrdinalIgnoreCase) || wr.WrenchId.Contains("substation", StringComparison.OrdinalIgnoreCase)))
        {
            return "Requires a commissioned substation (Tier 0 currently built on this map).";
        }
        if (!hasTurbines && (string.Equals(wr.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase) || string.Equals(host, "t-XXX", StringComparison.OrdinalIgnoreCase)))
        {
            return "Requires at least one commissioned turbine (0 turbines currently built on this map).";
        }
        return null;
    }

    private static string FormatCategoryLabel(string? raw) => (raw ?? string.Empty).ToUpperInvariant() switch
    {
        "ELECTRICAL_GRID" => "Electrical & Grid",
        "ENVIRONMENTAL_HAZARDS" => "Environmental",
        "MECHANICAL_STRUCTURAL" => "Mechanical",
        "OFFSHORE_MARINE" => "Offshore Marine",
        "OPERATIONS_LOGISTICS" => "Operations & Logistics",
        "SECURITY_COMMUNITY" => "Security & Community",
        "WEATHER_CLIMATE" => "Weather & Climate",
        "CREW_OPERATIONS" or "CREW_OPS_FRICTION" => "Crew Operations",
        "MECHANICAL_ELECTRICAL" or "MECHANICAL_ELECTRICAL_GLITCHES" => "Mech / Electrical",
        "OT_CONTROLLERS" => "OT Controllers",
        "SECURITY_ACCESS" or "SECURITY_ACCESS_NUISANCES" => "Security & Access",
        "SENSORS_TELEMETRY" => "Sensors & Telemetry",
        "WEATHER_PULSES" => "Weather Pulses",
        _ => string.IsNullOrWhiteSpace(raw) ? "General" : raw!
    };

    private static string FormatScopeLabel(string? raw) => (raw ?? string.Empty).ToUpperInvariant() switch
    {
        "UNIVERSAL" => "Universal",
        "ONSHORE_ONLY" => "Onshore",
        "OFFSHORE_ONLY" => "Offshore",
        "MAP_SPECIFIC" => "Map-Specific",
        _ => string.IsNullOrWhiteSpace(raw) ? "All" : raw!
    };

    private static string FormatEventTargetHint(string? zoneScope) => (zoneScope ?? string.Empty).ToLowerInvariant() switch
    {
        "turbine-unit" => "Turbine",
        "substation-main" => "Substation",
        "bess-01" => "BESS",
        "offshore-cable" => "Subsea Cable",
        "main-haul-road" => "Haul Road",
        "perimeter" => "Perimeter",
        "om-building" => "Admin HQ",
        "sector-north" => "North Sector",
        "site-wide" or "" => "Site-Wide",
        _ => zoneScope!
    };

    private static string FormatWrenchTargetHint(string? targetSelection, string? host) => (targetSelection ?? string.Empty).ToUpperInvariant() switch
    {
        "RANDOM_ACTIVE_TURBINE" => "Turbine",
        "COMPLETING_WORK_ORDER" => string.Equals(host, "t-XXX", StringComparison.OrdinalIgnoreCase) ? "Turbine (WO)" : "Site / WO",
        "BESS_OR_SUBSTATION" => (host ?? string.Empty).Contains("bess", StringComparison.OrdinalIgnoreCase) ? "BESS" : "Substation",
        "PERIMETER_ZONE" => "Perimeter",
        "SITE_WIDE" => "Site-Wide",
        _ => string.IsNullOrWhiteSpace(host) ? "Auto" : host!
    };

    private static string FormatReadinessLabel(string? raw) => (raw ?? string.Empty).ToUpperInvariant() switch
    {
        "SHIPPED_READY" => "READY",
        "PARTIAL_SHIPPED" => "PARTIAL",
        "PLANNED_GATE" => "PLANNED",
        _ => string.IsNullOrWhiteSpace(raw) ? "READY" : raw!
    };

    private string NextCmdId(string prefix) => $"{prefix}-{_session.CurrentSnapshot.Tick}-{Interlocked.Increment(ref _cmdSeq)}";

    private static void ReplaceCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.SnapshotUpdated -= OnSnapshotUpdated;
    }
}
