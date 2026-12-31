using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Debug;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Rendering;

public enum SiteWindSparkMode
{
    On = 0,
    OnWithLines = 1,
    Hide = 2
}

/// <summary>
/// Shared 3-theme palette for the 2D Site Layout wake-cone canvas and its translucent wind sparkline overlay.
/// </summary>
public sealed record WakeMapThemePalette(
    SolidColorBrush EmptyBrush,
    SolidColorBrush GridBrush,
    SolidColorBrush FeederBrush,
    SolidColorBrush LotoBgBrush,
    SolidColorBrush LotoBorderBrush,
    SolidColorBrush LotoStrokeBrush,
    SolidColorBrush LotoTextBrush,
    SolidColorBrush NodeBorderBrush,
    SolidColorBrush RunningNodeFillBrush,
    SolidColorBrush NodeSelectedStrokeBrush,
    SolidColorBrush LabelBrush,
    SolidColorBrush BladeActiveBrush,
    SolidColorBrush BladeIdleBrush,
    SolidColorBrush BladeSelectedBrush,
    SolidColorBrush CompassFillBrush,
    SolidColorBrush CompassStrokeBrush,
    SolidColorBrush ArrowBrush,
    SolidColorBrush ReadoutBgBrush,
    SolidColorBrush ReadoutBorderBrush,
    SolidColorBrush ReadoutFgBrush,
    Color WakeNominalRgb,
    Color WakeAggressiveRgb,
    Color WakeQuietRgb,
    SolidColorBrush HistWindLineBrush,
    SolidColorBrush HistMwLineBrush,
    SolidColorBrush HistBandLowFill,
    SolidColorBrush HistBandLowLine,
    SolidColorBrush HistBandNomFill,
    SolidColorBrush HistBandNomLine,
    SolidColorBrush HistBandUpperFill,
    SolidColorBrush HistBandUpperLine,
    SolidColorBrush HistBandCritFill,
    SolidColorBrush HistBandCritLine,
    SolidColorBrush SparkBgBrush,
    SolidColorBrush SparkBorderBrush,
    SolidColorBrush SparkNeutralFillBrush,
    SolidColorBrush SparkNeutralStrokeBrush,
    SolidColorBrush SparkCutOutFillBrush,
    SolidColorBrush SparkCutOutStrokeBrush,
    SolidColorBrush SparkGapTraceBrush,
    SolidColorBrush SparkRefLineBrush,
    SolidColorBrush SparkCutOutRefBrush);

/// <summary>
/// Reusable, theme-aware 2D site layout and wake-cone canvas renderer shared by
/// MainWindow and the standalone SiteMapPopoutWindow wallboard.
/// </summary>
public sealed class SiteWakeMapRenderer
{
    private static readonly WakeMapThemePalette DarkPalette = new(
        EmptyBrush: FreezeBrush(Color.FromRgb(148, 163, 184)),
        GridBrush: FreezeBrush(Color.FromArgb(30, 148, 163, 184)),
        FeederBrush: FreezeBrush(Color.FromArgb(130, 88, 164, 214)),
        LotoBgBrush: FreezeBrush(Color.FromArgb(220, 48, 56, 66)),
        LotoBorderBrush: FreezeBrush(Color.FromRgb(162, 173, 184)),
        LotoStrokeBrush: FreezeBrush(Color.FromRgb(213, 220, 227)),
        LotoTextBrush: FreezeBrush(Color.FromRgb(213, 220, 227)),
        NodeBorderBrush: FreezeBrush(Color.FromRgb(14, 17, 20)),
        RunningNodeFillBrush: FreezeBrush(Color.FromRgb(200, 210, 220)),
        NodeSelectedStrokeBrush: FreezeBrush(Color.FromRgb(245, 247, 249)),
        LabelBrush: FreezeBrush(Color.FromRgb(213, 220, 227)),
        BladeActiveBrush: FreezeBrush(Color.FromRgb(226, 232, 240)),
        BladeIdleBrush: FreezeBrush(Color.FromRgb(126, 139, 152)),
        BladeSelectedBrush: FreezeBrush(Color.FromRgb(88, 164, 214)),
        CompassFillBrush: FreezeBrush(Color.FromArgb(215, 23, 27, 32)),
        CompassStrokeBrush: FreezeBrush(Color.FromRgb(93, 107, 123)),
        ArrowBrush: FreezeBrush(Color.FromRgb(224, 154, 43)),
        ReadoutBgBrush: FreezeBrush(Color.FromArgb(225, 14, 17, 20)),
        ReadoutBorderBrush: FreezeBrush(Color.FromRgb(65, 75, 86)),
        ReadoutFgBrush: FreezeBrush(Color.FromRgb(213, 220, 227)),
        WakeNominalRgb: Color.FromRgb(108, 122, 137),
        WakeAggressiveRgb: Color.FromRgb(224, 154, 43),
        WakeQuietRgb: Color.FromRgb(88, 164, 214),
        HistWindLineBrush: FreezeBrush(Color.FromRgb(224, 154, 43)),
        HistMwLineBrush: FreezeBrush(Color.FromRgb(78, 173, 115)),
        HistBandLowFill: FreezeBrush(Color.FromArgb(46, 88, 164, 214)),
        HistBandLowLine: FreezeBrush(Color.FromArgb(72, 88, 164, 214)),
        HistBandNomFill: FreezeBrush(Color.FromArgb(34, 78, 173, 115)),
        HistBandNomLine: FreezeBrush(Color.FromArgb(64, 78, 173, 115)),
        HistBandUpperFill: FreezeBrush(Color.FromArgb(42, 224, 154, 43)),
        HistBandUpperLine: FreezeBrush(Color.FromArgb(74, 224, 154, 43)),
        HistBandCritFill: FreezeBrush(Color.FromArgb(52, 207, 52, 60)),
        HistBandCritLine: FreezeBrush(Color.FromArgb(84, 207, 52, 60)),
        SparkBgBrush: FreezeBrush(Colors.Transparent),
        SparkBorderBrush: FreezeBrush(Colors.Transparent),
        SparkNeutralFillBrush: FreezeBrush(Color.FromArgb(48, 108, 122, 137)),
        SparkNeutralStrokeBrush: FreezeBrush(Color.FromArgb(148, 148, 163, 184)),
        SparkCutOutFillBrush: FreezeBrush(Color.FromArgb(78, 207, 52, 60)),
        SparkCutOutStrokeBrush: FreezeBrush(Color.FromArgb(196, 207, 52, 60)),
        SparkGapTraceBrush: FreezeBrush(Color.FromArgb(95, 112, 126, 140)),
        SparkRefLineBrush: FreezeBrush(Color.FromArgb(100, 148, 163, 184)),
        SparkCutOutRefBrush: FreezeBrush(Color.FromArgb(135, 207, 52, 60)));

    private static readonly WakeMapThemePalette LightPalette = new(
        EmptyBrush: FreezeBrush(Color.FromRgb(71, 83, 94)),
        GridBrush: FreezeBrush(Color.FromArgb(45, 133, 145, 158)),
        FeederBrush: FreezeBrush(Color.FromArgb(165, 24, 90, 135)),
        LotoBgBrush: FreezeBrush(Color.FromArgb(230, 223, 228, 232)),
        LotoBorderBrush: FreezeBrush(Color.FromRgb(110, 122, 134)),
        LotoStrokeBrush: FreezeBrush(Color.FromRgb(79, 89, 100)),
        LotoTextBrush: FreezeBrush(Color.FromRgb(30, 38, 46)),
        NodeBorderBrush: FreezeBrush(Color.FromRgb(27, 36, 45)),
        RunningNodeFillBrush: FreezeBrush(Color.FromRgb(62, 74, 86)),
        NodeSelectedStrokeBrush: FreezeBrush(Color.FromRgb(24, 90, 135)),
        LabelBrush: FreezeBrush(Color.FromRgb(21, 26, 31)),
        BladeActiveBrush: FreezeBrush(Color.FromRgb(30, 41, 59)),
        BladeIdleBrush: FreezeBrush(Color.FromRgb(110, 122, 134)),
        BladeSelectedBrush: FreezeBrush(Color.FromRgb(24, 90, 135)),
        CompassFillBrush: FreezeBrush(Color.FromArgb(235, 231, 235, 239)),
        CompassStrokeBrush: FreezeBrush(Color.FromRgb(133, 145, 158)),
        ArrowBrush: FreezeBrush(Color.FromRgb(180, 83, 9)),
        ReadoutBgBrush: FreezeBrush(Color.FromArgb(240, 255, 255, 255)),
        ReadoutBorderBrush: FreezeBrush(Color.FromRgb(133, 145, 158)),
        ReadoutFgBrush: FreezeBrush(Color.FromRgb(21, 26, 31)),
        WakeNominalRgb: Color.FromRgb(92, 107, 122),
        WakeAggressiveRgb: Color.FromRgb(180, 83, 9),
        WakeQuietRgb: Color.FromRgb(24, 90, 135),
        HistWindLineBrush: FreezeBrush(Color.FromRgb(180, 83, 9)),
        HistMwLineBrush: FreezeBrush(Color.FromRgb(30, 107, 62)),
        HistBandLowFill: FreezeBrush(Color.FromArgb(34, 24, 90, 135)),
        HistBandLowLine: FreezeBrush(Color.FromArgb(72, 24, 90, 135)),
        HistBandNomFill: FreezeBrush(Color.FromArgb(28, 30, 107, 62)),
        HistBandNomLine: FreezeBrush(Color.FromArgb(62, 30, 107, 62)),
        HistBandUpperFill: FreezeBrush(Color.FromArgb(36, 214, 129, 0)),
        HistBandUpperLine: FreezeBrush(Color.FromArgb(76, 214, 129, 0)),
        HistBandCritFill: FreezeBrush(Color.FromArgb(36, 201, 36, 45)),
        HistBandCritLine: FreezeBrush(Color.FromArgb(76, 201, 36, 45)),
        SparkBgBrush: FreezeBrush(Colors.Transparent),
        SparkBorderBrush: FreezeBrush(Colors.Transparent),
        SparkNeutralFillBrush: FreezeBrush(Color.FromArgb(48, 92, 107, 122)),
        SparkNeutralStrokeBrush: FreezeBrush(Color.FromArgb(148, 71, 83, 94)),
        SparkCutOutFillBrush: FreezeBrush(Color.FromArgb(76, 201, 36, 45)),
        SparkCutOutStrokeBrush: FreezeBrush(Color.FromArgb(192, 201, 36, 45)),
        SparkGapTraceBrush: FreezeBrush(Color.FromArgb(95, 99, 112, 124)),
        SparkRefLineBrush: FreezeBrush(Color.FromArgb(105, 92, 107, 122)),
        SparkCutOutRefBrush: FreezeBrush(Color.FromArgb(135, 201, 36, 45)));

    private static readonly WakeMapThemePalette WarmPalette = new(
        EmptyBrush: FreezeBrush(Color.FromRgb(79, 75, 69)),
        GridBrush: FreezeBrush(Color.FromArgb(50, 139, 134, 126)),
        FeederBrush: FreezeBrush(Color.FromArgb(165, 44, 94, 128)),
        LotoBgBrush: FreezeBrush(Color.FromArgb(232, 221, 216, 208)),
        LotoBorderBrush: FreezeBrush(Color.FromRgb(111, 107, 100)),
        LotoStrokeBrush: FreezeBrush(Color.FromRgb(82, 78, 72)),
        LotoTextBrush: FreezeBrush(Color.FromRgb(36, 33, 29)),
        NodeBorderBrush: FreezeBrush(Color.FromRgb(36, 33, 29)),
        RunningNodeFillBrush: FreezeBrush(Color.FromRgb(79, 75, 69)),
        NodeSelectedStrokeBrush: FreezeBrush(Color.FromRgb(44, 94, 128)),
        LabelBrush: FreezeBrush(Color.FromRgb(31, 29, 26)),
        BladeActiveBrush: FreezeBrush(Color.FromRgb(36, 33, 29)),
        BladeIdleBrush: FreezeBrush(Color.FromRgb(111, 107, 100)),
        BladeSelectedBrush: FreezeBrush(Color.FromRgb(44, 94, 128)),
        CompassFillBrush: FreezeBrush(Color.FromArgb(238, 223, 219, 212)),
        CompassStrokeBrush: FreezeBrush(Color.FromRgb(139, 134, 126)),
        ArrowBrush: FreezeBrush(Color.FromRgb(138, 81, 0)),
        ReadoutBgBrush: FreezeBrush(Color.FromArgb(242, 236, 233, 227)),
        ReadoutBorderBrush: FreezeBrush(Color.FromRgb(139, 134, 126)),
        ReadoutFgBrush: FreezeBrush(Color.FromRgb(31, 29, 26)),
        WakeNominalRgb: Color.FromRgb(107, 102, 94),
        WakeAggressiveRgb: Color.FromRgb(180, 96, 12),
        WakeQuietRgb: Color.FromRgb(44, 94, 128),
        HistWindLineBrush: FreezeBrush(Color.FromRgb(138, 81, 0)),
        HistMwLineBrush: FreezeBrush(Color.FromRgb(61, 107, 79)),
        HistBandLowFill: FreezeBrush(Color.FromArgb(32, 44, 94, 128)),
        HistBandLowLine: FreezeBrush(Color.FromArgb(72, 44, 94, 128)),
        HistBandNomFill: FreezeBrush(Color.FromArgb(26, 107, 102, 94)),
        HistBandNomLine: FreezeBrush(Color.FromArgb(62, 107, 102, 94)),
        HistBandUpperFill: FreezeBrush(Color.FromArgb(38, 196, 122, 18)),
        HistBandUpperLine: FreezeBrush(Color.FromArgb(76, 196, 122, 18)),
        HistBandCritFill: FreezeBrush(Color.FromArgb(38, 186, 50, 56)),
        HistBandCritLine: FreezeBrush(Color.FromArgb(76, 186, 50, 56)),
        SparkBgBrush: FreezeBrush(Colors.Transparent),
        SparkBorderBrush: FreezeBrush(Colors.Transparent),
        SparkNeutralFillBrush: FreezeBrush(Color.FromArgb(52, 107, 102, 94)),
        SparkNeutralStrokeBrush: FreezeBrush(Color.FromArgb(150, 79, 75, 69)),
        SparkCutOutFillBrush: FreezeBrush(Color.FromArgb(78, 186, 50, 56)),
        SparkCutOutStrokeBrush: FreezeBrush(Color.FromArgb(196, 186, 50, 56)),
        SparkGapTraceBrush: FreezeBrush(Color.FromArgb(95, 109, 104, 96)),
        SparkRefLineBrush: FreezeBrush(Color.FromArgb(110, 107, 102, 94)),
        SparkCutOutRefBrush: FreezeBrush(Color.FromArgb(140, 186, 50, 56)));

    public static WakeMapThemePalette ActivePalette => ScadaThemeManager.CurrentMode switch
    {
        UiThemeMode.WinCcLight => LightPalette,
        UiThemeMode.Warm => WarmPalette,
        _ => DarkPalette
    };

    private static readonly FontFamily ConsolasFont = new("Consolas");
    private static readonly DoubleCollection FeederDash = FreezeDash(4, 3);
    private static readonly DoubleCollection CommsLossDash = FreezeDash(2.5, 2.0);
    private static readonly Dictionary<uint, SolidColorBrush> DynamicBrushCache = new();
    private static readonly string[] CardinalDirections = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];

    private long _lastDrawTimestamp;
    private string? _lastFingerprint;

    public void ResetThrottle()
    {
        _lastFingerprint = null;
        _lastDrawTimestamp = 0;
    }

    private static HashSet<string>? BuildDownTurbineIdSet(ScadaSnapshot snapshot)
    {
        if (snapshot.SystemHealth is not { Count: > 0 }) return null;
        HashSet<string>? set = null;
        for (int i = 0; i < snapshot.SystemHealth.Count; i++)
        {
            var h = snapshot.SystemHealth[i];
            if (h.HealthState is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT
                && h.ModuleId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
            {
                int secondDash = h.ModuleId.IndexOf('-', 4);
                if (secondDash > 4)
                {
                    set ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(h.ModuleId[..secondDash]);
                }
            }
        }
        return set;
    }

    public static double ComputeTurbineMapHeadingDeg(TurbineUnitState t, double windDirDeg)
    {
        double rawHeading = t.Telemetry is not null
            ? t.Telemetry.YawAngleDeg
            : (windDirDeg + t.WakeSteeringOffsetDeg);
        return ((rawHeading % 360.0) + 360.0) % 360.0;
    }

    public static string ToCardinalDirection(double deg)
    {
        int idx = (int)Math.Round(((deg % 360.0 + 360.0) % 360.0) / 22.5) % 16;
        return CardinalDirections[idx];
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static DoubleCollection FreezeDash(double on, double off) =>
        Theme.ScadaThemePalette.FreezeDash(on, off);

    private static SolidColorBrush GetCachedWakeBrush(byte a, byte r, byte g, byte b)
    {
        uint key = ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
        if (!DynamicBrushCache.TryGetValue(key, out var brush))
        {
            brush = FreezeBrush(Color.FromArgb(a, r, g, b));
            DynamicBrushCache[key] = brush;
        }
        return brush;
    }

    public void Render(
        Canvas canvas,
        ScadaSnapshot snapshot,
        string? selectedTurbineId,
        int wakeConeMode,
        double zoom,
        double panX,
        double panY,
        double speedMultiplier,
        bool force = true,
        Action<string, MouseButtonEventArgs>? onTurbineClick = null,
        IReadOnlyList<HistorianSample>? windHistory = null,
        SiteWindSparkMode windSparkMode = SiteWindSparkMode.On,
        Action? onWindSparkClick = null)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 40 || h < 40) return;

        var turbines = snapshot.TurbineFleet.Turbines;
        var activeConst = snapshot.WorkEmergency.ActiveConstructionProject;
        bool hasNewPadBuild = activeConst is not null
            && activeConst.ProjectKind == ConstructionProjectKind.NEW_PAD
            && !turbines.Any(t => string.Equals(t.TurbineId, activeConst.TurbineId, StringComparison.OrdinalIgnoreCase));

        // High-speed numeric redraw throttling: skip steady-state numeric-only rebuilds at 10x-100x,
        // while redrawing immediately on selection, zoom/pan, wake mode, wind direction, or state transitions.
        int minNumericIntervalMs = speedMultiplier >= 50
            ? 350
            : (speedMultiplier >= 10 ? 150 : 0);
        var downTurbineIds = BuildDownTurbineIdSet(snapshot);
        string structuralFp = BuildStructuralFingerprint(w, h, snapshot, turbines, downTurbineIds, selectedTurbineId, wakeConeMode, zoom, panX, panY, windHistory, windSparkMode);
        long nowStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!force
            && minNumericIntervalMs > 0
            && canvas.Children.Count > 0
            && string.Equals(_lastFingerprint, structuralFp, StringComparison.Ordinal)
            && _lastDrawTimestamp != 0
            && System.Diagnostics.Stopwatch.GetElapsedTime(_lastDrawTimestamp, nowStamp).TotalMilliseconds < minNumericIntervalMs)
        {
            return;
        }

        _lastFingerprint = structuralFp;
        _lastDrawTimestamp = nowStamp;

        var pal = ActivePalette;
        canvas.Children.Clear();
        if (turbines.Count == 0 && !hasNewPadBuild)
        {
            var emptyText = new TextBlock
            {
                Text = "0 Turbines Commissioned. Open Construction... to build Pad #1.",
                Foreground = pal.EmptyBrush,
                FontFamily = ConsolasFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center
            };
            emptyText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(emptyText, Math.Max(16, (w - emptyText.DesiredSize.Width) * 0.5));
            Canvas.SetTop(emptyText, Math.Max(16, (h - emptyText.DesiredSize.Height) * 0.5));
            canvas.Children.Add(emptyText);
            TryDrawWindSparkOverlay(canvas, w, h, pal, windHistory, windSparkMode, onWindSparkClick);
            return;
        }

        double minX, maxX, minY, maxY;
        if (turbines.Count > 0)
        {
            minX = turbines.Min(t => t.Position.XM);
            maxX = turbines.Max(t => t.Position.XM);
            minY = turbines.Min(t => t.Position.YM);
            maxY = turbines.Max(t => t.Position.YM);
            if (activeConst is not null)
            {
                minX = Math.Min(minX, activeConst.Position.XM);
                maxX = Math.Max(maxX, activeConst.Position.XM);
                minY = Math.Min(minY, activeConst.Position.YM);
                maxY = Math.Max(maxY, activeConst.Position.YM);
            }
        }
        else
        {
            minX = maxX = activeConst!.Position.XM;
            minY = maxY = activeConst!.Position.YM;
        }
        minX -= 250;
        maxX += 250;
        minY -= 250;
        maxY += 250;
        double spanX = Math.Max(1.0, maxX - minX);
        double spanY = Math.Max(1.0, maxY - minY);

        double pad = 34.0;
        double baseScale = Math.Min((w - 2 * pad) / spanX, (h - 2 * pad) / spanY);
        double scale = baseScale * zoom;
        double offsetX = (w - (spanX * scale)) / 2.0 + panX;
        double offsetY = (h - (spanY * scale)) / 2.0 - panY;

        Point ToScreen(double xm, double ym) => new(
            offsetX + ((xm - minX) * scale),
            h - (offsetY + ((ym - minY) * scale)));

        // Subtle grid lines.
        for (int i = 1; i < 6; i++)
        {
            canvas.Children.Add(new Line { X1 = w * i / 6.0, Y1 = 0, X2 = w * i / 6.0, Y2 = h, Stroke = pal.GridBrush, StrokeThickness = 1, IsHitTestVisible = false });
            canvas.Children.Add(new Line { X1 = 0, Y1 = h * i / 6.0, X2 = w, Y2 = h * i / 6.0, Stroke = pal.GridBrush, StrokeThickness = 1, IsHitTestVisible = false });
        }

        // Transparent borderless Wind Spark sits flush at the bottom behind feeders, wakes & turbines.
        var sparkRect = TryDrawWindSparkOverlay(canvas, w, h, pal, windHistory, windSparkMode, onWindSparkClick);

        // Draw MV feeder collector lines (ordered along each feeder's principal axis).
        foreach (var group in turbines.GroupBy(t => t.FeederId))
        {
            double feederSpanX = group.Max(static t => t.Position.XM) - group.Min(static t => t.Position.XM);
            double feederSpanY = group.Max(static t => t.Position.YM) - group.Min(static t => t.Position.YM);
            var ordered = feederSpanY > feederSpanX
                ? group.OrderBy(static t => t.Position.YM).ThenBy(static t => t.Position.XM).ToList()
                : group.OrderBy(static t => t.Position.XM).ThenBy(static t => t.Position.YM).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                var p1 = ToScreen(ordered[i - 1].Position.XM, ordered[i - 1].Position.YM);
                var p2 = ToScreen(ordered[i].Position.XM, ordered[i].Position.YM);
                var feederLine = new Line
                {
                    X1 = p1.X,
                    Y1 = p1.Y,
                    X2 = p2.X,
                    Y2 = p2.Y,
                    Stroke = pal.FeederBrush,
                    StrokeThickness = 2.0,
                    StrokeDashArray = FeederDash
                };
                DebugTag.ApplyDynamicTooltip(
                    feederLine,
                    $"WP-MAP-FEEDER-{group.Key}-{i}",
                    $"MV Collector Segment ({group.Key}: {ordered[i - 1].TurbineId} -> {ordered[i].TurbineId})",
                    showPlayerTipWhenNormal: false);
                canvas.Children.Add(feederLine);
            }
        }

        // Canonical screen-space projection (+X East, +Y South) of WakeConeGeometry.ComputeWorldWakeBasis
        // so visual wake-cone yaw deflection stays strictly 1:1 aligned with WeatherSiteEngine wake physics.
        var (downX, downYScreen, perpX, perpY) = WakeConeGeometry.ComputeScreenWakeBasis(snapshot.WeatherSite.WindDirectionDeg);

        // Draw dynamic wake cones for spinning turbines using the exact shared WakeConeGeometry contract.
        double freeWindMps = snapshot.WeatherSite.FreeStreamWindSpeedMps;
        if (wakeConeMode != 2)
        {
            foreach (var t in turbines)
            {
                if (wakeConeMode == 1 && !string.Equals(t.TurbineId, selectedTurbineId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!WakeConeGeometry.ProducesWake(t, freeWindMps)
                    || t.ActivePowerMw <= 0.05
                    || (t.Telemetry is { } wt && wt.RotorRpm <= 0.5))
                {
                    continue;
                }
                var spec = PitchAlgorithmCatalog.Get(t.PitchAlgorithm);
                var cone = WakeConeGeometry.ComputeCone(t);
                var (sDownX, sDownYScreen, sPerpX, sPerpY) = WakeConeGeometry.ComputeSteeredWakeBasis(
                    t.WakeSteeringOffsetDeg,
                    downX,
                    downYScreen,
                    perpX,
                    perpY);
                var origin = ToScreen(t.Position.XM, t.Position.YM);
                double coneLenPx = cone.LengthM * scale;
                double halfStart = Math.Max(4.0, cone.StartHalfWidthM * scale);
                double halfEnd = Math.Max(halfStart, cone.EndHalfWidthM * scale);

                byte fillAlpha = (byte)Math.Clamp((int)Math.Round(45.0 * spec.WakeDepthScale), 28, 105);
                byte strokeAlpha = (byte)Math.Clamp((int)Math.Round(88.0 * spec.WakeDepthScale), 58, 180);
                Color baseWakeColor = t.PitchAlgorithm switch
                {
                    PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => pal.WakeAggressiveRgb,
                    PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR or PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED => pal.WakeQuietRgb,
                    _ => pal.WakeNominalRgb
                };

                var poly = new Polygon
                {
                    Fill = GetCachedWakeBrush(fillAlpha, baseWakeColor.R, baseWakeColor.G, baseWakeColor.B),
                    Stroke = GetCachedWakeBrush(strokeAlpha, baseWakeColor.R, baseWakeColor.G, baseWakeColor.B),
                    StrokeThickness = t.PitchAlgorithm == PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT ? 1.6 : 1.0,
                    Points =
                    [
                        new Point(origin.X + sPerpX * halfStart, origin.Y + sPerpY * halfStart),
                        new Point(origin.X + sDownX * coneLenPx + sPerpX * halfEnd, origin.Y + sDownYScreen * coneLenPx + sPerpY * halfEnd),
                        new Point(origin.X + sDownX * coneLenPx - sPerpX * halfEnd, origin.Y + sDownYScreen * coneLenPx - sPerpY * halfEnd),
                        new Point(origin.X - sPerpX * halfStart, origin.Y - sPerpY * halfStart)
                    ]
                };
                string yawNote = Math.Abs(t.WakeSteeringOffsetDeg) >= 0.5
                    ? $" • Yaw Steering {t.WakeSteeringOffsetDeg:+0.#;-0.#}°"
                    : string.Empty;
                DebugTag.ApplyDynamicTooltip(
                    poly,
                    $"WP-MAP-WAKE-{t.TurbineId}",
                    $"Downstream Wake Cone for {t.TurbineId} [{spec.DisplayName}]: Reach {cone.LengthM:F0} m ({spec.WakeRangeScale:F2}x), Width {spec.WakeWidthScale:F2}x, Depth {spec.WakeDepthScale:F2}x{yawNote} (Wind {snapshot.WeatherSite.WindDirectionDeg:F0}°)",
                    showPlayerTipWhenNormal: true);
                canvas.Children.Add(poly);
            }
        }

        // Defer turbine labels until after nodes and the wind compass are placed so dense maps de-clutter cleanly.
        var pendingLabels = new List<(TurbineUnitState Turbine, Point Pt, bool Selected, bool IsLoto, bool IsCommsLoss, bool IsAbnormal, double SelectionRingRadius)>(turbines.Count);

        // Draw clickable turbine nodes with upwind rotor blade diameter lines scaled to each model's RotorDiameterM.
        foreach (var t in turbines)
        {
            var pt = ToScreen(t.Position.XM, t.Position.YM);
            bool selected = !string.IsNullOrWhiteSpace(selectedTurbineId)
                && string.Equals(t.TurbineId, selectedTurbineId, StringComparison.OrdinalIgnoreCase);
            bool isCommsLoss = !t.PlcHeartbeatOk || (downTurbineIds is not null && downTurbineIds.Contains(t.TurbineId));
            var tier = TurbineStatusFormatter.ClassifyVisualTier(t);
            bool isLoto = tier == TurbineVisualTier.Loto;
            bool isAbnormal = isCommsLoss || tier is TurbineVisualTier.Loto
                or TurbineVisualTier.Warning
                or TurbineVisualTier.Critical
                or TurbineVisualTier.ConstrainedOrTransition;
            bool isSpinning = WakeConeGeometry.ProducesWake(t) && t.ActivePowerMw > 0.01 && !isLoto && !isCommsLoss;
            bool isRunningNominal = !isCommsLoss && tier == TurbineVisualTier.NormalOperating;
            bool isParkedOrIdle = !isCommsLoss && tier == TurbineVisualTier.Resting;
            var themePal = ScadaThemeManager.CurrentPalette;
            const double innerRadius = 8.5;
            const double bladeThickness = 2.2;
            const double selectionRingRadius = 12.0;

            if (isLoto)
            {
                var lotoBackdrop = new Border
                {
                    Background = themePal.LotoZebraBrush,
                    BorderBrush = pal.LotoStrokeBrush,
                    BorderThickness = new Thickness(1.5),
                    CornerRadius = new CornerRadius(0),
                    Width = 26,
                    Height = 26,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(lotoBackdrop, pt.X - 13);
                Canvas.SetTop(lotoBackdrop, pt.Y - 13);
                canvas.Children.Add(lotoBackdrop);
            }

            if (selected)
            {
                var selectionRing = new Ellipse
                {
                    Width = selectionRingRadius * 2.0,
                    Height = selectionRingRadius * 2.0,
                    Fill = Brushes.Transparent,
                    Stroke = pal.NodeSelectedStrokeBrush,
                    StrokeThickness = 2.0,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(selectionRing, pt.X - selectionRingRadius);
                Canvas.SetTop(selectionRing, pt.Y - selectionRingRadius);
                canvas.Children.Add(selectionRing);
            }

            string capturedId = t.TurbineId;
            double rotorDiamM = t.RotorDiameterM > 1.0 ? t.RotorDiameterM : 110.0;
            double minHalfSpanPx = innerRadius + 2.5 + Math.Clamp((rotorDiamM - 70.0) * 0.14, 1.0, 26.0);
            double halfBladePx = Math.Clamp(Math.Max(rotorDiamM * 0.5 * scale, minHalfSpanPx), 12.0, 76.0);
            double headingDeg = ComputeTurbineMapHeadingDeg(t, snapshot.WeatherSite.WindDirectionDeg);
            double headingRad = headingDeg * Math.PI / 180.0;
            double frontX = Math.Sin(headingRad);
            double frontY = -Math.Cos(headingRad);
            double bladeDirX = Math.Cos(headingRad);
            double bladeDirY = Math.Sin(headingRad);

            double innerStroke = isLoto ? 1.6 : 1.0;
            const double touchDist = innerRadius + 0.5 + (bladeThickness * 0.5);
            double hubX = pt.X + (frontX * touchDist);
            double hubY = pt.Y + (frontY * touchDist);
            Brush bladeStroke = isSpinning ? pal.BladeActiveBrush : pal.BladeIdleBrush;

            var bladeLine = new Line
            {
                X1 = hubX - (bladeDirX * halfBladePx),
                Y1 = hubY - (bladeDirY * halfBladePx),
                X2 = hubX + (bladeDirX * halfBladePx),
                Y2 = hubY + (bladeDirY * halfBladePx),
                Stroke = bladeStroke,
                StrokeThickness = bladeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Cursor = onTurbineClick is not null ? Cursors.Hand : Cursors.Arrow
            };
            if (onTurbineClick is not null)
            {
                bladeLine.MouseLeftButtonDown += (_, args) => onTurbineClick(capturedId, args);
            }
            DebugTag.ApplyDynamicTooltip(
                bladeLine,
                $"WP-MAP-BLADE-{t.TurbineId}",
                $"Rotor Span for {t.TurbineId}: {rotorDiamM:F0} m diameter | Heading {headingDeg:F0}°",
                showPlayerTipWhenNormal: false);
            canvas.Children.Add(bladeLine);

            var node = new Ellipse
            {
                Width = innerRadius * 2.0,
                Height = innerRadius * 2.0,
                Fill = isCommsLoss
                    ? pal.BladeIdleBrush
                    : (isLoto || isParkedOrIdle
                        ? themePal.BgWell
                        : (isRunningNominal
                            ? pal.RunningNodeFillBrush
                            : TurbineStatusFormatter.ResolveTierTextBrush(tier))),
                Stroke = isLoto
                    ? pal.LotoStrokeBrush
                    : (isCommsLoss
                        ? themePal.AccentWarn
                        : (isParkedOrIdle ? pal.BladeIdleBrush : pal.NodeBorderBrush)),
                StrokeThickness = isCommsLoss ? 1.8 : (isParkedOrIdle ? 1.6 : innerStroke),
                StrokeDashArray = isCommsLoss ? CommsLossDash : null,
                Cursor = onTurbineClick is not null ? Cursors.Hand : Cursors.Arrow
            };
            string tipState = isLoto
                ? "LOTO LOCKED OUT"
                : (TurbineStatusFormatter.IsThermalAlertDerate(t)
                    ? "THERMAL ALERT"
                    : (t.OperationalState == TurbineOperationalState.DERATED
                        ? $"DERATED {t.DerateCapPct:F0}%"
                        : (t.OperationalState == TurbineOperationalState.CURTAILMENT ? "CURTAILED" : t.OperationalState.ToString())));
            DebugTag.ApplyDynamicTooltip(
                node,
                $"WP-MAP-NODE-{t.TurbineId}",
                isCommsLoss
                    ? $"Turbine {t.TurbineId} (COMMS LOSS): --- | Rotor {rotorDiamM:F0} m | Feeder: {t.FeederId}"
                    : $"Turbine {t.TurbineId} ({tipState}): {t.ActivePowerMw:F2} MW | Rotor {rotorDiamM:F0} m | Feeder: {t.FeederId}",
                showPlayerTipWhenNormal: true);
            if (onTurbineClick is not null)
            {
                node.MouseLeftButtonDown += (_, args) => onTurbineClick(capturedId, args);
            }
            Canvas.SetLeft(node, pt.X - innerRadius);
            Canvas.SetTop(node, pt.Y - innerRadius);
            canvas.Children.Add(node);

            if (isLoto)
            {
                var padlock = LotoVisualHelper.CreatePadlockBadge(12.0, themePal);
                Canvas.SetLeft(padlock, pt.X + 4.0);
                Canvas.SetTop(padlock, pt.Y - 15.0);
                canvas.Children.Add(padlock);
            }

            pendingLabels.Add((t, pt, selected, isLoto, isCommsLoss, isAbnormal, selectionRingRadius));
        }

        // Playtest #11: Render active construction pad (NEW_PAD or REPOWER_EXISTING) as a crisp black/yellow diagonal zebra-striped square.
        if (activeConst is not null)
        {
            var cPt = ToScreen(activeConst.Position.XM, activeConst.Position.YM);
            double sq = 22.0;
            var zebraBrush = new DrawingBrush
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 8, 8),
                ViewportUnits = BrushMappingMode.Absolute,
                Drawing = new DrawingGroup
                {
                    Children =
                    {
                        new GeometryDrawing(
                            FreezeBrush(Color.FromRgb(0xF5, 0xC4, 0x00)),
                            null,
                            new RectangleGeometry(new Rect(0, 0, 8, 8))),
                        new GeometryDrawing(
                            FreezeBrush(Color.FromRgb(0x18, 0x1A, 0x1E)),
                            null,
                            Geometry.Parse("M 0,8 L 4,8 L 8,4 L 8,0 Z M 0,0 L 0,4 L 4,0 Z"))
                    }
                }
            };
            zebraBrush.Freeze();
            var buildSquare = new Rectangle
            {
                Width = sq,
                Height = sq,
                Fill = zebraBrush,
                Stroke = FreezeBrush(Color.FromRgb(0x18, 0x1A, 0x1E)),
                StrokeThickness = 1.8
            };
            string buildTip = $"{activeConst.TurbineId} ({activeConst.ProjectKind}): {activeConst.Stage} ({activeConst.StageTicksRemaining} min left)"
                + (string.IsNullOrWhiteSpace(activeConst.GateBlockedReason) ? string.Empty : $"\nHold: {activeConst.GateBlockedReason}");
            DebugTag.ApplyDynamicTooltip(
                buildSquare,
                $"WP-MAP-BUILD-{activeConst.TurbineId}",
                buildTip,
                showPlayerTipWhenNormal: true);
            Canvas.SetLeft(buildSquare, cPt.X - sq * 0.5);
            Canvas.SetTop(buildSquare, cPt.Y - sq * 0.5);
            canvas.Children.Add(buildSquare);

            var buildThemePal = ScadaThemeManager.CurrentPalette;
            var buildLabelBg = new Border
            {
                Background = buildThemePal.BgWell,
                BorderBrush = buildThemePal.BorderMinor,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(3, 1, 3, 1),
                Child = new TextBlock
                {
                    Text = activeConst.Stage == ConstructionStage.DEMOBILIZING
                        ? $"{activeConst.TurbineId} · DEMOB"
                        : $"{activeConst.TurbineId} · BUILD",
                    FontFamily = ConsolasFont,
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = buildThemePal.TextPrimary
                }
            };
            buildLabelBg.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(buildLabelBg, cPt.X - buildLabelBg.DesiredSize.Width * 0.5);
            Canvas.SetTop(buildLabelBg, cPt.Y + sq * 0.5 + 3.0);
            canvas.Children.Add(buildLabelBg);
        }

        // Draw live wind speed & direction readout above the enlarged 62x62 wind compass at top-right.
        double avgWindMps = snapshot.WeatherSite.TurbineWindSamples.Count > 0
            ? snapshot.WeatherSite.TurbineWindSamples.Values.Average(s => s.EffectiveWindSpeedMps)
            : snapshot.WeatherSite.FreeStreamWindSpeedMps;
        double windDirDeg = snapshot.WeatherSite.WindDirectionDeg;
        string cardinal = ToCardinalDirection(windDirDeg);

        var compassReadout = new Border
        {
            Background = pal.ReadoutBgBrush,
            BorderBrush = pal.ReadoutBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(9, 4, 9, 4),
            Child = new TextBlock
            {
                Text = $"{avgWindMps:F1} m/s • {windDirDeg:F0}° {cardinal}",
                FontFamily = ConsolasFont,
                FontSize = 14.0,
                FontWeight = FontWeights.Bold,
                Foreground = pal.ReadoutFgBrush
            }
        };
        DebugTag.ApplyDynamicTooltip(
            compassReadout,
            "WP-MAP-COMPASS-READOUT",
            $"Average Fleet Wind Speed ({avgWindMps:F1} m/s) & Wind Direction ({windDirDeg:F0}° {cardinal})",
            showPlayerTipWhenNormal: true);
        compassReadout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double readoutTop = 10.0;
        double readoutLeft = Math.Clamp(w - compassReadout.DesiredSize.Width - 10.0, 4.0, Math.Max(4.0, w - compassReadout.DesiredSize.Width - 6.0));
        Canvas.SetLeft(compassReadout, readoutLeft);
        Canvas.SetTop(compassReadout, readoutTop);
        canvas.Children.Add(compassReadout);

        double cx = Math.Clamp(readoutLeft + (compassReadout.DesiredSize.Width * 0.5), 36.0, Math.Max(36.0, w - 41.0));
        double cy = readoutTop + compassReadout.DesiredSize.Height + 6.0 + 31.0;

        var compassRing = new Ellipse
        {
            Width = 62,
            Height = 62,
            Fill = pal.CompassFillBrush,
            Stroke = pal.CompassStrokeBrush,
            StrokeThickness = 1.6
        };
        DebugTag.ApplyDynamicTooltip(
            compassRing,
            "WP-MAP-COMPASS",
            $"Wind Flow Direction: From {windDirDeg:F0}° ({cardinal}) | Free-Stream {snapshot.WeatherSite.FreeStreamWindSpeedMps:F1} m/s | Fleet Avg {avgWindMps:F1} m/s",
            showPlayerTipWhenNormal: true);
        Canvas.SetLeft(compassRing, cx - 31);
        Canvas.SetTop(compassRing, cy - 31);
        canvas.Children.Add(compassRing);

        var northMark = new TextBlock
        {
            Text = "N",
            FontFamily = ConsolasFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = pal.EmptyBrush,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(northMark, cx - 3.8);
        Canvas.SetTop(northMark, cy - 29.5);
        canvas.Children.Add(northMark);

        double tailX = cx - (downX * 18);
        double tailY = cy - (downYScreen * 18);
        double tipX = cx + (downX * 21);
        double tipY = cy + (downYScreen * 21);
        double headBaseX = cx + (downX * 9);
        double headBaseY = cy + (downYScreen * 9);

        canvas.Children.Add(new Line
        {
            X1 = tailX,
            Y1 = tailY,
            X2 = headBaseX,
            Y2 = headBaseY,
            Stroke = pal.ArrowBrush,
            StrokeThickness = 3.2,
            IsHitTestVisible = false
        });
        canvas.Children.Add(new Polygon
        {
            Fill = pal.ArrowBrush,
            Points =
            [
                new Point(tipX, tipY),
                new Point(headBaseX + (perpX * 7.0), headBaseY + (perpY * 7.0)),
                new Point(headBaseX - (perpX * 7.0), headBaseY - (perpY * 7.0))
            ],
            IsHitTestVisible = false
        });

        // Pass 2: collision-avoiding, zoom-aware turbine labels (priority: selected > abnormal/LOTO/comms > nominal).
        double compassLeft = Math.Min(readoutLeft, cx - 34.0);
        double compassRight = Math.Max(readoutLeft + compassReadout.DesiredSize.Width, cx + 34.0);
        double compassBottom = cy + 35.0;
        var compassExclusion = new Rect(compassLeft - 4.0, Math.Max(0.0, readoutTop - 4.0), (compassRight - compassLeft) + 8.0, compassBottom - Math.Max(0.0, readoutTop - 4.0));

        double minNearestPx = double.MaxValue;
        for (int i = 0; i < pendingLabels.Count; i++)
        {
            var pi = pendingLabels[i].Pt;
            for (int j = i + 1; j < pendingLabels.Count; j++)
            {
                var pj = pendingLabels[j].Pt;
                double d = Math.Sqrt(((pi.X - pj.X) * (pi.X - pj.X)) + ((pi.Y - pj.Y) * (pi.Y - pj.Y)));
                if (d < minNearestPx) minNearestPx = d;
            }
        }
        bool isDense = pendingLabels.Count >= 10 && minNearestPx < 54.0;

        var occupied = new List<Rect>(pendingLabels.Count * 2 + 2) { compassExclusion };
        if (sparkRect.HasValue)
        {
            occupied.Add(sparkRect.Value);
        }
        for (int i = 0; i < pendingLabels.Count; i++)
        {
            var pt = pendingLabels[i].Pt;
            occupied.Add(new Rect(pt.X - 10.0, pt.Y - 10.0, 20.0, 20.0));
        }

        var orderedLabels = pendingLabels
            .OrderBy(static item => item.Selected ? 0 : (item.IsAbnormal ? 1 : 2))
            .ThenBy(static item => item.Turbine.TurbineId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var item in orderedLabels)
        {
            var t = item.Turbine;
            bool mustShow = item.Selected || item.IsAbnormal;
            string text = item.IsLoto
                ? $"{t.TurbineId} <LOTO>"
                : (item.IsCommsLoss
                    ? $"{t.TurbineId}  ---"
                    : (isDense && !mustShow
                        ? t.TurbineId
                        : $"{t.TurbineId}  {t.ActivePowerMw:F1}MW"));

            var label = new TextBlock
            {
                Text = text,
                FontFamily = ConsolasFont,
                FontSize = isDense && !mustShow ? 9.5 : 10.5,
                FontWeight = (!item.IsLoto && (item.Selected || item.IsAbnormal)) ? FontWeights.Bold : FontWeights.Normal,
                Foreground = item.IsLoto
                    ? ScadaThemeManager.CurrentPalette.LotoSleepText
                    : (item.IsCommsLoss ? ScadaThemeManager.CurrentPalette.AccentWarn : pal.LabelBrush),
                Cursor = onTurbineClick is not null ? Cursors.Hand : Cursors.Arrow
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double lw = Math.Ceiling(label.DesiredSize.Width);
            double lh = Math.Ceiling(label.DesiredSize.Height);
            double r = item.SelectionRingRadius;

            double maxLeft = Math.Max(4.0, w - lw - 4.0);
            double maxTop = Math.Max(4.0, h - lh - 4.0);
            Rect[] candidates =
            [
                new Rect(Math.Clamp(item.Pt.X + r + 5.0, 4.0, maxLeft), Math.Clamp(item.Pt.Y - (lh * 0.5), 4.0, maxTop), lw, lh),
                new Rect(Math.Clamp(item.Pt.X - r - 5.0 - lw, 4.0, maxLeft), Math.Clamp(item.Pt.Y - (lh * 0.5), 4.0, maxTop), lw, lh),
                new Rect(Math.Clamp(item.Pt.X - (lw * 0.5), 4.0, maxLeft), Math.Clamp(item.Pt.Y - r - 4.0 - lh, 4.0, maxTop), lw, lh),
                new Rect(Math.Clamp(item.Pt.X - (lw * 0.5), 4.0, maxLeft), Math.Clamp(item.Pt.Y + r + 4.0, 4.0, maxTop), lw, lh)
            ];

            Rect? chosen = null;
            for (int ci = 0; ci < candidates.Length; ci++)
            {
                var probe = candidates[ci];
                probe.Inflate(1.0, 1.0);
                bool collides = false;
                for (int oi = 0; oi < occupied.Count; oi++)
                {
                    if (probe.IntersectsWith(occupied[oi]))
                    {
                        collides = true;
                        break;
                    }
                }
                if (!collides)
                {
                    chosen = candidates[ci];
                    break;
                }
            }

            if (!chosen.HasValue)
            {
                if (!mustShow) continue;
                chosen = candidates[0];
            }

            var placed = chosen.Value;
            occupied.Add(placed);

            string capturedId = t.TurbineId;
            if (onTurbineClick is not null)
            {
                label.MouseLeftButtonDown += (_, args) => onTurbineClick(capturedId, args);
            }
            DebugTag.ApplyDynamicTooltip(
                label,
                $"WP-MAP-LABEL-{t.TurbineId}",
                $"Map Telemetry Label for {t.TurbineId}",
                showPlayerTipWhenNormal: false);
            Canvas.SetLeft(label, placed.Left);
            Canvas.SetTop(label, placed.Top);
            canvas.Children.Add(label);
        }
    }

    private static Rect? TryDrawWindSparkOverlay(
        Canvas canvas,
        double w,
        double h,
        WakeMapThemePalette pal,
        IReadOnlyList<HistorianSample>? windHistory,
        SiteWindSparkMode windSparkMode,
        Action? onWindSparkClick)
    {
        if (windSparkMode == SiteWindSparkMode.Hide
            || windHistory is not { Count: >= 2 }
            || h < 180.0
            || w < 220.0)
        {
            return null;
        }

        const double sparkLeft = 0.0;
        const double sparkHeight = 76.0;
        double sparkWidth = w;
        double sparkTop = h - sparkHeight;

        var innerCanvas = new Canvas
        {
            Width = sparkWidth,
            Height = sparkHeight,
            ClipToBounds = true,
            Background = Brushes.Transparent
        };

        const double padL = 0.0;
        const double padR = 0.0;
        const double padT = 14.0;
        const double padB = 0.0;
        double plotW = Math.Max(40.0, innerCanvas.Width - padL - padR);
        double plotH = Math.Max(18.0, innerCanvas.Height - padT - padB);

        const double cutInMps = 3.0;
        const double ratedMps = 11.5;
        const double cutOutMps = 25.0;
        double maxWind = windHistory.Max(static s => s.FreeStreamWindSpeedMps);
        double maxY = Math.Max(28.0, maxWind * 1.08);
        double MapY(double v) => padT + ((maxY - Math.Clamp(v, 0.0, maxY)) / maxY) * plotH;

        if (windSparkMode == SiteWindSparkMode.OnWithLines)
        {
            var dash = ScadaThemePalette.FreezeDash(3, 3);
            foreach (var (val, brush) in new[]
            {
                (cutInMps, pal.SparkRefLineBrush),
                (ratedMps, pal.SparkRefLineBrush),
                (cutOutMps, pal.SparkCutOutRefBrush)
            })
            {
                double ry = Math.Round(MapY(val)) + 0.5;
                innerCanvas.Children.Add(new Line
                {
                    X1 = padL,
                    Y1 = ry,
                    X2 = padL + plotW,
                    Y2 = ry,
                    Stroke = brush,
                    StrokeThickness = 1.0,
                    StrokeDashArray = dash,
                    IsHitTestVisible = false
                });
            }
        }

        PlantDashboardChartRenderer.DrawSegmentedWindSeries(
            innerCanvas,
            windHistory,
            padL, padT, plotW, plotH, maxY,
            cutInMps, cutOutMps,
            pal.SparkNeutralFillBrush, pal.SparkNeutralStrokeBrush,
            pal.SparkCutOutFillBrush, pal.SparkCutOutStrokeBrush,
            pal.SparkGapTraceBrush,
            normalThickness: 1.4,
            cutOutThickness: 1.6,
            gapThickness: 1.0);

        double latestWind = windHistory[^1].FreeStreamWindSpeedMps;
        double approxLabelW = windSparkMode == SiteWindSparkMode.OnWithLines ? 155.0 : 54.0;
        int leftSampleCount = Math.Clamp(
            (int)Math.Ceiling(((approxLabelW + 12.0) / Math.Max(1.0, plotW)) * (windHistory.Count - 1)) + 1,
            1,
            windHistory.Count);
        double leftPeakWind = 0.0;
        for (int i = 0; i < leftSampleCount; i++)
        {
            if (windHistory[i].FreeStreamWindSpeedMps > leftPeakWind)
            {
                leftPeakWind = windHistory[i].FreeStreamWindSpeedMps;
            }
        }

        const double labelHeight = 11.0;
        const double labelGap = 4.0;
        double labelTop = Math.Clamp(MapY(leftPeakWind) - labelHeight - labelGap, 1.0, sparkHeight - labelHeight - 2.0);
        var titleText = new TextBlock
        {
            Text = windSparkMode == SiteWindSparkMode.OnWithLines ? "WIND 24H  (3 / 11.5 / 25 m/s)" : "WIND 24H",
            FontFamily = ConsolasFont,
            FontSize = 8.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = pal.EmptyBrush,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(titleText, 8.0);
        Canvas.SetTop(titleText, Math.Round(labelTop));
        innerCanvas.Children.Add(titleText);

        var overlay = new Border
        {
            Name = "WP_MAP_WIND_SPARK",
            Width = sparkWidth,
            Height = sparkHeight,
            Background = Brushes.Transparent,
            BorderBrush = null,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Child = innerCanvas,
            Cursor = onWindSparkClick is not null ? Cursors.Hand : Cursors.Arrow
        };
        DebugTag.ApplyDynamicTooltip(
            overlay,
            "WP-MAP-WIND-SPARK",
            $"24H Wind Speed Sparkline (Latest: {latestWind:F1} m/s | Gap < 3 m/s cut-in | Red >= 25 m/s cut-out). Click to open Wind Historian.",
            showPlayerTipWhenNormal: true);
        if (onWindSparkClick is not null)
        {
            overlay.MouseLeftButtonDown += (_, args) =>
            {
                args.Handled = true;
                onWindSparkClick();
            };
        }

        Canvas.SetLeft(overlay, sparkLeft);
        Canvas.SetTop(overlay, sparkTop);
        canvas.Children.Add(overlay);

        return new Rect(sparkLeft, sparkTop - 2.0, sparkWidth, sparkHeight + 2.0);
    }

    private static string BuildStructuralFingerprint(
        double w,
        double h,
        ScadaSnapshot snapshot,
        IReadOnlyList<TurbineUnitState> turbines,
        HashSet<string>? downTurbineIds,
        string? selectedTurbineId,
        int wakeConeMode,
        double zoom,
        double panX,
        double panY,
        IReadOnlyList<HistorianSample>? windHistory = null,
        SiteWindSparkMode windSparkMode = SiteWindSparkMode.On)
    {
        var sb = new StringBuilder(192);
        sb.Append((int)Math.Round(w)).Append('x').Append((int)Math.Round(h))
            .Append('|').Append((int)ScadaThemeManager.CurrentMode)
            .Append('|').Append(turbines.Count)
            .Append('|').Append(selectedTurbineId)
            .Append('|').Append(wakeConeMode)
            .Append('|').Append((int)windSparkMode)
            .Append('|').Append(windHistory?.Count ?? 0)
            .Append(':').Append(windHistory is { Count: > 0 } ? windHistory[0].Tick : 0)
            .Append(':').Append(windHistory is { Count: > 0 } ? (int)Math.Round(windHistory[0].FreeStreamWindSpeedMps * 10.0) : 0)
            .Append(':').Append(windHistory is { Count: > 0 } ? windHistory[^1].Tick : 0)
            .Append(':').Append(windHistory is { Count: > 0 } ? (int)Math.Round(windHistory[^1].FreeStreamWindSpeedMps * 10.0) : 0)
            .Append('|').Append(Math.Round(zoom, 3))
            .Append('|').Append(Math.Round(panX, 1))
            .Append('|').Append(Math.Round(panY, 1))
            .Append('|').Append((int)Math.Round(snapshot.WeatherSite.WindDirectionDeg))
            .Append('|').Append(snapshot.WeatherSite.FreeStreamWindSpeedMps < 2.8 ? '0' : '1');
        var ac = snapshot.WorkEmergency.ActiveConstructionProject;
        if (ac is not null)
        {
            sb.Append('|').Append("C:").Append(ac.TurbineId).Append(':').Append((int)ac.Stage).Append(':').Append((int)ac.ProjectKind).Append(':').Append(ac.GateBlockedReason is null ? '0' : '1');
        }
        for (int i = 0; i < turbines.Count; i++)
        {
            var t = turbines[i];
            sb.Append('|').Append((int)t.OperationalState)
                .Append(':').Append(t.LotoLocked ? '1' : '0')
                .Append(':').Append(t.ParkedByOperator ? '1' : '0')
                .Append(':').Append(t.BreakerClosed ? '1' : '0')
                .Append(':').Append((int)t.TransitionPhase)
                .Append(':').Append(WakeConeGeometry.ProducesWake(t, snapshot.WeatherSite.FreeStreamWindSpeedMps) && t.ActivePowerMw > 0.05 && (t.Telemetry is null || t.Telemetry.RotorRpm > 0.5) ? '1' : '0')
                .Append(':').Append((!t.PlcHeartbeatOk || (downTurbineIds is not null && downTurbineIds.Contains(t.TurbineId))) ? '1' : '0')
                .Append(':').Append((int)t.PitchAlgorithm)
                .Append(':').Append((int)Math.Round(t.WakeSteeringOffsetDeg))
                .Append(':').Append((int)Math.Round(t.RotorDiameterM))
                .Append(':').Append((int)Math.Round(ComputeTurbineMapHeadingDeg(t, snapshot.WeatherSite.WindDirectionDeg)));
        }
        return sb.ToString();
    }
}
