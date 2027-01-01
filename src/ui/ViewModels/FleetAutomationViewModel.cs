using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record FleetAutomationConfirmRequest(
    string DialogTitle,
    string TargetLine,
    string ImpactSummary,
    bool IsHighRisk = true);

public sealed class FleetAutomationStatusRow : ObservableBase
{
    private readonly Action<string, bool> _toggleCallback;
    private string _modelName = string.Empty;
    private string _modeDisplay = string.Empty;
    private Brush _modeBrush = Brushes.Gray;
    private string _stateDisplay = string.Empty;
    private Brush _stateBrush = Brushes.Gray;
    private string _effectiveTargetDisplay = string.Empty;
    private string _commandabilityNote = string.Empty;
    private Brush _noteBrush = Brushes.Gray;
    private bool _isNonCommandable;
    private bool _isRemoteFleet;
    private string _actionBtnTag = "ACTION_BTN:TURBINE:REMOTE_CONTROL:REMOTE";
    private ActionButtonLifecycleState _actionBtnState = ActionButtonLifecycleState.IDLE;

    public FleetAutomationStatusRow(string turbineId, Action<string, bool> toggleCallback)
    {
        TurbineId = turbineId;
        _toggleCallback = toggleCallback;
        ToggleModeCommand = new RelayCommand(_ => _toggleCallback(TurbineId, !_isRemoteFleet), _ => !_isNonCommandable);
    }

    public string TurbineId { get; }
    public string ModelName { get => _modelName; private set => SetProperty(ref _modelName, value); }
    public string ModeDisplay { get => _modeDisplay; private set => SetProperty(ref _modeDisplay, value); }
    public Brush ModeBrush { get => _modeBrush; private set => SetProperty(ref _modeBrush, value); }
    public string StateDisplay
    {
        get => _stateDisplay;
        private set
        {
            if (SetProperty(ref _stateDisplay, value))
            {
                OnPropertyChanged(nameof(ActionToolTip));
            }
        }
    }
    public Brush StateBrush { get => _stateBrush; private set => SetProperty(ref _stateBrush, value); }
    public string EffectiveTargetDisplay { get => _effectiveTargetDisplay; private set => SetProperty(ref _effectiveTargetDisplay, value); }
    public string CommandabilityNote { get => _commandabilityNote; private set => SetProperty(ref _commandabilityNote, value); }
    public Brush NoteBrush { get => _noteBrush; private set => SetProperty(ref _noteBrush, value); }
    public bool IsNonCommandable
    {
        get => _isNonCommandable;
        private set
        {
            if (SetProperty(ref _isNonCommandable, value))
            {
                OnPropertyChanged(nameof(CanToggleMode));
                OnPropertyChanged(nameof(ActionToolTip));
                ToggleModeCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public bool IsRemoteFleet
    {
        get => _isRemoteFleet;
        private set
        {
            if (SetProperty(ref _isRemoteFleet, value))
            {
                OnPropertyChanged(nameof(ActionLabel));
                OnPropertyChanged(nameof(ActionToolTip));
            }
        }
    }
    public bool CanToggleMode => !IsNonCommandable;
    public string ActionLabel => IsRemoteFleet ? "Set Local" : "Set Remote / Fleet";
    public string ActionBtnTag { get => _actionBtnTag; private set => SetProperty(ref _actionBtnTag, value); }
    public ActionButtonLifecycleState ActionBtnState { get => _actionBtnState; private set => SetProperty(ref _actionBtnState, value); }
    public string ActionToolTip => IsNonCommandable
        ? $"Cannot switch mode while {StateDisplay} is active."
        : (IsRemoteFleet
            ? "Switch to Local (bumpless transfer preserves current active setpoints)."
            : "Return unit to Remote / Fleet active program.");
    public RelayCommand ToggleModeCommand { get; }

    public void UpdateFrom(
        string modelName,
        string modeDisplay,
        Brush modeBrush,
        string stateDisplay,
        Brush stateBrush,
        string effectiveTargetDisplay,
        string commandabilityNote,
        Brush noteBrush,
        bool isNonCommandable,
        bool isRemoteFleet,
        string actionBtnTag,
        ActionButtonLifecycleState actionBtnState)
    {
        ModelName = modelName;
        ModeDisplay = modeDisplay;
        ModeBrush = modeBrush;
        StateDisplay = stateDisplay;
        StateBrush = stateBrush;
        EffectiveTargetDisplay = effectiveTargetDisplay;
        CommandabilityNote = commandabilityNote;
        NoteBrush = noteBrush;
        IsNonCommandable = isNonCommandable;
        IsRemoteFleet = isRemoteFleet;
        ActionBtnTag = actionBtnTag;
        ActionBtnState = actionBtnState;
    }
}

public sealed record FleetAutomationHistoryRow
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
/// Enforces modal confirmation for immediate fleet-wide changes and canonical Rev 7 ACTION_BTN lifecycle.
/// </summary>
public sealed class FleetAutomationViewModel : ObservableBase, IDisposable
{
    private readonly ISimulationSessionHost _session;
    private readonly Dispatcher? _ownerDispatcher;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset> _turbineModels;
    private readonly HashSet<string> _pendingImmediateTransitionMutexes = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _isCleanedUp;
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
    private double _windThresholdMps = 22.0;
    private string _windThresholdText = "22.0";
    private FleetWindHwrtAction _windHwrtAction = FleetWindHwrtAction.RIDE_THROUGH;
    private FleetWindStdAction _windStdAction = FleetWindStdAction.DERATE_70;
    private PitchAlgorithmSpec? _selectedWindPitch;

    private bool _scheduleEnabled;
    private int _scheduleStartMin = 1320;
    private int _scheduleEndMin = 360;
    private int _currentMinuteOfDay = 360;
    private FleetAcousticMode _scheduleAcoustic = FleetAcousticMode.LOW_NOISE;
    private FleetAcousticMode? _targetScheduleAcoustic;
    private int _schedulePowerPct = 85;

    private FleetDefaultRunPosture _defaultPosture = FleetDefaultRunPosture.RUN;
    private int _defaultPowerPct = 100;
    private PitchAlgorithmSpec? _selectedDefaultPitch;
    private HighWindOperationMode _defaultHighWindMode = HighWindOperationMode.STANDARD_CUTOUT;
    private FleetAcousticMode _defaultAcoustic = FleetAcousticMode.STANDARD;
    private FleetAcousticMode? _targetDefaultAcoustic;

    private BladeHeaterMode _auxBladeHeaterMode = BladeHeaterMode.AUTO;
    private HvacRecirculationMode _auxHvacIntakeMode = HvacRecirculationMode.FRESH_AIR;
    private HvacCoolingMode _auxHvacCoolingMode = HvacCoolingMode.AUTO;
    private string _auxHeaterSummary = string.Empty;
    private string _auxHvacSummary = string.Empty;
    private bool _showShadowFlickerBands;
    private bool _residentialNoisePermitEnabled = true;

    private FleetAutomationProgramId _activeProgram = FleetAutomationProgramId.DEFAULT;
    private bool _manualOverrideHold;
    private bool _bumplessSuppressWind;
    private bool _bumplessSuppressSchedule;
    private bool _stationBlackout;
    private bool _plantEmergencyActive;
    private bool _anyRemoteSpinningDown;
    private bool _anyRemoteStarting;
    private bool _anyRemotePowerRamping;
    private bool _anyRemotePitchActuating;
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
    public IReadOnlyList<PitchAlgorithmSpec> AvailablePitchAlgorithms { get; } = PitchAlgorithmCatalog.All.ToList();

    public Action<string>? OpenTurbineDetailRequested { get; set; }
    public Func<FleetAutomationConfirmRequest, bool>? ConfirmFleetAction { get; set; }

    public RelayCommand SetWindEnabledCommand { get; }
    public RelayCommand ApplyWindThresholdCommand { get; }
    public RelayCommand SetWindHwrtActionCommand { get; }
    public RelayCommand SetWindStdActionCommand { get; }

    public RelayCommand SetScheduleEnabledCommand { get; }
    public RelayCommand SetScheduleAcousticCommand { get; }
    public RelayCommand SetSchedulePowerCommand { get; }

    public RelayCommand SetDefaultPostureCommand { get; }
    public RelayCommand SetDefaultPowerCommand { get; }
    public RelayCommand SetDefaultHighWindCommand { get; }
    public RelayCommand SetDefaultAcousticCommand { get; }
    public RelayCommand RunProgramCommand { get; }

    public RelayCommand SetAuxBladeHeaterCommand { get; }
    public RelayCommand SetAuxHvacIntakeCommand { get; }
    public RelayCommand SetAuxHvacCoolingCommand { get; }

    public RelayCommand SetStatusFilterCommand { get; }
    public RelayCommand ClearStatusSearchCommand { get; }
    public RelayCommand ReturnEligibleToRemoteCommand { get; }
    public RelayCommand SetHistoryFilterCommand { get; }

    public FleetAutomationViewModel(ISimulationSessionHost session)
    {
        _session = session;
        _turbineModels = MapCatalogAdapter.LoadTurbineModelsSafe(session.MapId);

        SetWindEnabledCommand = new RelayCommand(p => ExecuteSetWindEnabled(ParseBool(p)), _ => CanToggleWindEnabled);
        ApplyWindThresholdCommand = new RelayCommand(_ => ApplyWindThreshold(), _ => CanEditWindThreshold);
        SetWindHwrtActionCommand = new RelayCommand(p => ExecuteSetWindHwrtAction(p?.ToString() ?? "RIDE_THROUGH"), _ => CanEditWindHwrt);
        SetWindStdActionCommand = new RelayCommand(p => ExecuteSetWindStdAction(p?.ToString() ?? "DERATE_70"), _ => CanEditWindStd);

        SetScheduleEnabledCommand = new RelayCommand(p => ExecuteSetScheduleEnabled(ParseBool(p)), _ => CanToggleScheduleEnabled);
        SetScheduleAcousticCommand = new RelayCommand(p => ExecuteSetScheduleAcoustic(p?.ToString() ?? "LOW_NOISE"), _ => CanEditScheduleAcoustic);
        SetSchedulePowerCommand = new RelayCommand(p => ExecuteSetSchedulePower(p?.ToString() ?? "85"), _ => CanEditSchedulePower);

        SetDefaultPostureCommand = new RelayCommand(p => ExecuteSetDefaultPosture(p?.ToString() ?? "RUN"), _ => CanCommandDefaultPosture);
        SetDefaultPowerCommand = new RelayCommand(p => ExecuteSetDefaultPower(p?.ToString() ?? "100"), _ => CanCommandDefaultPower);
        SetDefaultHighWindCommand = new RelayCommand(p => ExecuteSetDefaultHighWind(p?.ToString() ?? "STANDARD_CUTOUT"), _ => CanCommandDefaultHighWind);
        SetDefaultAcousticCommand = new RelayCommand(p => ExecuteSetDefaultAcoustic(p?.ToString() ?? "STANDARD"), _ => CanCommandDefaultAcoustic);
        RunProgramCommand = new RelayCommand(_ => ExecuteRunProgram(), _ => CanRunProgram);

        SetAuxBladeHeaterCommand = new RelayCommand(p => ExecuteSetAuxBladeHeater(p?.ToString() ?? "AUTO"), _ => CanEditAuxBladeHeater);
        SetAuxHvacIntakeCommand = new RelayCommand(p => ExecuteSetAuxHvacIntake(p?.ToString() ?? "FRESH_AIR"), _ => CanEditAuxHvacIntake);
        SetAuxHvacCoolingCommand = new RelayCommand(p => ExecuteSetAuxHvacCooling(p?.ToString() ?? "AUTO"), _ => CanEditAuxHvacCooling);

        SetStatusFilterCommand = new RelayCommand(p =>
        {
            _statusFilter = (p?.ToString() ?? "ALL").ToUpperInvariant();
            RaiseStatusFilterProperties();
            RebuildStatusRows();
        });
        ClearStatusSearchCommand = new RelayCommand(_ => StatusSearchText = string.Empty);
        ReturnEligibleToRemoteCommand = new RelayCommand(_ => ExecuteReturnAllEligible(), _ => CanReturnAllEligible);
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

        _ownerDispatcher = UiDispatcher.CaptureOwner();
        _session.ActionButtons.StatesChanged += OnActionButtonStatesChanged;
        ApplySnapshot(session.CurrentSnapshot);
    }

    public void Dispose() => Cleanup();

    public void Cleanup()
    {
        _isCleanedUp = true;
        _session.ActionButtons.StatesChanged -= OnActionButtonStatesChanged;
    }

    private void OnActionButtonStatesChanged() =>
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            if (_isCleanedUp) return;
            PrunePendingImmediateTransitions();
            RaiseActionButtonStates();
            RaiseLockoutProperties();
            RebuildStatusRows();
        }, () => _isCleanedUp);

    public int SelectedTabIndex { get => _selectedTabIndex; set => SetProperty(ref _selectedTabIndex, value); }
    public string Subtitle { get => _subtitle; private set => SetProperty(ref _subtitle, value); }
    public string StatusBadgeText { get => _statusBadgeText; private set => SetProperty(ref _statusBadgeText, value); }
    public string StatusMessageText { get => _statusMessageText; private set => SetProperty(ref _statusMessageText, value); }
    public Brush StatusAccentBrush { get => _statusAccentBrush; private set => SetProperty(ref _statusAccentBrush, value); }
    public Brush StatusBadgeBgBrush { get => _statusBadgeBgBrush; private set => SetProperty(ref _statusBadgeBgBrush, value); }

    public bool ManualOverrideHold { get => _manualOverrideHold; private set => SetProperty(ref _manualOverrideHold, value); }
    public Visibility RunProgramButtonVisibility => _manualOverrideHold ? Visibility.Visible : Visibility.Collapsed;

    public string WindStatusText => !_windEnabled ? "DISABLED" : (_manualOverrideHold ? "HELD" : (_activeProgram == FleetAutomationProgramId.WIND ? "ACTIVE" : "STANDBY"));
    public Brush WindStatusBrush => !_windEnabled || _manualOverrideHold
        ? ScadaThemeManager.CurrentPalette.TextMuted
        : (_activeProgram == FleetAutomationProgramId.WIND ? ScadaThemeManager.CurrentPalette.AccentSteel : ScadaThemeManager.CurrentPalette.TextMuted);
    public string WindTriggerText => $"Triggers When: Wind >= {_windThresholdMps:F1} m/s";
    public string WindHwrtHeader => $"HWRT ({_hwrtEligibleCount}):";
    public string WindStdHeader => $"Std ({_stdEligibleCount}):";
    public bool WindEnabled { get => _windEnabled; private set => SetProperty(ref _windEnabled, value); }
    public string WindThresholdText { get => _windThresholdText; set => SetProperty(ref _windThresholdText, value); }

    public PitchAlgorithmSpec? SelectedWindPitch
    {
        get => _selectedWindPitch;
        set
        {
            if (_suppressPitchDispatch || value is null || ReferenceEquals(_selectedWindPitch, value)) return;
            if (!CanEditWindPitch)
            {
                RevertWindPitch(_selectedWindPitch);
                return;
            }
            var previous = _selectedWindPitch;
            bool causesImmediate = _windEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.WIND && _remoteApplyingCount > 0;
            if (causesImmediate)
            {
                if (!RequestConfirmation(
                    "CONFIRM FLEET WIND PITCH CHANGE",
                    $"WIND PROGRAM PITCH  ->  {value.DisplayName.ToUpperInvariant()}",
                    $"Immediately applies {value.DisplayName} to {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
                {
                    RevertWindPitch(previous);
                    return;
                }
            }
            SetProperty(ref _selectedWindPitch, value);
            SendProgramUpdate("WIND", new() { ["pitchAlgorithm"] = value.Algorithm.ToString() }, causesImmediate);
        }
    }

    public string ScheduleStatusText => !_scheduleEnabled ? "DISABLED" : (_manualOverrideHold ? "HELD" : (_activeProgram == FleetAutomationProgramId.SCHEDULE ? "ACTIVE" : "STANDBY"));
    public Brush ScheduleStatusBrush => !_scheduleEnabled || _manualOverrideHold
        ? ScadaThemeManager.CurrentPalette.TextMuted
        : (_activeProgram == FleetAutomationProgramId.SCHEDULE ? ScadaThemeManager.CurrentPalette.AccentSteel : ScadaThemeManager.CurrentPalette.TextMuted);
    public string ScheduleTriggerText => $"Triggers When: {FleetAutomationState.FormatMinuteOfDay(_scheduleStartMin)} to {FleetAutomationState.FormatMinuteOfDay(_scheduleEndMin)}";
    public bool ScheduleEnabled { get => _scheduleEnabled; private set => SetProperty(ref _scheduleEnabled, value); }
    public int ScheduleStartMin { get => _scheduleStartMin; private set => SetProperty(ref _scheduleStartMin, value); }
    public int ScheduleEndMin { get => _scheduleEndMin; private set => SetProperty(ref _scheduleEndMin, value); }
    public int CurrentMinuteOfDay { get => _currentMinuteOfDay; private set => SetProperty(ref _currentMinuteOfDay, value); }

    public string DefaultStatusText => _manualOverrideHold ? "OVERRIDE / HOLD" : (_activeProgram == FleetAutomationProgramId.DEFAULT ? "ACTIVE" : "STANDBY");
    public Brush DefaultStatusBrush => _manualOverrideHold
        ? ScadaThemeManager.CurrentPalette.AccentWarn
        : (_activeProgram == FleetAutomationProgramId.DEFAULT ? ScadaThemeManager.CurrentPalette.AccentNominal : ScadaThemeManager.CurrentPalette.TextMuted);

    public PitchAlgorithmSpec? SelectedDefaultPitch
    {
        get => _selectedDefaultPitch;
        set
        {
            if (_suppressPitchDispatch || value is null || ReferenceEquals(_selectedDefaultPitch, value)) return;
            if (!CanCommandDefaultPitch)
            {
                RevertDefaultPitch(_selectedDefaultPitch);
                return;
            }
            var previous = _selectedDefaultPitch;
            bool triggersHold = !_manualOverrideHold && _activeProgram != FleetAutomationProgramId.DEFAULT;
            bool causesImmediate = _remoteApplyingCount > 0 && (_manualOverrideHold || _activeProgram == FleetAutomationProgramId.DEFAULT || triggersHold);
            if (causesImmediate)
            {
                string holdNote = triggersHold ? " Sets OVERRIDE / HOLD until RUN PROGRAM is pressed." : string.Empty;
                string detail = _defaultPosture == FleetDefaultRunPosture.PARKED
                    ? $"Pre-stages {value.DisplayName} across {_remoteApplyingCount} parked Remote / Fleet turbine{Plural(_remoteApplyingCount)}.{holdNote}"
                    : $"Immediately applies {value.DisplayName} to {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}.{holdNote}";
                if (!RequestConfirmation(
                    "CONFIRM FLEET DEFAULT PITCH CHANGE",
                    $"DEFAULT PROGRAM PITCH  ->  {value.DisplayName.ToUpperInvariant()}",
                    detail))
                {
                    RevertDefaultPitch(previous);
                    return;
                }
            }
            SetProperty(ref _selectedDefaultPitch, value);
            SendProgramUpdate("DEFAULT", new() { ["pitchAlgorithm"] = value.Algorithm.ToString() }, causesImmediate);
        }
    }

    // Subtle 3px left active-program highlight strips (matching Rev 3 mockup, zero outer border clutter)
    public Visibility WindAccentVisibility => !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.WIND
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Brush WindAccentBrush => ScadaThemeManager.CurrentPalette.AccentSteel;

    public Visibility ScheduleAccentVisibility => !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.SCHEDULE
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Brush ScheduleAccentBrush => ScadaThemeManager.CurrentPalette.AccentSteel;

    public Visibility DefaultAccentVisibility => _manualOverrideHold || _activeProgram == FleetAutomationProgramId.DEFAULT
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Brush DefaultAccentBrush => _manualOverrideHold
        ? ScadaThemeManager.CurrentPalette.AccentWarnBar
        : ScadaThemeManager.CurrentPalette.AccentSteel;

    // Unified transition & mutual-exclusion interlock gates
    private bool IsMutexPending(string mutexKey) =>
        _session.ActionButtons.TryGetPendingByMutex(mutexKey, out _);

    private void PrunePendingImmediateTransitions() =>
        _pendingImmediateTransitionMutexes.RemoveWhere(k => !IsMutexPending(k));

    private bool IsImmediateTransitionCommandPending =>
        _pendingImmediateTransitionMutexes.Any(IsMutexPending);

    private bool IsRunProgramPending => IsMutexPending("PLANT:FLEET_AUTO:RUN_PROGRAM");
    private bool IsPostureCommandPending => IsMutexPending("PLANT:FLEET_AUTO:DEF_POSTURE");
    private bool IsAnyAcousticTransitioning => _targetDefaultAcoustic.HasValue || _targetScheduleAcoustic.HasValue;
    private bool IsFleetPostureTransitioning =>
        _anyRemoteSpinningDown
        || _anyRemoteStarting
        || IsPostureCommandPending
        || IsRunProgramPending
        || IsAnyAcousticTransitioning
        || IsImmediateTransitionCommandPending;
    private bool IsFleetPowerRamping => _anyRemotePowerRamping
        || IsMutexPending("PLANT:FLEET_AUTO:DEF_PWR")
        || IsMutexPending("PLANT:FLEET_AUTO:SCHED_PWR")
        || IsMutexPending("PLANT:FLEET_AUTO:WIND_STD")
        || IsMutexPending("PLANT:FLEET_AUTO:WIND_HWRT");
    private bool CanCommandFleet => !_stationBlackout && !_plantEmergencyActive && !IsFleetPostureTransitioning;

    public bool CanToggleWindEnabled => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:WIND_EN");
    public bool CanEditWindThreshold => _windEnabled && CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:WIND_THR");
    public bool CanEditWindHwrt => _windEnabled && CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:WIND_HWRT");
    public bool CanEditWindStd => _windEnabled && CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:WIND_STD");
    public bool CanEditWindPitch => _windEnabled && CanCommandFleet && !_anyRemotePitchActuating && !IsMutexPending("PLANT:FLEET_AUTO:WIND_PITCH");

    public bool CanToggleScheduleEnabled => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:SCHED_EN");
    public bool CanEditScheduleBar => _scheduleEnabled && CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:SCHED_WIN");
    public bool CanEditScheduleAcoustic => _scheduleEnabled && CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:SCHED_AC");
    public bool CanEditSchedulePower => _scheduleEnabled && CanCommandFleet && !IsFleetPowerRamping && !IsMutexPending("PLANT:FLEET_AUTO:SCHED_PWR");

    public bool CanCommandDefaultPosture => CanCommandFleet && !IsFleetPowerRamping;
    // Matches TurbineDetailWindow: allow pre-staging Default power limit while steady-state PARKED;
    // lock during active spin-down, spin-up, ramp, pending transition, blackout, or E-Stop.
    public bool CanCommandDefaultPower => CanCommandFleet && !IsFleetPowerRamping;
    public bool CanCommandDefaultPitch => CanCommandFleet && !_anyRemotePitchActuating && !IsMutexPending("PLANT:FLEET_AUTO:DEF_PITCH");
    public bool CanCommandDefaultHighWind => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:DEF_HW");
    public bool CanCommandDefaultAcoustic => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:DEF_AC");
    public bool CanRunProgram => _manualOverrideHold && CanCommandFleet && !IsFleetPowerRamping;

    public bool CanEditAuxBladeHeater => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:AUX_HEAT");
    public bool CanEditAuxHvacIntake => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:AUX_HVAC");
    public bool CanEditAuxHvacCooling => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:AUX_COOL");
    public bool ShowShadowFlickerBands
    {
        get => _showShadowFlickerBands;
        private set
        {
            if (SetProperty(ref _showShadowFlickerBands, value))
            {
                OnPropertyChanged(nameof(ShadowFlickerKeyVisibility));
            }
        }
    }
    public Visibility ShadowFlickerKeyVisibility => ShowShadowFlickerBands ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoisePermitExemptNoteVisibility => _residentialNoisePermitEnabled ? Visibility.Collapsed : Visibility.Visible;
    public string AuxHeaterSummary { get => _auxHeaterSummary; private set => SetProperty(ref _auxHeaterSummary, value); }
    public string AuxHvacSummary { get => _auxHvacSummary; private set => SetProperty(ref _auxHvacSummary, value); }

    public string FleetLockoutReasonToolTip =>
        _stationBlackout ? "Locked: station auxiliary bus de-energized (Station Blackout)."
        : (_plantEmergencyActive ? "Locked: plant emergency stop active."
        : (IsRunProgramPending ? "Locked: RUN PROGRAM transition in progress."
        : (IsImmediateTransitionCommandPending ? "Locked: fleet program transition in progress."
        : (IsAnyAcousticTransitioning ? "Locked: fleet acoustic mode transition in progress."
        : (IsFleetPostureTransitioning ? "Locked: fleet spin-down / spin-up transition in progress."
        : (IsFleetPowerRamping ? "Locked: fleet power limit ramp in progress." : string.Empty))))));

    public string DefaultPowerToolTip =>
        !CanCommandFleet ? FleetLockoutReasonToolTip
        : (IsFleetPowerRamping ? "Locked: fleet power limit ramp in progress."
        : (_defaultPosture == FleetDefaultRunPosture.PARKED ? "Pre-stage Default power limit while Parked (applied on next Spin-Up / Run)." : string.Empty));

    public string RunProgramToolTip =>
        !CanCommandFleet ? FleetLockoutReasonToolTip
        : (IsFleetPowerRamping ? "Locked: wait for active power ramp to finish before resuming automated programs."
        : "Clear Override / Hold (bumpless transfer: preserves current posture and waits for next Wind or Schedule transition).");

    public string PitchControlToolTip =>
        !CanCommandFleet ? FleetLockoutReasonToolTip
        : (_anyRemotePitchActuating ? "Locked: blade pitch profile actuation in progress." : string.Empty);

    private ActionButtonLifecycleState ResolveGroupStateful(string tag, string mutexKey, bool isSelectedOnSnapshot) =>
        _session.ResolveStateful(tag, null, isSelectedOnSnapshot && !IsMutexPending(mutexKey));

    private ActionButtonLifecycleState ResolveAcousticStateful(
        string tag,
        string mutexKey,
        FleetAcousticMode mode,
        FleetAcousticMode currentMode,
        FleetAcousticMode? targetMode)
    {
        if (targetMode.HasValue)
        {
            if (targetMode.Value == mode)
            {
                return _session.IsPaused
                    ? ActionButtonLifecycleState.QUEUED_PAUSED
                    : ActionButtonLifecycleState.EXECUTING;
            }
            return ActionButtonLifecycleState.IDLE;
        }
        return ResolveGroupStateful(tag, mutexKey, currentMode == mode);
    }

    private ActionButtonLifecycleState ResolveActivePowerStateful(
        string tag,
        string mutexKey,
        FleetAutomationProgramId ownerProgram,
        bool isTargetOnSnapshot)
    {
        bool rampActiveHere = _anyRemotePowerRamping && _activeProgram == ownerProgram;
        if (rampActiveHere && isTargetOnSnapshot)
        {
            return _session.IsPaused
                ? ActionButtonLifecycleState.QUEUED_PAUSED
                : ActionButtonLifecycleState.EXECUTING;
        }
        return _session.ResolveStateful(tag, null, !rampActiveHere && isTargetOnSnapshot && !IsMutexPending(mutexKey));
    }

    // Canonical Rev 7 ACTION_BTN lifecycle states (t = 0 ms tracker + engine-verified completion)
    public ActionButtonLifecycleState WindEnableState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_WIND_EN", "PLANT:FLEET_AUTO:WIND_EN", _windEnabled);
    public ActionButtonLifecycleState WindDisableState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_WIND_DIS", "PLANT:FLEET_AUTO:WIND_EN", !_windEnabled);
    public ActionButtonLifecycleState WindSetActionState => _session.ResolveOneShot("ACTION_BTN:FLEET:AUTO_WIND_SET", null);
    public ActionButtonLifecycleState WindHwrtRideState => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_WIND_HWRT", "PLANT:FLEET_AUTO:WIND_HWRT", FleetAutomationProgramId.WIND, _windHwrtAction == FleetWindHwrtAction.RIDE_THROUGH);
    public ActionButtonLifecycleState WindHwrtParkState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_WIND_HWRT_PARK", "PLANT:FLEET_AUTO:WIND_HWRT", _windHwrtAction == FleetWindHwrtAction.PARK);
    public ActionButtonLifecycleState WindStd70State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_WIND_STD70", "PLANT:FLEET_AUTO:WIND_STD", FleetAutomationProgramId.WIND, _windStdAction == FleetWindStdAction.DERATE_70);
    public ActionButtonLifecycleState WindStd50State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_WIND_STD50", "PLANT:FLEET_AUTO:WIND_STD", FleetAutomationProgramId.WIND, _windStdAction == FleetWindStdAction.DERATE_50);
    public ActionButtonLifecycleState WindStdParkState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_WIND_STD_PARK", "PLANT:FLEET_AUTO:WIND_STD", _windStdAction == FleetWindStdAction.PARK);

    public ActionButtonLifecycleState ScheduleEnableState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_SCHED_EN", "PLANT:FLEET_AUTO:SCHED_EN", _scheduleEnabled);
    public ActionButtonLifecycleState ScheduleDisableState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_SCHED_DIS", "PLANT:FLEET_AUTO:SCHED_EN", !_scheduleEnabled);
    public ActionButtonLifecycleState ScheduleLowNoiseState => ResolveAcousticStateful("ACTION_BTN:FLEET:AUTO_SCHED_LOW", "PLANT:FLEET_AUTO:SCHED_AC", FleetAcousticMode.LOW_NOISE, _scheduleAcoustic, _targetScheduleAcoustic);
    public ActionButtonLifecycleState ScheduleStandardState => ResolveAcousticStateful("ACTION_BTN:FLEET:AUTO_SCHED_STD", "PLANT:FLEET_AUTO:SCHED_AC", FleetAcousticMode.STANDARD, _scheduleAcoustic, _targetScheduleAcoustic);
    public ActionButtonLifecycleState SchedulePwr100State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_SCHED_100", "PLANT:FLEET_AUTO:SCHED_PWR", FleetAutomationProgramId.SCHEDULE, _schedulePowerPct == 100);
    public ActionButtonLifecycleState SchedulePwr85State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_SCHED_85", "PLANT:FLEET_AUTO:SCHED_PWR", FleetAutomationProgramId.SCHEDULE, _schedulePowerPct == 85);
    public ActionButtonLifecycleState SchedulePwr70State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_SCHED_70", "PLANT:FLEET_AUTO:SCHED_PWR", FleetAutomationProgramId.SCHEDULE, _schedulePowerPct == 70);
    public ActionButtonLifecycleState SchedulePwr0State => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_SCHED_PARK", "PLANT:FLEET_AUTO:SCHED_PWR", _schedulePowerPct == 0);

    public ActionButtonLifecycleState DefaultRunState
    {
        get
        {
            if (_anyRemoteStarting)
            {
                return _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
            }
            bool postureBusy = _anyRemoteSpinningDown || IsPostureCommandPending;
            return _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_RUN", null, !postureBusy && _defaultPosture == FleetDefaultRunPosture.RUN);
        }
    }

    public ActionButtonLifecycleState DefaultParkState
    {
        get
        {
            if (_anyRemoteSpinningDown)
            {
                return _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
            }
            bool postureBusy = _anyRemoteStarting || IsPostureCommandPending;
            return _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_PARK", null, !postureBusy && _defaultPosture == FleetDefaultRunPosture.PARKED);
        }
    }

    public ActionButtonLifecycleState DefaultPwr50State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_DEF_50", "PLANT:FLEET_AUTO:DEF_PWR", FleetAutomationProgramId.DEFAULT, _defaultPowerPct == 50);
    public ActionButtonLifecycleState DefaultPwr70State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_DEF_70", "PLANT:FLEET_AUTO:DEF_PWR", FleetAutomationProgramId.DEFAULT, _defaultPowerPct == 70);
    public ActionButtonLifecycleState DefaultPwr85State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_DEF_85", "PLANT:FLEET_AUTO:DEF_PWR", FleetAutomationProgramId.DEFAULT, _defaultPowerPct == 85);
    public ActionButtonLifecycleState DefaultPwr100State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_DEF_100", "PLANT:FLEET_AUTO:DEF_PWR", FleetAutomationProgramId.DEFAULT, _defaultPowerPct == 100);
    public ActionButtonLifecycleState DefaultPwr105State => ResolveActivePowerStateful("ACTION_BTN:FLEET:AUTO_DEF_105", "PLANT:FLEET_AUTO:DEF_PWR", FleetAutomationProgramId.DEFAULT, _defaultPowerPct == 105);
    public ActionButtonLifecycleState DefaultHwrtStdState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_DEF_HW_STD", "PLANT:FLEET_AUTO:DEF_HW", _defaultHighWindMode == HighWindOperationMode.STANDARD_CUTOUT);
    public ActionButtonLifecycleState DefaultHwrtOnState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_DEF_HW_ON", "PLANT:FLEET_AUTO:DEF_HW", _defaultHighWindMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH);
    public ActionButtonLifecycleState DefaultAcStdState => ResolveAcousticStateful("ACTION_BTN:FLEET:AUTO_DEF_AC_STD", "PLANT:FLEET_AUTO:DEF_AC", FleetAcousticMode.STANDARD, _defaultAcoustic, _targetDefaultAcoustic);
    public ActionButtonLifecycleState DefaultAcLowState => ResolveAcousticStateful("ACTION_BTN:FLEET:AUTO_DEF_AC_LOW", "PLANT:FLEET_AUTO:DEF_AC", FleetAcousticMode.LOW_NOISE, _defaultAcoustic, _targetDefaultAcoustic);
    public ActionButtonLifecycleState AuxHeatAutoState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_AUX_HEAT_AUTO", "PLANT:FLEET_AUTO:AUX_HEAT", _auxBladeHeaterMode == BladeHeaterMode.AUTO);
    public ActionButtonLifecycleState AuxHeatOnState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_AUX_HEAT_ON", "PLANT:FLEET_AUTO:AUX_HEAT", _auxBladeHeaterMode == BladeHeaterMode.MANUAL_ON);
    public ActionButtonLifecycleState AuxHeatOffState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_AUX_HEAT_OFF", "PLANT:FLEET_AUTO:AUX_HEAT", _auxBladeHeaterMode == BladeHeaterMode.OFF);
    public ActionButtonLifecycleState AuxHvacFreshState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_AUX_HVAC_FRESH", "PLANT:FLEET_AUTO:AUX_HVAC", _auxHvacIntakeMode == HvacRecirculationMode.FRESH_AIR);
    public ActionButtonLifecycleState AuxHvacRecircState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_AUX_HVAC_RECIRC", "PLANT:FLEET_AUTO:AUX_HVAC", _auxHvacIntakeMode == HvacRecirculationMode.SMOKE_RECIRC);
    public ActionButtonLifecycleState AuxCoolAutoState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_AUX_COOL_AUTO", "PLANT:FLEET_AUTO:AUX_COOL", _auxHvacCoolingMode == HvacCoolingMode.AUTO);
    public ActionButtonLifecycleState AuxCoolEcoState => ResolveGroupStateful("ACTION_BTN:FLEET:AUTO_AUX_COOL_ECO", "PLANT:FLEET_AUTO:AUX_COOL", _auxHvacCoolingMode == HvacCoolingMode.ECO_OFF);
    public ActionButtonLifecycleState RunProgramActionState => IsRunProgramPending
        ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
        : _session.ResolveOneShot("ACTION_BTN:FLEET:AUTO_RUN_PROGRAM", null);
    public ActionButtonLifecycleState ReturnAllEligibleActionState => _session.ResolveOneShot("ACTION_BTN:FLEET:REMOTE_RETURN_ALL", null);

    // Status & History tabs (client-side view filters; no ACTION_BTN tags)
    public string StatusTabHeader => $"Fleet Status ({_totalUnitCount})";
    public string FilterAllLabel => $"All ({_totalUnitCount})";
    public string FilterExceptionsLabel => $"Exceptions ({_exceptionCount})";
    public string FilterLocalLabel => $"Local ({_localCount})";
    public ActionButtonLifecycleState FilterAllState => _statusFilter == "ALL" ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FilterExceptionsState => _statusFilter == "EXCEPTIONS" ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FilterLocalState => _statusFilter == "LOCAL" ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
    public bool CanReturnAllEligible => _eligibleLocalCount > 0 && CanCommandFleet && !IsMutexPending("PLANT:FLEET_REMOTE_RETURN");
    public string ReturnEligibleToolTip =>
        !CanCommandFleet ? FleetLockoutReasonToolTip
        : (_eligibleLocalCount > 0
            ? $"Return {_eligibleLocalCount} healthy Local unit{Plural(_eligibleLocalCount)} to Remote / Fleet."
            : "All healthy units are already in Remote / Fleet.");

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

    public ActionButtonLifecycleState HistAllState => _historyFilter == "ALL" ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState HistTriggersState => _historyFilter == "TRIGGERS" ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState HistEditsState => _historyFilter == "EDITS" ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState HistUnitsState => _historyFilter == "UNITS" ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
    public string HistoryCountDisplay => $"Showing {FilteredHistoryRows.Count} of {_lastSnapshot?.TurbineFleet.SafeFleetAutomation.SafeHistory.Count ?? 0}";

    private static bool ParseBool(object? p) =>
        bool.TryParse(p?.ToString(), out bool b) && b;

    private static string Plural(int count) => count == 1 ? string.Empty : "s";

    private bool RequestConfirmation(string title, string targetLine, string impactSummary)
    {
        if (ConfirmFleetAction is null) return true;
        return ConfirmFleetAction(new FleetAutomationConfirmRequest(title, targetLine, impactSummary, IsHighRisk: true));
    }

    private bool ConfirmIfActiveDefaultChange(string title, string targetLine, string effectDescription, out bool causesImmediateTransition)
    {
        if (_remoteApplyingCount == 0)
        {
            causesImmediateTransition = false;
            return true;
        }
        bool triggersHold = !_manualOverrideHold && _activeProgram != FleetAutomationProgramId.DEFAULT;
        if (_manualOverrideHold || _activeProgram == FleetAutomationProgramId.DEFAULT || triggersHold)
        {
            causesImmediateTransition = true;
            string holdNote = triggersHold ? " Sets OVERRIDE / HOLD until RUN PROGRAM is pressed." : string.Empty;
            return RequestConfirmation(title, targetLine, $"{effectDescription}{holdNote}");
        }
        causesImmediateTransition = false;
        return true;
    }

    private void ExecuteSetWindEnabled(bool enabled)
    {
        if (enabled == _windEnabled) return;
        double liveWind = _lastSnapshot?.WeatherSite.FreeStreamWindSpeedMps ?? 0.0;
        bool causesImmediate = false;
        if (_remoteApplyingCount > 0 && !_manualOverrideHold)
        {
            if (enabled && liveWind >= _windThresholdMps)
            {
                causesImmediate = true;
                if (!RequestConfirmation(
                    "CONFIRM FLEET WIND PROGRAM ACTIVATION",
                    $"ENABLE WIND PROGRAM (>= {_windThresholdMps:F1} m/s)",
                    $"Live wind is {liveWind:F1} m/s. Enabling activates the Wind program immediately across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
                {
                    return;
                }
            }
            else if (!enabled && _activeProgram == FleetAutomationProgramId.WIND)
            {
                causesImmediate = true;
                if (!RequestConfirmation(
                    "CONFIRM FLEET WIND PROGRAM DISABLE",
                    "DISABLE ACTIVE WIND PROGRAM",
                    $"Wind is currently active across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}. Disabling transitions units immediately to Schedule or Default."))
                {
                    return;
                }
            }
        }
        SendProgramUpdate("WIND", new() { ["enabled"] = enabled ? "true" : "false" }, causesImmediate);
    }

    private void ApplyWindThreshold()
    {
        if (!double.TryParse(_windThresholdText, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
        {
            _windThresholdText = _windThresholdMps.ToString("F1", CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(WindThresholdText));
            return;
        }
        double clamped = Math.Round(Math.Clamp(val, 10.0, 35.0), 1);
        double liveWind = _lastSnapshot?.WeatherSite.FreeStreamWindSpeedMps ?? 0.0;
        if (Math.Abs(clamped - _windThresholdMps) < 0.05) return;

        bool causesImmediate = _windEnabled && !_manualOverrideHold && _remoteApplyingCount > 0 && _activeProgram != FleetAutomationProgramId.WIND && liveWind >= clamped;
        if (causesImmediate)
        {
            if (!RequestConfirmation(
                "CONFIRM FLEET WIND THRESHOLD",
                $"WIND THRESHOLD  ->  >= {clamped:F1} m/s",
                $"Live wind is {liveWind:F1} m/s. Lowering threshold triggers the Wind program immediately across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
            {
                _windThresholdText = _windThresholdMps.ToString("F1", CultureInfo.InvariantCulture);
                OnPropertyChanged(nameof(WindThresholdText));
                return;
            }
        }

        _windThresholdText = clamped.ToString("F1", CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(WindThresholdText));
        SendProgramUpdate("WIND", new() { ["thresholdMps"] = clamped.ToString("F1", CultureInfo.InvariantCulture) }, causesImmediate);
    }

    private void ExecuteSetWindHwrtAction(string raw)
    {
        if (!Enum.TryParse<FleetWindHwrtAction>(raw, true, out var nextAct) || nextAct == _windHwrtAction) return;
        bool causesImmediate = _windEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.WIND && _hwrtEligibleCount > 0;
        if (causesImmediate)
        {
            string label = nextAct == FleetWindHwrtAction.PARK ? "Spin-Down / Park" : "Ride-Through";
            if (!RequestConfirmation(
                "CONFIRM FLEET HWRT WIND ACTION",
                $"ACTIVE WIND (HWRT)  ->  {label.ToUpperInvariant()}",
                $"Immediately commands {label} on {_hwrtEligibleCount} HWRT-capable Remote / Fleet turbine{Plural(_hwrtEligibleCount)}."))
            {
                return;
            }
        }
        SendProgramUpdate("WIND", new() { ["hwrtAction"] = nextAct.ToString() }, causesImmediate);
    }

    private void ExecuteSetWindStdAction(string raw)
    {
        if (!Enum.TryParse<FleetWindStdAction>(raw, true, out var nextAct) || nextAct == _windStdAction) return;
        bool causesImmediate = _windEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.WIND && _stdEligibleCount > 0;
        if (causesImmediate)
        {
            string label = nextAct switch
            {
                FleetWindStdAction.PARK => "Spin-Down / Park",
                FleetWindStdAction.DERATE_50 => "50% Load-Shed",
                _ => "70% Load-Shed"
            };
            if (!RequestConfirmation(
                "CONFIRM FLEET HIGH-WIND ACTION",
                $"ACTIVE WIND (STANDARD)  ->  {label.ToUpperInvariant()}",
                $"Immediately commands {label} on {_stdEligibleCount} standard cut-out Remote / Fleet turbine{Plural(_stdEligibleCount)}."))
            {
                return;
            }
        }
        SendProgramUpdate("WIND", new() { ["stdAction"] = nextAct.ToString() }, causesImmediate);
    }

    private void ExecuteSetScheduleEnabled(bool enabled)
    {
        if (enabled == _scheduleEnabled) return;
        bool inWindowNow = FleetAutomationState.IsMinuteInWindow(_currentMinuteOfDay, _scheduleStartMin, _scheduleEndMin);
        bool causesImmediate = false;
        if (_remoteApplyingCount > 0 && !_manualOverrideHold)
        {
            if (enabled && inWindowNow && _activeProgram != FleetAutomationProgramId.WIND)
            {
                causesImmediate = true;
                if (!RequestConfirmation(
                    "CONFIRM FLEET SCHEDULE ACTIVATION",
                    $"ENABLE SCHEDULE ({FleetAutomationState.FormatMinuteOfDay(_scheduleStartMin)} to {FleetAutomationState.FormatMinuteOfDay(_scheduleEndMin)})",
                    $"Plant time is inside this window. Enabling activates Schedule immediately across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
                {
                    return;
                }
            }
            else if (!enabled && _activeProgram == FleetAutomationProgramId.SCHEDULE)
            {
                causesImmediate = true;
                if (!RequestConfirmation(
                    "CONFIRM FLEET SCHEDULE DISABLE",
                    "DISABLE ACTIVE SCHEDULE PROGRAM",
                    $"Schedule is currently active across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}. Disabling transitions units immediately to Default."))
                {
                    return;
                }
            }
        }
        SendProgramUpdate("SCHEDULE", new() { ["enabled"] = enabled ? "true" : "false" }, causesImmediate);
    }

    private void ExecuteSetScheduleAcoustic(string raw)
    {
        if (!Enum.TryParse<FleetAcousticMode>(raw, true, out var mode) || mode == _scheduleAcoustic) return;
        bool causesImmediate = _scheduleEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.SCHEDULE && _remoteApplyingCount > 0;
        if (causesImmediate)
        {
            string label = mode == FleetAcousticMode.LOW_NOISE ? "Low-Noise" : "Standard";
            if (!RequestConfirmation(
                "CONFIRM SCHEDULE ACOUSTIC CHANGE",
                $"ACTIVE SCHEDULE ACOUSTIC  ->  {label.ToUpperInvariant()}",
                $"Immediately applies {label} acoustic mode to {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
            {
                return;
            }
        }
        SendProgramUpdate("SCHEDULE", new() { ["acousticMode"] = mode.ToString() }, causesImmediate);
    }

    private void ExecuteSetSchedulePower(string raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct) || pct == _schedulePowerPct) return;
        bool causesImmediate = _scheduleEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.SCHEDULE && _remoteApplyingCount > 0;
        if (causesImmediate)
        {
            string label = pct <= 0 ? "Parked" : $"{pct}%";
            if (!RequestConfirmation(
                pct <= 0 ? "CONFIRM FLEET SCHEDULE SPIN-DOWN" : "CONFIRM SCHEDULE POWER LIMIT",
                $"ACTIVE SCHEDULE POWER  ->  {label.ToUpperInvariant()}",
                pct <= 0
                    ? $"Immediately begins aerodynamic spin-down and park on {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."
                    : $"Immediately sets active power limit to {pct}% across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
            {
                return;
            }
        }
        SendProgramUpdate("SCHEDULE", new() { ["powerLimitPct"] = pct.ToString(CultureInfo.InvariantCulture) }, causesImmediate);
    }

    private void ExecuteSetAuxBladeHeater(string raw)
    {
        if (!Enum.TryParse<BladeHeaterMode>(raw, true, out var mode) || mode == _auxBladeHeaterMode) return;
        bool causesImmediate = _remoteApplyingCount > 0;
        if (causesImmediate && !RequestConfirmation(
            "CONFIRM FLEET BLADE HEATER MODE",
            $"AUX SYSTEMS BLADE HEATERS  ->  {mode}",
            $"Immediately sets blade anti-ice heaters to {mode} on equipped Remote / Fleet turbines."))
        {
            return;
        }
        SendProgramUpdate("AUX_SYSTEMS", new() { ["bladeHeaterMode"] = mode.ToString() }, causesImmediate);
    }

    private void ExecuteSetAuxHvacIntake(string raw)
    {
        if (!Enum.TryParse<HvacRecirculationMode>(raw, true, out var mode) || mode == _auxHvacIntakeMode) return;
        bool causesImmediate = _remoteApplyingCount > 0;
        if (causesImmediate && !RequestConfirmation(
            "CONFIRM FLEET HVAC INTAKE MODE",
            $"AUX SYSTEMS INTAKE DAMPER  ->  {mode}",
            $"Immediately sets nacelle intake damper to {mode} on equipped Remote / Fleet turbines."))
        {
            return;
        }
        SendProgramUpdate("AUX_SYSTEMS", new() { ["hvacIntakeMode"] = mode.ToString() }, causesImmediate);
    }

    private void ExecuteSetAuxHvacCooling(string raw)
    {
        if (!Enum.TryParse<HvacCoolingMode>(raw, true, out var mode) || mode == _auxHvacCoolingMode) return;
        bool causesImmediate = _remoteApplyingCount > 0;
        if (causesImmediate && !RequestConfirmation(
            "CONFIRM FLEET ACTIVE CHILLER MODE",
            $"AUX SYSTEMS ACTIVE CHILLER  ->  {mode}",
            $"Immediately sets active nacelle chiller to {mode} on equipped Remote / Fleet turbines."))
        {
            return;
        }
        SendProgramUpdate("AUX_SYSTEMS", new() { ["hvacCoolingMode"] = mode.ToString() }, causesImmediate);
    }

    private void ExecuteSetDefaultPosture(string raw)
    {
        if (!Enum.TryParse<FleetDefaultRunPosture>(raw, true, out var posture)) return;
        if (posture == _defaultPosture
            && !(_defaultPosture == FleetDefaultRunPosture.RUN && _activeProgram != FleetAutomationProgramId.DEFAULT && !_manualOverrideHold))
        {
            return;
        }

        bool causesImmediate = false;
        if (posture == FleetDefaultRunPosture.PARKED)
        {
            causesImmediate = _remoteApplyingCount > 0;
            if (causesImmediate && !RequestConfirmation(
                "CONFIRM FLEET SPIN-DOWN / PARK",
                $"FLEET SPIN-DOWN / PARK  ->  {_remoteApplyingCount} REMOTE UNIT{Plural(_remoteApplyingCount).ToUpperInvariant()}",
                $"Immediately initiates staged pitch-to-feather spin-down and park across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}. Sets mode to OVERRIDE / HOLD until RUN PROGRAM is pressed."))
            {
                return;
            }
        }
        else if (_remoteApplyingCount > 0 && (_defaultPosture == FleetDefaultRunPosture.PARKED || _activeProgram != FleetAutomationProgramId.DEFAULT))
        {
            causesImmediate = true;
            string holdNote = (!_manualOverrideHold && _activeProgram != FleetAutomationProgramId.DEFAULT)
                ? " Sets OVERRIDE / HOLD until RUN PROGRAM is pressed."
                : string.Empty;
            if (!RequestConfirmation(
                "CONFIRM FLEET SPIN-UP / RUN",
                $"FLEET SPIN-UP / RUN  ->  {_remoteApplyingCount} REMOTE UNIT{Plural(_remoteApplyingCount).ToUpperInvariant()}",
                $"Commands {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)} to Spin-Up / Run at {_defaultPowerPct}%.{holdNote}"))
            {
                return;
            }
        }

        SendProgramUpdate("DEFAULT", new() { ["runPosture"] = posture.ToString() }, causesImmediate);
    }

    private void ExecuteSetDefaultPower(string raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct)) return;
        if (pct == _defaultPowerPct && (_activeProgram == FleetAutomationProgramId.DEFAULT || _manualOverrideHold)) return;

        string action = _defaultPosture == FleetDefaultRunPosture.PARKED
            ? $"Pre-stages Default power limit to {pct}% across {_remoteApplyingCount} parked Remote / Fleet turbine{Plural(_remoteApplyingCount)} (applied on next Spin-Up / Run)."
            : $"Immediately sets active power limit to {pct}% across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}.";

        if (!ConfirmIfActiveDefaultChange(
            "CONFIRM FLEET POWER LIMIT CHANGE",
            $"DEFAULT POWER LIMIT  ->  {pct}%",
            action,
            out bool causesImmediate))
        {
            return;
        }
        SendProgramUpdate("DEFAULT", new() { ["powerLimitPct"] = pct.ToString(CultureInfo.InvariantCulture) }, causesImmediate);
    }

    private void ExecuteSetDefaultHighWind(string raw)
    {
        if (!Enum.TryParse<HighWindOperationMode>(raw, true, out var mode) || mode == _defaultHighWindMode) return;
        string label = mode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH ? "Ride-Through" : "Std Cut-Out";
        if (!ConfirmIfActiveDefaultChange(
            "CONFIRM FLEET HIGH-WIND MODE",
            $"DEFAULT HIGH-WIND MODE  ->  {label.ToUpperInvariant()}",
            $"Immediately updates high-wind mode to {label} on capable Remote / Fleet units ({_remoteApplyingCount} applying).",
            out bool causesImmediate))
        {
            return;
        }
        SendProgramUpdate("DEFAULT", new() { ["highWindMode"] = mode.ToString() }, causesImmediate);
    }

    private void ExecuteSetDefaultAcoustic(string raw)
    {
        if (!Enum.TryParse<FleetAcousticMode>(raw, true, out var mode) || mode == _defaultAcoustic) return;
        string label = mode == FleetAcousticMode.LOW_NOISE ? "Low-Noise" : "Standard";
        if (!ConfirmIfActiveDefaultChange(
            "CONFIRM FLEET ACOUSTIC MODE",
            $"DEFAULT ACOUSTIC MODE  ->  {label.ToUpperInvariant()}",
            $"Immediately applies {label} acoustic mode across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}.",
            out bool causesImmediate))
        {
            return;
        }
        SendProgramUpdate("DEFAULT", new() { ["acousticMode"] = mode.ToString() }, causesImmediate);
    }

    private void ExecuteRunProgram()
    {
        if (!_manualOverrideHold) return;
        bool causesImmediate = _remoteApplyingCount > 0;
        if (causesImmediate)
        {
            string summary = _defaultPosture == FleetDefaultRunPosture.PARKED
                ? "Clears Override / Hold bumplessly. Fleet remains Parked until Spin-Up / Run is commanded. Wind and Schedule will resume on their next trigger transition."
                : "Clears Override / Hold bumplessly without changing current fleet setpoints. Wind and Schedule will resume on their next trigger transition.";
            if (!RequestConfirmation(
                "CONFIRM RESUME FLEET AUTOMATION",
                "RUN PROGRAM (BUMPLESS RE-ARM)",
                summary))
            {
                return;
            }
        }
        SendProgramUpdate("DEFAULT", new() { ["action"] = "RUN_PROGRAM" }, causesImmediate);
    }

    public bool CommitScheduleWindow(int startMinuteOfDay, int endMinuteOfDay)
    {
        if (!CanEditScheduleBar)
        {
            OnPropertyChanged(nameof(ScheduleStartMin));
            OnPropertyChanged(nameof(ScheduleEndMin));
            return false;
        }
        bool wasInWindow = FleetAutomationState.IsMinuteInWindow(_currentMinuteOfDay, _scheduleStartMin, _scheduleEndMin);
        bool willBeInWindow = FleetAutomationState.IsMinuteInWindow(_currentMinuteOfDay, startMinuteOfDay, endMinuteOfDay);
        bool causesImmediate = _scheduleEnabled && !_manualOverrideHold && _activeProgram != FleetAutomationProgramId.WIND && wasInWindow != willBeInWindow && _remoteApplyingCount > 0;
        if (causesImmediate)
        {
            string transition = willBeInWindow ? "immediately activates" : "immediately exits";
            if (!RequestConfirmation(
                "CONFIRM SCHEDULE WINDOW CHANGE",
                $"SCHEDULE WINDOW  ->  {FleetAutomationState.FormatMinuteOfDay(startMinuteOfDay)} to {FleetAutomationState.FormatMinuteOfDay(endMinuteOfDay)}",
                $"Plant time is {FleetAutomationState.FormatMinuteOfDay(_currentMinuteOfDay)}. This change {transition} Schedule across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
            {
                OnPropertyChanged(nameof(ScheduleStartMin));
                OnPropertyChanged(nameof(ScheduleEndMin));
                return false;
            }
        }

        SendProgramUpdate("SCHEDULE", new()
        {
            ["startMinuteOfDay"] = startMinuteOfDay.ToString(CultureInfo.InvariantCulture),
            ["endMinuteOfDay"] = endMinuteOfDay.ToString(CultureInfo.InvariantCulture)
        }, causesImmediate);
        return true;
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
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);

        var auto = snapshot.TurbineFleet.SafeFleetAutomation;
        var wx = snapshot.WeatherSite;
        var turbines = snapshot.TurbineFleet.Turbines;
        var pal = ScadaThemeManager.CurrentPalette;

        _activeProgram = auto.ActiveProgram;
        _manualOverrideHold = auto.ManualOverrideHold;
        _bumplessSuppressWind = auto.BumplessSuppressWindUntilClear;
        _bumplessSuppressSchedule = auto.BumplessSuppressScheduleUntilClear;
        PrunePendingImmediateTransitions();
        _stationBlackout = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        _plantEmergencyActive = snapshot.PlantBessGrid.PlantEmergencyActive;
        _totalUnitCount = turbines.Count;
        _remoteApplyingCount = 0;
        _remoteBlockedCount = 0;
        _exceptionCount = 0;
        _localCount = 0;
        _eligibleLocalCount = 0;
        _hwrtEligibleCount = 0;
        _stdEligibleCount = 0;
        _anyRemoteSpinningDown = false;
        _anyRemoteStarting = false;
        _anyRemotePowerRamping = false;
        _anyRemotePitchActuating = false;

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
                    if (TurbineLockoutPolicy.IsSpinningDown(u.TransitionPhase)) _anyRemoteSpinningDown = true;
                    if (TurbineLockoutPolicy.IsStarting(u.TransitionPhase)) _anyRemoteStarting = true;
                    if (u.TargetDerateCapPct.HasValue) _anyRemotePowerRamping = true;
                    if (u.TargetPitchAlgorithm.HasValue) _anyRemotePitchActuating = true;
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
        _windThresholdMps = auto.Wind.ThresholdMps;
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
        _targetScheduleAcoustic = auto.ScheduleAcousticTransitionTicks > 0 ? auto.TargetScheduleAcousticMode : null;
        _schedulePowerPct = auto.Schedule.PowerLimitPct;

        _defaultPosture = auto.DefaultProgram.RunPosture;
        _defaultPowerPct = auto.DefaultProgram.PowerLimitPct;
        _defaultHighWindMode = auto.DefaultProgram.HighWindMode;
        _defaultAcoustic = auto.DefaultProgram.AcousticMode;
        _targetDefaultAcoustic = auto.DefaultAcousticTransitionTicks > 0 ? auto.TargetDefaultAcousticMode : null;

        var aux = auto.SafeAuxSystems;
        _auxBladeHeaterMode = aux.BladeHeaterMode;
        _auxHvacIntakeMode = aux.HvacIntakeMode;
        _auxHvacCoolingMode = aux.HvacCoolingMode;
        ShowShadowFlickerBands = wx.EffectiveShadowFlickerEnabled;
        if (_residentialNoisePermitEnabled != wx.EffectiveResidentialNoisePermitEnabled)
        {
            _residentialNoisePermitEnabled = wx.EffectiveResidentialNoisePermitEnabled;
            OnPropertyChanged(nameof(NoisePermitExemptNoteVisibility));
        }

        int heaterEquipped = 0, heatersActive = 0, damperEquipped = 0, chillerEquipped = 0;
        double maxIce = 0.0, maxFouling = 0.0;
        foreach (var u in turbines)
        {
            var caps = ResolveCapabilities(u);
            if (caps.HasBladeHeaterSystem) { heaterEquipped++; if (u.SafeTelemetry.HeatersActive) heatersActive++; }
            if (caps.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT) damperEquipped++;
            if (caps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER) chillerEquipped++;
            if (u.BladeIceAccumulationPct > maxIce) maxIce = u.BladeIceAccumulationPct;
            if (u.IntakeFilterFoulingPct > maxFouling) maxFouling = u.IntakeFilterFoulingPct;
        }
        AuxHeaterSummary = $"Policy: {aux.BladeHeaterMode}  |  Equipped: {heaterEquipped}/{turbines.Count}  |  Actively De-Icing: {heatersActive}  |  Max Blade Ice: {maxIce:F0}%  |  Ambient: {wx.AmbientTempC:F1} C";
        string airQual = wx.SmokePlumeDensityRatio >= 0.15 ? "Smoke" : (wx.DustStormIntensityRatio >= 0.15 ? "Dust" : "Clear");
        AuxHvacSummary = $"Damper: {aux.HvacIntakeMode} ({damperEquipped}/{turbines.Count})  |  Chiller: {aux.HvacCoolingMode} ({chillerEquipped}/{turbines.Count})  |  Max Filter Fouling: {maxFouling:F0}%  |  Air Quality: {airQual}";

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

        string activeName = FleetAutomationState.FormatActiveModeDisplayName(auto);
        StatusBadgeText = activeName.ToUpperInvariant();
        if (_manualOverrideHold)
        {
            StatusAccentBrush = pal.AccentWarn;
            StatusBadgeBgBrush = pal.AccentWarnBg;
        }
        else if (_activeProgram == FleetAutomationProgramId.DEFAULT)
        {
            StatusAccentBrush = pal.AccentNominal;
            StatusBadgeBgBrush = pal.AccentNomBg;
        }
        else
        {
            StatusAccentBrush = pal.AccentSteel;
            StatusBadgeBgBrush = pal.AccentSteelBg;
        }

        string timeStr = FleetAutomationState.FormatMinuteOfDay(wx.MinuteOfDay);
        Subtitle = $"{_totalUnitCount} Turbines  |  {_remoteApplyingCount} Applying Remote  |  {_exceptionCount} Exceptions  |  {_localCount} Local  |  Wind {wx.FreeStreamWindSpeedMps:F1} m/s  |  Ambient {wx.AmbientTempC:F1} °C  |  {timeStr}";
        string secondLineNote;
        if (_manualOverrideHold)
        {
            secondLineNote = "Wind & Schedule suspended until RUN PROGRAM";
        }
        else if (_bumplessSuppressWind || _bumplessSuppressSchedule)
        {
            string waited = (_bumplessSuppressWind && _bumplessSuppressSchedule)
                ? "Wind & Schedule"
                : (_bumplessSuppressWind ? "Wind" : "Schedule");
            secondLineNote = $"Bumpless re-arm: {waited} waiting for next transition";
        }
        else if (_defaultPosture == FleetDefaultRunPosture.PARKED && _activeProgram == FleetAutomationProgramId.DEFAULT)
        {
            secondLineNote = "Default Parked (select Spin-Up / Run to restart)";
        }
        else
        {
            secondLineNote = $"{_hwrtEligibleCount} HWRT-capable, {_stdEligibleCount} standard cut-out";
        }
        StatusMessageText = _manualOverrideHold
            ? $"OVERRIDE / HOLD active on Default ({(_defaultPosture == FleetDefaultRunPosture.PARKED ? "Parked" : $"{_defaultPowerPct}%")}; {_remoteApplyingCount} applying, {_exceptionCount} exceptions, {_localCount} Local).\n{secondLineNote}  |  Wind {wx.FreeStreamWindSpeedMps:F1} m/s  |  Plant Time {timeStr}"
            : $"Running Program: {activeName} ({_remoteApplyingCount} applying, {_exceptionCount} exceptions, {_localCount} Local).\n{secondLineNote}  |  Wind {wx.FreeStreamWindSpeedMps:F1} m/s  |  Plant Time {timeStr}";

        OnPropertyChanged(nameof(ManualOverrideHold));
        OnPropertyChanged(nameof(RunProgramButtonVisibility));
        RaiseAllProgramProperties();
        RaiseStatusFilterProperties();
        RebuildStatusRows();
        RebuildHistoryRows();
    }

    private void RebuildStatusRows()
    {
        if (_lastSnapshot is null)
        {
            ObservableCollectionSync.SyncInPlace(FilteredStatusRows, Array.Empty<FleetAutomationStatusRow>());
            return;
        }

        var auto = _lastSnapshot.TurbineFleet.SafeFleetAutomation;
        var pal = ScadaThemeManager.CurrentPalette;
        string q = (_statusSearchText ?? string.Empty).Trim();
        var desired = new List<(
            string UnitId,
            string ModelName,
            string ModeDisplay,
            Brush ModeBrush,
            string StateText,
            Brush StateBrush,
            string TargetText,
            string NoteText,
            Brush NoteBrush,
            bool RowLocked,
            bool IsRemote,
            string ActionTag,
            ActionButtonLifecycleState ActionState)>(_lastSnapshot.TurbineFleet.Turbines.Count);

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

            var (stateText, stateBrush, noteText, noteBrush) = DescribeUnitState(u, pal);
            string targetText = blocked
                ? (u.PlcHeartbeatOk ? $"{stateText} (held)" : "Telemetry masked (---)")
                : FormatUnitTarget(u, auto);

            string unitId = u.TurbineId;
            bool nextRemote = !u.RemoteFleetControl;
            string actionTag = nextRemote
                ? "ACTION_BTN:TURBINE:REMOTE_CONTROL:REMOTE"
                : "ACTION_BTN:TURBINE:REMOTE_CONTROL:LOCAL";
            bool rowLocked = blocked || !CanCommandFleet || IsMutexPending($"{unitId.ToUpperInvariant()}:REMOTE_CONTROL");
            desired.Add((
                unitId,
                modelName,
                u.RemoteFleetControl ? "Remote / Fleet" : "Local",
                u.RemoteFleetControl ? pal.AccentSteel : pal.TextSecondary,
                stateText,
                stateBrush,
                targetText,
                noteText,
                noteBrush,
                rowLocked,
                u.RemoteFleetControl,
                actionTag,
                _session.ResolveStateful(actionTag, unitId, false)));
        }

        ObservableCollectionSync.SyncByKey(
            FilteredStatusRows,
            desired,
            sourceKey: static s => s.UnitId,
            rowKey: static r => r.TurbineId,
            createRow: s =>
            {
                var row = new FleetAutomationStatusRow(s.UnitId, ExecuteSetUnitRemote);
                row.UpdateFrom(s.ModelName, s.ModeDisplay, s.ModeBrush, s.StateText, s.StateBrush, s.TargetText, s.NoteText, s.NoteBrush, s.RowLocked, s.IsRemote, s.ActionTag, s.ActionState);
                return row;
            },
            updateRow: static (row, s) => row.UpdateFrom(
                s.ModelName, s.ModeDisplay, s.ModeBrush, s.StateText, s.StateBrush, s.TargetText, s.NoteText, s.NoteBrush, s.RowLocked, s.IsRemote, s.ActionTag, s.ActionState),
            keyComparer: StringComparer.OrdinalIgnoreCase);
    }

    private void RebuildHistoryRows()
    {
        if (_lastSnapshot is null)
        {
            ObservableCollectionSync.SyncInPlace(FilteredHistoryRows, Array.Empty<FleetAutomationHistoryRow>());
            OnPropertyChanged(nameof(HistoryCountDisplay));
            return;
        }

        var pal = ScadaThemeManager.CurrentPalette;
        var nextRows = new List<FleetAutomationHistoryRow>();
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
            if (entry.EventLabel.Contains("Override", StringComparison.OrdinalIgnoreCase))
            {
                evtBrush = pal.AccentWarn;
            }
            else if (entry.EventLabel.Contains("Disabled", StringComparison.OrdinalIgnoreCase))
            {
                evtBrush = pal.TextMuted;
            }

            nextRows.Add(new FleetAutomationHistoryRow
            {
                TimeDisplay = $"Day {entry.DayNumber} {FleetAutomationState.FormatMinuteOfDay(entry.MinuteOfDay)}:00",
                EventLabel = entry.EventLabel,
                EventBrush = evtBrush,
                Target = entry.Target,
                Details = entry.Details,
                Category = entry.Category
            });
        }
        ObservableCollectionSync.SyncInPlace(FilteredHistoryRows, nextRows);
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
        if (u.SafeEnvironmentalOverrides.LowNoiseEnabled)
        {
            parts.Add("Low-Noise");
        }
        string summary = string.Join(" • ", parts);
        return u.RemoteFleetControl
            ? $"{FleetAutomationState.FormatActiveModeDisplayName(auto)}: {summary}"
            : $"Local: {summary}";
    }

    private TurbineModelCapabilities ResolveCapabilities(TurbineUnitState unit) =>
        _turbineModels.TryGetValue(unit.ModelId, out var preset)
            ? preset.EffectiveCapabilities.WithInstalledRetrofits(unit.InstalledRetrofits)
            : TurbineModelCapabilities.DefaultFor(unit.Archetype).WithInstalledRetrofits(unit.InstalledRetrofits);

    private void RevertWindPitch(PitchAlgorithmSpec? previous)
    {
        _suppressPitchDispatch = true;
        try
        {
            _selectedWindPitch = previous;
            OnPropertyChanged(nameof(SelectedWindPitch));
        }
        finally
        {
            _suppressPitchDispatch = false;
        }
    }

    private void RevertDefaultPitch(PitchAlgorithmSpec? previous)
    {
        _suppressPitchDispatch = true;
        try
        {
            _selectedDefaultPitch = previous;
            OnPropertyChanged(nameof(SelectedDefaultPitch));
        }
        finally
        {
            _suppressPitchDispatch = false;
        }
    }

    private void SendProgramUpdate(string program, Dictionary<string, string> fields, bool causesImmediateTransition = false)
    {
        fields["program"] = program;
        var snap = _session.CurrentSnapshot;
        var cmd = new CommandEnvelope(
            CommandId: $"fauto-upd-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            Payload: fields);
        if (causesImmediateTransition)
        {
            _pendingImmediateTransitionMutexes.Add(ActionButtonCatalog.Resolve(cmd).MutexGroupKey);
        }
        _session.SubmitAction(cmd);
        RaiseActionButtonStates();
        RaiseLockoutProperties();
    }

    private void ExecuteSetUnitRemote(string turbineId, bool enableRemote)
    {
        if (!CanCommandFleet) return;
        var snap = _session.CurrentSnapshot;
        _session.SubmitAction(new CommandEnvelope(
            CommandId: $"fauto-rm-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            CommandType: CommandType.SET_TURBINE_REMOTE_CONTROL,
            Payload: new Dictionary<string, string> { ["enabled"] = enableRemote ? "true" : "false" }));
        RebuildStatusRows();
    }

    private void ExecuteReturnAllEligible()
    {
        if (_eligibleLocalCount <= 0) return;
        if (!RequestConfirmation(
            "CONFIRM RETURN ELIGIBLE TO REMOTE",
            $"RETURN {_eligibleLocalCount} LOCAL UNIT{Plural(_eligibleLocalCount).ToUpperInvariant()} TO REMOTE / FLEET",
            $"Transfers {_eligibleLocalCount} healthy Local turbine{Plural(_eligibleLocalCount)} back under the active fleet automation program ({FleetAutomationState.FormatActiveModeDisplayName(_lastSnapshot?.TurbineFleet.SafeFleetAutomation ?? FleetAutomationState.Default)})."))
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        var cmd = new CommandEnvelope(
            CommandId: $"fauto-ret-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.SET_TURBINE_REMOTE_CONTROL,
            Payload: new Dictionary<string, string> { ["returnAllEligible"] = "true" });
        _pendingImmediateTransitionMutexes.Add(ActionButtonCatalog.Resolve(cmd).MutexGroupKey);
        _session.SubmitAction(cmd);
        RaiseActionButtonStates();
        RaiseLockoutProperties();
    }

    private void RaiseAllProgramProperties()
    {
        OnPropertyChanged(nameof(WindStatusText));
        OnPropertyChanged(nameof(WindStatusBrush));
        OnPropertyChanged(nameof(WindTriggerText));
        OnPropertyChanged(nameof(WindHwrtHeader));
        OnPropertyChanged(nameof(WindStdHeader));
        OnPropertyChanged(nameof(WindAccentVisibility));
        OnPropertyChanged(nameof(WindAccentBrush));

        OnPropertyChanged(nameof(ScheduleStatusText));
        OnPropertyChanged(nameof(ScheduleStatusBrush));
        OnPropertyChanged(nameof(ScheduleTriggerText));
        OnPropertyChanged(nameof(ScheduleAccentVisibility));
        OnPropertyChanged(nameof(ScheduleAccentBrush));

        OnPropertyChanged(nameof(DefaultStatusText));
        OnPropertyChanged(nameof(DefaultStatusBrush));
        OnPropertyChanged(nameof(DefaultAccentVisibility));
        OnPropertyChanged(nameof(DefaultAccentBrush));

        RaiseActionButtonStates();
        RaiseLockoutProperties();
    }

    private void RaiseLockoutProperties()
    {
        OnPropertyChanged(nameof(CanToggleWindEnabled));
        OnPropertyChanged(nameof(CanEditWindThreshold));
        OnPropertyChanged(nameof(CanEditWindHwrt));
        OnPropertyChanged(nameof(CanEditWindStd));
        OnPropertyChanged(nameof(CanEditWindPitch));

        OnPropertyChanged(nameof(CanToggleScheduleEnabled));
        OnPropertyChanged(nameof(CanEditScheduleBar));
        OnPropertyChanged(nameof(CanEditScheduleAcoustic));
        OnPropertyChanged(nameof(CanEditSchedulePower));

        OnPropertyChanged(nameof(CanCommandDefaultPosture));
        OnPropertyChanged(nameof(CanCommandDefaultPower));
        OnPropertyChanged(nameof(CanCommandDefaultPitch));
        OnPropertyChanged(nameof(CanCommandDefaultHighWind));
        OnPropertyChanged(nameof(CanCommandDefaultAcoustic));
        OnPropertyChanged(nameof(CanRunProgram));
        OnPropertyChanged(nameof(CanEditAuxBladeHeater));
        OnPropertyChanged(nameof(CanEditAuxHvacIntake));
        OnPropertyChanged(nameof(CanEditAuxHvacCooling));
        OnPropertyChanged(nameof(CanReturnAllEligible));

        OnPropertyChanged(nameof(FleetLockoutReasonToolTip));
        OnPropertyChanged(nameof(DefaultPowerToolTip));
        OnPropertyChanged(nameof(RunProgramToolTip));
        OnPropertyChanged(nameof(PitchControlToolTip));
        OnPropertyChanged(nameof(ReturnEligibleToolTip));

        SetWindEnabledCommand.RaiseCanExecuteChanged();
        ApplyWindThresholdCommand.RaiseCanExecuteChanged();
        SetWindHwrtActionCommand.RaiseCanExecuteChanged();
        SetWindStdActionCommand.RaiseCanExecuteChanged();
        SetScheduleEnabledCommand.RaiseCanExecuteChanged();
        SetScheduleAcousticCommand.RaiseCanExecuteChanged();
        SetSchedulePowerCommand.RaiseCanExecuteChanged();
        SetDefaultPostureCommand.RaiseCanExecuteChanged();
        SetDefaultPowerCommand.RaiseCanExecuteChanged();
        SetDefaultHighWindCommand.RaiseCanExecuteChanged();
        SetDefaultAcousticCommand.RaiseCanExecuteChanged();
        RunProgramCommand.RaiseCanExecuteChanged();
        SetAuxBladeHeaterCommand.RaiseCanExecuteChanged();
        SetAuxHvacIntakeCommand.RaiseCanExecuteChanged();
        SetAuxHvacCoolingCommand.RaiseCanExecuteChanged();
        ReturnEligibleToRemoteCommand.RaiseCanExecuteChanged();
    }

    private void RaiseActionButtonStates()
    {
        OnPropertyChanged(nameof(WindEnableState));
        OnPropertyChanged(nameof(WindDisableState));
        OnPropertyChanged(nameof(WindSetActionState));
        OnPropertyChanged(nameof(WindHwrtRideState));
        OnPropertyChanged(nameof(WindHwrtParkState));
        OnPropertyChanged(nameof(WindStd70State));
        OnPropertyChanged(nameof(WindStd50State));
        OnPropertyChanged(nameof(WindStdParkState));

        OnPropertyChanged(nameof(ScheduleEnableState));
        OnPropertyChanged(nameof(ScheduleDisableState));
        OnPropertyChanged(nameof(ScheduleLowNoiseState));
        OnPropertyChanged(nameof(ScheduleStandardState));
        OnPropertyChanged(nameof(SchedulePwr100State));
        OnPropertyChanged(nameof(SchedulePwr85State));
        OnPropertyChanged(nameof(SchedulePwr70State));
        OnPropertyChanged(nameof(SchedulePwr0State));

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
        OnPropertyChanged(nameof(AuxHeatAutoState));
        OnPropertyChanged(nameof(AuxHeatOnState));
        OnPropertyChanged(nameof(AuxHeatOffState));
        OnPropertyChanged(nameof(AuxHvacFreshState));
        OnPropertyChanged(nameof(AuxHvacRecircState));
        OnPropertyChanged(nameof(AuxCoolAutoState));
        OnPropertyChanged(nameof(AuxCoolEcoState));
        OnPropertyChanged(nameof(RunProgramActionState));
        OnPropertyChanged(nameof(ReturnAllEligibleActionState));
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
