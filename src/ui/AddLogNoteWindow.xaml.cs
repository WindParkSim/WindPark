using System.Windows;
using WindPark.Contracts.Domains;
using WindPark.UI.Helpers;

namespace WindPark.UI;

public partial class AddLogNoteWindow : Window
{
    public const string PlantWideTargetId = "PLANT-WIDE";

    private readonly IReadOnlyList<SiteLocationDefinition> _locations;

    public AddLogNoteWindow(IReadOnlyList<TurbineUnitState> turbines, string? defaultTargetId = null)
        : this(DispatchCatalog.BuildAllLocations(turbines), defaultTargetId)
    {
    }

    public AddLogNoteWindow(IReadOnlyList<SiteLocationDefinition> locations, string? defaultTargetId = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "AddLogNoteWindow");

        // Keep strictly in sync with WP-DISP-LOCATION-COMBO via DispatchCatalog.BuildAllLocations,
        // while excluding PLANT-WIDE from the location dropdown (handled by WP_LOGNOTE_PLANTWIDE_CHK).
        _locations = locations
            .Where(static l => !string.Equals(l.LocationId, PlantWideTargetId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static l => l.LocationId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        WP_LOGNOTE_TARGET_COMBO.ItemsSource = _locations;

        SiteLocationDefinition? defaultMatch = !string.IsNullOrWhiteSpace(defaultTargetId)
            && !string.Equals(defaultTargetId, PlantWideTargetId, StringComparison.OrdinalIgnoreCase)
                ? _locations.FirstOrDefault(l => string.Equals(l.LocationId, defaultTargetId, StringComparison.OrdinalIgnoreCase))
                : null;

        if (defaultMatch is not null)
        {
            WP_LOGNOTE_TARGET_COMBO.SelectedItem = defaultMatch;
            WP_LOGNOTE_PLANTWIDE_CHK.IsChecked = false;
        }
        else
        {
            WP_LOGNOTE_TARGET_COMBO.SelectedItem = _locations.FirstOrDefault();
            WP_LOGNOTE_PLANTWIDE_CHK.IsChecked = true;
        }

        if (_locations.Count == 0)
        {
            WP_LOGNOTE_PLANTWIDE_CHK.IsChecked = true;
            WP_LOGNOTE_PLANTWIDE_CHK.IsEnabled = false;
        }

        UpdateLocationSelectorState();
        Loaded += (_, _) => WP_LOGNOTE_TEXTBOX.Focus();
    }

    public bool IsPlantWide => WP_LOGNOTE_PLANTWIDE_CHK.IsChecked == true;

    public string SelectedTargetId =>
        IsPlantWide
            ? PlantWideTargetId
            : (WP_LOGNOTE_TARGET_COMBO.SelectedItem as SiteLocationDefinition)?.LocationId ?? PlantWideTargetId;

    public string NoteText => WP_LOGNOTE_TEXTBOX.Text.Trim();

    private void PlantWideCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        UpdateLocationSelectorState();
    }

    private void UpdateLocationSelectorState()
    {
        if (WP_LOGNOTE_TARGET_COMBO is null) return;

        bool plantWide = WP_LOGNOTE_PLANTWIDE_CHK.IsChecked == true;
        WP_LOGNOTE_TARGET_COMBO.IsEnabled = !plantWide && _locations.Count > 0;
        if (!plantWide && WP_LOGNOTE_TARGET_COMBO.SelectedItem is null && _locations.Count > 0)
        {
            WP_LOGNOTE_TARGET_COMBO.SelectedItem = _locations[0];
        }
    }

    private void NoteTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (WP_LOGNOTE_ERROR_TEXT.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(WP_LOGNOTE_TEXTBOX.Text))
        {
            WP_LOGNOTE_ERROR_TEXT.Visibility = Visibility.Collapsed;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(WP_LOGNOTE_TEXTBOX.Text))
        {
            WP_LOGNOTE_ERROR_TEXT.Visibility = Visibility.Visible;
            WP_LOGNOTE_TEXTBOX.Focus();
            return;
        }

        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
