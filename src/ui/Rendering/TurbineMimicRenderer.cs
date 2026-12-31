using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.UI.Audio;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

/// <summary>
/// Strictly static, zero-animation, dirty-check cached 2D orthographic engineering cutaway
/// renderer for all 9 photo-traced shared OEM turbine hull families (14 WindPark models).
/// Rebuilds the WPF Canvas only when visible state, theme, or callout visibility changes.
/// </summary>
public sealed partial class TurbineMimicRenderer
{
    public const double LogicalWidth = 940.0;
    public const double LogicalHeight = 370.0;

    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly FontFamily SansFont = new("Segoe UI");

    private static readonly DoubleCollection Dash32 = FreezeDash(3, 2);
    private static readonly DoubleCollection Dash42 = FreezeDash(4, 2);
    private static readonly DoubleCollection Dash53 = FreezeDash(5, 3);
    private static readonly DoubleCollection Dash63 = FreezeDash(6, 3);
    private static readonly DoubleCollection DashCenter = FreezeDash(8, 3, 1.5, 3);
    private static readonly DoubleCollection DashTurret = FreezeDash(6, 3, 1.5, 3);

    internal static readonly CadBrushSet DarkCad = BuildDarkCad();
    internal static readonly CadBrushSet LightCad = BuildLightCad();
    internal static readonly CadBrushSet WarmCad = BuildWarmCad();

    internal static CadBrushSet GetCadForTheme(UiThemeMode mode) => mode switch
    {
        UiThemeMode.WinCcLight => LightCad,
        UiThemeMode.Warm => WarmCad,
        _ => DarkCad
    };

    private TurbineMimicRenderKey? _lastKey;

    public TurbineMimicRenderKey? LastRenderKey => _lastKey;

    public void InvalidateCache() => _lastKey = null;

    /// <summary>
    /// Renders the static 2D orthographic cutaway onto <paramref name="canvas"/>.
    /// Returns <c>true</c> if the visual tree was rebuilt, or <c>false</c> when skipped by the dirty-check cache.
    /// </summary>
    public bool TryRender(
        Canvas canvas,
        TurbineMimicModel model,
        bool showCalloutCards,
        Action<string>? onDrillDownTab = null,
        bool forceRebuild = false)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(model);

        var mode = ScadaThemeManager.CurrentMode;
        var key = model.ToRenderKey(mode, showCalloutCards);
        if (!forceRebuild && _lastKey.HasValue && _lastKey.Value.Equals(key))
        {
            return false;
        }

        _lastKey = key;

        var cad = GetCadForTheme(mode);
        canvas.Children.Clear();
        canvas.Width = LogicalWidth;
        canvas.Height = LogicalHeight;
        canvas.Background = cad.BgWell;

        DrawEngineeringGrid(canvas, cad);

        switch (model.HullFamily)
        {
            case TurbineHullFamily.Vestas4Mw:
                RenderVestas4Mw(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            case TurbineHullFamily.GeCypress:
                RenderGeCypress(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            case TurbineHullFamily.GeHaliadeX:
                RenderGeHaliadeX(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            case TurbineHullFamily.GeOnshoreGeared:
                RenderGeOnshoreGeared(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            case TurbineHullFamily.SgOffshoreDirectDrive:
                RenderSgOffshoreDirectDrive(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            case TurbineHullFamily.SgOnshore4x:
                RenderSgOnshore4x(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            case TurbineHullFamily.VestasEnventus:
                RenderVestasEnventus(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            case TurbineHullFamily.VestasV52:
                RenderVestasV52(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            case TurbineHullFamily.VestasV164:
                RenderVestasV164(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
            default:
                RenderGeOnshoreGeared(canvas, model, cad, showCalloutCards, onDrillDownTab);
                break;
        }

        if (model.CommsLoss)
        {
            // Amber dashed diagram boundary indicating Tier-3 COMMS_LOSS / telemetry timeout (mimic-and-onelines §2.3).
            AddRect(canvas, 6, 6, LogicalWidth - 12, LogicalHeight - 12, null, cad.AccentAmber, 1.8, Dash63);
            AddRect(canvas, LogicalWidth - 188, 12, 174, 22, cad.AccentAmberBg, cad.AccentAmber, 1.2, Dash42);
            AddText(canvas, LogicalWidth - 101, 27, "COMMS LOSS / TIMEOUT", cad.AccentAmber, 9.2, bold: true, align: "middle");
        }

        return true;
    }

    internal readonly record struct CadBrushSet(
        SolidColorBrush BgWell,
        SolidColorBrush BgPanel,
        SolidColorBrush BgSection,
        SolidColorBrush BorderMajor,
        SolidColorBrush BorderMinor,
        SolidColorBrush TextPrimary,
        SolidColorBrush TextSecondary,
        SolidColorBrush GridMinor,
        SolidColorBrush GridMajor,
        SolidColorBrush CadInk,
        SolidColorBrush CadSub,
        SolidColorBrush CadDim,
        SolidColorBrush CadShellFill,
        SolidColorBrush CadBlockFill,
        SolidColorBrush CadWater,
        SolidColorBrush CadDeenergized,
        SolidColorBrush CadCool,
        SolidColorBrush AccentSteel,
        SolidColorBrush AccentNom,
        SolidColorBrush AccentAmber,
        SolidColorBrush AccentAmberBg,
        SolidColorBrush AccentLoto,
        SolidColorBrush AccentLotoBg,
        SolidColorBrush AccentDanger,
        SolidColorBrush AccentDangerBg);

    private static CadBrushSet BuildDarkCad() => new(
        BgWell: FreezeBrush(0x0E, 0x11, 0x14),
        BgPanel: FreezeBrush(0x17, 0x1B, 0x20),
        BgSection: FreezeBrush(0x25, 0x2B, 0x33),
        BorderMajor: FreezeBrush(0x41, 0x4B, 0x56),
        BorderMinor: FreezeBrush(0x2C, 0x34, 0x3D),
        TextPrimary: FreezeBrush(0xD5, 0xDC, 0xE3),
        TextSecondary: FreezeBrush(0x94, 0xA1, 0xAE),
        GridMinor: FreezeBrush(0x22, 0x41, 0x4B, 0x56),
        GridMajor: FreezeBrush(0x52, 0x41, 0x4B, 0x56),
        CadInk: FreezeBrush(0xC8, 0xD2, 0xDC),
        CadSub: FreezeBrush(0x88, 0x96, 0xA4),
        CadDim: FreezeBrush(0x6C, 0x7A, 0x88),
        CadShellFill: FreezeBrush(0x15, 0x1A, 0x20),
        CadBlockFill: FreezeBrush(0x1A, 0x20, 0x27),
        CadWater: FreezeBrush(0x4F, 0x6F, 0x87),
        CadDeenergized: FreezeBrush(0x5A, 0x66, 0x73),
        CadCool: FreezeBrush(0x76, 0x8A, 0x9E),
        AccentSteel: FreezeBrush(0x58, 0xA4, 0xD6),
        AccentNom: FreezeBrush(0x6C, 0x7A, 0x89),
        AccentAmber: FreezeBrush(0xE0, 0x9A, 0x2B),
        AccentAmberBg: FreezeBrush(0x2B, 0x21, 0x12),
        AccentLoto: FreezeBrush(0xA2, 0xAD, 0xB8),
        AccentLotoBg: FreezeBrush(0x22, 0x27, 0x2E),
        AccentDanger: FreezeBrush(0xCF, 0x34, 0x3C),
        AccentDangerBg: FreezeBrush(0x2D, 0x14, 0x17));

    private static CadBrushSet BuildLightCad() => new(
        BgWell: FreezeBrush(0xFF, 0xFF, 0xFF),
        BgPanel: FreezeBrush(0xF5, 0xF7, 0xF8),
        BgSection: FreezeBrush(0xC7, 0xCF, 0xD7),
        BorderMajor: FreezeBrush(0x85, 0x91, 0x9E),
        BorderMinor: FreezeBrush(0xBE, 0xC6, 0xCF),
        TextPrimary: FreezeBrush(0x15, 0x1A, 0x1F),
        TextSecondary: FreezeBrush(0x47, 0x53, 0x5E),
        GridMinor: FreezeBrush(0x1C, 0x85, 0x91, 0x9E),
        GridMajor: FreezeBrush(0x40, 0x85, 0x91, 0x9E),
        CadInk: FreezeBrush(0x1B, 0x24, 0x2D),
        CadSub: FreezeBrush(0x47, 0x53, 0x5E),
        CadDim: FreezeBrush(0x63, 0x70, 0x7C),
        CadShellFill: FreezeBrush(0xF1, 0xF4, 0xF7),
        CadBlockFill: FreezeBrush(0xE7, 0xEB, 0xEF),
        CadWater: FreezeBrush(0x5B, 0x7D, 0x96),
        CadDeenergized: FreezeBrush(0x85, 0x91, 0x9E),
        CadCool: FreezeBrush(0x4A, 0x5E, 0x70),
        AccentSteel: FreezeBrush(0x18, 0x5A, 0x87),
        AccentNom: FreezeBrush(0x5C, 0x6B, 0x7A),
        AccentAmber: FreezeBrush(0xB8, 0x72, 0x0C),
        AccentAmberBg: FreezeBrush(0xF6, 0xEC, 0xD9),
        AccentLoto: FreezeBrush(0x6E, 0x7B, 0x88),
        AccentLotoBg: FreezeBrush(0xE3, 0xE7, 0xEB),
        AccentDanger: FreezeBrush(0xC9, 0x24, 0x2D),
        AccentDangerBg: FreezeBrush(0xF7, 0xDF, 0xE1));

    private static CadBrushSet BuildWarmCad() => new(
        BgWell: FreezeBrush(0xEC, 0xE9, 0xE3),
        BgPanel: FreezeBrush(0xDF, 0xDB, 0xD4),
        BgSection: FreezeBrush(0xC5, 0xBF, 0xB6),
        BorderMajor: FreezeBrush(0x8B, 0x86, 0x7E),
        BorderMinor: FreezeBrush(0xBE, 0xB9, 0xB0),
        TextPrimary: FreezeBrush(0x1F, 0x1D, 0x1A),
        TextSecondary: FreezeBrush(0x4F, 0x4B, 0x45),
        GridMinor: FreezeBrush(0x22, 0x8B, 0x86, 0x7E),
        GridMajor: FreezeBrush(0x48, 0x8B, 0x86, 0x7E),
        CadInk: FreezeBrush(0x24, 0x21, 0x1D),
        CadSub: FreezeBrush(0x4F, 0x4B, 0x45),
        CadDim: FreezeBrush(0x5C, 0x57, 0x50),
        CadShellFill: FreezeBrush(0xE6, 0xE2, 0xDC),
        CadBlockFill: FreezeBrush(0xDF, 0xDB, 0xD4),
        CadWater: FreezeBrush(0x54, 0x72, 0x87),
        CadDeenergized: FreezeBrush(0x8B, 0x86, 0x7E),
        CadCool: FreezeBrush(0x4F, 0x5A, 0x66),
        AccentSteel: FreezeBrush(0x2C, 0x5E, 0x80),
        AccentNom: FreezeBrush(0x6B, 0x66, 0x5E),
        AccentAmber: FreezeBrush(0x8A, 0x51, 0x00),
        AccentAmberBg: FreezeBrush(0xEF, 0xE3, 0xCE),
        AccentLoto: FreezeBrush(0x52, 0x4E, 0x48),
        AccentLotoBg: FreezeBrush(0xDD, 0xD8, 0xD0),
        AccentDanger: FreezeBrush(0x96, 0x1E, 0x24),
        AccentDangerBg: FreezeBrush(0xEE, 0xD6, 0xD4));

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b) =>
        ScadaThemePalette.Freeze(r, g, b);

    private static SolidColorBrush FreezeBrush(byte a, byte r, byte g, byte b) =>
        ScadaThemePalette.Freeze(a, r, g, b);

    private static DoubleCollection FreezeDash(params double[] values) =>
        ScadaThemePalette.FreezeDash(values);

    private static void DrawEngineeringGrid(Canvas c, CadBrushSet cad)
    {
        for (double x = 16; x < LogicalWidth; x += 16)
        {
            bool major = ((int)x % 64) == 0;
            AddLine(c, x, 0, x, LogicalHeight, major ? cad.GridMajor : cad.GridMinor, major ? 0.8 : 0.55);
        }
        for (double y = 16; y < LogicalHeight; y += 16)
        {
            bool major = ((int)y % 64) == 0;
            AddLine(c, 0, y, LogicalWidth, y, major ? cad.GridMajor : cad.GridMinor, major ? 0.8 : 0.55);
        }
    }

    internal static Brush ResolveMechBrakeColor(TurbineMimicModel m, CadBrushSet cad) => m.MechBrakeState switch
    {
        MimicMechBrakeState.Locked => cad.AccentLoto,
        MimicMechBrakeState.EmergencyBrake => cad.AccentDanger,
        MimicMechBrakeState.Set => cad.AccentAmber,
        _ => cad.CadInk
    };

    internal static Brush ResolveYawCaliperColor(TurbineMimicModel m, CadBrushSet cad) => m.YawCaliperState switch
    {
        MimicYawCaliperState.EmergencyBrake => cad.AccentDanger,
        MimicYawCaliperState.Warning => cad.AccentAmber,
        MimicYawCaliperState.Released => cad.AccentSteel,
        _ => cad.CadInk
    };

    internal static Brush ResolveYawCaliperBg(TurbineMimicModel m, CadBrushSet cad) => m.YawCaliperState switch
    {
        MimicYawCaliperState.EmergencyBrake => cad.AccentDangerBg,
        MimicYawCaliperState.Warning => cad.AccentAmberBg,
        MimicYawCaliperState.Released => Brushes.Transparent,
        _ => cad.CadBlockFill
    };

    internal static Brush ResolveYawDriveColor(TurbineMimicModel m, CadBrushSet cad)
    {
        if (m.LotoLocked) return cad.AccentLoto;
        if (m.PlcEstop) return cad.AccentDanger;
        if (m.YawMotorWarn) return cad.AccentAmber;
        if (m.YawSlewArrow) return cad.AccentSteel;
        return cad.TextPrimary;
    }

    internal static Brush ResolvePitchDot(TurbineMimicModel m, CadBrushSet cad)
    {
        if (m.PitchLocked) return cad.AccentLoto;
        if (m.PlcEstop) return cad.AccentDanger;
        if (m.PitchFeathered) return cad.AccentAmber;
        return cad.AccentNom;
    }

    internal static Brush ResolvePitchColor(TurbineMimicModel m, CadBrushSet cad)
    {
        if (m.PitchLocked) return cad.AccentLoto;
        if (m.PitchFeathered) return cad.AccentAmber;
        return cad.TextPrimary;
    }

    internal static void DrawLineOn(Canvas c, double x1, double y1, double x2, double y2, Brush stroke, double width = 1.0, DoubleCollection? dash = null, double dx = 0)
        => AddLine(c, x1 + dx, y1, x2 + dx, y2, stroke, width, dash);

    internal static void AddLine(Canvas c, double x1, double y1, double x2, double y2, Brush stroke, double width = 1.0, DoubleCollection? dash = null)
    {
        var ln = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = stroke,
            StrokeThickness = width,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Flat,
            StrokeEndLineCap = PenLineCap.Flat,
            SnapsToDevicePixels = false
        };
        if (dash is not null)
        {
            ln.StrokeDashArray = dash;
        }
        c.Children.Add(ln);
    }

    internal static void AddRect(Canvas c, double x, double y, double w, double h, Brush? fill, Brush? stroke, double strokeWidth = 1.0, DoubleCollection? dash = null, double radius = 0)
    {
        var rect = new Rectangle
        {
            Width = Math.Max(0, w),
            Height = Math.Max(0, h),
            Fill = fill ?? Brushes.Transparent,
            Stroke = stroke,
            StrokeThickness = stroke is null ? 0 : strokeWidth,
            RadiusX = radius,
            RadiusY = radius,
            StrokeLineJoin = PenLineJoin.Round
        };
        if (dash is not null)
        {
            rect.StrokeDashArray = dash;
        }
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        c.Children.Add(rect);
    }

    internal static void AddCircle(Canvas c, double cx, double cy, double r, Brush? fill, Brush? stroke, double strokeWidth = 1.0, DoubleCollection? dash = null)
    {
        AddEllipse(c, cx, cy, r, r, fill, stroke, strokeWidth, dash);
    }

    internal static void AddEllipse(Canvas c, double cx, double cy, double rx, double ry, Brush? fill, Brush? stroke, double strokeWidth = 1.0, DoubleCollection? dash = null)
    {
        var ell = new Ellipse
        {
            Width = Math.Max(0, rx * 2),
            Height = Math.Max(0, ry * 2),
            Fill = fill ?? Brushes.Transparent,
            Stroke = stroke,
            StrokeThickness = stroke is null ? 0 : strokeWidth
        };
        if (dash is not null)
        {
            ell.StrokeDashArray = dash;
        }
        Canvas.SetLeft(ell, cx - rx);
        Canvas.SetTop(ell, cy - ry);
        c.Children.Add(ell);
    }

    internal static void AddPolyline(Canvas c, string pts, Brush stroke, double width = 1.0, Brush? fill = null, DoubleCollection? dash = null)
    {
        var pl = new Polyline
        {
            Points = PointCollection.Parse(pts),
            Stroke = stroke,
            StrokeThickness = width,
            Fill = fill ?? Brushes.Transparent,
            StrokeLineJoin = PenLineJoin.Round
        };
        if (dash is not null)
        {
            pl.StrokeDashArray = dash;
        }
        c.Children.Add(pl);
    }

    internal static void AddPolygon(Canvas c, string pts, Brush? fill, Brush? stroke, double width = 1.0, DoubleCollection? dash = null)
    {
        var pg = new Polygon
        {
            Points = PointCollection.Parse(pts),
            Fill = fill ?? Brushes.Transparent,
            Stroke = stroke,
            StrokeThickness = stroke is null ? 0 : width,
            StrokeLineJoin = PenLineJoin.Round
        };
        if (dash is not null)
        {
            pg.StrokeDashArray = dash;
        }
        c.Children.Add(pg);
    }

    internal static void AddPath(Canvas c, string data, Brush? fill, Brush? stroke, double width = 1.0, DoubleCollection? dash = null, double opacity = 1.0, double dx = 0)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data),
            Fill = fill ?? Brushes.Transparent,
            Stroke = stroke,
            StrokeThickness = stroke is null ? 0 : width,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Opacity = opacity
        };
        if (dash is not null)
        {
            path.StrokeDashArray = dash;
        }
        if (Math.Abs(dx) > 0.001)
        {
            Canvas.SetLeft(path, dx);
        }
        c.Children.Add(path);
    }

    internal static void AddFanIcon(Canvas c, double cx, double cy, double rad, Brush stroke)
    {
        AddCircle(c, cx, cy, rad, null, stroke, 0.9);
        AddLine(c, cx - rad * 0.62, cy - rad * 0.42, cx + rad * 0.62, cy + rad * 0.42, stroke, 0.9);
        AddLine(c, cx - rad * 0.42, cy + rad * 0.62, cx + rad * 0.42, cy - rad * 0.62, stroke, 0.9);
    }

    internal static void AddText(
        Canvas c,
        double x,
        double baselineY,
        string text,
        Brush fill,
        double fontSize = 9.0,
        bool bold = false,
        string align = "start",
        bool sans = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = sans ? SansFont : MonoFont,
            FontSize = fontSize,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Foreground = fill
        };
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = tb.DesiredSize.Width;
        double h = tb.DesiredSize.Height;

        double left = align switch
        {
            "middle" => x - w * 0.5,
            "end" => x - w,
            _ => x
        };
        // Approximate SVG alphabetic baseline (~0.79 of TextBlock height in Consolas/Segoe UI)
        double top = baselineY - h * 0.77;
        Canvas.SetLeft(tb, left);
        Canvas.SetTop(tb, top);
        c.Children.Add(tb);
    }

    internal static void DrawPlcNac(Canvas c, TurbineMimicModel m, CadBrushSet cad, double x, double y, double w, double h, double textSz = 5.6)
    {
        var border = m.PlcEstop ? cad.AccentDanger : (m.LotoLocked ? cad.AccentLoto : cad.CadInk);
        AddRect(c, x, y, w, h, cad.CadBlockFill, border, m.PlcEstop ? 1.4 : 1.1);
        double mid = x + w * 0.5;
        AddText(c, mid, y + 13, "PLC", m.PlcEstop ? cad.AccentDanger : cad.CadInk, textSz, bold: true, align: "middle");
        AddText(c, mid, y + 22, "NAC", cad.CadSub, Math.Max(4.8, textSz - 0.5), align: "middle");
        if (m.PlcEstop)
        {
            AddRect(c, x - 3, y + h - 15, w + 6, 9.5, cad.AccentDangerBg, cad.AccentDanger, 0.85);
            AddText(c, mid, y + h - 8, "E-STOP", cad.AccentDanger, 5.1, bold: true, align: "middle");
        }
        else if (m.LotoLocked)
        {
            AddRect(c, x - 1, y + h - 15, w + 2, 9.5, cad.AccentLotoBg, cad.AccentLoto, 0.85);
            AddText(c, mid, y + h - 8, "LOTO", cad.AccentLoto, 5.1, bold: true, align: "middle");
        }
        else
        {
            AddLine(c, x + 5, y + h - 19, x + w - 5, y + h - 19, cad.CadSub, 0.7);
            AddLine(c, x + 5, y + h - 13, x + w - 5, y + h - 13, cad.CadSub, 0.7);
        }
    }

    internal static void DrawHssOrRotorBrake(
        Canvas c,
        TurbineMimicModel m,
        CadBrushSet cad,
        double discX,
        double discTopY,
        double discH,
        double padH = 9.5,
        double padW = 4.0)
    {
        var bc = ResolveMechBrakeColor(m, cad);
        double bgp = m.MechBrakeState == MimicMechBrakeState.Released ? 4.5 : 1.3;
        Brush? bf = m.MechBrakeState == MimicMechBrakeState.Released ? null : bc;

        AddRect(c, discX, discTopY, 4.5, discH, cad.CadShellFill, cad.CadInk, 1.2);
        AddRect(c, discX - bgp - padW, discTopY + 3, padW, padH, bf, bc, 1.0);
        AddRect(c, discX + 4.5 + bgp, discTopY + 3, padW, padH, bf, bc, 1.0);
        AddRect(c, discX - bgp - padW, discTopY + discH - padH - 3, padW, padH, bf, bc, 1.0);
        AddRect(c, discX + 4.5 + bgp, discTopY + discH - padH - 3, padW, padH, bf, bc, 1.0);
        AddPolyline(c, FormattableString.Invariant($"{discX - 9},{discTopY + 3} {discX - 9},{discTopY - 4} {discX + 13},{discTopY - 4} {discX + 13},{discTopY + 3}"), bc, 0.9);
        if (m.MechBrakeState == MimicMechBrakeState.Locked)
        {
            double midY = discTopY + discH * 0.5;
            AddLine(c, discX - 11, midY, discX + 15, midY, cad.AccentLoto, 2.2);
        }
    }

    internal static void DrawMastBeacon(Canvas c, TurbineMimicModel m, CadBrushSet cad, double mastX, double mastTopY, double labelOffsetX = 9)
    {
        if (m.HasRadarAviationStrobe)
        {
            AddRect(c, mastX - 5, mastTopY - 6, 10, 6, cad.CadBlockFill, cad.CadInk, 1.0);
            AddPolyline(c, FormattableString.Invariant($"{mastX - 7},{mastTopY - 9} {mastX},{mastTopY - 14} {mastX + 7},{mastTopY - 9}"), cad.CadInk, 1.0);
            AddText(c, mastX + labelOffsetX, mastTopY + 1, "RADAR-OBS", cad.CadInk, 6.4, bold: true);
        }
        else
        {
            AddCircle(c, mastX, mastTopY - 2, 2.8, cad.CadSub, cad.CadInk, 0.85);
            AddText(c, mastX + labelOffsetX - 1, mastTopY + 1, "OBS / ANEM", cad.CadDim, 6.0);
        }
    }

    internal static void DrawOffshoreFoundation(Canvas c, CadBrushSet cad, double twL, double twR, double cx, double topY)
    {
        AddPolygon(c, FormattableString.Invariant($"{twL},{topY} {twR},{topY} {twR + 10},356 {twL - 10},356"), cad.CadShellFill, cad.CadInk, 1.7);
        AddPolyline(c, FormattableString.Invariant($"{twL - 8},338 {cx - 16},338 {cx - 10},331 {cx - 4},345 {cx + 2},338 {twR + 8},338"), cad.CadDim, 0.9);
        AddRect(c, twL - 44, 266, 44, 7, cad.CadBlockFill, cad.CadInk, 1.15);
        AddLine(c, twL - 38, 273, twL - 38, 304, cad.CadSub, 1.0);
        AddLine(c, twL - 28, 273, twL - 28, 304, cad.CadSub, 1.0);
        AddLine(c, twL - 38, 284, twL - 28, 284, cad.CadSub, 0.8);
        AddLine(c, twL - 38, 295, twL - 28, 295, cad.CadSub, 0.8);
        AddText(c, twL - 22, 261, "TP DECK", cad.CadDim, 6.4, bold: true, align: "middle");
        AddPath(c, FormattableString.Invariant($"M {twL - 62} 292 Q {twL - 50} 287 {twL - 38} 292 T {twL - 14} 292 T {twL - 2} 292"), null, cad.CadWater, 1.4);
        AddText(c, twL - 66, 295, "MSL 0m", cad.CadDim, 6.3, bold: true, align: "end");
    }

    internal static void DrawYawDriveAndCalipers(
        Canvas c,
        TurbineMimicModel m,
        CadBrushSet cad,
        double twL,
        double twR,
        double cx,
        double ringY,
        double motOffsetX,
        double motCy,
        double upsX,
        double upsY,
        double upsW,
        double upsH)
    {
        AddRect(c, twL - 3, ringY, (twR - twL) + 6, 10, cad.CadBlockFill, cad.CadInk, 1.1);
        for (double yx = twL + 5; yx < twR; yx += 12)
        {
            AddLine(c, yx, ringY, yx, ringY + 10, cad.CadDim, 0.8);
        }
        if (m.YawSlewArrow)
        {
            double midY = ringY + 5;
            AddLine(c, cx - 24, midY, cx + 24, midY, cad.AccentSteel, 2.6);
            AddPolygon(c, FormattableString.Invariant($"{cx + 30},{midY} {cx + 20},{midY - 6} {cx + 20},{midY + 6}"), cad.AccentSteel, cad.AccentSteel, 0.5);
        }
        var motStroke = m.YawMotorWarn ? cad.AccentAmber : (m.YawSlewArrow ? cad.AccentSteel : cad.CadInk);
        AddRect(c, cx + motOffsetX - 7, ringY + 10, 14, 14, cad.CadBlockFill, cad.CadSub, 0.85);
        AddCircle(c, cx + motOffsetX, motCy, 12, m.YawMotorWarn ? cad.AccentAmberBg : cad.BgWell, motStroke, m.YawMotorWarn ? 1.55 : 1.2);
        AddText(c, cx + motOffsetX, motCy + 3.5, "M", motStroke, 8.8, bold: true, align: "middle");

        bool calRel = m.YawCaliperState == MimicYawCaliperState.Released;
        double calGap = calRel ? 6 : 0;
        var calColor = ResolveYawCaliperColor(m, cad);
        var calBg = ResolveYawCaliperBg(m, cad);
        AddRect(c, twL - 9 - calGap, ringY + 12, 16, 14, calRel ? null : calBg, calColor, 1.4);
        AddRect(c, twR - 7 + calGap, ringY + 12, 16, 14, calRel ? null : calBg, calColor, 1.4);

        if (m.HasYawBackupBattery)
        {
            AddRect(c, upsX, upsY, upsW, upsH, cad.CadBlockFill, cad.CadInk, 1.0);
            double bx = upsX + upsW * 0.5 - 6;
            double by = upsY + 6;
            AddLine(c, bx, by, bx, by + 8, cad.CadInk, 1.2);
            AddLine(c, bx + 4, by + 2, bx + 4, by + 6, cad.CadInk, 1.9);
            AddLine(c, bx + 9, by, bx + 9, by + 8, cad.CadInk, 1.2);
            AddLine(c, bx + 13, by + 2, bx + 13, by + 6, cad.CadInk, 1.9);
            AddText(c, upsX + upsW * 0.5, upsY + upsH - 3, "UPS", cad.CadInk, 5.6, bold: true, align: "middle");
        }
    }

    internal static void DrawMetricCard(
        Canvas root,
        CadBrushSet cad,
        double x,
        double y,
        double w,
        double h,
        string label,
        string value,
        string targetTab,
        Action<string>? onDrillDownTab,
        (double X1, double Y1, double X2, double Y2)? leader = null,
        Brush? border = null,
        Brush? valueColor = null,
        double valueFontSize = 11.4,
        Brush? dotColor = null,
        string? flag = null,
        Brush? flagColor = null,
        Brush? flagBg = null,
        bool doubleRing = false,
        string? rightHint = null)
    {
        if (leader.HasValue)
        {
            var l = leader.Value;
            AddLine(root, l.X1, l.Y1, l.X2, l.Y2, cad.CadDim, 0.9, Dash32);
            AddCircle(root, l.X2, l.Y2, 2.0, cad.CadInk, cad.CadInk, 0.4);
        }

        var card = new Canvas
        {
            Width = w,
            Height = h,
            Background = cad.BgPanel,
            Cursor = onDrillDownTab is not null ? Cursors.Hand : Cursors.Arrow,
            Tag = targetTab
        };
        Canvas.SetLeft(card, x);
        Canvas.SetTop(card, y);

        AddRect(card, 0, 0, w, h, cad.BgPanel, border ?? cad.BorderMajor, 1.25);
        AddRect(card, 0.6, 0.6, w - 1.2, 14.4, cad.BgSection, null, 0);
        AddLine(card, 0, 15, w, 15, cad.BorderMinor, 0.85);
        AddText(card, 7, 10.5, label, cad.CadInk, 7.6, bold: true, sans: true);

        if (!string.IsNullOrEmpty(flag))
        {
            var fc = flagColor ?? cad.AccentDanger;
            var fb = flagBg ?? cad.AccentDangerBg;
            double fw = flag.Length * 5.2 + 12;
            double fx = w - fw - 3;
            AddRect(card, fx, 2, fw, 11, fb, fc, 0.9);
            if (doubleRing)
            {
                AddCircle(card, fx + 5.5, 7.5, 3.6, null, fc, 0.75);
            }
            AddCircle(card, fx + 5.5, 7.5, 2.0, fc, fc, 0.3);
            AddText(card, fx + 10.5, 10, flag, fc, 6.4, bold: true);
        }

        if (dotColor is not null)
        {
            AddCircle(card, 11, h - 11.5, 3.2, dotColor, dotColor, 0.3);
            AddText(card, 19, h - 8, value, valueColor ?? cad.TextPrimary, valueFontSize, bold: true);
        }
        else
        {
            AddText(card, 7, h - 8, value, valueColor ?? cad.TextPrimary, valueFontSize, bold: true);
        }

        if (!string.IsNullOrEmpty(rightHint))
        {
            AddText(card, w - 7, h - 8, rightHint, cad.AccentSteel, 8.0, bold: true, align: "end");
        }

        if (onDrillDownTab is not null)
        {
            var hoverRing = new Rectangle
            {
                Width = w,
                Height = h,
                Stroke = cad.AccentSteel,
                StrokeThickness = 1.5,
                Fill = Brushes.Transparent,
                Opacity = 0.0,
                IsHitTestVisible = false
            };
            card.Children.Add(hoverRing);
            card.MouseEnter += (_, _) => hoverRing.Opacity = 1.0;
            card.MouseLeave += (_, _) => hoverRing.Opacity = 0.0;
            card.MouseLeftButtonUp += (_, e) =>
            {
                onDrillDownTab(targetTab);
                e.Handled = true;
            };
        }

        root.Children.Add(card);
    }

    internal static void DrawNineStandardCards(
        Canvas c,
        TurbineMimicModel m,
        CadBrushSet cad,
        bool showCalloutCards,
        Action<string>? onDrillDownTab,
        (double X, double Y, double W, double H, double Lx1, double Ly1, double Lx2, double Ly2) rotor,
        (double X, double Y, double W, double H, double Lx1, double Ly1, double Lx2, double Ly2) pitch,
        (double X, double Y, double W, double H, double Lx1, double Ly1, double Lx2, double Ly2) thirdCard,
        string thirdLabel,
        string thirdValue,
        string thirdTab,
        bool thirdTrip,
        (double X, double Y, double W, double H, double Lx1, double Ly1, double Lx2, double Ly2) fourthCard,
        string fourthLabel,
        string fourthValue,
        bool fourthIsBrake,
        (double X, double Y, double W, double H, double Lx1, double Ly1, double Lx2, double Ly2) coolingCard,
        string coolingLabel,
        (double X, double Y, double W, double H, double Lx1, double Ly1, double Lx2, double Ly2) sixthCard,
        string sixthLabel,
        string sixthValue,
        string sixthTab,
        bool sixthFire,
        bool sixthTrip,
        (double X, double Y, double W, double H, double Lx1, double Ly1, double Lx2, double Ly2) yawDrive,
        (double X, double Y, double W, double H, double Lx1, double Ly1, double Lx2, double Ly2) yawBrake)
    {
        if (!showCalloutCards)
        {
            return;
        }

        DrawMetricCard(c, cad, rotor.X, rotor.Y, rotor.W, rotor.H, "ROTOR", m.RpmText, "Dynamics", onDrillDownTab,
            leader: (rotor.Lx1, rotor.Ly1, rotor.Lx2, rotor.Ly2));

        DrawMetricCard(c, cad, pitch.X, pitch.Y, pitch.W, pitch.H, "PITCH", m.PitchLabel, "Dynamics", onDrillDownTab,
            leader: (pitch.Lx1, pitch.Ly1, pitch.Lx2, pitch.Ly2),
            dotColor: ResolvePitchDot(m, cad),
            valueColor: ResolvePitchColor(m, cad),
            border: m.PitchFeathered ? (m.PitchLocked ? cad.AccentLoto : cad.AccentAmber) : cad.BorderMajor,
            valueFontSize: 10.6);

        var thirdColor = thirdTrip ? cad.AccentDanger : (thirdLabel == "ROTOR BRAKE" ? ResolveMechBrakeColor(m, cad) : cad.TextPrimary);
        var thirdBorder = thirdTrip ? cad.AccentDanger : (thirdLabel == "ROTOR BRAKE" && m.MechBrakeState != MimicMechBrakeState.Released ? ResolveMechBrakeColor(m, cad) : cad.BorderMajor);
        DrawMetricCard(c, cad, thirdCard.X, thirdCard.Y, thirdCard.W, thirdCard.H, thirdLabel, thirdValue, thirdTab, onDrillDownTab,
            leader: (thirdCard.Lx1, thirdCard.Ly1, thirdCard.Lx2, thirdCard.Ly2),
            border: thirdBorder,
            valueColor: thirdColor,
            valueFontSize: thirdLabel == "ROTOR BRAKE" ? 10.8 : 11.4,
            flag: thirdTrip ? "TRIP" : null,
            flagColor: cad.AccentDanger,
            flagBg: cad.AccentDangerBg);

        var fourthColor = fourthIsBrake ? ResolveMechBrakeColor(m, cad) : (m.GeneratorFire ? cad.AccentDanger : cad.TextPrimary);
        var fourthBorder = fourthIsBrake
            ? (m.MechBrakeState == MimicMechBrakeState.Released ? cad.BorderMajor : ResolveMechBrakeColor(m, cad))
            : (m.GeneratorFire ? cad.AccentDanger : cad.BorderMajor);
        DrawMetricCard(c, cad, fourthCard.X, fourthCard.Y, fourthCard.W, fourthCard.H, fourthLabel, fourthValue, fourthIsBrake ? "Position" : "ECS", onDrillDownTab,
            leader: (fourthCard.Lx1, fourthCard.Ly1, fourthCard.Lx2, fourthCard.Ly2),
            border: fourthBorder,
            valueColor: fourthColor,
            valueFontSize: fourthIsBrake ? 10.8 : 11.4,
            flag: !fourthIsBrake && m.GeneratorFire ? "FIRE" : null,
            flagColor: cad.AccentDanger,
            flagBg: cad.AccentDangerBg,
            doubleRing: !fourthIsBrake && m.GeneratorFire);

        DrawMetricCard(c, cad, coolingCard.X, coolingCard.Y, coolingCard.W, coolingCard.H, "COOLING", coolingLabel, "ECS", onDrillDownTab,
            leader: (coolingCard.Lx1, coolingCard.Ly1, coolingCard.Lx2, coolingCard.Ly2),
            valueFontSize: coolingLabel.Length > 12 ? 10.0 : 10.6);

        var sixthColor = (sixthFire || sixthTrip) ? cad.AccentDanger : cad.TextPrimary;
        var sixthBorder = (sixthFire || sixthTrip) ? cad.AccentDanger : cad.BorderMajor;
        DrawMetricCard(c, cad, sixthCard.X, sixthCard.Y, sixthCard.W, sixthCard.H, sixthLabel, sixthValue, sixthTab, onDrillDownTab,
            leader: (sixthCard.Lx1, sixthCard.Ly1, sixthCard.Lx2, sixthCard.Ly2),
            border: sixthBorder,
            valueColor: sixthColor,
            valueFontSize: sixthTrip ? 10.8 : 11.4,
            flag: sixthFire ? "FIRE" : (sixthTrip ? "TRIP" : null),
            flagColor: cad.AccentDanger,
            flagBg: cad.AccentDangerBg,
            doubleRing: sixthFire);

        DrawMetricCard(c, cad, yawDrive.X, yawDrive.Y, yawDrive.W, yawDrive.H, "YAW DRIVE", m.YawDriveText, "Position", onDrillDownTab,
            leader: (yawDrive.Lx1, yawDrive.Ly1, yawDrive.Lx2, yawDrive.Ly2),
            border: m.YawMotorWarn ? cad.AccentAmber : cad.BorderMajor,
            valueColor: ResolveYawDriveColor(m, cad),
            valueFontSize: 10.8,
            flag: m.YawMotorWarn ? "WARN" : null,
            flagColor: cad.AccentAmber,
            flagBg: cad.AccentAmberBg);

        var ybBorder = m.YawCaliperState switch
        {
            MimicYawCaliperState.Warning => cad.AccentAmber,
            MimicYawCaliperState.EmergencyBrake => cad.AccentDanger,
            _ => cad.BorderMajor
        };
        DrawMetricCard(c, cad, yawBrake.X, yawBrake.Y, yawBrake.W, yawBrake.H, "YAW BRAKE", m.YawCaliperLabel, "Position", onDrillDownTab,
            leader: (yawBrake.Lx1, yawBrake.Ly1, yawBrake.Lx2, yawBrake.Ly2),
            border: ybBorder,
            valueColor: ResolveYawCaliperColor(m, cad),
            valueFontSize: 10.8,
            flag: m.YawCaliperState == MimicYawCaliperState.Warning ? "WARN" : null,
            flagColor: cad.AccentAmber,
            flagBg: cad.AccentAmberBg);

        var swBorder = m.LotoLocked ? cad.AccentLoto : (m.GridConnected ? cad.BorderMajor : cad.AccentAmber);
        var swValCol = m.LotoLocked ? cad.AccentLoto : (m.GridConnected ? cad.AccentNom : cad.AccentAmber);
        DrawMetricCard(c, cad, 724, 304, 198, 46,
            "SWITCHING  |  " + (m.BreakerClosed ? "52-WTG CLOSED" : "52-WTG OPEN"),
            m.ActivePowerText, "Switching", onDrillDownTab,
            border: swBorder,
            valueColor: swValCol,
            valueFontSize: 13.0,
            rightHint: "Open ->");
    }

    internal static void DrawGearbox(Canvas c, TurbineMimicModel m, CadBrushSet cad, Brush shaftBrush, double x, double y, double w, double h)
    {
        var gbStroke = m.GearboxTrip ? cad.AccentDanger : cad.CadInk;
        AddRect(c, x, y, w, h, cad.CadBlockFill, gbStroke, m.GearboxTrip ? 1.7 : 1.25);
        double cy = y + h * 0.5;
        double r1 = h * 0.265;
        double r2 = h * 0.20;
        double r3 = h * 0.145;
        double c1 = x + w * 0.27;
        double c2 = x + w * 0.56;
        double c3 = x + w * 0.80;
        AddCircle(c, c1, cy, r1, null, m.GearboxTrip ? cad.AccentDanger : shaftBrush, 1.15);
        AddCircle(c, c1, cy, r1 * 0.32, null, shaftBrush, 0.85);
        AddCircle(c, c2, cy, r2, null, m.GearboxTrip ? cad.AccentDanger : shaftBrush, 1.15);
        AddCircle(c, c2, cy, r2 * 0.34, null, shaftBrush, 0.85);
        AddCircle(c, c3, cy, r3, null, shaftBrush, 1.1);
        if (m.HasOilDebrisCms)
        {
            AddRect(c, x + 8, y + h, 26, 9, cad.CadBlockFill, cad.CadInk, 0.85);
            AddText(c, x + 21, y + h + 7, "ODM", cad.CadInk, 5.4, bold: true, align: "middle");
        }
    }

    internal static void DrawGeneratorBlock(Canvas c, TurbineMimicModel m, CadBrushSet cad, double x, double y, double w, double h, bool isDfig, double labelSz = 8.0)
    {
        var stroke = m.GeneratorFire ? cad.AccentDanger : cad.CadInk;
        AddRect(c, x, y, w, h, cad.CadBlockFill, stroke, m.GeneratorFire ? 1.8 : 1.25);
        AddRect(c, x + 8, y + 8, w - 16, h - 16, cad.CadShellFill, m.GeneratorFire ? cad.AccentDanger : cad.CadSub, 0.95, Dash32);
        AddText(c, x + w * 0.5, y + h * 0.5 + 3, isDfig ? "DFIG" : "PMG", m.GeneratorFire ? cad.AccentDanger : cad.CadInk, labelSz, bold: true, align: "middle");
        if (isDfig)
        {
            AddRect(c, x + w, y + h * 0.28, 15, h * 0.44, cad.CadShellFill, cad.CadSub, 0.95);
            AddText(c, x + w + 7.5, y + h * 0.5 + 2, "SR", cad.CadSub, 5.2, bold: true, align: "middle");
        }
    }

    internal static void DrawConverterBlock(Canvas c, TurbineMimicModel m, CadBrushSet cad, double x, double y, double w, double h, double labelSz = 7.0)
    {
        var stroke = m.ConverterTrip ? cad.AccentDanger : cad.CadInk;
        AddRect(c, x, y, w, h, cad.CadBlockFill, stroke, m.ConverterTrip ? 1.8 : 1.3);
        AddLine(c, x, y + h, x + w, y, m.ConverterTrip ? cad.AccentDanger : cad.CadSub, 1.05);
        AddText(c, x + 8, y + 13, "AC", cad.CadSub, labelSz, bold: true);
        AddText(c, x + w - 8, y + h - 7, "AC", cad.CadSub, labelSz, bold: true, align: "end");
        AddText(c, x + w * 0.5, y + h * 0.5 + 3, "DC", cad.CadInk, labelSz, bold: true, align: "middle");
    }

    internal static void DrawShroudedOuterPmg(Canvas c, TurbineMimicModel m, CadBrushSet cad, Brush shaftBrush, double x, double y, double w, double h, bool exposedRibs = false)
    {
        var genStroke = m.GeneratorFire ? cad.AccentDanger : cad.CadInk;
        AddRect(c, x, y, w, h, cad.CadBlockFill, genStroke, m.GeneratorFire ? 2.1 : 1.95);
        if (exposedRibs)
        {
            for (double fy = y + 14; fy <= y + h - 14; fy += 13)
            {
                AddLine(c, x, fy, x + 7, fy, cad.CadSub, 0.9);
                AddLine(c, x + w - 7, fy, x + w, fy, cad.CadSub, 0.9);
            }
        }
        double bandH = exposedRibs ? 8 : 7;
        AddRect(c, x + 8, y + 6, w - 16, bandH, cad.CadShellFill, genStroke, 0.95);
        AddRect(c, x + 8, y + h - 6 - bandH, w - 16, bandH, cad.CadShellFill, genStroke, 0.95);
        AddLine(c, x + 8, y + 16.5, x + w - 8, y + 16.5, cad.CadSub, 0.9, Dash42);
        AddLine(c, x + 8, y + h - 16.5, x + w - 8, y + h - 16.5, cad.CadSub, 0.9, Dash42);
        double stH = exposedRibs ? 12 : 9.5;
        AddRect(c, x + 10, y + 19, w - 20, stH, cad.BgWell, m.GeneratorFire ? cad.AccentDanger : cad.CadSub, 0.95);
        AddRect(c, x + 10, y + h - 19 - stH, w - 20, stH, cad.BgWell, m.GeneratorFire ? cad.AccentDanger : cad.CadSub, 0.95);
        for (double sx = x + 16; sx <= x + w - 16; sx += 8)
        {
            AddLine(c, sx, y + 19, sx, y + 23.5, cad.CadDim, 0.75);
            AddLine(c, sx, y + h - 23.5, sx, y + h - 19, cad.CadDim, 0.75);
        }
        double cavTop = y + 19 + stH + 2;
        double cavBot = y + h - 19 - stH - 2;
        AddRect(c, x + 8, cavTop, w - 16, cavBot - cavTop, cad.BgWell, cad.BorderMinor, 0.8);
        double cy = y + h * 0.5;
        AddRect(c, x - 22, cy - 12, w + 20, 24, cad.CadShellFill, shaftBrush, 1.3);
        AddLine(c, x - 30, cy, x + w + 8, cy, cad.CadDim, 0.65, DashTurret);
        double bx1 = x + w * 0.25;
        double bx2 = x + w * 0.58;
        foreach (double bx in new[] { bx1, bx2 })
        {
            AddRect(c, bx, cy - 19, 13, 9, cad.CadBlockFill, shaftBrush, 0.9);
            AddLine(c, bx, cy - 19, bx + 13, cy - 10, shaftBrush, 0.7);
            AddLine(c, bx + 13, cy - 19, bx, cy - 10, shaftBrush, 0.7);
            AddRect(c, bx, cy + 10, 13, 9, cad.CadBlockFill, shaftBrush, 0.9);
            AddLine(c, bx, cy + 10, bx + 13, cy + 19, shaftBrush, 0.7);
            AddLine(c, bx + 13, cy + 10, bx, cy + 19, shaftBrush, 0.7);
        }
        if (exposedRibs || h >= 130)
        {
            AddText(c, x + w * 0.5, cavTop + 12, exposedRibs ? "OUTER ROTOR" : "OUTER PMG", m.GeneratorFire ? cad.AccentDanger : cad.CadSub, 5.0, bold: true, align: "middle");
            AddText(c, x + w * 0.5, cavBot - 5, "STATOR / BRG", cad.CadDim, 4.9, bold: true, align: "middle");
        }
    }

    internal static void DrawBladeStubs(
        Canvas c,
        TurbineMimicModel m,
        CadBrushSet cad,
        double topL, double topR, double topY, double topEndY,
        double botTopY, double botEndY)
    {
        AddPolygon(c, FormattableString.Invariant($"{topL},{topY} {topR},{topY} {topR - 4},{topEndY} {topL + 4},{topEndY}"), cad.CadShellFill, cad.CadInk, 1.45);
        if (m.PitchFeathered)
        {
            double mid1 = topY + (topEndY - topY) * 0.25;
            double mid2 = topY + (topEndY - topY) * 0.52;
            double mid3 = topY + (topEndY - topY) * 0.78;
            AddLine(c, topL + 3, mid1, topR - 2, mid1 + 9, cad.CadSub, 1.0);
            AddLine(c, topL + 4, mid2, topR - 3, mid2 + 9, cad.CadSub, 1.0);
            AddLine(c, topL + 4, mid3, topR - 4, mid3 + 9, cad.CadSub, 1.0);
        }
        if (m.HasAntiIce)
        {
            double midX = (topL + topR) * 0.5;
            AddPolyline(c, FormattableString.Invariant($"{midX - 4},{topY + 12} {midX - 4},{topEndY - 14} {midX + 4},{topEndY - 14} {midX + 4},{topY + 12}"), cad.CadCool, 1.0, null, Dash32);
        }
        if (m.HasProBladeLep)
        {
            AddLine(c, topL, topY + 2, topL + 4, topEndY - 8, cad.CadInk, 3.0);
            AddText(c, topL - 6, topY + 16, "LEP", cad.CadInk, 6.8, bold: true, align: "end");
        }
        if (m.HasSerratedBlades)
        {
            AddPolyline(c, FormattableString.Invariant($"{topR - 1},{topY + 8} {topR + 4},{topY + 12} {topR - 1.5},{topY + 17} {topR + 3.5},{topY + 21} {topR - 2},{topY + 26} {topR + 3},{topY + 30} {topR - 2.5},{topY + 35} {topR + 2.5},{topY + 39}"), cad.CadInk, 1.0);
            AddText(c, topR + 6, topY + 6, "SER-TE", cad.CadInk, 6.4, bold: true, align: "start");
        }
        AddPolygon(c, FormattableString.Invariant($"{topL + 4},{botTopY} {topR - 4},{botTopY} {topR},{botEndY} {topL},{botEndY}"), cad.CadShellFill, cad.CadInk, 1.4);
        if (m.PitchFeathered)
        {
            double bm = botTopY + (botEndY - botTopY) * 0.42;
            AddLine(c, topL + 3, bm, topR - 3, bm + 9, cad.CadSub, 1.0);
        }
    }
}
