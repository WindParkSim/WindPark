using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class DispatchOrderWindow : Window
{
    private readonly DispatchOrderViewModel _viewModel;

    public DispatchOrderWindow(ISimulationSessionHost session, DispatchPrepopulateRequest? prepopulate = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "DispatchOrderWindow");
        _viewModel = new DispatchOrderViewModel(session, prepopulate);
        DataContext = _viewModel;
    }

    public CommandEnvelope? BuiltCommand { get; private set; }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void DispatchButton_Click(object sender, RoutedEventArgs e)
    {
        BuiltCommand = _viewModel.BuildDispatchCommand();
        if (BuiltCommand is null) return;
        DialogResult = true;
        Close();
    }
}
