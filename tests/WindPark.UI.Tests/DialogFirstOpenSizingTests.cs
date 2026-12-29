using System.Windows;
using System.Windows.Controls;
using WindPark.Contracts.Domains;
using WindPark.UI;
using WindPark.UI.Helpers;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class DialogFirstOpenSizingTests
{
    private const string PlantEmergencyImpactSummary =
        "Sound GENERAL ALARM evacuation klaxon, evacuate Plant Crews (active projects fail with abandonment damage risk; " +
        "field crews return to maintenance bay), shelter External Contractors in place (911 responses remain active), " +
        "then sequentially place BESS in IDLE, Spin-Down / Park all turbines, isolate all electrical stations, " +
        "and normalize fleet controls while preserving existing LOTO locks. Requires a 7-area Plant-Wide Safety Inspection before reset.";

    [Fact]
    public void PlantEmergencyConfirmDialog_UsesPinnedFooterGrid_FitsContentAndIgnoresPriorShortPrompts()
    {
        WpfTestStaRunner.Run(() =>
        {
            // Simulate an earlier short confirmation prompt being opened first in the same session.
            var shortDialog = new ConfirmActionDialog(
                title: "CONFIRM LOTO REMOVAL",
                targetLine: "REMOVE LOTO  ->  TUR-001",
                impactSummary: "Remove LOTO isolation on TUR-001. Return unit to operational control.",
                isHighRisk: false);
            // Measure the root visual tree directly (Window.MeasureOverride requires an active HwndSource).
            var shortRoot = Assert.IsAssignableFrom<FrameworkElement>(shortDialog.Content);
            shortRoot.Measure(new Size(shortDialog.Width - 16.0, shortDialog.MaxHeight));
            shortRoot.Arrange(new Rect(0, 0, shortDialog.Width - 16.0, shortRoot.DesiredSize.Height));

            Assert.Null(DialogSizeMemory.TryGetSavedSize("ConfirmActionDialog"));

            // Now open the full multi-step Plant Emergency Shutdown confirmation dialog.
            var emergencyDialog = new ConfirmActionDialog(
                title: "CONFIRM PLANT EMERGENCY SHUTDOWN",
                targetLine: "PLANT EMERGENCY SHUTDOWN  ->  ALL PLANT SYSTEMS (12 TURBINE(S))",
                impactSummary: PlantEmergencyImpactSummary,
                isHighRisk: true);

            Assert.Equal(SizeToContent.Height, emergencyDialog.SizeToContent);
            Assert.True(emergencyDialog.Width >= 600.0);
            Assert.True(emergencyDialog.MaxHeight >= emergencyDialog.MinHeight);

            var scroll = Assert.IsType<ScrollViewer>(emergencyDialog.FindName("WP_CONFIRM_SUMMARY_SCROLL"));
            var footer = Assert.IsType<StackPanel>(emergencyDialog.FindName("WP_CONFIRM_FOOTER"));
            var cancelBtn = Assert.IsType<Button>(emergencyDialog.FindName("WP_CONFIRM_CANCEL_BTN"));
            var proceedBtn = Assert.IsType<Button>(emergencyDialog.FindName("WP_CONFIRM_PROCEED_BTN"));

            Assert.Equal(1, Grid.GetRow(scroll));
            Assert.Equal(2, Grid.GetRow(footer));
            Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);

            var emergencyRoot = Assert.IsAssignableFrom<FrameworkElement>(emergencyDialog.Content);
            double clientWidth = emergencyDialog.Width - 16.0;
            emergencyRoot.Measure(new Size(clientWidth, emergencyDialog.MaxHeight));
            emergencyRoot.Arrange(new Rect(0, 0, clientWidth, emergencyRoot.DesiredSize.Height));
            emergencyRoot.UpdateLayout();

            Assert.True(emergencyRoot.DesiredSize.Height > shortRoot.DesiredSize.Height + 40.0,
                $"Long Plant Emergency confirmation ({emergencyRoot.DesiredSize.Height:F1}px) must grow taller than a short LOTO confirmation ({shortRoot.DesiredSize.Height:F1}px).");
            Assert.True(emergencyRoot.DesiredSize.Height <= emergencyDialog.MaxHeight,
                "Plant Emergency confirmation must fit cleanly within the screen work-area cap.");
            Assert.Equal(Visibility.Visible, cancelBtn.Visibility);
            Assert.Equal(Visibility.Visible, proceedBtn.Visibility);
            Assert.True(cancelBtn.ActualHeight >= 24.0);
            Assert.True(proceedBtn.ActualHeight >= 24.0);

            var proceedBottom = proceedBtn.TransformToAncestor(emergencyRoot).Transform(new Point(0, proceedBtn.ActualHeight)).Y;
            Assert.True(proceedBottom <= emergencyRoot.ActualHeight + 0.5,
                $"PROCEED button bottom ({proceedBottom:F1}px) must be fully visible inside dialog height ({emergencyRoot.ActualHeight:F1}px).");
        });
    }

    [Fact]
    public void AuthorityFineAndMessageDialogs_UsePinnedFooterAndVariableContentFit()
    {
        WpfTestStaRunner.Run(() =>
        {
            var fineDialog = new AuthorityFineDialog(new AuthorityFineNotice(
                NoticeId: "FINE-001",
                Tick: 120,
                DayNumber: 4,
                AgencyName: "Fire Department",
                DispatchedLocationId: "SUB-001",
                OffenseNumberIn30Days: 2,
                FineAmountUsd: 15_000.0,
                Message: "Local fire authorities recorded a second needless dispatch within 30 days. " +
                         "Review SCADA sensor alarms and physical verification procedures prior to requesting municipal responders."));

            Assert.Equal(SizeToContent.Height, fineDialog.SizeToContent);
            Assert.Null(DialogSizeMemory.TryGetSavedSize("AuthorityFineDialog"));

            var fineScroll = Assert.IsType<ScrollViewer>(fineDialog.FindName("WP_AUTH_FINE_SCROLL"));
            var ackBtn = Assert.IsType<Button>(fineDialog.FindName("WP_AUTH_FINE_ACK_BTN"));
            Assert.Equal(1, Grid.GetRow(fineScroll));
            Assert.Equal(2, Grid.GetRow(ackBtn));

            var welcomeDialog = ScadaMessageDialog.CreateWelcomeDialog();
            Assert.Equal(SizeToContent.Height, welcomeDialog.SizeToContent);
            var msgScroll = Assert.IsType<ScrollViewer>(welcomeDialog.FindName("WP_MSG_BODY_SCROLL"));
            Assert.Equal(1, Grid.GetRow(msgScroll));
            Assert.True(double.IsPositiveInfinity(msgScroll.MaxHeight),
                "Inner ScrollViewer should not impose an arbitrary fixed MaxHeight below the window work-area cap.");
        });
    }

    [Fact]
    public void GlobalFeatheringWindow_MasterRowMatchesTurbineListWidth_AndAllDebugTagsPresent()
    {
        WpfTestStaRunner.Run(() =>
        {
            var host = new WindPark.Adapters.Session.StandbySimulationSessionHost();
            var win = new GlobalFeatheringWindow(host, new WindPark.Adapters.Presets.FeatheringProfileStore());
            var root = Assert.IsAssignableFrom<FrameworkElement>(win.Content);
            root.Measure(new Size(win.Width - 16.0, win.Height - 39.0));
            root.Arrange(new Rect(0, 0, win.Width - 16.0, win.Height - 39.0));
            root.UpdateLayout();

            var masterRow = Assert.IsType<ContentControl>(win.FindName("WP_GFEATH_MASTER_ROW"));
            var turbineList = Assert.IsType<ItemsControl>(win.FindName("WP_GFEATH_TURBINE_LIST"));
            Assert.Equal(HorizontalAlignment.Stretch, masterRow.HorizontalAlignment);
            Assert.Equal(HorizontalAlignment.Stretch, masterRow.HorizontalContentAlignment);
            Assert.InRange(Math.Abs(masterRow.ActualWidth - turbineList.ActualWidth), 0.0, 0.5);

            string[] requiredTaggedNames =
            [
                "WP_GFEATH_WINDOW", "WP_GFEATH_ROOT", "WP_GFEATH_HEADER", "WP_GFEATH_SCROLL",
                "WP_GFEATH_POLICIES_CARD", "WP_GFEATH_CURTAILMENT_CARD", "WP_GFEATH_PROFILES_CARD", "WP_GFEATH_SUPERVISORY_CARD",
                "WP_GFEATH_FLEET_CARD", "WP_GFEATH_MASTER_ROW", "WP_GFEATH_TURBINE_LIST",
                "WP_GFEATH_FOOTER", "WP_GFEATH_STATUS_TEXT", "WP_GFEATH_CLOSE_BTN"
            ];
            foreach (string name in requiredTaggedNames)
            {
                var el = Assert.IsAssignableFrom<DependencyObject>(win.FindName(name));
                string? tag = WindPark.UI.Debug.DebugTag.GetInfo(el);
                Assert.False(string.IsNullOrWhiteSpace(tag), $"Missing DebugTag.Info on {name}");
                Assert.Contains("[WP-GFEATH-", tag!, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void SwitchyardAndBessWindows_DefaultDimensionsAndRequiredDebugTagsPresent()
    {
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            try
            {
                var host = new WindPark.Adapters.Session.StandbySimulationSessionHost();
                var sw = new BessGridControlWindow(host);
                Assert.Equal(1140.0, sw.Width);
                Assert.Equal(760.0, sw.Height);
                foreach (string name in new[]
                {
                    "WP_BESS_WINDOW", "WP_BESS_HEADER", "WP_BESS_OPEN_BESS_CONTROLS_BTN",
                    "WP_BESS_ONELINE_CARD", "WP_BESS_BLACKSTART_CARD", "WP_BESS_SWITCHYARD_CARD",
                    "WP_BESS_FEEDERS_LIST", "WP_BESS_FOOTER", "WP_BESS_CLOSE_BTN"
                })
                {
                    var el = Assert.IsAssignableFrom<DependencyObject>(sw.FindName(name));
                    Assert.False(string.IsNullOrWhiteSpace(WindPark.UI.Debug.DebugTag.GetInfo(el)), $"Missing DebugTag on {name}");
                }

                var bess = new BessControlsWindow(host);
                Assert.Equal(1020.0, bess.Width);
                Assert.Equal(686.0, bess.Height);
                foreach (string name in new[]
                {
                    "WP_BESS_CTRL_WINDOW", "WP_BESS_CTRL_HEADER", "WP_BESS_TABS",
                    "WP_BESS_PCS_MODE_CARD", "WP_BESS_EMS_CARD",
                    "WP_BESS_THERMAL_MGMT_CARD", "WP_BESS_THERMAL_RACKS_CARD",
                    "WP_BESS_RACKS_CARD", "WP_BESS_MASTER_BMS_ROW",
                    "WP_BESS_CTRL_FOOTER", "WP_BESS_CTRL_CLOSE_BTN"
                })
                {
                    var el = Assert.IsAssignableFrom<DependencyObject>(bess.FindName(name));
                    Assert.False(string.IsNullOrWhiteSpace(WindPark.UI.Debug.DebugTag.GetInfo(el)), $"Missing DebugTag on {name}");
                }
            }
            finally
            {
                DialogSizeMemory.IsSuspended = prevSuspended;
            }
        });
    }

    [Fact]
    public void DialogSizeMemory_ClampsToSmallCiVirtualScreen_AndClearsBetweenRuns()
    {
        var ciWorkArea = new Rect(0, 0, 1024, 768);
        var clampedCi = DialogSizeMemory.ComputeClampedSize(new Size(1140, 760), minWidth: 940, minHeight: 640, ciWorkArea);
        Assert.Equal(984.0, clampedCi.Width);
        Assert.Equal(728.0, clampedCi.Height);

        var desktopWorkArea = new Rect(0, 0, 1920, 1040);
        var clampedDesktop = DialogSizeMemory.ComputeClampedSize(new Size(1140, 760), minWidth: 940, minHeight: 640, desktopWorkArea);
        Assert.Equal(1140.0, clampedDesktop.Width);
        Assert.Equal(760.0, clampedDesktop.Height);

        WpfTestStaRunner.Run(() =>
        {
            Assert.Null(DialogSizeMemory.TryGetSavedSize("BessGridControlWindow"));
            DialogSizeMemory.ClearSessionMemory();
            Assert.Null(DialogSizeMemory.TryGetSavedSize("BessGridControlWindow"));
        });
    }
}
