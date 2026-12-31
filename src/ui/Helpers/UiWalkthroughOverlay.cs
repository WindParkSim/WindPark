using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using WindPark.Adapters.Session;
using WindPark.UI.Audio;

namespace WindPark.UI.Helpers;

/// <summary>
/// Headless-testable state machine governing one active spotlight UI walkthrough session,
/// including automatic simulation pause on start and exact pause-state restoration on finish/skip (BL-077).
/// </summary>
public sealed class UiWalkthroughSession
{
    private readonly ISimulationSessionHost? _simulationSession;
    private readonly UserSettingsStore? _settingsStore;
    private readonly bool _wasPausedBeforeStart;
    private bool _finished;

    public UiWalkthroughSession(
        UiWalkthroughDefinition definition,
        ISimulationSessionHost? simulationSession = null,
        UserSettingsStore? settingsStore = null)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        if (definition.Steps.Count == 0)
        {
            throw new ArgumentException("Walkthrough must define at least one step.", nameof(definition));
        }

        _simulationSession = simulationSession;
        _settingsStore = settingsStore;
        _wasPausedBeforeStart = simulationSession?.IsPaused ?? true;

        if (_simulationSession is not null && !_simulationSession.IsPaused)
        {
            _simulationSession.SetPaused(true);
        }
    }

    public UiWalkthroughDefinition Definition { get; }
    public int CurrentIndex { get; private set; }
    public int TotalSteps => Definition.Steps.Count;
    public UiWalkthroughStep CurrentStep => Definition.Steps[CurrentIndex];
    public bool IsLastStep => CurrentIndex >= TotalSteps - 1;
    public bool IsActive => !_finished;
    public bool WasPausedBeforeStart => _wasPausedBeforeStart;

    public event Action? StepChanged;
    public event Action<bool>? Completed; // true = finished all steps, false = skipped/closed early

    public bool Next()
    {
        if (_finished) return false;
        if (CurrentIndex < TotalSteps - 1)
        {
            CurrentIndex++;
            StepChanged?.Invoke();
            return true;
        }

        Finish(completedAllSteps: true);
        return false;
    }

    public void Skip()
    {
        if (_finished) return;
        Finish(completedAllSteps: false);
    }

    /// <summary>
    /// Invokes <paramref name="confirmCallback"/> and, when confirmed, disables automatic
    /// first-time UI walkthroughs across all screens in user settings, ends the active tour,
    /// and restores the simulation's prior pause state (BL-082).
    /// Returns false without mutating settings or closing the tour when cancelled.
    /// </summary>
    public bool TryDisableAllTours(Func<bool> confirmCallback)
    {
        ArgumentNullException.ThrowIfNull(confirmCallback);
        if (_finished) return false;
        if (!confirmCallback()) return false;

        Finish(completedAllSteps: false, disableAllTours: true);
        return true;
    }

    private void Finish(bool completedAllSteps, bool disableAllTours = false)
    {
        if (_finished) return;
        _finished = true;

        if (_settingsStore is not null)
        {
            var doc = _settingsStore.Load();
            if (disableAllTours)
            {
                doc.Walkthrough.Enabled = false;
            }
            doc.Walkthrough.MarkCompleted(Definition.SurfaceId);
            _settingsStore.Save(doc);
        }

        if (_simulationSession is not null && !_simulationSession.IsStandbyMode)
        {
            _simulationSession.SetPaused(_wasPausedBeforeStart);
        }

        Completed?.Invoke(completedAllSteps);
    }
}

/// <summary>
/// Central coordinator for launching first-time interactive spotlight walkthroughs
/// across MainWindow and operational sub-panels while suppressing them in automated CLI modes (BL-077).
/// </summary>
public static class UiWalkthroughCoordinator
{
    public const string DisableAllToursTitle = "DISABLE ALL UI WALKTHROUGHS";
    public const string DisableAllToursTarget = "AUTOMATIC UI WALKTHROUGHS  ->  OFF FOR ALL SCREENS";
    public const string DisableAllToursImpactSummary =
        "Turn off automatic first-time UI walkthrough tours across the main console and all operational sub-panels. " +
        "You can re-enable or replay walkthroughs at any time via MENU -> Settings -> Plant & Career -> UI Walkthroughs (or click Reset Walkthroughs).";

    /// <summary>
    /// Set to true by App.xaml.cs during --demo-mode, --capture-screenshots, or --stress-test
    /// so automated runs never open interactive walkthrough overlays.
    /// </summary>
    public static bool IsSuppressed { get; set; }

    public static bool ShouldStart(string surfaceId, UserSettingsStore? settingsStore)
    {
        if (IsSuppressed || settingsStore is null)
        {
            return false;
        }

        if (UiWalkthroughCatalog.FindBySurfaceId(surfaceId) is null)
        {
            return false;
        }

        var doc = settingsStore.Load();
        return doc.Walkthrough.Enabled && !doc.Walkthrough.IsCompleted(surfaceId);
    }

    /// <summary>
    /// Returns true only when starting a fresh career at Tick 0 on first start or --clean-start / --start-clean
    /// with interactive walkthroughs enabled, so the simulation advances 1 real tick before injecting SCADA-100
    /// and launching the walkthrough (BL-113).
    /// </summary>
    public static bool ShouldRunFirstStartWarmUpTick(
        bool isFreshCareer,
        long currentTick,
        bool shouldEmitWelcomeAlarm,
        bool walkthroughsEnabled)
    {
        return !IsSuppressed
            && isFreshCareer
            && currentTick == 0
            && shouldEmitWelcomeAlarm
            && walkthroughsEnabled;
    }

    /// <summary>
    /// Attaches a one-shot ContentRendered hook so a newly opened operational window
    /// launches its first-time walkthrough once layout and visual trees are ready.
    /// </summary>
    public static void AttachOnFirstOpen(
        Window window,
        string surfaceId,
        ISimulationSessionHost? session,
        UserSettingsStore? settingsStore,
        Action<UiWalkthroughStep>? onBeforeStepDisplay = null)
    {
        if (IsSuppressed || settingsStore is null) return;

        void OnRendered(object? sender, EventArgs args)
        {
            window.ContentRendered -= OnRendered;
            TryStart(window, surfaceId, session, settingsStore, onBeforeStepDisplay);
        }

        window.ContentRendered += OnRendered;
    }

    public static bool TryStart(
        Window window,
        string surfaceId,
        ISimulationSessionHost? session,
        UserSettingsStore? settingsStore,
        Action<UiWalkthroughStep>? onBeforeStepDisplay = null)
    {
        if (!ShouldStart(surfaceId, settingsStore))
        {
            return false;
        }

        var def = UiWalkthroughCatalog.FindBySurfaceId(surfaceId);
        if (def is null) return false;
        return StartImmediate(window, def, session, settingsStore, onBeforeStepDisplay);
    }

    public static bool StartImmediate(
        Window window,
        UiWalkthroughDefinition def,
        ISimulationSessionHost? session,
        UserSettingsStore? settingsStore = null,
        Action<UiWalkthroughStep>? onBeforeStepDisplay = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (window.Content is not UIElement rootElement) return false;

        var layer = AdornerLayer.GetAdornerLayer(rootElement);
        if (layer is null) return false;

        // Avoid stacking duplicate walkthrough adorners on the same window.
        var existing = layer.GetAdorners(rootElement);
        if (existing is not null && existing.OfType<UiWalkthroughAdorner>().Any())
        {
            return false;
        }

        var wtSession = new UiWalkthroughSession(def, session, settingsStore);
        var adorner = new UiWalkthroughAdorner(window, rootElement, wtSession, onBeforeStepDisplay);
        layer.Add(adorner);
        adorner.RefreshCurrentStep(runStepAction: true);

        void Cleanup(bool _)
        {
            wtSession.Completed -= Cleanup;
            window.SizeChanged -= OnWindowSizeChanged;
            window.Closed -= OnWindowClosed;
            window.PreviewKeyDown -= OnWindowPreviewKeyDown;
            adorner.Detach();
            layer.Remove(adorner);
        }

        void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => adorner.RefreshCurrentStep(runStepAction: false);
        void OnWindowClosed(object? sender, EventArgs e) => wtSession.Skip();
        void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!wtSession.IsActive) return;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                wtSession.Skip();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                wtSession.Next();
            }
        }

        wtSession.Completed += Cleanup;
        window.SizeChanged += OnWindowSizeChanged;
        window.Closed += OnWindowClosed;
        window.PreviewKeyDown += OnWindowPreviewKeyDown;
        return true;
    }
}

/// <summary>
/// Pure layout math governing responsive callout card sizing and non-overlapping viewport placement
/// across window resolutions and DPI scales (headless-testable).
/// </summary>
public static class UiWalkthroughLayoutCalculator
{
    public const double ViewportMargin = 14.0;
    public const double CardGap = 14.0;

    public static double ComputeCardWidth(double viewportWidth, int bodyLength, bool hasMultipleParagraphs)
    {
        double safeMax = Math.Max(280.0, viewportWidth - (ViewportMargin * 2.0));
        bool useWideCard = hasMultipleParagraphs || bodyLength >= 240;
        double target = useWideCard
            ? Math.Clamp(viewportWidth * 0.34, 410.0, 500.0)
            : Math.Clamp(viewportWidth * 0.29, 360.0, 440.0);
        return Math.Round(Math.Min(target, safeMax));
    }

    public static double ComputeMaxBodyHeight(double viewportHeight)
    {
        return Math.Round(Math.Max(140.0, viewportHeight - 190.0));
    }

    public static Point ComputeCalloutPosition(
        double viewportWidth,
        double viewportHeight,
        Rect spotlightRect,
        double cardWidth,
        double cardHeight)
    {
        double viewW = Math.Max(400.0, viewportWidth);
        double viewH = Math.Max(300.0, viewportHeight);

        double left;
        double top;

        if (spotlightRect.IsEmpty)
        {
            left = (viewW - cardWidth) * 0.5;
            top = (viewH - cardHeight) * 0.5;
        }
        else
        {
            double spaceRight = viewW - spotlightRect.Right - ViewportMargin;
            double spaceLeft = spotlightRect.Left - ViewportMargin;
            double spaceBelow = viewH - spotlightRect.Bottom - ViewportMargin;
            double spaceAbove = spotlightRect.Top - ViewportMargin;

            double alignedSideTop = spotlightRect.Height > cardHeight * 1.35
                ? spotlightRect.Top + ((spotlightRect.Height - cardHeight) * 0.30)
                : spotlightRect.Top;

            double centeredHorizontalLeft = spotlightRect.Left + ((spotlightRect.Width - cardWidth) * 0.5);

            if (spaceRight >= cardWidth + CardGap)
            {
                left = spotlightRect.Right + CardGap;
                top = alignedSideTop;
            }
            else if (spaceLeft >= cardWidth + CardGap)
            {
                left = spotlightRect.Left - CardGap - cardWidth;
                top = alignedSideTop;
            }
            else if (spaceBelow >= cardHeight + CardGap)
            {
                left = centeredHorizontalLeft;
                top = spotlightRect.Bottom + CardGap;
            }
            else if (spaceAbove >= cardHeight + CardGap)
            {
                left = centeredHorizontalLeft;
                top = spotlightRect.Top - CardGap - cardHeight;
            }
            else
            {
                // Target spans most of the viewport: dock cleanly to bottom-right inside safe margin.
                left = viewW - cardWidth - ViewportMargin;
                top = viewH - cardHeight - ViewportMargin;
            }
        }

        left = Math.Round(Math.Clamp(left, ViewportMargin, Math.Max(ViewportMargin, viewW - cardWidth - ViewportMargin)));
        top = Math.Round(Math.Clamp(top, ViewportMargin, Math.Max(ViewportMargin, viewH - cardHeight - ViewportMargin)));
        return new Point(left, top);
    }
}

/// <summary>
/// WPF Adorner rendering a dimmed spotlight veil with a crisp cutout, thick ISA-101 steel accent (#58A4D6) outline
/// around the target UI element (plus optional Sky Blue nested accent around a secondary control,
/// auto-scrolling any ancestor ScrollViewer first), and an adjacent responsive framed callout card
/// with NEXT / SKIP / Disable All Tours controls (BL-077 / BL-082).
/// </summary>
internal sealed class UiWalkthroughAdorner : Adorner
{
    private const double DefaultCardWidth = 420.0;
    private const double SpotlightPadding = 4.0;
    private const double SecondarySpotlightPadding = 3.0;

    private static readonly Brush VeilBrush = Freeze(Color.FromArgb(148, 8, 12, 18));
    private static readonly Brush OutlineBrush = Freeze(Color.FromRgb(0x58, 0xA4, 0xD6));
    private static readonly Brush OuterHaloBrush = Freeze(Color.FromArgb(95, 0x58, 0xA4, 0xD6));
    private static readonly Brush SecondaryFillBrush = Freeze(Color.FromArgb(24, 56, 189, 248));
    private static readonly Brush SecondaryOutlineBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush SecondaryHaloBrush = Freeze(Color.FromArgb(110, 56, 189, 248));
    private static readonly Pen OuterHaloPen = Theme.ScadaThemePalette.FreezePen(OuterHaloBrush, 4.0);
    private static readonly Pen OutlinePen = Theme.ScadaThemePalette.FreezePen(OutlineBrush, 3.0);
    private static readonly Pen SecondaryHaloPen = Theme.ScadaThemePalette.FreezePen(SecondaryHaloBrush, 4.0);
    private static readonly Pen SecondaryOutlinePen = Theme.ScadaThemePalette.FreezePen(SecondaryOutlineBrush, 2.5);
    private static readonly Brush CardBgBrush = Freeze(Color.FromRgb(19, 27, 36));
    private static readonly Brush CardBorderBrush = Freeze(Color.FromRgb(0x58, 0xA4, 0xD6));
    private static readonly Brush DividerBrush = Freeze(Color.FromRgb(36, 52, 71));
    private static readonly Brush TextBrush = Freeze(Color.FromRgb(230, 237, 243));
    private static readonly Brush MutedBrush = Freeze(Color.FromRgb(139, 158, 176));
    private static readonly Brush NextButtonBgBrush = Freeze(Color.FromRgb(0x1B, 0x35, 0x4B));

    private readonly Window _window;
    private readonly UIElement _rootElement;
    private readonly UiWalkthroughSession _session;
    private readonly Action<UiWalkthroughStep>? _onBeforeStepDisplay;
    private readonly VisualCollection _visuals;
    private readonly Canvas _overlayCanvas;
    private readonly Grid _calloutHost;
    private readonly TextBlock _eyebrowText;
    private readonly TextBlock _titleText;
    private readonly ScrollViewer _bodyScrollViewer;
    private readonly StackPanel _bodyParagraphStack;
    private readonly Button _disableAllButton;
    private readonly Button _skipButton;
    private readonly Button _nextButton;

    private Rect _spotlightRect = Rect.Empty;
    private Rect _secondarySpotlightRect = Rect.Empty;
    private int _currentBodyLength;
    private bool _currentBodyHasMultipleParagraphs;

    public UiWalkthroughAdorner(
        Window window,
        UIElement rootElement,
        UiWalkthroughSession session,
        Action<UiWalkthroughStep>? onBeforeStepDisplay = null)
        : base(rootElement)
    {
        _window = window;
        _rootElement = rootElement;
        _session = session;
        _onBeforeStepDisplay = onBeforeStepDisplay;
        _visuals = new VisualCollection(this);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

        _overlayCanvas = new Canvas
        {
            Background = Brushes.Transparent,
            IsHitTestVisible = true,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        _eyebrowText = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = OutlineBrush
        };

        _titleText = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = TextBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var divider = new Border
        {
            Height = 1,
            Background = DividerBrush,
            Margin = new Thickness(0, 10, 0, 10)
        };

        _bodyParagraphStack = new StackPanel();
        _bodyScrollViewer = new ScrollViewer
        {
            Content = _bodyParagraphStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false,
            Padding = new Thickness(0, 0, 4, 0)
        };

        var scadaBtnStyle = _window.TryFindResource("ScadaButtonStyle") as Style;

        _disableAllButton = BuildActionButton("Disable All Tours", scadaBtnStyle, bg: null, border: null, fg: MutedBrush, minWidth: 0, horizontalPadding: 10);
        _disableAllButton.FontSize = 11;
        _disableAllButton.ToolTip = "Disable automatic first-time walkthroughs across all screens (can be re-enabled in Settings).";
        _disableAllButton.Click += (_, _) => _session.TryDisableAllTours(ConfirmDisableAllTours);

        _skipButton = BuildActionButton("SKIP", scadaBtnStyle, bg: null, border: null, fg: MutedBrush, minWidth: 74, horizontalPadding: 12);
        _skipButton.Margin = new Thickness(0, 0, 8, 0);
        _skipButton.ToolTip = "Skip this screen's walkthrough (Esc)";
        _skipButton.Click += (_, _) => _session.Skip();

        _nextButton = BuildActionButton("NEXT", scadaBtnStyle, bg: NextButtonBgBrush, border: OutlineBrush, fg: Brushes.White, minWidth: 86, horizontalPadding: 14);
        _nextButton.FontWeight = FontWeights.Bold;
        _nextButton.Click += (_, _) => _session.Next();

        var rightActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        rightActions.Children.Add(_skipButton);
        rightActions.Children.Add(_nextButton);

        var footerGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_disableAllButton, 0);
        Grid.SetColumn(rightActions, 2);
        footerGrid.Children.Add(_disableAllButton);
        footerGrid.Children.Add(rightActions);

        var contentGrid = new Grid();
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_eyebrowText, 0);
        Grid.SetRow(_titleText, 1);
        Grid.SetRow(divider, 2);
        Grid.SetRow(_bodyScrollViewer, 3);
        Grid.SetRow(footerGrid, 4);
        contentGrid.Children.Add(_eyebrowText);
        contentGrid.Children.Add(_titleText);
        contentGrid.Children.Add(divider);
        contentGrid.Children.Add(_bodyScrollViewer);
        contentGrid.Children.Add(footerGrid);

        // Keep DropShadowEffect on a dedicated sibling border behind the card so WPF never
        // rasterizes the foreground text into an off-screen bitmap (preserves crisp ClearType).
        var shadowBackdrop = new Border
        {
            Background = CardBgBrush,
            CornerRadius = new CornerRadius(6),
            IsHitTestVisible = false,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 20,
                ShadowDepth = 4,
                Opacity = 0.72
            }
        };

        var foregroundCard = new Border
        {
            Background = CardBgBrush,
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(18, 15, 18, 15),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            Child = contentGrid
        };
        TextOptions.SetTextFormattingMode(foregroundCard, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(foregroundCard, TextRenderingMode.ClearType);

        _calloutHost = new Grid
        {
            Width = DefaultCardWidth,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        _calloutHost.Children.Add(shadowBackdrop);
        _calloutHost.Children.Add(foregroundCard);

        _overlayCanvas.Children.Add(_calloutHost);
        _visuals.Add(_overlayCanvas);

        _session.StepChanged += OnSessionStepChanged;
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    public void Detach() => _session.StepChanged -= OnSessionStepChanged;

    private void OnSessionStepChanged() => RefreshCurrentStep(runStepAction: true);

    public void RefreshCurrentStep(bool runStepAction = true)
    {
        if (!_session.IsActive) return;

        var step = _session.CurrentStep;
        if (runStepAction)
        {
            _onBeforeStepDisplay?.Invoke(step);
        }

        _eyebrowText.Text = $"{_session.Definition.DisplayName.ToUpperInvariant()}  •  STEP {_session.CurrentIndex + 1} OF {_session.TotalSteps}";
        _titleText.Text = step.Title;
        PopulateBodyParagraphs(step.Body);
        _nextButton.Content = _session.IsLastStep ? "FINISH" : "NEXT";

        var target = FindTargetElement(step.TargetElementName);
        var secondaryTarget = !string.IsNullOrWhiteSpace(step.SecondaryTargetElementName)
            ? FindTargetElement(step.SecondaryTargetElementName)
            : null;

        if (secondaryTarget is not null)
        {
            EnsureScrolledIntoView(secondaryTarget);
        }
        else if (target is not null)
        {
            EnsureScrolledIntoView(target);
        }

        if (target is not null || secondaryTarget is not null)
        {
            _window.UpdateLayout();
        }

        _spotlightRect = target is not null ? ComputeTargetRect(target, SpotlightPadding) : Rect.Empty;
        _secondarySpotlightRect = secondaryTarget is not null ? ComputeTargetRect(secondaryTarget, SecondarySpotlightPadding) : Rect.Empty;
        if (!_spotlightRect.IsEmpty && !_secondarySpotlightRect.IsEmpty)
        {
            var clipped = Rect.Intersect(_spotlightRect, _secondarySpotlightRect);
            _secondarySpotlightRect = clipped.Width >= 8.0 && clipped.Height >= 8.0
                ? new Rect(Math.Round(clipped.X), Math.Round(clipped.Y), Math.Round(clipped.Width), Math.Round(clipped.Height))
                : Rect.Empty;
        }

        PositionCalloutCard();
        InvalidateVisual();
    }

    private void PopulateBodyParagraphs(string body)
    {
        _bodyParagraphStack.Children.Clear();
        string normalized = (body ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] paragraphs = normalized
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (paragraphs.Length == 0)
        {
            paragraphs = [normalized.Trim()];
        }

        _currentBodyLength = normalized.Length;
        _currentBodyHasMultipleParagraphs = paragraphs.Length > 1;

        for (int i = 0; i < paragraphs.Length; i++)
        {
            _bodyParagraphStack.Children.Add(new TextBlock
            {
                Text = paragraphs[i],
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                LineHeight = 20,
                Foreground = TextBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = i < paragraphs.Length - 1 ? new Thickness(0, 0, 0, 10) : new Thickness(0)
            });
        }

        _bodyScrollViewer.ScrollToVerticalOffset(0);
    }

    private FrameworkElement? FindTargetElement(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (_window.FindName(name) is FrameworkElement direct)
        {
            return direct;
        }

        return FindInVisualTree(_rootElement, name);
    }

    private static FrameworkElement? FindInVisualTree(DependencyObject parent, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe && string.Equals(fe.Name, name, StringComparison.Ordinal))
            {
                return fe;
            }
            var found = FindInVisualTree(child, name);
            if (found is not null) return found;
        }
        return null;
    }

    private static void EnsureScrolledIntoView(FrameworkElement target)
    {
        target.BringIntoView();

        DependencyObject? current = VisualTreeHelper.GetParent(target);
        while (current is not null)
        {
            if (current is ScrollViewer sv && sv.ScrollableHeight > 0.5)
            {
                try
                {
                    var relativeTopLeft = target.TransformToAncestor(sv).Transform(new Point(0, 0));
                    double targetTopInContent = sv.VerticalOffset + relativeTopLeft.Y;
                    double targetBottomInContent = targetTopInContent + target.ActualHeight;
                    bool clippedTop = relativeTopLeft.Y < 16.0;
                    bool clippedBottom = (relativeTopLeft.Y + target.ActualHeight) > (sv.ViewportHeight - 16.0);
                    if (clippedTop || clippedBottom)
                    {
                        double centeredOffset = Math.Max(0.0, targetTopInContent - Math.Max(20.0, (sv.ViewportHeight - target.ActualHeight) * 0.35));
                        sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, centeredOffset));
                        sv.UpdateLayout();
                    }
                }
                catch
                {
                    // Fallback to BringIntoView already invoked above.
                }
            }
            current = VisualTreeHelper.GetParent(current);
        }
    }

    private Rect ComputeTargetRect(FrameworkElement target, double padding = SpotlightPadding)
    {
        if (target.ActualWidth < 2 || target.ActualHeight < 2 || !target.IsVisible)
        {
            return Rect.Empty;
        }

        try
        {
            var transform = target.TransformToVisual(_rootElement);
            var topLeft = transform.Transform(new Point(0, 0));
            double x = Math.Round(Math.Max(2.0, topLeft.X - padding));
            double y = Math.Round(Math.Max(2.0, topLeft.Y - padding));
            double w = Math.Round(Math.Min(Math.Max(10.0, _rootElement.RenderSize.Width - 4.0), target.ActualWidth + (padding * 2.0)));
            double h = Math.Round(Math.Min(Math.Max(10.0, _rootElement.RenderSize.Height - 4.0), target.ActualHeight + (padding * 2.0)));
            return new Rect(x, y, w, h);
        }
        catch
        {
            return Rect.Empty;
        }
    }

    private void PositionCalloutCard()
    {
        double viewW = Math.Max(400, _rootElement.RenderSize.Width);
        double viewH = Math.Max(300, _rootElement.RenderSize.Height);

        double effectiveCardWidth = UiWalkthroughLayoutCalculator.ComputeCardWidth(
            viewW,
            _currentBodyLength,
            _currentBodyHasMultipleParagraphs);
        double maxBodyHeight = UiWalkthroughLayoutCalculator.ComputeMaxBodyHeight(viewH);

        _calloutHost.Width = effectiveCardWidth;
        _bodyScrollViewer.MaxHeight = maxBodyHeight;

        double maxCardHeight = Math.Max(200.0, viewH - (UiWalkthroughLayoutCalculator.ViewportMargin * 2.0));
        _calloutHost.Measure(new Size(effectiveCardWidth, maxCardHeight));
        double cardW = Math.Ceiling(_calloutHost.DesiredSize.Width > 10 ? _calloutHost.DesiredSize.Width : effectiveCardWidth);
        double cardH = Math.Ceiling(_calloutHost.DesiredSize.Height > 10 ? Math.Min(maxCardHeight, _calloutHost.DesiredSize.Height) : 210);

        var pos = UiWalkthroughLayoutCalculator.ComputeCalloutPosition(
            viewW,
            viewH,
            _spotlightRect,
            cardW,
            cardH);

        Canvas.SetLeft(_calloutHost, pos.X);
        Canvas.SetTop(_calloutHost, pos.Y);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        PositionCalloutCard();
        _overlayCanvas.Arrange(new Rect(new Point(0, 0), finalSize));
        return finalSize;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var fullRect = new Rect(new Point(0, 0), RenderSize);
        if (_spotlightRect.IsEmpty)
        {
            drawingContext.DrawRectangle(VeilBrush, null, fullRect);
            return;
        }

        var fullGeo = new RectangleGeometry(fullRect);
        var holeGeo = new RectangleGeometry(_spotlightRect, 5, 5);
        var veilWithCutout = new CombinedGeometry(GeometryCombineMode.Exclude, fullGeo, holeGeo);
        drawingContext.DrawGeometry(VeilBrush, null, veilWithCutout);

        // Soft outer halo + crisp pixel-snapped spotlight border around primary highlighted UI element
        var haloRect = new Rect(
            Math.Max(0.0, _spotlightRect.Left - 2.0),
            Math.Max(0.0, _spotlightRect.Top - 2.0),
            _spotlightRect.Width + 4.0,
            _spotlightRect.Height + 4.0);
        drawingContext.DrawRoundedRectangle(null, OuterHaloPen, haloRect, 7, 7);
        drawingContext.DrawRoundedRectangle(null, OutlinePen, _spotlightRect, 5, 5);

        // Optional crisp Sky Blue nested accent highlight around a featured control inside the primary spotlight
        if (!_secondarySpotlightRect.IsEmpty)
        {
            var secHaloRect = new Rect(
                Math.Max(0.0, _secondarySpotlightRect.Left - 1.5),
                Math.Max(0.0, _secondarySpotlightRect.Top - 1.5),
                _secondarySpotlightRect.Width + 3.0,
                _secondarySpotlightRect.Height + 3.0);
            drawingContext.DrawRoundedRectangle(SecondaryFillBrush, null, _secondarySpotlightRect, 4, 4);
            drawingContext.DrawRoundedRectangle(null, SecondaryHaloPen, secHaloRect, 6, 6);
            drawingContext.DrawRoundedRectangle(null, SecondaryOutlinePen, _secondarySpotlightRect, 4, 4);
        }
    }

    private bool ConfirmDisableAllTours()
    {
        var dialog = new ConfirmActionDialog(
            title: UiWalkthroughCoordinator.DisableAllToursTitle,
            targetLine: UiWalkthroughCoordinator.DisableAllToursTarget,
            impactSummary: UiWalkthroughCoordinator.DisableAllToursImpactSummary,
            isHighRisk: true)
        {
            Owner = _window,
            ShowInTaskbar = false
        };

        return dialog.ShowDialog() == true;
    }

    private static Button BuildActionButton(
        string label,
        Style? baseStyle,
        Brush? bg,
        Brush? border,
        Brush fg,
        double minWidth = 88,
        double horizontalPadding = 14)
    {
        var btn = new Button
        {
            Content = label,
            MinWidth = minWidth,
            Padding = new Thickness(horizontalPadding, 6, horizontalPadding, 6),
            Foreground = fg,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand
        };
        if (baseStyle is not null)
        {
            btn.Style = baseStyle;
        }
        if (bg is not null)
        {
            btn.Background = bg;
        }
        if (border is not null)
        {
            btn.BorderBrush = border;
            btn.BorderThickness = new Thickness(1.4);
        }
        return btn;
    }

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
