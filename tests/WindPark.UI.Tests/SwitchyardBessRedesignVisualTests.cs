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
[Collection("WpfUi")]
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

                // 05: BESS Controls Sub-Window (All 3 Tabs: Charge Control, Thermal, Controllers)
                var bessOnline = new BessControlsWindow(fullSession);
                try
                {
                    var rtb05a = WpfVisualCaptureHelper.ShowAndCaptureWindow(bessOnline, Out(captureDir, "05a-bess-charge-control.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb05a, "05a BESS Charge Control Tab");

                    bessOnline.SelectTab(1);
                    var rtb05b = WpfVisualCaptureHelper.CaptureRenderedWindow(bessOnline, Out(captureDir, "05b-bess-thermal.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb05b, "05b BESS Thermal Tab");

                    bessOnline.SelectTab(2);
                    var rtb05c = WpfVisualCaptureHelper.CaptureRenderedWindow(bessOnline, Out(captureDir, "05c-bess-controllers.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb05c, "05c BESS Controllers Tab");
                }
                finally
                {
                    bessOnline.Close();
                }

                // 05d: BESS Controls Cold-Charge Lockout Banner (Michigan Winter -14 °C, Loop Off)
                var coldRacks = baseSnap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks
                    .Select(r => r with { RackTempC = 3.1, MinTempC = 2.4, MaxTempC = 3.6, RestingBaselineTempC = 20.5, CoolantFlowPct = 0.0 })
                    .ToList();
                var coldSnap = baseSnap with
                {
                    Tick = baseSnap.Tick + 2,
                    WeatherSite = baseSnap.WeatherSite with { AmbientTempC = -14.0 },
                    PlantBessGrid = baseSnap.PlantBessGrid with
                    {
                        Tick = baseSnap.Tick + 2,
                        BessColdChargeLockoutActive = true,
                        BessThermalLoopState = BessThermalLoopState.OFF,
                        BessRoundTripEfficiencyRatio = 0.858,
                        BessSubstationTelemetry = baseSnap.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = coldRacks },
                        EmsArbitrageRules = baseSnap.PlantBessGrid.SafeEmsRules with { ThermalLoopMode = BessThermalLoopMode.IDLE_OFF }
                    }
                };
                var bessCold = new BessControlsWindow(new StaticSnapshotHost(fullSession, coldSnap));
                try
                {
                    bessCold.SelectTab(1);
                    var rtb05d = WpfVisualCaptureHelper.ShowAndCaptureWindow(bessCold, Out(captureDir, "05d-bess-cold-lockout.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb05d, "05d BESS Cold Lockout");
                }
                finally
                {
                    bessCold.Close();
                }

                // 06: BESS Controls Sub-Window LOTO Isolation Banner & Disabled Controls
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

                    // 08: MainWindow flattened Switchyard band & pinned Dispatch/Emergency deck
                    var mainWin = new MainWindow(fullSession);
                    try
                    {
                        Assert.NotNull(mainWin.FindName("WP_SYS_SWITCHYARD_CARD"));
                        Assert.NotNull(mainWin.FindName("WP_WO_DISPATCH_CARD"));
                        var rtb08 = WpfVisualCaptureHelper.ShowAndCaptureWindow(mainWin, Out(captureDir, "08-mainwindow-right-rail-switchyard.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb08, "08 MainWindow Switchyard & Pinned Dispatch Deck");
                    }
                    finally
                    {
                        mainWin.Close();
                    }

                    // 10 & 11: User's test configuration (ATS AUTO, Grid feeding green, Diesel START_RUN standby yellow, UPS AUTO_STANDBY float blue, BESS unlit)
                    // plus warning starter battery voltage (21.8 V) on both Switchyard and PlantMimic windows.
                    var testCfgSnap = baseSnap with
                    {
                        Tick = baseSnap.Tick + 2,
                        PlantBessGrid = baseSnap.PlantBessGrid with
                        {
                            Tick = baseSnap.Tick + 2,
                            AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                            AtsTransferMode = AtsTransferMode.AUTO,
                            UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                            UpsOutputVoltageV = 125.0,
                            UpsChargePct = 88.0,
                            DieselOperatingMode = AuxUnitOperatingMode.START_RUN,
                            DieselOutputVoltageV = 480.0,
                            DieselSpoolUpTicksRemaining = 0,
                            DieselStarterBatteryVoltageV = 21.8,
                            BessSubstationTelemetry = baseSnap.PlantBessGrid.SafeSubstationTelemetry with { DieselRunState = 1 }
                        }
                    };
                    var testCfgHost = new StaticSnapshotHost(fullSession, testCfgSnap);
                    var swTestCfg = new BessGridControlWindow(testCfgHost);
                    try
                    {
                        var rtb10 = WpfVisualCaptureHelper.ShowAndCaptureWindow(swTestCfg, Out(captureDir, "10-switchyard-ats-auto-gen-stby-warn-batt.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb10, "10 Switchyard Test Config Warn Batt");
                    }
                    finally
                    {
                        swTestCfg.Close();
                    }

                    var mimicTestCfg = new PlantMimicWindow(testCfgHost);
                    try
                    {
                        var rtb11 = WpfVisualCaptureHelper.ShowAndCaptureWindow(mimicTestCfg, Out(captureDir, "11-mimic-ats-auto-gen-stby.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb11, "11 Mimic Test Config");
                    }
                    finally
                    {
                        mimicTestCfg.Close();
                    }

                    // 12: Switchyard low/dead diesel starter battery voltage (20.4 V) red font check.
                    var lowBattSnap = testCfgSnap with
                    {
                        Tick = testCfgSnap.Tick + 1,
                        PlantBessGrid = testCfgSnap.PlantBessGrid with
                        {
                            Tick = testCfgSnap.Tick + 1,
                            DieselStarterBatteryVoltageV = 20.4,
                            UpsOperatingMode = AuxUnitOperatingMode.START_RUN
                        }
                    };
                    var swLowBatt = new BessGridControlWindow(new StaticSnapshotHost(fullSession, lowBattSnap));
                    try
                    {
                        var rtb12 = WpfVisualCaptureHelper.ShowAndCaptureWindow(swLowBatt, Out(captureDir, "12-switchyard-ups-run-stby-red-batt.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb12, "12 Switchyard UPS Run Standby Red Batt");
                    }
                    finally
                    {
                        swLowBatt.Close();
                    }

                    // 13 & 14: BESS in ISLANDED_BLACK_START standby (yellow pips + 0.02 MW trickle) while Grid feeds ATS green!
                    var bessStbySnap = baseSnap with
                    {
                        Tick = baseSnap.Tick + 4,
                        PlantBessGrid = baseSnap.PlantBessGrid with
                        {
                            Tick = baseSnap.Tick + 4,
                            AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                            AtsTransferMode = AtsTransferMode.AUTO,
                            BessPcsMode = BessPcsMode.ISLANDED_BLACK_START,
                            BessSocPct = 70.0,
                            UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                            UpsOutputVoltageV = 125.0
                        }
                    };
                    var bessStbyHost = new StaticSnapshotHost(fullSession, bessStbySnap);
                    var swBessStby = new BessGridControlWindow(bessStbyHost);
                    try
                    {
                        var rtb13 = WpfVisualCaptureHelper.ShowAndCaptureWindow(swBessStby, Out(captureDir, "13-switchyard-bess-blkstart-stby.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb13, "13 Switchyard BESS Black-Start Standby");
                    }
                    finally
                    {
                        swBessStby.Close();
                    }

                    var mimicBessStby = new PlantMimicWindow(bessStbyHost);
                    try
                    {
                        var rtb14 = WpfVisualCaptureHelper.ShowAndCaptureWindow(mimicBessStby, Out(captureDir, "14-mimic-bess-blkstart-stby.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb14, "14 Mimic BESS Black-Start Standby");
                    }
                    finally
                    {
                        mimicBessStby.Close();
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
            static IEnumerable<System.Windows.UIElement> EnumerateVisuals(Canvas root)
            {
                foreach (System.Windows.UIElement el in root.Children)
                {
                    if (el is Canvas nested)
                    {
                        foreach (var inner in EnumerateVisuals(nested))
                        {
                            yield return inner;
                        }
                    }
                    else
                    {
                        yield return el;
                    }
                }
            }

            static (Line? SubLine, Line? UpsLine, Polygon? UpsChevron, Line? GenLine, Polygon? GenChevron, Line? BessHorizLine, Polygon? BessChevron)
                FindRenderedVectors(Canvas canvas)
            {
                Line? subLine = null, upsLine = null, genLine = null, bessLine = null;
                Polygon? upsChev = null, genChev = null, bessChev = null;
                foreach (var child in EnumerateVisuals(canvas))
                {
                    if (child is Line l)
                    {
                        if (Math.Abs(l.X1 - 256) < 0.1 && Math.Abs(l.X2 - 362) < 0.1 && Math.Abs(l.Y1 - 148) < 0.1) subLine = l;
                        else if (Math.Abs(l.X1 - 204) < 0.1 && Math.Abs(l.X2 - 362) < 0.1 && Math.Abs(l.Y1 - 184) < 0.1) upsLine = l;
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
                return (subLine, upsLine, upsChev, genLine, genChev, bessLine, bessChev);
            }

            static Color StrokeColor(Line l) => ((SolidColorBrush)l.Stroke).Color;
            static Color ChevronAngleColor(Polygon p) => ((SolidColorBrush)p.Fill).Color;
            var pal = WindPark.UI.Theme.ScadaThemeManager.CurrentPalette;
            Color teal = pal.AccentNominal.Color;
            Color amber = pal.AccentWarn.Color;
            Color sky = pal.AccentInfo.Color;
            Color red = pal.AccentCrit.Color;
            Color neutral = pal.BorderMajor.Color;

            static double ChevronAngle(Polygon p) => ((RotateTransform)p.RenderTransform).Angle;

            var renderer = new SwitchyardOneLineRenderer();
            var canvas = new Canvas();

            // 1. UPS supplying ATS (AuxBusSource.UPS_BATTERY): active Green dashes move LEFT -> RIGHT; live Grid shows Yellow standby!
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
            Assert.False(upsFlow.UpsToAtsStandbyFlow);
            Assert.False(upsFlow.AtsToUpsFlow);
            Assert.False(upsFlow.GridToAtsFlow);
            Assert.True(upsFlow.GridToAtsStandbyFlow);
            renderer.Render(canvas, upsSupplySnap, _ => { });
            var (subLine, upsLine, upsChev, _, _, _, _) = FindRenderedVectors(canvas);
            Assert.NotNull(subLine);
            Assert.NotNull(upsLine);
            Assert.NotNull(upsChev);
            Assert.Equal(amber, StrokeColor(subLine!));
            Assert.Equal(teal, StrokeColor(upsLine!));
            Assert.Equal(teal, ChevronAngleColor(upsChev!));
            Assert.Equal(0.0, ChevronAngle(upsChev!), 1);
            renderer.AdvanceFlowDash(0.5);
            double off1 = upsLine!.StrokeDashOffset;
            renderer.AdvanceFlowDash(0.5);
            double off2 = upsLine.StrokeDashOffset;
            // Forward flow (X1=204 -> X2=362) uses decreasing offset in [0, DashPeriod).
            Assert.True(off2 < off1, $"Expected UPS->ATS dash offset to decrease (move right), got {off1} -> {off2}");

            // 2. Grid supplying ATS + UPS float-charging (AUTO_STANDBY): Green Grid->ATS, Blue ATS->UPS moving RIGHT -> LEFT!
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
            Assert.False(gridFlow.GridToAtsStandbyFlow);
            Assert.True(gridFlow.AtsToUpsFlow);
            Assert.False(gridFlow.UpsToAtsFlow);
            Assert.False(gridFlow.UpsToAtsStandbyFlow);
            renderer.Render(canvas, gridChargeSnap, _ => { });
            (subLine, upsLine, upsChev, _, _, var bessLine, _) = FindRenderedVectors(canvas);
            Assert.NotNull(subLine);
            Assert.NotNull(upsLine);
            Assert.NotNull(upsChev);
            Assert.NotNull(bessLine);
            Assert.Equal(teal, StrokeColor(subLine!));
            Assert.Equal(sky, StrokeColor(upsLine!));
            Assert.Equal(neutral, StrokeColor(bessLine!));
            Assert.Equal(180.0, ChevronAngle(upsChev!), 1);
            double gOff1 = upsLine!.StrokeDashOffset;
            renderer.AdvanceFlowDash(0.5);
            double gOff2 = upsLine.StrokeDashOffset;
            Assert.True(gOff2 > gOff1, $"Expected ATS->UPS dash offset to increase (move left), got {gOff1} -> {gOff2}");

            // 2b. User's exact example configuration: ATS AUTO, Grid closed -> Green SUB->ATS, Diesel START_RUN closed -> Yellow GEN->ATS,
            // UPS AUTO_STANDBY -> Blue ATS->UPS, BESS closed -> unlit.
            var exampleCfgSnap = gridChargeSnap with
            {
                PlantBessGrid = gridChargeSnap.PlantBessGrid with
                {
                    DieselOperatingMode = AuxUnitOperatingMode.START_RUN,
                    DieselOutputVoltageV = 480.0,
                    DieselSpoolUpTicksRemaining = 0,
                    BessSocPct = 60.0
                }
            };
            var exampleFlow = SwitchyardOneLineRenderer.ComputeFlowState(exampleCfgSnap);
            Assert.True(exampleFlow.GridToAtsFlow);
            Assert.True(exampleFlow.DieselToAtsStandbyFlow);
            Assert.False(exampleFlow.DieselToAtsFlow);
            Assert.True(exampleFlow.AtsToUpsFlow);
            Assert.False(exampleFlow.BessToAtsFlow);
            renderer.Render(canvas, exampleCfgSnap, _ => { });
            Line? genLine;
            (subLine, upsLine, _, genLine, var genChev, bessLine, _) = FindRenderedVectors(canvas);
            Assert.Equal(teal, StrokeColor(subLine!));
            Assert.Equal(amber, StrokeColor(genLine!));
            Assert.NotNull(genChev);
            Assert.Equal(180.0, ChevronAngle(genChev!), 1);
            Assert.Equal(sky, StrokeColor(upsLine!));
            Assert.Equal(neutral, StrokeColor(bessLine!));

            // 2c. UPS manually set to START_RUN while Grid feeds ATS -> Green SUB->ATS, Yellow UPS->ATS (moving LEFT -> RIGHT).
            var upsRunStbySnap = gridChargeSnap with
            {
                PlantBessGrid = gridChargeSnap.PlantBessGrid with
                {
                    UpsOperatingMode = AuxUnitOperatingMode.START_RUN,
                    UpsOutputVoltageV = 125.0,
                    UpsEnergizeTicksRemaining = 0
                }
            };
            var upsStbyFlow = SwitchyardOneLineRenderer.ComputeFlowState(upsRunStbySnap);
            Assert.True(upsStbyFlow.GridToAtsFlow);
            Assert.True(upsStbyFlow.UpsToAtsStandbyFlow);
            Assert.False(upsStbyFlow.UpsToAtsFlow);
            Assert.False(upsStbyFlow.AtsToUpsFlow);
            renderer.Render(canvas, upsRunStbySnap, _ => { });
            (subLine, upsLine, upsChev, _, _, _, _) = FindRenderedVectors(canvas);
            Assert.Equal(teal, StrokeColor(subLine!));
            Assert.Equal(amber, StrokeColor(upsLine!));
            Assert.Equal(0.0, ChevronAngle(upsChev!), 1);

            // 3. Grid supplying ATS + UPS IDLE_OFF: NO flow on UPS line.
            var upsIdleSnap = gridChargeSnap with
            {
                PlantBessGrid = gridChargeSnap.PlantBessGrid with { UpsOperatingMode = AuxUnitOperatingMode.IDLE_OFF }
            };
            var upsIdleFlow = SwitchyardOneLineRenderer.ComputeFlowState(upsIdleSnap);
            Assert.True(upsIdleFlow.GridToAtsFlow);
            Assert.False(upsIdleFlow.AtsToUpsFlow);
            Assert.False(upsIdleFlow.UpsToAtsFlow);
            Assert.False(upsIdleFlow.UpsToAtsStandbyFlow);

            // 4. Diesel supplying ATS (MANUAL_DIESEL):
            // 4a. With Grid online, BESS internal charge selector prefers Substation -> NO ATS->BESS diesel charge!
            var dslLiveGridSnap = baseSnap with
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
            var dslLiveGridFlow = SwitchyardOneLineRenderer.ComputeFlowState(dslLiveGridSnap);
            Assert.True(dslLiveGridFlow.DieselToAtsFlow);
            Assert.True(dslLiveGridFlow.AtsToUpsFlow);
            Assert.False(dslLiveGridFlow.AtsToBessFlow);
            Assert.False(dslLiveGridFlow.GridToAtsFlow);
            Assert.True(dslLiveGridFlow.GridToAtsStandbyFlow);

            // 4b. With UtilityBlackoutActive (Substation offline), BESS internal charge selector falls back to Diesel -> Blue ATS->BESS!
            var dslSnap = dslLiveGridSnap with
            {
                PlantBessGrid = dslLiveGridSnap.PlantBessGrid with { UtilityBlackoutActive = true }
            };
            var dslFlow = SwitchyardOneLineRenderer.ComputeFlowState(dslSnap);
            Assert.True(dslFlow.DieselToAtsFlow);
            Assert.True(dslFlow.AtsToUpsFlow);
            Assert.True(dslFlow.AtsToBessFlow);
            Assert.False(dslFlow.GridToAtsFlow);
            Assert.False(dslFlow.GridToAtsStandbyFlow);
            renderer.Render(canvas, dslSnap, _ => { });
            (subLine, upsLine, upsChev, genLine, genChev, bessLine, var bessChev) = FindRenderedVectors(canvas);
            Assert.Equal(neutral, StrokeColor(subLine!));
            Assert.Equal(teal, StrokeColor(genLine!));
            Assert.Equal(sky, StrokeColor(upsLine!));
            Assert.Equal(sky, StrokeColor(bessLine!));
            Assert.NotNull(upsChev);
            Assert.NotNull(genChev);
            Assert.NotNull(bessChev);
            Assert.Equal(180.0, ChevronAngle(upsChev!), 1);
            Assert.Equal(180.0, ChevronAngle(genChev!), 1);
            Assert.Equal(360.0, ChevronAngle(bessChev!), 1); // 180° base (746->440) + 180° reverse => 360° (pointing right into BES-001)

            // 5. BESS supplying ATS (AuxBusSource.BESS_ISLANDED_PCS) while Grid is online standby.
            var bessSnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.BESS_ISLANDED_PCS,
                    AtsTransferMode = AtsTransferMode.MANUAL_BESS,
                    BessPcsMode = BessPcsMode.ISLANDED_BLACK_START,
                    UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                    BessSocPct = 60.0
                }
            };
            var bessFlow = SwitchyardOneLineRenderer.ComputeFlowState(bessSnap);
            Assert.True(bessFlow.BessToAtsFlow);
            Assert.False(bessFlow.BessToAtsStandbyFlow);
            Assert.False(bessFlow.AtsToBessFlow);
            Assert.True(bessFlow.AtsToUpsFlow);
            Assert.False(bessFlow.GridToAtsFlow);
            Assert.True(bessFlow.GridToAtsStandbyFlow);
            renderer.Render(canvas, bessSnap, _ => { });
            (subLine, _, _, _, _, bessLine, bessChev) = FindRenderedVectors(canvas);
            Assert.Equal(amber, StrokeColor(subLine!));
            Assert.Equal(teal, StrokeColor(bessLine!));
            Assert.NotNull(bessChev);
            Assert.Equal(180.0, ChevronAngle(bessChev!), 1); // pointing left into ATS-001

            // 5b. BESS in ISLANDED_BLACK_START standby while Grid feeds ATS -> Green Grid->ATS, Yellow BES->ATS!
            var bessStbySnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                    AtsTransferMode = AtsTransferMode.AUTO,
                    BessPcsMode = BessPcsMode.ISLANDED_BLACK_START,
                    UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                    BessSocPct = 60.0
                }
            };
            var bessStbyFlow = SwitchyardOneLineRenderer.ComputeFlowState(bessStbySnap);
            Assert.True(bessStbyFlow.GridToAtsFlow);
            Assert.False(bessStbyFlow.BessToAtsFlow);
            Assert.True(bessStbyFlow.BessToAtsStandbyFlow);
            renderer.Render(canvas, bessStbySnap, _ => { });
            (subLine, _, _, _, _, bessLine, bessChev) = FindRenderedVectors(canvas);
            Assert.Equal(teal, StrokeColor(subLine!));
            Assert.Equal(amber, StrokeColor(bessLine!));
            Assert.NotNull(bessChev);
            Assert.Equal(180.0, ChevronAngle(bessChev!), 1);

            // 6. ATS MANUAL_OFF / DE_ENERGIZED even while SUB-001 is closed -> ZERO active ATS flows;
            // energized closed sources show yellow standby pips!
            var offSnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.DE_ENERGIZED,
                    AtsTransferMode = AtsTransferMode.MANUAL_OFF,
                    UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                    DieselOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                    DieselOutputVoltageV = 0.0
                }
            };
            var offFlow = SwitchyardOneLineRenderer.ComputeFlowState(offSnap);
            Assert.False(offFlow.GridToAtsFlow);
            Assert.True(offFlow.GridToAtsStandbyFlow);
            Assert.False(offFlow.UpsToAtsFlow);
            Assert.False(offFlow.UpsToAtsStandbyFlow);
            Assert.False(offFlow.AtsToUpsFlow);
            Assert.False(offFlow.DieselToAtsFlow);
            Assert.False(offFlow.DieselToAtsStandbyFlow);
            Assert.False(offFlow.BessToAtsFlow);
            Assert.False(offFlow.AtsToBessFlow);

            var offAllRunSnap = offSnap with
            {
                PlantBessGrid = offSnap.PlantBessGrid with
                {
                    UpsOperatingMode = AuxUnitOperatingMode.START_RUN,
                    UpsOutputVoltageV = 125.0,
                    UpsEnergizeTicksRemaining = 0,
                    DieselOperatingMode = AuxUnitOperatingMode.START_RUN,
                    DieselOutputVoltageV = 480.0,
                    DieselSpoolUpTicksRemaining = 0
                }
            };
            var offAllRunFlow = SwitchyardOneLineRenderer.ComputeFlowState(offAllRunSnap);
            Assert.True(offAllRunFlow.GridToAtsStandbyFlow);
            Assert.True(offAllRunFlow.UpsToAtsStandbyFlow);
            Assert.True(offAllRunFlow.DieselToAtsStandbyFlow);
            Assert.False(offAllRunFlow.GridToAtsFlow);
            Assert.False(offAllRunFlow.UpsToAtsFlow);
            Assert.False(offAllRunFlow.DieselToAtsFlow);
            Assert.False(offAllRunFlow.AtsToUpsFlow);

            // 7. Starter battery voltage font color coding inside GEN-001 box (only voltage run changes color).
            Assert.Equal(teal, ((SolidColorBrush)SwitchyardOneLineRenderer.ResolveDieselStarterBatteryBrush(26.4)).Color);
            Assert.Equal(teal, ((SolidColorBrush)SwitchyardOneLineRenderer.ResolveDieselStarterBatteryBrush(22.3)).Color);
            Assert.Equal(amber, ((SolidColorBrush)SwitchyardOneLineRenderer.ResolveDieselStarterBatteryBrush(22.2)).Color);
            Assert.Equal(amber, ((SolidColorBrush)SwitchyardOneLineRenderer.ResolveDieselStarterBatteryBrush(21.1)).Color);
            Assert.Equal(red, ((SolidColorBrush)SwitchyardOneLineRenderer.ResolveDieselStarterBatteryBrush(21.0)).Color);
            Assert.Equal(red, ((SolidColorBrush)SwitchyardOneLineRenderer.ResolveDieselStarterBatteryBrush(0.0)).Color);

            var warnBattSnap = exampleCfgSnap with
            {
                PlantBessGrid = exampleCfgSnap.PlantBessGrid with { DieselStarterBatteryVoltageV = 21.8 }
            };
            renderer.Render(canvas, warnBattSnap, _ => { });
            var genBattTb = EnumerateVisuals(canvas).OfType<TextBlock>()
                .FirstOrDefault(tb => tb.Inlines.Count == 3 && tb.Inlines.FirstInline is System.Windows.Documents.Run r && r.Text == "21.8 V");
            Assert.NotNull(genBattTb);
            var runs = genBattTb!.Inlines.Cast<System.Windows.Documents.Run>().ToList();
            Assert.Equal(amber, ((SolidColorBrush)runs[0].Foreground).Color);
            Assert.Equal(" | ", runs[1].Text);
            Assert.Equal("480 V", runs[2].Text);
            Assert.Equal(amber, ((SolidColorBrush)runs[2].Foreground).Color);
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
