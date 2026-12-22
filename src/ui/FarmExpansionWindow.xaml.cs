using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class FarmExpansionWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly FarmExpansionViewModel _vm;
    private string _lastRetrofitColumnSignature = string.Empty;

    public FarmExpansionWindow(ISimulationSessionHost session, string? initialTurbineId = null)
    {
        InitializeComponent();
        _session = session;
        _vm = new FarmExpansionViewModel(session);
        if (!string.IsNullOrWhiteSpace(initialTurbineId))
        {
            _vm.HighlightedTurbineId = initialTurbineId;
        }
        DataContext = _vm;

        RebuildTurbineRetrofitMatrixColumns();
        DialogSizeMemory.Attach(this, "FarmExpansionWindow");
        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) => _session.SnapshotUpdated -= OnSnapshotUpdated;
    }

    private void OnSnapshotUpdated(ScadaSnapshot snap)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _vm.RefreshFromSnapshot(snap);
            RebuildTurbineRetrofitMatrixColumns();
        });
    }

    private void RebuildTurbineRetrofitMatrixColumns()
    {
        string sig = string.Join("|", _vm.RetrofitColumns.Select(static c => c.RetrofitId));
        if (string.Equals(sig, _lastRetrofitColumnSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRetrofitColumnSignature = sig;

        // Preserve the 3 frozen left columns (Unit, OEM Model, Cov.) and rebuild the scrollable retrofit pin columns.
        while (WP_EXP_TURBINES_MATRIX_GRID.Columns.Count > 3)
        {
            WP_EXP_TURBINES_MATRIX_GRID.Columns.RemoveAt(WP_EXP_TURBINES_MATRIX_GRID.Columns.Count - 1);
        }

        for (int colIdx = 0; colIdx < _vm.RetrofitColumns.Count; colIdx++)
        {
            var colInfo = _vm.RetrofitColumns[colIdx];
            int capturedIdx = colIdx;

            var headerBtn = new Button
            {
                Content = colInfo.ShortCode,
                ToolTip = colInfo.ToolTipText,
                Tag = colInfo.RetrofitId,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromRgb(230, 237, 243)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(4, 2, 4, 2),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            headerBtn.Click += RetrofitColumnHeader_Click;

            var cellTemplate = new DataTemplate();
            var btnFactory = new FrameworkElementFactory(typeof(Button));
            btnFactory.SetBinding(Button.ContentProperty, new Binding($"Pins[{capturedIdx}].Glyph"));
            btnFactory.SetBinding(Button.ToolTipProperty, new Binding($"Pins[{capturedIdx}].ToolTipText"));
            btnFactory.SetBinding(Button.ForegroundProperty, new Binding($"Pins[{capturedIdx}].Fg"));
            btnFactory.SetBinding(Button.BackgroundProperty, new Binding($"Pins[{capturedIdx}].Bg"));
            btnFactory.SetBinding(Button.BorderBrushProperty, new Binding($"Pins[{capturedIdx}].Border"));
            btnFactory.SetBinding(Button.IsEnabledProperty, new Binding($"Pins[{capturedIdx}].IsClickable"));
            btnFactory.SetBinding(Button.TagProperty, new Binding($"Pins[{capturedIdx}]"));
            btnFactory.SetValue(Button.WidthProperty, 30.0);
            btnFactory.SetValue(Button.HeightProperty, 22.0);
            btnFactory.SetValue(Button.PaddingProperty, new Thickness(0));
            btnFactory.SetValue(Button.BorderThicknessProperty, new Thickness(1));
            btnFactory.SetValue(Button.FontFamilyProperty, new FontFamily("Consolas"));
            btnFactory.SetValue(Button.FontSizeProperty, 11.0);
            btnFactory.SetValue(Button.FontWeightProperty, FontWeights.Bold);
            btnFactory.SetValue(Button.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            btnFactory.SetValue(Button.VerticalAlignmentProperty, VerticalAlignment.Center);
            btnFactory.AddHandler(Button.ClickEvent, new RoutedEventHandler(TurbinePin_Click));
            cellTemplate.VisualTree = btnFactory;

            WP_EXP_TURBINES_MATRIX_GRID.Columns.Add(new DataGridTemplateColumn
            {
                Header = headerBtn,
                Width = new DataGridLength(56),
                CellTemplate = cellTemplate
            });
        }
    }

    public void FocusTurbine(string turbineId)
    {
        _vm.HighlightedTurbineId = turbineId;
        _vm.SelectTabCommand.Execute("TURBINES");
        Activate();
    }

    private void OpenWalkthrough(string? upgradeId, string? unitId = null, bool selectAllEligible = false)
    {
        var dialog = new NewProjectWalkthroughWindow(
            _session,
            _vm.MapBundle,
            initialUpgradeId: upgradeId,
            preselectedUnitId: unitId,
            selectAllEligibleForRetrofit: selectAllEligible)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true)
        {
            _vm.RefreshFromSnapshot(_session.CurrentSnapshot);
        }
    }

    private void BrowseCatalogButton_Click(object sender, RoutedEventArgs e)
    {
        var browser = new ProjectCatalogBrowserWindow(_session, _vm.MapBundle)
        {
            Owner = this
        };
        if (browser.ShowDialog() == true && !string.IsNullOrWhiteSpace(browser.RequestedConfigureUpgradeId))
        {
            OpenWalkthrough(browser.RequestedConfigureUpgradeId);
        }
    }

    private void NewProjectButton_Click(object sender, RoutedEventArgs e)
    {
        OpenWalkthrough(null);
    }

    private void PrimaryTabActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_vm.PrimaryTabActionUpgradeId))
        {
            OpenWalkthrough(_vm.PrimaryTabActionUpgradeId);
        }
    }

    private void SecondaryTabActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_vm.SecondaryTabActionUpgradeId))
        {
            OpenWalkthrough(_vm.SecondaryTabActionUpgradeId, _vm.HighlightedTurbineId);
        }
    }

    private void OrderCardUpgradeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string upgradeId } && !string.IsNullOrWhiteSpace(upgradeId))
        {
            OpenWalkthrough(upgradeId);
        }
    }

    private void BessRackChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: true })
        {
            OpenWalkthrough("BESS-RACK-NEXT");
        }
    }

    private void TurbinePin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TurbineMatrixPinViewModel pin } && pin.IsClickable)
        {
            OpenWalkthrough(pin.RetrofitId, pin.TurbineId);
        }
    }

    private void RetrofitColumnHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string retrofitId } && !string.IsNullOrWhiteSpace(retrofitId))
        {
            OpenWalkthrough(retrofitId, selectAllEligible: true);
        }
    }

    private void ActiveProjectWoTag_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string woId } && !string.IsNullOrWhiteSpace(woId))
        {
            var detail = new WorkOrderDetailWindow(_session, woId)
            {
                Owner = this
            };
            detail.ShowDialog();
            _vm.RefreshFromSnapshot(_session.CurrentSnapshot);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
