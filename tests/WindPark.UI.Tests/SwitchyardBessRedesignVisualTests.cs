using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using Line = System.Windows.Shapes.Line;
using Polygon = System.Windows.Shapes.Polygon;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Mandatory 96-DPI visual verification &amp; dark-surface regression test for the
/// BL-120 + BL-133 Switchyard, Aux Power &amp; BESS WPF UI redesign.
/// Asserts AssertDarkScadaSurface on every screen in CI; writes PNGs only when
/// WINDPARK_CAPTURE_VERIFY_DIR is set.
/// </summary>
public sealed class SwitchyardBessRedesignVisualTests
{
    private static string? Out(string? dir, string filename) =>
        string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, filename);

    private static SimulationSessionHost CreateSession(string mapId, ulong seed)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
    }

    [Fact]
    public async Task SwitchyardBessRedesign_AllManifestStates_RenderDarkScadaWithoutAero2Leakage()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        string tempProfile = Path.Combine(Path.GetTempPath(), $"wp-vis-gf-{Guid.NewGuid():N}.json");

        try
        {
            await using var fullSession = CreateSession("nebraska-great-plains", 981201UL);
            await using var tier0Session = CreateSession("nevada-mojave-desert", 981202UL);

            WpfTestStaRunner.Run(() =>
            {
                bool prevSuspended = DialogSizeMemory.IsSuspended;
                DialogSizeMemory.IsSuspended = true;
                try
                {
                    // 01: Switchyard Full Plant Online
                    var swFull = new BessGridControlWindow(fullSession);
                try
                {
                    var rtb01 = WpfVisualCaptureHelper.ShowAndCaptureWindow(swFull, Out(captureDir, "01-switchyard-full.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb01, "01 Switchyard Full");

                    // 04: Scrolled Switchyard Breaker Rows
                    var rtb04 = WpfVisualCaptureHelper.ScrollElementIntoViewAndCapture(swFull, "WP_BESS_SWITCHYARD_CARD", Out(captureDir, "04-switchyard-scrolled-breakers.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb04, "04 Switchyard Scrolled");
                }
                finally
                {
                    swFull.Close();
                }

                // 02: Switchyard Tier 0 Greenfield
                var swTier0 = new BessGridControlWindow(tier0Session);
                try
                {
                    var rtb02 = WpfVisualCaptureHelper.ShowAndCaptureWindow(swTier0, Out(captureDir, "02-switchyard-tier0.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb02, "02 Switchyard Tier 0");
                }
                finally
                {
                    swTier0.Close();
                }

                // 03: BESS LOTO + ATS-001-BUS-V sensor fault (Amber FLT lamps + ZERO BACK-FEED badge)
                var baseSnap = fullSession.CurrentSnapshot;
                var lotoFaultAssets = (baseSnap.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
                    .Select(a => a.AssetId switch
                    {
                        "BES-001" => a with { BreakerClosed = false, LotoLocked = true },
                        "BES-AUX" => a with { BreakerClosed = false, LotoLocked = true },
                        "FDR-001" => a with { BreakerClosed = false, LotoLocked = false },
                        _ => a
                    })
                    .ToList();
                var lotoFaultSnap = baseSnap with
                {
                    Tick = baseSnap.Tick + 1,
                    SystemHealth =
                    [
                        new PlayerSystemHealthRecord("ATS-001-PLC", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 1, baseSnap.Tick + 1, 0, "COMMS_LOSS")
                    ],
                    PlantBessGrid = baseSnap.PlantBessGrid with
                    {
                        Tick = baseSnap.Tick + 1,
                        ElectricalAssets = lotoFaultAssets
                    }
                };
                var lotoFaultHost = new StaticSnapshotHost(fullSession, lotoFaultSnap);
                var swFault = new BessGridControlWindow(lotoFaultHost);
                try
                {
                    var rtb03 = WpfVisualCaptureHelper.ShowAndCaptureWindow(swFault, Out(captureDir, "03-switchyard-bess-loto-sensor-fault.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb03, "03 Switchyard LOTO + Sensor Fault");
                }
                finally
                {
                    swFault.Close();
                }

                // 05: BESS Controls Sub-Window Online
                var bessOnline = new BessControlsWindow(fullSession);
                try
                {
                    var rtb05 = WpfVisualCaptureHelper.ShowAndCaptureWindow(bessOnline, Out(captureDir, "05-bess-controls-online.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb05, "05 BESS Controls Online");
                }
                finally
                {
                    bessOnline.Close();
                }

                // 06: BESS Controls Sub-Window LOTO Isolation Banner
                var bessLoto = new BessControlsWindow(lotoFaultHost);
                try
                {
                    var rtb06 = WpfVisualCaptureHelper.ShowAndCaptureWindow(bessLoto, Out(captureDir, "06-bess-controls-loto.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb06, "06 BESS Controls LOTO");
                }
                finally
                {
                    bessLoto.Close();
                }

                // 07: GlobalFeatheringWindow showing moved POI Export Cap & Economic Curtailment card
                var gf = new GlobalFeatheringWindow(fullSession, new FeatheringProfileStore(tempProfile));
                try
                {
                    var rtb07 = WpfVisualCaptureHelper.ShowAndCaptureWindow(gf, Out(captureDir, "07-fleet-policies-poi-curtailment.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb07, "07 Fleet Policies POI Cap");
                }
                finally
                {
                    gf.Close();
                }

                // 08 & 09: MainWindow 3-tab right-rail (Switchyard & BESS tabs)
                var mainWin = new MainWindow(fullSession);
                try
                {
                    var opsTabs = Assert.IsType<TabControl>(mainWin.FindName("WP_OPS_TABS_CONTROL"));
                    opsTabs.SelectedIndex = 1; // Switchyard tab
                    var rtb08 = WpfVisualCaptureHelper.ShowAndCaptureWindow(mainWin, Out(captureDir, "08-mainwindow-right-rail-switchyard.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb08, "08 MainWindow Switchyard Tab");

                    opsTabs.SelectedIndex = 2; // BESS tab
                    var rtb09 = WpfVisualCaptureHelper.CaptureRenderedWindow(mainWin, Out(captureDir, "09-mainwindow-right-rail-bess.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb09, "09 MainWindow BESS Tab");
                }
                finally
                {
                    mainWin.Close();
                }
                }
                finally
                {
                    DialogSizeMemory.IsSuspended = prevSuspended;
                }
            });
        }
        finally
        {
            if (File.Exists(tempProfile)) File.Delete(tempProfile);
        }
    }

    [Fact]
    public async Task SwitchyardOneLineRenderer_FlowDirectionsAndAnimatedOffsets_MatchAllAtsSupplyAndDrawConditions()
    {
        await using var fullSession = CreateSession("nebraska-great-plains", 981203UL);
        var baseSnap = fullSession.CurrentSnapshot;

        WpfTestStaRunner.Run(() =>
        {
            static (Line? UpsLine, Polygon? UpsChevron, Line? GenLine, Polygon? GenChevron, Line? BessHorizLine, Polygon? BessChevron)
                FindRenderedVectors(Canvas canvas)
            {
                Line? upsLine = null, genLine = null, bessLine = null;
                Polygon? upsChev = null, genChev = null, bessChev = null;
                foreach (var child in canvas.Children)
                {
                    if (child is Line l)
                    {
                        if (Math.Abs(l.X1 - 204) < 0.1 && Math.Abs(l.X2 - 362) < 0.1 && Math.Abs(l.Y1 - 184) < 0.1) upsLine = l;
                        else if (Math.Abs(l.X1 - 656) < 0.1 && Math.Abs(l.X2 - 498) < 0.1 && Math.Abs(l.Y1 - 184) < 0.1) genLine = l;
                        else if (Math.Abs(l.X1 - 746) < 0.1 && Math.Abs(l.X2 - 440) < 0.1 && Math.Abs(l.Y1 - 124) < 0.1) bessLine = l;
                    }
                    else if (child is Polygon p)
                    {
                        double x = Canvas.GetLeft(p);
                        double y = Canvas.GetTop(p);
                        if (Math.Abs(x - 283) < 1.0 && Math.Abs(y - 184) < 1.0) upsChev = p;
                        else if (Math.Abs(x - 577) < 1.0 && Math.Abs(y - 184) < 1.0) genChev = p;
                        else if (Math.Abs(x - 516.5) < 1.0 && Math.Abs(y - 124) < 1.0) bessChev = p;
                    }
                }
                return (upsLine, upsChev, genLine, genChev, bessLine, bessChev);
            }

            static double ChevronAngle(Polygon p) => ((RotateTransform)p.RenderTransform).Angle;

            var renderer = new SwitchyardOneLineRenderer();
            var canvas = new Canvas();

            // 1. UPS supplying ATS (AuxBusSource.UPS_BATTERY): dashes move LEFT -> RIGHT (UPS -> ATS), offset decreases!
            var upsSupplySnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.UPS_BATTERY,
                    AtsTransferMode = AtsTransferMode.MANUAL_UPS,
                    UpsOperatingMode = AuxUnitOperatingMode.START_RUN,
                    UpsOutputVoltageV = 125.0,
                    UpsChargePct = 85.0
                }
            };
            var upsFlow = SwitchyardOneLineRenderer.ComputeFlowState(upsSupplySnap);
            Assert.True(upsFlow.UpsToAtsFlow);
            Assert.False(upsFlow.AtsToUpsFlow);
            Assert.False(upsFlow.GridToAtsFlow);
            renderer.Render(canvas, upsSupplySnap, _ => { });
            var (upsLine, upsChev, _, _, _, _) = FindRenderedVectors(canvas);
            Assert.NotNull(upsLine);
            Assert.NotNull(upsChev);
            Assert.Equal(0.0, ChevronAngle(upsChev!), 1);
            renderer.AdvanceFlowDash(0.5);
            double off1 = upsLine!.StrokeDashOffset;
            renderer.AdvanceFlowDash(0.5);
            double off2 = upsLine.StrokeDashOffset;
            // Forward flow (X1=204 -> X2=362) uses decreasing offset in [0, DashPeriod).
            Assert.True(off2 < off1, $"Expected UPS->ATS dash offset to decrease (move right), got {off1} -> {off2}");

            // 2. Grid supplying ATS + UPS float-charging (AUTO_STANDBY): dashes move RIGHT -> LEFT (ATS -> UPS), offset increases!
            var gridChargeSnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                    AtsTransferMode = AtsTransferMode.AUTO,
                    UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                    UpsOutputVoltageV = 125.0,
                    UpsChargePct = 85.0
                }
            };
            var gridFlow = SwitchyardOneLineRenderer.ComputeFlowState(gridChargeSnap);
            Assert.True(gridFlow.GridToAtsFlow);
            Assert.True(gridFlow.AtsToUpsFlow);
            Assert.False(gridFlow.UpsToAtsFlow);
            renderer.Render(canvas, gridChargeSnap, _ => { });
            (upsLine, upsChev, _, _, _, _) = FindRenderedVectors(canvas);
            Assert.NotNull(upsLine);
            Assert.NotNull(upsChev);
            Assert.Equal(180.0, ChevronAngle(upsChev!), 1);
            double gOff1 = upsLine!.StrokeDashOffset;
            renderer.AdvanceFlowDash(0.5);
            double gOff2 = upsLine.StrokeDashOffset;
            Assert.True(gOff2 > gOff1, $"Expected ATS->UPS dash offset to increase (move left), got {gOff1} -> {gOff2}");

            // 3. Grid supplying ATS + UPS IDLE_OFF: NO flow on UPS line.
            var upsIdleSnap = gridChargeSnap with
            {
                PlantBessGrid = gridChargeSnap.PlantBessGrid with { UpsOperatingMode = AuxUnitOperatingMode.IDLE_OFF }
            };
            var upsIdleFlow = SwitchyardOneLineRenderer.ComputeFlowState(upsIdleSnap);
            Assert.True(upsIdleFlow.GridToAtsFlow);
            Assert.False(upsIdleFlow.AtsToUpsFlow);
            Assert.False(upsIdleFlow.UpsToAtsFlow);

            // 4. Diesel supplying ATS + UPS float-charging + BESS charging.
            var dslSnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR,
                    AtsTransferMode = AtsTransferMode.MANUAL_DIESEL,
                    DieselOutputVoltageV = 480.0,
                    UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                    BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                    BessSocPct = 50.0
                }
            };
            var dslFlow = SwitchyardOneLineRenderer.ComputeFlowState(dslSnap);
            Assert.True(dslFlow.DieselToAtsFlow);
            Assert.True(dslFlow.AtsToUpsFlow);
            Assert.True(dslFlow.AtsToBessFlow);
            Assert.False(dslFlow.GridToAtsFlow);
            renderer.Render(canvas, dslSnap, _ => { });
            (_, upsChev, _, var genChev, _, var bessChev) = FindRenderedVectors(canvas);
            Assert.NotNull(upsChev);
            Assert.NotNull(genChev);
            Assert.NotNull(bessChev);
            Assert.Equal(180.0, ChevronAngle(upsChev!), 1);
            Assert.Equal(180.0, ChevronAngle(genChev!), 1);
            Assert.Equal(360.0, ChevronAngle(bessChev!), 1); // 180° base (746->440) + 180° reverse => 360° (pointing right into BES-001)

            // 5. BESS supplying ATS (AuxBusSource.BESS_ISLANDED_PCS).
            var bessSnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.BESS_ISLANDED_PCS,
                    AtsTransferMode = AtsTransferMode.MANUAL_BESS,
                    UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                    BessSocPct = 60.0
                }
            };
            var bessFlow = SwitchyardOneLineRenderer.ComputeFlowState(bessSnap);
            Assert.True(bessFlow.BessToAtsFlow);
            Assert.False(bessFlow.AtsToBessFlow);
            Assert.True(bessFlow.AtsToUpsFlow);
            Assert.False(bessFlow.GridToAtsFlow);
            renderer.Render(canvas, bessSnap, _ => { });
            (_, _, _, _, _, bessChev) = FindRenderedVectors(canvas);
            Assert.NotNull(bessChev);
            Assert.Equal(180.0, ChevronAngle(bessChev!), 1); // pointing left into ATS-001

            // 6. ATS MANUAL_OFF / DE_ENERGIZED even while SUB-001 is closed -> ZERO ATS flows!
            var offSnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.DE_ENERGIZED,
                    AtsTransferMode = AtsTransferMode.MANUAL_OFF
                }
            };
            var offFlow = SwitchyardOneLineRenderer.ComputeFlowState(offSnap);
            Assert.False(offFlow.GridToAtsFlow);
            Assert.False(offFlow.UpsToAtsFlow);
            Assert.False(offFlow.AtsToUpsFlow);
            Assert.False(offFlow.DieselToAtsFlow);
            Assert.False(offFlow.BessToAtsFlow);
            Assert.False(offFlow.AtsToBessFlow);
        });
    }

    private sealed class StaticSnapshotHost(SimulationSessionHost inner, ScadaSnapshot snapshot) : ISimulationSessionHost
    {
        public string MapTitle => inner.MapTitle;
        public string MapId => inner.MapId;
        public string? ActiveSaveSlotId => inner.ActiveSaveSlotId;
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot => snapshot;
        public int SpeedMultiplier => 1;
        public bool IsPaused => false;
#pragma warning disable CS0067
        public event Action<ScadaSnapshot>? SnapshotUpdated;
        public event Action<EventEnvelope>? SpeedAutoResetTo1x;
        public event Action? WatchedSensorsChanged;
        public event Action? UserAlarmRulesChanged;
        public event Action? SilencedSensorAlertsChanged;
        public event Action<string>? SessionSaved;
#pragma warning restore CS0067
        public WindPark.Adapters.CommandRouter.CommandValidationResult SubmitCommand(CommandEnvelope command) => new(true);
        public bool SaveNow(string? overrideSlotId = null) => true;
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => inner.GetSensorHistory(sensorId);
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => inner.GetSensorAlertHistory(sensorId);
        public bool IsSensorWatched(string sensorId) => false;
        public void SetSensorWatched(string sensorId, bool watched) { }
        public IReadOnlySet<string> GetWatchedSensorIds() => new HashSet<string>();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
        public bool RemoveWatchlistEntry(string entryId) => false;
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => Array.Empty<UserSensorAlarmRule>();
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label = null) => throw new NotImplementedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int, int, int, string) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, "USR-1");
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => inner.GetDailyFinancialLedger();
        public void SetSpeedMultiplier(int multiplier) { }
        public void SetPaused(bool paused) { }
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken ct = default) => Task.FromResult(snapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken ct = default) => Task.FromResult(snapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
