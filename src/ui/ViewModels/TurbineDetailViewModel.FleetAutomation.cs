using System.Windows;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed partial class TurbineDetailViewModel
{
    private bool _isRemoteFleetControlled;
    private bool _showRemoteLockoutScrim;
    private bool _canSetRemoteControlMode = true;
    private string _runningProgramName = "Default";
    private string _remoteLockoutToolTip = string.Empty;
    private string _remoteControlModeToolTip = string.Empty;
    private ActionButtonLifecycleState _remoteFleetActionState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _localModeActionState = ActionButtonLifecycleState.CONFIRMED_SELECTED;

    public Action? OpenFleetAutomationRequested { get; set; }
    public RelayCommand SetRemoteControlCommand { get; private set; } = null!;
    public RelayCommand OpenFleetAutomationCommand { get; private set; } = null!;

    public bool IsRemoteFleetControlled { get => _isRemoteFleetControlled; private set => SetProperty(ref _isRemoteFleetControlled, value); }
    public bool ShowRemoteLockoutScrim { get => _showRemoteLockoutScrim; private set => SetProperty(ref _showRemoteLockoutScrim, value); }
    public Visibility RemoteLockoutOverlayVisibility => _showRemoteLockoutScrim ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RunningProgramLinkVisibility => _isRemoteFleetControlled ? Visibility.Visible : Visibility.Collapsed;

    public string RunningProgramName { get => _runningProgramName; private set => SetProperty(ref _runningProgramName, value); }
    public string RunningProgramButtonText => $"Running Program: {_runningProgramName}";
    public string RunningProgramToolTip => $"Open Fleet Automation & Operating Policies console ({_runningProgramName} active).";
    public string RemoteLockoutToolTip { get => _remoteLockoutToolTip; private set => SetProperty(ref _remoteLockoutToolTip, value); }
    public string RemoteControlModeToolTip { get => _remoteControlModeToolTip; private set => SetProperty(ref _remoteControlModeToolTip, value); }

    public bool CanSetRemoteControlMode { get => _canSetRemoteControlMode; private set => SetProperty(ref _canSetRemoteControlMode, value); }
    public ActionButtonLifecycleState RemoteFleetActionState { get => _remoteFleetActionState; private set => SetProperty(ref _remoteFleetActionState, value); }
    public ActionButtonLifecycleState LocalModeActionState { get => _localModeActionState; private set => SetProperty(ref _localModeActionState, value); }

    private void InitializeFleetAutomationCommands()
    {
        SetRemoteControlCommand = new RelayCommand(
            p => ExecuteSetRemoteControl(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)),
            _ => CanSetRemoteControlMode);
        OpenFleetAutomationCommand = new RelayCommand(_ => OpenFleetAutomationRequested?.Invoke());
    }

    private void ExecuteSetRemoteControl(bool enableRemote)
    {
        if (!CanSetRemoteControlMode) return;
        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-rm-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_REMOTE_CONTROL,
            Payload: new Dictionary<string, string> { ["enabled"] = enableRemote ? "true" : "false" }));

        DispatchStatus = res.IsValid
            ? (enableRemote
                ? $"{_turbineId}: Switched to Remote / Fleet ({RunningProgramName})."
                : $"{_turbineId}: Switched to Local (bumpless transfer preserved current setpoints).")
            : (res.RejectionReason ?? "Command rejected.");
    }

    private void UpdateFleetAutomationState(TurbineUnitState unit, FleetAutomationState fleetAuto, bool isUnitNonCommandable)
    {
        string progName = FleetAutomationState.FormatProgramDisplayName(fleetAuto.ActiveProgram);
        bool isRemote = unit.RemoteFleetControl;
        bool showScrim = isRemote && !isUnitNonCommandable;
        bool canToggleMode = !isUnitNonCommandable;

        IsRemoteFleetControlled = isRemote;
        ShowRemoteLockoutScrim = showScrim;
        RunningProgramName = progName;
        RemoteLockoutToolTip = showScrim
            ? $"Controlled by Remote / Fleet (Running Program: {progName}). Switch REMOTE CONTROL to Local to edit."
            : string.Empty;
        CanSetRemoteControlMode = canToggleMode;
        RemoteControlModeToolTip = canToggleMode
            ? "Switch between Remote / Fleet automation and Local unit control (bumpless transfer preserves active setpoints)."
            : $"Cannot change Remote Control while {unit.TurbineId} is non-commandable (clear LOTO, E-Stop, fault, or comms loss first).";

        RemoteFleetActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:REMOTE_CONTROL:REMOTE", _turbineId, isRemote);
        LocalModeActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:REMOTE_CONTROL:LOCAL", _turbineId, !isRemote);

        OnPropertyChanged(nameof(RemoteLockoutOverlayVisibility));
        OnPropertyChanged(nameof(RunningProgramLinkVisibility));
        OnPropertyChanged(nameof(RunningProgramButtonText));
        OnPropertyChanged(nameof(RunningProgramToolTip));
        SetRemoteControlCommand?.RaiseCanExecuteChanged();
    }

    private static bool IsUnitNonCommandableForRemote(TurbineUnitState u) =>
        TurbineLockoutPolicy.HasLoto(u.LockoutReasons)
        || TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(u.LockoutReasons)
        || TurbineLockoutPolicy.HasHardwareFaultLockout(u.LockoutReasons)
        || (u.LockoutReasons & TurbineLockoutPolicy.SoftResettableTripMask) != 0
        || u.BearingOverridableTripActive
        || !u.PlcHeartbeatOk
        || u.OperationalState == TurbineOperationalState.FAULT_TRIP
        || u.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;
}
