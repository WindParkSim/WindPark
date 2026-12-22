using System.Windows;
using System.Windows.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class LinkWorkOrderDialog : Window
{
    private readonly string _currentTicketLabel;
    private readonly IReadOnlyList<TicketLinkCandidateItem> _allCandidates;
    private bool _isParentLink = true;
    private string _filterQuery = string.Empty;

    public LinkWorkOrderDialog(string? currentTicketId, IReadOnlyList<TicketLinkCandidateItem> candidates)
    {
        InitializeComponent();
        DialogSizeMemory.AttachVariableContentFit(this);

        _currentTicketLabel = string.IsNullOrWhiteSpace(currentTicketId) ? "NEW TICKET" : currentTicketId;
        _allCandidates = candidates ?? Array.Empty<TicketLinkCandidateItem>();

        RefreshModeAndList();
    }

    public bool IsParentLink => _isParentLink;
    public string? SelectedWorkOrderId { get; private set; }

    private void ParentModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isParentLink) return;
        _isParentLink = true;
        RefreshModeAndList();
    }

    private void ChildModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isParentLink) return;
        _isParentLink = false;
        RefreshModeAndList();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _filterQuery = WP_LINKWO_FILTER_BOX.Text?.Trim() ?? string.Empty;
        WP_LINKWO_FILTER_PLACEHOLDER.Visibility = string.IsNullOrEmpty(WP_LINKWO_FILTER_BOX.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshModeAndList();
    }

    private void TargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdatePreviewAndProceed();
    }

    private void RefreshModeAndList()
    {
        ScadaControlState.SetVisualState(
            WP_LINKWO_PARENT_BTN,
            _isParentLink ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal);
        ScadaControlState.SetVisualState(
            WP_LINKWO_CHILD_BTN,
            !_isParentLink ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal);

        var eligible = _allCandidates
            .Where(c => _isParentLink ? c.CanBeParent : c.CanBeChild)
            .Where(c => string.IsNullOrWhiteSpace(_filterQuery)
                || c.DisplayLabel.Contains(_filterQuery, StringComparison.OrdinalIgnoreCase))
            .ToList();

        WP_LINKWO_ELIGIBLE_COUNT.Text = $"{eligible.Count} active eligible";
        WP_LINKWO_COMBO.ItemsSource = eligible;
        WP_LINKWO_COMBO.SelectedIndex = eligible.Count > 0 ? 0 : -1;
        WP_LINKWO_COMBO.IsEnabled = eligible.Count > 0;
        WP_LINKWO_EMPTY_NOTE.Visibility = eligible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdatePreviewAndProceed();
    }

    private void UpdatePreviewAndProceed()
    {
        if (WP_LINKWO_COMBO.SelectedItem is TicketLinkCandidateItem item)
        {
            string rel = _isParentLink ? "is child of  ->" : "is parent of  ->";
            string role = _isParentLink ? "PARENT" : "CHILD";
            WP_LINKWO_PREVIEW.Text = $"[{_currentTicketLabel}]  {rel}  [{role}: {item.WorkOrderId}] ({item.TargetEntityId})";
            WP_LINKWO_PROCEED_BTN.IsEnabled = true;
        }
        else
        {
            WP_LINKWO_PREVIEW.Text = "Select an active work order above to preview the parent/child link.";
            WP_LINKWO_PROCEED_BTN.IsEnabled = false;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ProceedButton_Click(object sender, RoutedEventArgs e)
    {
        if (WP_LINKWO_COMBO.SelectedItem is not TicketLinkCandidateItem item)
        {
            return;
        }

        SelectedWorkOrderId = item.WorkOrderId;
        DialogResult = true;
        Close();
    }
}
