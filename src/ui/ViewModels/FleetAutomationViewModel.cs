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

public sealed record FleetAutomationConfirmRequest(
    string DialogTitle,
    string TargetLine,
    string ImpactSummary,
    bool IsHighRisk = true);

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
    public string ActionBtnTag { get; init; } = "ACTION_BTN:TURBINE:REMOTE_CONTROL:REMOTE";
    public ActionButtonLifecycleState ActionBtnState { get; init; } = ActionButtonLifecycleState.IDLE;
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
/// Enforces modal confirmation for immediate fleet-wide changes and canonical Rev 7 ACTION_BTN lifecycle.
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
    private int _schedulePowerPct = 85;
    private bool _scheduleBatSmart = true;

    private FleetDefaultRunPosture _defaultPosture = FleetDefaultRunPosture.RUN;
    private int _defaultPowerPct = 100;
    private PitchAlgorithmSpec? _selectedDefaultPitch;
    private HighWindOperationMode _defaultHighWindMode = HighWindOperationMode.STANDARD_CUTOUT;
    private FleetAcousticMode _defaultAcoustic = FleetAcousticMode.STANDARD;
    private bool _defaultBatSmart;

    private FleetAutomationProgramId _activeProgram = FleetAutomationProgramId.DEFAULT;
    private bool _manualOverrideHold;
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
    public IReadOnlyList<PitchAlgorithmSpec> AvailablePitchAlgorithms { get; } = PitchAlgorithmCatalog.All
        .Where(static s => s.Algorithm != PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE)
        .ToList();

    public Action<string>? OpenTurbineDetailRequested { get; set; }
    public Func<FleetAutomationConfirmRequest, bool>? ConfirmFleetAction { get; set; }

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
    public RelayCommand RunProgramCommand { get; }

    public RelayCommand SetStatusFilterCommand { get; }
    public RelayCommand ClearStatusSearchCommand { get; }
    public RelayCommand ReturnEligibleToRemoteCommand { get; }
    public RelayCommand SetHistoryFilterCommand { get; }

    public FleetAutomationViewModel(ISimulationSessionHost session)
    {
        _session = session;
        _turbineModels = LoadTurbineModelsSafe(session.MapId);

        SetWindEnabledCommand = new RelayCommand(p => ExecuteSetWindEnabled(ParseBool(p)), _ => CanToggleWindEnabled);
        ApplyWindThresholdCommand = new RelayCommand(_ => ApplyWindThreshold(), _ => CanEditWindThreshold);
        SetWindHwrtActionCommand = new RelayCommand(p => ExecuteSetWindHwrtAction(p?.ToString() ?? "RIDE_THROUGH"), _ => CanEditWindHwrt);
        SetWindStdActionCommand = new RelayCommand(p => ExecuteSetWindStdAction(p?.ToString() ?? "DERATE_70"), _ => CanEditWindStd);

        SetScheduleEnabledCommand = new RelayCommand(p => ExecuteSetScheduleEnabled(ParseBool(p)), _ => CanToggleScheduleEnabled);
        SetScheduleAcousticCommand = new RelayCommand(p => ExecuteSetScheduleAcoustic(p?.ToString() ?? "LOW_NOISE"), _ => CanEditScheduleAcoustic);
        SetSchedulePowerCommand = new RelayCommand(p => ExecuteSetSchedulePower(p?.ToString() ?? "85"), _ => CanEditSchedulePower);
        SetScheduleBatCommand = new RelayCommand(p => ExecuteSetScheduleBat(ParseBool(p)), _ => CanEditScheduleBat);

        SetDefaultPostureCommand = new RelayCommand(p => ExecuteSetDefaultPosture(p?.ToString() ?? "RUN"), _ => CanCommandDefaultPosture);
        SetDefaultPowerCommand = new RelayCommand(p => ExecuteSetDefaultPower(p?.ToString() ?? "100"), _ => CanCommandDefaultPower);
        SetDefaultHighWindCommand = new RelayCommand(p => ExecuteSetDefaultHighWind(p?.ToString() ?? "STANDARD_CUTOUT"), _ => CanCommandDefaultHighWind);
        SetDefaultAcousticCommand = new RelayCommand(p => ExecuteSetDefaultAcoustic(p?.ToString() ?? "STANDARD"), _ => CanCommandDefaultAcoustic);
        SetDefaultBatCommand = new RelayCommand(p => ExecuteSetDefaultBat(ParseBool(p)), _ => CanCommandDefaultBat);
        RunProgramCommand = new RelayCommand(_ => ExecuteRunProgram(), _ => CanRunProgram);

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

        _session.ActionButtons.StatesChanged += OnActionButtonStatesChanged;
        ApplySnapshot(session.CurrentSnapshot);
    }

    public void Cleanup()
    {
        _session.ActionButtons.StatesChanged -= OnActionButtonStatesChanged;
    }

    private void OnActionButtonStatesChanged()
    {
        if (Application.Current?.Dispatcher is { } disp && !disp.CheckAccess())
        {
            if (!disp.HasShutdownStarted && !disp.HasShutdownFinished)
            {
                disp.BeginInvoke(() =>
                {
                    RaiseActionButtonStates();
                    RaiseLockoutProperties();
                    RebuildStatusRows();
                });
            }
            return;
        }
        RaiseActionButtonStates();
        RaiseLockoutProperties();
        RebuildStatusRows();
    }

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
            if (_windEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.WIND && _remoteApplyingCount > 0)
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
            SendProgramUpdate("WIND", new() { ["pitchAlgorithm"] = value.Algorithm.ToString() });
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
            if (_remoteApplyingCount > 0 && (_manualOverrideHold || _activeProgram == FleetAutomationProgramId.DEFAULT || triggersHold))
            {
                string holdNote = triggersHold ? " Sets OVERRIDE / HOLD until RUN PROGRAM is pressed." : string.Empty;
                if (!RequestConfirmation(
                    "CONFIRM FLEET DEFAULT PITCH CHANGE",
                    $"DEFAULT PROGRAM PITCH  ->  {value.DisplayName.ToUpperInvariant()}",
                    $"Immediately applies {value.DisplayName} to {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}.{holdNote}"))
                {
                    RevertDefaultPitch(previous);
                    return;
                }
            }
            SetProperty(ref _selectedDefaultPitch, value);
            SendProgramUpdate("DEFAULT", new() { ["pitchAlgorithm"] = value.Algorithm.ToString() });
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

    private bool IsRunProgramPending => IsMutexPending("PLANT:FLEET_AUTO:RUN_PROGRAM");
    private bool IsPostureCommandPending => IsMutexPending("PLANT:FLEET_AUTO:DEF_POSTURE");
    private bool IsFleetPostureTransitioning => _anyRemoteSpinningDown || _anyRemoteStarting || IsPostureCommandPending || IsRunProgramPending;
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
    public bool CanEditScheduleBat => _scheduleEnabled && CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:SCHED_BAT");

    public bool CanCommandDefaultPosture => CanCommandFleet && !IsFleetPowerRamping;
    public bool CanCommandDefaultPower => CanCommandFleet && _defaultPosture != FleetDefaultRunPosture.PARKED && !IsFleetPowerRamping;
    public bool CanCommandDefaultPitch => CanCommandFleet && !_anyRemotePitchActuating && !IsMutexPending("PLANT:FLEET_AUTO:DEF_PITCH");
    public bool CanCommandDefaultHighWind => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:DEF_HW");
    public bool CanCommandDefaultAcoustic => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:DEF_AC");
    public bool CanCommandDefaultBat => CanCommandFleet && !IsMutexPending("PLANT:FLEET_AUTO:DEF_BAT");
    public bool CanRunProgram => _manualOverrideHold && CanCommandFleet && !IsFleetPowerRamping;

    public string FleetLockoutReasonToolTip =>
        _stationBlackout ? "Locked: station auxiliary bus de-energized (Station Blackout)."
        : (_plantEmergencyActive ? "Locked: plant emergency stop active."
        : (IsRunProgramPending ? "Locked: RUN PROGRAM transition in progress."
        : (IsFleetPostureTransitioning ? "Locked: fleet spin-down / spin-up transition in progress."
        : (IsFleetPowerRamping ? "Locked: fleet power limit ramp in progress." : string.Empty))));

    public string DefaultPowerToolTip =>
        !CanCommandFleet ? FleetLockoutReasonToolTip
        : (_defaultPosture == FleetDefaultRunPosture.PARKED ? "Locked while Default posture is Parked. Select Spin-Up / Run or RUN PROGRAM."
        : (IsFleetPowerRamping ? "Locked: fleet power limit ramp in progress." : string.Empty));

    public string RunProgramToolTip =>
        !CanCommandFleet ? FleetLockoutReasonToolTip
        : (IsFleetPowerRamping ? "Locked: wait for active power ramp to finish before resuming automated programs."
        : "Clear Manual Override / Hold and resume automated program priority (Wind, Schedule, Default).");

    public string PitchControlToolTip =>
        !CanCommandFleet ? FleetLockoutReasonToolTip
        : (_anyRemotePitchActuating ? "Locked: blade pitch profile actuation in progress." : string.Empty);

    // Canonical Rev 7 ACTION_BTN lifecycle states (t = 0 ms tracker + engine-verified completion)
    public ActionButtonLifecycleState WindEnableState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_WIND_EN", null, _windEnabled);
    public ActionButtonLifecycleState WindDisableState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_WIND_DIS", null, !_windEnabled);
    public ActionButtonLifecycleState WindSetActionState => _session.ResolveOneShot("ACTION_BTN:FLEET:AUTO_WIND_SET", null);
    public ActionButtonLifecycleState WindHwrtRideState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_WIND_HWRT", null, _windHwrtAction == FleetWindHwrtAction.RIDE_THROUGH);
    public ActionButtonLifecycleState WindHwrtParkState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_WIND_HWRT_PARK", null, _windHwrtAction == FleetWindHwrtAction.PARK);
    public ActionButtonLifecycleState WindStd70State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_WIND_STD70", null, _windStdAction == FleetWindStdAction.DERATE_70);
    public ActionButtonLifecycleState WindStd50State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_WIND_STD50", null, _windStdAction == FleetWindStdAction.DERATE_50);
    public ActionButtonLifecycleState WindStdParkState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_WIND_STD_PARK", null, _windStdAction == FleetWindStdAction.PARK);

    public ActionButtonLifecycleState ScheduleEnableState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_EN", null, _scheduleEnabled);
    public ActionButtonLifecycleState ScheduleDisableState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_DIS", null, !_scheduleEnabled);
    public ActionButtonLifecycleState ScheduleLowNoiseState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_LOW", null, _scheduleAcoustic == FleetAcousticMode.LOW_NOISE);
    public ActionButtonLifecycleState ScheduleStandardState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_STD", null, _scheduleAcoustic == FleetAcousticMode.STANDARD);
    public ActionButtonLifecycleState SchedulePwr100State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_100", null, _schedulePowerPct == 100);
    public ActionButtonLifecycleState SchedulePwr85State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_85", null, _schedulePowerPct == 85);
    public ActionButtonLifecycleState SchedulePwr70State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_70", null, _schedulePowerPct == 70);
    public ActionButtonLifecycleState SchedulePwr0State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_PARK", null, _schedulePowerPct == 0);
    public ActionButtonLifecycleState ScheduleBatOnState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_BAT_ON", null, _scheduleBatSmart);
    public ActionButtonLifecycleState ScheduleBatOffState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_SCHED_BAT_OFF", null, !_scheduleBatSmart);

    public ActionButtonLifecycleState DefaultRunState => _anyRemoteStarting
        ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
        : _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_RUN", null, _defaultPosture == FleetDefaultRunPosture.RUN);
    public ActionButtonLifecycleState DefaultParkState => _anyRemoteSpinningDown
        ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
        : _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_PARK", null, _defaultPosture == FleetDefaultRunPosture.PARKED);
    public ActionButtonLifecycleState DefaultPwr50State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_50", null, _defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 50);
    public ActionButtonLifecycleState DefaultPwr70State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_70", null, _defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 70);
    public ActionButtonLifecycleState DefaultPwr85State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_85", null, _defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 85);
    public ActionButtonLifecycleState DefaultPwr100State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_100", null, _defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 100);
    public ActionButtonLifecycleState DefaultPwr105State => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_105", null, _defaultPosture == FleetDefaultRunPosture.RUN && _defaultPowerPct == 105);
    public ActionButtonLifecycleState DefaultHwrtStdState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_HW_STD", null, _defaultHighWindMode == HighWindOperationMode.STANDARD_CUTOUT);
    public ActionButtonLifecycleState DefaultHwrtOnState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_HW_ON", null, _defaultHighWindMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH);
    public ActionButtonLifecycleState DefaultAcStdState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_AC_STD", null, _defaultAcoustic == FleetAcousticMode.STANDARD);
    public ActionButtonLifecycleState DefaultAcLowState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_AC_LOW", null, _defaultAcoustic == FleetAcousticMode.LOW_NOISE);
    public ActionButtonLifecycleState DefaultBatOffState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_BAT_OFF", null, !_defaultBatSmart);
    public ActionButtonLifecycleState DefaultBatOnState => _session.ResolveStateful("ACTION_BTN:FLEET:AUTO_DEF_BAT_ON", null, _defaultBatSmart);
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

    private bool ConfirmIfActiveDefaultChange(string title, string targetLine, string effectDescription)
    {
        if (_remoteApplyingCount == 0) return true;
        bool triggersHold = !_manualOverrideHold && _activeProgram != FleetAutomationProgramId.DEFAULT;
        if (_manualOverrideHold || _activeProgram == FleetAutomationProgramId.DEFAULT || triggersHold)
        {
            string holdNote = triggersHold ? " Sets OVERRIDE / HOLD until RUN PROGRAM is pressed." : string.Empty;
            return RequestConfirmation(title, targetLine, $"{effectDescription}{holdNote}");
        }
        return true;
    }

    private void ExecuteSetWindEnabled(bool enabled)
    {
        if (enabled == _windEnabled) return;
        double liveWind = _lastSnapshot?.WeatherSite.FreeStreamWindSpeedMps ?? 0.0;
        if (_remoteApplyingCount > 0 && !_manualOverrideHold)
        {
            if (enabled && liveWind >= _windThresholdMps)
            {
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
                if (!RequestConfirmation(
                    "CONFIRM FLEET WIND PROGRAM DISABLE",
                    "DISABLE ACTIVE WIND PROGRAM",
                    $"Wind is currently active across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}. Disabling transitions units immediately to Schedule or Default."))
                {
                    return;
                }
            }
        }
        SendProgramUpdate("WIND", new() { ["enabled"] = enabled ? "true" : "false" });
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

        if (_windEnabled && !_manualOverrideHold && _remoteApplyingCount > 0 && _activeProgram != FleetAutomationProgramId.WIND && liveWind >= clamped)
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
        SendProgramUpdate("WIND", new() { ["thresholdMps"] = clamped.ToString("F1", CultureInfo.InvariantCulture) });
    }

    private void ExecuteSetWindHwrtAction(string raw)
    {
        if (!Enum.TryParse<FleetWindHwrtAction>(raw, true, out var nextAct) || nextAct == _windHwrtAction) return;
        if (_windEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.WIND && _hwrtEligibleCount > 0)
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
        SendProgramUpdate("WIND", new() { ["hwrtAction"] = nextAct.ToString() });
    }

    private void ExecuteSetWindStdAction(string raw)
    {
        if (!Enum.TryParse<FleetWindStdAction>(raw, true, out var nextAct) || nextAct == _windStdAction) return;
        if (_windEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.WIND && _stdEligibleCount > 0)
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
        SendProgramUpdate("WIND", new() { ["stdAction"] = nextAct.ToString() });
    }

    private void ExecuteSetScheduleEnabled(bool enabled)
    {
        if (enabled == _scheduleEnabled) return;
        bool inWindowNow = FleetAutomationState.IsMinuteInWindow(_currentMinuteOfDay, _scheduleStartMin, _scheduleEndMin);
        if (_remoteApplyingCount > 0 && !_manualOverrideHold)
        {
            if (enabled && inWindowNow && _activeProgram != FleetAutomationProgramId.WIND)
            {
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
                if (!RequestConfirmation(
                    "CONFIRM FLEET SCHEDULE DISABLE",
                    "DISABLE ACTIVE SCHEDULE PROGRAM",
                    $"Schedule is currently active across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}. Disabling transitions units immediately to Default."))
                {
                    return;
                }
            }
        }
        SendProgramUpdate("SCHEDULE", new() { ["enabled"] = enabled ? "true" : "false" });
    }

    private void ExecuteSetScheduleAcoustic(string raw)
    {
        if (!Enum.TryParse<FleetAcousticMode>(raw, true, out var mode) || mode == _scheduleAcoustic) return;
        if (_scheduleEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.SCHEDULE && _remoteApplyingCount > 0)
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
        SendProgramUpdate("SCHEDULE", new() { ["acousticMode"] = mode.ToString() });
    }

    private void ExecuteSetSchedulePower(string raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct) || pct == _schedulePowerPct) return;
        if (_scheduleEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.SCHEDULE && _remoteApplyingCount > 0)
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
        SendProgramUpdate("SCHEDULE", new() { ["powerLimitPct"] = pct.ToString(CultureInfo.InvariantCulture) });
    }

    private void ExecuteSetScheduleBat(bool enabled)
    {
        if (enabled == _scheduleBatSmart) return;
        if (_scheduleEnabled && !_manualOverrideHold && _activeProgram == FleetAutomationProgramId.SCHEDULE && _remoteApplyingCount > 0)
        {
            string label = enabled ? "Auto Smart" : "Off";
            if (!RequestConfirmation(
                "CONFIRM SCHEDULE BAT CURTAILMENT",
                $"ACTIVE SCHEDULE BAT CURTAILMENT  ->  {label.ToUpperInvariant()}",
                $"Immediately sets Bat Smart Curtailment to {label} across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
            {
                return;
            }
        }
        SendProgramUpdate("SCHEDULE", new() { ["batSmartCurtailment"] = enabled ? "true" : "false" });
    }

    private void ExecuteSetDefaultPosture(string raw)
    {
        if (!Enum.TryParse<FleetDefaultRunPosture>(raw, true, out var posture)) return;
        if (posture == _defaultPosture && (posture == FleetDefaultRunPosture.RUN || _manualOverrideHold)) return;

        if (posture == FleetDefaultRunPosture.PARKED)
        {
            if (_remoteApplyingCount > 0 && !RequestConfirmation(
                "CONFIRM FLEET SPIN-DOWN / PARK",
                $"FLEET SPIN-DOWN / PARK  ->  {_remoteApplyingCount} REMOTE UNIT{Plural(_remoteApplyingCount).ToUpperInvariant()}",
                $"Immediately initiates staged pitch-to-feather spin-down and park across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}. Sets mode to OVERRIDE / HOLD until RUN PROGRAM is pressed."))
            {
                return;
            }
        }
        else if (_remoteApplyingCount > 0 && (_defaultPosture == FleetDefaultRunPosture.PARKED || _activeProgram != FleetAutomationProgramId.DEFAULT))
        {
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

        SendProgramUpdate("DEFAULT", new() { ["runPosture"] = posture.ToString() });
    }

    private void ExecuteSetDefaultPower(string raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct)) return;
        if (_defaultPosture == FleetDefaultRunPosture.RUN && pct == _defaultPowerPct) return;

        string action = _defaultPosture == FleetDefaultRunPosture.PARKED
            ? $"Commands Spin-Up / Run at {pct}% across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."
            : $"Immediately sets active power limit to {pct}% across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}.";

        if (!ConfirmIfActiveDefaultChange(
            "CONFIRM FLEET POWER LIMIT CHANGE",
            $"DEFAULT POWER LIMIT  ->  {pct}%",
            action))
        {
            return;
        }
        SendProgramUpdate("DEFAULT", new() { ["runPosture"] = "RUN", ["powerLimitPct"] = pct.ToString(CultureInfo.InvariantCulture) });
    }

    private void ExecuteSetDefaultHighWind(string raw)
    {
        if (!Enum.TryParse<HighWindOperationMode>(raw, true, out var mode) || mode == _defaultHighWindMode) return;
        string label = mode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH ? "Ride-Through" : "Std Cut-Out";
        if (!ConfirmIfActiveDefaultChange(
            "CONFIRM FLEET HIGH-WIND MODE",
            $"DEFAULT HIGH-WIND MODE  ->  {label.ToUpperInvariant()}",
            $"Immediately updates high-wind mode to {label} on capable Remote / Fleet units ({_remoteApplyingCount} applying)."))
        {
            return;
        }
        SendProgramUpdate("DEFAULT", new() { ["highWindMode"] = mode.ToString() });
    }

    private void ExecuteSetDefaultAcoustic(string raw)
    {
        if (!Enum.TryParse<FleetAcousticMode>(raw, true, out var mode) || mode == _defaultAcoustic) return;
        string label = mode == FleetAcousticMode.LOW_NOISE ? "Low-Noise" : "Standard";
        if (!ConfirmIfActiveDefaultChange(
            "CONFIRM FLEET ACOUSTIC MODE",
            $"DEFAULT ACOUSTIC MODE  ->  {label.ToUpperInvariant()}",
            $"Immediately applies {label} acoustic mode across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
        {
            return;
        }
        SendProgramUpdate("DEFAULT", new() { ["acousticMode"] = mode.ToString() });
    }

    private void ExecuteSetDefaultBat(bool enabled)
    {
        if (enabled == _defaultBatSmart) return;
        string label = enabled ? "Auto Smart" : "Off";
        if (!ConfirmIfActiveDefaultChange(
            "CONFIRM FLEET BAT CURTAILMENT",
            $"DEFAULT BAT CURTAILMENT  ->  {label.ToUpperInvariant()}",
            $"Immediately sets Bat Smart Curtailment to {label} across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
        {
            return;
        }
        SendProgramUpdate("DEFAULT", new() { ["batSmartCurtailment"] = enabled ? "true" : "false" });
    }

    private void ExecuteRunProgram()
    {
        if (!_manualOverrideHold) return;
        if (_remoteApplyingCount > 0 && !RequestConfirmation(
            "CONFIRM RESUME FLEET AUTOMATION",
            "RUN PROGRAM (CLEAR OVERRIDE / HOLD)",
            $"Clears Manual Override / Hold and resumes automated priority (1. Wind, 2. Schedule, 3. Default) across {_remoteApplyingCount} Remote / Fleet turbine{Plural(_remoteApplyingCount)}."))
        {
            return;
        }
        SendProgramUpdate("DEFAULT", new() { ["action"] = "RUN_PROGRAM" });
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
        if (_scheduleEnabled && !_manualOverrideHold && _activeProgram != FleetAutomationProgramId.WIND && wasInWindow != willBeInWindow && _remoteApplyingCount > 0)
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
        });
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
        StatusMessageText = _manualOverrideHold
            ? $"OVERRIDE / HOLD active on Default ({(_defaultPosture == FleetDefaultRunPosture.PARKED ? "Parked" : $"{_defaultPowerPct}%")}; {_remoteApplyingCount} applying, {_exceptionCount} exceptions, {_localCount} Local).\nWind & Schedule suspended until RUN PROGRAM  |  Wind {wx.FreeStreamWindSpeedMps:F1} m/s  |  Plant Time {timeStr}"
            : $"Running Program: {activeName} ({_remoteApplyingCount} applying, {_exceptionCount} exceptions, {_localCount} Local).\n{_hwrtEligibleCount} HWRT-capable, {_stdEligibleCount} standard cut-out  |  Wind {wx.FreeStreamWindSpeedMps:F1} m/s  |  Plant Time {timeStr}";

        OnPropertyChanged(nameof(ManualOverrideHold));
        OnPropertyChanged(nameof(RunProgramButtonVisibility));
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
                IsNonCommandable = rowLocked,
                IsRemoteFleet = u.RemoteFleetControl,
                ActionBtnTag = actionTag,
                ActionBtnState = _session.ResolveStateful(actionTag, unitId, false),
                ToggleModeCommand = new RelayCommand(_ => ExecuteSetUnitRemote(unitId, nextRemote), _ => !rowLocked)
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
            if (entry.EventLabel.Contains("Override", StringComparison.OrdinalIgnoreCase))
            {
                evtBrush = pal.AccentWarn;
            }
            else if (entry.EventLabel.Contains("Disabled", StringComparison.OrdinalIgnoreCase))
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
        _session.SubmitAction(new CommandEnvelope(
            CommandId: $"fauto-ret-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.SET_TURBINE_REMOTE_CONTROL,
            Payload: new Dictionary<string, string> { ["returnAllEligible"] = "true" }));
        RaiseActionButtonStates();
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
        OnPropertyChanged(nameof(CanEditScheduleBat));

        OnPropertyChanged(nameof(CanCommandDefaultPosture));
        OnPropertyChanged(nameof(CanCommandDefaultPower));
        OnPropertyChanged(nameof(CanCommandDefaultPitch));
        OnPropertyChanged(nameof(CanCommandDefaultHighWind));
        OnPropertyChanged(nameof(CanCommandDefaultAcoustic));
        OnPropertyChanged(nameof(CanCommandDefaultBat));
        OnPropertyChanged(nameof(CanRunProgram));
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
        SetScheduleBatCommand.RaiseCanExecuteChanged();
        SetDefaultPostureCommand.RaiseCanExecuteChanged();
        SetDefaultPowerCommand.RaiseCanExecuteChanged();
        SetDefaultHighWindCommand.RaiseCanExecuteChanged();
        SetDefaultAcousticCommand.RaiseCanExecuteChanged();
        SetDefaultBatCommand.RaiseCanExecuteChanged();
        RunProgramCommand.RaiseCanExecuteChanged();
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
        OnPropertyChanged(nameof(ScheduleBatOnState));
        OnPropertyChanged(nameof(ScheduleBatOffState));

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
