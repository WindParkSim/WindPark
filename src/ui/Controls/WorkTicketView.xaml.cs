using System.Windows;
using System.Windows.Controls;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Controls;

public partial class WorkTicketView : UserControl
{
    public WorkTicketView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Raised when the operator clicks a linked work order row that is not an in-pager sibling
    /// (for example, to open another live WorkOrderDetailWindow).
    /// </summary>
    public event EventHandler<string>? LinkedTicketOpenRequested;

    private void LinkTicketButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not IWorkTicketContext ctx)
        {
            return;
        }

        var candidates = ctx.BuildLinkCandidates();
        var dialog = new LinkWorkOrderDialog(ctx.CurrentTicketIdForLinking, candidates)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.SelectedWorkOrderId))
        {
            ctx.TryAddTicketLink(dialog.IsParentLink, dialog.SelectedWorkOrderId, out _);
        }
    }

    private void LinkedTicketRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string workOrderId } || string.IsNullOrWhiteSpace(workOrderId))
        {
            return;
        }

        if (DataContext is IWorkTicketContext ctx && ctx.TryHandleLinkedTicketClick(workOrderId))
        {
            return;
        }

        LinkedTicketOpenRequested?.Invoke(this, workOrderId);
    }
}
