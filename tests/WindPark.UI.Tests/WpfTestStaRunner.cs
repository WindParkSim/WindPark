using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace WindPark.UI.Tests;

/// <summary>
/// Hosts a single persistent STA thread + WPF Application with ScadaTheme.xaml merged so
/// multiple WPF window smoke tests in WindPark.UI.Tests share the same Application Dispatcher
/// without cross-thread ownership conflicts.
/// </summary>
internal static class WpfTestStaRunner
{
    private static readonly object InitLock = new();
    private static readonly object RunLock = new();
    private static Dispatcher? _dispatcher;

    /// <summary>
    /// Serializes off-STA tests that mutate global WPF state (such as ScadaThemeManager.ApplyTheme)
    /// against every WpfTestStaRunner.Run invocation sharing the persistent test Application.
    /// </summary>
    public static void RunWithLock(Action action)
    {
        lock (RunLock)
        {
            action();
        }
    }

    public static void Run(Action action)
    {
        // Serialize STA execution across parallel xUnit test classes so nested Dispatcher pumps
        // (e.g., DispatcherPriority.Background) inside one test cannot be re-entered at Normal
        // priority by another parallel test sharing the same persistent WPF Application Dispatcher.
        lock (RunLock)
        {
            var dispatcher = EnsureDispatcher();
            Exception? captured = null;
            dispatcher.Invoke(() =>
            {
                WindPark.UI.Helpers.DialogSizeMemory.ClearSessionMemory();
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
                finally
                {
                    if (WindPark.UI.Theme.ScadaThemeManager.CurrentMode != WindPark.UI.Audio.UiThemeMode.GraphiteDark)
                    {
                        WindPark.UI.Theme.ScadaThemeManager.ApplyTheme(WindPark.UI.Audio.UiThemeMode.GraphiteDark);
                    }
                    WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = false;
                    WindPark.UI.Helpers.DialogSizeMemory.ClearSessionMemory();
                }
            });

            if (captured is not null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }
    }

    private static Dispatcher EnsureDispatcher()
    {
        if (_dispatcher is not null) return _dispatcher;
        lock (InitLock)
        {
            if (_dispatcher is not null) return _dispatcher;
            using var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                if (Application.Current is null)
                {
                    var app = new Application
                    {
                        ShutdownMode = ShutdownMode.OnExplicitShutdown
                    };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/WindPark.UI;component/Theme/ScadaTheme.Dark.xaml", UriKind.Absolute)
                    });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/WindPark.UI;component/Theme/ScadaTheme.xaml", UriKind.Absolute)
                    });
                }

                _dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return _dispatcher!;
        }
    }
}
