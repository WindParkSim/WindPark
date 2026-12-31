using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class PlantPoliciesWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly PlantPoliciesViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public PlantPoliciesWindow(ISimulationSessionHost session, int initialTabIndex = 0)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "PlantPoliciesWindow");
        _session = session;
        _viewModel = new PlantPoliciesViewModel(session, initialTabIndex);
        DataContext = _viewModel;

        var tabsMenu = new MenuItem { Header = "_Tabs" };
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Grid & Export", () => SelectTab(0), "ScadaIconSwitchyard", "Ctrl+1"));
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Site & Wildlife", () => SelectTab(1), "ScadaIconWeather", "Ctrl+2"));
        WP_PPOL_MENUBAR.AddMiddleMenu(tabsMenu);
        WP_PPOL_MENUBAR.ReplayWalkthroughRequested = StartWalkthrough;

        PreviewKeyDown += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case System.Windows.Input.Key.D1: SelectTab(0); e.Handled = true; break;
                    case System.Windows.Input.Key.D2: SelectTab(1); e.Handled = true; break;
                }
            }
        };

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.ApplySnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        DataObject.AddPastingHandler(WP_PPOL_POI_CAP_BOX, ManualPoiCapBox_OnPaste);
        DataObject.AddPastingHandler(WP_PPOL_ECON_FLOOR_BOX, EconFloorBox_OnPaste);

        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) =>
        {
            DataObject.RemovePastingHandler(WP_PPOL_POI_CAP_BOX, ManualPoiCapBox_OnPaste);
            DataObject.RemovePastingHandler(WP_PPOL_ECON_FLOOR_BOX, EconFloorBox_OnPaste);
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _viewModel.Cleanup();
            DataContext = null;
        };
    }

    public void SelectTab(int index)
    {
        if (index >= 0 && index < WP_PPOL_TABS.Items.Count)
        {
            WP_PPOL_TABS.SelectedIndex = index;
            UpdateLayout();
        }
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            _viewModel.RefreshTheme();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(_viewModel.RefreshTheme);
        }
    }

    private void StartWalkthrough()
    {
        if (UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.PlantPoliciesSurfaceId) is { } def)
        {
            UiWalkthroughCoordinator.StartImmediate(this, def, _session, onBeforeStepDisplay: ApplyWalkthroughStepAction);
        }
    }

    public void ApplyWalkthroughStepAction(UiWalkthroughStep step)
    {
        switch (step.StepActionId)
        {
            case UiWalkthroughCatalog.ActionShowPlantPoliciesGridTab:
                SelectTab(0);
                break;
            case UiWalkthroughCatalog.ActionShowPlantPoliciesSiteTab:
                SelectTab(1);
                break;
        }
    }

    private void NumericBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            e.Handled = true;
        }
    }

    private void ManualPoiCapBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is TextBox box && !IsValidDecimalEdit(box, e.Text, allowNegative: false))
        {
            e.Handled = true;
        }
    }

    private void EconFloorBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is TextBox box && !IsValidDecimalEdit(box, e.Text, allowNegative: true))
        {
            e.Handled = true;
        }
    }

    private void ManualPoiCapBox_OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox box
            || !e.DataObject.GetDataPresent(DataFormats.UnicodeText)
            || e.DataObject.GetData(DataFormats.UnicodeText) is not string pasted
            || !IsValidDecimalEdit(box, pasted, allowNegative: false))
        {
            e.CancelCommand();
        }
    }

    private void EconFloorBox_OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox box
            || !e.DataObject.GetDataPresent(DataFormats.UnicodeText)
            || e.DataObject.GetData(DataFormats.UnicodeText) is not string pasted
            || !IsValidDecimalEdit(box, pasted, allowNegative: true))
        {
            e.CancelCommand();
        }
    }

    private static bool IsValidDecimalEdit(TextBox box, string incoming, bool allowNegative)
    {
        string current = box.Text ?? string.Empty;
        int start = Math.Clamp(box.SelectionStart, 0, current.Length);
        int length = Math.Clamp(box.SelectionLength, 0, current.Length - start);
        string candidate = string.Concat(current.AsSpan(0, start), incoming, current.AsSpan(start + length));

        if (candidate.Length == 0 || (allowNegative && candidate == "-"))
        {
            return true;
        }

        if (box.MaxLength > 0 && candidate.Length > box.MaxLength)
        {
            return false;
        }

        bool seenDecimal = false;
        for (int i = 0; i < candidate.Length; i++)
        {
            char c = candidate[i];
            if (c == '-')
            {
                if (!allowNegative || i != 0)
                {
                    return false;
                }
            }
            else if (c == '.')
            {
                if (seenDecimal)
                {
                    return false;
                }
                seenDecimal = true;
            }
            else if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
