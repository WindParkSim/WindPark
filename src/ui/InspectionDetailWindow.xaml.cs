using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class InspectionDetailWindow : Window
{
    private static Brush SafetyBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush MaintenanceBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush OtherBrush => ScadaThemeManager.CurrentPalette.TextSecondary;
    private static Brush NominalTextBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush DueSoonBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush OverdueBrush => ScadaThemeManager.CurrentPalette.AccentCrit;

    private readonly InspectionTrackerRowData _row;
    private readonly Action<DispatchPrepopulateRequest>? _onDispatchRequested;
    private readonly Action<string>? _onViewEquipmentRequested;

    private sealed record FleetBreakdownDisplayRow(
        string LocationId,
        string LastTestDisplay,
        string DueDisplay,
        Brush DueBrush,
        string ActiveOrderTag);

    public InspectionDetailWindow(
        InspectionTrackerRowData row,
        Action<DispatchPrepopulateRequest>? onDispatchRequested = null,
        Action<string>? onViewEquipmentRequested = null)
    {
        InitializeComponent();
        _row = row;
        _onDispatchRequested = onDispatchRequested;
        _onViewEquipmentRequested = onViewEquipmentRequested;

        Title = $"WindPark SCADA - Inspection Details ({row.LocationDisplay})";
        WP_INSPDET_TITLE.Text = row.IsFleetGrouped
            ? $"FLEET INSPECTION SUMMARY // {row.LocationDisplay}"
            : $"INSPECTION & TEST RECORD // {row.LocationDisplay}";

        WP_INSPDET_SUBTITLE.Text = row.IsFleetGrouped
            ? "Grouped fleet sweep summary across eligible turbines (operator tracking tool only; generates no alarms)."
            : "Engineered plant equipment test/compliance cycle (operator tracking tool only; generates no alarms).";

        WP_INSPDET_TYPE_TEXT.Text = row.TypeDisplay.ToUpperInvariant();
        WP_INSPDET_DESC_TEXT.Text = row.Description;
        WP_INSPDET_LOCATION_TEXT.Text = row.LocationDisplay;
        WP_INSPDET_LAST_TEXT.Text = row.LastTestDisplay;
        WP_INSPDET_DUE_TEXT.Text = row.DueDisplay;

        WP_INSPDET_CYCLE_TEXT.Text = row.CycleWindowDisplay;
        WP_INSPDET_TEMPLATE_TEXT.Text = string.IsNullOrWhiteSpace(row.LinkedTemplateDisplay)
            ? "Select work order template in Dispatch & Ticketing"
            : row.LinkedTemplateDisplay;

        if (!string.IsNullOrWhiteSpace(row.ActiveWorkOrderSummary))
        {
            WP_INSPDET_ACTIVEWO_ROW.Visibility = Visibility.Visible;
            WP_INSPDET_ACTIVEWO_TEXT.Text = row.ActiveWorkOrderSummary;
        }

        if (!string.IsNullOrWhiteSpace(row.OperatorNotes))
        {
            WP_INSPDET_NOTES_TEXT.Visibility = Visibility.Visible;
            WP_INSPDET_NOTES_TEXT.Text = row.OperatorNotes;
        }

        if (row.IsFleetGrouped && row.FleetBreakdown.Count > 0)
        {
            WP_INSPDET_FLEET_CARD.Visibility = Visibility.Visible;
        }

        if (!row.IsFleetGrouped && !string.IsNullOrWhiteSpace(row.EquipmentDetailTargetId) && _onViewEquipmentRequested is not null)
        {
            WP_INSPDET_EQUIP_BTN.Visibility = Visibility.Visible;
            WP_INSPDET_EQUIP_BTN.Content = row.EquipmentDetailTargetId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
                ? "View Turbine Details..."
                : "BESS & Switchyard...";
        }

        ApplyRowThemeVisuals();
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        DialogSizeMemory.AttachVariableContentFit(this, WP_INSPDET_SCROLL);
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) ApplyRowThemeVisuals();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(ApplyRowThemeVisuals);
    }

    private void ApplyRowThemeVisuals()
    {
        Brush typeBrush = _row.TrackerType switch
        {
            InspectionTrackerType.SAFETY => SafetyBrush,
            InspectionTrackerType.MAINTENANCE => MaintenanceBrush,
            _ => OtherBrush
        };
        WP_INSPDET_TYPE_TEXT.Foreground = typeBrush;
        WP_INSPDET_TYPE_BADGE.BorderBrush = typeBrush;
        WP_INSPDET_DUE_TEXT.Foreground = ResolveDueBrush(_row.Urgency);

        if (_row.IsFleetGrouped && _row.FleetBreakdown.Count > 0)
        {
            WP_INSPDET_FLEET_LIST.ItemsSource = _row.FleetBreakdown
                .Select(static u => new FleetBreakdownDisplayRow(
                    u.LocationId,
                    u.LastTestDisplay,
                    u.DueDisplay,
                    ResolveDueBrush(u.Urgency),
                    string.IsNullOrWhiteSpace(u.ActiveWorkOrderSummary) ? string.Empty : u.ActiveWorkOrderSummary))
                .ToList();
        }
    }

    private void DispatchButton_Click(object sender, RoutedEventArgs e)
    {
        var req = _row.DispatchRequest;
        Close();
        _onDispatchRequested?.Invoke(req);
    }

    private void ViewEquipmentButton_Click(object sender, RoutedEventArgs e)
    {
        string? targetId = _row.EquipmentDetailTargetId;
        Close();
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            _onViewEquipmentRequested?.Invoke(targetId);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private static Brush ResolveDueBrush(InspectionDueUrgency urgency) => urgency switch
    {
        InspectionDueUrgency.OVERDUE => OverdueBrush,
        InspectionDueUrgency.DUE_SOON => DueSoonBrush,
        _ => NominalTextBrush
    };
}
