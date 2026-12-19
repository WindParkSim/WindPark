using System.Windows;

namespace WindPark.UI;

public partial class SplashScreenWindow : Window
{
    public SplashScreenWindow()
    {
        InitializeComponent();
    }

    public void UpdateStatus(string statusText, string detailText, double progressPct)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => UpdateStatus(statusText, detailText, progressPct));
            return;
        }

        WP_SPLASH_STATUS.Text = statusText;
        WP_SPLASH_DETAIL.Text = detailText;
        WP_SPLASH_PROGRESS.Value = Math.Clamp(progressPct, 0.0, 100.0);
    }
}
