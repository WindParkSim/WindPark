using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class DebugControlsWindow : Window
{
    private readonly DebugControlsViewModel _debugViewModel;

    public DebugControlsWindow(ISimulationSessionHost session, ScadaMainViewModel mainViewModel)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "DebugControlsWindow");
        _debugViewModel = new DebugControlsViewModel(session, mainViewModel);
        DataContext = _debugViewModel;
        Closed += (_, _) =>
        {
            _debugViewModel.Dispose();
            DataContext = null;
        };
    }

    private void CatalogGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_debugViewModel.TriggerSelectedCatalogItemCommand.CanExecute(null))
        {
            _debugViewModel.TriggerSelectedCatalogItemCommand.Execute(null);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
