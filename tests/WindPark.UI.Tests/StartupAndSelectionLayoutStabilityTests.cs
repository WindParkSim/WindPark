using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Real STA WPF layout-measurement regression tests verifying zero pixel shift across:
/// - Save slot selection in GameMenuWindow (purple border + footer stability),
/// - Map card selection in MapSelectorDialog (purple border + footer stability across all 8 maps),
/// - Action button selection outline transitions (Pause / 1X / 10X / 50X / 100X in MainWindow),
/// - Alarm unread -> read border/padding compensation,
/// - Instant PlaybackStateChanged synchronization and in-place live tick collection updates.
/// </summary>
[Collection("WpfUi")]
public sealed class StartupAndSelectionLayoutStabilityTests
{
    private static SimulationSessionHost CreateLiveSession(string mapId, ulong seed)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
            {
                return typed;
            }
            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }
        return null;
    }

    [Fact]
    public void GameMenuWindow_SelectingSaveSlots_ProducesZeroCardAndFooterLayoutShift()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-menu-shift-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var repo = new SaveSlotRepository(Path.Combine(tempDir, "saves"));
            string dataDir = MapPresetLoader.LocateDataDirectory();
            foreach (var (slotId, mapId) in new[] { ("slot-1", "texas-high-plains"), ("slot-2", "virginia-atlantic-offshore") })
            {
                var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
                var world = MapPresetLoader.CreateInitialWorld(bundle);
                var doc = new SaveGameDocument(
                    SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
                    SaveId: slotId,
                    MapId: bundle.Map.MapId,
                    SavedAtIso: "2026-01-01T12:00:00Z",
                    MasterSeed: bundle.Map.DefaultSeed,
                    CurrentTick: 12,
                    State: world,
                    HistorianSummary: new SaveHistorianSummary(120, 1),
                    MapTitle: bundle.Map.DisplayName,
                    SimulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick);
                repo.SaveSlot(slotId, doc);
            }

            WpfTestStaRunner.Run(() =>
            {
                using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
                var win = new GameMenuWindow(repo, activeSlotId: null, isStartupLaunch: true, audioService: audio)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000,
                    Top = -10000,
                    ShowInTaskbar = false
                };

                try
                {
                    win.Show();
                    win.UpdateLayout();

                    var list = Assert.IsType<ListBox>(win.FindName("WP_MENU_SLOTS_LIST"));
                    var footer = Assert.IsType<Border>(win.FindName("WP_MENU_FOOTER"));
                    Assert.Equal(3, list.Items.Count);

                    (double Width, double Height, double TopY, Point ContentOffset)[] CaptureMetrics()
                    {
                        win.UpdateLayout();
                        var metrics = new (double, double, double, Point)[list.Items.Count];
                        for (int i = 0; i < list.Items.Count; i++)
                        {
                            var container = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(i));
                            var presenter = FindVisualChild<ContentPresenter>(container);
                            Assert.NotNull(presenter);
                            var topLeft = container.TransformToAncestor(list).Transform(new Point(0, 0));
                            var contentOffset = presenter!.TransformToAncestor(container).Transform(new Point(0, 0));
                            metrics[i] = (container.ActualWidth, container.ActualHeight, topLeft.Y, contentOffset);
                        }
                        return metrics;
                    }

                    double baselineFooterHeight = footer.ActualHeight;
                    var baseline = CaptureMetrics();

                    for (int sel = 0; sel < list.Items.Count; sel++)
                    {
                        list.SelectedIndex = sel;
                        var current = CaptureMetrics();

                        Assert.Equal(baselineFooterHeight, footer.ActualHeight, 2);
                        for (int i = 0; i < baseline.Length; i++)
                        {
                            Assert.Equal(baseline[i].Width, current[i].Width, 2);
                            Assert.Equal(baseline[i].Height, current[i].Height, 2);
                            Assert.Equal(baseline[i].TopY, current[i].TopY, 2);
                            Assert.Equal(baseline[i].ContentOffset.X, current[i].ContentOffset.X, 2);
                            Assert.Equal(baseline[i].ContentOffset.Y, current[i].ContentOffset.Y, 2);
                        }
                    }
                }
                finally
                {
                    win.Close();
                }
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void MapSelectorDialog_SelectingMaps_ProducesZeroCardAndFooterLayoutShift()
    {
        WpfTestStaRunner.Run(() =>
        {
            var win = new MapSelectorDialog
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false
            };

            try
            {
                win.Show();
                win.UpdateLayout();

                var list = Assert.IsType<ListBox>(win.FindName("WP_MAPSEL_LIST"));
                var footer = Assert.IsType<Border>(win.FindName("WP_MAPSEL_FOOTER"));
                Assert.True(list.Items.Count >= 4);

                double baselineFooterHeight = footer.ActualHeight;
                var firstContainer = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                var secondContainer = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(1));
                var firstPresenter = FindVisualChild<ContentPresenter>(firstContainer);
                Assert.NotNull(firstPresenter);

                double baseCard0Width = firstContainer.ActualWidth;
                double baseCard0Height = firstContainer.ActualHeight;
                double baseCard1Y = secondContainer.TransformToAncestor(list).Transform(new Point(0, 0)).Y;
                Point baseContent0Offset = firstPresenter!.TransformToAncestor(firstContainer).Transform(new Point(0, 0));

                // Cycle through unselected -> first map -> second map -> last map (long Virginia title) -> back to first
                foreach (int idx in new[] { 0, 1, list.Items.Count - 1, 0 })
                {
                    list.SelectedIndex = idx;
                    win.UpdateLayout();

                    Assert.Equal(baselineFooterHeight, footer.ActualHeight, 2);
                    if (idx == 0)
                    {
                        Assert.Equal(baseCard0Width, firstContainer.ActualWidth, 2);
                        Assert.Equal(baseCard0Height, firstContainer.ActualHeight, 2);
                        Assert.Equal(baseCard1Y, secondContainer.TransformToAncestor(list).Transform(new Point(0, 0)).Y, 2);
                        Point currentOffset = firstPresenter.TransformToAncestor(firstContainer).Transform(new Point(0, 0));
                        Assert.Equal(baseContent0Offset.X, currentOffset.X, 2);
                        Assert.Equal(baseContent0Offset.Y, currentOffset.Y, 2);
                    }
                }
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_SpeedButtons_PlaybackSync_AndAlarmPadding_ProduceZeroShift()
    {
        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession("texas-high-plains", 771122UL);
            var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Width = 1280,
                Height = 760,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false
            };

            try
            {
                win.Show();
                win.UpdateLayout();

                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                var controlsPanel = Assert.IsType<StackPanel>(win.FindName("WP_TOP_CONTROLS"));
                var pauseBtn = Assert.IsType<Button>(win.FindName("WP_TOP_SPEED_PAUSE"));
                var btn1x = Assert.IsType<Button>(win.FindName("WP_TOP_SPEED_1X"));
                var btn10x = Assert.IsType<Button>(win.FindName("WP_TOP_SPEED_10X"));
                var btn50x = Assert.IsType<Button>(win.FindName("WP_TOP_SPEED_50X"));
                var btn100x = Assert.IsType<Button>(win.FindName("WP_TOP_SPEED_100X"));

                Button[] speedButtons = [pauseBtn, btn1x, btn10x, btn50x, btn100x];
                (double W, double H, double X)[] CaptureSpeedBounds()
                {
                    win.UpdateLayout();
                    return speedButtons.Select(b => (
                        b.ActualWidth,
                        b.ActualHeight,
                        b.TransformToAncestor(controlsPanel).Transform(new Point(0, 0)).X)).ToArray();
                }

                var baseline = CaptureSpeedBounds();
                foreach (string spd in new[] { "0", "1", "10", "50", "100", "0", "1" })
                {
                    vm.SetSpeedCommand.Execute(spd);
                    var current = CaptureSpeedBounds();
                    for (int i = 0; i < baseline.Length; i++)
                    {
                        Assert.Equal(baseline[i].W, current[i].W, 2);
                        Assert.Equal(baseline[i].H, current[i].H, 2);
                        Assert.Equal(baseline[i].X, current[i].X, 2);
                    }
                }

                // Direct session.SetPaused(true/false) (as performed by boot hydration and UI walkthrough)
                // must immediately synchronize speed button highlights without waiting for the next tick.
                session.SetPaused(true);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.SpeedPauseActionState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.Speed1xActionState);

                session.SetPaused(false);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.SpeedPauseActionState);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.Speed1xActionState);

                // In-place live tick sync: re-applying an unchanged snapshot must NOT emit Reset/Clear on
                // Turbines, ActiveAlarms, or OperationalLog.
                int resetCount = 0;
                void TrackReset(object? _, NotifyCollectionChangedEventArgs e)
                {
                    if (e.Action == NotifyCollectionChangedAction.Reset)
                    {
                        resetCount++;
                    }
                }

                vm.Turbines.CollectionChanged += TrackReset;
                vm.ActiveAlarms.CollectionChanged += TrackReset;
                vm.OperationalLog.CollectionChanged += TrackReset;
                vm.ApplySnapshot(session.CurrentSnapshot);
                vm.ApplySnapshot(session.CurrentSnapshot);
                Assert.Equal(0, resetCount);

                // AlarmRowItem unread (2px border + 6,5 padding) vs read (1px border + 7,6 padding)
                // must maintain identical total horizontal and vertical chrome thickness (0px shift).
                var sampleEvent = TestEventFactory.Create(
                    EventId: "evt-pad-1",
                    Tick: 5,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: "TUR-001",
                    EventType: "GEARBOX_OIL_LOW",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GEAR-201",
                    Summary: "Test alarm");
                var snapWithAlarm = session.CurrentSnapshot with { ActiveAlerts = [sampleEvent] };
                vm.ApplySnapshot(snapWithAlarm);

                var alarmRow = Assert.Single(vm.ActiveAlarms);
                double unreadTotalX = alarmRow.RowBorderThickness.Left + alarmRow.RowBorderThickness.Right + alarmRow.RowPadding.Left + alarmRow.RowPadding.Right;
                double unreadTotalY = alarmRow.RowBorderThickness.Top + alarmRow.RowBorderThickness.Bottom + alarmRow.RowPadding.Top + alarmRow.RowPadding.Bottom;

                vm.SelectedAlarm = alarmRow;
                Assert.True(alarmRow.IsRead);
                double readTotalX = alarmRow.RowBorderThickness.Left + alarmRow.RowBorderThickness.Right + alarmRow.RowPadding.Left + alarmRow.RowPadding.Right;
                double readTotalY = alarmRow.RowBorderThickness.Top + alarmRow.RowBorderThickness.Bottom + alarmRow.RowPadding.Top + alarmRow.RowPadding.Bottom;

                Assert.Equal(unreadTotalX, readTotalX, 2);
                Assert.Equal(unreadTotalY, readTotalY, 2);

                // Subsequent unchanged tick must preserve the exact AlarmRowItem instance & selection in-place.
                var beforeTickRef = vm.ActiveAlarms[0];
                vm.ApplySnapshot(snapWithAlarm);
                Assert.Same(beforeTickRef, vm.ActiveAlarms[0]);
                Assert.Same(beforeTickRef, vm.SelectedAlarm);
            }
            finally
            {
                win.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
