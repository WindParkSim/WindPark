using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

/// <summary>
/// Reusable flat clinical Win32 top Menu bar for WindPark sub-windows and dialogs.
/// Inherits directly from <see cref="Menu"/> so visual/logical tree audits recognize it as a standard Menu.
/// Provides File (Close Window), View (live 3-theme Graphite Dark / Warm Soft / WinCC Light RadioDot switcher),
/// optional screen-specific middle menus, and Help (Operator Handbook F1 + Walkthrough replay).
/// </summary>
public sealed class ScadaWindowMenuBar : Menu
{
    public static readonly DependencyProperty ShowHelpMenuProperty = DependencyProperty.Register(
        nameof(ShowHelpMenu),
        typeof(bool),
        typeof(ScadaWindowMenuBar),
        new PropertyMetadata(true, OnConfigChanged));

    public static readonly DependencyProperty WalkthroughSurfaceIdProperty = DependencyProperty.Register(
        nameof(WalkthroughSurfaceId),
        typeof(string),
        typeof(ScadaWindowMenuBar),
        new PropertyMetadata(null, OnConfigChanged));

    public static readonly DependencyProperty CloseLabelProperty = DependencyProperty.Register(
        nameof(CloseLabel),
        typeof(string),
        typeof(ScadaWindowMenuBar),
        new PropertyMetadata("Close Window", OnConfigChanged));

    private readonly MenuItem _fileMenu;
    private readonly MenuItem _viewMenu;
    private readonly MenuItem _themeDarkItem;
    private readonly MenuItem _themeWarmItem;
    private readonly MenuItem _themeLightItem;
    private readonly MenuItem _helpMenu;
    private readonly List<MenuItem> _extraMenus = new();
    private readonly List<Control> _extraFileItems = new();
    private readonly List<Control> _extraViewItems = new();
    private bool _isSubscribed;
    private Window? _hostWindow;
    private bool _built;

    static ScadaWindowMenuBar()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(ScadaWindowMenuBar),
            new FrameworkPropertyMetadata(typeof(Menu)));
    }

    public ScadaWindowMenuBar()
    {
        SetResourceReference(StyleProperty, typeof(Menu));
        Height = 28;
        VerticalAlignment = VerticalAlignment.Stretch;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;

        _fileMenu = new MenuItem { Header = "_File" };
        _viewMenu = new MenuItem { Header = "_View" };
        _helpMenu = new MenuItem { Header = "_Help" };

        _themeDarkItem = new MenuItem
        {
            Header = "Theme: Dark",
            IsCheckable = false
        };
        ScadaMenu.SetIconData(_themeDarkItem, TryFindGeometry("ScadaIconMoon"));
        ScadaMenu.SetSelectionKind(_themeDarkItem, ScadaMenuSelectionKind.RadioDot);
        _themeDarkItem.Click += (_, _) => ApplyTheme(UiThemeMode.GraphiteDark);

        _themeWarmItem = new MenuItem
        {
            Header = "Theme: Warm",
            IsCheckable = false
        };
        ScadaMenu.SetIconData(_themeWarmItem, TryFindGeometry("ScadaIconWarm"));
        ScadaMenu.SetSelectionKind(_themeWarmItem, ScadaMenuSelectionKind.RadioDot);
        _themeWarmItem.Click += (_, _) => ApplyTheme(UiThemeMode.Warm);

        _themeLightItem = new MenuItem
        {
            Header = "Theme: Light",
            IsCheckable = false
        };
        ScadaMenu.SetIconData(_themeLightItem, TryFindGeometry("ScadaIconSun"));
        ScadaMenu.SetSelectionKind(_themeLightItem, ScadaMenuSelectionKind.RadioDot);
        _themeLightItem.Click += (_, _) => ApplyTheme(UiThemeMode.WinCcLight);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        RebuildMenus();
        SyncThemeChecks();
    }

    public bool ShowHelpMenu
    {
        get => (bool)GetValue(ShowHelpMenuProperty);
        set => SetValue(ShowHelpMenuProperty, value);
    }

    public string? WalkthroughSurfaceId
    {
        get => (string?)GetValue(WalkthroughSurfaceIdProperty);
        set => SetValue(WalkthroughSurfaceIdProperty, value);
    }

    public string CloseLabel
    {
        get => (string)GetValue(CloseLabelProperty);
        set => SetValue(CloseLabelProperty, value);
    }

    public Action<string>? HelpSectionRequested { get; set; }

    public Action? ReplayWalkthroughRequested { get; set; }

    public Action? CloseRequested { get; set; }

    public Collection<MenuItem> ExtraMenus { get; } = new();

    public void AddFileItem(Control item)
    {
        _extraFileItems.Add(item);
        RebuildMenus();
    }

    public void AddViewItem(Control item)
    {
        _extraViewItems.Add(item);
        RebuildMenus();
    }

    public void AddMiddleMenu(MenuItem menu)
    {
        _extraMenus.Add(menu);
        RebuildMenus();
    }

    public static MenuItem CreateActionItem(
        string header,
        Action onClick,
        string? iconResourceKey = null,
        string? inputGestureText = null,
        ScadaMenuSelectionKind selectionKind = ScadaMenuSelectionKind.None,
        bool isChecked = false)
    {
        var mi = new MenuItem
        {
            Header = header,
            IsChecked = isChecked
        };
        if (!string.IsNullOrWhiteSpace(inputGestureText))
        {
            mi.InputGestureText = inputGestureText;
        }
        if (!string.IsNullOrWhiteSpace(iconResourceKey))
        {
            ScadaMenu.SetIconData(mi, TryFindGeometry(iconResourceKey));
        }
        if (selectionKind != ScadaMenuSelectionKind.None)
        {
            ScadaMenu.SetSelectionKind(mi, selectionKind);
        }
        mi.Click += (_, _) => onClick();
        return mi;
    }

    public void RebuildMenus()
    {
        _built = true;
        Items.Clear();

        // _File
        _fileMenu.Items.Clear();
        foreach (var extra in _extraFileItems)
        {
            _fileMenu.Items.Add(extra);
        }
        if (_extraFileItems.Count > 0)
        {
            _fileMenu.Items.Add(new Separator());
        }
        var closeItem = new MenuItem
        {
            Header = CloseLabel,
            InputGestureText = "Esc"
        };
        ScadaMenu.SetIconData(closeItem, TryFindGeometry("ScadaIconExit"));
        closeItem.Click += (_, _) =>
        {
            if (CloseRequested is not null)
            {
                CloseRequested();
            }
            else
            {
                Window.GetWindow(this)?.Close();
            }
        };
        _fileMenu.Items.Add(closeItem);
        Items.Add(_fileMenu);

        // _View
        _viewMenu.Items.Clear();
        _viewMenu.Items.Add(_themeDarkItem);
        _viewMenu.Items.Add(_themeWarmItem);
        _viewMenu.Items.Add(_themeLightItem);
        if (_extraViewItems.Count > 0)
        {
            _viewMenu.Items.Add(new Separator());
            foreach (var extra in _extraViewItems)
            {
                _viewMenu.Items.Add(extra);
            }
        }
        Items.Add(_viewMenu);

        // Screen-specific middle menus (both XAML ExtraMenus and code-added _extraMenus)
        foreach (var menu in ExtraMenus)
        {
            if (!Items.Contains(menu))
            {
                Items.Add(menu);
            }
        }
        foreach (var menu in _extraMenus)
        {
            if (!Items.Contains(menu))
            {
                Items.Add(menu);
            }
        }

        // _Help
        if (ShowHelpMenu)
        {
            _helpMenu.Items.Clear();
            var handbookItem = new MenuItem
            {
                Header = "Operator Handbook & Quick Reference",
                InputGestureText = "F1"
            };
            ScadaMenu.SetIconData(handbookItem, TryFindGeometry("ScadaIconBook"));
            handbookItem.Click += (_, _) => OpenHandbook();
            _helpMenu.Items.Add(handbookItem);

            if (!string.IsNullOrWhiteSpace(WalkthroughSurfaceId) || ReplayWalkthroughRequested is not null)
            {
                var replayItem = new MenuItem
                {
                    Header = "Replay Screen Walkthrough"
                };
                ScadaMenu.SetIconData(replayItem, TryFindGeometry("ScadaIconTour"));
                replayItem.Click += (_, _) =>
                {
                    if (ReplayWalkthroughRequested is not null)
                    {
                        ReplayWalkthroughRequested();
                    }
                    else if (!string.IsNullOrWhiteSpace(WalkthroughSurfaceId)
                             && Window.GetWindow(this) is { } host
                             && UiWalkthroughCatalog.FindBySurfaceId(WalkthroughSurfaceId!) is { } def)
                    {
                        UiWalkthroughCoordinator.StartImmediate(host, def, session: null);
                    }
                };
                _helpMenu.Items.Add(replayItem);
            }

            Items.Add(_helpMenu);
        }

        SyncThemeChecks();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_built)
        {
            RebuildMenus();
        }
        else if (ExtraMenus.Count > 0)
        {
            RebuildMenus();
        }

        if (!_isSubscribed)
        {
            ScadaThemeManager.ThemeChanged += OnThemeChanged;
            _isSubscribed = true;
        }
        var win = Window.GetWindow(this);
        if (!ReferenceEquals(_hostWindow, win))
        {
            if (_hostWindow is not null) _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = win;
            if (_hostWindow is not null) _hostWindow.Closed += OnHostWindowClosed;
        }
        SyncThemeChecks();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachSubscriptions();

    private void OnHostWindowClosed(object? sender, EventArgs e) => DetachSubscriptions();

    private void DetachSubscriptions()
    {
        if (_isSubscribed)
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _isSubscribed = false;
        }
        if (_hostWindow is not null)
        {
            _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = null;
        }
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            SyncThemeChecks();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(SyncThemeChecks);
        }
    }

    private void SyncThemeChecks()
    {
        _themeDarkItem.IsChecked = ScadaThemeManager.CurrentMode == UiThemeMode.GraphiteDark;
        _themeWarmItem.IsChecked = ScadaThemeManager.CurrentMode == UiThemeMode.Warm;
        _themeLightItem.IsChecked = ScadaThemeManager.CurrentMode == UiThemeMode.WinCcLight;
    }

    private static void ApplyTheme(UiThemeMode mode)
    {
        ScadaThemeManager.ApplyTheme(mode);
        try
        {
            var store = new UserSettingsStore();
            var settings = store.Load();
            settings.Appearance.Theme = mode;
            store.Save(settings);
        }
        catch
        {
            // Theme applies cleanly in-session even if user settings persistence is unavailable.
        }
    }

    private void OpenHandbook()
    {
        var host = Window.GetWindow(this);
        if (HelpSectionRequested is not null)
        {
            HelpSectionRequested("quick-start");
            return;
        }

        var help = new ControlRoomHelpWindow
        {
            Owner = host
        };
        help.Show();
    }

    private static Geometry? TryFindGeometry(string key) =>
        Application.Current?.TryFindResource(key) as Geometry;

    private static void OnConfigChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaWindowMenuBar bar)
        {
            bar.RebuildMenus();
        }
    }
}
