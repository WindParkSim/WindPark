using System.Windows;
using WindPark.Contracts.Domains;
using WindPark.UI.Helpers;

namespace WindPark.UI;

public partial class AuthorityFineDialog : Window
{
    public AuthorityFineDialog(AuthorityFineNotice notice)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "AuthorityFineDialog");
        FineHeaderText.Text = $"FINE LEVIED: ${notice.FineAmountUsd:N0}  •  Offense #{notice.OffenseNumberIn30Days} (30-Day Window)  •  Day {notice.DayNumber}";
        FineBodyText.Text = notice.Message;
    }

    private void AcknowledgeButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
