using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class UiSnapshotCoalescerAndMimicPerfTests
{
    private readonly ITestOutputHelper _output;

    public UiSnapshotCoalescerAndMimicPerfTests(ITestOutputHelper output) => _output = output;
    [Fact]
    public void UiSnapshotCoalescer_CollapsesBurstOf48SnapshotsIntoSingleLatestApply()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var baseSnapshot = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());

        var scheduled = new Queue<Action>();
        var appliedTicks = new List<long>();
        var coalescer = new UiSnapshotCoalescer(
            schedule: work => scheduled.Enqueue(work),
            apply: snap => appliedTicks.Add(snap.Tick));

        for (int i = 1; i <= 48; i++)
        {
            coalescer.Post(baseSnapshot with { Tick = i });
        }

        // Only ONE UI dispatch should have been queued for the entire 48-snapshot burst.
        Assert.Single(scheduled);
        scheduled.Dequeue().Invoke();

        Assert.Single(appliedTicks);
        Assert.Equal(48, appliedTicks[0]);

        // Posting during an active apply must schedule exactly one follow-up pass.
        int reentrantScheduled = 0;
        var reentrantTicks = new List<long>();
        UiSnapshotCoalescer? reentrant = null;
        reentrant = new UiSnapshotCoalescer(
            schedule: work =>
            {
                reentrantScheduled++;
                scheduled.Enqueue(work);
            },
            apply: snap =>
            {
                reentrantTicks.Add(snap.Tick);
                if (snap.Tick == 100)
                {
                    reentrant!.Post(baseSnapshot with { Tick = 101 });
                    reentrant.Post(baseSnapshot with { Tick = 102 });
                }
            });

        reentrant.Post(baseSnapshot with { Tick = 100 });
        Assert.Equal(1, reentrantScheduled);
        scheduled.Dequeue().Invoke();
        Assert.Equal(2, reentrantScheduled);
        scheduled.Dequeue().Invoke();

        Assert.Equal(new long[] { 100, 102 }, reentrantTicks);
    }

    [Fact]
    public void UiSnapshotCoalescer_CancelPreventsQueuedApplyAfterWindowClose()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var snapshot = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());

        var scheduled = new Queue<Action>();
        int applyCount = 0;
        var coalescer = new UiSnapshotCoalescer(
            schedule: work => scheduled.Enqueue(work),
            apply: _ => applyCount++);

        coalescer.Post(snapshot);
        coalescer.Cancel();
        coalescer.Post(snapshot with { Tick = 2 });

        while (scheduled.Count > 0)
        {
            scheduled.Dequeue().Invoke();
        }

        Assert.Equal(0, applyCount);
    }

    [Fact]
    public void FortyEightTurbine_MimicAndPopout_Coalesces48CommandFleetBurst_AndSkipsHiddenSiteMap()
    {
        WpfTestStaRunner.Run(() =>
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);
            var orchestrator = new SimulationOrchestrator(
                bundle.Map.DefaultSeed,
                bundle.Map.SimulatedMinutesPerTick,
                world,
                Array.Empty<ISimulationEngine>());
            var session = new SimulationSessionHost(
                bundle.Map.DisplayName,
                orchestrator,
                bundle.Map.MapId,
                readOnlyDemoMode: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);

            var mainWindow = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
                Width = 1440,
                Height = 900,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            var popoutMimic = new PlantMimicWindow(session)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
                Width = 1280,
                Height = 720,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            try
            {
                mainWindow.Show();
                popoutMimic.Show();
                mainWindow.UpdateLayout();
                popoutMimic.UpdateLayout();

                // Switch main window to Plant & Grid Mimic tab AND Sensors tab (peak 2,600+ sensor + 48-turbine mimic load)
                var mimicTab = Assert.IsType<TabItem>(mainWindow.FindName("WP_MAP_TAB_PLANT_DIAGRAM"));
                mimicTab.IsSelected = true;
                var sensorsTab = mainWindow.FindName("WP_TAB_SENSORS") as TabItem;
                if (sensorsTab is not null) sensorsTab.IsSelected = true;

                mainWindow.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);

                // Clear the hidden Site Overview wake canvas to verify it is NOT needlessly redrawn while on Mimic tab
                var siteWakeCanvas = Assert.IsType<Canvas>(mainWindow.FindName("SiteWakeCanvas"));
                siteWakeCanvas.Children.Clear();

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();

                // Simulate a real 48-turbine Fleet-Wide Spin-Down command burst (48 consecutive SubmitCommand calls)
                var turbines = session.CurrentSnapshot.TurbineFleet.Turbines;
                for (int i = 0; i < turbines.Count; i++)
                {
                    var cmd = new CommandEnvelope(
                        CommandId: $"fleet-park-{i + 1}",
                        IssuedAtTick: session.CurrentSnapshot.Tick,
                        Issuer: CommandIssuer.PLAYER_OPERATOR,
                        TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: turbines[i].TurbineId,
                        CommandType: CommandType.SET_TURBINE_PITCH_ALGORITHM,
                        Payload: new Dictionary<string, string> { ["algorithm"] = "FEATHER_ZERO" });
                    session.SubmitCommand(cmd);
                }

                // Pump Dispatcher once to flush the coalesced UI refresh on both MainWindow and Pop-Out PlantMimicWindow
                mainWindow.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
                sw.Stop();
                double allocMb = (GC.GetAllocatedBytesForCurrentThread() - allocBefore) / (1024.0 * 1024.0);

                _output.WriteLine($"48-turbine Mimic + Pop-Out + 2,600-Sensor 48-command fleet burst: {sw.ElapsedMilliseconds} ms, UI thread allocated {allocMb:F2} MB");

                // Hidden 2D Site Wake Map must remain skipped while Plant & Grid Mimic tab is selected
                Assert.Empty(siteWakeCanvas.Children);
                // Both MainWindow Mimic and Pop-Out Mimic must be rendered and up to date
                var mainMimicCanvas = Assert.IsType<Canvas>(mainWindow.FindName("PlantDiagramCanvas"));
                var popoutCanvas = Assert.IsType<Canvas>(popoutMimic.FindName("PopoutDiagramCanvas"));
                Assert.NotEmpty(mainMimicCanvas.Children);
                Assert.NotEmpty(popoutCanvas.Children);
                // Previously 48 uncoalesced refreshes spiked >1.5 GB/s & froze >1.5s; coalesced burst should stay lean
                Assert.True(allocMb < 120.0, $"Expected coalesced 48-command UI allocation < 120 MB, got {allocMb:F2} MB");
            }
            finally
            {
                popoutMimic.Close();
                mainWindow.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void PlantGridDiagramRenderer_UsesBitmapCachedStaticLayer_TranslateTransformPips_AndThrottlesMinorNumericRebuilds()
    {
        WpfTestStaRunner.Run(() =>
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);
            var rawSnap = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
            var snap1 = rawSnap with
            {
                PlantBessGrid = rawSnap.PlantBessGrid with { PoiExportMw = 20.0 }
            };

            var hostCanvas = new Canvas { Width = 1280, Height = 520 };
            hostCanvas.Measure(new Size(1280, 520));
            hostCanvas.Arrange(new Rect(0, 0, 1280, 520));

            var renderer = new PlantGridDiagramRenderer();
            renderer.Render(hostCanvas, snap1, bundle.Map, bundle.Map.DisplayName, minNumericRebuildIntervalMs: 250);

            var logicalRoot = Assert.IsType<Canvas>(Assert.Single(hostCanvas.Children));
            Assert.Equal(3, logicalRoot.Children.Count);

            var staticLayer = Assert.IsType<Canvas>(logicalRoot.Children[0]);
            var animLayer = Assert.IsType<Canvas>(logicalRoot.Children[1]);
            var breakerLayer = Assert.IsType<Canvas>(logicalRoot.Children[2]);
            Assert.IsType<BitmapCache>(staticLayer.CacheMode);
            Assert.Null(animLayer.CacheMode);
            Assert.Null(breakerLayer.CacheMode);
            Assert.NotEmpty(staticLayer.Children);
            Assert.NotEmpty(animLayer.Children);
            Assert.NotEmpty(breakerLayer.Children);

            // Moving pips must animate via TranslateTransform without mutating Canvas.Left/Canvas.Top
            var pip = animLayer.Children.OfType<Ellipse>().First(static e => Math.Abs(e.Width - 4.8) < 0.05);
            var pipTransform = Assert.IsType<TranslateTransform>(pip.RenderTransform);
            double initialLeft = Canvas.GetLeft(pip);
            double initialTop = Canvas.GetTop(pip);
            double initialX = pipTransform.X;
            double initialY = pipTransform.Y;

            renderer.AdvanceAnimationInPlace(0.05, isPaused: false);

            Assert.Equal(initialLeft, Canvas.GetLeft(pip));
            Assert.Equal(initialTop, Canvas.GetTop(pip));
            Assert.True(Math.Abs(pipTransform.X - initialX) > 1e-4 || Math.Abs(pipTransform.Y - initialY) > 1e-4,
                "Expected TranslateTransform to advance pip position with zero layout property mutation.");

            // Minor numeric MW + rotor RPM ramp change (e.g. spin-down / wind gust) within throttle window
            // must update rotor speeds in-place without tearing down logicalRoot / BitmapCache staticLayer
            var minorNumericSnap = snap1 with
            {
                PlantBessGrid = snap1.PlantBessGrid with { PoiExportMw = snap1.PlantBessGrid.PoiExportMw + 0.35 },
                TurbineFleet = snap1.TurbineFleet with
                {
                    Turbines = snap1.TurbineFleet.Turbines
                        .Select((t, idx) => idx == 0
                            ? t with { Telemetry = t.SafeTelemetry with { RotorRpm = Math.Max(2.0, t.SafeTelemetry.RotorRpm * 0.45) } }
                            : t)
                        .ToList()
                }
            };
            renderer.Render(hostCanvas, minorNumericSnap, bundle.Map, bundle.Map.DisplayName, minNumericRebuildIntervalMs: 250);
            Assert.Same(logicalRoot, hostCanvas.Children[0]);

            // Structural/state change (utility blackout) must rebuild immediately even within 250 ms
            var blackoutSnap = snap1 with
            {
                PlantBessGrid = snap1.PlantBessGrid with { UtilityBlackoutActive = true }
            };
            renderer.Render(hostCanvas, blackoutSnap, bundle.Map, bundle.Map.DisplayName, minNumericRebuildIntervalMs: 250);
            Assert.NotSame(logicalRoot, hostCanvas.Children[0]);
        });
    }

    [Fact]
    public async Task WpfTestStaRunner_SerializesConcurrentCallers_PreventingNestedBackgroundPumpReentrancy()
    {
        using var thread1Inside = new ManualResetEventSlim(false);
        using var thread2Attempted = new ManualResetEventSlim(false);
        int inNestedPump = 0;
        bool reentered = false;

        var task1 = Task.Run(() => WpfTestStaRunner.Run(() =>
        {
            Volatile.Write(ref inNestedPump, 1);
            thread1Inside.Set();

            // Wait briefly for the competing thread to enter WpfTestStaRunner.Run before pumping
            // a nested Background frame (which would previously allow a Normal-priority re-entry).
            thread2Attempted.Wait(TimeSpan.FromSeconds(2));
            Thread.Sleep(25);
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);

            Volatile.Write(ref inNestedPump, 0);
        }));

        var task2 = Task.Run(() =>
        {
            Assert.True(thread1Inside.Wait(TimeSpan.FromSeconds(5)));
            thread2Attempted.Set();
            WpfTestStaRunner.Run(() =>
            {
                reentered = Volatile.Read(ref inNestedPump) != 0;
            });
        });

        await Task.WhenAll(task1, task2).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(reentered, "Parallel WpfTestStaRunner.Run call re-entered an active nested DispatcherPriority.Background pump.");
    }
}
