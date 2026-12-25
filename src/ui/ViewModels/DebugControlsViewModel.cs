using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Runtime;

namespace WindPark.UI.ViewModels;

public sealed record DebugSensorOption(
    string SensorId,
    string DisplayLabel,
    EngineId OwnerEngine,
    string HostEntityId);

/// <summary>
/// ViewModel for the -debug-ui-only 5-tab Debug Controls &amp; Simulation Diagnostics Toolbox (BL-039).
/// Never instantiated in production runs without -debug-ui.
/// </summary>
public sealed class DebugControlsViewModel : ObservableBase, IDisposable
{
    private readonly ISimulationSessionHost _session;
    private readonly ScadaMainViewModel _main;
    private readonly object _refreshSync = new();
    private readonly System.Windows.Threading.Dispatcher? _ownerDispatcher = System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);
    private int _cmdSeq;
    private bool _isBusy;
    private string _statusMessage = "Debug toolbox active (-debug-ui). Select a tab to test or inspect simulation state.";
    private string _directorSummary = "Loading internal Chaos & hidden telemetry...";
    private DebugSensorOption? _selectedSensor;
    private bool _disposed;

    public DebugControlsViewModel(ISimulationSessionHost session, ScadaMainViewModel main)
    {
        _session = session;
        _main = main;

        SensorOptions = new ObservableCollection<DebugSensorOption>();
        ActiveRootCauses = new ObservableCollection<DebugHiddenRootCauseRow>();
        HiddenProperties = new ObservableCollection<DebugHiddenPropertyRow>();
        HiddenSensors = new ObservableCollection<DebugHiddenSensorRow>();
        EventTrackers = new ObservableCollection<DebugEventTrackerRow>();

        JumpTimeCommand = new RelayCommand(async p => await JumpTimeAsync(p), _ => !IsBusy);
        InjectSensorActionCommand = new RelayCommand(InjectSensorAction, _ => !IsBusy && SelectedSensor is not null);
        WorkforceOverrideCommand = new RelayCommand(DispatchWorkforceOverride, _ => !IsBusy);
        SecurityOverrideCommand = new RelayCommand(DispatchSecurityOverride, _ => !IsBusy);
        GridEconomyOverrideCommand = new RelayCommand(DispatchGridEconomyOverride, _ => !IsBusy);
        RefreshInspectorCommand = new RelayCommand(_ => RefreshHiddenInspector());
        ExportDumpCommand = new RelayCommand(_ => ExportDiagnosticDump(), _ => !IsBusy);

        RebuildSensorOptions(_session.CurrentSnapshot);
        RefreshHiddenInspector();

        _session.SnapshotUpdated += OnSnapshotUpdated;
    }

    public ScadaMainViewModel Main => _main;

    public ObservableCollection<DebugSensorOption> SensorOptions { get; }
    public ObservableCollection<DebugHiddenRootCauseRow> ActiveRootCauses { get; }
    public ObservableCollection<DebugHiddenPropertyRow> HiddenProperties { get; }
    public ObservableCollection<DebugHiddenSensorRow> HiddenSensors { get; }
    public ObservableCollection<DebugEventTrackerRow> EventTrackers { get; }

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

    public ICommand JumpTimeCommand { get; }
    public ICommand InjectSensorActionCommand { get; }
    public ICommand WorkforceOverrideCommand { get; }
    public ICommand SecurityOverrideCommand { get; }
    public ICommand GridEconomyOverrideCommand { get; }
    public ICommand RefreshInspectorCommand { get; }
    public ICommand ExportDumpCommand { get; }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot)
    {
        if (_disposed) return;
        var dispatcher = _ownerDispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ApplySnapshotRefresh(snapshot));
            return;
        }

        ApplySnapshotRefresh(snapshot);
    }

    private void ApplySnapshotRefresh(ScadaSnapshot snapshot)
    {
        lock (_refreshSync)
        {
            if (_disposed) return;
            if (SensorOptions.Count == 0)
            {
                RebuildSensorOptions(snapshot);
            }
            RefreshHiddenInspector();
        }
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
            RefreshHiddenInspector();
            StatusMessage = $"Time jump complete: now Day {snap.WeatherSite.DayNumber} ({snap.WeatherSite.MinuteOfDay / 60:D2}:{snap.WeatherSite.MinuteOfDay % 60:D2}, Tick {snap.Tick:N0}).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Time jump failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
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
        string selectedTurbine = string.IsNullOrWhiteSpace(_main.SelectedTurbineId) ? "TUR-001" : _main.SelectedTurbineId;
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
