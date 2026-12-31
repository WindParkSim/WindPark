using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

public sealed partial class PlantGridDiagramRenderer
{
    private void DrawHybridFlow(
        Canvas root,
        IReadOnlyList<Point> points,
        Brush strokeBrush,
        bool active,
        double width,
        bool reverse,
        bool showChevron,
        bool unbuiltDashed = false,
        Brush? inactiveBrush = null)
    {
        if (points.Count < 2) return;

        var geom = CreatePolylineGeometry(points);

        var basePath = new Path
        {
            Data = geom,
            Stroke = active ? strokeBrush : (inactiveBrush ?? InactiveTrackBrush),
            StrokeThickness = active ? width : Math.Max(1.5, width - 0.9),
            Opacity = active ? 0.34 : (unbuiltDashed ? 0.42 : 0.72),
            StrokeDashArray = (!active && unbuiltDashed) ? [3, 4] : null,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        root.Children.Add(basePath);

        if (!active) return;

        var animTarget = _animLayer ?? root;
        var animPath = new Path
        {
            Data = geom,
            Stroke = strokeBrush,
            StrokeThickness = Math.Max(1.8, width - 0.5),
            StrokeDashArray = [HybridDashOn, HybridDashOff],
            StrokeDashOffset = ComputeSeamlessDashOffset(_flowDashPhase, HybridDashPeriod, reverse),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        animTarget.Children.Add(animPath);
        _dashFlows.Add(new AnimatedDashFlow(animPath, HybridDashPeriod, 1.0, reverse));

        var segments = new List<PolylineSegment>(points.Count - 1);
        double totalLen = 0.0;
        for (int i = 0; i < points.Count - 1; i++)
        {
            double dx = points[i + 1].X - points[i].X;
            double dy = points[i + 1].Y - points[i].Y;
            double len = Math.Sqrt((dx * dx) + (dy * dy));
            segments.Add(new PolylineSegment(points[i].X, points[i].Y, dx, dy, len, totalLen));
            totalLen += len;
        }

        int pipCount = Math.Clamp((int)Math.Round(totalLen / 58.0), 1, 5);
        var pipTransforms = new List<TranslateTransform>(pipCount);
        for (int i = 0; i < pipCount; i++)
        {
            var transform = new TranslateTransform();
            var pip = new Ellipse
            {
                Width = 4.8,
                Height = 4.8,
                Fill = WhiteBrush,
                Stroke = strokeBrush,
                StrokeThickness = 1.4,
                RenderTransform = transform
            };
            // Anchor once at (-width/2, -height/2) so RenderTransform (X, Y) maps directly to polyline coordinates with zero layout.
            Canvas.SetLeft(pip, -2.4);
            Canvas.SetTop(pip, -2.4);
            animTarget.Children.Add(pip);
            pipTransforms.Add(transform);
        }
        _pipFlows.Add(new AnimatedPipFlow(pipTransforms, segments, totalLen, 1.0, reverse));

        if (showChevron)
        {
            int midIdx = (points.Count - 1) / 2;
            var a = points[midIdx];
            var b = points[midIdx + 1];
            double mx = (a.X + b.X) * 0.5;
            double my = (a.Y + b.Y) * 0.5;
            double angDeg = Math.Atan2(b.Y - a.Y, b.X - a.X) * (180.0 / Math.PI);
            if (reverse) angDeg += 180.0;

            var chevron = new Polygon
            {
                Points = [new Point(-3.8, -3.0), new Point(4.2, 0.0), new Point(-3.8, 3.0)],
                Fill = strokeBrush,
                RenderTransform = new RotateTransform(angDeg)
            };
            Canvas.SetLeft(chevron, mx);
            Canvas.SetTop(chevron, my);
            root.Children.Add(chevron);
        }
    }

    /// <summary>
    /// Draws a single Locked Hybrid breaker legend glyph (ISA-101 semantic colors + Switchyard One-Line
    /// internal markings) reusing the exact theme palette and geometry rendered on the mimic wallboard.
    /// </summary>
    public static void DrawLegendBreakerGlyph(Canvas host, MimicSwitchKind kind)
    {
        ArgumentNullException.ThrowIfNull(host);
        host.Children.Clear();
        double w = double.IsNaN(host.Width) || host.Width <= 0 ? 12.0 : host.Width;
        double h = double.IsNaN(host.Height) || host.Height <= 0 ? 12.0 : host.Height;
        DrawBreakerSymbol(host, w * 0.5, h * 0.5, kind, size: 10.5, isVertical: false, flowColor: TealBrush);
    }

    private static void DrawBreakerSymbol(
        Canvas target,
        double cx,
        double cy,
        MimicSwitchKind kind,
        double size,
        bool isVertical,
        Brush flowColor)
    {
        if (kind == MimicSwitchKind.UNBUILT) return;
        double half = size * 0.5;
        double x = cx - half;
        double y = cy - half;

        switch (kind)
        {
            case MimicSwitchKind.FLOW:
            {
                AddRect(target, x, y, size, size, 1.5, RecessedBrush, ClosedQuietStrokeBrush, 1.1);
                var bar = new Line
                {
                    Stroke = flowColor,
                    StrokeThickness = 2.0,
                    StrokeStartLineCap = PenLineCap.Flat,
                    StrokeEndLineCap = PenLineCap.Flat
                };
                if (isVertical)
                {
                    bar.X1 = cx;
                    bar.Y1 = y + 2.1;
                    bar.X2 = cx;
                    bar.Y2 = y + size - 2.1;
                }
                else
                {
                    bar.X1 = x + 2.1;
                    bar.Y1 = cy;
                    bar.X2 = x + size - 2.1;
                    bar.Y2 = cy;
                }
                target.Children.Add(bar);
                break;
            }
            case MimicSwitchKind.IDLE_CLOSED:
            {
                AddRect(target, x, y, size, size, 1.5, RecessedBrush, BorderNominalBrush, 1.1);
                var bar = new Line
                {
                    Stroke = ClosedQuietStrokeBrush,
                    StrokeThickness = 2.0,
                    StrokeStartLineCap = PenLineCap.Flat,
                    StrokeEndLineCap = PenLineCap.Flat
                };
                if (isVertical)
                {
                    bar.X1 = cx;
                    bar.Y1 = y + 2.1;
                    bar.X2 = cx;
                    bar.Y2 = y + size - 2.1;
                }
                else
                {
                    bar.X1 = x + 2.1;
                    bar.Y1 = cy;
                    bar.X2 = x + size - 2.1;
                    bar.Y2 = cy;
                }
                target.Children.Add(bar);
                break;
            }
            case MimicSwitchKind.OPEN:
            {
                AddRect(target, x, y, size, size, 1.5, BgBrush, AmberBrush, 1.6);
                target.Children.Add(new Line
                {
                    X1 = cx - (half * 0.48),
                    Y1 = cy + (half * 0.48),
                    X2 = cx + (half * 0.48),
                    Y2 = cy - (half * 0.48),
                    Stroke = AmberBrush,
                    StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
                break;
            }
            case MimicSwitchKind.FAULT:
            {
                AddRect(target, x, y, size, size, 1.5, RedDimBrush, RedBrush, 1.6);
                target.Children.Add(new Line { X1 = x + 2.2, Y1 = y + size - 2.2, X2 = x + size - 2.2, Y2 = y + 2.2, Stroke = RedBrush, StrokeThickness = 1.6 });
                target.Children.Add(new Line { X1 = x + 2.2, Y1 = y + 2.2, X2 = x + size - 2.2, Y2 = y + size - 2.2, Stroke = RedBrush, StrokeThickness = 1.6 });
                break;
            }
            case MimicSwitchKind.LOTO:
            {
                var themePal = ScadaThemeManager.CurrentPalette;
                AddRect(target, x, y, size, size, 1.5, themePal.LotoZebraBrush, themePal.LotoBadgeBg, 1.6);
                target.Children.Add(new Line
                {
                    X1 = cx - (half * 0.48),
                    Y1 = cy + (half * 0.48),
                    X2 = cx + (half * 0.48),
                    Y2 = cy - (half * 0.48),
                    Stroke = themePal.LotoBadgeFg,
                    StrokeThickness = 1.9,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
                double badgeSize = Math.Clamp(size * 0.78, 8.5, 11.0);
                var padlock = LotoVisualHelper.CreatePadlockBadge(badgeSize, themePal);
                Canvas.SetLeft(padlock, x + size - (badgeSize * 0.65));
                Canvas.SetTop(padlock, y - (badgeSize * 0.35));
                target.Children.Add(padlock);
                break;
            }
            case MimicSwitchKind.COMMS_LOSS:
            {
                AddRect(target, x, y, size, size, 1.5, AmberDimBrush, AmberBrush, 1.4, CommsBreakerDash);
                AddCenteredText(target, cx, cy - (size * 0.44), "?", Math.Max(6.8, size * 0.68), AmberBrush, FontWeights.Bold);
                break;
            }
        }
    }

    private void DrawTurbineIcon(
        Canvas root,
        double cx,
        double cy,
        double r,
        MimicTurbineSlot slot,
        string unitKey,
        bool isOffshore,
        double defaultPhaseDeg)
    {
        var st = slot.VisualState;
        double tileW = (r + 2.8) * 2.0;
        double tileH = (r * 2.55) + 3.6;
        double tileX = cx - (tileW * 0.5);
        double tileY = cy - r - 2.0;

        if (st == MimicTurbineVisualState.LOTO)
        {
            var themePal = ScadaThemeManager.CurrentPalette;
            var lotoTile = new Rectangle
            {
                Width = tileW,
                Height = tileH,
                RadiusX = 2.5,
                RadiusY = 2.5,
                Fill = themePal.LotoZebraBrush,
                Stroke = themePal.LotoBadgeBg,
                StrokeThickness = 1.3,
                Opacity = 0.90,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(lotoTile, tileX);
            Canvas.SetTop(lotoTile, tileY);
            root.Children.Add(lotoTile);
        }
        else if (st is MimicTurbineVisualState.CONSTRUCTION_LOTO or MimicTurbineVisualState.CONSTRUCTION_NO_LOTO)
        {
            DrawConstructionFrame(root, tileX, tileY, tileW, tileH, 2.5, st == MimicTurbineVisualState.CONSTRUCTION_LOTO, 2.0);
        }
        else if (st == MimicTurbineVisualState.COMMS_TIMEOUT)
        {
            AddRect(root, tileX, tileY, tileW, tileH, 2.5, AmberTintBrush, AmberBrush, 1.0, [3, 2]);
        }
        else if (st is MimicTurbineVisualState.ACTIVE_NACELLE_FIRE or MimicTurbineVisualState.CATASTROPHIC_FAILURE)
        {
            Brush haloBrush = st == MimicTurbineVisualState.ACTIVE_NACELLE_FIRE ? OrangeFireBrush : RedBrush;
            double hr = r + 2.8;
            var halo = new Ellipse
            {
                Width = hr * 2.0,
                Height = hr * 2.0,
                Fill = haloBrush,
                Stroke = haloBrush,
                StrokeThickness = 1.3,
                Opacity = 0.30
            };
            Canvas.SetLeft(halo, cx - hr);
            Canvas.SetTop(halo, cy - hr);
            (_animLayer ?? root).Children.Add(halo);
            _pulsingHalos.Add(halo);
        }

        Brush bladeBrush = st switch
        {
            MimicTurbineVisualState.NOMINAL => TealBrush,
            MimicTurbineVisualState.CONSTRAINED_COMMAND => SkyBrush,
            MimicTurbineVisualState.DERATED_CURTAILED => AmberBrush,
            MimicTurbineVisualState.PARKED_OFFLINE => TextDimBrush,
            MimicTurbineVisualState.LOTO => ScadaThemeManager.CurrentPalette.LotoBadgeFg,
            MimicTurbineVisualState.CONSTRUCTION_LOTO => LotoBorderBrush,
            MimicTurbineVisualState.CONSTRUCTION_NO_LOTO => HazardYellowBrush,
            MimicTurbineVisualState.COMMS_TIMEOUT => AmberBrush,
            MimicTurbineVisualState.ACTIVE_NACELLE_FIRE => OrangeFireBrush,
            _ => RedBrush
        };

        Brush towerBrush = st == MimicTurbineVisualState.LOTO
            ? ScadaThemeManager.CurrentPalette.LotoBadgeFg
            : (st == MimicTurbineVisualState.CONSTRUCTION_LOTO
                ? LotoBorderBrush
                : (st is MimicTurbineVisualState.FAULT_TRIP or MimicTurbineVisualState.CATASTROPHIC_FAILURE or MimicTurbineVisualState.ACTIVE_NACELLE_FIRE
                    ? TowerFaultBrush
                    : TowerNominalBrush));

        double baseY = cy + (r * 1.42);
        root.Children.Add(new Line
        {
            X1 = cx, Y1 = cy, X2 = cx, Y2 = baseY,
            Stroke = towerBrush,
            StrokeThickness = Math.Max(1.3, r * 0.16),
            StrokeDashArray = st == MimicTurbineVisualState.CONSTRUCTION_NO_LOTO ? [2, 2] : null,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });

        root.Children.Add(new Line
        {
            X1 = cx - (r * (isOffshore ? 0.55 : 0.42)),
            Y1 = baseY,
            X2 = cx + (r * (isOffshore ? 0.55 : 0.42)),
            Y2 = baseY,
            Stroke = isOffshore ? SkyBrush : towerBrush,
            StrokeThickness = isOffshore ? 1.0 : 1.1,
            Opacity = isOffshore ? 0.7 : 1.0
        });

        double startAngle = _rotorAnglesByUnitId.TryGetValue(unitKey, out double savedDeg)
            ? savedDeg
            : (30.0 + defaultPhaseDeg) % 360.0;
        bool isSpinning = slot.RotorSpeedMultiplier > 0.01;
        var rotTransform = new RotateTransform(startAngle);
        double bladeW = Math.Max(1.35, r * 0.17);
        var rotorPath = new Path
        {
            Data = GetOrCreateRotorBladesGeometry(r, st == MimicTurbineVisualState.CATASTROPHIC_FAILURE),
            Stroke = bladeBrush,
            StrokeThickness = bladeW,
            StrokeDashArray = st == MimicTurbineVisualState.CONSTRUCTION_NO_LOTO ? [2, 2] : null,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = rotTransform
        };
        Canvas.SetLeft(rotorPath, cx);
        Canvas.SetTop(rotorPath, cy);

        var rotorTarget = isSpinning ? (_animLayer ?? root) : root;
        rotorTarget.Children.Add(rotorPath);

        if (isSpinning)
        {
            _rotors.Add(new AnimatedRotor(unitKey, rotTransform, slot.RotorSpeedMultiplier));
        }

        if (st == MimicTurbineVisualState.LOTO)
        {
            double badgeSize = Math.Clamp(r * 0.95, 9.0, 12.0);
            var padlock = LotoVisualHelper.CreatePadlockBadge(badgeSize, ScadaThemeManager.CurrentPalette);
            Canvas.SetLeft(padlock, tileX + tileW - badgeSize + 1.5);
            Canvas.SetTop(padlock, tileY - 1.5);
            root.Children.Add(padlock);
        }
        else if (st == MimicTurbineVisualState.PARKED_OFFLINE)
        {
            double hr = Math.Max(2.0, r * 0.24);
            var hub = new Ellipse { Width = hr * 2, Height = hr * 2, Fill = RecessedBrush, Stroke = TextDimBrush, StrokeThickness = 1.2 };
            Canvas.SetLeft(hub, cx - hr);
            Canvas.SetTop(hub, cy - hr);
            root.Children.Add(hub);
        }
        else if (st == MimicTurbineVisualState.COMMS_TIMEOUT)
        {
            double hr = Math.Max(4.2, r * 0.48);
            var hub = new Ellipse { Width = hr * 2, Height = hr * 2, Fill = RecessedBrush, Stroke = AmberBrush, StrokeThickness = 1.1 };
            Canvas.SetLeft(hub, cx - hr);
            Canvas.SetTop(hub, cy - hr);
            root.Children.Add(hub);
            AddCenteredText(root, cx, cy - (hr * 0.95), "?", Math.Max(7.0, r * 0.76), AmberBrush, FontWeights.Bold);
        }
        else if (st == MimicTurbineVisualState.ACTIVE_NACELLE_FIRE)
        {
            var flame = new Polygon
            {
                Points =
                [
                    new Point(cx, cy - (r * 0.65)),
                    new Point(cx + (r * 0.48), cy + (r * 0.35)),
                    new Point(cx - (r * 0.48), cy + (r * 0.35))
                ],
                Fill = OrangeFireBrush,
                Stroke = HazardYellowBrush,
                StrokeThickness = 0.9
            };
            root.Children.Add(flame);
        }
        else
        {
            double hr = Math.Max(1.5, r * 0.22);
            var hub = new Ellipse { Width = hr * 2, Height = hr * 2, Fill = bladeBrush, Stroke = BgBrush, StrokeThickness = 0.6 };
            Canvas.SetLeft(hub, cx - hr);
            Canvas.SetTop(hub, cy - hr);
            rotorTarget.Children.Add(hub);
        }
    }

    private static void DrawSimplifiedPushPullBar(Canvas root, double x, double y, double w, double h, PowerBalanceMetrics metrics)
    {
        AddRect(root, x, y, w, h, 3, CardNestedBrush, metrics.IsBlackout ? RedBrush : null, metrics.IsBlackout ? 1.0 : 0.0);
        if (metrics.IsBlackout) return;

        double matchedW = Math.Round(metrics.MatchedRatio * w);
        Brush genFill = TealBrush;
        if (matchedW > 1.0)
        {
            var matched = AddRect(root, x, y, matchedW, h, 3, genFill, null, 0);
            matched.Opacity = 0.86;
        }

        double supplyX = Math.Round(metrics.SupplyRatio * w);
        double demandX = Math.Round(metrics.DemandRatio * w);
        double gapLeft = Math.Min(supplyX, demandX);
        double gapW = Math.Abs(supplyX - demandX);
        if (gapW > 1.5)
        {
            Brush gapFill;
            Brush gapStroke;
            switch (metrics.ZoneKind)
            {
                case PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS:
                    gapFill = RedZebraBrush;
                    gapStroke = RedBrush;
                    break;
                case PowerBalanceZoneKind.SURPLUS_PROFITABLE:
                    gapFill = TealSoftBrush;
                    gapStroke = TealEdgeBrush;
                    break;
                default:
                    gapFill = BlueZebraBrush;
                    gapStroke = SkyEdgeBrush;
                    break;
            }
            AddRect(root, x + gapLeft, y, gapW, h, 2, gapFill, gapStroke, 1.0);
        }
    }

    private void DrawConsumerBuildings(Canvas root, double x, double y, double w, double h, ConsumerPowerVisualState cState)
    {
        double houseRowH = h * 0.46;
        double facRowY = y + houseRowH + 6.0;
        double facRowH = h - houseRowH - 6.0;

        double houseW = Math.Min(48.0, (w - 18.0) / 3.0);
        double houseGap = (w - (houseW * 3.0)) / 4.0;
        for (int i = 0; i < 3; i++)
        {
            double hx = x + houseGap + (i * (houseW + houseGap));
            double hy = y + 3.0;
            double hh = Math.Min(42.0, houseRowH - 6.0);
            double roofH = hh * 0.36;

            root.Children.Add(new Polygon
            {
                Points = [new Point(hx - 2, hy + roofH), new Point(hx + (houseW * 0.5), hy), new Point(hx + houseW + 2, hy + roofH)],
                Fill = BuildingRoofBrush,
                Stroke = BorderNominalBrush,
                StrokeThickness = 1.0
            });
            AddRect(root, hx, hy + roofH, houseW, hh - roofH, 1, BuildingWallBrush, BorderNominalBrush, 1.0);

            for (int wi = 0; wi < 2; wi++)
            {
                double wx = hx + (wi == 0 ? houseW * 0.16 : houseW * 0.58);
                double wy = hy + roofH + ((hh - roofH) * 0.24);
                int seed = (i * 7) + wi;
                bool isFlickering = cState != ConsumerPowerVisualState.NOMINAL_STEADY && cState != ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE;
                if (isFlickering)
                {
                    var win = AddRect(_animLayer ?? root, wx, wy, houseW * 0.26, (hh - roofH) * 0.42, 1, WindowDarkBrush, WindowStrokeBrush, 0.7);
                    _consumerWindows.Add(new ConsumerWindowVisual(win, seed, cState));
                }
                else
                {
                    Brush fill = cState == ConsumerPowerVisualState.NOMINAL_STEADY
                        ? (seed % 2 == 0 ? WindowLitBrightBrush : WindowLitWarmBrush)
                        : WindowDarkBrush;
                    AddRect(root, wx, wy, houseW * 0.26, (hh - roofH) * 0.42, 1, fill, WindowStrokeBrush, 0.7);
                }
            }
        }

        double facW = Math.Min(82.0, (w - 16.0) / 2.0);
        double facGap = (w - (facW * 2.0)) / 3.0;
        for (int i = 0; i < 2; i++)
        {
            double fx = x + facGap + (i * (facW + facGap));
            double fy = facRowY + 3.0;
            double fh = Math.Min(46.0, facRowH - 6.0);
            double roofH = fh * 0.28;

            AddRect(root, fx + facW - 9, fy - 3, 6, roofH + 4, 0, BuildingRoofBrush, BorderNominalBrush, 1.0);
            root.Children.Add(new Polygon
            {
                Points =
                [
                    new Point(fx, fy + roofH),
                    new Point(fx + (facW * 0.28), fy),
                    new Point(fx + (facW * 0.28), fy + roofH),
                    new Point(fx + (facW * 0.58), fy),
                    new Point(fx + (facW * 0.58), fy + roofH),
                    new Point(fx + (facW * 0.85), fy + 2),
                    new Point(fx + facW, fy + roofH)
                ],
                Fill = BuildingRoofBrush,
                Stroke = BorderNominalBrush,
                StrokeThickness = 1.0
            });
            AddRect(root, fx, fy + roofH, facW, fh - roofH, 1, FactoryWallBrush, BorderNominalBrush, 1.0);

            double bw = (facW - 14.0) / 4.0;
            for (int bi = 0; bi < 4; bi++)
            {
                double bx = fx + 5.0 + (bi * (bw + 1.3));
                double by = fy + roofH + ((fh - roofH) * 0.25);
                int seed = 31 + (i * 11) + bi;
                bool isFlickering = cState != ConsumerPowerVisualState.NOMINAL_STEADY && cState != ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE;
                if (isFlickering)
                {
                    var win = AddRect(_animLayer ?? root, bx, by, bw, (fh - roofH) * 0.42, 1, WindowDarkBrush, WindowStrokeBrush, 0.7);
                    _consumerWindows.Add(new ConsumerWindowVisual(win, seed, cState));
                }
                else
                {
                    Brush fill = cState == ConsumerPowerVisualState.NOMINAL_STEADY
                        ? (seed % 2 == 0 ? WindowLitBrightBrush : WindowLitWarmBrush)
                        : WindowDarkBrush;
                    AddRect(root, bx, by, bw, (fh - roofH) * 0.42, 1, fill, WindowStrokeBrush, 0.7);
                }
            }
        }

        if (_consumerWindows.Count > 0)
        {
            UpdateConsumerWindowBrushes();
        }
    }

    private void UpdateConsumerWindowBrushes()
    {
        foreach (var w in _consumerWindows)
        {
            if (w.State == ConsumerPowerVisualState.NOMINAL_STEADY)
            {
                w.Rect.Fill = (w.Seed % 2 == 0) ? WindowLitBrightBrush : WindowLitWarmBrush;
            }
            else if (w.State == ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE)
            {
                w.Rect.Fill = WindowDarkBrush;
            }
            else
            {
                int phase = (_flickerFrame + (w.Seed * 5)) % 12;
                w.Rect.Fill = phase switch
                {
                    0 or 4 or 9 => WindowDarkBrush,
                    1 or 5 or 10 => WindowDimFlickerBrush,
                    _ => WindowLitWarmBrush
                };
            }
        }
    }

    private void ApplyCurrentAnimationPositions()
    {
        foreach (var dash in _dashFlows)
        {
            dash.Path.StrokeDashOffset = ComputeSeamlessDashOffset(_flowDashPhase * dash.Speed, dash.Period, dash.Reverse);
        }

        foreach (var pf in _pipFlows)
        {
            if (pf.TotalLength <= 1e-3 || pf.PipTransforms.Count == 0) continue;
            double norm = ((_flowPipDistance * pf.Speed) % pf.TotalLength) / pf.TotalLength;
            int count = pf.PipTransforms.Count;
            for (int i = 0; i < count; i++)
            {
                double t = (norm + (i / (double)count)) % 1.0;
                if (pf.Reverse) t = (1.0 - t) % 1.0;
                var pt = InterpolatePolyline(pf.Segments, t * pf.TotalLength);
                var tr = pf.PipTransforms[i];
                tr.X = pt.X;
                tr.Y = pt.Y;
            }
        }
    }

    private static StreamGeometry GetOrCreateRotorBladesGeometry(double radius, bool brokenTopBlade)
    {
        int keyRadius = (int)Math.Round(radius * 100.0);
        return RotorGeometryCache.GetOrAdd((keyRadius, brokenTopBlade), static key =>
        {
            double r = key.RadiusHundredths / 100.0;
            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                for (int b = 0; b < 3; b++)
                {
                    double rad = (b * 120.0) * (Math.PI / 180.0);
                    double len = (key.Broken && b == 1) ? r * 0.42 : r;
                    ctx.BeginFigure(new Point(0, 0), isFilled: false, isClosed: false);
                    ctx.LineTo(new Point(Math.Sin(rad) * len, -Math.Cos(rad) * len), isStroked: true, isSmoothJoin: false);
                }
            }
            geom.Freeze();
            return geom;
        });
    }

    private static void DrawEmptyTurbineSlot(Canvas root, double cx, double cy, double cellW, double cellH)
    {
        double sw = Math.Max(12.0, cellW - 5.0);
        double sh = Math.Max(14.0, cellH - 5.0);
        AddRect(root, cx - (sw * 0.5), cy - (sh * 0.5), sw, sh, 2.5, SlotBgBrush, SlotBorderBrush, 1.0, [3, 2.5]);
        var dot = new Ellipse { Width = 2.8, Height = 2.8, Fill = SlotDotBrush };
        Canvas.SetLeft(dot, cx - 1.4);
        Canvas.SetTop(dot, cy - 1.4);
        root.Children.Add(dot);
    }

    private static void DrawConstructionFrame(Canvas root, double x, double y, double w, double h, double radius, bool requiresLoto, double strokeThickness)
    {
        double band = Math.Max(2.0, strokeThickness + 0.6);
        AddRect(root, x, y, w, h, radius, HazardStripeBrush, BorderMutedBrush, 0.8);
        double innerW = Math.Max(0.0, w - (band * 2.0));
        double innerH = Math.Max(0.0, h - (band * 2.0));
        if (innerW > 0.5 && innerH > 0.5)
        {
            double innerR = Math.Max(0.0, radius - 1.0);
            AddRect(root, x + band, y + band, innerW, innerH, innerR, requiresLoto ? LotoBgBrush : RecessedBrush, BorderMutedBrush, 0.8);
        }
    }

    private static void DrawTransformer(Canvas root, double cx, double cy, double r, bool energized, Brush? abnormalBrush)
    {
        Brush c1 = abnormalBrush ?? (energized ? SkyBrush : TextDimBrush);
        Brush c2 = abnormalBrush ?? (energized ? TealBrush : TextDimBrush);
        DrawCircleOutline(root, cx - (r * 0.55), cy, r, c1, 2.2);
        DrawCircleOutline(root, cx + (r * 0.55), cy, r, c2, 2.2);
    }

    private static void DrawAuxTile(
        Canvas root,
        double x,
        double y,
        double w,
        double h,
        string title,
        string value,
        string sub,
        bool active,
        Brush accentBrush,
        bool narrow,
        MimicConstructionOverlay constructionOverlay = MimicConstructionOverlay.NONE)
    {
        bool underConstruction = constructionOverlay != MimicConstructionOverlay.NONE;
        if (underConstruction)
        {
            DrawConstructionFrame(root, x, y, w, h, 3, constructionOverlay == MimicConstructionOverlay.LOTO_REQUIRED, 2.2);
        }
        else
        {
            AddRect(root, x, y, w, h, 3, RecessedBrush, active ? accentBrush : BorderMutedBrush, active ? 1.5 : 1.0);
        }

        AddCenteredText(root, x + (w * 0.5), y + 7, title, narrow ? 7.4 : 8.4, TextMutedBrush, FontWeights.Bold);
        AddCenteredText(root, x + (w * 0.5), y + 25, value, narrow ? 9.6 : 11.0, underConstruction ? HazardYellowBrush : (active ? accentBrush : TextPrimaryBrush), FontWeights.Bold);
        AddCenteredText(root, x + (w * 0.5), y + 45, sub, narrow ? 6.8 : 7.8, underConstruction ? HazardYellowBrush : (active ? accentBrush : TextDimBrush), (underConstruction || active) ? FontWeights.Bold : FontWeights.Normal);
    }

    private static (Brush Fg, Brush Bg) ResolveFeederBadgeBrushes(MimicFeederModel f)
    {
        if (f.ConstructionOverlay != MimicConstructionOverlay.NONE) return (HazardYellowBrush, HazardPillBgBrush);
        if (f.LotoLocked) return (LotoTextBrush, LotoPillBgBrush);
        if (f.BreakerFaulted || f.FaultTurbineCount > 0) return (RedBrush, RedDimBrush);
        if (!f.BreakerClosed || f.TimeoutTurbineCount > 0) return (AmberBrush, AmberDimBrush);
        return (f.OnlineTurbineCount > 0 ? TealBrush : TextMutedBrush, RecessedBrush);
    }

    private static BessVisualPalette ResolveBessPalette(MimicBessVisualMode mode) => mode switch
    {
        MimicBessVisualMode.UNBUILT => new(TextDimBrush, 1.2, [5, 4], RecessedBrush, RecessedBrush, TextDimBrush, TextDimBrush),
        MimicBessVisualMode.LOTO => new(LotoBorderBrush, 1.8, null, LotoBgBrush, LotoPillBgBrush, LotoTextBrush, LotoBorderBrush),
        MimicBessVisualMode.CHARGE => new(SkyBrush, 1.8, null, CardBrush, SkyDimBrush, SkyBrush, SkyBrush),
        MimicBessVisualMode.DISCHARGE => new(TealBrush, 1.8, null, CardBrush, TealDimBrush, TealBrush, TealBrush),
        MimicBessVisualMode.AUTO => new(CyanAutoBrush, 1.8, [4, 2], CardBrush, CyanAutoDimBrush, CyanAutoBrush, CyanAutoBrush),
        MimicBessVisualMode.ISLANDED => new(AmberBrush, 1.8, null, CardBrush, AmberDimBrush, AmberBrush, AmberBrush),
        MimicBessVisualMode.BLACKOUT_FAULT => new(RedBrush, 1.8, null, CardBrush, RedDimBrush, RedBrush, RedBrush),
        _ => new(BorderNominalBrush, 1.2, null, CardBrush, RecessedBrush, TextMutedBrush, TextMutedBrush)
    };

    private static StreamGeometry CreatePolylineGeometry(IReadOnlyList<Point> points)
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (int i = 1; i < points.Count; i++)
            {
                ctx.LineTo(points[i], isStroked: true, isSmoothJoin: true);
            }
        }
        geom.Freeze();
        return geom;
    }

    private static Point InterpolatePolyline(IReadOnlyList<PolylineSegment> segments, double dist)
    {
        var seg = segments[^1];
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            if (dist >= s.Start && dist <= s.Start + s.Length)
            {
                seg = s;
                break;
            }
        }
        double local = seg.Length > 1e-6 ? Math.Clamp((dist - seg.Start) / seg.Length, 0.0, 1.0) : 0.0;
        return new Point(seg.X1 + (seg.Dx * local), seg.Y1 + (seg.Dy * local));
    }

    private static Rectangle AddRect(
        Canvas root,
        double x,
        double y,
        double w,
        double h,
        double radius,
        Brush fill,
        Brush? stroke,
        double strokeThickness,
        DoubleCollection? dashArray = null)
    {
        var rect = new Rectangle
        {
            Width = Math.Max(0.0, w),
            Height = Math.Max(0.0, h),
            RadiusX = radius,
            RadiusY = radius,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = strokeThickness,
            StrokeDashArray = dashArray
        };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        root.Children.Add(rect);
        return rect;
    }

    private static void DrawCircleOutline(Canvas root, double cx, double cy, double r, Brush stroke, double thickness)
    {
        var el = new Ellipse { Width = r * 2.0, Height = r * 2.0, Fill = Brushes.Transparent, Stroke = stroke, StrokeThickness = thickness };
        Canvas.SetLeft(el, cx - r);
        Canvas.SetTop(el, cy - r);
        root.Children.Add(el);
    }

    private static void AddText(Canvas root, double x, double y, string text, double fontSize, Brush fg, FontWeight? weight = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = ConsolasFont,
            FontSize = fontSize,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = fg
        };
        Canvas.SetLeft(tb, x);
        Canvas.SetTop(tb, y);
        root.Children.Add(tb);
    }

    private static void AddCenteredText(Canvas root, double cx, double y, string text, double fontSize, Brush fg, FontWeight? weight = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = ConsolasFont,
            FontSize = fontSize,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = fg
        };
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(tb, cx - (tb.DesiredSize.Width * 0.5));
        Canvas.SetTop(tb, y);
        root.Children.Add(tb);
    }

    private static void AddRightText(Canvas root, double rightX, double y, string text, double fontSize, Brush fg, FontWeight? weight = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = ConsolasFont,
            FontSize = fontSize,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = fg
        };
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(tb, rightX - tb.DesiredSize.Width);
        Canvas.SetTop(tb, y);
        root.Children.Add(tb);
    }

    private static DrawingBrush CreateDiagonalStripeBrush(Color stripeColor, Color baseColor, double tileSize)
    {
        double s = tileSize;
        double h = s * 0.5;
        var baseBrush = Freeze(baseColor);
        var stripeBrush = Freeze(stripeColor);

        var tri = new StreamGeometry();
        using (var ctx = tri.Open())
        {
            ctx.BeginFigure(new Point(0, 0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(h, 0), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(0, h), isStroked: false, isSmoothJoin: false);
        }
        tri.Freeze();

        var band = new StreamGeometry();
        using (var ctx = band.Open())
        {
            ctx.BeginFigure(new Point(s, 0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(s, h), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(h, s), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(0, s), isStroked: false, isSmoothJoin: false);
        }
        band.Freeze();

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(baseBrush, null, new RectangleGeometry(new Rect(0, 0, s, s))));
        group.Children.Add(new GeometryDrawing(stripeBrush, null, tri));
        group.Children.Add(new GeometryDrawing(stripeBrush, null, band));
        group.Freeze();

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            Viewbox = new Rect(0, 0, s, s),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, s, s),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush Freeze(Color color) => Theme.ScadaThemePalette.Freeze(color);

    private static DoubleCollection CreateFrozenDash(params double[] values)
    {
        var d = new DoubleCollection(values);
        d.Freeze();
        return d;
    }

    private sealed record BessVisualPalette(
        Brush Border,
        double StrokeWidth,
        DoubleCollection? DashArray,
        Brush Fill,
        Brush PillBg,
        Brush PillText,
        Brush Accent);

    private sealed record PolylineSegment(double X1, double Y1, double Dx, double Dy, double Length, double Start);
    private sealed record AnimatedDashFlow(Path Path, double Period, double Speed, bool Reverse);
    private sealed record AnimatedPipFlow(IReadOnlyList<TranslateTransform> PipTransforms, IReadOnlyList<PolylineSegment> Segments, double TotalLength, double Speed, bool Reverse);
    private sealed class AnimatedRotor(string unitKey, RotateTransform transform, double speedMult)
    {
        public string UnitKey { get; } = unitKey;
        public RotateTransform Transform { get; } = transform;
        public double SpeedMult { get; set; } = speedMult;
    }
    private sealed record ConsumerWindowVisual(Rectangle Rect, int Seed, ConsumerPowerVisualState State);
}
