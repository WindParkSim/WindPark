using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class NewProjectWalkthroughWindow : Window
{
    public NewProjectWalkthroughViewModel ViewModel { get; }

    public NewProjectWalkthroughWindow(
        ISimulationSessionHost session,
        LoadedMapBundle? bundleOverride = null,
        string? initialUpgradeId = null,
        string? preselectedUnitId = null,
        bool selectAllEligibleForRetrofit = false)
    {
        InitializeComponent();
        ViewModel = new NewProjectWalkthroughViewModel(
            session,
            bundleOverride,
            initialUpgradeId,
            preselectedUnitId,
            selectAllEligibleForRetrofit);
        DataContext = ViewModel;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            DataContext = null;
        };
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => ViewModel.RefreshTheme());
            }
            return;
        }
        ViewModel.RefreshTheme();
    }

    private void Step1Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel.Step == 1 && ViewModel.CanAdvance)
        {
            ViewModel.Step = 2;
        }
    }

    private void ProceedButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.TrySubmitProject())
        {
            DialogResult = true;
            Close();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
