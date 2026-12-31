using System.Windows;
using WindPark.Adapters.Session;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Helpers;

public enum TurbinePopoutKind
{
    OrthographicMimic,
    SwitchingOneLine,
    PowerCurve
}

/// <summary>
/// Central registry for standalone multi-monitor mimic, one-line, power curve, and 2D site layout pop-out windows.
/// Deduplicates open windows (re-focusing instead of spawning copies) and allows side-by-side turbine comparisons
/// keyed by (kind, turbineId).
/// </summary>
public static class PopoutWindowRegistry
{
    private sealed class TurbinePopoutKeyComparer : IEqualityComparer<(TurbinePopoutKind Kind, string TurbineId)>
    {
        public static readonly TurbinePopoutKeyComparer Instance = new();

        public bool Equals((TurbinePopoutKind Kind, string TurbineId) x, (TurbinePopoutKind Kind, string TurbineId) y)
            => x.Kind == y.Kind && string.Equals(x.TurbineId, y.TurbineId, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((TurbinePopoutKind Kind, string TurbineId) obj)
            => HashCode.Combine(obj.Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.TurbineId));
    }

    private static readonly Dictionary<(TurbinePopoutKind Kind, string TurbineId), TurbineVisualPopoutWindow> TurbinePopouts =
        new(TurbinePopoutKeyComparer.Instance);

    private static SiteMapPopoutWindow? _siteMapWindow;
    private static SwitchyardOneLinePopoutWindow? _switchyardWindow;
    private static ReportsDetailWindow? _reportsDetailWindow;

    public static event Action? PopoutStateChanged;

    public static bool IsSiteMapPopoutOpen => _siteMapWindow is { IsLoaded: true };
    public static bool IsSwitchyardPopoutOpen => _switchyardWindow is { IsLoaded: true };
    public static bool IsReportsDetailOpen => _reportsDetailWindow is { IsLoaded: true };
    public static int OpenTurbinePopoutCount => TurbinePopouts.Count;

    public static TurbineVisualPopoutWindow OpenOrFocusTurbine(
        ISimulationSessionHost session,
        string turbineId,
        TurbinePopoutKind kind,
        bool showWindow = true)
    {
        var key = (kind, turbineId);
        if (TurbinePopouts.TryGetValue(key, out var existing) && existing.IsLoaded)
        {
            FocusWindow(existing);
            return existing;
        }

        var win = new TurbineVisualPopoutWindow(session, turbineId, kind);
        TurbinePopouts[key] = win;
        win.Closed += (_, _) =>
        {
            if (TurbinePopouts.TryGetValue(key, out var current) && ReferenceEquals(current, win))
            {
                TurbinePopouts.Remove(key);
                PopoutStateChanged?.Invoke();
            }
        };
        if (showWindow)
        {
            win.Show();
        }
        PopoutStateChanged?.Invoke();
        return win;
    }

    public static TurbineVisualPopoutWindow? FindTurbinePopout(string turbineId, TurbinePopoutKind kind)
        => TurbinePopouts.TryGetValue((kind, turbineId), out var win) && win.IsLoaded ? win : null;

    public static SiteMapPopoutWindow OpenOrFocusSiteMap(
        ISimulationSessionHost session,
        Func<string?>? getSelectedTurbineId = null,
        Action<string>? onSelectTurbine = null,
        Action<string>? onOpenTurbineDetail = null,
        bool showWindow = true)
    {
        if (_siteMapWindow is not null && _siteMapWindow.IsLoaded)
        {
            FocusWindow(_siteMapWindow);
            return _siteMapWindow;
        }

        var win = new SiteMapPopoutWindow(session, getSelectedTurbineId, onSelectTurbine, onOpenTurbineDetail);
        _siteMapWindow = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_siteMapWindow, win))
            {
                _siteMapWindow = null;
                PopoutStateChanged?.Invoke();
            }
        };
        if (showWindow)
        {
            win.Show();
        }
        PopoutStateChanged?.Invoke();
        return win;
    }

    public static SwitchyardOneLinePopoutWindow OpenOrFocusSwitchyard(
        ISimulationSessionHost session,
        bool showWindow = true)
    {
        if (_switchyardWindow is not null && _switchyardWindow.IsLoaded)
        {
            FocusWindow(_switchyardWindow);
            return _switchyardWindow;
        }

        var win = new SwitchyardOneLinePopoutWindow(session);
        _switchyardWindow = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_switchyardWindow, win))
            {
                _switchyardWindow = null;
                PopoutStateChanged?.Invoke();
            }
        };
        if (showWindow)
        {
            win.Show();
        }
        PopoutStateChanged?.Invoke();
        return win;
    }

    public static ReportsDetailWindow OpenOrFocusReportsDetail(
        ISimulationSessionHost session,
        int initialTabIndex = 0,
        Action<string>? onOpenTurbine = null,
        Action<string>? onOpenSensor = null,
        Action<string>? onOpenWorkOrder = null,
        Action<DispatchPrepopulateRequest>? onOpenDispatch = null,
        Action? onAddInspection = null,
        Window? owner = null,
        bool showWindow = true)
    {
        if (_reportsDetailWindow is not null && _reportsDetailWindow.IsLoaded)
        {
            _reportsDetailWindow.SelectTab(initialTabIndex);
            FocusWindow(_reportsDetailWindow);
            return _reportsDetailWindow;
        }

        var win = new ReportsDetailWindow(
            session,
            onOpenTurbine,
            onOpenSensor,
            onOpenWorkOrder,
            onOpenDispatch,
            onAddInspection);
        if (owner is not null)
        {
            win.Owner = owner;
        }
        else
        {
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        win.SelectTab(initialTabIndex);
        _reportsDetailWindow = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_reportsDetailWindow, win))
            {
                _reportsDetailWindow = null;
                PopoutStateChanged?.Invoke();
            }
        };
        if (showWindow)
        {
            win.Show();
        }
        PopoutStateChanged?.Invoke();
        return win;
    }

    public static void CloseAll()
    {
        var turbineWindows = TurbinePopouts.Values.ToList();
        TurbinePopouts.Clear();
        foreach (var win in turbineWindows)
        {
            win.Close();
        }

        var siteMap = _siteMapWindow;
        _siteMapWindow = null;
        siteMap?.Close();

        var switchyard = _switchyardWindow;
        _switchyardWindow = null;
        switchyard?.Close();

        var reportsDetail = _reportsDetailWindow;
        _reportsDetailWindow = null;
        reportsDetail?.Close();

        PopoutStateChanged?.Invoke();
    }

    private static void FocusWindow(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Activate();
    }
}
