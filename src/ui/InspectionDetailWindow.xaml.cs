using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class InspectionDetailWindow : Window
{
    private static readonly Brush SafetyBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush MaintenanceBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush OtherBrush = Freeze(Color.FromRgb(203, 213, 225));
    private static readonly Brush NominalTextBrush = Freeze(Color.FromRgb(230, 237, 243));
    private static readonly Brush DueSoonBrush = Freeze(Color.FromRgb(245, 158, 11));
    private static readonly Brush OverdueBrush = Freeze(Color.FromRgb(244, 63, 94));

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
        Brush typeBrush = row.TrackerType switch
        {
            InspectionTrackerType.SAFETY => SafetyBrush,
            InspectionTrackerType.MAINTENANCE => MaintenanceBrush,
            _ => OtherBrush
        };
        WP_INSPDET_TYPE_TEXT.Foreground = typeBrush;
        WP_INSPDET_TYPE_BADGE.BorderBrush = typeBrush;

        WP_INSPDET_DESC_TEXT.Text = row.Description;
        WP_INSPDET_LOCATION_TEXT.Text = row.LocationDisplay;
        WP_INSPDET_LAST_TEXT.Text = row.LastTestDisplay;
        WP_INSPDET_DUE_TEXT.Text = row.DueDisplay;
        WP_INSPDET_DUE_TEXT.Foreground = ResolveDueBrush(row.Urgency);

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
            WP_INSPDET_FLEET_LIST.ItemsSource = row.FleetBreakdown
                .Select(static u => new FleetBreakdownDisplayRow(
                    u.LocationId,
                    u.LastTestDisplay,
                    u.DueDisplay,
                    ResolveDueBrush(u.Urgency),
                    string.IsNullOrWhiteSpace(u.ActiveWorkOrderSummary) ? string.Empty : u.ActiveWorkOrderSummary))
                .ToList();
        }

        if (!row.IsFleetGrouped && !string.IsNullOrWhiteSpace(row.EquipmentDetailTargetId) && _onViewEquipmentRequested is not null)
        {
            WP_INSPDET_EQUIP_BTN.Visibility = Visibility.Visible;
            WP_INSPDET_EQUIP_BTN.Content = row.EquipmentDetailTargetId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
                ? "View Turbine Details..."
                : "BESS & Switchyard...";
        }

        DialogSizeMemory.AttachVariableContentFit(this, WP_INSPDET_SCROLL);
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

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
