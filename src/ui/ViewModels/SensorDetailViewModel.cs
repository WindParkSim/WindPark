using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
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
    string AlertName,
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
    UserSensorAlarmRule RawRule,
    bool IsSilenced,
    Brush RowBorderBrush,
    string ActionButtonLabel,
    string ActionButtonTooltip,
    Controls.ScadaPriorityTier PriorityTier = Controls.ScadaPriorityTier.Info);

public sealed record SensorCadenceOptionItem(
    int IntervalTicks,
    string Label,
    string WindowSpan,
    bool IsSelected,
    ActionButtonLifecycleState ActionState);

public sealed record SensorThresholdSummaryItem(
    string Title,
    string ValueDisplay,
    string SubDisplay,
    Brush AccentBrush);

public sealed record SensorHistoryStats(
    bool IsDiscrete,
    bool IsEmpty,
    int ValidCount,
    int TotalCount,
    int NullCount,
    double Min,
    double Avg,
    double Max,
    double StdDev,
    double TrendPerHour,
    double? MarginToWarn,
    string MarginDisplay,
    double PctInWarnOrCrit,
    double? LastValidValue,
    bool CurrentIsNull,
    int DiscreteOpenCount,
    double DiscretePctOpen);

public sealed class SensorDetailViewModel : ObservableBase
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush NominalBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush WarningBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush CriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush CriticalBg => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush CommsBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush CommsBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush InfoBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush LotoBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush LotoBg => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextSecondary;
    private static Brush NeutralBg => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush NeutralBorder => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush WhiteBrush => ScadaThemeManager.CurrentPalette.TextPrimary;

    private readonly ISimulationSessionHost _session;
    private readonly string _canonicalSensorId;
    private bool _debugUiEnabled;
    private ScadaSensorStatusItem? _sensor;
    private bool _rebootOrdered;
    private long _rebootOrderedTick;
    private IReadOnlyList<SensorHistoryPoint> _history = Array.Empty<SensorHistoryPoint>();
    private bool _ruleEditorInitialized;
    private SensorAlarmComparisonOp _newRuleComparisonOp = SensorAlarmComparisonOp.GREATER_OR_EQUAL;
    private string _newRuleThresholdText = string.Empty;
    private AlarmSeverity _newRuleSeverity = AlarmSeverity.WARNING;
    private string _newRuleLabel = string.Empty;
    private bool _showFactoryBands = true;
    private bool _showOemOverlays = true;
    private bool _showUsrOverlays = true;
    private bool _fitDataYAxis;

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
    public void SetDebugModeEnabled(bool enabled)
    {
        if (_debugUiEnabled == enabled) return;
        _debugUiEnabled = enabled;
        OnPropertyChanged(nameof(IsDebugUiEnabled));
    }
    public ScadaSensorStatusItem? CurrentSensor => _sensor;
    public IReadOnlyList<SensorHistoryPoint> HistoryPoints => _history;
    public SensorHistoryStats CurrentStats { get; private set; } = new(false, true, 0, 0, 0, 0, 0, 0, 0, 0, null, "--", 0, null, false, 0, 0);

    public ObservableCollection<SensorAlertRowItem> AlertHistory { get; } = new();
    public ObservableCollection<OemSensorAlertRowItem> OemAlarmMonitors { get; } = new();
    public ObservableCollection<UserSensorAlarmRowItem> UserAlarmRules { get; } = new();
    public ObservableCollection<SensorCadenceOptionItem> CadenceOptions { get; } = new();
    public ObservableCollection<SensorThresholdSummaryItem> FactoryBandCards { get; } = new();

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

    public bool ShowFactoryBands
    {
        get => _showFactoryBands;
        set => SetProperty(ref _showFactoryBands, value);
    }

    public bool ShowOemOverlays
    {
        get => _showOemOverlays;
        set => SetProperty(ref _showOemOverlays, value);
    }

    public bool ShowUsrOverlays
    {
        get => _showUsrOverlays;
        set => SetProperty(ref _showUsrOverlays, value);
    }

    public bool FitDataYAxis
    {
        get => _fitDataYAxis;
        set
        {
            if (SetProperty(ref _fitDataYAxis, value))
            {
                OnPropertyChanged(nameof(YAxisModeButtonLabel));
            }
        }
    }

    public string YAxisModeButtonLabel => FitDataYAxis ? "Y-Axis: Fit Data" : "Y-Axis: Show All Thresholds";

    // Header & 4-tier breadcrumb (Tier 2 > Tier 3 > Tier 4; omits redundant facility root)
    public string SensorName { get; private set; } = string.Empty;
    public string StatusLabel { get; private set; } = "ONLINE";
    public Brush StatusBrush { get; private set; } = NominalBrush;
    public Brush StatusBg { get; private set; } = NominalBg;
    public string CurrentValueDisplay { get; private set; } = "--";
    public Brush HeaderReadingBrush { get; private set; } = WhiteBrush;

    public string Tier2HostEntityId { get; private set; } = string.Empty;
    public string Tier2Label { get; private set; } = string.Empty;
    public Brush Tier2BorderBrush { get; private set; } = NeutralBorder;
    public Brush Tier2ForegroundBrush { get; private set; } = WhiteBrush;
    public Brush Tier2BackgroundBrush { get; private set; } = NeutralBg;

    public string Tier3ControllerId { get; private set; } = string.Empty;
    public string Tier3Label { get; private set; } = string.Empty;
    public Brush Tier3BorderBrush { get; private set; } = NeutralBorder;
    public Brush Tier3ForegroundBrush { get; private set; } = WhiteBrush;
    public Brush Tier3BackgroundBrush { get; private set; } = NeutralBg;

    // 4-Card Hero Strip inside Tab 1 (Telemetry)
    public string HeroReadingValue { get; private set; } = "--";
    public string HeroReadingSub { get; private set; } = string.Empty;
    public Brush HeroReadingBorderBrush { get; private set; } = NeutralBorder;
    public Brush HeroReadingValueBrush { get; private set; } = WhiteBrush;
    public Brush HeroReadingBgBrush { get; private set; } = NeutralBg;

    public string HeroTrendValue { get; private set; } = "--";
    public string HeroTrendSub { get; private set; } = string.Empty;
    public Brush HeroTrendBorderBrush { get; private set; } = NeutralBorder;
    public Brush HeroTrendValueBrush { get; private set; } = WhiteBrush;

    public string HeroServiceValue { get; private set; } = "Day 1 (Never Inspected)";
    public string HeroServiceSub { get; private set; } = string.Empty;
    public Brush HeroServiceBorderBrush { get; private set; } = NeutralBorder;
    public Brush HeroServiceValueBrush { get; private set; } = WhiteBrush;

    public string HeroControllerValue { get; private set; } = string.Empty;
    public string HeroControllerSub { get; private set; } = string.Empty;
    public Brush HeroControllerBorderBrush { get; private set; } = NeutralBorder;
    public Brush HeroControllerValueBrush { get; private set; } = WhiteBrush;

    // Chart meta & 6-Stat Strip
    public int ActiveSampleIntervalTicks { get; private set; } = SensorHistoryStore.SampleIntervalTicks;
    public string PollMetaLine { get; private set; } = string.Empty;
    public string WindowSpanDisplay { get; private set; } = "0/64 pts";
    public string BandLegendSummary { get; private set; } = string.Empty;
    public string OverlayLegendSummary { get; private set; } = string.Empty;

    public string Stat1Label { get; private set; } = "MIN";
    public string Stat1Value { get; private set; } = "--";
    public string Stat1Sub { get; private set; } = "Valid low";
    public string Stat2Label { get; private set; } = "AVG";
    public string Stat2Value { get; private set; } = "--";
    public string Stat2Sub { get; private set; } = "0 valid";
    public string Stat3Label { get; private set; } = "MAX";
    public string Stat3Value { get; private set; } = "--";
    public string Stat3Sub { get; private set; } = "Valid peak";
    public string Stat4Label { get; private set; } = "STD DEV (σ)";
    public string Stat4Value { get; private set; } = "--";
    public string Stat4Sub { get; private set; } = "Spread";
    public string Stat5Label { get; private set; } = "TREND (Δ/HR)";
    public string Stat5Value { get; private set; } = "--";
    public string Stat5Sub { get; private set; } = "Valid slope";
    public string Stat6Label { get; private set; } = "MARGIN TO WARN";
    public string Stat6Value { get; private set; } = "--";
    public string Stat6Sub { get; private set; } = string.Empty;
    public Brush Stat6ValueBrush { get; private set; } = NominalBrush;

    public string SensorUnitDisplay { get; private set; } = string.Empty;
    public Visibility HasOemAlertsVisibility => OemAlarmMonitors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasNoOemAlertsVisibility => OemAlarmMonitors.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasUserRulesVisibility => UserAlarmRules.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasNoUserRulesVisibility => UserAlarmRules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasAlertsVisibility => AlertHistory.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasNoAlertsVisibility => AlertHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool IsWatched { get; private set; }
    public string WatchButtonLabel => IsWatched ? "Watching" : "Watch Sensor";
    public ActionButtonLifecycleState WatchButtonActionState => ActionButtonDispatch.ResolveInstantToggle(IsWatched);

    // Compact inline Moving Analog Indicator (MAI) projection for numeric sensors with thresholds.
    public Visibility HasMaiBarVisibility { get; private set; } = Visibility.Collapsed;
    public string MaiLabel { get; private set; } = string.Empty;
    public double MaiMinValue { get; private set; }
    public double MaiMaxValue { get; private set; } = 100.0;
    public double MaiNormalLow { get; private set; }
    public double MaiNormalHigh { get; private set; } = 100.0;
    public double MaiWarnThreshold { get; private set; }
    public double MaiCritThreshold { get; private set; }
    public double MaiCurrentValue { get; private set; }
    public string MaiUnit { get; private set; } = string.Empty;
    public Controls.ScadaMaiTrend MaiTrend { get; private set; } = Controls.ScadaMaiTrend.Flat;
    public bool MaiIsCritical { get; private set; }

    public int TotalAlertCount { get; private set; }
    public string AlertCountDisplay { get; private set; } = "0 ALERTS";
    public Brush AlertCountBrush { get; private set; } = MutedBrush;
    public Brush AlertCountBg { get; private set; } = NeutralBg;

    public bool CanReboot => _sensor is not null && _sensor.RebootTicksRemaining == 0 && !_rebootOrdered;
    public string RebootButtonLabel => _sensor is { RebootTicksRemaining: > 0 }
        ? $"Rebooting ({_sensor.RebootTicksRemaining}m)..."
        : (_rebootOrdered ? "Reboot Ordered..." : "Reboot Sensor");
    public ActionButtonLifecycleState RebootButtonActionState => (_rebootOrdered || _sensor is { RebootTicksRemaining: > 0 })
        ? ActionButtonLifecycleState.EXECUTING
        : ActionButtonLifecycleState.IDLE;

    public bool IsDiscreteSensor => _sensor?.ThresholdMode == SensorThresholdMode.DISCRETE_STATUS;

    public static string FormatIntervalLabel(int ticks) => ticks switch
    {
        1 => "1m",
        5 => "5m",
        15 => "15m",
        30 => "30m",
        60 => "1h",
        240 => "4h",
        _ => $"{ticks}m"
    };

    public static string FormatIntervalSpan(int ticks)
    {
        double totalHours = (SensorHistoryStore.MaxSamplesPerSensor * ticks) / 60.0;
        return totalHours >= 24.0 ? $"~{totalHours / 24.0:F1} d" : $"~{totalHours:F1} hr";
    }

    public int ResolveValueDecimals()
    {
        if (_sensor is null) return 1;
        string u = _sensor.Unit;
        if (string.Equals(u, "p.u.", StringComparison.OrdinalIgnoreCase)) return 3;
        if (string.Equals(u, "RPM", StringComparison.OrdinalIgnoreCase)
            || string.Equals(u, "cycles", StringComparison.OrdinalIgnoreCase)
            || string.Equals(u, "hrs", StringComparison.OrdinalIgnoreCase)
            || string.Equals(u, "ppm", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        return 1;
    }

    public string FormatNumericValue(double value)
    {
        if (_sensor is null) return value.ToString("F1", CultureInfo.InvariantCulture);
        if (IsDiscreteSensor) return value >= 0.5 ? "OPEN" : "CLOSED";
        int dec = ResolveValueDecimals();
        string num = value.ToString($"F{dec}", CultureInfo.InvariantCulture);
        string u = _sensor.Unit;
        if (string.IsNullOrEmpty(u)) return num;
        return u == "%" ? $"{num}%" : $"{num} {u}";
    }

    public void MarkRebootOrdered()
    {
        _rebootOrdered = true;
        _rebootOrderedTick = _session.CurrentSnapshot.Tick;
        OnPropertyChanged(nameof(CanReboot));
        OnPropertyChanged(nameof(RebootButtonLabel));
        OnPropertyChanged(nameof(RebootButtonActionState));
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
        OnPropertyChanged(nameof(WatchButtonActionState));
        OnPropertyChanged(nameof(HasMaiBarVisibility));
        OnPropertyChanged(nameof(MaiLabel));
        OnPropertyChanged(nameof(MaiMinValue));
        OnPropertyChanged(nameof(MaiMaxValue));
        OnPropertyChanged(nameof(MaiNormalLow));
        OnPropertyChanged(nameof(MaiNormalHigh));
        OnPropertyChanged(nameof(MaiWarnThreshold));
        OnPropertyChanged(nameof(MaiCritThreshold));
        OnPropertyChanged(nameof(MaiCurrentValue));
        OnPropertyChanged(nameof(MaiUnit));
        OnPropertyChanged(nameof(MaiTrend));
        OnPropertyChanged(nameof(MaiIsCritical));
    }

    public void SetSampleInterval(int intervalTicks)
    {
        _session.SetSensorSampleIntervalTicks(_canonicalSensorId, intervalTicks);
        RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    public void ResetHistory()
    {
        _session.ClearSensorHistory(_canonicalSensorId);
        RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    public bool TryAddCustomRule()
    {
        if (!double.TryParse(NewRuleThresholdText, NumberStyles.Float, CultureInfo.InvariantCulture, out double threshold))
        {
            return false;
        }

        _session.AddUserAlarmRule(_canonicalSensorId, NewRuleComparisonOp, threshold, NewRuleSeverity, NewRuleLabel);
        NewRuleLabel = string.Empty;
        RefreshUserAlarmRules();
        OnPropertyChanged(nameof(NewRuleLabel));
        return true;
    }

    public void ToggleCustomRuleEnabled(string ruleId)
    {
        var existing = _session.GetUserAlarmRules(_canonicalSensorId).FirstOrDefault(r => r.RuleId == ruleId);
        if (existing is null) return;
        _session.UpdateUserAlarmRule(existing.RuleId, existing.ComparisonOp, existing.ThresholdValue, existing.Severity, existing.CustomLabel, !existing.Enabled);
        RefreshUserAlarmRules();
    }

    public void DeleteCustomRule(string ruleId)
    {
        _session.DeleteUserAlarmRule(ruleId);
        RefreshUserAlarmRules();
    }

    public (UserSensorAlarmRule? SourceRule, IReadOnlyList<(string SensorId, string SensorName, bool AlreadyExists)> Targets) PreviewCopyRule(string ruleId) =>
        _session.PreviewCopyUserAlarmRuleToSimilarSensors(ruleId);

    public void ConfirmCopyRuleToAll(string ruleId)
    {
        _session.CopyUserAlarmRuleToSimilarSensors(ruleId);
        RefreshUserAlarmRules();
    }

    public OemSensorAlertRowItem? FindOemAlertRow(string alarmCode) =>
        OemAlarmMonitors.FirstOrDefault(r => string.Equals(r.AlarmCode, alarmCode, StringComparison.OrdinalIgnoreCase));

    public bool SetOemAlertSilenced(string alarmCode, bool silenced)
    {
        bool ok = _session.SetOemSensorAlertSilenced(_canonicalSensorId, alarmCode, silenced);
        if (ok)
        {
            RefreshOemAlarmMonitors();
        }
        return ok;
    }

    public void RefreshOemAlarmMonitors()
    {
        var catalog = MessageCatalog.ForLocale(_session.ActiveLocale);
        var definitions = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(_canonicalSensorId);
        var rows = new List<OemSensorAlertRowItem>(definitions.Count);

        foreach (var def in definitions)
        {
            bool silenced = _session.IsOemSensorAlertSilenced(_canonicalSensorId, def.AlarmCode);
            Brush sevBrush = ScadaAlarmPalette.ResolveAccentBrush(def.Severity);
            string alertName = catalog.FormatTitle(def.MessageId) ?? def.MessageId;
            string description = catalog.FormatDetail(def.MessageId) ?? string.Empty;

            rows.Add(new OemSensorAlertRowItem(
                MonitorKey: def.MonitorKey,
                AlarmCode: def.AlarmCode,
                AlertName: alertName,
                Severity: def.Severity,
                SeverityDisplay: def.Severity.ToString(),
                SeverityBrush: silenced ? MutedBrush : sevBrush,
                ConditionDisplay: def.ConditionDisplay,
                Description: description,
                IsSilenced: silenced,
                StateDisplay: silenced ? "SILENCED" : "ACTIVE",
                StateBrush: silenced ? WarningBrush : NominalBrush,
                RowBorderBrush: silenced ? WarningBrush : NeutralBorder,
                ActionButtonLabel: silenced ? "Unsilence" : "Silence",
                ActionButtonBorderBrush: silenced ? NominalBrush : CriticalBrush,
                ActionButtonTooltip: silenced
                    ? $"Unsilence OEM monitor {def.AlarmCode}"
                    : $"Silence OEM monitor {def.AlarmCode}"));
        }

        SyncCollection(OemAlarmMonitors, rows);
        OnPropertyChanged(nameof(HasOemAlertsVisibility));
        OnPropertyChanged(nameof(HasNoOemAlertsVisibility));
        RefreshOverlayLegend();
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
            bool silenced = !r.Enabled;
            (string stateText, Brush stateBrush) = silenced
                ? ("SILENCED", WarningBrush)
                : (r.IsTriggered ? ("TRIGGERED", WarningBrush) : ("ACTIVE", NominalBrush));

            rows.Add(new UserSensorAlarmRowItem(
                RuleId: r.RuleId,
                AlarmCode: r.AlarmCode,
                SensorId: r.SensorId,
                SensorName: sensorName,
                LocationDisplay: loc,
                ConditionDisplay: $"{opStr} {r.ThresholdValue.ToString($"F{ResolveValueDecimals()}", CultureInfo.InvariantCulture)} {unit}".Trim(),
                SeverityDisplay: r.Severity.ToString(),
                SeverityBrush: silenced ? MutedBrush : sevBrush,
                LabelDisplay: string.IsNullOrWhiteSpace(r.CustomLabel) ? "(No note)" : r.CustomLabel,
                StateDisplay: stateText,
                StateBrush: stateBrush,
                Enabled: r.Enabled,
                RawRule: r,
                IsSilenced: silenced,
                RowBorderBrush: silenced ? WarningBrush : NeutralBorder,
                ActionButtonLabel: silenced ? "Unsilence" : "Silence",
                ActionButtonTooltip: silenced
                    ? $"Unsilence custom alert {r.AlarmCode}"
                    : $"Silence custom alert {r.AlarmCode}",
                PriorityTier: ScadaEventRouter.ResolvePriorityTier(r.Severity, isLoto: false)));
        }

        SyncCollection(UserAlarmRules, rows);
        OnPropertyChanged(nameof(HasUserRulesVisibility));
        OnPropertyChanged(nameof(HasNoUserRulesVisibility));
        RefreshOverlayLegend();
    }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        _sensor = ScadaSensorStatusBuilder.FindSensorById(snapshot, _canonicalSensorId);
        _history = _session.GetSensorHistory(_canonicalSensorId);
        IsWatched = _session.IsSensorWatched(_canonicalSensorId);

        int currentDay = Math.Max(1, snapshot.WeatherSite.DayNumber);
        int defaultCadence = _sensor?.DefaultSampleIntervalTicks ?? SensorHistoryStore.SampleIntervalTicks;
        ActiveSampleIntervalTicks = _session.GetSensorSampleIntervalTicks(_canonicalSensorId, defaultCadence);

        var cadList = new List<SensorCadenceOptionItem>(SensorHistoryStore.AllowedSampleIntervalsTicks.Length);
        for (int i = 0; i < SensorHistoryStore.AllowedSampleIntervalsTicks.Length; i++)
        {
            int ticks = SensorHistoryStore.AllowedSampleIntervalsTicks[i];
            bool selected = ticks == ActiveSampleIntervalTicks;
            cadList.Add(new SensorCadenceOptionItem(
                IntervalTicks: ticks,
                Label: FormatIntervalLabel(ticks),
                WindowSpan: FormatIntervalSpan(ticks),
                IsSelected: selected,
                ActionState: ActionButtonDispatch.ResolveInstantToggle(selected)));
        }
        SyncCollection(CadenceOptions, cadList);

        if (_sensor is not null)
        {
            SensorName = _sensor.SensorName;
            SensorUnitDisplay = _sensor.Unit;
            bool isUnavailable = SensorHistoryStore.IsSensorReadingUnavailable(_sensor);
            bool isParentLoto = _sensor.ParentAssetLotoLocked;
            bool isCtrlDown = _sensor.ControllerHealthState is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;

            // Header badge & color (LOTO Grey when parent asset is in LOTO and sensor itself is online)
            if (isParentLoto && !isUnavailable && _sensor.HealthLevel == ScadaSensorHealthLevel.ONLINE)
            {
                StatusLabel = "LOTO";
                StatusBrush = LotoBrush;
                StatusBg = LotoBg;
            }
            else
            {
                StatusLabel = _sensor.StatusLabel;
                (StatusBrush, StatusBg) = _sensor.HealthLevel switch
                {
                    ScadaSensorHealthLevel.CRITICAL => (CriticalBrush, CriticalBg),
                    ScadaSensorHealthLevel.WARNING => (WarningBrush, WarningBg),
                    ScadaSensorHealthLevel.COMMS_LOSS => (CommsBrush, CommsBg),
                    _ => (NominalBrush, NominalBg)
                };
            }

            CurrentValueDisplay = isUnavailable ? "UNKN" : _sensor.CurrentValueDisplay;
            HeaderReadingBrush = isUnavailable
                ? CommsBrush
                : (isParentLoto && _sensor.HealthLevel == ScadaSensorHealthLevel.ONLINE
                    ? LotoBrush
                    : (_sensor.HealthLevel == ScadaSensorHealthLevel.WARNING
                        ? WarningBrush
                        : (_sensor.HealthLevel == ScadaSensorHealthLevel.CRITICAL ? CriticalBrush : WhiteBrush)));

            // Clickable Breadcrumb (Tier 2 > Tier 3 > Sensor ID)
            Tier2HostEntityId = _sensor.HostEntityId;
            Tier2Label = isParentLoto ? $"{_sensor.LocationDisplay} [LOTO]" : _sensor.LocationDisplay;
            Tier2BorderBrush = isParentLoto ? LotoBrush : NeutralBorder;
            Tier2ForegroundBrush = isParentLoto ? LotoBrush : WhiteBrush;
            Tier2BackgroundBrush = isParentLoto ? LotoBg : NeutralBg;

            Tier3ControllerId = _sensor.ControllerModuleId;
            Tier3Label = string.IsNullOrWhiteSpace(_sensor.ControllerModuleId)
                ? _sensor.OwnerEngine.ToString()
                : $"{_sensor.ControllerModuleId} [{_sensor.ControllerHealthState}]";
            Tier3BorderBrush = isCtrlDown ? CommsBrush : NeutralBorder;
            Tier3ForegroundBrush = isCtrlDown ? CommsBrush : WhiteBrush;
            Tier3BackgroundBrush = isCtrlDown ? CommsBg : NeutralBg;

            if (!_ruleEditorInitialized)
            {
                _ruleEditorInitialized = true;
                double suggested = _sensor.WarningThreshold > 0.0
                    ? _sensor.WarningThreshold
                    : (double.IsFinite(_sensor.CurrentNumericValue)
                        ? Math.Round(_sensor.CurrentNumericValue, ResolveValueDecimals())
                        : 0.0);
                NewRuleThresholdText = suggested.ToString($"F{ResolveValueDecimals()}", CultureInfo.InvariantCulture);
                NewRuleComparisonOp = _sensor.ThresholdMode == SensorThresholdMode.LOWER_BOUND
                    ? SensorAlarmComparisonOp.LESS_OR_EQUAL
                    : SensorAlarmComparisonOp.GREATER_OR_EQUAL;
            }

            if (_rebootOrdered && (_sensor.RebootTicksRemaining > 0 || snapshot.Tick >= _rebootOrderedTick + 3))
            {
                _rebootOrdered = false;
            }

            // Compute valid-sample-only stats
            CurrentStats = ComputeStats(_history, _sensor, ActiveSampleIntervalTicks);

            // Compact inline MAI projection when sensor is numeric with factory warning/critical thresholds.
            if (!isUnavailable
                && !CurrentStats.IsDiscrete
                && double.IsFinite(_sensor.CurrentNumericValue)
                && double.IsFinite(_sensor.WarningThreshold)
                && double.IsFinite(_sensor.CriticalThreshold)
                && Math.Abs(_sensor.WarningThreshold - _sensor.CriticalThreshold) > 1e-6)
            {
                bool lowerBound = _sensor.ThresholdMode == SensorThresholdMode.LOWER_BOUND;
                double lo = Math.Min(_sensor.CriticalThreshold, Math.Min(_sensor.WarningThreshold, _sensor.CurrentNumericValue));
                double hi = Math.Max(_sensor.CriticalThreshold, Math.Max(_sensor.WarningThreshold, _sensor.CurrentNumericValue));
                double pad = Math.Max((hi - lo) * 0.25, 1.0);
                MaiMinValue = lo - pad;
                MaiMaxValue = hi + pad;
                MaiNormalLow = lowerBound ? _sensor.WarningThreshold : MaiMinValue;
                MaiNormalHigh = lowerBound ? MaiMaxValue : _sensor.WarningThreshold;
                MaiWarnThreshold = _sensor.WarningThreshold;
                MaiCritThreshold = _sensor.CriticalThreshold;
                MaiCurrentValue = _sensor.CurrentNumericValue;
                MaiUnit = _sensor.Unit;
                MaiLabel = string.IsNullOrWhiteSpace(_sensor.SensorName) ? _sensor.SensorId : _sensor.SensorName;
                MaiTrend = CurrentStats.TrendPerHour > 0.05
                    ? Controls.ScadaMaiTrend.Up
                    : (CurrentStats.TrendPerHour < -0.05 ? Controls.ScadaMaiTrend.Down : Controls.ScadaMaiTrend.Flat);
                MaiIsCritical = _sensor.HealthLevel == ScadaSensorHealthLevel.CRITICAL;
                HasMaiBarVisibility = Visibility.Visible;
            }
            else
            {
                HasMaiBarVisibility = Visibility.Collapsed;
            }

            // Hero Card 1: Live Reading & Status (ui-style-guide §4.2: quiet neutral hero card borders)
            HeroReadingValue = CurrentValueDisplay;
            HeroReadingValueBrush = HeaderReadingBrush;
            HeroReadingBorderBrush = NeutralBorder;
            HeroReadingBgBrush = NeutralBg;
            HeroReadingSub = isUnavailable
                ? (CurrentStats.LastValidValue.HasValue
                    ? $"Last valid: {FormatNumericValue(CurrentStats.LastValidValue.Value)} • {CurrentStats.NullCount} UNKN"
                    : $"{CurrentStats.NullCount} UNKN (no valid data)")
                : (isParentLoto
                    ? $"Parent {_sensor.HostEntityId} LOTO"
                    : FormatBandSummaryShort(_sensor));

            // Hero Card 2: Trend & Spread
            int dec = ResolveValueDecimals();
            int sdDec = dec == 3 ? 3 : (dec == 0 ? 0 : 2);
            if (CurrentStats.IsDiscrete)
            {
                HeroTrendValue = $"{CurrentStats.DiscreteOpenCount} transitions";
                HeroTrendSub = $"{CurrentStats.DiscretePctOpen:F1}% valid OPEN";
                HeroTrendBorderBrush = NeutralBorder;
                HeroTrendValueBrush = WhiteBrush;
            }
            else if (CurrentStats.IsEmpty)
            {
                HeroTrendValue = "--";
                HeroTrendSub = "0 valid samples";
                HeroTrendBorderBrush = NeutralBorder;
                HeroTrendValueBrush = MutedBrush;
            }
            else
            {
                string sign = CurrentStats.TrendPerHour >= 0 ? "+" : "";
                HeroTrendValue = $"{sign}{CurrentStats.TrendPerHour.ToString($"F{sdDec}", CultureInfo.InvariantCulture)} {_sensor.Unit}/hr";
                HeroTrendSub = $"σ {CurrentStats.StdDev.ToString($"F{sdDec}", CultureInfo.InvariantCulture)} • Margin {CurrentStats.MarginDisplay}";
                bool warnMargin = CurrentStats.MarginToWarn is < 0 && !isParentLoto;
                HeroTrendBorderBrush = NeutralBorder;
                HeroTrendValueBrush = warnMargin ? WarningBrush : WhiteBrush;
            }

            // Hero Card 3: Service & Install Provenance
            int installDay = Math.Max(1, _sensor.InstalledDay);
            int lastDay = Math.Max(1, _sensor.LastServicedDay);
            int intervalDays = Math.Max(1, _sensor.RecommendedServiceIntervalDays);
            int nextDueDay = lastDay + intervalDays;
            int daysUntilDue = nextDueDay - currentDay;

            if (_sensor.LastServiceAction == SensorServiceAction.NONE && _sensor.LastServiceType == SensorServiceType.FACTORY_INSTALL)
            {
                HeroServiceValue = $"Day {installDay} (Never Inspected)";
                HeroServiceSub = $"Factory Install • Due Day {nextDueDay}";
            }
            else
            {
                string actionWord = _sensor.LastServiceAction switch
                {
                    SensorServiceAction.INSPECTED => "Inspected",
                    SensorServiceAction.TESTED => "Tested",
                    _ => "Serviced"
                };
                string teamWord = _sensor.LastServiceType == SensorServiceType.CONTRACTOR ? "Contractor" : "Plant Crew";
                HeroServiceValue = $"Day {lastDay} • {actionWord} ({teamWord})";
                HeroServiceSub = $"Installed Day {installDay} • Due Day {nextDueDay}";
            }
            HeroServiceBorderBrush = NeutralBorder;
            HeroServiceValueBrush = daysUntilDue < 0 ? CriticalBrush : (daysUntilDue <= 14 ? WarningBrush : WhiteBrush);

            // Hero Card 4: Controller & Telemetry
            HeroControllerValue = string.IsNullOrWhiteSpace(_sensor.ControllerModuleId) ? _sensor.OwnerEngine.ToString() : _sensor.ControllerModuleId;
            HeroControllerSub = $"Poll: {_sensor.LatencyDisplay} • {(_sensor.IsCriticalControlSensor ? "Critical Control" : "Telemetry")}";
            HeroControllerBorderBrush = NeutralBorder;
            HeroControllerValueBrush = isCtrlDown ? CommsBrush : WhiteBrush;

            // Chart toolbar meta & span
            PollMetaLine = $"POLL: {_sensor.LatencyDisplay} • DEFAULT CADENCE: {FormatIntervalLabel(defaultCadence)} • CATEGORY: {_sensor.Category.ToUpperInvariant()}";
            WindowSpanDisplay = CurrentStats.NullCount > 0
                ? $"{CurrentStats.ValidCount}/{CurrentStats.TotalCount} valid • {CurrentStats.NullCount} UNKN"
                : $"{_history.Count}/{SensorHistoryStore.MaxSamplesPerSensor} pts • {FormatIntervalSpan(ActiveSampleIntervalTicks)}";

            ApplyStatsToStrip(CurrentStats, _sensor, isParentLoto, sdDec);
            BuildFactoryBandCards(_sensor);
        }

        RefreshAlertHistory();
        RefreshOemAlarmMonitors();
        RefreshUserAlarmRules();
        NotifyAll();
    }

    private void ApplyStatsToStrip(SensorHistoryStats stats, ScadaSensorStatusItem sensor, bool isParentLoto, int sdDec)
    {
        if (stats.IsDiscrete)
        {
            Stat1Label = "CURRENT";
            Stat1Value = CurrentValueDisplay;
            Stat1Sub = "Contact state";
            Stat2Label = "TRANSITIONS";
            Stat2Value = stats.DiscreteOpenCount.ToString(CultureInfo.InvariantCulture);
            Stat2Sub = "Samples OPEN";
            Stat3Label = "TIME OPEN";
            Stat3Value = $"{stats.DiscretePctOpen:F1}%";
            Stat3Sub = $"Last {stats.ValidCount} valid";
            Stat4Label = "STD DEV (σ)";
            Stat4Value = "N/A";
            Stat4Sub = "Discrete signal";
            Stat5Label = "TREND (Δ/HR)";
            Stat5Value = "N/A";
            Stat5Sub = "Discrete signal";
            Stat6Label = "MARGIN TO WARN";
            Stat6Value = "State";
            Stat6Sub = "Event-driven";
            Stat6ValueBrush = NominalBrush;
            return;
        }

        Stat1Label = "MIN";
        Stat2Label = "AVG";
        Stat3Label = "MAX";
        Stat4Label = "STD DEV (σ)";
        Stat5Label = "TREND (Δ/HR)";
        Stat6Label = "MARGIN TO WARN";

        if (stats.IsEmpty)
        {
            Stat1Value = "--"; Stat1Sub = "0 valid pts";
            Stat2Value = "--"; Stat2Sub = $"{stats.NullCount} UNKN";
            Stat3Value = "--"; Stat3Sub = "0 valid pts";
            Stat4Value = "--"; Stat4Sub = "No data";
            Stat5Value = "--"; Stat5Sub = "No data";
            Stat6Value = "UNKN"; Stat6Sub = "Unavailable";
            Stat6ValueBrush = CommsBrush;
            return;
        }

        string trSign = stats.TrendPerHour >= 0 ? "+" : "";
        Stat1Value = FormatNumericValue(stats.Min); Stat1Sub = "Valid low";
        Stat2Value = FormatNumericValue(stats.Avg); Stat2Sub = $"Mean of {stats.ValidCount} valid";
        Stat3Value = FormatNumericValue(stats.Max); Stat3Sub = "Valid peak";
        Stat4Value = $"{stats.StdDev.ToString($"F{sdDec}", CultureInfo.InvariantCulture)} {sensor.Unit}".Trim(); Stat4Sub = "Spread";
        Stat5Value = $"{trSign}{stats.TrendPerHour.ToString($"F{sdDec}", CultureInfo.InvariantCulture)}"; Stat5Sub = "Valid slope";
        Stat6Value = stats.MarginDisplay;
        Stat6Sub = stats.CurrentIsNull
            ? "Current UNKN"
            : (isParentLoto ? "Asset isolated" : $"{stats.PctInWarnOrCrit:F0}% valid in Warn+");
        Stat6ValueBrush = stats.CurrentIsNull
            ? CommsBrush
            : (isParentLoto
                ? LotoBrush
                : (stats.MarginToWarn is < 0 ? WarningBrush : NominalBrush));
    }

    private void BuildFactoryBandCards(ScadaSensorStatusItem sensor)
    {
        var cards = new List<SensorThresholdSummaryItem>();
        int dec = ResolveValueDecimals();
        string unit = sensor.Unit;
        string suffix = string.IsNullOrEmpty(unit) ? string.Empty : (unit == "%" ? "%" : $" {unit}");

        switch (sensor.ThresholdMode)
        {
            case SensorThresholdMode.LOWER_BOUND:
                cards.Add(new("NOMINAL (ONLINE)", $"> {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}", "Factory operating band", NominalBrush));
                cards.Add(new("WARNING", $"<= {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}", "Badge Amber (no alarm)", WarningBrush));
                cards.Add(new("CRITICAL", $"<= {sensor.CriticalThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}", "Badge Red (no alarm)", CriticalBrush));
                BandLegendSummary = $"Nom > {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}  •  Warn <= {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}  •  Crit <= {sensor.CriticalThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}";
                break;

            case SensorThresholdMode.UPPER_BOUND:
                cards.Add(new("NOMINAL (ONLINE)", $"< {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}", "Factory operating band", NominalBrush));
                cards.Add(new("WARNING", $">= {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}", "Badge Amber (no alarm)", WarningBrush));
                cards.Add(new("CRITICAL", $">= {sensor.CriticalThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}", "Badge Red (no alarm)", CriticalBrush));
                BandLegendSummary = $"Nom < {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}  •  Warn >= {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}  •  Crit >= {sensor.CriticalThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}";
                break;

            case SensorThresholdMode.TWO_SIDED_BAND:
                cards.Add(new("NOMINAL BAND", $"{sensor.WarningLowThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)} to {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}", "Factory deadband", NominalBrush));
                cards.Add(new("WARNING BAND", $"<= {sensor.WarningLowThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)} or >= {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}", "Badge Amber (no alarm)", WarningBrush));
                cards.Add(new("CRITICAL BAND", $"<= {sensor.CriticalLowThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)} or >= {sensor.CriticalThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}", "Protection boundary", CriticalBrush));
                BandLegendSummary = $"Nom {sensor.WarningLowThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}–{sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}  •  Warn <= {sensor.WarningLowThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)} / >= {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}";
                break;

            case SensorThresholdMode.DISCRETE_STATUS:
                cards.Add(new("DISCRETE CONTACT", "CLOSED (0) / OPEN (1)", "Binary contact; no analog factory band", NominalBrush));
                BandLegendSummary = "Discrete Contact: 0 = CLOSED, 1 = OPEN";
                break;

            default:
                cards.Add(new("INFORMATIONAL", "No factory threshold band", "Telemetry reading only", MutedBrush));
                BandLegendSummary = "No analog factory status bands";
                break;
        }

        SyncCollection(FactoryBandCards, cards);
    }

    private string FormatBandSummaryShort(ScadaSensorStatusItem sensor)
    {
        int dec = ResolveValueDecimals();
        string suffix = string.IsNullOrEmpty(sensor.Unit) ? string.Empty : (sensor.Unit == "%" ? "%" : $" {sensor.Unit}");
        return sensor.ThresholdMode switch
        {
            SensorThresholdMode.LOWER_BOUND => $"Warn <= {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix} • Crit <= {sensor.CriticalThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}",
            SensorThresholdMode.UPPER_BOUND => $"Warn >= {sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix} • Crit >= {sensor.CriticalThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}",
            SensorThresholdMode.TWO_SIDED_BAND => $"Nom {sensor.WarningLowThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}–{sensor.WarningThreshold.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}",
            SensorThresholdMode.DISCRETE_STATUS => "Discrete contact state",
            _ => "No analog thresholds"
        };
    }

    private void RefreshOverlayLegend()
    {
        int activeOem = OemAlarmMonitors.Count(static o => !o.IsSilenced);
        int activeUsr = UserAlarmRules.Count(static u => u.Enabled);
        OverlayLegendSummary = $"OEM ({activeOem})  •  USR ({activeUsr})";
        OnPropertyChanged(nameof(OverlayLegendSummary));
    }

    public static SensorHistoryStats ComputeStats(
        IReadOnlyList<SensorHistoryPoint> history,
        ScadaSensorStatusItem sensor,
        int intervalTicks)
    {
        bool isDiscrete = sensor.ThresholdMode == SensorThresholdMode.DISCRETE_STATUS;
        int total = history.Count;
        var valid = new List<(int Index, double Value)>(total);
        for (int i = 0; i < total; i++)
        {
            if (history[i].HasValue)
            {
                valid.Add((i, history[i].Value));
            }
        }
        int nullCount = total - valid.Count;

        if (isDiscrete)
        {
            int opens = valid.Count(static p => p.Value >= 0.5);
            return new SensorHistoryStats(true, valid.Count == 0, valid.Count, total, nullCount, 0, 0, 0, 0, 0, null, "State", 0,
                valid.Count > 0 ? valid[^1].Value : null,
                total > 0 && !history[^1].HasValue,
                opens,
                valid.Count > 0 ? (opens / (double)valid.Count) * 100.0 : 0.0);
        }

        if (valid.Count == 0)
        {
            return new SensorHistoryStats(false, true, 0, total, nullCount, 0, 0, 0, 0, 0, null, "UNKN", 0, null, total > 0, 0, 0);
        }

        double min = double.MaxValue;
        double max = double.MinValue;
        double sum = 0.0;
        int warnCount = 0;
        for (int i = 0; i < valid.Count; i++)
        {
            double v = valid[i].Value;
            if (v < min) min = v;
            if (v > max) max = v;
            sum += v;

            bool inWarn = sensor.ThresholdMode switch
            {
                SensorThresholdMode.LOWER_BOUND => v <= sensor.WarningThreshold,
                SensorThresholdMode.UPPER_BOUND => v >= sensor.WarningThreshold,
                SensorThresholdMode.TWO_SIDED_BAND => v <= sensor.WarningLowThreshold || v >= sensor.WarningThreshold,
                _ => false
            };
            if (inWarn) warnCount++;
        }

        double avg = sum / valid.Count;
        double varSum = 0.0;
        for (int i = 0; i < valid.Count; i++)
        {
            double diff = valid[i].Value - avg;
            varSum += diff * diff;
        }
        double stdDev = Math.Sqrt(varSum / valid.Count);

        var first = valid[0];
        var last = valid[^1];
        double totalHours = last.Index > first.Index
            ? Math.Max(1.0 / 60.0, ((last.Index - first.Index) * Math.Max(1, intervalTicks)) / 60.0)
            : 0.0;
        double trendPerHr = totalHours > 0.0 ? (last.Value - first.Value) / totalHours : 0.0;
        bool curIsNull = total > 0 && !history[^1].HasValue;
        double pctWarn = (warnCount / (double)valid.Count) * 100.0;

        double? margin = null;
        string marginDisplay = "N/A";
        if (!curIsNull)
        {
            string suffix = string.IsNullOrEmpty(sensor.Unit) ? string.Empty : (sensor.Unit == "%" ? "%" : $" {sensor.Unit}");
            int dec = string.Equals(sensor.Unit, "p.u.", StringComparison.OrdinalIgnoreCase) ? 3 : (string.Equals(sensor.Unit, "RPM", StringComparison.OrdinalIgnoreCase) ? 0 : 1);
            switch (sensor.ThresholdMode)
            {
                case SensorThresholdMode.LOWER_BOUND:
                    margin = last.Value - sensor.WarningThreshold;
                    marginDisplay = $"{(margin >= 0 ? "+" : "")}{margin.Value.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}";
                    break;
                case SensorThresholdMode.UPPER_BOUND:
                    margin = sensor.WarningThreshold - last.Value;
                    marginDisplay = $"{(margin >= 0 ? "+" : "")}{margin.Value.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}";
                    break;
                case SensorThresholdMode.TWO_SIDED_BAND:
                    margin = Math.Min(last.Value - sensor.WarningLowThreshold, sensor.WarningThreshold - last.Value);
                    marginDisplay = $"{(margin >= 0 ? "+" : "")}{margin.Value.ToString($"F{dec}", CultureInfo.InvariantCulture)}{suffix}";
                    break;
            }
        }
        else
        {
            marginDisplay = "UNKN";
        }

        return new SensorHistoryStats(false, false, valid.Count, total, nullCount, min, avg, max, stdDev, trendPerHr, margin, marginDisplay, pctWarn, last.Value, curIsNull, 0, 0);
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

        SyncCollection(AlertHistory, rows);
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

    public DispatchPrepopulateRequest? BuildInspectDispatchRequest() =>
        BuildSensorDispatchRequest("pw-sensor-inspect", DispatchPriority.SCHEDULE,
            $"Visual inspection of housing, mounting, cabling, and terminations for SCADA sensor '{_sensor?.SensorName}' ({_sensor?.SensorId}).");

    public DispatchPrepopulateRequest? BuildTestDispatchRequest() =>
        BuildSensorDispatchRequest("pw-sensor-test", DispatchPriority.SCHEDULE,
            $"Signal continuity, loop response, and polling test for SCADA sensor '{_sensor?.SensorName}' ({_sensor?.SensorId}).");

    public DispatchPrepopulateRequest? BuildServiceDispatchRequest()
    {
        if (_sensor is null) return null;
        bool urgent = _sensor.HardwareFaultActive || _sensor.HealthPct <= 0.0;
        return BuildSensorDispatchRequest("pw-sensor-service",
            urgent ? DispatchPriority.EMERGENCY : DispatchPriority.SCHEDULE,
            $"Calibration or hardware replacement of SCADA sensor '{_sensor.SensorName}' ({_sensor.SensorId}) under LOTO.");
    }

    private DispatchPrepopulateRequest? BuildSensorDispatchRequest(string templateId, DispatchPriority priority, string notes)
    {
        if (_sensor is null) return null;
        return new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            TemplateId: templateId,
            LocationId: _sensor.HostEntityId,
            Priority: priority,
            ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
            OperatorNotes: notes,
            TargetSensorId: _sensor.SensorId,
            TargetControllerModuleId: _sensor.ControllerModuleId,
            SourceContextBadge: $"From Sensor {_sensor.SensorId}");
    }

    private static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> next) =>
        ObservableCollectionSync.SyncInPlace(target, next);

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(SensorName));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusBg));
        OnPropertyChanged(nameof(CurrentValueDisplay));
        OnPropertyChanged(nameof(HeaderReadingBrush));
        OnPropertyChanged(nameof(Tier2HostEntityId));
        OnPropertyChanged(nameof(Tier2Label));
        OnPropertyChanged(nameof(Tier2BorderBrush));
        OnPropertyChanged(nameof(Tier2ForegroundBrush));
        OnPropertyChanged(nameof(Tier2BackgroundBrush));
        OnPropertyChanged(nameof(Tier3ControllerId));
        OnPropertyChanged(nameof(Tier3Label));
        OnPropertyChanged(nameof(Tier3BorderBrush));
        OnPropertyChanged(nameof(Tier3ForegroundBrush));
        OnPropertyChanged(nameof(Tier3BackgroundBrush));
        OnPropertyChanged(nameof(HeroReadingValue));
        OnPropertyChanged(nameof(HeroReadingSub));
        OnPropertyChanged(nameof(HeroReadingBorderBrush));
        OnPropertyChanged(nameof(HeroReadingValueBrush));
        OnPropertyChanged(nameof(HeroReadingBgBrush));
        OnPropertyChanged(nameof(HeroTrendValue));
        OnPropertyChanged(nameof(HeroTrendSub));
        OnPropertyChanged(nameof(HeroTrendBorderBrush));
        OnPropertyChanged(nameof(HeroTrendValueBrush));
        OnPropertyChanged(nameof(HeroServiceValue));
        OnPropertyChanged(nameof(HeroServiceSub));
        OnPropertyChanged(nameof(HeroServiceBorderBrush));
        OnPropertyChanged(nameof(HeroServiceValueBrush));
        OnPropertyChanged(nameof(HeroControllerValue));
        OnPropertyChanged(nameof(HeroControllerSub));
        OnPropertyChanged(nameof(HeroControllerBorderBrush));
        OnPropertyChanged(nameof(HeroControllerValueBrush));
        OnPropertyChanged(nameof(PollMetaLine));
        OnPropertyChanged(nameof(WindowSpanDisplay));
        OnPropertyChanged(nameof(BandLegendSummary));
        OnPropertyChanged(nameof(OverlayLegendSummary));
        OnPropertyChanged(nameof(Stat1Label)); OnPropertyChanged(nameof(Stat1Value)); OnPropertyChanged(nameof(Stat1Sub));
        OnPropertyChanged(nameof(Stat2Label)); OnPropertyChanged(nameof(Stat2Value)); OnPropertyChanged(nameof(Stat2Sub));
        OnPropertyChanged(nameof(Stat3Label)); OnPropertyChanged(nameof(Stat3Value)); OnPropertyChanged(nameof(Stat3Sub));
        OnPropertyChanged(nameof(Stat4Label)); OnPropertyChanged(nameof(Stat4Value)); OnPropertyChanged(nameof(Stat4Sub));
        OnPropertyChanged(nameof(Stat5Label)); OnPropertyChanged(nameof(Stat5Value)); OnPropertyChanged(nameof(Stat5Sub));
        OnPropertyChanged(nameof(Stat6Label)); OnPropertyChanged(nameof(Stat6Value)); OnPropertyChanged(nameof(Stat6Sub));
        OnPropertyChanged(nameof(Stat6ValueBrush));
        OnPropertyChanged(nameof(IsWatched));
        OnPropertyChanged(nameof(WatchButtonLabel));
        OnPropertyChanged(nameof(WatchButtonActionState));
        OnPropertyChanged(nameof(HasMaiBarVisibility));
        OnPropertyChanged(nameof(MaiLabel));
        OnPropertyChanged(nameof(MaiMinValue));
        OnPropertyChanged(nameof(MaiMaxValue));
        OnPropertyChanged(nameof(MaiNormalLow));
        OnPropertyChanged(nameof(MaiNormalHigh));
        OnPropertyChanged(nameof(MaiWarnThreshold));
        OnPropertyChanged(nameof(MaiCritThreshold));
        OnPropertyChanged(nameof(MaiCurrentValue));
        OnPropertyChanged(nameof(MaiUnit));
        OnPropertyChanged(nameof(MaiTrend));
        OnPropertyChanged(nameof(MaiIsCritical));
        OnPropertyChanged(nameof(TotalAlertCount));
        OnPropertyChanged(nameof(AlertCountDisplay));
        OnPropertyChanged(nameof(AlertCountBrush));
        OnPropertyChanged(nameof(AlertCountBg));
        OnPropertyChanged(nameof(HasAlertsVisibility));
        OnPropertyChanged(nameof(HasNoAlertsVisibility));
        OnPropertyChanged(nameof(HasOemAlertsVisibility));
        OnPropertyChanged(nameof(HasNoOemAlertsVisibility));
        OnPropertyChanged(nameof(HasUserRulesVisibility));
        OnPropertyChanged(nameof(HasNoUserRulesVisibility));
        OnPropertyChanged(nameof(CanReboot));
        OnPropertyChanged(nameof(RebootButtonLabel));
        OnPropertyChanged(nameof(RebootButtonActionState));
        OnPropertyChanged(nameof(SensorUnitDisplay));
    }
}
