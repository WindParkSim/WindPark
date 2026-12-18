using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class TurbineUpgradeWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly TurbineUpgradeViewModel _vm;

    public TurbineUpgradeWindow(ISimulationSessionHost session, string? initialTurbineId = null)
    {
        InitializeComponent();
        _session = session;
        _vm = new TurbineUpgradeViewModel(session, initialTurbineId)
        {
            ConfirmRepowerRequested = ConfirmRepowerProject
        };
        DataContext = _vm;

        DialogSizeMemory.Attach(this, "TurbineUpgradeWindow");
        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) => _session.SnapshotUpdated -= OnSnapshotUpdated;
    }

    private bool ConfirmRepowerProject(RepowerConfirmationRequest req)
    {
        string archNote = req.ChangesArchetype
            ? $" Drivetrain archetype migrates from {req.CurrentArchetype} to {req.TargetArchetype} with full 4-tier OT/SCADA sensor realignment."
            : string.Empty;

        var dialog = new ConfirmActionDialog(
            title: "CONFIRM PHASED TURBINE REPOWERING",
            targetLine: $"REPOWER {req.TurbineId.ToUpperInvariant()}  ->  {req.TargetModelName}",
            impactSummary:
                $"Retire {req.CurrentModelName} on {req.TurbineId} and install {req.TargetModelName}. Gross CAPEX: ${req.GrossCapexUsd:N0}. Health-scaled salvage credit: -${req.SalvageCreditUsd:N0}. Net CAPEX deducted immediately: ${req.NetCapexUsd:N0}. Requires Park + LOTO on {req.TurbineId}, heavy crane mobilization, and tie-in shutdown.{archNote}",
            isHighRisk: false)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    private void OnSnapshotUpdated(ScadaSnapshot snap)
    {
        Dispatcher.BeginInvoke(() => _vm.RefreshFromSnapshot(snap));
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
