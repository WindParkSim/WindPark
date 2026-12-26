using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using WindPark.Contracts.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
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

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) => RedrawPreview();
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        };
    }

    public string SelectedMapId => _viewModel.SelectedMap?.MapId ?? "texas-high-plains";
    public ulong SelectedWorldSeed { get; private set; }

    internal void SelectMapForCapture(string? mapId)
    {
        string targetId = string.IsNullOrWhiteSpace(mapId) ? "texas-high-plains" : mapId.Trim();
        var match = _viewModel.Maps.FirstOrDefault(m => string.Equals(m.MapId, targetId, StringComparison.OrdinalIgnoreCase))
            ?? _viewModel.Maps.FirstOrDefault(m => string.Equals(m.MapId, "texas-high-plains", StringComparison.OrdinalIgnoreCase))
            ?? _viewModel.Maps.FirstOrDefault();
        if (match is not null)
        {
            _viewModel.SelectedMap = match;
            UpdateLayout();
            RedrawPreview();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapSelectorViewModel.SelectedMap))
        {
            RedrawPreview();
        }
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        void Refresh()
        {
            _viewModel.RefreshTheme();
            RedrawPreview();
        }

        if (Dispatcher.CheckAccess()) Refresh();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(Refresh);
    }

    private void PreviewCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RedrawPreview();
    }

    private void RedrawPreview()
    {
        if (WP_MAPSEL_PREVIEW_CANVAS is null) return;
        MapFieldPreviewRenderer.Render(WP_MAPSEL_PREVIEW_CANVAS, _viewModel.SelectedMap?.Preset);
    }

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
