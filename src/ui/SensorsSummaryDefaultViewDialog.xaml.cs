using System.Windows;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;

namespace WindPark.UI;

public partial class SensorsSummaryDefaultViewDialog : Window
{
    public SensorsSummaryDefaultViewPreferences? ResultPreferences { get; private set; }

    public SensorsSummaryDefaultViewDialog(
        SensorsSummaryDefaultViewPreferences current,
        IEnumerable<string> categories,
        IEnumerable<string> locations,
        IEnumerable<string> components,
        IEnumerable<string> alertFilters)
    {
        InitializeComponent();

        var catList = EnsureContains(categories, "All Categories", current.Category);
        var locList = EnsureContains(locations, "All Locations", current.Location);
        var compList = EnsureContains(components, "All Components", current.Component);
        var alertList = EnsureContains(alertFilters, "Alert Filter: Off", current.AlertFilter);

        WP_SDEF_CATEGORY.ItemsSource = catList;
        WP_SDEF_LOCATION.ItemsSource = locList;
        WP_SDEF_COMPONENT.ItemsSource = compList;
        WP_SDEF_ALERT_FILTER.ItemsSource = alertList;

        WP_SDEF_CATEGORY.SelectedItem = string.IsNullOrWhiteSpace(current.Category) ? "All Categories" : current.Category;
        WP_SDEF_LOCATION.SelectedItem = string.IsNullOrWhiteSpace(current.Location) ? "All Locations" : current.Location;
        WP_SDEF_COMPONENT.SelectedItem = string.IsNullOrWhiteSpace(current.Component) ? "All Components" : current.Component;
        WP_SDEF_ALERT_FILTER.SelectedItem = string.IsNullOrWhiteSpace(current.AlertFilter) ? "Alert Filter: Off" : current.AlertFilter;
        WP_SDEF_SEARCH.Text = current.SearchText ?? string.Empty;
        WP_SDEF_ALERTS_ONLY.IsChecked = current.AlertsOnly;
        WP_SDEF_WATCHED_ONLY.IsChecked = current.WatchedOnly;

        DialogSizeMemory.AttachVariableContentFit(this, WP_SDEF_BODY_SCROLL);
    }

    private static List<string> EnsureContains(IEnumerable<string> items, string allLabel, string selected)
    {
        var list = items.Where(static s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!list.Any(s => string.Equals(s, allLabel, StringComparison.OrdinalIgnoreCase)))
        {
            list.Insert(0, allLabel);
        }
        if (!string.IsNullOrWhiteSpace(selected) && !list.Any(s => string.Equals(s, selected, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(selected);
        }
        return list;
    }

    private void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        WP_SDEF_CATEGORY.SelectedItem = "All Categories";
        WP_SDEF_LOCATION.SelectedItem = "All Locations";
        WP_SDEF_COMPONENT.SelectedItem = "All Components";
        WP_SDEF_ALERT_FILTER.SelectedItem = "Alert Filter: Off";
        WP_SDEF_SEARCH.Text = string.Empty;
        WP_SDEF_ALERTS_ONLY.IsChecked = false;
        WP_SDEF_WATCHED_ONLY.IsChecked = false;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var prefs = new SensorsSummaryDefaultViewPreferences
        {
            Category = WP_SDEF_CATEGORY.SelectedItem as string ?? "All Categories",
            Location = WP_SDEF_LOCATION.SelectedItem as string ?? "All Locations",
            Component = WP_SDEF_COMPONENT.SelectedItem as string ?? "All Components",
            AlertFilter = WP_SDEF_ALERT_FILTER.SelectedItem as string ?? "Alert Filter: Off",
            SearchText = WP_SDEF_SEARCH.Text?.Trim() ?? string.Empty,
            AlertsOnly = WP_SDEF_ALERTS_ONLY.IsChecked == true,
            WatchedOnly = WP_SDEF_WATCHED_ONLY.IsChecked == true
        };
        prefs.EnsureDefaults();
        ResultPreferences = prefs;
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
