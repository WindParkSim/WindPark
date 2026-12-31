using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class DispatchOrderWindow : Window
{
    public const double DefaultWidth = 1100.0;
    public const double DefaultHeight = 820.0;
    public const double DefaultMinWidth = 880.0;
    public const double DefaultMinHeight = 580.0;

    private readonly DispatchOrderViewModel _viewModel;

    public DispatchOrderWindow(ISimulationSessionHost session, DispatchPrepopulateRequest? prepopulate = null)
    {
        InitializeComponent();
        if (!DialogSizeMemory.IsSuspended && DialogSizeMemory.TryGetSavedSize("DispatchOrderWindow") is null)
        {
            ApplyWorkAreaInitialSize(SystemParameters.WorkArea);
        }

        DialogSizeMemory.Attach(this, "DispatchOrderWindow");
        SourceInitialized += DispatchOrderWindow_SourceInitialized;
        _viewModel = new DispatchOrderViewModel(session, prepopulate);
        DataContext = _viewModel;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            SourceInitialized -= DispatchOrderWindow_SourceInitialized;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            DataContext = null;
        };
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) _viewModel.RefreshTheme();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(_viewModel.RefreshTheme);
    }

    public CommandEnvelope? BuiltCommand { get; private set; }

    public static Rect ComputeInitialBounds(
        double desiredWidth,
        double desiredHeight,
        double minWidth,
        double minHeight,
        Rect primaryWorkArea,
        Rect? ownerBounds)
    {
        double w = desiredWidth;
        double h = desiredHeight;

        if (primaryWorkArea.Width > 0 && primaryWorkArea.Height > 0)
        {
            double maxW = Math.Max(minWidth, primaryWorkArea.Width - 40.0);
            double maxH = Math.Max(minHeight, primaryWorkArea.Height - 40.0);
            w = Math.Clamp(desiredWidth, minWidth, maxW);
            h = Math.Clamp(desiredHeight, minHeight, maxH);
        }

        if (ownerBounds is { Width: > 0, Height: > 0 } owner)
        {
            double centeredLeft = owner.Left + (owner.Width - w) / 2.0;
            double centeredTop = owner.Top + (owner.Height - h) / 2.0;
            double ownerCenterX = owner.Left + owner.Width / 2.0;
            double ownerCenterY = owner.Top + owner.Height / 2.0;
            bool ownerOnPrimaryMonitor = primaryWorkArea.Width > 0
                && primaryWorkArea.Height > 0
                && primaryWorkArea.Contains(new Point(ownerCenterX, ownerCenterY));

            if (ownerOnPrimaryMonitor)
            {
                double minL = primaryWorkArea.Left + 20.0;
                double maxL = Math.Max(minL, primaryWorkArea.Right - w - 20.0);
                double minT = primaryWorkArea.Top + 20.0;
                double maxT = Math.Max(minT, primaryWorkArea.Bottom - h - 20.0);
                return new Rect(
                    Math.Clamp(centeredLeft, minL, maxL),
                    Math.Clamp(centeredTop, minT, maxT),
                    w,
                    h);
            }

            // Multi-monitor: keep centered on Owner's monitor without pulling back to the primary monitor.
            return new Rect(centeredLeft, Math.Max(owner.Top + 16.0, centeredTop), w, h);
        }

        if (primaryWorkArea.Width > 0 && primaryWorkArea.Height > 0)
        {
            double minL = primaryWorkArea.Left + 20.0;
            double maxL = Math.Max(minL, primaryWorkArea.Right - w - 20.0);
            double minT = primaryWorkArea.Top + 20.0;
            double maxT = Math.Max(minT, primaryWorkArea.Bottom - h - 20.0);
            return new Rect(
                Math.Clamp(primaryWorkArea.Left + (primaryWorkArea.Width - w) / 2.0, minL, maxL),
                Math.Clamp(primaryWorkArea.Top + (primaryWorkArea.Height - h) / 2.0, minT, maxT),
                w,
                h);
        }

        return new Rect(0, 0, w, h);
    }

    public void ApplyWorkAreaInitialSize(Rect workArea)
    {
        var bounds = ComputeInitialBounds(Width, Height, MinWidth, MinHeight, workArea, ownerBounds: null);
        Width = bounds.Width;
        Height = bounds.Height;
    }

    public void ClampInitialPosition(Rect primaryWorkArea)
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        Rect? ownerRect = null;

        if (Owner is { IsLoaded: true } owner)
        {
            double ownerLeft = owner.WindowState == WindowState.Maximized ? primaryWorkArea.Left : owner.Left;
            double ownerTop = owner.WindowState == WindowState.Maximized ? primaryWorkArea.Top : owner.Top;
            double ownerWidth = owner.WindowState == WindowState.Maximized ? primaryWorkArea.Width : owner.ActualWidth;
            double ownerHeight = owner.WindowState == WindowState.Maximized ? primaryWorkArea.Height : owner.ActualHeight;
            if (ownerWidth > 0 && ownerHeight > 0)
            {
                ownerRect = new Rect(ownerLeft, ownerTop, ownerWidth, ownerHeight);
            }
        }

        var bounds = ComputeInitialBounds(w, h, MinWidth, MinHeight, primaryWorkArea, ownerRect);
        Width = bounds.Width;
        Height = bounds.Height;
        Left = bounds.Left;
        Top = bounds.Top;
    }

    private void DispatchOrderWindow_SourceInitialized(object? sender, EventArgs e)
    {
        if (DialogSizeMemory.IsSuspended || WindowState != WindowState.Normal)
        {
            return;
        }

        var workArea = SystemParameters.WorkArea;
        ApplyWorkAreaInitialSize(workArea);
        ClampInitialPosition(workArea);
    }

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
