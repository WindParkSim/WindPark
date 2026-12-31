using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public sealed record InspectionTrackerDialogResult(
    bool IsDeleted,
    string LocationId,
    bool ApplyToAllTurbines,
    string Description,
    InspectionTrackerType Type,
    int IntervalDays,
    string? LinkedTemplateId,
    string? Notes,
    int? InitialLastCompletedDay);

public partial class InspectionTrackerDialog : Window
{
    private static Brush NominalTextBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush DueSoonBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush OverdueBrush => ScadaThemeManager.CurrentPalette.AccentCrit;

    private sealed record LocationChoice(string LocationId, string DisplayLabel);
    private sealed record TemplateChoice(string? TemplateId, string DisplayLabel, DispatchOrderTemplate? Template);

    private readonly DispatchCatalogPreset _catalog;
    private readonly SiteAccessMode _siteAccessMode;
    private readonly int _currentDay;
    private readonly IReadOnlyList<string> _turbineIds;
    private readonly CustomInspectionTracker? _existing;
    private readonly Action<string>? _onMarkCompletedToday;
    private readonly Action<DispatchPrepopulateRequest>? _onDispatchRequested;

    private InspectionTrackerType _selectedType = InspectionTrackerType.MAINTENANCE;
    private bool _startClockToday = true;
    private bool _descriptionEditedByUser;
    private bool _suppressEvents = true;
    private int? _liveLastCompletedDay;

    public InspectionTrackerDialogResult? Result { get; private set; }

    public InspectionTrackerDialog(
        ScadaSnapshot snapshot,
        string? defaultLocationId = null,
        InspectionTrackerRowData? editRow = null,
        Action<string>? onMarkCompletedToday = null,
        Action<DispatchPrepopulateRequest>? onDispatchRequested = null)
    {
        InitializeComponent();

        _catalog = DispatchCatalog.LoadDefault();
        _siteAccessMode = snapshot.WeatherSite.SiteAccessMode;
        _currentDay = Math.Max(1, snapshot.WeatherSite.DayNumber);
        _turbineIds = snapshot.TurbineFleet.Turbines
            .Select(static t => t.TurbineId)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _existing = editRow?.CustomTracker;
        _onMarkCompletedToday = onMarkCompletedToday;
        _onDispatchRequested = onDispatchRequested;
        _liveLastCompletedDay = _existing?.LastCompletedDay;

        var locations = new List<LocationChoice>
        {
            new("SITE-WIDE", "SITE-WIDE - Entire Plant / Fleet Sweep")
        };

        var allSiteLocs = DispatchCatalog.BuildAllLocations(
            snapshot.TurbineFleet.Turbines,
            _catalog,
            _siteAccessMode,
            snapshot.PlantBessGrid.SafeSubstationTelemetry.SafeRacks);

        foreach (var loc in allSiteLocs
            .Where(static l => !string.Equals(l.LocationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static l => l.LocationId, StringComparer.OrdinalIgnoreCase))
        {
            locations.Add(new LocationChoice(loc.LocationId, loc.CodedDisplayName));
        }

        _suppressEvents = true;
        WP_INSPDLG_LOCATION_COMBO.ItemsSource = locations;

        if (_existing is not null)
        {
            Title = $"WindPark SCADA - Edit Inspection Tracker ({_existing.TrackerId})";
            WP_INSPDLG_TITLE.Text = $"EDIT INSPECTION TRACKER // {_existing.TrackerId}";
            WP_INSPDLG_SUBTITLE.Text = "Update schedule details, log completion today, open Dispatch & Ticketing, or delete this tracker.";
            WP_INSPDLG_STATUS_CARD.Visibility = Visibility.Visible;
            WP_INSPDLG_BASELINE_SECTION.Visibility = Visibility.Collapsed;
            WP_INSPDLG_ALL_TURBINES_CHK.Visibility = Visibility.Collapsed;
            WP_INSPDLG_DELETE_BTN.Visibility = Visibility.Visible;

            var matchedLoc = locations.FirstOrDefault(l =>
                string.Equals(l.LocationId, _existing.LocationId, StringComparison.OrdinalIgnoreCase))
                ?? locations[0];
            WP_INSPDLG_LOCATION_COMBO.SelectedItem = matchedLoc;

            PopulateTemplateDropdown(matchedLoc.LocationId, _existing.LinkedTemplateId);
            WP_INSPDLG_DESC_BOX.Text = _existing.Description;
            _descriptionEditedByUser = true;
            _selectedType = _existing.Type;
            WP_INSPDLG_INTERVAL_BOX.Text = _existing.IntervalDays.ToString(CultureInfo.InvariantCulture);
            WP_INSPDLG_NOTES_BOX.Text = _existing.Notes ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(editRow?.ActiveWorkOrderSummary))
            {
                WP_INSPDLG_ACTIVEWO_VAL.Visibility = Visibility.Visible;
                WP_INSPDLG_ACTIVEWO_VAL.Text = $"Active Work Order: {editRow.ActiveWorkOrderSummary}";
            }

            RefreshEditStatusReadout();
        }
        else
        {
            Title = "WindPark SCADA - New Inspection & Test Tracker";
            WP_INSPDLG_TITLE.Text = "NEW INSPECTION / TEST TRACKER";
            WP_INSPDLG_SUBTITLE.Text = "Create an operator tracking reminder for any plant location or recurring inspection (no alerts generated).";

            if (_turbineIds.Count > 1)
            {
                WP_INSPDLG_ALL_TURBINES_CHK.Content = $"Add one individual tracker per commissioned turbine ({_turbineIds.Count} units)";
                WP_INSPDLG_ALL_TURBINES_CHK.Visibility = Visibility.Visible;
            }
            else
            {
                WP_INSPDLG_ALL_TURBINES_CHK.Visibility = Visibility.Collapsed;
            }

            var defaultLoc = !string.IsNullOrWhiteSpace(defaultLocationId)
                ? locations.FirstOrDefault(l => string.Equals(l.LocationId, defaultLocationId, StringComparison.OrdinalIgnoreCase))
                : null;
            var initialLoc = defaultLoc ?? locations.FirstOrDefault(static l => l.LocationId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)) ?? locations[0];
            WP_INSPDLG_LOCATION_COMBO.SelectedItem = initialLoc;

            PopulateTemplateDropdown(initialLoc.LocationId, null);
            _selectedType = InspectionTrackerType.MAINTENANCE;
            _startClockToday = true;
            WP_INSPDLG_INTERVAL_BOX.Text = "30";
        }

        UpdateTypeVisualStates();
        UpdateBaselineVisualStates();
        _suppressEvents = false;

        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        DialogSizeMemory.AttachVariableContentFit(this, WP_INSPDLG_SCROLL);
        Loaded += (_, _) => WP_INSPDLG_DESC_BOX.Focus();
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        void RefreshTheme()
        {
            RefreshEditStatusReadout();
            UpdateTypeVisualStates();
            UpdateBaselineVisualStates();
        }

        if (Dispatcher.CheckAccess()) RefreshTheme();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(RefreshTheme);
    }

    private string CurrentEffectiveLocationId =>
        WP_INSPDLG_ALL_TURBINES_CHK.IsChecked == true && _turbineIds.Count > 0
            ? _turbineIds[0]
            : ((WP_INSPDLG_LOCATION_COMBO.SelectedItem as LocationChoice)?.LocationId ?? "SITE-WIDE");

    private void PopulateTemplateDropdown(string locationId, string? selectedTemplateId)
    {
        var eligible = InspectionTrackerCatalog.GetEligibleTemplatesForLocation(locationId, _siteAccessMode, _catalog);
        var choices = new List<TemplateChoice>
        {
            new(null, "(None - Manual Reminder Only)", null)
        };

        foreach (var tpl in eligible)
        {
            choices.Add(new TemplateChoice(tpl.TemplateId, tpl.DisplayName, tpl));
        }

        WP_INSPDLG_TEMPLATE_COMBO.ItemsSource = choices;
        var matched = !string.IsNullOrWhiteSpace(selectedTemplateId)
            ? choices.FirstOrDefault(c => string.Equals(c.TemplateId, selectedTemplateId, StringComparison.OrdinalIgnoreCase))
            : null;
        WP_INSPDLG_TEMPLATE_COMBO.SelectedItem = matched ?? choices[0];
    }

    private void RefreshEditStatusReadout()
    {
        if (_existing is null) return;
        int interval = int.TryParse(WP_INSPDLG_INTERVAL_BOX.Text.Trim(), out int parsed)
            ? CustomInspectionTracker.ClampIntervalDays(parsed)
            : _existing.IntervalDays;

        if (!_liveLastCompletedDay.HasValue || _liveLastCompletedDay.Value <= 0)
        {
            WP_INSPDLG_LAST_VAL.Text = "Never";
            WP_INSPDLG_DUE_VAL.Text = "Due Today";
            WP_INSPDLG_DUE_VAL.Foreground = DueSoonBrush;
            return;
        }

        int elapsed = Math.Max(0, _currentDay - _liveLastCompletedDay.Value);
        int remaining = interval - elapsed;
        WP_INSPDLG_LAST_VAL.Text = elapsed == 0 ? "Today" : $"{elapsed}d ago";
        if (remaining < 0)
        {
            WP_INSPDLG_DUE_VAL.Text = $"Overdue {-remaining}d";
            WP_INSPDLG_DUE_VAL.Foreground = OverdueBrush;
        }
        else if (remaining == 0)
        {
            WP_INSPDLG_DUE_VAL.Text = "Due Today";
            WP_INSPDLG_DUE_VAL.Foreground = DueSoonBrush;
        }
        else
        {
            WP_INSPDLG_DUE_VAL.Text = $"{remaining}d";
            WP_INSPDLG_DUE_VAL.Foreground = remaining <= InspectionTrackerCatalog.DueSoonThresholdDays
                ? DueSoonBrush
                : NominalTextBrush;
        }
    }

    private void LocationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        var prevTpl = (WP_INSPDLG_TEMPLATE_COMBO.SelectedItem as TemplateChoice)?.TemplateId;
        _suppressEvents = true;
        PopulateTemplateDropdown(CurrentEffectiveLocationId, prevTpl);
        _suppressEvents = false;
    }

    private void AllTurbinesCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool bulk = WP_INSPDLG_ALL_TURBINES_CHK.IsChecked == true;
        WP_INSPDLG_LOCATION_COMBO.IsEnabled = !bulk;
        var prevTpl = (WP_INSPDLG_TEMPLATE_COMBO.SelectedItem as TemplateChoice)?.TemplateId;
        _suppressEvents = true;
        PopulateTemplateDropdown(CurrentEffectiveLocationId, prevTpl);
        _suppressEvents = false;
    }

    private void TemplateCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (WP_INSPDLG_TEMPLATE_COMBO.SelectedItem is TemplateChoice { Template: { } tpl })
        {
            if (!_descriptionEditedByUser || string.IsNullOrWhiteSpace(WP_INSPDLG_DESC_BOX.Text))
            {
                _suppressEvents = true;
                WP_INSPDLG_DESC_BOX.Text = CustomInspectionTracker.SanitizeDescription(tpl.DisplayName);
                _suppressEvents = false;
            }

            if (_existing is null)
            {
                var (suggestedType, suggestedDays) = InspectionTrackerCatalog.SuggestDefaultsForTemplate(tpl);
                _selectedType = suggestedType;
                UpdateTypeVisualStates();
                _suppressEvents = true;
                WP_INSPDLG_INTERVAL_BOX.Text = suggestedDays.ToString(CultureInfo.InvariantCulture);
                _suppressEvents = false;
            }
        }
    }

    private void DescriptionBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        _descriptionEditedByUser = !string.IsNullOrWhiteSpace(WP_INSPDLG_DESC_BOX?.Text);
        ClearError();
    }

    private void IntervalBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        ClearError();
        if (_existing is not null)
        {
            RefreshEditStatusReadout();
        }
    }

    private void IntervalPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string daysStr)
        {
            WP_INSPDLG_INTERVAL_BOX.Text = daysStr;
        }
    }

    private void TypeSafetyButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedType = InspectionTrackerType.SAFETY;
        UpdateTypeVisualStates();
    }

    private void TypeMaintenanceButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedType = InspectionTrackerType.MAINTENANCE;
        UpdateTypeVisualStates();
    }

    private void TypeOtherButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedType = InspectionTrackerType.OTHER;
        UpdateTypeVisualStates();
    }

    private void BaselineTodayButton_Click(object sender, RoutedEventArgs e)
    {
        _startClockToday = true;
        UpdateBaselineVisualStates();
    }

    private void BaselineNeverButton_Click(object sender, RoutedEventArgs e)
    {
        _startClockToday = false;
        UpdateBaselineVisualStates();
    }

    private void UpdateTypeVisualStates()
    {
        ActionButton.SetState(
            WP_INSPDLG_TYPE_SAFETY,
            ActionButtonDispatch.ResolveInstantToggle(_selectedType == InspectionTrackerType.SAFETY));
        ActionButton.SetState(
            WP_INSPDLG_TYPE_MAINT,
            ActionButtonDispatch.ResolveInstantToggle(_selectedType == InspectionTrackerType.MAINTENANCE));
        ActionButton.SetState(
            WP_INSPDLG_TYPE_OTHER,
            ActionButtonDispatch.ResolveInstantToggle(_selectedType == InspectionTrackerType.OTHER));
    }

    private void UpdateBaselineVisualStates()
    {
        ActionButton.SetState(
            WP_INSPDLG_BASE_TODAY,
            ActionButtonDispatch.ResolveInstantToggle(_startClockToday));
        ActionButton.SetState(
            WP_INSPDLG_BASE_NEVER,
            ActionButtonDispatch.ResolveInstantToggle(!_startClockToday));
    }

    private void LogCompletedTodayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_existing is null) return;
        _liveLastCompletedDay = _currentDay;
        _onMarkCompletedToday?.Invoke(_existing.TrackerId);
        RefreshEditStatusReadout();
    }

    private void DispatchButton_Click(object sender, RoutedEventArgs e)
    {
        string locationId = (WP_INSPDLG_LOCATION_COMBO.SelectedItem as LocationChoice)?.LocationId
            ?? _existing?.LocationId
            ?? "SITE-WIDE";
        var tplChoice = WP_INSPDLG_TEMPLATE_COMBO.SelectedItem as TemplateChoice;
        var tpl = tplChoice?.Template;
        bool isSiteWide = string.Equals(locationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase);

        string? notes = CustomInspectionTracker.SanitizeNotes(WP_INSPDLG_NOTES_BOX.Text);
        if (string.IsNullOrWhiteSpace(notes))
        {
            string desc = CustomInspectionTracker.SanitizeDescription(WP_INSPDLG_DESC_BOX.Text);
            if (desc.Length > 0)
            {
                notes = $"Inspection tracker: {desc}";
            }
        }

        var request = new DispatchPrepopulateRequest(
            ResourceType: tpl?.ResourceType,
            TemplateId: tpl?.TemplateId,
            LocationId: locationId,
            Priority: DispatchPriority.SCHEDULE,
            ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
            OperatorNotes: notes,
            TargetSensorId: null,
            TargetTier: isSiteWide ? DispatchTargetTier.PLANT_WIDE : DispatchTargetTier.ASSET_LOCATION,
            TargetControllerModuleId: null,
            ResponderGroup: tpl?.EffectiveResponderGroup);

        DialogResult = false;
        Close();
        _onDispatchRequested?.Invoke(request);
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_existing is null) return;

        var confirm = new ConfirmActionDialog(
            title: "DELETE CUSTOM INSPECTION TRACKER",
            targetLine: $"{_existing.LocationId}: {_existing.Description}",
            impactSummary: "This permanently removes the custom inspection tracker from your logbook. Existing or completed work orders are not affected.",
            isHighRisk: true)
        {
            Owner = this
        };

        if (confirm.ShowDialog() == true)
        {
            Result = new InspectionTrackerDialogResult(
                IsDeleted: true,
                LocationId: _existing.LocationId,
                ApplyToAllTurbines: false,
                Description: _existing.Description,
                Type: _existing.Type,
                IntervalDays: _existing.IntervalDays,
                LinkedTemplateId: _existing.LinkedTemplateId,
                Notes: _existing.Notes,
                InitialLastCompletedDay: _liveLastCompletedDay);
            DialogResult = true;
            Close();
        }
    }

    private void ProceedButton_Click(object sender, RoutedEventArgs e)
    {
        string cleanDesc = CustomInspectionTracker.SanitizeDescription(WP_INSPDLG_DESC_BOX.Text);
        if (cleanDesc.Length == 0)
        {
            ShowError("Description is required.");
            WP_INSPDLG_DESC_BOX.Focus();
            return;
        }

        if (!int.TryParse(WP_INSPDLG_INTERVAL_BOX.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int intervalDays)
            || intervalDays < CustomInspectionTracker.MinIntervalDays
            || intervalDays > CustomInspectionTracker.MaxIntervalDays)
        {
            ShowError($"Cycle interval must be a whole number between {CustomInspectionTracker.MinIntervalDays} and {CustomInspectionTracker.MaxIntervalDays} days.");
            WP_INSPDLG_INTERVAL_BOX.Focus();
            return;
        }

        bool applyAllTurbines = _existing is null && WP_INSPDLG_ALL_TURBINES_CHK.IsChecked == true && _turbineIds.Count > 0;
        string locationId = applyAllTurbines
            ? _turbineIds[0]
            : ((WP_INSPDLG_LOCATION_COMBO.SelectedItem as LocationChoice)?.LocationId ?? "SITE-WIDE");

        string? linkedTemplateId = (WP_INSPDLG_TEMPLATE_COMBO.SelectedItem as TemplateChoice)?.TemplateId;
        string? cleanNotes = CustomInspectionTracker.SanitizeNotes(WP_INSPDLG_NOTES_BOX.Text);
        int? initialLastDay = _existing is not null
            ? _liveLastCompletedDay
            : (_startClockToday ? _currentDay : null);

        Result = new InspectionTrackerDialogResult(
            IsDeleted: false,
            LocationId: locationId,
            ApplyToAllTurbines: applyAllTurbines,
            Description: cleanDesc,
            Type: _selectedType,
            IntervalDays: intervalDays,
            LinkedTemplateId: linkedTemplateId,
            Notes: cleanNotes,
            InitialLastCompletedDay: initialLastDay);

        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ShowError(string message)
    {
        WP_INSPDLG_ERROR_TEXT.Text = message;
        WP_INSPDLG_ERROR_TEXT.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        if (WP_INSPDLG_ERROR_TEXT is not null && WP_INSPDLG_ERROR_TEXT.Visibility == Visibility.Visible)
        {
            WP_INSPDLG_ERROR_TEXT.Visibility = Visibility.Collapsed;
        }
    }
}
