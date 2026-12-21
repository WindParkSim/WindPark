using System.Windows;
using System.Windows.Input;
using WindPark.Contracts.Presets;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class MapSelectorDialog : Window
{
    private readonly MapSelectorViewModel _viewModel;

    public MapSelectorDialog(IEnumerable<MapPreset>? maps = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "MapSelectorDialog");

        _viewModel = new MapSelectorViewModel(maps);
        DataContext = _viewModel;
    }

    public string SelectedMapId => _viewModel.SelectedMap?.MapId ?? "texas-high-plains";
    public ulong SelectedWorldSeed { get; private set; }

    private void StartCareerButton_Click(object sender, RoutedEventArgs e)
    {
        ConfirmSelection();
    }

    private void MapList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.CanStartCareer)
        {
            e.Handled = true;
            ConfirmSelection();
        }
    }

    private void ConfirmSelection()
    {
        if (_viewModel.SelectedMap is null) return;
        SelectedWorldSeed = _viewModel.GenerateFreshWorldSeed();
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
