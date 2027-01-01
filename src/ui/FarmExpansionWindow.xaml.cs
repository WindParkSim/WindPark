using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class FarmExpansionWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly FarmExpansionViewModel _vm;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private volatile bool _isClosed;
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
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            snap =>
            {
                _vm.RefreshFromSnapshot(snap);
                RebuildTurbineRetrofitMatrixColumns();
            },
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        RebuildTurbineRetrofitMatrixColumns();
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        DialogSizeMemory.Attach(this, "FarmExpansionWindow");
        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.ActionButtons.StatesChanged += OnActionButtonStatesChanged;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            _isClosed = true;
            _snapshotCoalescer.Cancel();
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _session.ActionButtons.StatesChanged -= OnActionButtonStatesChanged;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            DataContext = null;
        };
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FarmExpansionViewModel.RetrofitColumns) or nameof(FarmExpansionViewModel.ActiveTabKey)
            && _vm.RetrofitColumns.Count > 0)
        {
            RebuildTurbineRetrofitMatrixColumns();
        }
    }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, RefreshForTheme, () => _isClosed);

    private void RefreshForTheme()
    {
        _lastRetrofitColumnSignature = string.Empty;
        _vm.RefreshTheme();
        RebuildTurbineRetrofitMatrixColumns();
    }

    private void OnSnapshotUpdated(ScadaSnapshot snap) => _snapshotCoalescer.Post(snap);

    private void OnActionButtonStatesChanged() =>
        UiDispatcher.Marshal(Dispatcher, () => _vm.RefreshFromSnapshot(_session.CurrentSnapshot), () => _isClosed);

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

        var pinStyle = TryFindResource("MatrixPinButtonStyle") as Style;
        var headerStyle = TryFindResource("MatrixHeaderButtonStyle") as Style;

        for (int colIdx = 0; colIdx < _vm.RetrofitColumns.Count; colIdx++)
        {
            var colInfo = _vm.RetrofitColumns[colIdx];
            int capturedIdx = colIdx;

            var headerBtn = new Button
            {
                Content = colInfo.ShortCode,
                ToolTip = colInfo.ToolTipText,
                Tag = colInfo.RetrofitId,
                Style = headerStyle
            };
            headerBtn.Click += RetrofitColumnHeader_Click;

            var cellTemplate = new DataTemplate();
            var btnFactory = new FrameworkElementFactory(typeof(Button));
            if (pinStyle is not null)
            {
                btnFactory.SetValue(FrameworkElement.StyleProperty, pinStyle);
            }
            btnFactory.SetBinding(Button.ContentProperty, new Binding($"Pins[{capturedIdx}].Glyph"));
            btnFactory.SetBinding(Button.ToolTipProperty, new Binding($"Pins[{capturedIdx}].ToolTipText"));
            btnFactory.SetBinding(Button.ForegroundProperty, new Binding($"Pins[{capturedIdx}].Fg"));
            btnFactory.SetBinding(Button.BackgroundProperty, new Binding($"Pins[{capturedIdx}].Bg"));
            btnFactory.SetBinding(Button.BorderBrushProperty, new Binding($"Pins[{capturedIdx}].Border"));
            btnFactory.SetBinding(Button.IsEnabledProperty, new Binding($"Pins[{capturedIdx}].IsClickable"));
            btnFactory.SetBinding(Button.TagProperty, new Binding($"Pins[{capturedIdx}]"));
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
        if (string.Equals(upgradeId, "WORK-HIRE-CREW", StringComparison.OrdinalIgnoreCase))
        {
            var postDialog = new PostOpenPositionDialog(_session)
            {
                Owner = this
            };
            if (postDialog.ShowDialog() == true)
            {
                _vm.RefreshFromSnapshot(_session.CurrentSnapshot);
            }
            return;
        }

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
        if (sender is Button { Tag: true, DataContext: BessRackRibbonChipViewModel chip })
        {
            if (chip.StateLabel.StartsWith("● ON", StringComparison.Ordinal))
            {
                OpenWalkthrough("BESS-RACK-REPOWER", chip.RackId);
            }
            else
            {
                OpenWalkthrough("BESS-RACK-NEXT");
            }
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
        if (sender is Button { Tag: string woId }
            && !string.IsNullOrWhiteSpace(woId)
            && !string.Equals(woId, "QUEUED", StringComparison.OrdinalIgnoreCase))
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
