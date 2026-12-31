using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class AlertsManagementViewModel : ObservableBase
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush CriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush InfoBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextSecondary;
    private static Brush NeutralBorder => ScadaThemeManager.CurrentPalette.BorderMinor;

    private readonly ISimulationSessionHost _session;
    private UserSensorAlarmRowItem? _selectedRule;
    private SensorAlarmComparisonOp _editOp = SensorAlarmComparisonOp.GREATER_OR_EQUAL;
    private string _editThresholdText = string.Empty;
    private AlarmSeverity _editSeverity = AlarmSeverity.INFO;
    private string _editLabel = string.Empty;
    private bool _editEnabled = true;
    private string _statusMessage = "Select any custom USR-* alert to edit, silence, or delete. Double-click a row to open its Sensor Diagnostics dialog.";

    public AlertsManagementViewModel(ISimulationSessionHost session)
    {
        _session = session;
        RefreshRules(session.CurrentSnapshot);
    }

    public ObservableCollection<UserSensorAlarmRowItem> Rules { get; } = new();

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

    public string SummaryLine => Rules.Count == 1
        ? "1 custom user SCADA alert rule configured across plant sensors."
        : $"{Rules.Count} custom user SCADA alert rules configured across plant sensors.";

    public Visibility EmptyStateVisibility => Rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public bool HasSelection => _selectedRule is not null;

    public UserSensorAlarmRowItem? SelectedRule
    {
        get => _selectedRule;
        set
        {
            string? previousRuleId = _selectedRule?.RuleId;
            if (SetProperty(ref _selectedRule, value))
            {
                if (value is not null && !string.Equals(previousRuleId, value.RuleId, StringComparison.OrdinalIgnoreCase))
                {
                    _editOp = value.RawRule.ComparisonOp;
                    _editThresholdText = value.RawRule.ThresholdValue.ToString("F1", CultureInfo.InvariantCulture);
                    _editSeverity = value.RawRule.Severity;
                    _editLabel = value.RawRule.CustomLabel;
                    _editEnabled = value.RawRule.Enabled;
                    OnPropertyChanged(nameof(EditOp));
                    OnPropertyChanged(nameof(EditThresholdText));
                    OnPropertyChanged(nameof(EditSeverity));
                    OnPropertyChanged(nameof(EditLabel));
                    OnPropertyChanged(nameof(EditEnabled));
                    OnPropertyChanged(nameof(EditSilenced));
                }
                else if (value is not null && _editEnabled != value.RawRule.Enabled)
                {
                    _editEnabled = value.RawRule.Enabled;
                    OnPropertyChanged(nameof(EditEnabled));
                    OnPropertyChanged(nameof(EditSilenced));
                }
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(ToggleSilenceButtonLabel));
            }
        }
    }

    public SensorAlarmComparisonOp EditOp { get => _editOp; set => SetProperty(ref _editOp, value); }
    public string EditThresholdText { get => _editThresholdText; set => SetProperty(ref _editThresholdText, value); }
    public AlarmSeverity EditSeverity { get => _editSeverity; set => SetProperty(ref _editSeverity, value); }
    public string EditLabel { get => _editLabel; set => SetProperty(ref _editLabel, value); }
    public bool EditEnabled
    {
        get => _editEnabled;
        set
        {
            if (SetProperty(ref _editEnabled, value))
            {
                OnPropertyChanged(nameof(EditSilenced));
            }
        }
    }
    public bool EditSilenced
    {
        get => !_editEnabled;
        set
        {
            if (SetProperty(ref _editEnabled, !value))
            {
                OnPropertyChanged(nameof(EditEnabled));
            }
        }
    }
    public string ToggleSilenceButtonLabel => _selectedRule is { IsSilenced: true } ? "Unsilence" : "Silence";
    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }

    public void RefreshRules(ScadaSnapshot snapshot)
    {
        string? prevSelectedId = _selectedRule?.RuleId;
        var sensorMap = ScadaSensorStatusBuilder.BuildAllSensors(snapshot)
            .ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);

        var next = new List<UserSensorAlarmRowItem>();
        foreach (var r in _session.GetUserAlarmRules())
        {
            sensorMap.TryGetValue(r.SensorId, out var sens);
            string sensorName = sens?.SensorName ?? r.SensorId;
            string location = sens?.LocationDisplay ?? "Site";
            string unit = sens?.Unit ?? string.Empty;
            string opStr = r.ComparisonOp == SensorAlarmComparisonOp.GREATER_OR_EQUAL ? ">=" : "<=";
            Brush sevBrush = ScadaAlarmPalette.ResolveAccentBrush(r.Severity);
            bool silenced = !r.Enabled;
            (string stateText, Brush stateBrush) = silenced
                ? ("SILENCED", WarningBrush)
                : (r.IsTriggered ? ("TRIGGERED", WarningBrush) : ("ACTIVE", NominalBrush));

            next.Add(new UserSensorAlarmRowItem(
                RuleId: r.RuleId,
                AlarmCode: r.AlarmCode,
                SensorId: r.SensorId,
                SensorName: sensorName,
                LocationDisplay: location,
                ConditionDisplay: $"{opStr} {r.ThresholdValue:F1} {unit}".Trim(),
                SeverityDisplay: r.Severity.ToString(),
                SeverityBrush: silenced ? MutedBrush : sevBrush,
                LabelDisplay: string.IsNullOrWhiteSpace(r.CustomLabel) ? "-" : r.CustomLabel,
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

        for (int i = 0; i < next.Count; i++)
        {
            if (i < Rules.Count)
            {
                if (!EqualityComparer<UserSensorAlarmRowItem>.Default.Equals(Rules[i], next[i]))
                {
                    Rules[i] = next[i];
                }
            }
            else
            {
                Rules.Add(next[i]);
            }
        }
        while (Rules.Count > next.Count)
        {
            Rules.RemoveAt(Rules.Count - 1);
        }

        SelectedRule = prevSelectedId is not null
            ? Rules.FirstOrDefault(r => string.Equals(r.RuleId, prevSelectedId, StringComparison.OrdinalIgnoreCase))
            : Rules.FirstOrDefault();

        if (_selectedRule is not null && _editEnabled != _selectedRule.RawRule.Enabled)
        {
            _editEnabled = _selectedRule.RawRule.Enabled;
            OnPropertyChanged(nameof(EditEnabled));
            OnPropertyChanged(nameof(EditSilenced));
        }

        OnPropertyChanged(nameof(ToggleSilenceButtonLabel));
        OnPropertyChanged(nameof(SummaryLine));
        OnPropertyChanged(nameof(EmptyStateVisibility));
    }

    public void SaveSelectedEdit()
    {
        if (_selectedRule is null) return;
        if (!double.TryParse(_editThresholdText, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
        {
            StatusMessage = "Enter a valid numeric threshold before saving.";
            return;
        }

        if (_session.UpdateUserAlarmRule(_selectedRule.RuleId, _editOp, val, _editSeverity, _editLabel, _editEnabled))
        {
            StatusMessage = $"Updated {_selectedRule.AlarmCode} on {_selectedRule.SensorName}.";
            RefreshRules(_session.CurrentSnapshot);
        }
    }

    public void ToggleSelectedEnabled()
    {
        if (_selectedRule is null) return;
        var r = _selectedRule.RawRule;
        bool nextEnabled = !r.Enabled;
        if (_session.UpdateUserAlarmRule(r.RuleId, r.ComparisonOp, r.ThresholdValue, r.Severity, r.CustomLabel, nextEnabled))
        {
            StatusMessage = $"{r.AlarmCode} {(nextEnabled ? "unsilenced" : "silenced")}.";
            RefreshRules(_session.CurrentSnapshot);
        }
    }

    public void ToggleSelectedSilenced() => ToggleSelectedEnabled();

    public void DeleteSelected()
    {
        if (_selectedRule is null) return;
        string code = _selectedRule.AlarmCode;
        if (_session.DeleteUserAlarmRule(_selectedRule.RuleId))
        {
            StatusMessage = $"Deleted custom alert {code}.";
            RefreshRules(_session.CurrentSnapshot);
        }
    }

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
