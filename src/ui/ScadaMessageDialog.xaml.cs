using System.Windows;

namespace WindPark.UI;

/// <summary>
/// Reusable framed SCADA narrative / welcome / guided-tutorial modal dialog (UI Style Guide Section 7.6).
/// Displays calm, readable prose inside a standard neutral-framed dark SCADA card with a single
/// right-pinned ALL CAPS dismiss button (never using confirmation Purple PROCEED).
/// </summary>
public partial class ScadaMessageDialog : Window
{
    public const string WelcomeMessageBody =
        "Welcome to WindPark, a full-featured simulation of an operator's control panel of a large wind power plant utility. " +
        "Manage Supervisory Control and Data Acquisition (SCADA) alarms as issues are detected across thousands of sensors. " +
        "Dispatch plant crews to respond to realistic events. Keep an eye on plant finances to turn a profit and expand the plant. " +
        "And, take command of utility-grade wind turbines with detailed controls.\n\n" +
        "WindPark is still in active development. We encourage you to send us a note and let the team know what you'd like to see next. " +
        "Thank you for playing, and we hope you enjoy harvesting the power of the wind!";

    public const string WelcomeMessageSignature = "-WindPark Dev Team";

    public ScadaMessageDialog(
        string title,
        string messageBody,
        string? eyebrow = null,
        string? signature = null,
        string dismissButtonLabel = "CONTINUE",
        string? windowTitle = null,
        string? footerHint = null)
    {
        InitializeComponent();

        Title = string.IsNullOrWhiteSpace(windowTitle) ? $"WindPark — {title}" : windowTitle;
        WP_MSG_TITLE.Text = title;
        WP_MSG_BODY.Text = messageBody;

        if (string.IsNullOrWhiteSpace(eyebrow))
        {
            WP_MSG_EYEBROW.Visibility = Visibility.Collapsed;
        }
        else
        {
            WP_MSG_EYEBROW.Text = eyebrow.Trim().ToUpperInvariant();
            WP_MSG_EYEBROW.Visibility = Visibility.Visible;
        }

        if (string.IsNullOrWhiteSpace(signature))
        {
            WP_MSG_SIGNATURE.Visibility = Visibility.Collapsed;
        }
        else
        {
            WP_MSG_SIGNATURE.Text = signature;
            WP_MSG_SIGNATURE.Visibility = Visibility.Visible;
        }

        WP_MSG_FOOTER_HINT.Text = footerHint ?? string.Empty;
        WP_MSG_DISMISS_BTN.Content = string.IsNullOrWhiteSpace(dismissButtonLabel)
            ? "CONTINUE"
            : dismissButtonLabel.Trim().ToUpperInvariant();
    }

    public static ScadaMessageDialog CreateWelcomeDialog() =>
        new(
            title: "Welcome to WindPark",
            messageBody: WelcomeMessageBody,
            eyebrow: "WINDPARK // CONTROL ROOM WELCOME",
            signature: WelcomeMessageSignature,
            dismissButtonLabel: "CONTINUE",
            windowTitle: "WindPark — Welcome",
            footerHint: "Press Enter or click CONTINUE to take command");

    private void DismissButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
