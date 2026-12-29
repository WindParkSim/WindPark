using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class FleetAutomationStatusRow : ObservableBase
{
    public string TurbineId { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public string ModeDisplay { get; init; } = string.Empty;
    public Brush ModeBrush { get; init; } = Brushes.Gray;
    public string StateDisplay { get; init; } = string.Empty;
    public Brush StateBrush { get; init; } = Brushes.Gray;
    public string EffectiveTargetDisplay { get; init; } = string.Empty;
    public string CommandabilityNote { get; init; } = string.Empty;
    public Brush NoteBrush { get; init; } = Brushes.Gray;
    public bool IsNonCommandable { get; init; }
    public bool IsRemoteFleet { get; init; }
    public bool CanToggleMode => !IsNonCommandable;
    public string ActionLabel => IsRemoteFleet ? "Set Local" : "Set Remote / Fleet";
    public string ActionToolTip => IsNonCommandable
        ? $"Cannot switch mode while {StateDisplay} is active."
        : (IsRemoteFleet
            ? "Switch to Local (bumpless transfer preserves current active setpoints)."
            : "Return unit to Remote / Fleet active program.");
    public RelayCommand ToggleModeCommand { get; init; } = null!;
}

public sealed class FleetAutomationHistoryRow
{
    public string TimeDisplay { get; init; } = string.Empty;
    public string EventLabel { get; init; } = string.Empty;
    public Brush EventBrush { get; init; } = Brushes.Gray;
    public string Target { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
    public FleetAutomationHistoryCategory Category { get; init; }
}

/// <summary>
/// Lean 3-tab ViewModel for BL-161 Fleet Automation &amp; Operating Policies:
/// Programs (1. Wind, 2. Schedule, 3. Default), Fleet Status, and History.
/// </summary>
public sealed class FleetAutomationViewModel : ObservableBase
{
    private readonly ISimulationSessionHost _session;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset> _turbineModels;
    private long _commandSeq;
    private ScadaSnapshot? _lastSnapshot;
    private bool _suppressPitchDispatch;

    private string _subtitle = string.Empty;
    private string _statusBadgeText = "DEFAULT";
    private string _statusMessageText = string.Empty;
    private Brush _statusAccentBrush = Brushes.Gray;
    private Brush _statusBadgeBgBrush = Brushes.Transparent;

    private int _selectedTabIndex;
    private string _statusFilter = "ALL"; // ALL | EXCEPTIONS | LOCAL
    private string _statusSearchText = string.Empty;
    private string _historyFilter = "ALL"; // ALL | TRIGGERS | EDITS | UNITS

    private bool _windEnabled;
    private string _windThresholdText = "22.0";
    private FleetWindHwrtAction _windHwrtAction = FleetWindHwrtAction.RIDE_THROUGH;
    private FleetWindStdAction _windStdAction = FleetWindStdAction.DERATE_70;
    private PitchAlgorithmSpec? _selectedWindPitch;

    private bool _scheduleEnabled;
    private int _scheduleStartMin = 1320;
    private int _scheduleEndMin = 360;
    private int _currentMinuteOfDay = 360;
    private FleetAcousticMode _scheduleAcoustic = FleetAcousticMode.LOW_NOISE;
    private int _schedulePowerPct = 85;
    private bool _scheduleBatSmart = true;

    private FleetDefaultRunPosture _defaultPosture = FleetDefaultRunPosture.RUN;
    private int _defaultPowerPct = 100;
    private PitchAlgorithmSpec? _selectedDefaultPitch;
    private HighWindOperationMode _defaultHighWindMode = HighWindOperationMode.STANDARD_CUTOUT;
    private FleetAcousticMode _defaultAcoustic = FleetAcousticMode.STANDARD;
    private bool _defaultBatSmart;

    private FleetAutomationProgramId _activeProgram = FleetAutomationProgramId.DEFAULT;
    private int _totalUnitCount;
    private int _remoteApplyingCount;
    private int _remoteBlockedCount;
    private int _exceptionCount;
    private int _localCount;
    private int _eligibleLocalCount;
    private int _hwrtEligibleCount;
    private int _stdEligibleCount;

    public ObservableCollection<FleetAutomationStatusRow> FilteredStatusRows { get; } = new();
    public ObservableCollection<FleetAutomationHistoryRow> FilteredHistoryRows { get; } = new();
    public IReadOnlyList<PitchAlgorithmSpec> AvailablePitchAlgorithms { get; } = PitchAlgorithmCatalog.All
        .Where(static s => s.Algorithm != PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE)
        .ToList();

    public Action<string>? OpenTurbineDetailRequested { get; set; }

    public RelayCommand SetWindEnabledCommand { get; }
    public RelayCommand ApplyWindThresholdCommand { get; }
    public RelayCommand SetWindHwrtActionCommand { get; }
    public RelayCommand SetWindStdActionCommand { get; }

    public RelayCommand SetScheduleEnabledCommand { get; }
    public RelayCommand SetScheduleAcousticCommand { get; }
    public RelayCommand SetSchedulePowerCommand { get; }
    public RelayCommand SetScheduleBatCommand { get; }

    public RelayCommand SetDefaultPostureCommand { get; }
    public RelayCommand SetDefaultPowerCommand { get; }
    public RelayCommand SetDefaultHighWindCommand { get; }
    public RelayCommand SetDefaultAcousticCommand { get; }
    public RelayCommand SetDefaultBatCommand { get; }

    public RelayCommand SetStatusFilterCommand { get; }
    public RelayCommand ClearStatusSearchCommand { get; }
    public RelayCommand ReturnEligibleToRemoteCommand { get; }
    public RelayCommand SetHistoryFilterCommand { get; }

    public FleetAutomationViewModel(ISimulationSessionHost session)
    {
        _session = session;
        _turbineModels = LoadTurbineModelsSafe(session.MapId);

        SetWindEnabledCommand = new RelayCommand(p => SendProgramUpdate("WIND", new() { ["enabled"] = ParseBoolToken(p) }));
        ApplyWindThresholdCommand = new RelayCommand(_ => ApplyWindThreshold());
        SetWindHwrtActionCommand = new RelayCommand(p => SendProgramUpdate("WIND", new() { ["hwrtAction"] = p?.ToString() ?? "RIDE_THROUGH" }));
        SetWindStdActionCommand = new RelayCommand(p => SendProgramUpdate("WIND", new() { ["stdAction"] = p?.ToString() ?? "DERATE_70" }));

        SetScheduleEnabledCommand = new RelayCommand(p => SendProgramUpdate("SCHEDULE", new() { ["enabled"] = ParseBoolToken(p) }));
        SetScheduleAcousticCommand = new RelayCommand(p => SendProgramUpdate("SCHEDULE", new() { ["acousticMode"] = p?.ToString() ?? "LOW_NOISE" }));
        SetSchedulePowerCommand = new RelayCommand(p => SendProgramUpdate("SCHEDULE", new() { ["powerLimitPct"] = p?.ToString() ?? "85" }));
        SetScheduleBatCommand = new RelayCommand(p => SendProgramUpdate("SCHEDULE", new() { ["batSmartCurtailment"] = ParseBoolToken(p) }));

        SetDefaultPostureCommand = new RelayCommand(p => SendProgramUpdate("DEFAULT", new() { ["runPosture"] = p?.ToString() ?? "RUN" }));
        SetDefaultPowerCommand = new RelayCommand(p => SendProgramUpdate("DEFAULT", new() { ["runPosture"] = "RUN", ["powerLimitPct"] = p?.ToString() ?? "100" }));
        SetDefaultHighWindCommand = new RelayCommand(p => SendProgramUpdate("DEFAULT", new() { ["highWindMode"] = p?.ToString() ?? "STANDARD_CUTOUT" }));
        SetDefaultAcousticCommand = new RelayCommand(p => SendProgramUpdate("DEFAULT", new() { ["acousticMode"] = p?.ToString() ?? "STANDARD" }));
        SetDefaultBatCommand = new RelayCommand(p => SendProgramUpdate("DEFAULT", new() { ["batSmartCurtailment"] = ParseBoolToken(p) }));

        SetStatusFilterCommand = new RelayCommand(p =>
        {
            _statusFilter = (p?.ToString() ?? "ALL").ToUpperInvariant();
            RaiseStatusFilterProperties();
            RebuildStatusRows();
        });
        ClearStatusSearchCommand = new RelayCommand(_ => StatusSearchText = string.Empty);
        ReturnEligibleToRemoteCommand = new RelayCommand(_ => ExecuteReturnAllEligible(), _ => _eligibleLocalCount > 0);
        SetHistoryFilterCommand = new RelayCommand(p =>
        {
            _historyFilter = (p?.ToString() ?? "ALL").ToUpperInvariant();
            RaiseHistoryFilterProperties();
            RebuildHistoryRows();
        });

        _selectedWindPitch = AvailablePitchAlgorithms.FirstOrDefault(static s => s.Algorithm == PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED)
            ?? AvailablePitchAlgorithms.FirstOrDefault();
        _selectedDefaultPitch = AvailablePitchAlgorithms.FirstOrDefault(static s => s.Algorithm == PitchFeatherAlgorithm.BALANCED_NOMINAL)
            ?? AvailablePitchAlgorithms.FirstOrDefault();

        ApplySnapshot(session.CurrentSnapshot);
    }

    public int SelectedTabIndex { get => _selectedTabIndex; set => SetProperty(ref _selectedTabIndex, value); }
    public string Subtitle { get => _subtitle; private set => SetProperty(ref _subtitle, value); }
    public string StatusBadgeText { get => _statusBadgeText; private set => SetProperty(ref _statusBadgeText, value); }
    public string StatusMessageText { get => _statusMessageText; private set => SetProperty(ref _statusMessageText, value); }
    public Brush StatusAccentBrush { get => _statusAccentBrush; private set => SetProperty(ref _statusAccentBrush, value); }
    public Brush StatusBadgeBgBrush { get => _statusBadgeBgBrush; private set => SetProperty(ref _statusBadgeBgBrush, value); }

    public string WindStatusText => !_windEnabled ? "DISABLED" : (_activeProgram == FleetAutomationProgramId.WIND ? "ACTIVE" : "STANDBY");
    public Brush WindStatusBrush => !_windEnabled
        ? ScadaThemeManager.CurrentPalette.TextMuted
        : (_activeProgram == FleetAutomationProgramId.WIND ? ScadaThemeManager.CurrentPalette.AccentSteel : ScadaThemeManager.CurrentPalette.TextMuted);
    public string WindTriggerText => $"Triggers When: Wind >= {_windThresholdText} m/s";
    public string WindHwrtHeader => $"HWRT ({_hwrtEligibleCount}):";
    public string WindStdHeader => $"Std ({_stdEligibleCount}):";
    public bool WindEnabled { get => _windEnabled; private set => SetProperty(ref _windEnabled, value); }
    public string WindThresholdText { get => _windThresholdText; set => SetProperty(ref _windThresholdText, value); }

    public PitchAlgorithmSpec? SelectedWindPitch
    {
        get => _selectedWindPitch;
        set
        {
            if (SetProperty(ref _selectedWindPitch, value) && !_suppressPitchDispatch && value is not null)
            {
                SendProgramUpdate("WIND", new() { ["pitchAlgorithm"] = value.Algorithm.ToString() });
            }
        }
    }

    public string ScheduleStatusText => !_scheduleEnabled ? "DISABLED" : (_activeProgram == FleetAutomationProgramId.SCHEDULE ? "ACTIVE" : "STANDBY");
    public Brush ScheduleStatusBrush => !_scheduleEnabled
        ? ScadaThemeManager.CurrentPalette.TextMuted
        : (_activeProgram == FleetAutomationProgramId.SCHEDULE ? ScadaThemeManager.CurrentPalette.AccentSteel : ScadaThemeManager.CurrentPalette.TextMuted);
    public string ScheduleTriggerText => $"Triggers When: {FleetAutomationState.FormatMinuteOfDay(_scheduleStartMin)} to {FleetAutomationState.FormatMinuteOfDay(_scheduleEndMin)}";
    public bool ScheduleEnabled { get => _scheduleEnabled; private set => SetProperty(ref _scheduleEnabled, value); }
    public int ScheduleStartMin { get => _scheduleStartMin; private set => SetProperty(ref _scheduleStartMin, value); }
    public int ScheduleEndMin { get => _scheduleEndMin; private set => SetProperty(ref _scheduleEndMin, value); }
    public int CurrentMinuteOfDay { get => _currentMinuteOfDay; private set => SetProperty(ref _currentMinuteOfDay, value); }

    public string DefaultStatusText => _activeProgram == FleetAutomationProgramId.DEFAULT ? "ACTIVE" : "STANDBY";
    public Brush DefaultStatusBrush => _activeProgram == FleetAutomationProgramId.DEFAULT
        ? ScadaThemeManager.CurrentPalette.AccentNominal
        : ScadaThemeManager.CurrentPalette.TextMuted;

    public PitchAlgorithmSpec? SelectedDefaultPitch
    {
        get => _selectedDefaultPitch;
        set
        {
            if (SetProperty(ref _selectedDefaultPitch, value) && !_suppressPitchDispatch && value is not null)
            {
                SendProgramUpdate("DEFAULT", new() { ["pitchAlgorithm"] = value.Algorithm.ToString() });
            }
        }
    }

    // Active card left border accents
    public Brush WindCardBorderBrush => _activeProgram == FleetAutomationProgramId.WIND
        ? ScadaThemeManager.CurrentPalette.AccentSteel
        : ScadaThemeManager.CurrentPalette.BorderMajor;
    public Brush ScheduleCardBorderBrush => _activeProgram == FleetAutomationProgramId.SCHEDULE
        ? ScadaThemeManager.CurrentPalette.AccentSteel
        : ScadaThemeManager.CurrentPalette.BorderMajor;
    public Brush DefaultCardBorderBrush => _activeProgram == FleetAutomationProgramId.DEFAULT
        ? ScadaThemeManager.CurrentPalette.AccentNominal
        : ScadaThemeManager.CurrentPalette.BorderMajor;

    // Action button lifecycle states
    public ActionButtonLifecycleState WindEnableState => BoolSel(_windEnabled);
    public ActionButtonLifecycleState WindDisableState => BoolSel(!_windEnabled);
    public ActionButtonLifecycleState WindHwrtRideState => BoolSel(_windHwrtAction == FleetWindHwrtAction.RIDE_THROUGH);
    public ActionButtonLifecycleState WindHwrtParkState => BoolSel(_windHwrtAction == FleetWindHwrtAction.PARK);
    public ActionButtonLifecycleState WindStd70State => BoolSel(_windStdAction == FleetWindStdAction.DERATE_70);
    public ActionButtonLifecycleState WindStd50State => BoolSel(_windStdAction == FleetWindStdAction.DERATE_50);
    public ActionButtonLifecycleState WindStdParkState => BoolSel(_windStdAction == FleetWindStdAction.PARK);

    public ActionButtonLifecycleState ScheduleEnableState => BoolSel(_scheduleEnabled);
    public ActionButtonLifecycleState ScheduleDisableState => BoolSel(!_scheduleEnabled);
    public ActionButtonLifecycleState ScheduleLowNoiseState => BoolSel(_scheduleAcoustic == FleetAcousticMode.LOW_NOISE);
    public ActionButtonLifecycleState ScheduleStandardState => BoolSel(_scheduleAcoustic == FleetAcousticMode.STANDARD);
    public ActionButtonLifecycleState SchedulePwr100State => BoolSel(_schedulePowerPct == 100);
    public ActionButtonLifecycleState SchedulePwr85State => BoolSel(_schedulePowerPct == 85);
    public ActionButtonLifecycleState SchedulePwr70State => BoolSel(_schedulePowerPct == 70);
    public ActionButtonLifecycleState SchedulePwr0State => BoolSel(_schedulePowerPct == 0);
    public ActionButtonLifecycleState ScheduleBatOnState => BoolSel(_scheduleBatSmart);
    public ActionButtonLifecycleState ScheduleBatOffState => BoolSel(!_scheduleBatSmart);

    public ActionButtonLifecycleState DefaultRunState => BoolSel(_defaultPosture == FleetDefaultRunPosture.RUN);
    public ActionButtonLifecycleState DefaultParkState => BoolSel(_defaultPosture == FleetDefaultRunPosture.PARKED);
    public ActionButtonLifecycleState DefaultPwr50State => BoolSel(_defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 50);
    public ActionButtonLifecycleState DefaultPwr70State => BoolSel(_defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 70);
    public ActionButtonLifecycleState DefaultPwr85State => BoolSel(_defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 85);
    public ActionButtonLifecycleState DefaultPwr100State => BoolSel(_defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 100);
    public ActionButtonLifecycleState DefaultPwr105State => BoolSel(_defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 105);
    public ActionButtonLifecycleState DefaultHwrtStdState => BoolSel(_defaultHighWindMode == HighWindOperationMode.STANDARD_CUTOUT);
    public ActionButtonLifecycleState DefaultHwrtOnState => BoolSel(_defaultHighWindMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH);
    public ActionButtonLifecycleState DefaultAcStdState => BoolSel(_defaultAcoustic == FleetAcousticMode.STANDARD);
    public ActionButtonLifecycleState DefaultAcLowState => BoolSel(_defaultAcoustic == FleetAcousticMode.LOW_NOISE);
    public ActionButtonLifecycleState DefaultBatOffState => BoolSel(!_defaultBatSmart);
    public ActionButtonLifecycleState DefaultBatOnState => BoolSel(_defaultBatSmart);

    // Status & History tabs
    public string StatusTabHeader => $"Fleet Status ({_totalUnitCount})";
    public string FilterAllLabel => $"All ({_totalUnitCount})";
    public string FilterExceptionsLabel => $"Exceptions ({_exceptionCount})";
    public string FilterLocalLabel => $"Local ({_localCount})";
    public ActionButtonLifecycleState FilterAllState => BoolSel(_statusFilter == "ALL");
    public ActionButtonLifecycleState FilterExceptionsState => BoolSel(_statusFilter == "EXCEPTIONS");
    public ActionButtonLifecycleState FilterLocalState => BoolSel(_statusFilter == "LOCAL");
    public bool CanReturnAllEligible => _eligibleLocalCount > 0;
    public string ReturnEligibleToolTip => _eligibleLocalCount > 0
        ? $"Return {_eligibleLocalCount} healthy Local unit{(_eligibleLocalCount == 1 ? string.Empty : "s")} to Remote / Fleet."
        : "All healthy units are already in Remote / Fleet.";

    public string StatusSearchText
    {
        get => _statusSearchText;
        set
        {
            if (SetProperty(ref _statusSearchText, value))
            {
                RebuildStatusRows();
            }
        }
    }

    public ActionButtonLifecycleState HistAllState => BoolSel(_historyFilter == "ALL");
    public ActionButtonLifecycleState HistTriggersState => BoolSel(_historyFilter == "TRIGGERS");
    public ActionButtonLifecycleState HistEditsState => BoolSel(_historyFilter == "EDITS");
    public ActionButtonLifecycleState HistUnitsState => BoolSel(_historyFilter == "UNITS");
    public string HistoryCountDisplay => $"Showing {FilteredHistoryRows.Count} of {_lastSnapshot?.TurbineFleet.SafeFleetAutomation.SafeHistory.Count ?? 0}";

    private static ActionButtonLifecycleState BoolSel(bool selected) =>
        selected ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;

    private static string ParseBoolToken(object? p) =>
        bool.TryParse(p?.ToString(), out bool b) && b ? "true" : "false";

    public void CommitScheduleWindow(int startMinuteOfDay, int endMinuteOfDay)
    {
        SendProgramUpdate("SCHEDULE", new()
        {
            ["startMinuteOfDay"] = startMinuteOfDay.ToString(CultureInfo.InvariantCulture),
            ["endMinuteOfDay"] = endMinuteOfDay.ToString(CultureInfo.InvariantCulture)
        });
    }

    public void OpenUnitDetail(string turbineId)
    {
        if (!string.IsNullOrWhiteSpace(turbineId))
        {
            OpenTurbineDetailRequested?.Invoke(turbineId);
        }
    }

    public void RefreshTheme()
    {
        if (_lastSnapshot is not null)
        {
            ApplySnapshot(_lastSnapshot);
        }
    }

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        var auto = snapshot.TurbineFleet.SafeFleetAutomation;
        var wx = snapshot.WeatherSite;
        var turbines = snapshot.TurbineFleet.Turbines;
        var pal = ScadaThemeManager.CurrentPalette;

        _activeProgram = auto.ActiveProgram;
        _totalUnitCount = turbines.Count;
        _remoteApplyingCount = 0;
        _remoteBlockedCount = 0;
        _exceptionCount = 0;
        _localCount = 0;
        _eligibleLocalCount = 0;
        _hwrtEligibleCount = 0;
        _stdEligibleCount = 0;

        foreach (var u in turbines)
        {
            bool blocked = IsUnitNonCommandable(u);
            if (blocked) _exceptionCount++;
            if (u.RemoteFleetControl)
            {
                if (blocked) _remoteBlockedCount++;
                else
                {
                    _remoteApplyingCount++;
                    var caps = ResolveCapabilities(u);
                    if (caps.HighWindRideThroughSupported) _hwrtEligibleCount++;
                    else _stdEligibleCount++;
                }
            }
            else
            {
                _localCount++;
                if (!blocked) _eligibleLocalCount++;
            }
        }

        WindEnabled = auto.Wind.Enabled;
        if (Math.Abs(auto.Wind.ThresholdMps - (double.TryParse(_windThresholdText, NumberStyles.Float, CultureInfo.InvariantCulture, out double curTh) ? curTh : -1)) > 0.01)
        {
            _windThresholdText = auto.Wind.ThresholdMps.ToString("F1", CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(WindThresholdText));
        }
        _windHwrtAction = auto.Wind.HwrtAction;
        _windStdAction = auto.Wind.StdAction;

        ScheduleEnabled = auto.Schedule.Enabled;
        ScheduleStartMin = auto.Schedule.StartMinuteOfDay;
        ScheduleEndMin = auto.Schedule.EndMinuteOfDay;
        CurrentMinuteOfDay = wx.MinuteOfDay;
        _scheduleAcoustic = auto.Schedule.AcousticMode;
        _schedulePowerPct = auto.Schedule.PowerLimitPct;
        _scheduleBatSmart = auto.Schedule.BatSmartCurtailment;

        _defaultPosture = auto.DefaultProgram.RunPosture;
        _defaultPowerPct = auto.DefaultProgram.PowerLimitPct;
        _defaultHighWindMode = auto.DefaultProgram.HighWindMode;
        _defaultAcoustic = auto.DefaultProgram.AcousticMode;
        _defaultBatSmart = auto.DefaultProgram.BatSmartCurtailment;

        _suppressPitchDispatch = true;
        try
        {
            var wp = AvailablePitchAlgorithms.FirstOrDefault(s => s.Algorithm == auto.Wind.PitchAlgorithm) ?? AvailablePitchAlgorithms[0];
            if (!ReferenceEquals(_selectedWindPitch, wp)) { _selectedWindPitch = wp; OnPropertyChanged(nameof(SelectedWindPitch)); }
            var dp = AvailablePitchAlgorithms.FirstOrDefault(s => s.Algorithm == auto.DefaultProgram.PitchAlgorithm) ?? AvailablePitchAlgorithms[0];
            if (!ReferenceEquals(_selectedDefaultPitch, dp)) { _selectedDefaultPitch = dp; OnPropertyChanged(nameof(SelectedDefaultPitch)); }
        }
        finally
        {
            _suppressPitchDispatch = false;
        }

        string activeName = FleetAutomationState.FormatProgramDisplayName(_activeProgram);
        StatusBadgeText = activeName.ToUpperInvariant();
        StatusAccentBrush = _activeProgram == FleetAutomationProgramId.DEFAULT ? pal.AccentNominal : pal.AccentSteel;
        StatusBadgeBgBrush = _activeProgram == FleetAutomationProgramId.DEFAULT ? pal.AccentNomBg : pal.AccentSteelBg;

        string timeStr = FleetAutomationState.FormatMinuteOfDay(wx.MinuteOfDay);
        Subtitle = $"{_totalUnitCount} Turbines  |  {_remoteApplyingCount} Applying Remote  |  {_exceptionCount} Exceptions  |  {_localCount} Local  |  Wind {wx.FreeStreamWindSpeedMps:F1} m/s  |  Ambient {wx.AmbientTempC:F1} °C  |  {timeStr}";
        StatusMessageText = $"Running Program: {activeName} ({_remoteApplyingCount} applying, {_exceptionCount} exceptions, {_localCount} Local).\n{_hwrtEligibleCount} HWRT-capable, {_stdEligibleCount} standard cut-out  |  Wind {wx.FreeStreamWindSpeedMps:F1} m/s  |  Plant Time {timeStr}";

        RaiseAllProgramProperties();
        RaiseStatusFilterProperties();
        RebuildStatusRows();
        RebuildHistoryRows();
    }

    private void RebuildStatusRows()
    {
        FilteredStatusRows.Clear();
        if (_lastSnapshot is null) return;

        var auto = _lastSnapshot.TurbineFleet.SafeFleetAutomation;
        var pal = ScadaThemeManager.CurrentPalette;
        string q = (_statusSearchText ?? string.Empty).Trim();

        foreach (var u in _lastSnapshot.TurbineFleet.Turbines)
        {
            bool blocked = IsUnitNonCommandable(u);
            if (_statusFilter == "EXCEPTIONS" && !blocked) continue;
            if (_statusFilter == "LOCAL" && u.RemoteFleetControl) continue;

            string modelName = _turbineModels.TryGetValue(u.ModelId, out var preset) ? preset.DisplayName : u.ModelId;
            if (q.Length > 0
                && !u.TurbineId.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !modelName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (stateText, stateBrush, noteText, noteBrush) = DescribeUnitState(u, auto, pal);
            string targetText = blocked
                ? (u.PlcHeartbeatOk ? $"{stateText} (held)" : "Telemetry masked (---)")
                : FormatUnitTarget(u, auto);

            string unitId = u.TurbineId;
            bool nextRemote = !u.RemoteFleetControl;
            FilteredStatusRows.Add(new FleetAutomationStatusRow
            {
                TurbineId = unitId,
                ModelName = modelName,
                ModeDisplay = u.RemoteFleetControl ? "Remote / Fleet" : "Local",
                ModeBrush = u.RemoteFleetControl ? pal.AccentSteel : pal.TextSecondary,
                StateDisplay = stateText,
                StateBrush = stateBrush,
                EffectiveTargetDisplay = targetText,
                CommandabilityNote = noteText,
                NoteBrush = noteBrush,
                IsNonCommandable = blocked,
                IsRemoteFleet = u.RemoteFleetControl,
                ToggleModeCommand = new RelayCommand(_ => ExecuteSetUnitRemote(unitId, nextRemote), _ => !blocked)
            });
        }
    }

    private void RebuildHistoryRows()
    {
        FilteredHistoryRows.Clear();
        if (_lastSnapshot is null)
        {
            OnPropertyChanged(nameof(HistoryCountDisplay));
            return;
        }

        var pal = ScadaThemeManager.CurrentPalette;
        foreach (var entry in _lastSnapshot.TurbineFleet.SafeFleetAutomation.SafeHistory)
        {
            if (_historyFilter == "TRIGGERS" && entry.Category != FleetAutomationHistoryCategory.TRIGGERS) continue;
            if (_historyFilter == "EDITS" && entry.Category != FleetAutomationHistoryCategory.EDITS) continue;
            if (_historyFilter == "UNITS" && entry.Category != FleetAutomationHistoryCategory.UNITS) continue;

            Brush evtBrush = entry.Category switch
            {
                FleetAutomationHistoryCategory.TRIGGERS => pal.AccentSteel,
                FleetAutomationHistoryCategory.UNITS => pal.AccentNominal,
                _ => pal.TextSecondary
            };
            if (entry.EventLabel.Contains("Disabled", StringComparison.OrdinalIgnoreCase))
            {
                evtBrush = pal.TextMuted;
            }

            FilteredHistoryRows.Add(new FleetAutomationHistoryRow
            {
                TimeDisplay = $"Day {entry.DayNumber} {FleetAutomationState.FormatMinuteOfDay(entry.MinuteOfDay)}:00",
                EventLabel = entry.EventLabel,
                EventBrush = evtBrush,
                Target = entry.Target,
                Details = entry.Details,
                Category = entry.Category
            });
        }
        OnPropertyChanged(nameof(HistoryCountDisplay));
    }

    private static bool IsUnitNonCommandable(TurbineUnitState u) =>
        TurbineLockoutPolicy.HasLoto(u.LockoutReasons)
        || TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(u.LockoutReasons)
        || TurbineLockoutPolicy.HasHardwareFaultLockout(u.LockoutReasons)
        || (u.LockoutReasons & TurbineLockoutPolicy.SoftResettableTripMask) != 0
        || u.BearingOverridableTripActive
        || !u.PlcHeartbeatOk
        || u.OperationalState == TurbineOperationalState.FAULT_TRIP
        || u.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;

    private static (string StateText, Brush StateBrush, string NoteText, Brush NoteBrush) DescribeUnitState(
        TurbineUnitState u,
        FleetAutomationState auto,
        ScadaThemePalette pal)
    {
        if (!u.PlcHeartbeatOk)
            return ("COMMS LOSS", pal.AccentWarn, "COMMS LOSS: command not received", pal.AccentWarn);
        if (u.EmergencyStopLockout)
            return ("E-STOP", pal.AccentCrit, "E-STOP: safety chain open", pal.AccentWarn);
        if (u.LotoLocked || u.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE)
            return ("LOTO ON", pal.AccentLoto, "LOTO ON: isolated", pal.AccentWarn);
        if (u.CatastrophicFailure || u.NacelleFireActive || u.SecurityIntrusionLockout
            || TurbineLockoutPolicy.HasHardwareFaultLockout(u.LockoutReasons)
            || u.OperationalState == TurbineOperationalState.FAULT_TRIP)
            return ("FAULT", pal.AccentCrit, "FAULT: remote commands inhibited", pal.AccentWarn);
        if (u.ParkedByOperator)
            return ("PARKED", pal.TextSecondary, u.RemoteFleetControl ? string.Empty : "Local manual park", pal.TextMuted);
        if (!u.BreakerClosed)
            return ("OFFLINE", pal.AccentLoto, "OFFLINE: 52-WTG breaker open", pal.AccentWarn);
        return ("ONLINE", pal.AccentNominal, string.Empty, pal.TextMuted);
    }

    private string FormatUnitTarget(TurbineUnitState u, FleetAutomationState auto)
    {
        var caps = ResolveCapabilities(u);
        string pwr = u.ParkedByOperator ? "PARKED" : $"{u.DerateCapPct:F0}%";
        var parts = new List<string>(4) { pwr };
        if (caps.HighWindRideThroughSupported && u.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH)
        {
            parts.Add("HWRT");
        }
        if (u.SafeEnvironmentalOverrides.NightLowNoiseEnabled)
        {
            parts.Add("Low-Noise");
        }
        if (u.SafeEnvironmentalOverrides.BatCurtailmentOverride == ComplianceOverrideSetting.FORCE_ON)
        {
            parts.Add("Bat Smart");
        }
        string summary = string.Join(" • ", parts);
        return u.RemoteFleetControl
            ? $"{FleetAutomationState.FormatProgramDisplayName(auto.ActiveProgram)}: {summary}"
            : $"Local: {summary}";
    }

    private TurbineModelCapabilities ResolveCapabilities(TurbineUnitState unit) =>
        _turbineModels.TryGetValue(unit.ModelId, out var preset)
            ? preset.EffectiveCapabilities.WithInstalledRetrofits(unit.InstalledRetrofits)
            : TurbineModelCapabilities.DefaultFor(unit.Archetype).WithInstalledRetrofits(unit.InstalledRetrofits);

    private void ApplyWindThreshold()
    {
        if (double.TryParse(_windThresholdText, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
        {
            double clamped = Math.Round(Math.Clamp(val, 10.0, 35.0), 1);
            _windThresholdText = clamped.ToString("F1", CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(WindThresholdText));
            SendProgramUpdate("WIND", new() { ["thresholdMps"] = clamped.ToString("F1", CultureInfo.InvariantCulture) });
        }
    }

    private void SendProgramUpdate(string program, Dictionary<string, string> fields)
    {
        fields["program"] = program;
        var snap = _session.CurrentSnapshot;
        _session.SubmitAction(new CommandEnvelope(
            CommandId: $"fauto-upd-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            Payload: fields));
    }

    private void ExecuteSetUnitRemote(string turbineId, bool enableRemote)
    {
        var snap = _session.CurrentSnapshot;
        _session.SubmitAction(new CommandEnvelope(
            CommandId: $"fauto-rm-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            CommandType: CommandType.SET_TURBINE_REMOTE_CONTROL,
            Payload: new Dictionary<string, string> { ["enabled"] = enableRemote ? "true" : "false" }));
    }

    private void ExecuteReturnAllEligible()
    {
        var snap = _session.CurrentSnapshot;
        _session.SubmitAction(new CommandEnvelope(
            CommandId: $"fauto-ret-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.SET_TURBINE_REMOTE_CONTROL,
            Payload: new Dictionary<string, string> { ["returnAllEligible"] = "true" }));
    }

    private static IReadOnlyDictionary<string, TurbineModelPreset> LoadTurbineModelsSafe(string mapId)
    {
        try
        {
            return MapCatalogAdapter.LoadMapBundle(mapId).TurbineModels;
        }
        catch
        {
            return new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void RaiseAllProgramProperties()
    {
        OnPropertyChanged(nameof(WindStatusText));
        OnPropertyChanged(nameof(WindStatusBrush));
        OnPropertyChanged(nameof(WindTriggerText));
        OnPropertyChanged(nameof(WindHwrtHeader));
        OnPropertyChanged(nameof(WindStdHeader));
        OnPropertyChanged(nameof(WindCardBorderBrush));
        OnPropertyChanged(nameof(WindEnableState));
        OnPropertyChanged(nameof(WindDisableState));
        OnPropertyChanged(nameof(WindHwrtRideState));
        OnPropertyChanged(nameof(WindHwrtParkState));
        OnPropertyChanged(nameof(WindStd70State));
        OnPropertyChanged(nameof(WindStd50State));
        OnPropertyChanged(nameof(WindStdParkState));

        OnPropertyChanged(nameof(ScheduleStatusText));
        OnPropertyChanged(nameof(ScheduleStatusBrush));
        OnPropertyChanged(nameof(ScheduleTriggerText));
        OnPropertyChanged(nameof(ScheduleCardBorderBrush));
        OnPropertyChanged(nameof(ScheduleEnableState));
        OnPropertyChanged(nameof(ScheduleDisableState));
        OnPropertyChanged(nameof(ScheduleLowNoiseState));
        OnPropertyChanged(nameof(ScheduleStandardState));
        OnPropertyChanged(nameof(SchedulePwr100State));
        OnPropertyChanged(nameof(SchedulePwr85State));
        OnPropertyChanged(nameof(SchedulePwr70State));
        OnPropertyChanged(nameof(SchedulePwr0State));
        OnPropertyChanged(nameof(ScheduleBatOnState));
        OnPropertyChanged(nameof(ScheduleBatOffState));

        OnPropertyChanged(nameof(DefaultStatusText));
        OnPropertyChanged(nameof(DefaultStatusBrush));
        OnPropertyChanged(nameof(DefaultCardBorderBrush));
        OnPropertyChanged(nameof(DefaultRunState));
        OnPropertyChanged(nameof(DefaultParkState));
        OnPropertyChanged(nameof(DefaultPwr50State));
        OnPropertyChanged(nameof(DefaultPwr70State));
        OnPropertyChanged(nameof(DefaultPwr85State));
        OnPropertyChanged(nameof(DefaultPwr100State));
        OnPropertyChanged(nameof(DefaultPwr105State));
        OnPropertyChanged(nameof(DefaultHwrtStdState));
        OnPropertyChanged(nameof(DefaultHwrtOnState));
        OnPropertyChanged(nameof(DefaultAcStdState));
        OnPropertyChanged(nameof(DefaultAcLowState));
        OnPropertyChanged(nameof(DefaultBatOffState));
        OnPropertyChanged(nameof(DefaultBatOnState));
    }

    private void RaiseStatusFilterProperties()
    {
        OnPropertyChanged(nameof(StatusTabHeader));
        OnPropertyChanged(nameof(FilterAllLabel));
        OnPropertyChanged(nameof(FilterExceptionsLabel));
        OnPropertyChanged(nameof(FilterLocalLabel));
        OnPropertyChanged(nameof(FilterAllState));
        OnPropertyChanged(nameof(FilterExceptionsState));
        OnPropertyChanged(nameof(FilterLocalState));
        OnPropertyChanged(nameof(CanReturnAllEligible));
        OnPropertyChanged(nameof(ReturnEligibleToolTip));
        ReturnEligibleToRemoteCommand.RaiseCanExecuteChanged();
    }

    private void RaiseHistoryFilterProperties()
    {
        OnPropertyChanged(nameof(HistAllState));
        OnPropertyChanged(nameof(HistTriggersState));
        OnPropertyChanged(nameof(HistEditsState));
        OnPropertyChanged(nameof(HistUnitsState));
    }
}
