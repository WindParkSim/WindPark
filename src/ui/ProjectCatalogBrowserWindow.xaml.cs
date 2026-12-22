using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Presets;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class ProjectCatalogBrowserWindow : Window
{
    private readonly NewProjectWalkthroughViewModel _vm;

    public string? RequestedConfigureUpgradeId { get; private set; }

    public ProjectCatalogBrowserWindow(ISimulationSessionHost session, LoadedMapBundle? bundleOverride = null)
    {
        InitializeComponent();
        _vm = new NewProjectWalkthroughViewModel(session, bundleOverride);
        DataContext = _vm;
    }

    private void CatalogGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        TryTriggerConfigure();
    }

    private void ConfigureOrderButton_Click(object sender, RoutedEventArgs e)
    {
        TryTriggerConfigure();
    }

    private void TryTriggerConfigure()
    {
        if (_vm.SelectedRow is { CanOrder: true } row)
        {
            RequestedConfigureUpgradeId = row.Item.Id;
            DialogResult = true;
            Close();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
