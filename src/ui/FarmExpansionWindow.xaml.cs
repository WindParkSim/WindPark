using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class FarmExpansionWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly FarmExpansionViewModel _vm;

    public FarmExpansionWindow(ISimulationSessionHost session)
    {
        InitializeComponent();
        _session = session;
        _vm = new FarmExpansionViewModel(session);
        DataContext = _vm;

        DialogSizeMemory.Attach(this, "FarmExpansionWindow");
        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) => _session.SnapshotUpdated -= OnSnapshotUpdated;
    }

    private void OnSnapshotUpdated(ScadaSnapshot snap)
    {
        Dispatcher.BeginInvoke(() => _vm.RefreshFromSnapshot(snap));
    }

    private void OpenTurbineUpgradeButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new TurbineUpgradeWindow(_session)
        {
            Owner = this
        };
        dialog.ShowDialog();
        _vm.RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
