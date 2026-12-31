using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    private ScrollViewer? _mapListScrollViewer;
    private double _targetScrollOffset;
    private double _smoothScrollOffset;
    private bool _smoothScrollActive;
    private DateTime _lastSmoothFrameUtc;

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
            _isClosed = true;
            StopSmoothScroll();
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _viewModel.Dispose();
        };
    }

    private volatile bool _isClosed;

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

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.RefreshTheme();
            RedrawPreview();
        }, () => _isClosed);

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

    private void MapList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var sv = GetMapListScrollViewer();
        if (sv is null || sv.ScrollableHeight <= 0.0) return;

        e.Handled = true;
        if (!_smoothScrollActive)
        {
            _smoothScrollOffset = sv.VerticalOffset;
            _targetScrollOffset = sv.VerticalOffset;
            _lastSmoothFrameUtc = DateTime.UtcNow;
            CompositionTarget.Rendering += OnSmoothScrollFrame;
            _smoothScrollActive = true;
        }

        double deltaPx = (e.Delta / 120.0) * 72.0;
        _targetScrollOffset = Math.Clamp(_targetScrollOffset - deltaPx, 0.0, sv.ScrollableHeight);
    }

    private void OnSmoothScrollFrame(object? sender, EventArgs e)
    {
        if (_isClosed || _mapListScrollViewer is null)
        {
            StopSmoothScroll();
            return;
        }

        var now = DateTime.UtcNow;
        double dt = Math.Clamp((now - _lastSmoothFrameUtc).TotalSeconds, 0.001, 0.05);
        _lastSmoothFrameUtc = now;

        _targetScrollOffset = Math.Clamp(_targetScrollOffset, 0.0, _mapListScrollViewer.ScrollableHeight);
        double diff = _targetScrollOffset - _smoothScrollOffset;
        if (Math.Abs(diff) < 0.35)
        {
            _mapListScrollViewer.ScrollToVerticalOffset(_targetScrollOffset);
            StopSmoothScroll();
            return;
        }

        double alpha = 1.0 - Math.Exp(-14.0 * dt);
        _smoothScrollOffset += diff * alpha;
        _mapListScrollViewer.ScrollToVerticalOffset(_smoothScrollOffset);
    }

    private void StopSmoothScroll()
    {
        if (!_smoothScrollActive) return;
        CompositionTarget.Rendering -= OnSmoothScrollFrame;
        _smoothScrollActive = false;
    }

    private ScrollViewer? GetMapListScrollViewer()
    {
        if (_mapListScrollViewer is not null) return _mapListScrollViewer;
        _mapListScrollViewer = FindDescendant<ScrollViewer>(WP_MAPSEL_LIST);
        return _mapListScrollViewer;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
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
