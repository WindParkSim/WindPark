using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class OtControllerChildSensorRow : ObservableBase
{
    private int _channelSlot;
    private string _displayName;
    private string _valueDisplay;
    private string _statusLabel;
    private Brush _statusBrush;

    public OtControllerChildSensorRow(
        int channelSlot,
        string sensorId,
        string displayName,
        string valueDisplay,
        string statusLabel,
        Brush statusBrush)
    {
        _channelSlot = channelSlot;
        SensorId = sensorId;
        _displayName = displayName;
        _valueDisplay = valueDisplay;
        _statusLabel = statusLabel;
        _statusBrush = statusBrush;
    }

    public int ChannelSlot { get => _channelSlot; private set => SetProperty(ref _channelSlot, value); }
    public string SensorId { get; }
    public string DisplayName { get => _displayName; private set => SetProperty(ref _displayName, value); }
    public string ValueDisplay { get => _valueDisplay; private set => SetProperty(ref _valueDisplay, value); }
    public string StatusLabel { get => _statusLabel; private set => SetProperty(ref _statusLabel, value); }
    public Brush StatusBrush { get => _statusBrush; private set => SetProperty(ref _statusBrush, value); }

    public void UpdateFrom(int channelSlot, string displayName, string valueDisplay, string statusLabel, Brush statusBrush)
    {
        ChannelSlot = channelSlot;
        DisplayName = displayName;
        ValueDisplay = valueDisplay;
        StatusLabel = statusLabel;
        StatusBrush = statusBrush;
    }
}

public sealed record OtControllerLogRow(
    string TickDisplay,
    string Code,
    string Category,
    string Summary);

/// <summary>
/// Thread-safe ViewModel for the BL-153 Tier-3 OtControllerDetailWindow.
/// Binds device-class diagnostics, canonical ACTION_BTN controls, child Tier-4 sensors,
/// and bounded event/ANSI SOE logs for a single supervised PLC, RTU, IED, I/O module,
/// PIDS/PACS panel, or OT-IDS gateway.
/// </summary>
public sealed class OtControllerDetailViewModel : ObservableBase
{
    private readonly ISimulationSessionHost _session;
    private readonly string _controllerModuleId;
    private ControllerModuleDefinition _definition;
    private OtControllerRuntimeState _state;
    private ScadaSnapshot _lastSnapshot;
    private bool _hostIsLive;
    private bool _hostLotoLocked;
    private bool _hostFaultedOrFire;

    private string _displayName = string.Empty;
    private string _kindDisplay = string.Empty;
    private string _domainDisplay = string.Empty;
    private string _roleDisplay = string.Empty;
    private string _statusLabel = "ONLINE";
    private Brush _statusBrush = ScadaThemeManager.CurrentPalette.AccentNominal;
    private Brush _statusBg = ScadaThemeManager.CurrentPalette.AccentNomBg;
    private string _childSensorsSummary = "0/0 OK";
    private string _supervisionStateDisplay = "ONLINE";
    private string _faultStateDisplay = "Nominal";
    private string _rebootStateDisplay = "Idle";

    // Device-class diagnostics
    private string _plcOperatingModeDisplay = "RUN";
    private string _plcInterlocksSummary = "Clear";
    private string _plcLastSelfTestDisplay = "Not run";
    private string _rtuPollSuccessDisplay = "100.0%";
    private string _rtuBufferedFramesDisplay = "0 frames";
    private string _rtuBufferStatusDisplay = "Nominal";
    private string _iedTargetAssetDisplay = string.Empty;
    private string _iedAnsi86StatusDisplay = "Clear";
    private string _iedTripDetailDisplay = "No latched protective trip.";
    private bool _canResetAnsi86;
    private string _ioChannelSummaryDisplay = "0 channels";
    private string _ioRoleDisplay = "Telemetry I/O";
    private string _pidsZoneStateDisplay = "Armed";
    private bool _pidsBypassed;
    private string _pacsDoorStateDisplay = "Secured";
    private string _pacsLockdownStateDisplay = "Standard";
    private bool _pacsLockdownActive;
    private string _otIdsSegmentStateDisplay = "Monitoring";
    private string _otIdsBlockedProbesDisplay = "0 blocked";
    private bool _otIdsIsolated;
    private bool _isRebooting;

    // Canonical ACTION_BTN lifecycle states
    private ActionButtonLifecycleState _rebootButtonState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _selfTestButtonState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _forcePollButtonState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _reset86ButtonState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _pidsArmButtonState = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    private ActionButtonLifecycleState _pidsBypassButtonState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _pacsRelockButtonState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _pacsNormalButtonState = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    private ActionButtonLifecycleState _pacsLockdownButtonState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _idsMonitorButtonState = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    private ActionButtonLifecycleState _idsIsolateButtonState = ActionButtonLifecycleState.IDLE;

    private string _statusMessage = "Controller diagnostics loaded.";

    public OtControllerDetailViewModel(ISimulationSessionHost session, string controllerModuleId)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        if (string.IsNullOrWhiteSpace(controllerModuleId))
        {
            throw new ArgumentException("Controller module ID is required.", nameof(controllerModuleId));
        }

        _controllerModuleId = controllerModuleId.Trim();
        _lastSnapshot = _session.CurrentSnapshot;
        _definition = ResolveDefinition(_lastSnapshot, _controllerModuleId);
        _state = new OtControllerRuntimeState(_definition.ControllerModuleId);

        RefreshFromSnapshot(_lastSnapshot);
    }

    public string ControllerModuleId => _definition.ControllerModuleId;
    public ControllerModuleKind Kind => _definition.Kind;
    public string HostEntityId => _definition.HostEntityId;
    public string ComponentKey => _definition.ComponentKey;
    public EngineId OwnerEngine => _definition.OwnerEngine;
    public bool IsControlCritical => OtControllerPolicy.IsControlCritical(_definition);
    public bool RequiresLiveSafeStopConfirmation => IsControlCritical && _hostIsLive;
    public bool CanOpenHostAsset =>
        !string.IsNullOrWhiteSpace(HostEntityId)
        && (HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
            || string.Equals(HostEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase)
            || string.Equals(HostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
            || string.Equals(HostEntityId, "ATS-001", StringComparison.OrdinalIgnoreCase)
            || string.Equals(HostEntityId, "UPS-001", StringComparison.OrdinalIgnoreCase)
            || string.Equals(HostEntityId, "GEN-001", StringComparison.OrdinalIgnoreCase)
            || HostEntityId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase));

    public string DisplayName { get => _displayName; private set => SetProperty(ref _displayName, value); }
    public string KindDisplay { get => _kindDisplay; private set => SetProperty(ref _kindDisplay, value); }
    public string DomainDisplay { get => _domainDisplay; private set => SetProperty(ref _domainDisplay, value); }
    public string RoleDisplay { get => _roleDisplay; private set => SetProperty(ref _roleDisplay, value); }
    public string StatusLabel { get => _statusLabel; private set => SetProperty(ref _statusLabel, value); }
    public Brush StatusBrush { get => _statusBrush; private set => SetProperty(ref _statusBrush, value); }
    public Brush StatusBg { get => _statusBg; private set => SetProperty(ref _statusBg, value); }
    public string ChildSensorsSummary { get => _childSensorsSummary; private set => SetProperty(ref _childSensorsSummary, value); }
    public string SupervisionStateDisplay { get => _supervisionStateDisplay; private set => SetProperty(ref _supervisionStateDisplay, value); }
    public string FaultStateDisplay { get => _faultStateDisplay; private set => SetProperty(ref _faultStateDisplay, value); }
    public string RebootStateDisplay { get => _rebootStateDisplay; private set => SetProperty(ref _rebootStateDisplay, value); }

    public bool IsPlc => _definition.Kind == ControllerModuleKind.PLC;
    public bool IsRtu => _definition.Kind == ControllerModuleKind.RTU;
    public bool IsIed => _definition.Kind == ControllerModuleKind.IED;
    public bool IsIoModule => _definition.Kind == ControllerModuleKind.IO_MODULE;
    public bool IsPidsPanel => _definition.Kind == ControllerModuleKind.PIDS_PACS_PANEL
        && _definition.ControllerModuleId.Contains("PIDS", StringComparison.OrdinalIgnoreCase);
    public bool IsPacsPanel => _definition.Kind == ControllerModuleKind.PIDS_PACS_PANEL
        && _definition.ControllerModuleId.Contains("PACS", StringComparison.OrdinalIgnoreCase);
    public bool IsOtIdsGateway => _definition.Kind == ControllerModuleKind.OT_SECURITY_GATEWAY;

    public Visibility PlcVisibility => IsPlc ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RtuVisibility => IsRtu ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IedVisibility => IsIed ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IoVisibility => IsIoModule ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PidsVisibility => IsPidsPanel ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PacsVisibility => IsPacsPanel ? Visibility.Visible : Visibility.Collapsed;
    public Visibility OtIdsVisibility => IsOtIdsGateway ? Visibility.Visible : Visibility.Collapsed;

    public string PlcOperatingModeDisplay { get => _plcOperatingModeDisplay; private set => SetProperty(ref _plcOperatingModeDisplay, value); }
    public string PlcInterlocksSummary { get => _plcInterlocksSummary; private set => SetProperty(ref _plcInterlocksSummary, value); }
    public string PlcLastSelfTestDisplay { get => _plcLastSelfTestDisplay; private set => SetProperty(ref _plcLastSelfTestDisplay, value); }
    public string RtuPollSuccessDisplay { get => _rtuPollSuccessDisplay; private set => SetProperty(ref _rtuPollSuccessDisplay, value); }
    public string RtuBufferedFramesDisplay { get => _rtuBufferedFramesDisplay; private set => SetProperty(ref _rtuBufferedFramesDisplay, value); }
    public string RtuBufferStatusDisplay { get => _rtuBufferStatusDisplay; private set => SetProperty(ref _rtuBufferStatusDisplay, value); }
    public string IedTargetAssetDisplay { get => _iedTargetAssetDisplay; private set => SetProperty(ref _iedTargetAssetDisplay, value); }
    public string IedAnsi86StatusDisplay { get => _iedAnsi86StatusDisplay; private set => SetProperty(ref _iedAnsi86StatusDisplay, value); }
    public string IedTripDetailDisplay { get => _iedTripDetailDisplay; private set => SetProperty(ref _iedTripDetailDisplay, value); }
    public bool CanResetAnsi86 { get => _canResetAnsi86; private set => SetProperty(ref _canResetAnsi86, value); }
    public string IoChannelSummaryDisplay { get => _ioChannelSummaryDisplay; private set => SetProperty(ref _ioChannelSummaryDisplay, value); }
    public string IoRoleDisplay { get => _ioRoleDisplay; private set => SetProperty(ref _ioRoleDisplay, value); }
    public string PidsZoneStateDisplay { get => _pidsZoneStateDisplay; private set => SetProperty(ref _pidsZoneStateDisplay, value); }
    public bool PidsBypassed { get => _pidsBypassed; private set => SetProperty(ref _pidsBypassed, value); }
    public string PacsDoorStateDisplay { get => _pacsDoorStateDisplay; private set => SetProperty(ref _pacsDoorStateDisplay, value); }
    public string PacsLockdownStateDisplay { get => _pacsLockdownStateDisplay; private set => SetProperty(ref _pacsLockdownStateDisplay, value); }
    public bool PacsLockdownActive { get => _pacsLockdownActive; private set => SetProperty(ref _pacsLockdownActive, value); }
    public string OtIdsSegmentStateDisplay { get => _otIdsSegmentStateDisplay; private set => SetProperty(ref _otIdsSegmentStateDisplay, value); }
    public string OtIdsBlockedProbesDisplay { get => _otIdsBlockedProbesDisplay; private set => SetProperty(ref _otIdsBlockedProbesDisplay, value); }
    public bool OtIdsIsolated { get => _otIdsIsolated; private set => SetProperty(ref _otIdsIsolated, value); }
    public bool IsRebooting { get => _isRebooting; private set => SetProperty(ref _isRebooting, value); }
    public bool IsRebootPendingOrActive =>
        IsRebooting
        || RebootButtonState is ActionButtonLifecycleState.EXECUTING
            or ActionButtonLifecycleState.QUEUED_PAUSED;
    public bool CanIssueLiveCommand => !IsRebootPendingOrActive;
    public string? LiveCommandDisabledToolTip =>
        IsRebootPendingOrActive
            ? $"Command disabled while {ControllerModuleId} watchdog reboot is in progress."
            : null;

    public ActionButtonLifecycleState RebootButtonState { get => _rebootButtonState; private set => SetProperty(ref _rebootButtonState, value); }
    public ActionButtonLifecycleState SelfTestButtonState { get => _selfTestButtonState; private set => SetProperty(ref _selfTestButtonState, value); }
    public ActionButtonLifecycleState ForcePollButtonState { get => _forcePollButtonState; private set => SetProperty(ref _forcePollButtonState, value); }
    public ActionButtonLifecycleState Reset86ButtonState { get => _reset86ButtonState; private set => SetProperty(ref _reset86ButtonState, value); }
    public ActionButtonLifecycleState PidsArmButtonState { get => _pidsArmButtonState; private set => SetProperty(ref _pidsArmButtonState, value); }
    public ActionButtonLifecycleState PidsBypassButtonState { get => _pidsBypassButtonState; private set => SetProperty(ref _pidsBypassButtonState, value); }
    public ActionButtonLifecycleState PacsRelockButtonState { get => _pacsRelockButtonState; private set => SetProperty(ref _pacsRelockButtonState, value); }
    public ActionButtonLifecycleState PacsNormalButtonState { get => _pacsNormalButtonState; private set => SetProperty(ref _pacsNormalButtonState, value); }
    public ActionButtonLifecycleState PacsLockdownButtonState { get => _pacsLockdownButtonState; private set => SetProperty(ref _pacsLockdownButtonState, value); }
    public ActionButtonLifecycleState IdsMonitorButtonState { get => _idsMonitorButtonState; private set => SetProperty(ref _idsMonitorButtonState, value); }
    public ActionButtonLifecycleState IdsIsolateButtonState { get => _idsIsolateButtonState; private set => SetProperty(ref _idsIsolateButtonState, value); }

    public ObservableCollection<OtControllerChildSensorRow> ChildSensors { get; } = new();
    public ObservableCollection<OtControllerLogRow> EventLogEntries { get; } = new();
    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _lastSnapshot = snapshot;
        _definition = ResolveDefinition(snapshot, _controllerModuleId);

        DisplayName = _definition.DisplayName;
        KindDisplay = OtDisplayNaming.FormatControllerKind(_definition.Kind);
        DomainDisplay = OtDisplayNaming.ClassifyControllerDomain(_definition);
        RoleDisplay = IsControlCritical ? "Control-Critical" : "Telemetry / Security";
        IoRoleDisplay = IsControlCritical ? "Safety I/O Module" : "Telemetry I/O Module";

        _state = FindRuntimeState(snapshot, _definition.ControllerModuleId)
            ?? new OtControllerRuntimeState(_definition.ControllerModuleId);

        // Host live / LOTO / fault context
        EvaluateHostState(snapshot);

        // Supervision state
        var supState = SupervisionHealthState.ONLINE;
        if (snapshot.SystemHealth is { Count: > 0 })
        {
            var match = snapshot.SystemHealth.FirstOrDefault(r =>
                string.Equals(r.ModuleId, _definition.SupervisionModuleId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.ModuleId, _definition.ControllerModuleId, StringComparison.OrdinalIgnoreCase));
            if (match is not null) supState = match.HealthState;
        }
        supState = OtControllerPolicy.ResolveSupervisionOverride(_state, supState);

        var pal = ScadaThemeManager.CurrentPalette;
        bool hasOverride = _state.HasActiveOverride;
        string lbl = OtDisplayNaming.FormatSupervisionStatus(supState, hasOverride);
        var (brush, bg) = supState switch
        {
            SupervisionHealthState.ONLINE when hasOverride => (pal.AccentWarn, pal.AccentWarnBg),
            SupervisionHealthState.ONLINE => (pal.AccentNominal, pal.AccentNomBg),
            SupervisionHealthState.DEGRADED => (pal.AccentWarn, pal.AccentWarnBg),
            SupervisionHealthState.ISOLATED_RESTARTING => (pal.AccentInfo, pal.AccentInfoBg),
            SupervisionHealthState.WATCHDOG_FAULT => (pal.AccentCrit, pal.AccentCritBg),
            SupervisionHealthState.COMMS_LOSS => (pal.AccentCrit, pal.AccentCritBg),
            _ => (pal.TextMuted, pal.BgWell)
        };
        StatusLabel = lbl;
        StatusBrush = brush;
        StatusBg = bg;
        SupervisionStateDisplay = supState.ToString().Replace('_', ' ');

        FaultStateDisplay = _state.HardwareFaultActive
            ? "Hardware Fault (Field Service Required)"
            : (_state.SoftFaultActive ? "Soft Fault / Hang" : "Nominal");
        IsRebooting = _state.RebootTicksRemaining > 0;
        RebootStateDisplay = _state.RebootTicksRemaining > 0
            ? $"Rebooting ({_state.RebootTicksRemaining} min left)"
            : "Idle";

        // Child sensors
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot)
            .Where(s => string.Equals(s.ControllerModuleId, _definition.ControllerModuleId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static s => s.SensorId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        int faults = allSensors.Count(static s => s.HealthLevel != ScadaSensorHealthLevel.ONLINE);
        ChildSensorsSummary = faults > 0
            ? $"{allSensors.Count - faults}/{allSensors.Count} OK ({faults} ALM)"
            : $"{allSensors.Count}/{allSensors.Count} OK";
        IoChannelSummaryDisplay = $"{allSensors.Count} wired channel(s), {faults} abnormal";

        var sensorSpecs = new List<(int Slot, string SensorId, string DisplayName, string ValueDisplay, string StatusLabel, Brush StatusBrush)>(allSensors.Count);
        for (int i = 0; i < allSensors.Count; i++)
        {
            var s = allSensors[i];
            var sBrush = s.HealthLevel switch
            {
                ScadaSensorHealthLevel.ONLINE => pal.AccentNominal,
                ScadaSensorHealthLevel.WARNING => pal.AccentWarn,
                ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => pal.AccentCrit,
                _ => pal.TextSecondary
            };
            sensorSpecs.Add((
                Slot: i + 1,
                SensorId: s.SensorId,
                DisplayName: s.SensorName,
                ValueDisplay: s.CurrentValueDisplay,
                StatusLabel: s.StatusLabel,
                StatusBrush: sBrush));
        }
        ObservableCollectionSync.SyncByKey(
            ChildSensors,
            sensorSpecs,
            sourceKey: static s => s.SensorId,
            rowKey: static r => r.SensorId,
            createRow: static s => new OtControllerChildSensorRow(s.Slot, s.SensorId, s.DisplayName, s.ValueDisplay, s.StatusLabel, s.StatusBrush),
            updateRow: static (row, s) => row.UpdateFrom(s.Slot, s.DisplayName, s.ValueDisplay, s.StatusLabel, s.StatusBrush),
            keyComparer: StringComparer.OrdinalIgnoreCase);

        // PLC diagnostics
        PlcOperatingModeDisplay = _state.RebootTicksRemaining > 0
            ? "REBOOTING"
            : (_hostLotoLocked ? "LOTO_INHIBIT" : (_hostFaultedOrFire || _state.HardwareFaultActive ? "FAULT_STOP" : "RUN"));
        PlcInterlocksSummary = _hostLotoLocked
            ? "Host LOTO engaged"
            : (_hostFaultedOrFire ? "Host fault/safety lockout active" : "Clear");
        PlcLastSelfTestDisplay = _state.LastSelfTestTick > 0 && !string.IsNullOrWhiteSpace(_state.LastSelfTestSummary)
            ? $"T{_state.LastSelfTestTick}: {_state.LastSelfTestSummary}"
            : "No self-test recorded";

        // RTU diagnostics
        RtuPollSuccessDisplay = $"{_state.PollSuccessPct:F1}%";
        RtuBufferedFramesDisplay = $"{_state.BufferedFrameCount} frame(s)";
        RtuBufferStatusDisplay = _state.BufferStalled ? "Buffer Stalled" : "Nominal";

        // IED diagnostics
        IedTargetAssetDisplay = _definition.HostEntityId;
        if (_state.Ansi86LockoutLatched)
        {
            string code = string.IsNullOrWhiteSpace(_state.Ansi86TripCode) ? "86" : _state.Ansi86TripCode;
            IedAnsi86StatusDisplay = _state.Ansi86PermanentFault
                ? $"LATCHED ({code}, Permanent)"
                : $"LATCHED ({code}, Transient)";
            IedTripDetailDisplay = _state.Ansi86TripSummary ?? $"ANSI {code} lockout active on {_definition.HostEntityId}.";
        }
        else
        {
            IedAnsi86StatusDisplay = "Clear";
            IedTripDetailDisplay = "No latched protective trip.";
        }
        CanResetAnsi86 = _state.Ansi86LockoutLatched
            && !_state.Ansi86PermanentFault
            && !_hostFaultedOrFire
            && !_state.HardwareFaultActive
            && !_state.SoftFaultActive
            && CanIssueLiveCommand;

        // PIDS / PACS / OT-IDS diagnostics
        PidsBypassed = _state.PidsZoneBypassed;
        PidsZoneStateDisplay = _state.PidsZoneBypassed ? "Bypassed (Shunted)" : "Armed";

        string pacsKey = _definition.HostEntityId.ToUpperInvariant() switch
        {
            "GAT-001" => WeatherSensorIds.Gat1Pacs,
            "GAT-002" => WeatherSensorIds.Gat2Pacs,
            "ADM-001" => WeatherSensorIds.Adm1Pacs,
            _ => string.Empty
        };
        var zoneStatuses = snapshot.WeatherSite.SafeSiteSecurity.ZoneStatuses;
        PacsDoorStateDisplay = zoneStatuses.TryGetValue(pacsKey, out var zs)
            ? zs.ToString().Replace('_', ' ')
            : "Secured";
        PacsLockdownActive = _state.PacsAccessLockdown;
        PacsLockdownStateDisplay = _state.PacsAccessLockdown ? "Access Lockdown" : "Standard";

        OtIdsIsolated = _state.OtIdsSegmentIsolated;
        OtIdsSegmentStateDisplay = _state.OtIdsSegmentIsolated ? "Segment Isolated" : "Monitoring";
        OtIdsBlockedProbesDisplay = $"{_state.OtIdsBlockedProbeCount} blocked";

        // Bounded event / SOE log (newest first)
        var rawLog = _state.SafeEventLog;
        var logRows = new List<OtControllerLogRow>(rawLog.Count);
        for (int i = rawLog.Count - 1; i >= 0; i--)
        {
            var e = rawLog[i];
            logRows.Add(new OtControllerLogRow($"T{e.Tick}", e.Code, e.Category, e.Summary));
        }
        ObservableCollectionSync.SyncInPlace(EventLogEntries, logRows);

        RefreshActionButtonStates();
    }

    public void RefreshActionButtonStates()
    {
        string ctrlToken = SanitizeToken(ControllerModuleId);
        RebootButtonState = _session.ResolveOneShot($"ACTION_BTN:OT_CTRL:REBOOT:{ctrlToken}", ControllerModuleId, IsRebooting);

        bool liveAllowed = CanIssueLiveCommand;
        OnPropertyChanged(nameof(IsRebootPendingOrActive));
        OnPropertyChanged(nameof(CanIssueLiveCommand));
        OnPropertyChanged(nameof(LiveCommandDisabledToolTip));

        CanResetAnsi86 = _state.Ansi86LockoutLatched
            && !_state.Ansi86PermanentFault
            && !_hostFaultedOrFire
            && !_state.HardwareFaultActive
            && !_state.SoftFaultActive
            && liveAllowed;

        if (!liveAllowed)
        {
            // Force sibling one-shots to IDLE so WPF detaches any lingering 3x completion flash storyboard immediately.
            SelfTestButtonState = ActionButtonLifecycleState.IDLE;
            ForcePollButtonState = ActionButtonLifecycleState.IDLE;
            Reset86ButtonState = ActionButtonLifecycleState.IDLE;
            PacsRelockButtonState = ActionButtonLifecycleState.IDLE;

            // Keep stateful toggles on snapshot-confirmed state only while disabled (no Teal pulse storyboard).
            PidsArmButtonState = !PidsBypassed ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
            PidsBypassButtonState = PidsBypassed ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
            PacsNormalButtonState = !PacsLockdownActive ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
            PacsLockdownButtonState = PacsLockdownActive ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
            IdsMonitorButtonState = !OtIdsIsolated ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
            IdsIsolateButtonState = OtIdsIsolated ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
            return;
        }

        SelfTestButtonState = _session.ResolveOneShot($"ACTION_BTN:OT_CTRL:DIAG:{ctrlToken}", ControllerModuleId);
        ForcePollButtonState = _session.ResolveOneShot($"ACTION_BTN:OT_CTRL:POLL:{ctrlToken}", ControllerModuleId);
        Reset86ButtonState = _session.ResolveOneShot($"ACTION_BTN:OT_CTRL:RESET_86:{ctrlToken}", ControllerModuleId);
        PidsArmButtonState = _session.ResolveStateful("ACTION_BTN:OT_CTRL:PIDS_BYPASS:FALSE", ControllerModuleId, !PidsBypassed);
        PidsBypassButtonState = _session.ResolveStateful("ACTION_BTN:OT_CTRL:PIDS_BYPASS:TRUE", ControllerModuleId, PidsBypassed);
        PacsRelockButtonState = _session.ResolveOneShot("ACTION_BTN:OT_CTRL:PACS:RELOCK", ControllerModuleId);
        PacsNormalButtonState = _session.ResolveStateful("ACTION_BTN:OT_CTRL:PACS_LOCKDOWN:FALSE", ControllerModuleId, !PacsLockdownActive);
        PacsLockdownButtonState = _session.ResolveStateful("ACTION_BTN:OT_CTRL:PACS_LOCKDOWN:TRUE", ControllerModuleId, PacsLockdownActive);
        IdsMonitorButtonState = _session.ResolveStateful("ACTION_BTN:OT_CTRL:IDS_ISOLATE:FALSE", ControllerModuleId, !OtIdsIsolated);
        IdsIsolateButtonState = _session.ResolveStateful("ACTION_BTN:OT_CTRL:IDS_ISOLATE:TRUE", ControllerModuleId, OtIdsIsolated);
    }

    public void SubmitReboot()
    {
        if (IsRebootPendingOrActive) return;
        SubmitControllerCommand(CommandType.REBOOT_OT_CONTROLLER, new Dictionary<string, string>
        {
            ["controllerModuleId"] = ControllerModuleId
        }, $"Watchdog reset issued for {ControllerModuleId}.");
    }

    public void SubmitSelfTest()
    {
        if (!CanIssueLiveCommand) return;
        SubmitControllerCommand(CommandType.RUN_CONTROLLER_DIAGNOSTIC, new Dictionary<string, string>
        {
            ["controllerModuleId"] = ControllerModuleId
        }, $"PLC self-test issued for {ControllerModuleId}.");
    }

    public void SubmitForcePoll()
    {
        if (!CanIssueLiveCommand) return;
        SubmitControllerCommand(CommandType.FORCE_POLL_RTU, new Dictionary<string, string>
        {
            ["controllerModuleId"] = ControllerModuleId
        }, $"Force poll / buffer flush issued for {ControllerModuleId}.");
    }

    public void SubmitResetAnsi86()
    {
        if (!CanIssueLiveCommand) return;
        SubmitControllerCommand(CommandType.RESET_IED_86_LOCKOUT, new Dictionary<string, string>
        {
            ["controllerModuleId"] = ControllerModuleId
        }, $"ANSI 86 lockout reset issued for {ControllerModuleId}.");
    }

    public void SubmitPidsBypass(bool bypassed)
    {
        if (!CanIssueLiveCommand) return;
        SubmitControllerCommand(CommandType.SET_PIDS_ZONE_BYPASS, new Dictionary<string, string>
        {
            ["controllerModuleId"] = ControllerModuleId,
            ["bypassed"] = bypassed ? "true" : "false"
        }, bypassed ? $"PIDS zone bypass issued for {ControllerModuleId}." : $"PIDS zone re-arm issued for {ControllerModuleId}.");
    }

    public void SubmitPacsRelock()
    {
        if (!CanIssueLiveCommand) return;
        SubmitControllerCommand(CommandType.SET_PACS_ACCESS_CONTROL, new Dictionary<string, string>
        {
            ["controllerModuleId"] = ControllerModuleId,
            ["action"] = "RELOCK"
        }, $"Remote relock issued for {ControllerModuleId}.");
    }

    public void SubmitPacsLockdown(bool locked)
    {
        if (!CanIssueLiveCommand) return;
        SubmitControllerCommand(CommandType.SET_PACS_ACCESS_CONTROL, new Dictionary<string, string>
        {
            ["controllerModuleId"] = ControllerModuleId,
            ["action"] = "SET_LOCKDOWN",
            ["locked"] = locked ? "true" : "false"
        }, locked ? $"Access lockdown issued for {ControllerModuleId}." : $"Access lockdown clear issued for {ControllerModuleId}.");
    }

    public void SubmitOtIdsIsolation(bool isolated)
    {
        if (!CanIssueLiveCommand) return;
        SubmitControllerCommand(CommandType.SET_OT_IDS_ISOLATION, new Dictionary<string, string>
        {
            ["controllerModuleId"] = ControllerModuleId,
            ["isolated"] = isolated ? "true" : "false"
        }, isolated ? $"OT-IDS segment isolation issued for {ControllerModuleId}." : $"OT-IDS segment restore issued for {ControllerModuleId}.");
    }

    public SensorFilterNavigationRequest BuildSensorFilterRequest() =>
        new(
            HostEntityId: HostEntityId,
            ComponentKey: ComponentKey,
            ControllerModuleId: ControllerModuleId);

    public DispatchPrepopulateRequest BuildInspectDispatchRequest() =>
        new(
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            TemplateId: "pw-ot-controller-inspect",
            LocationId: string.IsNullOrWhiteSpace(HostEntityId) ? "SUB-001" : HostEntityId,
            TargetTier: DispatchTargetTier.CONTROLLER_SUBSYSTEM,
            TargetControllerModuleId: ControllerModuleId);

    public DispatchPrepopulateRequest BuildTestDispatchRequest() =>
        new(
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            TemplateId: "pw-ot-controller-test",
            LocationId: string.IsNullOrWhiteSpace(HostEntityId) ? "SUB-001" : HostEntityId,
            TargetTier: DispatchTargetTier.CONTROLLER_SUBSYSTEM,
            TargetControllerModuleId: ControllerModuleId);

    public DispatchPrepopulateRequest BuildServiceDispatchRequest() =>
        new(
            ResourceType: Kind == ControllerModuleKind.IED
                ? DispatchResourceType.EXTERNAL_CONTRACTOR
                : DispatchResourceType.PLANT_WORKFORCE,
            TemplateId: Kind == ControllerModuleKind.IED
                ? "ec-hv-ied-relay-service"
                : "pw-ot-controller-service",
            LocationId: string.IsNullOrWhiteSpace(HostEntityId) ? "SUB-001" : HostEntityId,
            TargetTier: DispatchTargetTier.CONTROLLER_SUBSYSTEM,
            TargetControllerModuleId: ControllerModuleId);

    public DispatchPrepopulateRequest BuildDispatchRequest() => BuildServiceDispatchRequest();

    private void SubmitControllerCommand(CommandType type, Dictionary<string, string> payload, string successMsg)
    {
        var cmd = new CommandEnvelope(
            CommandId: $"cmd-otc-{Guid.NewGuid():N}"[..20],
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: OwnerEngine,
            TargetEntityId: ControllerModuleId,
            CommandType: type,
            Payload: payload);
        var res = _session.SubmitAction(cmd);
        StatusMessage = res.IsValid ? successMsg : $"Command rejected: {res.RejectionReason}";
        RefreshActionButtonStates();
    }

    private void EvaluateHostState(ScadaSnapshot snapshot)
    {
        _hostIsLive = false;
        _hostLotoLocked = false;
        _hostFaultedOrFire = false;

        if (HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            var t = snapshot.TurbineFleet.Turbines.FirstOrDefault(x =>
                string.Equals(x.TurbineId, HostEntityId, StringComparison.OrdinalIgnoreCase));
            if (t is not null)
            {
                _hostLotoLocked = t.LotoLocked;
                _hostFaultedOrFire = t.CatastrophicFailure || t.NacelleFireActive || t.EmergencyStopLockout;
                _hostIsLive = t.BreakerClosed
                    || t.SafeTelemetry.RotorRpm > 0.5
                    || t.OperationalState is TurbineOperationalState.NOMINAL
                        or TurbineOperationalState.POWER_MAX
                        or TurbineOperationalState.DERATED
                        or TurbineOperationalState.CURTAILMENT;
            }
            return;
        }

        if (string.Equals(HostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase))
        {
            _hostIsLive = snapshot.PlantBessGrid.BessPcsMode is not (BessPcsMode.IDLE or BessPcsMode.FAULT_ISOLATED);
        }

        var asset = snapshot.PlantBessGrid.ElectricalAssets?.FirstOrDefault(a =>
            string.Equals(a.AssetId, HostEntityId, StringComparison.OrdinalIgnoreCase));
        if (asset is not null)
        {
            _hostLotoLocked = asset.LotoLocked;
            _hostFaultedOrFire = asset.Faulted || asset.FireActive || asset.EmergencyLockout;
            if (!string.Equals(HostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase))
            {
                _hostIsLive = asset.BreakerClosed;
            }
        }
    }

    private static OtControllerRuntimeState? FindRuntimeState(ScadaSnapshot snapshot, string controllerModuleId) =>
        OtControllerPolicy.FindState(snapshot.WeatherSite.SafeControllerStates, controllerModuleId)
        ?? OtControllerPolicy.FindState(snapshot.PlantBessGrid.SafeControllerStates, controllerModuleId)
        ?? snapshot.TurbineFleet.Turbines
            .Select(t => OtControllerPolicy.FindState(t.SafeControllerStates, controllerModuleId))
            .FirstOrDefault(static s => s is not null);

    private static ControllerModuleDefinition ResolveDefinition(ScadaSnapshot snapshot, string controllerModuleId)
    {
        var archetype = DrivetrainArchetype.GEARED_DFIG;
        if (controllerModuleId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            int idx = controllerModuleId.IndexOf('-', 4);
            if (idx > 4)
            {
                string tid = controllerModuleId[..idx];
                var tur = snapshot.TurbineFleet.Turbines.FirstOrDefault(t =>
                    string.Equals(t.TurbineId, tid, StringComparison.OrdinalIgnoreCase));
                if (tur is not null) archetype = tur.Archetype;
            }
        }

        return ControllerModuleCatalog.ResolveByModuleId(controllerModuleId, archetype)
            ?? new ControllerModuleDefinition(
                controllerModuleId,
                controllerModuleId,
                "SUB-001",
                "ot-controller",
                controllerModuleId,
                ControllerModuleKind.RTU,
                EngineId.PLANT_BESS_GRID);
    }

    private static string SanitizeToken(string value)
    {
        Span<char> buf = stackalloc char[value.Length];
        int len = 0;
        foreach (char c in value)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-')
            {
                buf[len++] = char.ToUpperInvariant(c);
            }
        }
        return len > 0 ? new string(buf[..len]) : "CTRL";
    }
}
