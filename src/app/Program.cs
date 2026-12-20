using System.Diagnostics;
using System.Windows;
using WindPark.Adapters.Session;

namespace WindPark.App;

/// <summary>
/// Custom STA entry point displaying WPF's native Win32 SplashScreen (UpdateLayeredWindow)
/// immediately after single-instance verification — BEFORE App.xaml, ScadaTheme.xaml,
/// WindPark.UI, or Direct3D window initialization execute (Option 4 fast-start architecture).
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var launchOptions = LaunchOptions.Parse(args);
        bool isAutomatedCliMode = launchOptions.CaptureScreenshots
            || launchOptions.ListCaptureTargets
            || launchOptions.DemoMode
            || launchOptions.StressTestMode;

        SingleInstanceGuard? singleInstanceGuard = null;
        SplashScreen? nativeSplash = null;
        Stopwatch? splashWatch = null;

        try
        {
            if (!isAutomatedCliMode)
            {
                singleInstanceGuard = new SingleInstanceGuard();
                if (!singleInstanceGuard.IsPrimaryInstance)
                {
                    SingleInstanceGuard.TryBringExistingWindowToFront();
                    MessageBox.Show(
                        "WindPark is already running.\n\nThe existing SCADA control room window has been brought to the foreground.",
                        "WindPark — Already Running",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return 0;
                }

                // Display native Win32 splash PNG immediately before loading App / ScadaTheme.xaml.
                splashWatch = Stopwatch.StartNew();
                try
                {
                    nativeSplash = new SplashScreen(typeof(Program).Assembly, "Assets/Splash.png");
                    nativeSplash.Show(autoClose: false, topMost: true);
                }
                catch
                {
                    // Gracefully continue if running in a headless/non-interactive session.
                    nativeSplash = null;
                }
            }

            var app = new App(launchOptions, singleInstanceGuard, nativeSplash, splashWatch);
            app.InitializeComponent();
            return app.Run();
        }
        catch (Exception ex)
        {
            try
            {
                nativeSplash?.Close(TimeSpan.Zero);
            }
            catch
            {
                // Ignore splash teardown errors during fatal startup handling.
            }

            if (launchOptions.CaptureScreenshots || launchOptions.ListCaptureTargets)
            {
                Console.Error.WriteLine($"WindPark fatal startup error: {ex}");
            }
            else
            {
                MessageBox.Show(
                    $"WindPark failed to start:\n\n{ex.Message}",
                    "WindPark — Critical Startup Failure",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            return 1;
        }
        finally
        {
            singleInstanceGuard?.Dispose();
        }
    }
}
