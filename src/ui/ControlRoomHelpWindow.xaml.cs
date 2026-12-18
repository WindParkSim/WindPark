using System.Windows;
using WindPark.UI.Helpers;

namespace WindPark.UI;

public partial class ControlRoomHelpWindow : Window
{
    public ControlRoomHelpWindow()
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "ControlRoomHelpWindow");
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
