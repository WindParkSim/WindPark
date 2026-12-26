using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record SensorAlertRowItem(
    string EventId,
    string AlarmCode,
    string HeaderLineDisplay,
    string Summary,
    Brush RowBackgroundBrush,
    Brush RowBorderBrush,
    Brush CodeForegroundBrush,
    ScadaAlarmCardModel Card);

public sealed record OemSensorAlertRowItem(
    string MonitorKey,
    string AlarmCode,
    AlarmSeverity Severity,
    string SeverityDisplay,
    Brush SeverityBrush,
    string ConditionDisplay,
    string Description,
    bool IsSilenced,
    string StateDisplay,
    Brush StateBrush,
    Brush RowBorderBrush,
    string ActionButtonLabel,
    Brush ActionButtonBorderBrush,
    string ActionButtonTooltip);

public sealed record UserSensorAlarmRowItem(
    string RuleId,
    string AlarmCode,
    string SensorId,
    string SensorName,
    string LocationDisplay,
    string ConditionDisplay,
    string SeverityDisplay,
    Brush SeverityBrush,
    string LabelDisplay,
    string StateDisplay,
    Brush StateBrush,
    bool Enabled,
    UserSensorAlarmRule RawRule);

public sealed class SensorDetailViewModel : ObservableBase
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush NominalBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush WarningBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush CriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush CriticalBg => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush CommsBrush => ScadaThemeManager.CurrentPalette.ProceedBorder;
    private static Brush CommsBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush InfoBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush InfoBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextSecondary;
    private static Brush NeutralBg => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush NeutralBorder => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush WhiteBrush => ScadaThemeManager.CurrentPalette.TextPrimary;

    private readonly ISimulationSessionHost _session;
    private readonly string _canonicalSensorId;
    private readonly bool _debugUiEnabled;
    private ScadaSensorStatusItem? _sensor;
    private bool _rebootOrdered;
    private long _rebootOrderedTick;
    private IReadOnlyList<SensorHistoryPoint> _history = Array.Empty<SensorHistoryPoint>();
    private bool _ruleEditorInitialized;
    private SensorAlarmComparisonOp _newRuleComparisonOp = SensorAlarmComparisonOp.GREATER_OR_EQUAL;
    private string _newRuleThresholdText = string.Empty;
    private AlarmSeverity _newRuleSeverity = AlarmSeverity.INFO;
    private string _newRuleLabel = string.Empty;

    public SensorDetailViewModel(ISimulationSessionHost session, string sensorId, bool debugUiEnabled = false)
    {
        _session = session;
        _canonicalSensorId = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);
        _debugUiEnabled = debugUiEnabled;
        AlertHistory.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasAlertsVisibility));
            OnPropertyChanged(nameof(HasNoAlertsVisibility));
        };
        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public string SensorId => _canonicalSensorId;
    public bool IsDebugUiEnabled => _debugUiEnabled;
    public Visibility DebugUiVisibility => _debugUiEnabled ? Visibility.Visible : Visibility.Collapsed;
    public ScadaSensorStatusItem? CurrentSensor => _sensor;
    public IReadOnlyList<SensorHistoryPoint> HistoryPoints => _history;
    public ObservableCollection<SensorAlertRowItem> AlertHistory { get; } = new();
    public ObservableCollection<OemSensorAlertRowItem> OemAlarmMonitors { get; } = new();
    public ObservableCollection<UserSensorAlarmRowItem> UserAlarmRules { get; } = new();

    public IReadOnlyList<SensorAlarmComparisonOp> ComparisonOptions { get; } =
    [
        SensorAlarmComparisonOp.GREATER_OR_EQUAL,
        SensorAlarmComparisonOp.LESS_OR_EQUAL
    ];

    public IReadOnlyList<AlarmSeverity> SeverityOptions { get; } =
    [
        AlarmSeverity.INFO,
        AlarmSeverity.WARNING,
        AlarmSeverity.CRITICAL
    ];

    public SensorAlarmComparisonOp NewRuleComparisonOp
    {
        get => _newRuleComparisonOp;
        set => SetProperty(ref _newRuleComparisonOp, value);
    }

    public string NewRuleThresholdText
    {
        get => _newRuleThresholdText;
        set => SetProperty(ref _newRuleThresholdText, value);
    }

    public AlarmSeverity NewRuleSeverity
    {
        get => _newRuleSeverity;
        set => SetProperty(ref _newRuleSeverity, value);
    }

    public string NewRuleLabel
    {
        get => _newRuleLabel;
        set => SetProperty(ref _newRuleLabel, value);
    }
    public string SensorUnitDisplay { get; private set; } = string.Empty;
    public string RuleFeedbackMessage { get; private set; } = string.Empty;
    public string OemAlertFeedbackMessage { get; private set; } = string.Empty;
    public Visibility OemAlertFeedbackVisibility => string.IsNullOrWhiteSpace(OemAlertFeedbackMessage) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility HasOemAlertsVisibility => OemAlarmMonitors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasNoOemAlertsVisibility => OemAlarmMonitors.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasUserRulesVisibility => UserAlarmRules.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasNoUserRulesVisibility => UserAlarmRules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Hidden mechanical strain badge is ONLY visible when launched with -debug-ui.
    /// </summary>
    public Visibility DebugOnlyVisibility => _debugUiEnabled ? Visibility.Visible : Visibility.Collapsed;

    public string SensorName { get; private set; } = string.Empty;
    public string SubtitleLine { get; private set; } = string.Empty;
    public string StatusLabel { get; private set; } = "ONLINE";
    public Brush StatusBrush { get; private set; } = NominalBrush;
    public Brush StatusBg { get; private set; } = NominalBg;

    public string CurrentValueDisplay { get; private set; } = "--";
    public string LatencyDisplay { get; private set; } = "--";
    public string LastServicedDisplay { get; private set; } = "Day 1";
    public string LastServicedSubDisplay { get; private set; } = "Elapsed: 0 days";
    public string NextServiceDisplay { get; private set; } = "Day 181";
    public string NextServiceSubDisplay { get; private set; } = "180-day OEM service interval";
    public Brush NextServiceBrush { get; private set; } = NominalBrush;
    public string StrainBadge { get; private set; } = "STANDARD STRAIN";
    public Brush StrainBadgeBrush { get; private set; } = NominalBrush;
    public string CriticalControlBadge { get; private set; } = "TELEMETRY / MONITORING";
    public Brush CriticalControlBrush { get; private set; } = NominalBrush;
    public string DiagnosticMessage { get; private set; } = string.Empty;

    public bool IsWatched { get; private set; }
    public string WatchButtonLabel => IsWatched ? "★ Watching" : "☆ Watch Sensor";
    public Brush WatchButtonBorderBrush => IsWatched ? NominalBrush : NeutralBorder;
    public Brush WatchButtonForegroundBrush => IsWatched ? NominalBrush : WhiteBrush;
    public ScadaButtonVisualState WatchButtonVisualState => IsWatched ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;

    public int TotalAlertCount { get; private set; }
    public string AlertCountDisplay { get; private set; } = "0 ALERTS";
    public Brush AlertCountBrush { get; private set; } = MutedBrush;
    public Brush AlertCountBg { get; private set; } = NeutralBg;
    public Visibility HasAlertsVisibility => AlertHistory.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasNoAlertsVisibility => AlertHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string HistoryStatsDisplay { get; private set; } = "Collecting compact telemetry history...";
    public bool CanReboot => _sensor is not null && _sensor.RebootTicksRemaining == 0 && !_rebootOrdered;
    public string RebootButtonLabel => _sensor is { RebootTicksRemaining: > 0 }
        ? $"Rebooting ({_sensor.RebootTicksRemaining}m)..."
        : (_rebootOrdered ? "Reboot Ordered..." : "Reboot Sensor");
    public ScadaButtonVisualState RebootButtonVisualState => (_rebootOrdered || _sensor is { RebootTicksRemaining: > 0 })
        ? ScadaButtonVisualState.Executing
        : ScadaButtonVisualState.Normal;

    public void MarkRebootOrdered()
    {
        _rebootOrdered = true;
        _rebootOrderedTick = _session.CurrentSnapshot.Tick;
        DiagnosticMessage = "Command queued: Remote sensor power-cycle sent. Awaiting RTU reboot confirmation.";
        OnPropertyChanged(nameof(DiagnosticMessage));
        OnPropertyChanged(nameof(CanReboot));
        OnPropertyChanged(nameof(RebootButtonLabel));
        OnPropertyChanged(nameof(RebootButtonVisualState));
    }

    public void ToggleWatched()
    {
        bool next = !_session.IsSensorWatched(_canonicalSensorId);
        _session.SetSensorWatched(_canonicalSensorId, next);
        RefreshWatchedState();
    }

    public void RefreshWatchedState()
    {
        IsWatched = _session.IsSensorWatched(_canonicalSensorId);
        OnPropertyChanged(nameof(IsWatched));
        OnPropertyChanged(nameof(WatchButtonLabel));
        OnPropertyChanged(nameof(WatchButtonBorderBrush));
        OnPropertyChanged(nameof(WatchButtonForegroundBrush));
        OnPropertyChanged(nameof(WatchButtonVisualState));
    }

    public bool TryAddCustomRule(out string statusMessage)
    {
        if (!double.TryParse(NewRuleThresholdText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double threshold))
        {
            statusMessage = "Enter a valid numeric threshold value.";
            RuleFeedbackMessage = statusMessage;
            OnPropertyChanged(nameof(RuleFeedbackMessage));
            return false;
        }

        var created = _session.AddUserAlarmRule(_canonicalSensorId, NewRuleComparisonOp, threshold, NewRuleSeverity, NewRuleLabel);
        NewRuleLabel = string.Empty;
        string opStr = created.ComparisonOp == SensorAlarmComparisonOp.GREATER_OR_EQUAL ? ">=" : "<=";
        statusMessage = $"Created custom alert {created.AlarmCode} ({created.Severity} when {opStr} {created.ThresholdValue:F1} {SensorUnitDisplay}).";
        RuleFeedbackMessage = statusMessage;
        RefreshUserAlarmRules();
        OnPropertyChanged(nameof(NewRuleLabel));
        OnPropertyChanged(nameof(RuleFeedbackMessage));
        return true;
    }

    public void ToggleCustomRuleEnabled(string ruleId)
    {
        var existing = _session.GetUserAlarmRules(_canonicalSensorId).FirstOrDefault(r => r.RuleId == ruleId);
        if (existing is null) return;
        _session.UpdateUserAlarmRule(existing.RuleId, existing.ComparisonOp, existing.ThresholdValue, existing.Severity, existing.CustomLabel, !existing.Enabled);
        RuleFeedbackMessage = $"{existing.AlarmCode} {(!existing.Enabled ? "enabled" : "disabled")}.";
        RefreshUserAlarmRules();
        OnPropertyChanged(nameof(RuleFeedbackMessage));
    }

    public void DeleteCustomRule(string ruleId)
    {
        var existing = _session.GetUserAlarmRules(_canonicalSensorId).FirstOrDefault(r => r.RuleId == ruleId);
        if (existing is null) return;
        _session.DeleteUserAlarmRule(ruleId);
        RuleFeedbackMessage = $"Deleted custom alert {existing.AlarmCode}.";
        RefreshUserAlarmRules();
        OnPropertyChanged(nameof(RuleFeedbackMessage));
    }

    public void CopyCustomRuleToAllSimilar(string ruleId, out string statusMessage)
    {
        var (copied, skipped, totalSimilar, alarmCode) = _session.CopyUserAlarmRuleToSimilarSensors(ruleId);
        if (string.IsNullOrWhiteSpace(alarmCode))
        {
            statusMessage = "Unable to locate custom alert rule to copy.";
        }
        else if (totalSimilar == 0)
        {
            statusMessage = $"No other similar sensors exist on site for {_canonicalSensorId}.";
        }
        else if (copied == 0)
        {
            statusMessage = $"All {totalSimilar} similar sensor(s) already have an identical {alarmCode} rule configured.";
        }
        else
        {
            statusMessage = skipped > 0
                ? $"Copied {alarmCode} to {copied} similar sensor(s) ({skipped} already had an identical rule)."
                : $"Copied {alarmCode} to all {copied} similar sensor(s) across the plant.";
        }

        RuleFeedbackMessage = statusMessage;
        RefreshUserAlarmRules();
        OnPropertyChanged(nameof(RuleFeedbackMessage));
    }

    public OemSensorAlertRowItem? FindOemAlertRow(string alarmCode) =>
        OemAlarmMonitors.FirstOrDefault(r => string.Equals(r.AlarmCode, alarmCode, StringComparison.OrdinalIgnoreCase));

    public bool SetOemAlertSilenced(string alarmCode, bool silenced, out string statusMessage)
    {
        bool ok = _session.SetOemSensorAlertSilenced(_canonicalSensorId, alarmCode, silenced);
        if (!ok)
        {
            statusMessage = $"Alert {alarmCode} cannot be silenced on this sensor.";
            OemAlertFeedbackMessage = statusMessage;
            OnPropertyChanged(nameof(OemAlertFeedbackMessage));
            OnPropertyChanged(nameof(OemAlertFeedbackVisibility));
            return false;
        }

        statusMessage = silenced
            ? $"Permanently silenced OEM alert {alarmCode} on {_canonicalSensorId}. Core plant & crew alarms remain active."
            : $"Re-enabled OEM alert {alarmCode} on {_canonicalSensorId}.";
        OemAlertFeedbackMessage = statusMessage;
        RefreshOemAlarmMonitors();
        OnPropertyChanged(nameof(OemAlertFeedbackMessage));
        OnPropertyChanged(nameof(OemAlertFeedbackVisibility));
        return true;
    }

    public void RefreshOemAlarmMonitors()
    {
        var definitions = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(_canonicalSensorId);
        var rows = new List<OemSensorAlertRowItem>(definitions.Count);

        foreach (var def in definitions)
        {
            bool silenced = _session.IsOemSensorAlertSilenced(_canonicalSensorId, def.AlarmCode);
            Brush sevBrush = ScadaAlarmPalette.ResolveAccentBrush(def.Severity);

            rows.Add(new OemSensorAlertRowItem(
                MonitorKey: def.MonitorKey,
                AlarmCode: def.AlarmCode,
                Severity: def.Severity,
                SeverityDisplay: def.Severity.ToString(),
                SeverityBrush: silenced ? MutedBrush : sevBrush,
                ConditionDisplay: def.ConditionDisplay,
                Description: def.Description,
                IsSilenced: silenced,
                StateDisplay: silenced ? "SILENCED" : "ACTIVE",
                StateBrush: silenced ? WarningBrush : NominalBrush,
                RowBorderBrush: silenced ? WarningBrush : NeutralBorder,
                ActionButtonLabel: silenced ? "Re-Enable" : "Silence",
                ActionButtonBorderBrush: silenced ? NominalBrush : CriticalBrush,
                ActionButtonTooltip: silenced
                    ? $"Re-enable OEM SCADA monitor {def.AlarmCode} on this sensor"
                    : $"Permanently silence/disable OEM SCADA monitor {def.AlarmCode} on this sensor (not recommended)"));
        }

        for (int i = 0; i < rows.Count; i++)
        {
            if (i < OemAlarmMonitors.Count)
            {
                if (!EqualityComparer<OemSensorAlertRowItem>.Default.Equals(OemAlarmMonitors[i], rows[i]))
                {
                    OemAlarmMonitors[i] = rows[i];
                }
            }
            else
            {
                OemAlarmMonitors.Add(rows[i]);
            }
        }
        while (OemAlarmMonitors.Count > rows.Count)
        {
            OemAlarmMonitors.RemoveAt(OemAlarmMonitors.Count - 1);
        }

        OnPropertyChanged(nameof(HasOemAlertsVisibility));
        OnPropertyChanged(nameof(HasNoOemAlertsVisibility));
    }

    public void RefreshUserAlarmRules()
    {
        string sensorName = _sensor?.SensorName ?? _canonicalSensorId;
        string loc = _sensor?.LocationDisplay ?? string.Empty;
        string unit = _sensor?.Unit ?? string.Empty;
        var rows = new List<UserSensorAlarmRowItem>();
        foreach (var r in _session.GetUserAlarmRules(_canonicalSensorId))
        {
            string opStr = r.ComparisonOp == SensorAlarmComparisonOp.GREATER_OR_EQUAL ? ">=" : "<=";
            Brush sevBrush = ScadaAlarmPalette.ResolveAccentBrush(r.Severity);
            (string stateText, Brush stateBrush) = !r.Enabled
                ? ("DISABLED", MutedBrush)
                : (r.IsTriggered ? ("TRIGGERED", WarningBrush) : ("ARMED", NominalBrush));

            rows.Add(new UserSensorAlarmRowItem(
                RuleId: r.RuleId,
                AlarmCode: r.AlarmCode,
                SensorId: r.SensorId,
                SensorName: sensorName,
                LocationDisplay: loc,
                ConditionDisplay: $"{opStr} {r.ThresholdValue:F1} {unit}".Trim(),
                SeverityDisplay: r.Severity.ToString(),
                SeverityBrush: sevBrush,
                LabelDisplay: string.IsNullOrWhiteSpace(r.CustomLabel) ? "(No custom note)" : r.CustomLabel,
                StateDisplay: stateText,
                StateBrush: stateBrush,
                Enabled: r.Enabled,
                RawRule: r));
        }

        for (int i = 0; i < rows.Count; i++)
        {
            if (i < UserAlarmRules.Count)
            {
                if (!EqualityComparer<UserSensorAlarmRowItem>.Default.Equals(UserAlarmRules[i], rows[i]))
                {
                    UserAlarmRules[i] = rows[i];
                }
            }
            else
            {
                UserAlarmRules.Add(rows[i]);
            }
        }
        while (UserAlarmRules.Count > rows.Count)
        {
            UserAlarmRules.RemoveAt(UserAlarmRules.Count - 1);
        }
        OnPropertyChanged(nameof(HasUserRulesVisibility));
        OnPropertyChanged(nameof(HasNoUserRulesVisibility));
    }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        _sensor = ScadaSensorStatusBuilder.FindSensorById(snapshot, _canonicalSensorId);
        _history = _session.GetSensorHistory(_canonicalSensorId);
        IsWatched = _session.IsSensorWatched(_canonicalSensorId);

        int currentDay = Math.Max(1, snapshot.WeatherSite.DayNumber);

        if (_sensor is not null)
        {
            SensorName = _sensor.SensorName;
            string ctrlDisplay = string.IsNullOrWhiteSpace(_sensor.ControllerModuleId)
                ? _sensor.OwnerEngine.ToString()
                : $"{_sensor.ControllerDisplayName} [{_sensor.ControllerModuleId} • {_sensor.ControllerHealthState}]";
            SubtitleLine = $"Sensor ID: {_sensor.SensorId}  •  Controller: {ctrlDisplay}  •  Location: {_sensor.LocationDisplay}  •  Category: {_sensor.Category}";
            StatusLabel = _sensor.StatusLabel;
            (StatusBrush, StatusBg) = _sensor.HealthLevel switch
            {
                ScadaSensorHealthLevel.CRITICAL => (CriticalBrush, CriticalBg),
                ScadaSensorHealthLevel.WARNING => (WarningBrush, WarningBg),
                ScadaSensorHealthLevel.COMMS_LOSS => (CommsBrush, CommsBg),
                _ => (NominalBrush, NominalBg)
            };

            CurrentValueDisplay = _sensor.CurrentValueDisplay;
            LatencyDisplay = _sensor.LatencyDisplay;
            SensorUnitDisplay = _sensor.Unit;
            if (!_ruleEditorInitialized)
            {
                _ruleEditorInitialized = true;
                double suggested = _sensor.WarningThreshold > 0.0
                    ? _sensor.WarningThreshold
                    : Math.Round(_sensor.CurrentNumericValue, 1);
                NewRuleThresholdText = suggested.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
                NewRuleComparisonOp = _sensor.ThresholdIsLowerBound
                    ? SensorAlarmComparisonOp.LESS_OR_EQUAL
                    : SensorAlarmComparisonOp.GREATER_OR_EQUAL;
            }

            int lastDay = Math.Max(1, _sensor.LastServicedDay);
            int intervalDays = Math.Max(1, _sensor.RecommendedServiceIntervalDays);
            int nextDueDay = lastDay + intervalDays;
            int elapsedDays = Math.Max(0, currentDay - lastDay);
            int daysUntilDue = nextDueDay - currentDay;

            LastServicedDisplay = $"Day {lastDay}";
            LastServicedSubDisplay = elapsedDays == 1
                ? "1 day since last calibration/service"
                : $"{elapsedDays} days since last calibration/service";

            NextServiceDisplay = $"Day {nextDueDay}";
            if (daysUntilDue < 0)
            {
                NextServiceSubDisplay = $"OVERDUE by {-daysUntilDue}d ({intervalDays}d PM interval)";
                NextServiceBrush = CriticalBrush;
            }
            else if (daysUntilDue <= 14)
            {
                NextServiceSubDisplay = $"Due in {daysUntilDue}d ({intervalDays}d PM interval)";
                NextServiceBrush = WarningBrush;
            }
            else
            {
                NextServiceSubDisplay = $"{intervalDays}-day recommended PM interval ({daysUntilDue}d remaining)";
                NextServiceBrush = NominalBrush;
            }

            // Hidden property: only displayed when -debug-ui is active.
            StrainBadge = _sensor.HighMechanicalStrain
                ? $"[DEBUG] HIGH STRAIN (~{_sensor.ExpectedLifespanDays}d)"
                : $"[DEBUG] STANDARD STRAIN (~{_sensor.ExpectedLifespanDays}d)";
            StrainBadgeBrush = _sensor.HighMechanicalStrain ? WarningBrush : NominalBrush;

            CriticalControlBadge = _sensor.IsCriticalControlSensor ? "CRITICAL CONTROL SENSOR" : "TELEMETRY / MONITORING";
            CriticalControlBrush = _sensor.IsCriticalControlSensor ? CriticalBrush : NominalBrush;

            // Reconcile immediate reboot-ordered state once RTU reboot countdown starts (or times out).
            if (_rebootOrdered && (_sensor.RebootTicksRemaining > 0 || snapshot.Tick >= _rebootOrderedTick + 3))
            {
                _rebootOrdered = false;
            }

            // Never leak raw hidden HealthPct to operator diagnostics!
            if (_sensor.RebootTicksRemaining > 0)
            {
                DiagnosticMessage = $"Remote power-cycle & RTU self-diagnostics in progress ({_sensor.RebootTicksRemaining} simulated min remaining).";
            }
            else if (_rebootOrdered)
            {
                DiagnosticMessage = "Command queued: Remote sensor power-cycle sent. Awaiting RTU reboot confirmation.";
            }
            else if (_sensor.HardwareFaultActive || _sensor.HealthPct <= 0.0)
            {
                DiagnosticMessage = "HARDWARE FAILURE: No valid signal returned from sensor hardware.";
            }
            else if (_sensor.SoftGlitchActive)
            {
                DiagnosticMessage = "COMMS TIMEOUT: Sensor is not responding to SCADA polling; telemetry sample frozen.";
            }
            else if (_sensor.HealthPct <= SensorCatalog.DegradedHealthWarningPct)
            {
                DiagnosticMessage = "SIGNAL DEGRADED: Elevated signal noise and calibration drift detected.";
            }
            else
            {
                DiagnosticMessage = $"Sensor operating nominally within calibration limits. Polling latency {_sensor.LatencyDisplay}.";
            }
        }
        else
        {
            StatusBrush = NominalBrush;
            StatusBg = NominalBg;
            NextServiceBrush = NominalBrush;
            CriticalControlBrush = NominalBrush;
        }

        RefreshAlertHistory();
        RefreshOemAlarmMonitors();
        RefreshUserAlarmRules();

        if (_history.Count > 0)
        {
            float min = _history.Min(static p => p.Value);
            float max = _history.Max(static p => p.Value);
            float avg = _history.Average(static p => p.Value);
            float cur = _history[^1].Value;
            string unit = _sensor?.Unit ?? string.Empty;
            HistoryStatsDisplay = $"Samples: {_history.Count}/{SensorHistoryStore.MaxSamplesPerSensor} (15m buckets)  •  Min: {min:F1} {unit}  •  Avg: {avg:F1} {unit}  •  Max: {max:F1} {unit}  •  Now: {cur:F1} {unit}";
        }
        else
        {
            HistoryStatsDisplay = "Collecting compact telemetry samples (64-point ring buffer)...";
        }

        NotifyAll();
    }

    private void RefreshAlertHistory()
    {
        var summary = _session.GetSensorAlertHistory(_canonicalSensorId);
        TotalAlertCount = summary.TotalAlertCount;
        AlertCountDisplay = TotalAlertCount == 1 ? "1 ALERT" : $"{TotalAlertCount} ALERTS";

        bool hasCritical = summary.RecentAlerts.Any(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY);
        bool hasWarning = summary.RecentAlerts.Any(a => a.Severity == AlarmSeverity.WARNING);
        if (TotalAlertCount == 0)
        {
            AlertCountBrush = MutedBrush;
            AlertCountBg = NeutralBg;
        }
        else if (hasCritical)
        {
            AlertCountBrush = ScadaAlarmPalette.CriticalBorderBrush;
            AlertCountBg = ScadaAlarmPalette.CriticalUnreadBgBrush;
        }
        else if (hasWarning)
        {
            AlertCountBrush = ScadaAlarmPalette.WarningBorderBrush;
            AlertCountBg = ScadaAlarmPalette.WarningUnreadBgBrush;
        }
        else
        {
            AlertCountBrush = ScadaAlarmPalette.InfoBorderBrush;
            AlertCountBg = ScadaAlarmPalette.InfoUnreadBgBrush;
        }

        string hostEntity = _sensor?.HostEntityId ?? string.Empty;
        string? ctrlId = _sensor?.ControllerModuleId;
        var rows = new List<SensorAlertRowItem>(summary.RecentAlerts.Count);
        foreach (var alert in summary.RecentAlerts)
        {
            var card = ScadaAlarmPresentation.FromSensorAlertRecord(alert, _canonicalSensorId, hostEntity, ctrlId);
            rows.Add(new SensorAlertRowItem(
                EventId: alert.EventId,
                AlarmCode: card.AlarmCode,
                HeaderLineDisplay: $"{card.LongTimeDisplay}  •  {card.SeverityLabel}  •  {card.SourceDisplay}",
                Summary: card.Summary,
                RowBackgroundBrush: card.Palette.UnreadBackground,
                RowBorderBrush: card.Palette.UnreadBorder,
                CodeForegroundBrush: card.Palette.UnreadCodeForeground,
                Card: card));
        }

        SyncAlertRowsInPlace(rows);
    }

    private void SyncAlertRowsInPlace(IReadOnlyList<SensorAlertRowItem> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            if (i < AlertHistory.Count)
            {
                if (!EqualityComparer<SensorAlertRowItem>.Default.Equals(AlertHistory[i], next[i]))
                {
                    AlertHistory[i] = next[i];
                }
            }
            else
            {
                AlertHistory.Add(next[i]);
            }
        }

        while (AlertHistory.Count > next.Count)
        {
            AlertHistory.RemoveAt(AlertHistory.Count - 1);
        }
    }

    public CommandEnvelope? BuildRebootCommand()
    {
        if (_sensor is null || !CanReboot) return null;
        var snap = _session.CurrentSnapshot;
        return new CommandEnvelope(
            CommandId: $"sreb-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: _sensor.OwnerEngine,
            TargetEntityId: _sensor.HostEntityId,
            CommandType: CommandType.REBOOT_SENSOR,
            Payload: new Dictionary<string, string>
            {
                ["sensorId"] = _sensor.SensorId
            });
    }

    public DispatchPrepopulateRequest? BuildInspectDispatchRequest()
    {
        if (_sensor is null) return null;
        bool urgent = _sensor.HardwareFaultActive || _sensor.HealthPct <= 0.0;
        return new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            TemplateId: "pw-sensor-service",
            LocationId: _sensor.HostEntityId,
            Priority: urgent ? DispatchPriority.EMERGENCY : DispatchPriority.SCHEDULE,
            ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
            OperatorNotes: $"Perform a test and calibration or replacement of SCADA sensor '{_sensor.SensorName}' ({_sensor.SensorId}).",
            TargetSensorId: _sensor.SensorId,
            TargetControllerModuleId: _sensor.ControllerModuleId,
            SourceContextBadge: $"From Sensor {_sensor.SensorId}");
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(SensorName));
        OnPropertyChanged(nameof(SubtitleLine));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusBg));
        OnPropertyChanged(nameof(CurrentValueDisplay));
        OnPropertyChanged(nameof(LatencyDisplay));
        OnPropertyChanged(nameof(LastServicedDisplay));
        OnPropertyChanged(nameof(LastServicedSubDisplay));
        OnPropertyChanged(nameof(NextServiceDisplay));
        OnPropertyChanged(nameof(NextServiceSubDisplay));
        OnPropertyChanged(nameof(NextServiceBrush));
        OnPropertyChanged(nameof(StrainBadge));
        OnPropertyChanged(nameof(StrainBadgeBrush));
        OnPropertyChanged(nameof(CriticalControlBadge));
        OnPropertyChanged(nameof(CriticalControlBrush));
        OnPropertyChanged(nameof(DiagnosticMessage));
        OnPropertyChanged(nameof(IsWatched));
        OnPropertyChanged(nameof(WatchButtonLabel));
        OnPropertyChanged(nameof(WatchButtonBorderBrush));
        OnPropertyChanged(nameof(WatchButtonForegroundBrush));
        OnPropertyChanged(nameof(WatchButtonVisualState));
        OnPropertyChanged(nameof(TotalAlertCount));
        OnPropertyChanged(nameof(AlertCountDisplay));
        OnPropertyChanged(nameof(AlertCountBrush));
        OnPropertyChanged(nameof(AlertCountBg));
        OnPropertyChanged(nameof(HasAlertsVisibility));
        OnPropertyChanged(nameof(HasNoAlertsVisibility));
        OnPropertyChanged(nameof(HasOemAlertsVisibility));
        OnPropertyChanged(nameof(HasNoOemAlertsVisibility));
        OnPropertyChanged(nameof(OemAlertFeedbackMessage));
        OnPropertyChanged(nameof(OemAlertFeedbackVisibility));
        OnPropertyChanged(nameof(HistoryStatsDisplay));
        OnPropertyChanged(nameof(CanReboot));
        OnPropertyChanged(nameof(RebootButtonLabel));
        OnPropertyChanged(nameof(RebootButtonVisualState));
        OnPropertyChanged(nameof(SensorUnitDisplay));
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
