using System.Windows;
using WindPark.UI.Helpers;

namespace WindPark.UI;

public partial class ConfirmActionDialog : Window
{
    public ConfirmActionDialog(string title, string targetLine, string impactSummary, bool isHighRisk = true)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "ConfirmActionDialog");
        WP_CONFIRM_TITLE.Text = title;
        WP_CONFIRM_TARGET.Text = targetLine;
        WP_CONFIRM_SUMMARY.Text = impactSummary;

        if (!isHighRisk)
        {
            WP_CONFIRM_PROCEED_BTN.Style = (Style)FindResource("ScadaButtonStyle");
        }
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
