using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Debug;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Rendering;

/// <summary>
/// Discrete vector SCADA mimic-board renderer for the Plant &amp; Grid Diagram tab.
/// Visualizes wind turbines, MV collector feeders, BESS/PCS, switchyard/substation,
/// auxiliary black-start bus, POI tie-in, and connected homes &amp; factories with live lighting states.
/// </summary>
public sealed class PlantGridDiagramRenderer
{
    private static readonly Brush PanelFill = Freeze(Color.FromRgb(18, 27, 38));
    private static readonly Brush PanelBorder = Freeze(Color.FromRgb(42, 60, 82));
    private static readonly Brush AccentTeal = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush AccentBlue = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush AccentAmber = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush AccentRed = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush MutedText = Freeze(Color.FromRgb(148, 163, 184));
    private static readonly Brush DarkLine = Freeze(Color.FromRgb(51, 65, 85));
    private static readonly Brush BuildingWall = Freeze(Color.FromRgb(36, 49, 66));
    private static readonly Brush BuildingRoof = Freeze(Color.FromRgb(56, 74, 96));
    private static readonly Brush FactoryWall = Freeze(Color.FromRgb(30, 41, 56));
    private static readonly Brush WindowLitBright = Freeze(Color.FromRgb(253, 224, 71));
    private static readonly Brush WindowLitWarm = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush WindowDimFlicker = Freeze(Color.FromRgb(113, 86, 20));
    private static readonly Brush WindowDark = Freeze(Color.FromRgb(15, 23, 34));

    private double _rotorAngleDeg;
    private double _flowDashOffset;
    private int _flickerFrame;

    public void AdvanceAnimation(ScadaSnapshot snapshot)
    {
        double avgWind = snapshot.WeatherSite.FreeStreamWindSpeedMps;
        _rotorAngleDeg = (_rotorAngleDeg + Math.Clamp(avgWind * 0.9, 2.0, 18.0)) % 360.0;
        _flowDashOffset = (_flowDashOffset - 1.2 + 24.0) % 24.0;
        _flickerFrame = (_flickerFrame + 1) % 64;
    }

    public void Render(
        Canvas canvas,
        ScadaSnapshot snapshot,
        string selectedTurbineId,
        Action<string> onSelectTurbine)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 120 || h < 120) return;

        canvas.Children.Clear();

        var gridAssessment = ConsumerGridPowerEvaluator.Evaluate(snapshot);
        var elecAssets = snapshot.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets();
        bool subLoto = elecAssets.Any(a => a.AssetId == "SUB-001" && a.LotoLocked);
        bool subOpen = elecAssets.Any(a => a.AssetId == "SUB-001" && !a.BreakerClosed);
        bool bessLoto = elecAssets.Any(a => a.AssetId == "BES-001" && a.LotoLocked);
        bool feederALoto = elecAssets.Any(a => a.AssetId == "FDR-001" && a.LotoLocked);
        bool feederBLoto = elecAssets.Any(a => a.AssetId == "FDR-002" && a.LotoLocked);

        bool poiEnergized = gridAssessment.VisualState != ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE && !subOpen;
        bool breakerClosed = snapshot.PlantBessGrid.PlantPosture != PlantPosture.EMERGENCY_PLANT_TRIP && !subOpen;

        // Column X anchors scaled proportionally to canvas width.
        double leftColX = 14;
        double leftColW = Math.Max(155, w * 0.27);
        double midColX = leftColX + leftColW + Math.Max(22, w * 0.045);
        double midColW = Math.Max(155, w * 0.27);
        double rightColX = midColX + midColW + Math.Max(26, w * 0.055);
        double rightColW = Math.Max(165, w - rightColX - 14);

        double topY = 12;
        double usableH = Math.Max(140, h - 24);

        // ============================================================
        // 1. LEFT ZONE: WIND TURBINE GENERATION ARRAY
        // ============================================================
        var turbineBox = CreateZoneBox(leftColX, topY, leftColW, usableH, "WIND TURBINE ARRAY", "WP-DIAG-TURBINE-GROUP", "WindPark Turbine Generation Array (Click any turbine to inspect)");
        canvas.Children.Add(turbineBox);

        var turbines = snapshot.TurbineFleet.Turbines;
        int cols = turbines.Count <= 12 ? 2 : (turbines.Count <= 28 ? 4 : 6);
        int rows = Math.Max(1, (int)Math.Ceiling(turbines.Count / (double)cols));
        double cellW = (leftColW - 16) / cols;
        double cellH = (usableH - 32) / rows;

        for (int i = 0; i < turbines.Count; i++)
        {
            var t = turbines[i];
            int r = i / cols;
            int c = i % cols;
            double cx = leftColX + 8 + (c * cellW) + (cellW * 0.5);
            double cy = topY + 26 + (r * cellH) + (cellH * 0.44);
            bool spinning = t.ActivePowerMw > 0.05;
            bool isSelected = t.TurbineId == selectedTurbineId;

            DrawMiniTurbine(canvas, t, cx, cy, Math.Min(cellW, cellH) * 0.34, spinning, isSelected, onSelectTurbine);
        }

        // ============================================================
        // 2. CENTER ZONE: SWITCHYARD/SUBSTATION, BESS/PCS & AUX BUS
        // ============================================================
        double switchH = usableH * 0.42;
        double bessY = topY + switchH + 10;
        double bessH = usableH * 0.30;
        double auxY = bessY + bessH + 10;
        double auxH = Math.Max(42, topY + usableH - auxY);

        // Switchyard / Main Step-Up Substation Box (grey background when in Electrical LOTO)
        var switchBox = CreateZoneBox(
            midColX, topY, midColW, switchH,
            subLoto ? "SWITCHYARD & SUBSTATION [LOTO]" : "SWITCHYARD & SUBSTATION",
            "WP-DIAG-SWITCHYARD",
            $"Main Step-Up Substation (34.5kV -> 138kV) | Emergency: {(snapshot.PlantBessGrid.PlantEmergencyActive ? "ACTIVE" : "CLEAR")} | Breaker: {(breakerClosed ? "CLOSED" : "OPEN")} | LOTO: {(subLoto ? "ENGAGED" : "CLEAR")}");
        if (subLoto)
        {
            switchBox.Background = Freeze(Color.FromRgb(64, 72, 84));
            switchBox.BorderBrush = Freeze(Color.FromRgb(156, 163, 175));
        }
        canvas.Children.Add(switchBox);

        double xfCx = midColX + (midColW * 0.36);
        double xfCy = topY + (switchH * 0.54);
        double xfR = Math.Min(16.0, switchH * 0.16);

        // Two overlapping transformer coils (classic electrical single-line symbol)
        DrawCircle(canvas, xfCx - (xfR * 0.55), xfCy, xfR, Brushes.Transparent, AccentBlue, 2.0);
        DrawCircle(canvas, xfCx + (xfR * 0.55), xfCy, xfR, Brushes.Transparent, AccentTeal, 2.0);

        // HV Circuit Breaker symbol
        double brkX = midColX + (midColW * 0.72);
        double brkY = xfCy;
        var breakerRect = new Rectangle
        {
            Width = 18,
            Height = 18,
            Fill = breakerClosed ? AccentTeal : Brushes.Transparent,
            Stroke = breakerClosed ? AccentTeal : AccentRed,
            StrokeThickness = 2.2
        };
        DebugTag.ApplyDynamicTooltip(
            breakerRect,
            "WP-DIAG-HV-BREAKER",
            $"Main POI HV Circuit Breaker: {(breakerClosed ? "CLOSED (Energized)" : "OPEN (Tripped)")}",
            showPlayerTipWhenNormal: true);
        Canvas.SetLeft(breakerRect, brkX - 9);
        Canvas.SetTop(breakerRect, brkY - 9);
        canvas.Children.Add(breakerRect);

        // Bus bar link between transformer and breaker
        canvas.Children.Add(new Line
        {
            X1 = xfCx + (xfR * 1.55),
            Y1 = xfCy,
            X2 = brkX - 9,
            Y2 = brkY,
            Stroke = breakerClosed ? AccentTeal : AccentRed,
            StrokeThickness = 2.0,
            IsHitTestVisible = false
        });

        AddCenteredLabel(canvas, "34.5kV→138kV", xfCx, xfCy + xfR + 4, 9.5, MutedText);
        AddCenteredLabel(canvas, breakerClosed ? "HV CB: CLOSED" : "HV CB: OPEN", brkX, brkY + 13, 9.5, breakerClosed ? AccentTeal : AccentRed);

        // BESS & PCS Box (grey background when in Electrical LOTO)
        var bessBox = CreateZoneBox(
            midColX, bessY, midColW, bessH,
            bessLoto ? "BESS STORAGE & PCS [LOTO]" : "BESS STORAGE & PCS",
            "WP-DIAG-BESS",
            $"LFP Battery Energy Storage | SoC: {snapshot.PlantBessGrid.BessSocPct:F1}% | SoH: {snapshot.PlantBessGrid.BessSohPct:F1}% | Mode: {snapshot.PlantBessGrid.BessPcsMode} | LOTO: {(bessLoto ? "ENGAGED" : "CLEAR")}");
        if (bessLoto)
        {
            bessBox.Background = Freeze(Color.FromRgb(64, 72, 84));
            bessBox.BorderBrush = Freeze(Color.FromRgb(156, 163, 175));
        }
        canvas.Children.Add(bessBox);

        double barX = midColX + 12;
        double barY = bessY + 26;
        double barW = Math.Max(40, midColW - 24);
        double barH = Math.Min(18, Math.Max(11, bessH * 0.28));

        var socTrack = new Rectangle { Width = barW, Height = barH, Fill = WindowDark, Stroke = PanelBorder, StrokeThickness = 1, RadiusX = 2, RadiusY = 2 };
        Canvas.SetLeft(socTrack, barX);
        Canvas.SetTop(socTrack, barY);
        canvas.Children.Add(socTrack);

        double socFrac = Math.Clamp(snapshot.PlantBessGrid.BessSocPct / 100.0, 0.0, 1.0);
        var socFill = new Rectangle
        {
            Width = Math.Max(2, (barW - 2) * socFrac),
            Height = Math.Max(2, barH - 2),
            Fill = socFrac < 0.2 ? AccentRed : (socFrac < 0.4 ? AccentAmber : AccentTeal),
            RadiusX = 2,
            RadiusY = 2
        };
        Canvas.SetLeft(socFill, barX + 1);
        Canvas.SetTop(socFill, barY + 1);
        canvas.Children.Add(socFill);

        AddLeftLabel(canvas, $"SoC {snapshot.PlantBessGrid.BessSocPct:F0}%  •  SoH {snapshot.PlantBessGrid.BessSohPct:F1}%", barX, barY + barH + 3, 10, Brushes.White);
        if (bessH >= 64)
        {
            AddLeftLabel(canvas, $"PCS: {snapshot.PlantBessGrid.BessPcsMode}", barX, barY + barH + 17, 9.5, MutedText);
        }

        // Auxiliary / Black-Start Bus Box
        canvas.Children.Add(CreateZoneBox(
            midColX, auxY, midColW, auxH,
            "AUX / BLACK-START BUS",
            "WP-DIAG-AUX-BUS",
            $"Station Auxiliary Power Source: {snapshot.PlantBessGrid.AuxBusSource}"));
        AddLeftLabel(canvas, $"{snapshot.PlantBessGrid.AuxBusSource}", midColX + 10, auxY + 22, 10, AccentBlue);

        // ============================================================
        // 3. POWER FLOW INTERCONNECT LINES (Turbines -> Switchyard <-> BESS -> Grid)
        // ============================================================
        var activeFeeders = elecAssets
            .Where(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static a => a.AssetId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (activeFeeders.Count == 0)
        {
            activeFeeders = [new ElectricalAssetState("FDR-001", "MV Feeder A", "34.5 kV AC", "FDR-001")];
        }

        bool anyGen = snapshot.PlantKpis.TotalOutputMw > 0.05;
        Brush mvBrush = gridAssessment.VisualState == ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE
            ? AccentRed
            : (gridAssessment.VisualState == ConsumerPowerVisualState.DEGRADED_FLICKERING ? AccentAmber : AccentBlue);
        Brush lotoGreyLine = Freeze(Color.FromRgb(156, 163, 175));

        double firstFeederY = topY + (switchH * 0.25);
        for (int fi = 0; fi < activeFeeders.Count; fi++)
        {
            var fdr = activeFeeders[fi];
            double frac = activeFeeders.Count == 1 ? 0.5 : 0.22 + (0.62 * fi / (activeFeeders.Count - 1.0));
            double fy = topY + (switchH * frac);
            if (fi == 0) firstFeederY = fy;
            bool fdrOpenOrLoto = fdr.LotoLocked || !fdr.BreakerClosed;
            Brush fdrLineBrush = fdr.LotoLocked ? lotoGreyLine : (!fdr.BreakerClosed ? AccentRed : mvBrush);
            DrawFlowLine(
                canvas,
                leftColX + leftColW,
                fy,
                midColX,
                fy,
                fdrLineBrush,
                anyGen && !fdrOpenOrLoto,
                $"WP-DIAG-{fdr.AssetId}",
                fdr.LotoLocked
                    ? $"{fdr.DisplayName}: ELECTRICAL LOTO"
                    : (!fdr.BreakerClosed ? $"{fdr.DisplayName}: BREAKER OPEN" : fdr.DisplayName));
        }
        AddCenteredLabel(canvas, $"MV 34.5kV ({activeFeeders.Count})", (leftColX + leftColW + midColX) * 0.5, Math.Max(topY + 2, firstFeederY - 14), 9, MutedText);

        // Bidirectional BESS <-> Switchyard vertical link (animated downward when importing grid power to charge BESS)
        double bessLinkX = midColX + (midColW * 0.5);
        double poiImportMw = snapshot.PlantBessGrid.PoiImportMw;
        if (poiImportMw > 0.05 && !bessLoto)
        {
            DrawFlowLine(canvas, bessLinkX, topY + switchH, bessLinkX, bessY, AccentBlue, true, "WP-DIAG-BESS-IMPORT", $"Grid-to-BESS Arbitrage Charging: {poiImportMw:F2} MW imported at ${snapshot.PlantBessGrid.SpotPriceUsdPerMwh:F2}/MWh");
        }
        else
        {
            canvas.Children.Add(new Line
            {
                X1 = bessLinkX,
                Y1 = topY + switchH,
                X2 = bessLinkX,
                Y2 = bessY,
                Stroke = AccentTeal,
                StrokeThickness = 2.0,
                StrokeDashArray = [3, 2],
                IsHitTestVisible = false
            });
        }

        // POI Transmission Tie-In (Switchyard -> Consumers Grid, or reverse-flow Grid -> Switchyard when importing to BESS)
        double poiY = topY + (switchH * 0.54);
        Brush poiBrush = gridAssessment.VisualState switch
        {
            ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE => AccentRed,
            ConsumerPowerVisualState.DEGRADED_FLICKERING => AccentAmber,
            _ => AccentTeal
        };
        if (poiImportMw > 0.05 && !subOpen && !snapshot.PlantBessGrid.UtilityBlackoutActive)
        {
            DrawFlowLine(canvas, rightColX, poiY, midColX + midColW, poiY, AccentBlue, true, "WP-DIAG-POI-LINE", $"POI Reverse Grid Import to BESS: {poiImportMw:F2} MW @ ${snapshot.PlantBessGrid.SpotPriceUsdPerMwh:F2}/MWh Spot");
            AddCenteredLabel(canvas, $"← IMP {poiImportMw:F1} MW", (midColX + midColW + rightColX) * 0.5, poiY - 16, 10, AccentBlue);
        }
        else
        {
            DrawFlowLine(canvas, midColX + midColW, poiY, rightColX, poiY, poiBrush, poiEnergized, "WP-DIAG-POI-LINE", $"POI Transmission Tie-In: {snapshot.PlantKpis.TotalOutputMw:F2} MW / Demand {snapshot.PlantBessGrid.GridDemandMw:F1} MW ({gridAssessment.StatusLabel})");
            AddCenteredLabel(canvas, $"{snapshot.PlantKpis.TotalOutputMw:F1} MW", (midColX + midColW + rightColX) * 0.5, poiY - 16, 10, poiBrush);
        }

        // BL-047: External Utility Grid supplemental feed indicator feeding consumers whenever Wind+BESS < Demand.
        double extFeedMw = snapshot.PlantBessGrid.ExternalGridFeedMw;
        if (extFeedMw > 0.05 && !snapshot.PlantBessGrid.UtilityBlackoutActive)
        {
            double extY = topY + (switchH * 0.86);
            DrawFlowLine(canvas, midColX + midColW, extY, rightColX, extY, AccentBlue, true, "WP-DIAG-EXT-GRID-LINE", $"External Utility Grid Feed: +{extFeedMw:F1} MW supplemental power (non-plant revenue)");
            AddCenteredLabel(canvas, $"Ext +{extFeedMw:F1} MW", (midColX + midColW + rightColX) * 0.5, extY - 14, 9, AccentBlue);
        }

        // ============================================================
        // 4. RIGHT ZONE: CONNECTED CONSUMERS (HOMES & FACTORIES)
        // ============================================================
        int mins = Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439);
        string clockText = $"Day {snapshot.WeatherSite.DayNumber} {mins / 60:D2}:{mins % 60:D2}";
        canvas.Children.Add(CreateZoneBox(
            rightColX, topY, rightColW, usableH,
            $"GRID CONSUMERS ({snapshot.PlantBessGrid.GridDemandMw:F1} MW)",
            "WP-DIAG-CONSUMERS",
            $"Connected Community & Industrial Loads ({clockText}) | Demand: {snapshot.PlantBessGrid.GridDemandMw:F1} MW | Export: {snapshot.PlantKpis.TotalOutputMw:F2} MW | Spot: ${snapshot.PlantBessGrid.SpotPriceUsdPerMwh:F0}/MWh | {gridAssessment.StatusLabel}: {gridAssessment.ReasonSummary}"));

        // Status pill at top of consumer box
        double pillX = rightColX + 10;
        double pillY = topY + 24;
        double pillW = rightColW - 20;
        var statusPill = new Border
        {
            Width = pillW,
            Background = gridAssessment.VisualState switch
            {
                ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE => Freeze(Color.FromRgb(127, 29, 29)),
                ConsumerPowerVisualState.DEGRADED_FLICKERING => Freeze(Color.FromRgb(66, 48, 12)),
                _ => Freeze(Color.FromRgb(15, 58, 56))
            },
            BorderBrush = poiBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 3, 6, 3),
            Child = new TextBlock
            {
                Text = gridAssessment.StatusLabel,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = gridAssessment.VisualState == ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE ? Brushes.White : poiBrush,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        DebugTag.ApplyDynamicTooltip(
            statusPill,
            "WP-DIAG-CONSUMER-STATUS",
            $"{gridAssessment.StatusLabel}: {gridAssessment.ReasonSummary}",
            showPlayerTipWhenNormal: true);
        Canvas.SetLeft(statusPill, pillX);
        Canvas.SetTop(statusPill, pillY);
        canvas.Children.Add(statusPill);

        // Vertical local distribution spine inside the consumer zone
        double distSpineX = rightColX + 16;
        double homesRowY = pillY + 34;
        double homesRowH = (usableH - 64) * 0.48;
        double factoryRowY = homesRowY + homesRowH + 8;
        double factoryRowH = Math.Max(52, (topY + usableH) - factoryRowY - 8);

        canvas.Children.Add(new Line
        {
            X1 = rightColX,
            Y1 = poiY,
            X2 = distSpineX,
            Y2 = poiY,
            Stroke = poiBrush,
            StrokeThickness = 2.0,
            IsHitTestVisible = false
        });
        canvas.Children.Add(new Line
        {
            X1 = distSpineX,
            Y1 = homesRowY + (homesRowH * 0.5),
            X2 = distSpineX,
            Y2 = factoryRowY + (factoryRowH * 0.5),
            Stroke = poiBrush,
            StrokeThickness = 1.8,
            IsHitTestVisible = false
        });

        // Draw 3 Residential Houses with lit / flickering / dark windows
        double bldgStartX = distSpineX + 10;
        double bldgAreaW = Math.Max(120, rightColW - 34);
        double houseSlotW = bldgAreaW / 3.0;
        for (int i = 0; i < 3; i++)
        {
            double hx = bldgStartX + (i * houseSlotW) + 4;
            double hw = Math.Max(34, houseSlotW - 8);
            double hh = Math.Min(54, homesRowH - 12);
            double hy = homesRowY + Math.Max(4, (homesRowH - hh) * 0.5);
            DrawHouse(canvas, i + 1, hx, hy, hw, hh, gridAssessment.VisualState);
        }

        // Draw 2 Industrial Factories with sawtooth roofs, smokestacks, and bay lights
        double facSlotW = bldgAreaW / 2.0;
        for (int i = 0; i < 2; i++)
        {
            double fx = bldgStartX + (i * facSlotW) + 4;
            double fw = Math.Max(54, facSlotW - 10);
            double fh = Math.Min(64, factoryRowH - 10);
            double fy = factoryRowY + Math.Max(4, (factoryRowH - fh) * 0.5);
            DrawFactory(canvas, i + 1, fx, fy, fw, fh, gridAssessment.VisualState);
        }
    }

    private void DrawMiniTurbine(
        Canvas canvas,
        TurbineUnitState turbine,
        double cx,
        double cy,
        double bladeRadius,
        bool spinning,
        bool selected,
        Action<string> onSelectTurbine)
    {
        double r = Math.Clamp(bladeRadius, 12.0, 26.0);
        bool isLoto = turbine.LotoLocked || turbine.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;
        Brush statusBrush = ScadaMainViewModel.GetStateBrush(turbine.OperationalState);

        if (isLoto)
        {
            var lotoTile = new Border
            {
                Width = (r * 2.4) + 18,
                Height = (r * 2.75) + 18,
                Background = Freeze(Color.FromRgb(64, 72, 84)),
                BorderBrush = Freeze(Color.FromRgb(156, 163, 175)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(lotoTile, cx - (lotoTile.Width * 0.5));
            Canvas.SetTop(lotoTile, cy - r - 6);
            canvas.Children.Add(lotoTile);
        }

        // Tower pylon
        canvas.Children.Add(new Line
        {
            X1 = cx,
            Y1 = cy,
            X2 = cx,
            Y2 = cy + (r * 1.45),
            Stroke = selected ? Brushes.White : MutedText,
            StrokeThickness = selected ? 2.6 : 2.0,
            IsHitTestVisible = false
        });

        // 3 Rotor blades
        double baseAngle = spinning ? (_rotorAngleDeg + (turbine.TurbineId.GetHashCode() & 63)) : 30.0;
        for (int b = 0; b < 3; b++)
        {
            double rad = (baseAngle + (b * 120.0)) * (Math.PI / 180.0);
            canvas.Children.Add(new Line
            {
                X1 = cx,
                Y1 = cy,
                X2 = cx + (Math.Sin(rad) * r),
                Y2 = cy - (Math.Cos(rad) * r),
                Stroke = statusBrush,
                StrokeThickness = 2.0,
                IsHitTestVisible = false
            });
        }

        // Clickable nacelle hub hitbox
        var hub = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = statusBrush,
            Stroke = selected ? Brushes.White : Brushes.Black,
            StrokeThickness = selected ? 2.0 : 1.0,
            Cursor = Cursors.Hand
        };
        DebugTag.ApplyDynamicTooltip(
            hub,
            $"WP-DIAG-TURBINE-{turbine.TurbineId}",
            $"Turbine {turbine.TurbineId} ({(isLoto ? "LOTO LOCKED OUT" : turbine.OperationalState.ToString())}): {turbine.ActivePowerMw:F2} MW | Feeder: {turbine.FeederId}",
            showPlayerTipWhenNormal: true);

        string id = turbine.TurbineId;
        hub.MouseLeftButtonDown += (_, _) => onSelectTurbine(id);
        Canvas.SetLeft(hub, cx - 7);
        Canvas.SetTop(hub, cy - 7);
        canvas.Children.Add(hub);

        AddCenteredLabel(canvas, isLoto ? $"{turbine.TurbineId} [LOTO]" : $"{turbine.TurbineId} {turbine.ActivePowerMw:F1}MW", cx, cy + (r * 1.45) + 2, 9.5, (selected || isLoto) ? Brushes.White : MutedText);
    }

    private void DrawHouse(
        Canvas canvas,
        int index,
        double x,
        double y,
        double w,
        double h,
        ConsumerPowerVisualState powerState)
    {
        double roofH = h * 0.36;
        double bodyY = y + roofH;
        double bodyH = h - roofH;

        // Pitched roof
        var roof = new Polygon
        {
            Fill = BuildingRoof,
            Stroke = PanelBorder,
            StrokeThickness = 1,
            Points =
            [
                new Point(x - 2, bodyY),
                new Point(x + (w * 0.5), y),
                new Point(x + w + 2, bodyY)
            ]
        };
        canvas.Children.Add(roof);

        // House body
        var body = new Rectangle
        {
            Width = w,
            Height = bodyH,
            Fill = BuildingWall,
            Stroke = PanelBorder,
            StrokeThickness = 1
        };
        DebugTag.ApplyDynamicTooltip(
            body,
            $"WP-DIAG-HOUSE-{index}",
            $"Residential Load #{index}: Lights {DescribeLighting(powerState)}",
            showPlayerTipWhenNormal: true);
        Canvas.SetLeft(body, x);
        Canvas.SetTop(body, bodyY);
        canvas.Children.Add(body);

        // 2 Lit / Flickering / Dark Windows
        double winW = Math.Max(6, w * 0.24);
        double winH = Math.Max(6, bodyH * 0.36);
        double winY = bodyY + (bodyH * 0.24);

        for (int wi = 0; wi < 2; wi++)
        {
            double winX = x + (w * (wi == 0 ? 0.16 : 0.60));
            var win = new Rectangle
            {
                Width = winW,
                Height = winH,
                Fill = GetWindowBrush(powerState, seed: (index * 7) + wi),
                Stroke = DarkLine,
                StrokeThickness = 0.8,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(win, winX);
            Canvas.SetTop(win, winY);
            canvas.Children.Add(win);
        }

        AddCenteredLabel(canvas, $"Home {index}", x + (w * 0.5), y + h + 2, 9, MutedText);
    }

    private void DrawFactory(
        Canvas canvas,
        int index,
        double x,
        double y,
        double w,
        double h,
        ConsumerPowerVisualState powerState)
    {
        double roofH = h * 0.26;
        double bodyY = y + roofH;
        double bodyH = h - roofH;

        // Smokestack
        var stack = new Rectangle
        {
            Width = Math.Max(6, w * 0.12),
            Height = roofH + 6,
            Fill = BuildingRoof,
            Stroke = PanelBorder,
            StrokeThickness = 1,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(stack, x + w - stack.Width - 4);
        Canvas.SetTop(stack, y - 4);
        canvas.Children.Add(stack);

        // Sawtooth industrial roof
        var roof = new Polygon
        {
            Fill = BuildingRoof,
            Stroke = PanelBorder,
            StrokeThickness = 1,
            Points =
            [
                new Point(x, bodyY),
                new Point(x + (w * 0.25), y),
                new Point(x + (w * 0.25), bodyY),
                new Point(x + (w * 0.55), y),
                new Point(x + (w * 0.55), bodyY),
                new Point(x + (w * 0.82), y + 2),
                new Point(x + w, bodyY)
            ],
            IsHitTestVisible = false
        };
        canvas.Children.Add(roof);

        // Factory hall body
        var body = new Rectangle
        {
            Width = w,
            Height = bodyH,
            Fill = FactoryWall,
            Stroke = PanelBorder,
            StrokeThickness = 1
        };
        DebugTag.ApplyDynamicTooltip(
            body,
            $"WP-DIAG-FACTORY-{index}",
            $"Industrial Plant #{index}: Bay Lighting {DescribeLighting(powerState)}",
            showPlayerTipWhenNormal: true);
        Canvas.SetLeft(body, x);
        Canvas.SetTop(body, bodyY);
        canvas.Children.Add(body);

        // Row of 4 industrial bay lights/windows
        double bayW = Math.Max(6, (w - 18) / 4.0);
        double bayH = Math.Max(7, bodyH * 0.34);
        double bayY = bodyY + (bodyH * 0.25);

        for (int bi = 0; bi < 4; bi++)
        {
            double bayX = x + 6 + (bi * (bayW + 2));
            var bay = new Rectangle
            {
                Width = bayW,
                Height = bayH,
                Fill = GetWindowBrush(powerState, seed: 31 + (index * 11) + bi),
                Stroke = DarkLine,
                StrokeThickness = 0.8,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(bay, bayX);
            Canvas.SetTop(bay, bayY);
            canvas.Children.Add(bay);
        }

        AddCenteredLabel(canvas, $"Factory {index}", x + (w * 0.5), y + h + 2, 9, MutedText);
    }

    private Brush GetWindowBrush(ConsumerPowerVisualState state, int seed)
    {
        if (state == ConsumerPowerVisualState.NOMINAL_STEADY)
        {
            return (seed % 2 == 0) ? WindowLitBright : WindowLitWarm;
        }

        if (state == ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE)
        {
            return WindowDark;
        }

        // DEGRADED_FLICKERING: deterministic pseudo-random brownout flicker pattern per window.
        int phase = (_flickerFrame + (seed * 5)) % 12;
        return phase switch
        {
            0 or 4 or 9 => WindowDark,
            1 or 5 or 10 => WindowDimFlicker,
            _ => WindowLitWarm
        };
    }

    private static string DescribeLighting(ConsumerPowerVisualState state) => state switch
    {
        ConsumerPowerVisualState.NOMINAL_STEADY => "ON (Steady Grid Power)",
        ConsumerPowerVisualState.DEGRADED_FLICKERING => "FLICKERING (Brownout / Fault Sag)",
        _ => "OFF (Major Power Fault / Outage)"
    };

    private Border CreateZoneBox(double x, double y, double w, double h, string title, string debugId, string playerTip)
    {
        var box = new Border
        {
            Width = w,
            Height = h,
            Background = PanelFill,
            BorderBrush = PanelBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 5, 8, 5),
            Child = new TextBlock
            {
                Text = title,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = MutedText,
                VerticalAlignment = VerticalAlignment.Top
            }
        };
        DebugTag.ApplyDynamicTooltip(box, debugId, playerTip, showPlayerTipWhenNormal: true);
        Canvas.SetLeft(box, x);
        Canvas.SetTop(box, y);
        return box;
    }

    private void DrawFlowLine(
        Canvas canvas,
        double x1,
        double y1,
        double x2,
        double y2,
        Brush stroke,
        bool energized,
        string debugId,
        string playerTip)
    {
        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = stroke,
            StrokeThickness = energized ? 3.0 : 2.0,
            StrokeDashArray = energized ? [6, 4] : [2, 4],
            StrokeDashOffset = energized ? _flowDashOffset : 0.0
        };
        DebugTag.ApplyDynamicTooltip(line, debugId, playerTip, showPlayerTipWhenNormal: true);
        canvas.Children.Add(line);
    }

    private static void DrawCircle(Canvas canvas, double cx, double cy, double r, Brush fill, Brush stroke, double thickness)
    {
        var el = new Ellipse { Width = r * 2, Height = r * 2, Fill = fill, Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false };
        Canvas.SetLeft(el, cx - r);
        Canvas.SetTop(el, cy - r);
        canvas.Children.Add(el);
    }

    private static void AddCenteredLabel(Canvas canvas, string text, double cx, double y, double fontSize, Brush fg)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Consolas"),
            FontSize = fontSize,
            Foreground = fg,
            IsHitTestVisible = false
        };
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(tb, cx - (tb.DesiredSize.Width * 0.5));
        Canvas.SetTop(tb, y);
        canvas.Children.Add(tb);
    }

    private static void AddLeftLabel(Canvas canvas, string text, double x, double y, double fontSize, Brush fg)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Consolas"),
            FontSize = fontSize,
            Foreground = fg,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(tb, x);
        Canvas.SetTop(tb, y);
        canvas.Children.Add(tb);
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
