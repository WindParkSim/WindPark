using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed partial class TurbineDetailViewModel
{
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextMuted;

    // ---- BL-137: Multi-Loop Cooling Subcomponents ----
    private bool _hasGearboxCoolingLoop = true;
    private bool _hasConverterGlycolLoop = true;
    private bool _hasFactoryCoolerTop;
    private bool _hasDualRedundantCoolingPumps = true;
    private bool _canControlCoolingLoops;
    private string _coolingControlToolTip = string.Empty;

    private string _gbxCoolingCtrlId = "[TUR-001-IO-DRVT]";
    private string _gbxCoolingDescText = "Oil-to-Air Cooler • Dual Pump";
    private string _gbxCoolingReadoutText = "Flow 96% • Fan ON • PRI";
    private string _gbxCoolingStateText = "AUTO";
    private Brush _gbxCoolingStateBrush = NominalBrush;

    private string _genCoolingCtrlId = "[TUR-001-IO-GENR]";
    private string _genCoolingDescText = "Forced-Air Blowers";
    private string _genCoolingReadoutText = "Flow 98% • Stator 68.0 °C";
    private string _genCoolingStateText = "AUTO";
    private Brush _genCoolingStateBrush = NominalBrush;

    private string _convCoolingCtrlId = "[TUR-001-PLC-CONV]";
    private string _convCoolingDescText = "Liquid Glycol • Dual Pump";
    private string _convCoolingReadoutText = "2.40 bar • Coolant 44.0 °C • PRI";
    private string _convCoolingStateText = "AUTO";
    private Brush _convCoolingStateBrush = NominalBrush;

    private string _coolerTopCtrlId = "[TUR-001-IO-NENV]";
    private string _coolerTopDescText = "Passive Free-Flow Vestas CoolerTop (0 kW fan draw)";
    private string _coolerTopReadoutText = "ΔT 12.0 °C";
    private string _coolerTopStateText = "ONLINE";
    private Brush _coolerTopStateBrush = NominalBrush;

    private bool _isGbxCoolingAutoSelected = true;
    private bool _isGbxCoolingBoostSelected;
    private bool _isGbxPumpPriSelected = true;
    private bool _isGbxPumpStbySelected;
    private bool _isGenCoolingAutoSelected = true;
    private bool _isGenCoolingBoostSelected;
    private bool _isConvCoolingAutoSelected = true;
    private bool _isConvCoolingBoostSelected;
    private bool _isConvPumpPriSelected = true;
    private bool _isConvPumpStbySelected;

    public RelayCommand SetCoolingLoopModeCommand { get; private set; } = null!;
    public RelayCommand SwitchCoolingPumpCommand { get; private set; } = null!;

    public Visibility GearboxCoolingLoopVisibility => _hasGearboxCoolingLoop ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ConverterGlycolLoopVisibility => _hasConverterGlycolLoop ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CoolerTopRowVisibility => _hasFactoryCoolerTop ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DualPumpSwitchVisibility => _hasDualRedundantCoolingPumps ? Visibility.Visible : Visibility.Collapsed;
    public bool CanControlCoolingLoops { get => _canControlCoolingLoops; private set { if (SetProperty(ref _canControlCoolingLoops, value)) { SetCoolingLoopModeCommand?.RaiseCanExecuteChanged(); SwitchCoolingPumpCommand?.RaiseCanExecuteChanged(); } } }
    public bool CanControlGearboxCoolingLoop => _canControlCoolingLoops && _hasGearboxCoolingLoop;
    public bool CanControlDualCoolingPumps => _canControlCoolingLoops && _hasDualRedundantCoolingPumps;
    public bool CanControlGearboxPumpSwitch => _canControlCoolingLoops && _hasGearboxCoolingLoop && _hasDualRedundantCoolingPumps;
    public bool CanControlConverterPumpSwitch => _canControlCoolingLoops && _hasConverterGlycolLoop && _hasDualRedundantCoolingPumps;
    public string CoolingControlToolTip { get => _coolingControlToolTip; private set => SetProperty(ref _coolingControlToolTip, value); }

    public string GbxCoolingCtrlId { get => _gbxCoolingCtrlId; private set => SetProperty(ref _gbxCoolingCtrlId, value); }
    public string GbxCoolingDescText { get => _gbxCoolingDescText; private set => SetProperty(ref _gbxCoolingDescText, value); }
    public string GbxCoolingReadoutText { get => _gbxCoolingReadoutText; private set => SetProperty(ref _gbxCoolingReadoutText, value); }
    public string GbxCoolingStateText { get => _gbxCoolingStateText; private set => SetProperty(ref _gbxCoolingStateText, value); }
    public Brush GbxCoolingStateBrush { get => _gbxCoolingStateBrush; private set => SetProperty(ref _gbxCoolingStateBrush, value); }

    public string GenCoolingCtrlId { get => _genCoolingCtrlId; private set => SetProperty(ref _genCoolingCtrlId, value); }
    public string GenCoolingDescText { get => _genCoolingDescText; private set => SetProperty(ref _genCoolingDescText, value); }
    public string GenCoolingReadoutText { get => _genCoolingReadoutText; private set => SetProperty(ref _genCoolingReadoutText, value); }
    public string GenCoolingStateText { get => _genCoolingStateText; private set => SetProperty(ref _genCoolingStateText, value); }
    public Brush GenCoolingStateBrush { get => _genCoolingStateBrush; private set => SetProperty(ref _genCoolingStateBrush, value); }

    public string ConvCoolingCtrlId { get => _convCoolingCtrlId; private set => SetProperty(ref _convCoolingCtrlId, value); }
    public string ConvCoolingDescText { get => _convCoolingDescText; private set => SetProperty(ref _convCoolingDescText, value); }
    public string ConvCoolingReadoutText { get => _convCoolingReadoutText; private set => SetProperty(ref _convCoolingReadoutText, value); }
    public string ConvCoolingStateText { get => _convCoolingStateText; private set => SetProperty(ref _convCoolingStateText, value); }
    public Brush ConvCoolingStateBrush { get => _convCoolingStateBrush; private set => SetProperty(ref _convCoolingStateBrush, value); }

    public string CoolerTopCtrlId { get => _coolerTopCtrlId; private set => SetProperty(ref _coolerTopCtrlId, value); }
    public string CoolerTopDescText { get => _coolerTopDescText; private set => SetProperty(ref _coolerTopDescText, value); }
    public string CoolerTopReadoutText { get => _coolerTopReadoutText; private set => SetProperty(ref _coolerTopReadoutText, value); }
    public string CoolerTopStateText { get => _coolerTopStateText; private set => SetProperty(ref _coolerTopStateText, value); }
    public Brush CoolerTopStateBrush { get => _coolerTopStateBrush; private set => SetProperty(ref _coolerTopStateBrush, value); }

    public bool IsGbxCoolingAutoSelected { get => _isGbxCoolingAutoSelected; private set => SetProperty(ref _isGbxCoolingAutoSelected, value); }
    public bool IsGbxCoolingBoostSelected { get => _isGbxCoolingBoostSelected; private set => SetProperty(ref _isGbxCoolingBoostSelected, value); }
    public bool IsGbxPumpPriSelected { get => _isGbxPumpPriSelected; private set => SetProperty(ref _isGbxPumpPriSelected, value); }
    public bool IsGbxPumpStbySelected { get => _isGbxPumpStbySelected; private set => SetProperty(ref _isGbxPumpStbySelected, value); }
    public bool IsGenCoolingAutoSelected { get => _isGenCoolingAutoSelected; private set => SetProperty(ref _isGenCoolingAutoSelected, value); }
    public bool IsGenCoolingBoostSelected { get => _isGenCoolingBoostSelected; private set => SetProperty(ref _isGenCoolingBoostSelected, value); }
    public bool IsConvCoolingAutoSelected { get => _isConvCoolingAutoSelected; private set => SetProperty(ref _isConvCoolingAutoSelected, value); }
    public bool IsConvCoolingBoostSelected { get => _isConvCoolingBoostSelected; private set => SetProperty(ref _isConvCoolingBoostSelected, value); }
    public bool IsConvPumpPriSelected { get => _isConvPumpPriSelected; private set => SetProperty(ref _isConvPumpPriSelected, value); }
    public bool IsConvPumpStbySelected { get => _isConvPumpStbySelected; private set => SetProperty(ref _isConvPumpStbySelected, value); }

    public ActionButtonLifecycleState GbxAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState GbxBoostActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState GbxPriPumpActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState GbxStbyPumpActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState GenAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState GenBoostActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ConvAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ConvBoostActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ConvPriPumpActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ConvStbyPumpActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    // ---- BL-114: Restored 9th Drivetrain & Bearings Tab (Zero Arcade HP Bars) ----
    private bool _drivetrainIsGeared = true;
    private string _drivetrainMainBrgRtdDisplay = "52.0 °C";
    private string _drivetrainGenBrgRtdDisplay = "54.0 °C";
    private string _bearingMainIndicatorText = "MBRG-RTD 52.0 °C • CMS 1.40 mm/s";
    private string _bearingGbxIndicatorText = "OIL-DEBRIS 14.0 ppm • OIL-TEMP 58.0 °C";
    private string _bearingGenIndicatorText = "GBRG-RTD 54.0 °C • CMS 1.40 mm/s";
    private string _bearingPitchIndicatorText = "Last Exercise: Day 1 (30d cycle)";
    private string _bearingYawIndicatorText = "YAW-MOT-TMP 28.0 °C • Inspection";
    private string _bearingMainStatusText = "NOMINAL";
    private string _bearingGbxStatusText = "NOMINAL";
    private string _bearingGenStatusText = "NOMINAL";
    private string _bearingPitchStatusText = "CURRENT";
    private string _bearingYawStatusText = "NOMINAL";
    private Brush _bearingMainStatusBrush = NominalBrush;
    private Brush _bearingGbxStatusBrush = NominalBrush;
    private Brush _bearingGenStatusBrush = NominalBrush;
    private Brush _bearingPitchStatusBrush = NominalBrush;
    private Brush _bearingYawStatusBrush = NominalBrush;

    public Visibility DrivetrainGearboxVisibility => _drivetrainIsGeared ? Visibility.Visible : Visibility.Collapsed;
    public string DrivetrainMainBrgRtdDisplay { get => _drivetrainMainBrgRtdDisplay; private set => SetProperty(ref _drivetrainMainBrgRtdDisplay, value); }
    public string DrivetrainGenBrgRtdDisplay { get => _drivetrainGenBrgRtdDisplay; private set => SetProperty(ref _drivetrainGenBrgRtdDisplay, value); }
    public string BearingMainIndicatorText { get => _bearingMainIndicatorText; private set => SetProperty(ref _bearingMainIndicatorText, value); }
    public string BearingGbxIndicatorText { get => _bearingGbxIndicatorText; private set => SetProperty(ref _bearingGbxIndicatorText, value); }
    public string BearingGenIndicatorText { get => _bearingGenIndicatorText; private set => SetProperty(ref _bearingGenIndicatorText, value); }
    public string BearingPitchIndicatorText { get => _bearingPitchIndicatorText; private set => SetProperty(ref _bearingPitchIndicatorText, value); }
    public string BearingYawIndicatorText { get => _bearingYawIndicatorText; private set => SetProperty(ref _bearingYawIndicatorText, value); }
    public string BearingMainStatusText { get => _bearingMainStatusText; private set => SetProperty(ref _bearingMainStatusText, value); }
    public string BearingGbxStatusText { get => _bearingGbxStatusText; private set => SetProperty(ref _bearingGbxStatusText, value); }
    public string BearingGenStatusText { get => _bearingGenStatusText; private set => SetProperty(ref _bearingGenStatusText, value); }
    public string BearingPitchStatusText { get => _bearingPitchStatusText; private set => SetProperty(ref _bearingPitchStatusText, value); }
    public string BearingYawStatusText { get => _bearingYawStatusText; private set => SetProperty(ref _bearingYawStatusText, value); }
    public Brush BearingMainStatusBrush { get => _bearingMainStatusBrush; private set => SetProperty(ref _bearingMainStatusBrush, value); }
    public Brush BearingGbxStatusBrush { get => _bearingGbxStatusBrush; private set => SetProperty(ref _bearingGbxStatusBrush, value); }
    public Brush BearingGenStatusBrush { get => _bearingGenStatusBrush; private set => SetProperty(ref _bearingGenStatusBrush, value); }
    public Brush BearingPitchStatusBrush { get => _bearingPitchStatusBrush; private set => SetProperty(ref _bearingPitchStatusBrush, value); }
    public Brush BearingYawStatusBrush { get => _bearingYawStatusBrush; private set => SetProperty(ref _bearingYawStatusBrush, value); }

    private void InitializePhase4Commands()
    {
        SetCoolingLoopModeCommand = new RelayCommand(p =>
        {
            string[] parts = (p?.ToString() ?? string.Empty).Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length != 2) return;
            DispatchDirectUnitCommand(
                CommandType.SET_COOLING_LOOP_MODE,
                new Dictionary<string, string> { ["loop"] = parts[0], ["mode"] = parts[1] },
                $"{_turbineId}: {parts[0]} cooling loop set to {parts[1]}.");
        }, p =>
        {
            string[] parts = (p?.ToString() ?? string.Empty).Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length != 2) return false;
            return string.Equals(parts[0], "GEARBOX_OIL", StringComparison.OrdinalIgnoreCase)
                ? CanControlGearboxCoolingLoop
                : CanControlCoolingLoops;
        });

        SwitchCoolingPumpCommand = new RelayCommand(p =>
        {
            string[] parts = (p?.ToString() ?? string.Empty).Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length != 2) return;
            DispatchDirectUnitCommand(
                CommandType.SWITCH_COOLING_STANDBY_PUMP,
                new Dictionary<string, string> { ["loop"] = parts[0], ["pump"] = parts[1] },
                $"{_turbineId}: {parts[0]} switched to {parts[1]} pump.");
        }, p =>
        {
            string[] parts = (p?.ToString() ?? string.Empty).Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length != 2) return false;
            return string.Equals(parts[0], "GEARBOX_OIL", StringComparison.OrdinalIgnoreCase)
                ? CanControlGearboxPumpSwitch
                : CanControlConverterPumpSwitch;
        });
    }

    private void ApplyPhase4CoolingSnapshot(
        TurbineUnitState unit,
        TurbineModelCapabilities caps,
        bool isDirectDrive,
        bool stationAuxDeEnergized,
        bool underConstruction)
    {
        var arch = caps.EffectiveCoolingArchitecture(unit.Archetype);
        var tel = unit.SafeTelemetry;
        bool hasExtended = unit.HasRetrofit("HIGH_TEMP_COOLING");

        _hasGearboxCoolingLoop = !isDirectDrive && arch.GearboxCoolingKind != GearboxCoolingKind.NONE;
        _hasConverterGlycolLoop = arch.ConverterCoolingKind == ConverterCoolingKind.LIQUID_GLYCOL_LOOP;
        _hasFactoryCoolerTop = arch.HasFactoryCoolerTop;
        _hasDualRedundantCoolingPumps = arch.HasDualRedundantPumps;
        OnPropertyChanged(nameof(GearboxCoolingLoopVisibility));
        OnPropertyChanged(nameof(ConverterGlycolLoopVisibility));
        OnPropertyChanged(nameof(CoolerTopRowVisibility));
        OnPropertyChanged(nameof(DualPumpSwitchVisibility));
        OnPropertyChanged(nameof(CanControlGearboxCoolingLoop));
        OnPropertyChanged(nameof(CanControlDualCoolingPumps));
        OnPropertyChanged(nameof(CanControlGearboxPumpSwitch));
        OnPropertyChanged(nameof(CanControlConverterPumpSwitch));

        bool blocked = TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(
            unit, "Cooling loop controls", stationAuxDeEnergized, underConstruction, lockWhenParked: false,
            out string blockReason, out _);
        CanControlCoolingLoops = !blocked;
        CoolingControlToolTip = blocked ? blockReason : "Set loop mode (Auto / Manual Boost) or switch standby circulation pump.";

        var coolCtrls = TurbineControllerIds.For(unit.TurbineId);
        GbxCoolingCtrlId = $"[{coolCtrls.IoDrvt}]";
        GenCoolingCtrlId = $"[{coolCtrls.IoGenr}]";
        ConvCoolingCtrlId = $"[{coolCtrls.PlcConv}]";
        CoolerTopCtrlId = $"[{coolCtrls.IoNenv}]";

        bool isCommsLost = !unit.PlcHeartbeatOk;

        // Gearbox oil cooling loop
        GbxCoolingDescText = arch.GearboxCoolingKind == GearboxCoolingKind.COOLERTOP_OIL_LOOP
            ? (arch.HasDualRedundantPumps ? "CoolerTop Oil Loop • Dual Pump" : "CoolerTop Oil Loop • Single Pump")
            : (arch.HasDualRedundantPumps ? "Oil-to-Air Cooler • Dual Pump" : "Oil-to-Air Cooler • Single Pump");
        if (isCommsLost)
        {
            GbxCoolingReadoutText = "COMMS LOSS";
            GbxCoolingStateText = "NO DATA";
            GbxCoolingStateBrush = MutedBrush;
        }
        else
        {
            string fanLabel = arch.CoolerTopKind == CoolerTopKind.VESTAS_PASSIVE_FREE_FLOW
                ? "Passive"
                : (unit.GearboxFanFaulted ? "Fan FAULT" : (tel.GearboxCoolerFanRunning ? "Fan ON" : "Fan STBY"));
            string gbxPumpLbl = unit.GearboxActivePump == CoolingPumpSelection.STANDBY ? "STBY" : "PRI";
            GbxCoolingReadoutText = $"Flow {tel.GearboxOilCoolerFlowPct:F0}% • {fanLabel} • {gbxPumpLbl}";
            if (unit.GearboxPrimaryPumpFaulted && unit.GearboxActivePump == CoolingPumpSelection.PRIMARY)
            {
                GbxCoolingStateText = "PRI FAULT";
                GbxCoolingStateBrush = CriticalBrush;
            }
            else if (unit.GearboxFanFaulted)
            {
                GbxCoolingStateText = "FAN FAULT";
                GbxCoolingStateBrush = CriticalBrush;
            }
            else if (unit.GearboxCoolingMode == CoolingLoopMode.MANUAL_BOOST)
            {
                GbxCoolingStateText = "BOOST";
                GbxCoolingStateBrush = InfoBrush;
            }
            else
            {
                GbxCoolingStateText = unit.GearboxActivePump == CoolingPumpSelection.STANDBY ? "STBY PUMP" : "AUTO";
                GbxCoolingStateBrush = unit.GearboxPrimaryPumpFaulted ? WarningBrush : NominalBrush;
            }
        }

        // Generator cooling loop
        GenCoolingDescText = arch.GeneratorCoolingKind switch
        {
            GeneratorCoolingKind.CLOSED_LOOP_GLYCOL_COOLERTOP => "Closed-Loop Glycol CoolerTop",
            GeneratorCoolingKind.CLOSED_LOOP_AIR_TO_AIR_PLATE => "Closed-Loop Air-to-Air Plate HEX",
            _ => "Forced-Air Blowers"
        };
        if (isCommsLost)
        {
            GenCoolingReadoutText = "COMMS LOSS";
            GenCoolingStateText = "NO DATA";
            GenCoolingStateBrush = MutedBrush;
        }
        else
        {
            GenCoolingReadoutText = $"Flow {tel.CoolingFlowPct:F0}% • Stator {tel.StatorWindingTempC:F1} °C";
            if (unit.GeneratorFanFaulted)
            {
                GenCoolingStateText = "FAN FAULT";
                GenCoolingStateBrush = CriticalBrush;
            }
            else if (unit.GeneratorCoolingMode == CoolingLoopMode.MANUAL_BOOST)
            {
                GenCoolingStateText = "BOOST";
                GenCoolingStateBrush = InfoBrush;
            }
            else
            {
                GenCoolingStateText = "AUTO";
                GenCoolingStateBrush = NominalBrush;
            }
        }

        // Converter glycol cooling loop
        ConvCoolingDescText = arch.HasDualRedundantPumps
            ? "Liquid Glycol Loop • Dual Pump"
            : "Liquid Glycol Loop • Single Pump";
        if (isCommsLost)
        {
            ConvCoolingReadoutText = "COMMS LOSS";
            ConvCoolingStateText = "NO DATA";
            ConvCoolingStateBrush = MutedBrush;
        }
        else
        {
            string convPumpLbl = unit.ConverterActivePump == CoolingPumpSelection.STANDBY ? "STBY" : "PRI";
            ConvCoolingReadoutText = $"{tel.ConverterGlycolPressureBar:F2} bar • Coolant {tel.ConverterCoolantTempC:F1} °C • {convPumpLbl}";
            if (unit.ConverterCoolantLowFault || tel.ConverterGlycolPressureBar <= 0.9)
            {
                ConvCoolingStateText = "LOW PRESS";
                ConvCoolingStateBrush = CriticalBrush;
            }
            else if (unit.ConverterPrimaryPumpFaulted && unit.ConverterActivePump == CoolingPumpSelection.PRIMARY)
            {
                ConvCoolingStateText = "PRI FAULT";
                ConvCoolingStateBrush = CriticalBrush;
            }
            else if (unit.ConverterCoolingMode == CoolingLoopMode.MANUAL_BOOST)
            {
                ConvCoolingStateText = "BOOST";
                ConvCoolingStateBrush = InfoBrush;
            }
            else
            {
                ConvCoolingStateText = unit.ConverterActivePump == CoolingPumpSelection.STANDBY ? "STBY PUMP" : "AUTO";
                ConvCoolingStateBrush = tel.ConverterGlycolPressureBar <= 1.4 || unit.ConverterPrimaryPumpFaulted ? WarningBrush : NominalBrush;
            }
        }

        // External CoolerTop roof radiator
        string extSuffix = hasExtended ? " • Extended (+35%)" : string.Empty;
        CoolerTopDescText = arch.CoolerTopKind == CoolerTopKind.VESTAS_PASSIVE_FREE_FLOW
            ? $"Passive Free-Flow Vestas CoolerTop (0 kW fan draw){extSuffix}"
            : $"External Closed-Loop Liquid-to-Air Radiator{extSuffix}";
        if (isCommsLost)
        {
            CoolerTopReadoutText = "COMMS LOSS";
            CoolerTopStateText = "NO DATA";
            CoolerTopStateBrush = MutedBrush;
        }
        else
        {
            CoolerTopReadoutText = $"ΔT {tel.CoolerTopDeltaTC:F1} °C";
            if (unit.ParkedByOperator || unit.LotoLocked || unit.ActivePowerMw <= 0.05)
            {
                CoolerTopStateText = "STANDBY";
                CoolerTopStateBrush = MutedBrush;
            }
            else if (tel.CoolerTopDeltaTC <= 2.5)
            {
                CoolerTopStateText = "DEGRADED";
                CoolerTopStateBrush = CriticalBrush;
            }
            else if (tel.CoolerTopDeltaTC <= 5.0)
            {
                CoolerTopStateText = "FOULED";
                CoolerTopStateBrush = WarningBrush;
            }
            else
            {
                CoolerTopStateText = "ONLINE";
                CoolerTopStateBrush = NominalBrush;
            }
        }

        IsGbxCoolingAutoSelected = unit.GearboxCoolingMode == CoolingLoopMode.AUTO;
        IsGbxCoolingBoostSelected = unit.GearboxCoolingMode == CoolingLoopMode.MANUAL_BOOST;
        IsGbxPumpPriSelected = unit.GearboxActivePump == CoolingPumpSelection.PRIMARY;
        IsGbxPumpStbySelected = unit.GearboxActivePump == CoolingPumpSelection.STANDBY;
        IsGenCoolingAutoSelected = unit.GeneratorCoolingMode == CoolingLoopMode.AUTO;
        IsGenCoolingBoostSelected = unit.GeneratorCoolingMode == CoolingLoopMode.MANUAL_BOOST;
        IsConvCoolingAutoSelected = unit.ConverterCoolingMode == CoolingLoopMode.AUTO;
        IsConvCoolingBoostSelected = unit.ConverterCoolingMode == CoolingLoopMode.MANUAL_BOOST;
        IsConvPumpPriSelected = unit.ConverterActivePump == CoolingPumpSelection.PRIMARY;
        IsConvPumpStbySelected = unit.ConverterActivePump == CoolingPumpSelection.STANDBY;

        GbxAutoActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_LOOP:GEARBOX_OIL_AUTO", _turbineId, IsGbxCoolingAutoSelected);
        GbxBoostActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_LOOP:GEARBOX_OIL_MANUAL_BOOST", _turbineId, IsGbxCoolingBoostSelected);
        GbxPriPumpActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_PUMP:GEARBOX_OIL_PRIMARY", _turbineId, IsGbxPumpPriSelected);
        GbxStbyPumpActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_PUMP:GEARBOX_OIL_STANDBY", _turbineId, IsGbxPumpStbySelected);
        GenAutoActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_LOOP:GENERATOR_AUTO", _turbineId, IsGenCoolingAutoSelected);
        GenBoostActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_LOOP:GENERATOR_MANUAL_BOOST", _turbineId, IsGenCoolingBoostSelected);
        ConvAutoActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_LOOP:CONVERTER_GLYCOL_AUTO", _turbineId, IsConvCoolingAutoSelected);
        ConvBoostActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_LOOP:CONVERTER_GLYCOL_MANUAL_BOOST", _turbineId, IsConvCoolingBoostSelected);
        ConvPriPumpActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_PUMP:CONVERTER_GLYCOL_PRIMARY", _turbineId, IsConvPumpPriSelected);
        ConvStbyPumpActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:COOLING_PUMP:CONVERTER_GLYCOL_STANDBY", _turbineId, IsConvPumpStbySelected);

        OnPropertyChanged(nameof(GbxAutoActionState));
        OnPropertyChanged(nameof(GbxBoostActionState));
        OnPropertyChanged(nameof(GbxPriPumpActionState));
        OnPropertyChanged(nameof(GbxStbyPumpActionState));
        OnPropertyChanged(nameof(GenAutoActionState));
        OnPropertyChanged(nameof(GenBoostActionState));
        OnPropertyChanged(nameof(ConvAutoActionState));
        OnPropertyChanged(nameof(ConvBoostActionState));
        OnPropertyChanged(nameof(ConvPriPumpActionState));
        OnPropertyChanged(nameof(ConvStbyPumpActionState));
    }

    private void ApplyPhase4BearingsSnapshot(TurbineUnitState unit, bool isDirectDrive, int currentDay)
    {
        var tel = unit.SafeTelemetry;
        bool commsLost = !unit.PlcHeartbeatOk;

        _drivetrainIsGeared = !isDirectDrive;
        OnPropertyChanged(nameof(DrivetrainGearboxVisibility));

        double genMaxC = Math.Max(tel.GenBearingDeTempC, tel.GenBearingNdeTempC);
        DrivetrainMainBrgRtdDisplay = commsLost ? "---" : $"{tel.MainBearingTempC:F1} °C";
        DrivetrainGenBrgRtdDisplay = commsLost ? "---" : $"{genMaxC:F1} °C";

        if (commsLost)
        {
            BearingMainIndicatorText = "COMMS LOSS";
            BearingGbxIndicatorText = "COMMS LOSS";
            BearingGenIndicatorText = "COMMS LOSS";
            BearingPitchIndicatorText = $"Last Exercise: Day {Math.Max(1, unit.LastPitchExerciseDay)}";
            BearingYawIndicatorText = "COMMS LOSS";
            BearingMainStatusText = BearingGbxStatusText = BearingGenStatusText = BearingYawStatusText = "NO DATA";
            BearingMainStatusBrush = BearingGbxStatusBrush = BearingGenStatusBrush = BearingYawStatusBrush = MutedBrush;
            return;
        }

        BearingMainIndicatorText = $"MBRG-RTD {tel.MainBearingTempC:F1} °C • CMS {tel.GearboxVibrationMmS:F2} mm/s";
        if (unit.BearingOverridableTripActive) { BearingMainStatusText = "CHECK TRIP"; BearingMainStatusBrush = WarningBrush; }
        else if (tel.MainBearingTempC >= 88.0) { BearingMainStatusText = "CRITICAL"; BearingMainStatusBrush = CriticalBrush; }
        else if (tel.MainBearingTempC >= 72.0) { BearingMainStatusText = "ELEVATED"; BearingMainStatusBrush = WarningBrush; }
        else { BearingMainStatusText = "NOMINAL"; BearingMainStatusBrush = NominalBrush; }

        BearingGbxIndicatorText = $"OIL-DEBRIS {tel.OilDebrisPpm:F1} ppm • OIL-TEMP {tel.GearboxOilTempC:F1} °C";
        if (tel.OilDebrisPpm >= TurbineSensorDescriptors.OilDebrisCriticalPpm || tel.GearboxOilTempC >= TurbineSensorDescriptors.OilTempCriticalC) { BearingGbxStatusText = "CRITICAL"; BearingGbxStatusBrush = CriticalBrush; }
        else if (tel.OilDebrisPpm >= TurbineSensorDescriptors.OilDebrisWarningPpm || tel.GearboxOilTempC >= TurbineSensorDescriptors.OilTempWarningC) { BearingGbxStatusText = "ELEVATED"; BearingGbxStatusBrush = WarningBrush; }
        else { BearingGbxStatusText = "NOMINAL"; BearingGbxStatusBrush = NominalBrush; }

        BearingGenIndicatorText = $"GBRG-RTD {genMaxC:F1} °C • CMS {tel.GearboxVibrationMmS:F2} mm/s";
        if (genMaxC >= 94.0) { BearingGenStatusText = "CRITICAL"; BearingGenStatusBrush = CriticalBrush; }
        else if (genMaxC >= 78.0) { BearingGenStatusText = "ELEVATED"; BearingGenStatusBrush = WarningBrush; }
        else { BearingGenStatusText = "NOMINAL"; BearingGenStatusBrush = NominalBrush; }

        int exAgeDays = Math.Max(0, currentDay - Math.Max(1, unit.LastPitchExerciseDay));
        BearingPitchIndicatorText = $"Last Exercise: Day {Math.Max(1, unit.LastPitchExerciseDay)} ({exAgeDays}d ago • 30d cycle)";
        if (exAgeDays > 45) { BearingPitchStatusText = "OVERDUE"; BearingPitchStatusBrush = WarningBrush; }
        else if (exAgeDays > 30) { BearingPitchStatusText = "DUE"; BearingPitchStatusBrush = WarningBrush; }
        else { BearingPitchStatusText = "CURRENT"; BearingPitchStatusBrush = NominalBrush; }

        BearingYawIndicatorText = $"YAW-MOT-TMP {tel.YawMotorTempC:F1} °C • Yaw Deck Inspection";
        if (tel.YawMotorTempC >= TurbineSensorDescriptors.YawMotorTempCriticalC) { BearingYawStatusText = "CRITICAL"; BearingYawStatusBrush = CriticalBrush; }
        else if (tel.YawMotorTempC >= TurbineSensorDescriptors.YawMotorTempWarningC) { BearingYawStatusText = "ELEVATED"; BearingYawStatusBrush = WarningBrush; }
        else { BearingYawStatusText = "NOMINAL"; BearingYawStatusBrush = NominalBrush; }
    }
}
