using System.Windows;
using WindPark.UI.Helpers;

namespace WindPark.UI;

public partial class ConfirmActionDialog : Window
{
    public ConfirmActionDialog(string title, string targetLine, string impactSummary, bool isHighRisk = true)
    {
        InitializeComponent();
        WP_CONFIRM_TITLE.Text = title;
        WP_CONFIRM_TARGET.Text = targetLine;
        WP_CONFIRM_SUMMARY.Text = impactSummary;

        if (!isHighRisk)
        {
            WP_CONFIRM_PROCEED_BTN.Style = (Style)FindResource("ScadaButtonStyle");
        }

        // Variable-content dialog: always size fresh to fit 100% of text + pinned footer buttons on first open
        // without inheriting a smaller saved height from an earlier shorter confirmation prompt.
        DialogSizeMemory.AttachVariableContentFit(this, WP_CONFIRM_SUMMARY_SCROLL);
    }

    private void ProceedButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
