using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public enum IecLampColor
{
    Red,
    Yellow,
    Green,
    White
}

public sealed record AnnunciatorLampPairRow(
    string LeftLabel,
    Brush LeftFill,
    Brush LeftRim,
    string LeftToolTip,
    string RightLabel,
    Brush RightFill,
    Brush RightRim,
    string RightToolTip);

/// <summary>
/// BL-166 Rev 13 partial: IEC 60073 20-lamp Unit Annunciator, momentary Lamp Test,
/// zero-scroll Status Readout gauges/bargraph, COMMS_LOSS '---' masking, ECS &amp; Drivetrain CMS
/// hero strips, Position hero stack, and Rotor Lock Pin / Indexing / Manual Feather / Pitch Exercise commands.
/// </summary>
public sealed partial class TurbineDetailViewModel
{
    // Canonical IEC 60073 flat zero-gradient lamp brushes (identical across Dark & WinCC Light).
    private static readonly SolidColorBrush IecRedLit = FreezeHex(0xEF, 0x44, 0x44);
    private static readonly SolidColorBrush IecRedRim = FreezeHex(0xFC, 0xA5, 0xA5);
    private static readonly SolidColorBrush IecRedOff = FreezeHex(0x45, 0x1A, 0x1C);
    private static readonly SolidColorBrush IecRedOffRim = FreezeHex(0x6B, 0x27, 0x2A);

    private static readonly SolidColorBrush IecYellowLit = FreezeHex(0xFA, 0xCC, 0x15);
    private static readonly SolidColorBrush IecYellowRim = FreezeHex(0xFE, 0xF0, 0x8A);
    private static readonly SolidColorBrush IecYellowOff = FreezeHex(0x4A, 0x3D, 0x12);
    private static readonly SolidColorBrush IecYellowOffRim = FreezeHex(0x6E, 0x5B, 0x1C);

    private static readonly SolidColorBrush IecGreenLit = FreezeHex(0x22, 0xC5, 0x5E);
    private static readonly SolidColorBrush IecGreenRim = FreezeHex(0x4A, 0xDE, 0x80);
    private static readonly SolidColorBrush IecGreenOff = FreezeHex(0x13, 0x3A, 0x24);
    private static readonly SolidColorBrush IecGreenOffRim = FreezeHex(0x21, 0x5B, 0x3A);

    private static readonly SolidColorBrush IecWhiteLit = FreezeHex(0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush IecWhiteRim = FreezeHex(0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush IecWhiteOff = FreezeHex(0x2A, 0x31, 0x3A);
    private static readonly SolidColorBrush IecWhiteOffRim = FreezeHex(0x43, 0x4D, 0x59);

    private static SolidColorBrush FreezeHex(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static (Brush Fill, Brush Rim) ResolveIecBrush(IecLampColor color, bool lit) => color switch
    {
        IecLampColor.Red => lit ? (IecRedLit, IecRedRim) : (IecRedOff, IecRedOffRim),
        IecLampColor.Yellow => lit ? (IecYellowLit, IecYellowRim) : (IecYellowOff, IecYellowOffRim),
        IecLampColor.Green => lit ? (IecGreenLit, IecGreenRim) : (IecGreenOff, IecGreenOffRim),
        _ => lit ? (IecWhiteLit, IecWhiteRim) : (IecWhiteOff, IecWhiteOffRim)
    };

    private bool _isLampTestActive;
    private bool _isRailCommsLoss;
    private bool _isRotorRpmCommsLoss;
    private bool _isWindCommsLoss;
    private bool _isYawCommsLoss;
    private bool _isPitchCommsLoss;
    private string _railRunModeText = "NOMINAL";
    private string _railOutputCapText = "100%";
    private double _railRotorRpmValue;
    private double _railRotorRpmMax = 20.0;
    private double _railWindSpeedValue;
    private double _railCutInMps = 3.0;
    private double _railRatedWindMps = 11.5;
    private double _railCutOutMps = 25.0;
    private double _railYawAzimuthValue;
    private double _railWindDirectionValue;
    private double? _railCommandedYawValue;
    private double _railBladePitchValue;
    private bool _railIsFeathered;
    private double _railActivePowerMw;
    private double _railRatedPowerMw = 3.0;
    private double _railMaxRatingPct = 100.0;

    // Position tab hero + balanced 4x4 KV + Rotor/Pitch dials
    private string _positionWindDirText = "0°";
    private string _positionWindSpeedText = "0.0 m/s";
    private string _positionCommandedYawNumberText = "0°";
    private string _positionYawErrorNumberText = "0.0°";
    private string _positionWakeOffsetBadgeText = string.Empty;
    private Visibility _positionWakeOffsetBadgeVisibility = Visibility.Collapsed;
    private string _positionNacelleYawText = "0°";
    private string _positionYawBrakeStateText = "ENGAGED";
    private double _positionRotorHubAzimuthValue;
    private bool _positionRotorLockPinEngaged;
    private string _positionRotorHubAzimuthText = "0° (0/120/240)";
    private string _positionRotorBrakeStateText = "RELEASED";
    private string _positionRotorLockPinText = "DISENGAGED";
    private string _positionRotorBrakeWearText = "0.0%";
    private string _positionRotorBrakeTempText = "24.0 °C";
    private double _positionBladePitchValue;
    private bool _positionIsFeathered;
    private string _positionBladePitchText = "0.0°";
    private string _positionPitchAsymmetryText = "Δ0.2°";
    private string _positionPitchReserveText = "98%";
    private string _positionProfilePitchOffsetText = "0.0°";
    private string _positionActuatorModeText = "AUTO";

    // Position tab new control gating
    private bool _canToggleRotorLockPin;
    private bool _canEngageRotorLockPin;
    private bool _canReleaseRotorLockPin;
    private bool _canIndexRotor;
    private bool _canToggleManualFeather = true;
    private bool _canRunPitchExercise;
    private string _rotorLockPinToolTip = string.Empty;
    private string _rotorIndexToolTip = string.Empty;
    private string _manualFeatherToolTip = string.Empty;
    private string _pitchExerciseToolTip = string.Empty;

    // ECS & Drivetrain CMS hero strips
    private string _ecsNenvControllerIdText = "[TUR-001-IO-NENV]";
    private string _ecsDrvtControllerIdText = "[TUR-001-IO-DRVT]";
    private string _ecsNacelleAmbientText = "24.0 °C";
    private string _ecsNacelleHumidityText = "46%";
    private string _ecsBladeIceText = "0.0%";
    private string _ecsAcousticNoiseText = "42.0 dBA";
    private string _ecsAirSmokeText = "CLEAR";

    // Additional _Settings menu bidirectional IsChecked flags
    private bool _isWakeSteerMinus15Selected;
    private bool _isWakeSteerMinus5Selected;
    private bool _isWakeSteerPlus5Selected;
    private bool _isWakeSteerPlus15Selected;
    private bool _isPitchAlgoBalancedSelected = true;
    private bool _isPitchAlgoWakeRecoverySelected;
    private bool _isPitchAlgoLowWindBoostSelected;
    private bool _isPitchAlgoHighWindShedSelected;
    private bool _isPitchAlgoAggressiveSelected;
    private bool _isPitchAlgoConservativeSelected;

    public ObservableCollection<AnnunciatorLampPairRow> UnitAnnunciatorRows { get; } = new();

    public RelayCommand EngageRotorLockPinCommand { get; private set; } = null!;
    public RelayCommand ReleaseRotorLockPinCommand { get; private set; } = null!;
    public RelayCommand IndexRotorCommand { get; private set; } = null!;
    public RelayCommand SetManualFeatherCommand { get; private set; } = null!;
    public RelayCommand RunPitchExerciseCommand { get; private set; } = null!;
    public RelayCommand SetPitchProfileCommand { get; private set; } = null!;

    public ActionButtonLifecycleState YawM5ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState YawP5ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState RotorPinEngageActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState RotorPinReleaseActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState RotorIndex0ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState RotorIndex60ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState RotorJog15ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AutoPitchActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ManualFeatherActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState PitchExerciseActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public bool IsLampTestActive
    {
        get => _isLampTestActive;
        set
        {
            if (SetProperty(ref _isLampTestActive, value))
            {
                var unit = _lastSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase));
                if (unit is not null)
                {
                    RefreshUnitAnnunciator(_lastSnapshot, unit, ActiveModelPreset?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(unit.Archetype));
                }
            }
        }
    }

    public bool IsRailCommsLoss { get => _isRailCommsLoss; private set => SetProperty(ref _isRailCommsLoss, value); }
    public string RailRunModeText { get => _railRunModeText; private set => SetProperty(ref _railRunModeText, value); }
    public string RailOutputCapText { get => _railOutputCapText; private set => SetProperty(ref _railOutputCapText, value); }
    public double RailRotorRpmValue { get => _railRotorRpmValue; private set => SetProperty(ref _railRotorRpmValue, value); }
    public double RailRotorRpmMax { get => _railRotorRpmMax; private set => SetProperty(ref _railRotorRpmMax, value); }
    public double RailWindSpeedValue { get => _railWindSpeedValue; private set => SetProperty(ref _railWindSpeedValue, value); }
    public double RailCutInMps { get => _railCutInMps; private set => SetProperty(ref _railCutInMps, value); }
    public double RailRatedWindMps { get => _railRatedWindMps; private set => SetProperty(ref _railRatedWindMps, value); }
    public double RailCutOutMps { get => _railCutOutMps; private set => SetProperty(ref _railCutOutMps, value); }
    public double RailYawAzimuthValue { get => _railYawAzimuthValue; private set => SetProperty(ref _railYawAzimuthValue, value); }
    public double RailWindDirectionValue { get => _railWindDirectionValue; private set => SetProperty(ref _railWindDirectionValue, value); }
    public double? RailCommandedYawValue { get => _railCommandedYawValue; private set => SetProperty(ref _railCommandedYawValue, value); }
    public double RailBladePitchValue { get => _railBladePitchValue; private set => SetProperty(ref _railBladePitchValue, value); }
    public bool RailIsFeathered { get => _railIsFeathered; private set => SetProperty(ref _railIsFeathered, value); }
    public double RailActivePowerMw { get => _railActivePowerMw; private set => SetProperty(ref _railActivePowerMw, value); }
    public double RailRatedPowerMw { get => _railRatedPowerMw; private set => SetProperty(ref _railRatedPowerMw, value); }
    public double RailMaxRatingPct { get => _railMaxRatingPct; private set => SetProperty(ref _railMaxRatingPct, value); }

    public string PositionWindDirText { get => _positionWindDirText; private set => SetProperty(ref _positionWindDirText, value); }
    public string PositionWindSpeedText { get => _positionWindSpeedText; private set => SetProperty(ref _positionWindSpeedText, value); }
    public string PositionCommandedYawNumberText { get => _positionCommandedYawNumberText; private set => SetProperty(ref _positionCommandedYawNumberText, value); }
    public string PositionYawErrorNumberText { get => _positionYawErrorNumberText; private set => SetProperty(ref _positionYawErrorNumberText, value); }
    public string PositionWakeOffsetBadgeText { get => _positionWakeOffsetBadgeText; private set => SetProperty(ref _positionWakeOffsetBadgeText, value); }
    public Visibility PositionWakeOffsetBadgeVisibility { get => _positionWakeOffsetBadgeVisibility; private set => SetProperty(ref _positionWakeOffsetBadgeVisibility, value); }
    public string PositionNacelleYawText { get => _positionNacelleYawText; private set => SetProperty(ref _positionNacelleYawText, value); }
    public string PositionYawBrakeStateText { get => _positionYawBrakeStateText; private set => SetProperty(ref _positionYawBrakeStateText, value); }
    public double PositionRotorHubAzimuthValue { get => _positionRotorHubAzimuthValue; private set => SetProperty(ref _positionRotorHubAzimuthValue, value); }
    public bool PositionRotorLockPinEngaged { get => _positionRotorLockPinEngaged; private set => SetProperty(ref _positionRotorLockPinEngaged, value); }
    public string PositionRotorHubAzimuthText { get => _positionRotorHubAzimuthText; private set => SetProperty(ref _positionRotorHubAzimuthText, value); }
    public string PositionRotorBrakeStateText { get => _positionRotorBrakeStateText; private set => SetProperty(ref _positionRotorBrakeStateText, value); }
    public string PositionRotorLockPinText { get => _positionRotorLockPinText; private set => SetProperty(ref _positionRotorLockPinText, value); }
    public string PositionRotorBrakeWearText { get => _positionRotorBrakeWearText; private set => SetProperty(ref _positionRotorBrakeWearText, value); }
    public string PositionRotorBrakeTempText { get => _positionRotorBrakeTempText; private set => SetProperty(ref _positionRotorBrakeTempText, value); }
    public double PositionBladePitchValue { get => _positionBladePitchValue; private set => SetProperty(ref _positionBladePitchValue, value); }
    public bool PositionIsFeathered { get => _positionIsFeathered; private set => SetProperty(ref _positionIsFeathered, value); }
    public string PositionBladePitchText { get => _positionBladePitchText; private set => SetProperty(ref _positionBladePitchText, value); }
    public string PositionPitchAsymmetryText { get => _positionPitchAsymmetryText; private set => SetProperty(ref _positionPitchAsymmetryText, value); }
    public string PositionPitchReserveText { get => _positionPitchReserveText; private set => SetProperty(ref _positionPitchReserveText, value); }
    public string PositionProfilePitchOffsetText { get => _positionProfilePitchOffsetText; private set => SetProperty(ref _positionProfilePitchOffsetText, value); }
    public string PositionActuatorModeText { get => _positionActuatorModeText; private set => SetProperty(ref _positionActuatorModeText, value); }

    public bool CanToggleRotorLockPin { get => _canToggleRotorLockPin; private set => SetProperty(ref _canToggleRotorLockPin, value); }
    public bool CanEngageRotorLockPin { get => _canEngageRotorLockPin; private set { if (SetProperty(ref _canEngageRotorLockPin, value)) EngageRotorLockPinCommand.RaiseCanExecuteChanged(); } }
    public bool CanReleaseRotorLockPin { get => _canReleaseRotorLockPin; private set { if (SetProperty(ref _canReleaseRotorLockPin, value)) ReleaseRotorLockPinCommand.RaiseCanExecuteChanged(); } }
    public bool CanIndexRotor { get => _canIndexRotor; private set { if (SetProperty(ref _canIndexRotor, value)) IndexRotorCommand.RaiseCanExecuteChanged(); } }
    public bool CanToggleManualFeather { get => _canToggleManualFeather; private set { if (SetProperty(ref _canToggleManualFeather, value)) SetManualFeatherCommand.RaiseCanExecuteChanged(); } }
    public bool CanRunPitchExercise { get => _canRunPitchExercise; private set { if (SetProperty(ref _canRunPitchExercise, value)) RunPitchExerciseCommand.RaiseCanExecuteChanged(); } }
    public string RotorLockPinToolTip { get => _rotorLockPinToolTip; private set => SetProperty(ref _rotorLockPinToolTip, value); }
    public string RotorIndexToolTip { get => _rotorIndexToolTip; private set => SetProperty(ref _rotorIndexToolTip, value); }
    public string ManualFeatherToolTip { get => _manualFeatherToolTip; private set => SetProperty(ref _manualFeatherToolTip, value); }
    public string PitchExerciseToolTip { get => _pitchExerciseToolTip; private set => SetProperty(ref _pitchExerciseToolTip, value); }

    public string EcsNenvControllerIdText { get => _ecsNenvControllerIdText; private set => SetProperty(ref _ecsNenvControllerIdText, value); }
    public string EcsDrvtControllerIdText { get => _ecsDrvtControllerIdText; private set => SetProperty(ref _ecsDrvtControllerIdText, value); }
    public string EcsNacelleAmbientText { get => _ecsNacelleAmbientText; private set => SetProperty(ref _ecsNacelleAmbientText, value); }
    public string EcsNacelleHumidityText { get => _ecsNacelleHumidityText; private set => SetProperty(ref _ecsNacelleHumidityText, value); }
    public string EcsBladeIceText { get => _ecsBladeIceText; private set => SetProperty(ref _ecsBladeIceText, value); }
    public string EcsAcousticNoiseText { get => _ecsAcousticNoiseText; private set => SetProperty(ref _ecsAcousticNoiseText, value); }
    public string EcsAirSmokeText { get => _ecsAirSmokeText; private set => SetProperty(ref _ecsAirSmokeText, value); }

    public bool IsWakeSteerMinus15Selected { get => _isWakeSteerMinus15Selected; private set => SetProperty(ref _isWakeSteerMinus15Selected, value); }
    public bool IsWakeSteerMinus5Selected { get => _isWakeSteerMinus5Selected; private set => SetProperty(ref _isWakeSteerMinus5Selected, value); }
    public bool IsWakeSteerPlus5Selected { get => _isWakeSteerPlus5Selected; private set => SetProperty(ref _isWakeSteerPlus5Selected, value); }
    public bool IsWakeSteerPlus15Selected { get => _isWakeSteerPlus15Selected; private set => SetProperty(ref _isWakeSteerPlus15Selected, value); }
    public bool IsPitchAlgoBalancedSelected { get => _isPitchAlgoBalancedSelected; private set => SetProperty(ref _isPitchAlgoBalancedSelected, value); }
    public bool IsPitchAlgoWakeRecoverySelected { get => _isPitchAlgoWakeRecoverySelected; private set => SetProperty(ref _isPitchAlgoWakeRecoverySelected, value); }
    public bool IsPitchAlgoLowWindBoostSelected { get => _isPitchAlgoLowWindBoostSelected; private set => SetProperty(ref _isPitchAlgoLowWindBoostSelected, value); }
    public bool IsPitchAlgoHighWindShedSelected { get => _isPitchAlgoHighWindShedSelected; private set => SetProperty(ref _isPitchAlgoHighWindShedSelected, value); }
    public bool IsPitchAlgoAggressiveSelected { get => _isPitchAlgoAggressiveSelected; private set => SetProperty(ref _isPitchAlgoAggressiveSelected, value); }
    public bool IsPitchAlgoConservativeSelected { get => _isPitchAlgoConservativeSelected; private set => SetProperty(ref _isPitchAlgoConservativeSelected, value); }

    private void InitializeBl166Commands()
    {
        EngageRotorLockPinCommand = new RelayCommand(_ => ExecuteRotorLockPin(engaged: true), _ => CanEngageRotorLockPin);
        ReleaseRotorLockPinCommand = new RelayCommand(_ => ExecuteRotorLockPin(engaged: false), _ => CanReleaseRotorLockPin);
        IndexRotorCommand = new RelayCommand(p => ExecuteRotorIndex(p?.ToString()), _ => CanIndexRotor);
        SetManualFeatherCommand = new RelayCommand(p => ExecuteManualFeather(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)), _ => CanToggleManualFeather);
        RunPitchExerciseCommand = new RelayCommand(_ => ExecutePitchExercise(), _ => CanRunPitchExercise);
        SetPitchProfileCommand = new RelayCommand(p =>
        {
            if (p is string raw && Enum.TryParse<PitchFeatherAlgorithm>(raw, ignoreCase: true, out var algo))
            {
                SelectedPitchAlgorithmSpec = PitchAlgorithmCatalog.Get(algo);
            }
        }, _ => CanChangePitchProfile);
    }

    private void ExecuteRotorLockPin(bool engaged)
    {
        if (engaged ? !CanEngageRotorLockPin : !CanReleaseRotorLockPin) return;
        DispatchDirectUnitCommand(
            CommandType.SET_TURBINE_ROTOR_LOCK_PIN,
            new Dictionary<string, string> { ["engaged"] = engaged ? "true" : "false" },
            engaged ? $"[{_turbineId}] Rotor lock pin engaged." : $"[{_turbineId}] Rotor lock pin released.");
    }

    private void ExecuteRotorIndex(string? spec)
    {
        if (!CanIndexRotor || string.IsNullOrWhiteSpace(spec)) return;
        bool isJog = spec.StartsWith("+", StringComparison.Ordinal) || spec.StartsWith("-", StringComparison.Ordinal);
        string mode = isJog ? "JOG" : "ABSOLUTE";
        string angle = spec.TrimStart('+');
        DispatchDirectUnitCommand(
            CommandType.COMMAND_TURBINE_ROTOR_INDEX,
            new Dictionary<string, string>
            {
                ["mode"] = mode,
                ["angleDeg"] = angle
            },
            isJog ? $"[{_turbineId}] Rotor jog {spec}° queued." : $"[{_turbineId}] Rotor index to {angle}° queued.");
    }

    private void ExecuteManualFeather(bool enabled)
    {
        if (!CanToggleManualFeather) return;
        DispatchDirectUnitCommand(
            CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER,
            new Dictionary<string, string> { ["enabled"] = enabled ? "true" : "false" },
            enabled ? $"[{_turbineId}] Manual feather (88°) engaged." : $"[{_turbineId}] Auto pitch restored.");
    }

    private void ExecutePitchExercise()
    {
        if (!CanRunPitchExercise) return;
        DispatchDirectUnitCommand(
            CommandType.COMMAND_TURBINE_PITCH_EXERCISE,
            new Dictionary<string, string>(),
            $"[{_turbineId}] Full-stroke pitch exercise started.");
    }

    public bool IsRotorRpmCommsLoss { get => _isRotorRpmCommsLoss; private set => SetProperty(ref _isRotorRpmCommsLoss, value); }
    public bool IsWindCommsLoss { get => _isWindCommsLoss; private set => SetProperty(ref _isWindCommsLoss, value); }
    public bool IsYawCommsLoss { get => _isYawCommsLoss; private set => SetProperty(ref _isYawCommsLoss, value); }
    public bool IsPitchCommsLoss { get => _isPitchCommsLoss; private set => SetProperty(ref _isPitchCommsLoss, value); }

    private static bool ResolveIsControllerCommsLoss(ScadaSnapshot snapshot, string controllerModuleId)
    {
        if (snapshot.SystemHealth.Count == 0)
        {
            return false;
        }
        return ScadaSensorStatusBuilder.ResolveControllerHealth(snapshot, def: null, controllerModuleId: controllerModuleId)
            is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;
    }

    private static bool ResolveIsCommsLoss(ScadaSnapshot snapshot, TurbineUnitState unit)
    {
        if (!unit.PlcHeartbeatOk || unit.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING)
        {
            return true;
        }
        if (snapshot.SystemHealth.Count > 0)
        {
            var convDef = ControllerModuleCatalog.ResolveForTurbineComponent(unit.TurbineId, "converter", unit.Archetype);
            if (ScadaSensorStatusBuilder.ResolveControllerHealth(snapshot, convDef) == SupervisionHealthState.COMMS_LOSS)
            {
                return true;
            }
        }
        return false;
    }

    private void RefreshBl166State(
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        TurbineComponentTelemetry tel,
        TurbineModelPreset? modelPreset,
        TurbineModelCapabilities modelCaps,
        TurbineSupervisoryEvaluation eval,
        double localWindMps,
        bool isLoto)
    {
        bool cl = ResolveIsCommsLoss(snapshot, unit);
        var ctrlIds = TurbineControllerIds.For(unit.TurbineId);
        bool rpmCl = cl || ResolveIsControllerCommsLoss(snapshot, ctrlIds.IoDrvt);
        bool windCl = cl || ResolveIsControllerCommsLoss(snapshot, ctrlIds.IoNenv);
        bool yawCl = cl || ResolveIsControllerCommsLoss(snapshot, ctrlIds.PlcYawn);
        bool pitchCl = cl || ResolveIsControllerCommsLoss(snapshot, ctrlIds.PlcPtch);

        IsRailCommsLoss = cl;
        IsRotorRpmCommsLoss = rpmCl;
        IsWindCommsLoss = windCl;
        IsYawCommsLoss = yawCl;
        IsPitchCommsLoss = pitchCl;

        // Run Mode & Output Cap
        RailRunModeText = cl ? "COMMS LOSS" : ActiveCommandBadge;
        RailOutputCapText = cl ? "---" : $"{unit.DerateCapPct:F0}%";

        // 4 zoomed Status Readout gauges (per-model OEM RPM scale + frozen last-known-good values on COMMS_LOSS, BL-182).
        double ratedRpm = modelPreset?.EffectiveRotorPhysics.RatedRotorRpm
            ?? TurbineRotorPhysics.ComputeFallback(unit.RotorDiameterM, unit.RatedPowerMw, unit.Archetype).RatedRotorRpm;
        RailRotorRpmMax = Math.Ceiling(ratedRpm * 1.15);
        RailRotorRpmValue = tel.RotorRpm;
        RailWindSpeedValue = localWindMps;
        RailCutInMps = modelPreset?.CutInWindSpeedMps ?? 3.0;
        RailRatedWindMps = modelPreset?.RatedWindSpeedMps ?? 11.5;
        RailCutOutMps = modelPreset?.CutOutWindSpeedMps ?? 25.0;
        RailYawAzimuthValue = tel.YawAngleDeg;
        RailWindDirectionValue = snapshot.WeatherSite.WindDirectionDeg;
        RailCommandedYawValue = yawCl ? null : CompassCommandedYawDeg;
        RailBladePitchValue = tel.PitchAngleDeg;
        RailIsFeathered = !pitchCl && tel.PitchAngleDeg >= 70.0;

        // Active Power LED Bargraph (driven by tower-base PLC-CONV so 0.0 MW stays visible during nacelle fire!).
        RailActivePowerMw = cl ? 0.0 : unit.ActivePowerMw;
        RailRatedPowerMw = unit.RatedPowerMw;
        RailMaxRatingPct = Math.Max(100.0, modelCaps.FlexibleRatingMaxBoostPct);

        // Per-controller COMMS_LOSS neutral '---' overrides for rail text properties.
        if (cl)
        {
            RailActivePowerText = "---";
            RailActivePowerPctText = "---";
            RailReactiveText = "---";
            RailPowerFactorText = "---";
        }
        if (rpmCl) RailRotorRpmText = "---";
        if (windCl) RailLocalWindText = "---";
        RailYawAzimuthText = yawCl ? "---" : $"{tel.YawAngleDeg:F0}°";
        if (pitchCl) RailBladePitchText = "---";

        // Additional Wake Steering & Pitch Profile _Settings sync
        IsWakeSteerMinus15Selected = Math.Abs(unit.WakeSteeringOffsetDeg - (-15.0)) < 1.0;
        IsWakeSteerMinus5Selected = Math.Abs(unit.WakeSteeringOffsetDeg - (-5.0)) < 1.0;
        IsWakeSteerPlus5Selected = Math.Abs(unit.WakeSteeringOffsetDeg - 5.0) < 1.0;
        IsWakeSteerPlus15Selected = Math.Abs(unit.WakeSteeringOffsetDeg - 15.0) < 1.0;

        var activeAlgo = _pendingPitchAlgorithm ?? unit.PitchAlgorithm;
        IsPitchAlgoBalancedSelected = activeAlgo == PitchFeatherAlgorithm.BALANCED_NOMINAL;
        IsPitchAlgoWakeRecoverySelected = activeAlgo == PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY;
        IsPitchAlgoLowWindBoostSelected = activeAlgo == PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST;
        IsPitchAlgoHighWindShedSelected = activeAlgo == PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED;
        IsPitchAlgoAggressiveSelected = activeAlgo == PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT;
        IsPitchAlgoConservativeSelected = activeAlgo == PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR;
        SetPitchProfileCommand?.RaiseCanExecuteChanged();

        // Position tab: Yaw hero stack (fixed-width '/' pinning handled in XAML)
        PositionWindDirText = windCl ? "---" : $"{snapshot.WeatherSite.WindDirectionDeg:F0}°";
        PositionWindSpeedText = windCl ? "---" : $"{localWindMps:F1} m/s";
        PositionCommandedYawNumberText = yawCl || !CompassCommandedYawDeg.HasValue ? "---" : $"{CompassCommandedYawDeg.Value:F0}°";
        PositionYawErrorNumberText = yawCl ? "---" : $"{tel.YawErrorDeg:+0.0;-0.0;0.0}°";
        bool showWakeBadge = !yawCl && CompassCommandedYawDeg.HasValue && Math.Abs(unit.WakeSteeringOffsetDeg) >= 1.0;
        PositionWakeOffsetBadgeVisibility = showWakeBadge ? Visibility.Visible : Visibility.Collapsed;
        PositionWakeOffsetBadgeText = showWakeBadge ? $"{unit.WakeSteeringOffsetDeg:+0;-0;0}° wake" : string.Empty;
        PositionNacelleYawText = yawCl ? "---" : $"{tel.YawAngleDeg:F0}°";
        bool yawReleased = RailYawSystemStateText is "Untwist" or "Moving";
        PositionYawBrakeStateText = yawCl ? "---" : (yawReleased ? "RELEASED" : "ENGAGED");
        if (yawCl)
        {
            PositionYawErrorText = "---";
            PositionCableTwistText = "---";
            PositionYawBackupBatteryText = "---";
            PositionYawPadReading = "---";
            PositionYawMotorReading = "---";
        }

        // Position tab: Rotor & Blade Pitch dials + readouts (preserve frozen last-known-good angle/pitch on COMMS_LOSS).
        int b1 = ((int)Math.Round(tel.RotorHubAzimuthDeg) % 360 + 360) % 360;
        int b2 = (b1 + 120) % 360;
        int b3 = (b1 + 240) % 360;
        PositionRotorHubAzimuthValue = tel.RotorHubAzimuthDeg;
        PositionRotorLockPinEngaged = !rpmCl && unit.EffectiveRotorLockPinEngaged;
        PositionRotorHubAzimuthText = rpmCl ? "---" : $"{b1}° ({b1}/{b2}/{b3})";
        PositionRotorBrakeStateText = rpmCl ? "---" : (unit.EmergencyStopLockout ? "E-BRAKE" : (tel.HoldingBrakeEngaged ? "ENGAGED" : "RELEASED"));
        PositionRotorLockPinText = rpmCl ? "---" : (unit.EffectiveRotorLockPinEngaged ? "ENGAGED" : "DISENGAGED");
        PositionRotorBrakeWearText = rpmCl ? "---" : $"{tel.BrakePadWearPct:F1}%";
        PositionRotorBrakeTempText = rpmCl ? "---" : $"{tel.BrakeDiscTempC:F1} °C";

        PositionBladePitchValue = tel.PitchAngleDeg;
        PositionIsFeathered = !pitchCl && tel.PitchAngleDeg >= 70.0;
        PositionBladePitchText = pitchCl ? "---" : $"{tel.PitchAngleDeg:F1}°";
        PositionPitchAsymmetryText = pitchCl ? "---" : $"Δ{tel.BladePitchDeltaDeg:F1}°";
        PositionPitchReserveText = pitchCl ? "---" : $"{tel.PitchReservePct:F0}%";
        PositionProfilePitchOffsetText = pitchCl ? "---" : (unit.ManualFeatherOverride ? "OVR 88°" : PitchAlgorithmCatalog.Get(unit.PitchAlgorithm).ShortBadge);
        PositionActuatorModeText = pitchCl ? "---" : (unit.TransitionPhase == TurbineTransitionPhase.PITCH_EXERCISING
            ? "EXERCISING"
            : (unit.ManualFeatherOverride ? "MANUAL FEATHER" : "AUTO"));

        // New Position control eligibility & ACTION_BTN states
        CanToggleRotorLockPin = eval.CanToggleRotorLockPin;
        CanEngageRotorLockPin = eval.CanToggleRotorLockPin && !unit.RotorLockPinEngaged;
        CanReleaseRotorLockPin = eval.CanToggleRotorLockPin && unit.RotorLockPinEngaged && !isLoto;
        CanIndexRotor = eval.CanIndexRotor;
        CanToggleManualFeather = eval.CanToggleManualFeather && !ShowRemoteLockoutScrim;
        CanRunPitchExercise = eval.CanRunPitchExercise;

        RotorLockPinToolTip = eval.CanToggleRotorLockPin
            ? "Engage or release the mechanical rotor lock pin while parked at 0.0 RPM."
            : eval.RotorLockPinDisabledReason;
        RotorIndexToolTip = eval.CanIndexRotor
            ? "Index the stopped rotor hub to a target maintenance azimuth (requires pin released)."
            : eval.RotorIndexDisabledReason;
        ManualFeatherToolTip = ShowRemoteLockoutScrim
            ? RemoteLockoutToolTip
            : (eval.CanToggleManualFeather
                ? "Toggle manual feather (88°) override vs. automatic blade pitch control."
                : eval.ManualFeatherDisabledReason);
        PitchExerciseToolTip = eval.CanRunPitchExercise
            ? "Run parked full-stroke blade pitch exercise (88° → 0° → 88°)."
            : eval.PitchExerciseDisabledReason;

        RotorPinEngageActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ROTOR_PIN:ENGAGE", _turbineId, unit.EffectiveRotorLockPinEngaged);
        RotorPinReleaseActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ROTOR_PIN:RELEASE", _turbineId, !unit.EffectiveRotorLockPinEngaged);
        bool idxActive = unit.TransitionPhase == TurbineTransitionPhase.ROTOR_INDEXING;
        RotorIndex0ActionState = idxActive ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING) : _session.ResolveOneShot("ACTION_BTN:TURBINE:ROTOR_INDEX:ABS_0", _turbineId, false);
        RotorIndex60ActionState = idxActive ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING) : _session.ResolveOneShot("ACTION_BTN:TURBINE:ROTOR_INDEX:ABS_60", _turbineId, false);
        RotorJog15ActionState = idxActive ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING) : _session.ResolveOneShot("ACTION_BTN:TURBINE:ROTOR_INDEX:JOG_15", _turbineId, false);
        AutoPitchActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:PITCH_MODE:AUTO", _turbineId, !unit.ManualFeatherOverride);
        ManualFeatherActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:PITCH_MODE:MANUAL_FEATHER", _turbineId, unit.ManualFeatherOverride);
        PitchExerciseActionState = unit.TransitionPhase == TurbineTransitionPhase.PITCH_EXERCISING
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveOneShot("ACTION_BTN:TURBINE:PITCH_EXERCISE", _turbineId, false);

        OnPropertyChanged(nameof(RotorPinEngageActionState));
        OnPropertyChanged(nameof(RotorPinReleaseActionState));
        OnPropertyChanged(nameof(RotorIndex0ActionState));
        OnPropertyChanged(nameof(RotorIndex60ActionState));
        OnPropertyChanged(nameof(RotorJog15ActionState));
        OnPropertyChanged(nameof(AutoPitchActionState));
        OnPropertyChanged(nameof(ManualFeatherActionState));
        OnPropertyChanged(nameof(PitchExerciseActionState));

        // ECS & Drivetrain CMS hero strips
        var ecsCtrls = TurbineControllerIds.For(unit.TurbineId);
        EcsNenvControllerIdText = $"[{ecsCtrls.IoNenv}]";
        EcsDrvtControllerIdText = $"[{ecsCtrls.IoDrvt}]";
        EcsNacelleAmbientText = cl ? "---" : $"{tel.NacelleAmbientTempC:F1} °C";
        EcsNacelleHumidityText = cl ? "---" : $"{tel.NacelleHumidityPct:F0}%";
        EcsBladeIceText = cl ? "---" : $"{unit.BladeIceAccumulationPct:F1}%";
        EcsAcousticNoiseText = cl ? "---" : $"{tel.AcousticNoiseDba:F1} dBA";
        EcsAirSmokeText = cl ? "---" : (tel.SmokeDetected || unit.NacelleFireActive ? "SMOKE ALARM" : "CLEAR");
        if (cl)
        {
            CmsOilDebrisDisplay = "---";
            CmsFilterDpDisplay = "---";
            CmsVibrationDisplay = "---";
            CmsPredictiveStatusText = "---";
        }

        RefreshUnitAnnunciator(snapshot, unit, modelCaps);
    }

    private void RefreshUnitAnnunciator(ScadaSnapshot snapshot, TurbineUnitState unit, TurbineModelCapabilities modelCaps)
    {
        var tel = unit.SafeTelemetry;
        var pacs = unit.SafeSecurityPacs;
        bool cl = IsRailCommsLoss;
        bool test = IsLampTestActive;
        bool isLoto = unit.LotoLocked;
        bool emgcy = unit.EmergencyStopLockout || snapshot.PlantBessGrid.PlantEmergencyActive;
        bool auxLive = snapshot.PlantBessGrid.AuxBusSource != AuxBusSource.DE_ENERGIZED && !isLoto;
        bool fdrClosed = !isLoto && snapshot.PlantBessGrid.AuxBusSource != AuxBusSource.DE_ENERGIZED;
        bool hasYawBatt = modelCaps.HasYawBackupBattery || unit.HasRetrofit("YAW_BACKUP_BATTERY");
        bool yawBattOn = hasYawBatt && (snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED || unit.YawBackupBatterySocPct < 99.0); // allow-magic: discharging vs full-float lamp indicator
        bool feathered = tel.PitchAngleDeg >= 70.0;
        bool yawReleased = RailYawSystemStateText is "Untwist" or "Moving";
        int mins = Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439);
        bool isNight = mins < 360 || mins >= 1320;
        bool strobeFault = unit.AviationBeaconFaultTick.HasValue;
        bool strobeOn = isNight;
        bool hasUltrasonicBat = unit.HasRetrofit("ULTRASONIC_BAT");
        bool avianActive = snapshot.WeatherSite.AvianCurtailmentActive;
        bool batActive = snapshot.WeatherSite.BatCurtailmentActive;
        bool wildlifeCurtLit = avianActive || (batActive && !hasUltrasonicBat);
        string wildlifeTip = avianActive && batActive
            ? (hasUltrasonicBat ? "AVIAN CURTAIL (BAT BYPASSED)" : "AVIAN & BAT CURTAIL")
            : (avianActive ? "AVIAN CURTAIL"
                : (batActive ? (hasUltrasonicBat ? "BYPASSED (ULTRASONIC BAT)" : "BAT CURTAIL") : "CLEAR"));
        bool isOffshore = snapshot.WeatherSite.SiteAccessMode == SiteAccessMode.OFFSHORE;
        bool isShadowUnit = !isOffshore
            && snapshot.WeatherSite.SafeShadowFlickerAffectedTurbineIds.Contains(unit.TurbineId, StringComparer.OrdinalIgnoreCase);
        bool shadowCurtLit = snapshot.WeatherSite.ShadowFlickerWindowActive && isShadowUnit;
        string shadowTip = isOffshore ? "OFFSHORE N/A" : (shadowCurtLit ? "ACTIVE (AUTO)" : "CLEAR");
        bool heaterActive = modelCaps.HasBladeHeaterSystem && tel.HeatersActive;
        bool hwrtActive = modelCaps.HighWindRideThroughSupported && unit.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH;

        (string Label, IecLampColor Base, bool Lit, IecLampColor Color, string Tip) Make(
            string label, IecLampColor baseColor, bool rawLit, IecLampColor? activeColor, string tipDetail)
        {
            if (test)
            {
                return (label, baseColor, true, baseColor, $"{label}: LAMP TEST");
            }
            if (cl)
            {
                return (label, baseColor, false, baseColor, $"{label}: COMMS LOSS");
            }
            return (label, baseColor, rawLit, activeColor ?? baseColor, $"{label}: {tipDetail}");
        }

        bool bkrTripped = !unit.BreakerClosed && (unit.GroundFaultAlarm || unit.OperationalState == TurbineOperationalState.FAULT_TRIP || unit.CatastrophicFailure || unit.EmergencyStopLockout);
        bool protTrip = unit.OperationalState == TurbineOperationalState.FAULT_TRIP
            || unit.GroundFaultAlarm
            || unit.PitchLockoutActive
            || unit.YawTwistHangFault
            || unit.YawMotorThermalLockout
            || unit.YawBrakeDepletedLockout
            || unit.CatastrophicFailure;

        // Exact locked BL-166 Rev 13 row-major OT hierarchy + Row 11 electrical/protective trip + Row 12 environmental curtailment (12 rows x 2 columns = 24 lamps).
        var pairs = new[]
        {
            (
                Make("Fire Alarm", IecLampColor.Red, unit.NacelleFireActive || tel.SmokeDetected, IecLampColor.Red, unit.NacelleFireActive || tel.SmokeDetected ? "ALARM" : "CLEAR"),
                Make("Emgcy Lockout", IecLampColor.Red, emgcy, IecLampColor.Red, emgcy ? "LOCKED OUT" : "CLEAR")
            ),
            (
                Make("Unit LOTO", IecLampColor.Yellow, isLoto, IecLampColor.Yellow, isLoto ? "LOCKED" : "OPEN"),
                Make("89G Earthing", IecLampColor.Yellow, isLoto, IecLampColor.Yellow, isLoto ? "GROUNDED" : "OPEN")
            ),
            (
                Make("52-WTG Bkr", IecLampColor.Green, unit.BreakerClosed || bkrTripped, bkrTripped ? IecLampColor.Red : IecLampColor.Green, bkrTripped ? (unit.GroundFaultAlarm ? "TRIPPED (ELEC-402)" : "TRIPPED (FAULT)") : (unit.BreakerClosed ? "CLOSED" : "OPEN")),
                Make("52-FDR Bkr", IecLampColor.Green, fdrClosed, IecLampColor.Green, fdrClosed ? "ENERGIZED" : "OPEN")
            ),
            (
                Make("480V Aux Bus", IecLampColor.Green, auxLive, IecLampColor.Green, auxLive ? "ENERGIZED" : "DE-ENERGIZED"),
                Make("Yaw Batt UPS", IecLampColor.Yellow, yawBattOn, IecLampColor.Yellow, hasYawBatt ? $"{unit.YawBackupBatterySocPct:F0}% SoC" : "NOT EQUIPPED")
            ),
            (
                Make("LPS Ground", IecLampColor.Green, true, tel.LpsIntact ? IecLampColor.Green : IecLampColor.Red, tel.LpsIntact ? "INTACT" : "FAULT"),
                Make("Feathered", IecLampColor.Yellow, feathered, IecLampColor.Yellow, feathered ? $"{tel.PitchAngleDeg:F1}°" : "AUTO TRACK")
            ),
            (
                Make("Rotor Pin", IecLampColor.Yellow, unit.EffectiveRotorLockPinEngaged, IecLampColor.Yellow, unit.EffectiveRotorLockPinEngaged ? "ENGAGED" : "DISENGAGED"),
                Make("Rotor Brake", IecLampColor.White, unit.EmergencyStopLockout || tel.HoldingBrakeEngaged, unit.EmergencyStopLockout ? IecLampColor.Red : IecLampColor.White, unit.EmergencyStopLockout ? "E-BRAKE" : (tel.HoldingBrakeEngaged ? "ENGAGED" : "RELEASED"))
            ),
            (
                Make("Yaw Brake", IecLampColor.White, unit.YawBrakeDepletedLockout || unit.YawBrakeDragActive || !yawReleased,
                    unit.YawBrakeDepletedLockout ? IecLampColor.Red : (unit.YawBrakeDragActive ? IecLampColor.Yellow : IecLampColor.White),
                    unit.YawBrakeDepletedLockout ? "DEPLETED" : (unit.YawBrakeDragActive ? "DRAG" : (yawReleased ? "RELEASED" : "ENGAGED"))),
                Make("Intake Damper", IecLampColor.Green, unit.HvacDamperJammed || modelCaps.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT,
                    unit.HvacDamperJammed ? IecLampColor.Red : (unit.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC ? IecLampColor.Yellow : IecLampColor.Green),
                    unit.HvacDamperJammed ? "JAMMED" : (modelCaps.NacelleCoolingType == NacelleCoolingType.PASSIVE_VENT ? "PASSIVE" : unit.HvacRecirculationMode.ToString()))
            ),
            (
                Make("Blade Anti-Ice", IecLampColor.White, unit.BladeHeaterFaulted || heaterActive, unit.BladeHeaterFaulted ? IecLampColor.Red : IecLampColor.White,
                    unit.BladeHeaterFaulted ? "FAULT" : (modelCaps.HasBladeHeaterSystem ? (heaterActive ? "ACTIVE" : unit.BladeHeaterMode.ToString()) : "NOT EQUIPPED")),
                Make("HWRT Mode", IecLampColor.White, hwrtActive, IecLampColor.White, modelCaps.HighWindRideThroughSupported ? (hwrtActive ? "ENABLED" : "STANDARD") : "NOT EQUIPPED")
            ),
            (
                Make("Low-Noise", IecLampColor.White, unit.SafeEnvironmentalOverrides.LowNoiseEnabled, IecLampColor.White, unit.SafeEnvironmentalOverrides.LowNoiseEnabled ? "ON" : "OFF"),
                Make("FAA Strobe", IecLampColor.White, strobeFault || strobeOn, strobeFault ? IecLampColor.Red : IecLampColor.White, strobeFault ? "FAULT" : (strobeOn ? "ON" : "OFF"))
            ),
            (
                Make("Tower Door", IecLampColor.Yellow, pacs.TowerBaseDoorOpen, pacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER ? IecLampColor.Red : IecLampColor.Yellow, pacs.TowerBaseDoorOpen ? "OPEN" : "CLOSED"),
                Make("Nacelle Hatch", IecLampColor.Yellow, pacs.NacelleHatchTamper, pacs.NacelleHatchTamper ? IecLampColor.Red : IecLampColor.Yellow, pacs.NacelleHatchTamper ? "TAMPER" : "CLOSED")
            ),
            (
                Make("Ground Fault", IecLampColor.Red, unit.GroundFaultAlarm, IecLampColor.Red, unit.GroundFaultAlarm ? "TRIPPED (ELEC-402)" : "CLEAR"),
                Make("Prot. Trip", IecLampColor.Red, protTrip, IecLampColor.Red, protTrip ? (unit.GroundFaultAlarm ? "ELEC-402 TRIP" : "FAULT TRIP") : "CLEAR")
            ),
            (
                Make("Wildlife Curt", IecLampColor.White, wildlifeCurtLit, IecLampColor.White, wildlifeTip),
                Make("Shadow Curt", IecLampColor.White, shadowCurtLit, IecLampColor.White, shadowTip)
            )
        };

        var next = new List<AnnunciatorLampPairRow>(pairs.Length);
        foreach (var (l, r) in pairs)
        {
            var (lf, lr) = l.Lit ? ResolveIecBrush(l.Color, true) : ResolveIecBrush(l.Base, false);
            var (rf, rr) = r.Lit ? ResolveIecBrush(r.Color, true) : ResolveIecBrush(r.Base, false);
            next.Add(new AnnunciatorLampPairRow(l.Label, lf, lr, l.Tip, r.Label, rf, rr, r.Tip));
        }
        SyncListInPlace(UnitAnnunciatorRows, next);
    }
}
