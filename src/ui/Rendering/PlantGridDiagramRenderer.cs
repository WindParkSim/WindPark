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

/// <summary>
/// Passive Wallboard A3 WPF vector SCADA mimic renderer for the Plant &amp; Grid Mimic tab and Pop-Out Wallboard (BL-085).
/// Renders in a crisp wide-aspect fluid logical coordinate space (960..1280 x 392) tuned for 1080p edge-to-edge fit,
/// preserves rotor and flow phases across snapshot refreshes, supports O(1) viewport-only zoom/pan without component
/// hover/click interference, and animates in-place without clearing the visual tree on every animation frame.
/// </summary>
public sealed partial class PlantGridDiagramRenderer
{
    public const double MinLogicalWidth = 960.0;
    public const double MaxLogicalWidth = 1280.0;
    public const double LogicalHeight = 392.0;

    public const double MinZoomFactor = 1.0;
    public const double MaxZoomFactor = 3.0;

    public static SensorThresholdSeverity ClassifyBessSocSeverity(double socPct) =>
        socPct < PlantAndBessSensorDescriptors.BessSysSocCriticalPct
            ? SensorThresholdSeverity.CRITICAL
            : (socPct < PlantAndBessSensorDescriptors.BessSysSocWarningPct
                ? SensorThresholdSeverity.WARNING
                : SensorThresholdSeverity.ONLINE);

    public static SensorThresholdSeverity ClassifyUpsChargeSeverity(double chargePct) =>
        chargePct <= PlantAndBessSensorDescriptors.UpsSocCriticalPct
            ? SensorThresholdSeverity.CRITICAL
            : (chargePct <= PlantAndBessSensorDescriptors.UpsSocWarningPct
                ? SensorThresholdSeverity.WARNING
                : SensorThresholdSeverity.ONLINE);

    /// <summary>
    /// Exact repeating period of the Hybrid flow StrokeDashArray ([2.2, 4.8] -> 7.0 stroke-thickness units).
    /// </summary>
    public const double HybridDashOn = 2.2;
    public const double HybridDashOff = 4.8;
    public const double HybridDashPeriod = HybridDashOn + HybridDashOff;

    private static readonly FontFamily ConsolasFont = new("Consolas");

    private sealed record DiagramThemePalette(
        SolidColorBrush BgBrush,
        SolidColorBrush CardBrush,
        SolidColorBrush CardNestedBrush,
        SolidColorBrush RecessedBrush,
        SolidColorBrush SlotBgBrush,
        SolidColorBrush SlotBorderBrush,
        SolidColorBrush SlotDotBrush,
        SolidColorBrush BorderNominalBrush,
        SolidColorBrush BorderMutedBrush,
        SolidColorBrush InactiveTrackBrush,
        SolidColorBrush AuxInactiveTrackBrush,
        SolidColorBrush TextPrimaryBrush,
        SolidColorBrush TextMutedBrush,
        SolidColorBrush TextDimBrush,
        SolidColorBrush LabelFaintBrush,
        SolidColorBrush ClosedQuietStrokeBrush,
        SolidColorBrush TowerNominalBrush,
        SolidColorBrush TowerFaultBrush,
        SolidColorBrush TealBrush,
        SolidColorBrush TealDimBrush,
        SolidColorBrush TealSoftBrush,
        SolidColorBrush TealEdgeBrush,
        SolidColorBrush SkyBrush,
        SolidColorBrush SkyDimBrush,
        SolidColorBrush SkyEdgeBrush,
        SolidColorBrush CyanAutoBrush,
        SolidColorBrush CyanAutoDimBrush,
        SolidColorBrush AmberBrush,
        SolidColorBrush AmberDimBrush,
        SolidColorBrush AmberTintBrush,
        SolidColorBrush OrangeFireBrush,
        SolidColorBrush RedBrush,
        SolidColorBrush RedDimBrush,
        SolidColorBrush DeadBusBgBrush,
        SolidColorBrush LotoBgBrush,
        SolidColorBrush LotoPillBgBrush,
        SolidColorBrush LotoBorderBrush,
        SolidColorBrush LotoTextBrush,
        SolidColorBrush HazardYellowBrush,
        SolidColorBrush HazardPillBgBrush,
        SolidColorBrush WhiteBrush,
        SolidColorBrush OceanBgBrush,
        SolidColorBrush OceanLineBrush,
        SolidColorBrush BuildingWallBrush,
        SolidColorBrush BuildingRoofBrush,
        SolidColorBrush FactoryWallBrush,
        SolidColorBrush WindowStrokeBrush,
        SolidColorBrush WindowLitBrightBrush,
        SolidColorBrush WindowLitWarmBrush,
        SolidColorBrush WindowDimFlickerBrush,
        SolidColorBrush WindowDarkBrush);

    private static readonly DiagramThemePalette DarkPalette = new(
        BgBrush: Freeze(Color.FromRgb(14, 17, 20)),
        CardBrush: Freeze(Color.FromRgb(23, 27, 32)),
        CardNestedBrush: Freeze(Color.FromRgb(30, 35, 41)),
        RecessedBrush: Freeze(Color.FromRgb(18, 21, 25)),
        SlotBgBrush: Freeze(Color.FromRgb(15, 19, 23)),
        SlotBorderBrush: Freeze(Color.FromRgb(44, 52, 61)),
        SlotDotBrush: Freeze(Color.FromRgb(56, 65, 75)),
        BorderNominalBrush: Freeze(Color.FromRgb(65, 75, 86)),
        BorderMutedBrush: Freeze(Color.FromRgb(44, 52, 61)),
        InactiveTrackBrush: Freeze(Color.FromRgb(44, 52, 61)),
        AuxInactiveTrackBrush: Freeze(Color.FromRgb(36, 43, 51)),
        TextPrimaryBrush: Freeze(Color.FromRgb(213, 220, 227)),
        TextMutedBrush: Freeze(Color.FromRgb(148, 161, 174)),
        TextDimBrush: Freeze(Color.FromRgb(112, 126, 140)),
        LabelFaintBrush: Freeze(Color.FromRgb(82, 96, 112)),
        ClosedQuietStrokeBrush: Freeze(Color.FromRgb(94, 107, 120)),
        TowerNominalBrush: Freeze(Color.FromRgb(112, 126, 140)),
        TowerFaultBrush: Freeze(Color.FromRgb(180, 54, 78)),
        TealBrush: Freeze(Color.FromRgb(108, 122, 137)),
        TealDimBrush: Freeze(Color.FromRgb(36, 43, 51)),
        TealSoftBrush: Freeze(Color.FromArgb(85, 108, 122, 137)),
        TealEdgeBrush: Freeze(Color.FromArgb(190, 108, 122, 137)),
        SkyBrush: Freeze(Color.FromRgb(88, 164, 214)),
        SkyDimBrush: Freeze(Color.FromRgb(21, 41, 56)),
        SkyEdgeBrush: Freeze(Color.FromArgb(190, 88, 164, 214)),
        CyanAutoBrush: Freeze(Color.FromRgb(88, 164, 214)),
        CyanAutoDimBrush: Freeze(Color.FromRgb(24, 48, 68)),
        AmberBrush: Freeze(Color.FromRgb(224, 154, 43)),
        AmberDimBrush: Freeze(Color.FromRgb(45, 35, 18)),
        AmberTintBrush: Freeze(Color.FromArgb(90, 66, 48, 12)),
        OrangeFireBrush: Freeze(Color.FromRgb(249, 115, 22)),
        RedBrush: Freeze(Color.FromRgb(229, 89, 96)),
        RedDimBrush: Freeze(Color.FromRgb(48, 22, 25)),
        DeadBusBgBrush: Freeze(Color.FromRgb(31, 17, 22)),
        LotoBgBrush: Freeze(Color.FromRgb(40, 46, 54)),
        LotoPillBgBrush: Freeze(Color.FromRgb(32, 38, 47)),
        LotoBorderBrush: Freeze(Color.FromRgb(162, 173, 184)),
        LotoTextBrush: Freeze(Color.FromRgb(209, 213, 219)),
        HazardYellowBrush: Freeze(Color.FromRgb(224, 154, 43)),
        HazardPillBgBrush: Freeze(Color.FromRgb(36, 30, 18)),
        WhiteBrush: Freeze(Colors.White),
        OceanBgBrush: Freeze(Color.FromRgb(14, 28, 42)),
        OceanLineBrush: Freeze(Color.FromRgb(30, 60, 86)),
        BuildingWallBrush: Freeze(Color.FromRgb(38, 46, 56)),
        BuildingRoofBrush: Freeze(Color.FromRgb(54, 65, 78)),
        FactoryWallBrush: Freeze(Color.FromRgb(30, 36, 44)),
        WindowStrokeBrush: Freeze(Color.FromRgb(24, 30, 38)),
        WindowLitBrightBrush: Freeze(Color.FromRgb(253, 224, 71)),
        WindowLitWarmBrush: Freeze(Color.FromRgb(224, 154, 43)),
        WindowDimFlickerBrush: Freeze(Color.FromRgb(113, 86, 20)),
        WindowDarkBrush: Freeze(Color.FromRgb(17, 22, 28)));

    private static readonly DiagramThemePalette LightPalette = new(
        BgBrush: Freeze(Color.FromRgb(245, 247, 248)),
        CardBrush: Freeze(Color.FromRgb(255, 255, 255)),
        CardNestedBrush: Freeze(Color.FromRgb(231, 235, 239)),
        RecessedBrush: Freeze(Color.FromRgb(237, 240, 243)),
        SlotBgBrush: Freeze(Color.FromRgb(245, 247, 248)),
        SlotBorderBrush: Freeze(Color.FromRgb(190, 198, 207)),
        SlotDotBrush: Freeze(Color.FromRgb(167, 178, 189)),
        BorderNominalBrush: Freeze(Color.FromRgb(133, 145, 158)),
        BorderMutedBrush: Freeze(Color.FromRgb(190, 198, 207)),
        InactiveTrackBrush: Freeze(Color.FromRgb(203, 211, 219)),
        AuxInactiveTrackBrush: Freeze(Color.FromRgb(210, 216, 223)),
        TextPrimaryBrush: Freeze(Color.FromRgb(21, 26, 31)),
        TextMutedBrush: Freeze(Color.FromRgb(71, 83, 94)),
        TextDimBrush: Freeze(Color.FromRgb(99, 112, 124)),
        LabelFaintBrush: Freeze(Color.FromRgb(115, 127, 138)),
        ClosedQuietStrokeBrush: Freeze(Color.FromRgb(122, 135, 148)),
        TowerNominalBrush: Freeze(Color.FromRgb(79, 89, 100)),
        TowerFaultBrush: Freeze(Color.FromRgb(166, 27, 34)),
        TealBrush: Freeze(Color.FromRgb(92, 107, 122)),
        TealDimBrush: Freeze(Color.FromRgb(221, 227, 233)),
        TealSoftBrush: Freeze(Color.FromArgb(62, 92, 107, 122)),
        TealEdgeBrush: Freeze(Color.FromArgb(185, 92, 107, 122)),
        SkyBrush: Freeze(Color.FromRgb(24, 90, 135)),
        SkyDimBrush: Freeze(Color.FromRgb(214, 231, 245)),
        SkyEdgeBrush: Freeze(Color.FromArgb(185, 24, 90, 135)),
        CyanAutoBrush: Freeze(Color.FromRgb(26, 92, 138)),
        CyanAutoDimBrush: Freeze(Color.FromRgb(220, 235, 247)),
        AmberBrush: Freeze(Color.FromRgb(156, 86, 0)),
        AmberDimBrush: Freeze(Color.FromRgb(250, 237, 212)),
        AmberTintBrush: Freeze(Color.FromArgb(90, 250, 237, 212)),
        OrangeFireBrush: Freeze(Color.FromRgb(194, 65, 12)),
        RedBrush: Freeze(Color.FromRgb(166, 27, 34)),
        RedDimBrush: Freeze(Color.FromRgb(248, 223, 223)),
        DeadBusBgBrush: Freeze(Color.FromRgb(248, 223, 223)),
        LotoBgBrush: Freeze(Color.FromRgb(223, 228, 232)),
        LotoPillBgBrush: Freeze(Color.FromRgb(207, 213, 219)),
        LotoBorderBrush: Freeze(Color.FromRgb(110, 122, 134)),
        LotoTextBrush: Freeze(Color.FromRgb(47, 55, 64)),
        HazardYellowBrush: Freeze(Color.FromRgb(156, 86, 0)),
        HazardPillBgBrush: Freeze(Color.FromRgb(250, 237, 212)),
        WhiteBrush: Freeze(Colors.White),
        OceanBgBrush: Freeze(Color.FromRgb(220, 235, 247)),
        OceanLineBrush: Freeze(Color.FromRgb(150, 188, 216)),
        BuildingWallBrush: Freeze(Color.FromRgb(203, 213, 225)),
        BuildingRoofBrush: Freeze(Color.FromRgb(148, 163, 184)),
        FactoryWallBrush: Freeze(Color.FromRgb(215, 223, 232)),
        WindowStrokeBrush: Freeze(Color.FromRgb(133, 145, 158)),
        WindowLitBrightBrush: Freeze(Color.FromRgb(217, 119, 6)),
        WindowLitWarmBrush: Freeze(Color.FromRgb(180, 83, 9)),
        WindowDimFlickerBrush: Freeze(Color.FromRgb(161, 98, 7)),
        WindowDarkBrush: Freeze(Color.FromRgb(203, 213, 225)));

    private static readonly DiagramThemePalette WarmPalette = new(
        BgBrush: Freeze(Color.FromRgb(236, 233, 227)),
        CardBrush: Freeze(Color.FromRgb(223, 219, 212)),
        CardNestedBrush: Freeze(Color.FromRgb(230, 226, 220)),
        RecessedBrush: Freeze(Color.FromRgb(213, 208, 200)),
        SlotBgBrush: Freeze(Color.FromRgb(230, 226, 220)),
        SlotBorderBrush: Freeze(Color.FromRgb(190, 185, 176)),
        SlotDotBrush: Freeze(Color.FromRgb(162, 156, 147)),
        BorderNominalBrush: Freeze(Color.FromRgb(139, 134, 126)),
        BorderMutedBrush: Freeze(Color.FromRgb(190, 185, 176)),
        InactiveTrackBrush: Freeze(Color.FromRgb(197, 191, 182)),
        AuxInactiveTrackBrush: Freeze(Color.FromRgb(203, 198, 190)),
        TextPrimaryBrush: Freeze(Color.FromRgb(31, 29, 26)),
        TextMutedBrush: Freeze(Color.FromRgb(79, 75, 69)),
        TextDimBrush: Freeze(Color.FromRgb(92, 87, 80)),
        LabelFaintBrush: Freeze(Color.FromRgb(109, 104, 96)),
        ClosedQuietStrokeBrush: Freeze(Color.FromRgb(122, 116, 108)),
        TowerNominalBrush: Freeze(Color.FromRgb(92, 87, 80)),
        TowerFaultBrush: Freeze(Color.FromRgb(150, 30, 36)),
        TealBrush: Freeze(Color.FromRgb(107, 102, 94)),
        TealDimBrush: Freeze(Color.FromRgb(221, 216, 208)),
        TealSoftBrush: Freeze(Color.FromArgb(65, 107, 102, 94)),
        TealEdgeBrush: Freeze(Color.FromArgb(185, 107, 102, 94)),
        SkyBrush: Freeze(Color.FromRgb(44, 94, 128)),
        SkyDimBrush: Freeze(Color.FromRgb(210, 220, 228)),
        SkyEdgeBrush: Freeze(Color.FromArgb(185, 44, 94, 128)),
        CyanAutoBrush: Freeze(Color.FromRgb(44, 94, 128)),
        CyanAutoDimBrush: Freeze(Color.FromRgb(210, 220, 228)),
        AmberBrush: Freeze(Color.FromRgb(138, 81, 0)),
        AmberDimBrush: Freeze(Color.FromRgb(239, 227, 206)),
        AmberTintBrush: Freeze(Color.FromArgb(95, 239, 227, 206)),
        OrangeFireBrush: Freeze(Color.FromRgb(184, 66, 14)),
        RedBrush: Freeze(Color.FromRgb(150, 30, 36)),
        RedDimBrush: Freeze(Color.FromRgb(238, 214, 212)),
        DeadBusBgBrush: Freeze(Color.FromRgb(238, 214, 212)),
        LotoBgBrush: Freeze(Color.FromRgb(221, 216, 208)),
        LotoPillBgBrush: Freeze(Color.FromRgb(207, 202, 194)),
        LotoBorderBrush: Freeze(Color.FromRgb(111, 107, 100)),
        LotoTextBrush: Freeze(Color.FromRgb(36, 33, 29)),
        HazardYellowBrush: Freeze(Color.FromRgb(138, 81, 0)),
        HazardPillBgBrush: Freeze(Color.FromRgb(239, 227, 206)),
        WhiteBrush: Freeze(Colors.White),
        OceanBgBrush: Freeze(Color.FromRgb(210, 220, 228)),
        OceanLineBrush: Freeze(Color.FromRgb(142, 169, 189)),
        BuildingWallBrush: Freeze(Color.FromRgb(203, 198, 190)),
        BuildingRoofBrush: Freeze(Color.FromRgb(163, 157, 148)),
        FactoryWallBrush: Freeze(Color.FromRgb(213, 208, 200)),
        WindowStrokeBrush: Freeze(Color.FromRgb(139, 134, 126)),
        WindowLitBrightBrush: Freeze(Color.FromRgb(196, 122, 18)),
        WindowLitWarmBrush: Freeze(Color.FromRgb(138, 81, 0)),
        WindowDimFlickerBrush: Freeze(Color.FromRgb(122, 87, 20)),
        WindowDarkBrush: Freeze(Color.FromRgb(190, 185, 176)));

    private static DiagramThemePalette ActivePalette => ScadaThemeManager.CurrentMode switch
    {
        UiThemeMode.WinCcLight => LightPalette,
        UiThemeMode.Warm => WarmPalette,
        _ => DarkPalette
    };

    private static SolidColorBrush BgBrush => ActivePalette.BgBrush;
    private static SolidColorBrush CardBrush => ActivePalette.CardBrush;
    private static SolidColorBrush CardNestedBrush => ActivePalette.CardNestedBrush;
    private static SolidColorBrush RecessedBrush => ActivePalette.RecessedBrush;
    private static SolidColorBrush SlotBgBrush => ActivePalette.SlotBgBrush;
    private static SolidColorBrush SlotBorderBrush => ActivePalette.SlotBorderBrush;
    private static SolidColorBrush SlotDotBrush => ActivePalette.SlotDotBrush;
    private static SolidColorBrush BorderNominalBrush => ActivePalette.BorderNominalBrush;
    private static SolidColorBrush BorderMutedBrush => ActivePalette.BorderMutedBrush;
    private static SolidColorBrush InactiveTrackBrush => ActivePalette.InactiveTrackBrush;
    private static SolidColorBrush AuxInactiveTrackBrush => ActivePalette.AuxInactiveTrackBrush;
    private static SolidColorBrush TextPrimaryBrush => ActivePalette.TextPrimaryBrush;
    private static SolidColorBrush TextMutedBrush => ActivePalette.TextMutedBrush;
    private static SolidColorBrush TextDimBrush => ActivePalette.TextDimBrush;
    private static SolidColorBrush LabelFaintBrush => ActivePalette.LabelFaintBrush;
    private static SolidColorBrush ClosedQuietStrokeBrush => ActivePalette.ClosedQuietStrokeBrush;
    private static SolidColorBrush TowerNominalBrush => ActivePalette.TowerNominalBrush;
    private static SolidColorBrush TowerFaultBrush => ActivePalette.TowerFaultBrush;
    private static SolidColorBrush TealBrush => ActivePalette.TealBrush;
    private static SolidColorBrush TealDimBrush => ActivePalette.TealDimBrush;
    private static SolidColorBrush TealSoftBrush => ActivePalette.TealSoftBrush;
    private static SolidColorBrush TealEdgeBrush => ActivePalette.TealEdgeBrush;
    private static SolidColorBrush SkyBrush => ActivePalette.SkyBrush;
    private static SolidColorBrush SkyDimBrush => ActivePalette.SkyDimBrush;
    private static SolidColorBrush SkyEdgeBrush => ActivePalette.SkyEdgeBrush;
    private static SolidColorBrush CyanAutoBrush => ActivePalette.CyanAutoBrush;
    private static SolidColorBrush CyanAutoDimBrush => ActivePalette.CyanAutoDimBrush;
    private static SolidColorBrush AmberBrush => ActivePalette.AmberBrush;
    private static SolidColorBrush AmberDimBrush => ActivePalette.AmberDimBrush;
    private static SolidColorBrush AmberTintBrush => ActivePalette.AmberTintBrush;
    private static SolidColorBrush OrangeFireBrush => ActivePalette.OrangeFireBrush;
    private static SolidColorBrush RedBrush => ActivePalette.RedBrush;
    private static SolidColorBrush RedDimBrush => ActivePalette.RedDimBrush;
    private static SolidColorBrush DeadBusBgBrush => ActivePalette.DeadBusBgBrush;
    private static SolidColorBrush LotoBgBrush => ActivePalette.LotoBgBrush;
    private static SolidColorBrush LotoPillBgBrush => ActivePalette.LotoPillBgBrush;
    private static SolidColorBrush LotoBorderBrush => ActivePalette.LotoBorderBrush;
    private static SolidColorBrush LotoTextBrush => ActivePalette.LotoTextBrush;
    private static SolidColorBrush HazardYellowBrush => ActivePalette.HazardYellowBrush;
    private static SolidColorBrush HazardPillBgBrush => ActivePalette.HazardPillBgBrush;
    private static SolidColorBrush WhiteBrush => ActivePalette.WhiteBrush;
    private static SolidColorBrush OceanBgBrush => ActivePalette.OceanBgBrush;
    private static SolidColorBrush OceanLineBrush => ActivePalette.OceanLineBrush;
    private static SolidColorBrush BuildingWallBrush => ActivePalette.BuildingWallBrush;
    private static SolidColorBrush BuildingRoofBrush => ActivePalette.BuildingRoofBrush;
    private static SolidColorBrush FactoryWallBrush => ActivePalette.FactoryWallBrush;
    private static SolidColorBrush WindowStrokeBrush => ActivePalette.WindowStrokeBrush;
    private static SolidColorBrush WindowLitBrightBrush => ActivePalette.WindowLitBrightBrush;
    private static SolidColorBrush WindowLitWarmBrush => ActivePalette.WindowLitWarmBrush;
    private static SolidColorBrush WindowDimFlickerBrush => ActivePalette.WindowDimFlickerBrush;
    private static SolidColorBrush WindowDarkBrush => ActivePalette.WindowDarkBrush;

    private static readonly DoubleCollection CommsBreakerDash = CreateFrozenDash(2.2, 1.6);

    private static readonly Brush HazardStripeBrush = CreateDiagonalStripeBrush(
        stripeColor: Color.FromRgb(250, 204, 21),
        baseColor: Color.FromRgb(17, 24, 39),
        tileSize: 10.0);

    private static readonly Brush RedZebraBrush = CreateDiagonalStripeBrush(
        stripeColor: Color.FromArgb(145, 244, 63, 94),
        baseColor: Color.FromArgb(36, 244, 63, 94),
        tileSize: 8.0);

    private static readonly Brush BlueZebraBrush = CreateDiagonalStripeBrush(
        stripeColor: Color.FromArgb(108, 56, 189, 248),
        baseColor: Color.FromArgb(24, 56, 189, 248),
        tileSize: 8.0);

    // Persistent animation & viewport transform state preserved seamlessly across snapshot refreshes
    private readonly Dictionary<string, double> _rotorAnglesByUnitId = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AnimatedDashFlow> _dashFlows = [];
    private readonly List<AnimatedPipFlow> _pipFlows = [];
    private readonly List<AnimatedRotor> _rotors = [];
    private readonly List<Ellipse> _pulsingHalos = [];
    private readonly List<ConsumerWindowVisual> _consumerWindows = [];

    private static readonly ConcurrentDictionary<(int RadiusHundredths, bool Broken), StreamGeometry> RotorGeometryCache = new();

    private Canvas? _lastHostCanvas;
    private UiThemeMode _lastRenderedThemeMode = ScadaThemeManager.CurrentMode;
    private long _lastFullRebuildTimestamp;
    private Canvas? _logicalRoot;
    private Canvas? _staticLayer;
    private Canvas? _animLayer;
    private Canvas? _breakerLayer;
    private ScaleTransform? _rootScale;
    private double _currentLogicalWidth = MinLogicalWidth;
    private double _zoomFactor = MinZoomFactor;
    private double _panX;
    private double _panY;
    private double _flowDashPhase;
    private double _flowPipDistance;
    private double _pulseElapsedSec;
    private double _flickerAccumSec;
    private int _flickerFrame;

    public PlantGridMimicModel? LatestModel { get; private set; }
    public double CurrentLogicalWidth => _currentLogicalWidth;
    public double ZoomFactor => _zoomFactor;
    public double PanX => _panX;
    public double PanY => _panY;
    public bool IsZoomedOrPanned => _zoomFactor > 1.005 || Math.Abs(_panX) > 0.5 || Math.Abs(_panY) > 0.5;

    /// <summary>
    /// Computes the fluid logical width in [MinLogicalWidth, MaxLogicalWidth] that fills wide viewports
    /// cleanly without side letterboxing while preserving 1:1 unstretched circles and rotors.
    /// </summary>
    public static double ComputeFluidLogicalWidth(double viewportWidth, double viewportHeight)
    {
        if (viewportWidth <= 1.0 || viewportHeight <= 1.0)
        {
            return MinLogicalWidth;
        }

        double ideal = Math.Round(LogicalHeight * (viewportWidth / viewportHeight));
        return Math.Clamp(ideal, MinLogicalWidth, MaxLogicalWidth);
    }

    /// <summary>
    /// Computes a strictly continuous, zero-snap WPF StrokeDashOffset in [0, dashPeriod).
    /// </summary>
    public static double ComputeSeamlessDashOffset(double continuousPhase, double dashPeriod, bool reverse)
    {
        if (dashPeriod <= 1e-6) return 0.0;
        double wrapped = ((continuousPhase % dashPeriod) + dashPeriod) % dashPeriod;
        return reverse ? wrapped : (dashPeriod - wrapped) % dashPeriod;
    }

    /// <summary>
    /// Advances rotor angles, seamless Hybrid power-flow dashes &amp; moving energy pips,
    /// fire/catastrophic halos, and brownout flicker in-place with zero WPF visual tree rebuilds.
    /// </summary>
    public void AdvanceAnimationInPlace(double deltaSeconds, bool isPaused = false)
    {
        if (isPaused) return;
        double dt = Math.Clamp(deltaSeconds, 0.0, 0.1);
        if (dt <= 0.0) return;

        _flowDashPhase += dt * 10.5;
        _flowPipDistance += dt * 42.0;
        _pulseElapsedSec += dt;

        // 1. Silky-smooth independent per-rotor rotation (zero modulo jump on derated turbines)
        foreach (var rotor in _rotors)
        {
            double nextAngle = (rotor.Transform.Angle + (dt * 115.0 * rotor.SpeedMult)) % 360.0;
            rotor.Transform.Angle = nextAngle;
            _rotorAnglesByUnitId[rotor.UnitKey] = nextAngle;
        }

        // 2. Seamless modulo-aligned dash offsets
        foreach (var dash in _dashFlows)
        {
            dash.Path.StrokeDashOffset = ComputeSeamlessDashOffset(_flowDashPhase * dash.Speed, dash.Period, dash.Reverse);
        }

        // 3. Moving white-cored energy pips along polylines (zero-layout TranslateTransform updates)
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

        // 4. Pulsing fire / catastrophic halos
        if (_pulsingHalos.Count > 0)
        {
            double opacity = 0.20 + (0.32 * (0.5 + (0.5 * Math.Sin(_pulseElapsedSec * 4.5))));
            foreach (var halo in _pulsingHalos)
            {
                halo.Opacity = opacity;
            }
        }

        // 5. Brownout window flicker (~180 ms cadence, skipped completely when no windows are flickering)
        if (_consumerWindows.Count > 0)
        {
            _flickerAccumSec += dt;
            if (_flickerAccumSec >= 0.18)
            {
                _flickerAccumSec %= 0.18;
                _flickerFrame = (_flickerFrame + 1) % 64;
                UpdateConsumerWindowBrushes();
            }
        }
    }

    /// <summary>
    /// Zooms the passive wallboard viewport in/out around the cursor anchor in O(1) with zero visual rebuilds.
    /// </summary>
    public bool ZoomAt(Canvas hostCanvas, double multiplier, Point cursorInHost)
    {
        double w = hostCanvas.ActualWidth;
        double h = hostCanvas.ActualHeight;
        if (w < 40 || h < 40) return false;

        double prevZoom = _zoomFactor;
        double nextZoom = Math.Clamp(prevZoom * multiplier, MinZoomFactor, MaxZoomFactor);
        if (Math.Abs(nextZoom - prevZoom) < 0.001) return false;

        if (nextZoom <= 1.005)
        {
            _zoomFactor = MinZoomFactor;
            _panX = 0.0;
            _panY = 0.0;
        }
        else
        {
            // Keep the logical point under cursorInHost anchored while zooming
            double baseScale = Math.Min(w / _currentLogicalWidth, h / LogicalHeight);
            double prevScale = baseScale * prevZoom;
            double nextScale = baseScale * nextZoom;

            double prevOriginX = ((w - (_currentLogicalWidth * prevScale)) * 0.5) + _panX;
            double prevOriginY = ((h - (LogicalHeight * prevScale)) * 0.5) + _panY;

            double logicalAnchorX = (cursorInHost.X - prevOriginX) / prevScale;
            double logicalAnchorY = (cursorInHost.Y - prevOriginY) / prevScale;

            double nextBaseX = (w - (_currentLogicalWidth * nextScale)) * 0.5;
            double nextBaseY = (h - (LogicalHeight * nextScale)) * 0.5;

            _zoomFactor = nextZoom;
            _panX = (cursorInHost.X - (logicalAnchorX * nextScale)) - nextBaseX;
            _panY = (cursorInHost.Y - (logicalAnchorY * nextScale)) - nextBaseY;
        }

        UpdateViewportFit(hostCanvas);
        return true;
    }

    /// <summary>
    /// Pans the passive wallboard viewport when zoomed above 100%, clamped cleanly to logical bounds.
    /// </summary>
    public bool PanBy(Canvas hostCanvas, double deltaX, double deltaY)
    {
        if (_zoomFactor <= 1.005) return false;
        _panX += deltaX;
        _panY += deltaY;
        UpdateViewportFit(hostCanvas);
        return true;
    }

    /// <summary>
    /// Resets viewport zoom and pan cleanly back to 100% auto-fit.
    /// </summary>
    public void ResetZoomAndPan(Canvas hostCanvas)
    {
        _zoomFactor = MinZoomFactor;
        _panX = 0.0;
        _panY = 0.0;
        UpdateViewportFit(hostCanvas);
    }

    /// <summary>
    /// Returns true if the viewport aspect ratio changed enough to warrant re-laying out fluid zone widths.
    /// </summary>
    public bool NeedsFluidRelayout(Canvas hostCanvas)
    {
        double w = hostCanvas.ActualWidth;
        double h = hostCanvas.ActualHeight;
        if (w < 80 || h < 80) return false;
        double desired = ComputeFluidLogicalWidth(w, h);
        return Math.Abs(desired - _currentLogicalWidth) >= 18.0;
    }

    /// <summary>
    /// Computes the GPU BitmapCache rasterization scale matching the real physical pixel density
    /// (viewport fit * zoom * Windows DPI) while bounding texture width to <= 4096 px.
    /// Allows sub-1.0 scales down to 0.35 so zoomed-out text rasterizes natively without blurry GPU downsampling.
    /// </summary>
    public static double ComputeStaticCacheRenderScale(double effectiveScale, double dpiScale, double logicalWidth)
    {
        double safeDpi = dpiScale > 0.0 ? Math.Max(1.0, dpiScale) : 1.0;
        double safeEffective = effectiveScale > 0.0 ? effectiveScale : 1.0;
        double maxScaleForTextureCap = 4096.0 / Math.Max(MinLogicalWidth, logicalWidth);
        return Math.Round(Math.Clamp(safeEffective * safeDpi, 0.35, Math.Min(4.0, maxScaleForTextureCap)), 4);
    }

    private static void ApplyStaticTextSharpness(Canvas staticLayer, double physicalScale)
    {
        var desiredMode = physicalScale <= 1.15 ? TextFormattingMode.Display : TextFormattingMode.Ideal;
        if (TextOptions.GetTextFormattingMode(staticLayer) != desiredMode)
        {
            TextOptions.SetTextFormattingMode(staticLayer, desiredMode);
        }
        TextOptions.SetTextRenderingMode(staticLayer, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(staticLayer, BitmapScalingMode.HighQuality);
    }

    /// <summary>
    /// Updates the uniform fit + zoom/pan transform when the host canvas resizes without rebuilding vector shapes.
    /// </summary>
    public void UpdateViewportFit(Canvas hostCanvas)
    {
        if (_logicalRoot is null || _rootScale is null) return;
        double w = hostCanvas.ActualWidth;
        double h = hostCanvas.ActualHeight;
        if (w < 40 || h < 40) return;

        double baseScale = Math.Min(w / _currentLogicalWidth, h / LogicalHeight);
        double effectiveScale = baseScale * _zoomFactor;
        _rootScale.ScaleX = effectiveScale;
        _rootScale.ScaleY = effectiveScale;

        double scaledW = _currentLogicalWidth * effectiveScale;
        double scaledH = LogicalHeight * effectiveScale;

        if (_zoomFactor <= 1.005)
        {
            _panX = 0.0;
            _panY = 0.0;
        }
        else
        {
            double maxPanX = Math.Max(0.0, ((scaledW - w) * 0.5) + 16.0);
            double maxPanY = Math.Max(0.0, ((scaledH - h) * 0.5) + 16.0);
            _panX = Math.Clamp(_panX, -maxPanX, maxPanX);
            _panY = Math.Clamp(_panY, -maxPanY, maxPanY);
        }

        double dpiScale = VisualTreeHelper.GetDpi(hostCanvas).DpiScaleX;
        if (dpiScale <= 0.0) dpiScale = 1.0;

        double left = ((w - scaledW) * 0.5) + _panX;
        double top = ((h - scaledH) * 0.5) + _panY;
        Canvas.SetLeft(_logicalRoot, Math.Round(left * dpiScale) / dpiScale);
        Canvas.SetTop(_logicalRoot, Math.Round(top * dpiScale) / dpiScale);

        if (_staticLayer is not null)
        {
            ApplyStaticTextSharpness(_staticLayer, effectiveScale * dpiScale);
            if (_staticLayer.CacheMode is BitmapCache cache)
            {
                double targetScale = ComputeStaticCacheRenderScale(effectiveScale, dpiScale, _currentLogicalWidth);
                if (Math.Abs(cache.RenderAtScale - targetScale) >= 0.002)
                {
                    cache.RenderAtScale = targetScale;
                }
            }
        }
    }

    /// <summary>
    /// Rebuilds the passive Wallboard A3 vector layout from the latest snapshot and map blueprint.
    /// Returns the projected model so callers can bind the single-line header pill cleanly.
    /// </summary>
    public PlantGridMimicModel Render(
        Canvas hostCanvas,
        ScadaSnapshot snapshot,
        MapPreset? mapPreset = null,
        string? displayPlantName = null,
        int minNumericRebuildIntervalMs = 0)
    {
        var model = PlantGridMimicModelBuilder.Build(snapshot, mapPreset, displayPlantName);
        var previousModel = LatestModel;
        LatestModel = model;

        double w = hostCanvas.ActualWidth;
        double h = hostCanvas.ActualHeight;
        if (w < 80 || h < 80)
        {
            return model;
        }

        var currentThemeMode = ScadaThemeManager.CurrentMode;
        double desiredLogicalWidth = ComputeFluidLogicalWidth(w, h);
        bool sameHostAndWidth = ReferenceEquals(_lastHostCanvas, hostCanvas)
            && _lastRenderedThemeMode == currentThemeMode
            && hostCanvas.Children.Count > 0
            && Math.Abs(desiredLogicalWidth - _currentLogicalWidth) < 0.5;
        if (sameHostAndWidth && ModelsVisuallyEqual(previousModel, model))
        {
            SyncRotorSpeedsInPlace(model);
            UpdateViewportFit(hostCanvas);
            return model;
        }

        long nowStamp = Stopwatch.GetTimestamp();
        if (minNumericRebuildIntervalMs > 0
            && sameHostAndWidth
            && _lastFullRebuildTimestamp != 0
            && !HasStructuralOrStateChange(previousModel, model)
            && Stopwatch.GetElapsedTime(_lastFullRebuildTimestamp, nowStamp).TotalMilliseconds < minNumericRebuildIntervalMs)
        {
            SyncRotorSpeedsInPlace(model);
            UpdateViewportFit(hostCanvas);
            return model;
        }

        _lastHostCanvas = hostCanvas;
        _lastRenderedThemeMode = currentThemeMode;
        _lastFullRebuildTimestamp = nowStamp;
        _currentLogicalWidth = desiredLogicalWidth;

        hostCanvas.Children.Clear();
        _dashFlows.Clear();
        _pipFlows.Clear();
        _rotors.Clear();
        _pulsingHalos.Clear();
        _consumerWindows.Clear();

        _rootScale = new ScaleTransform(1.0, 1.0);
        _logicalRoot = new Canvas
        {
            Width = _currentLogicalWidth,
            Height = LogicalHeight,
            Background = Brushes.Transparent,
            IsHitTestVisible = false,
            RenderTransform = _rootScale,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true
        };
        TextOptions.SetTextRenderingMode(_logicalRoot, TextRenderingMode.Auto);

        // Split into a GPU-cached static layer (cards, borders, text, towers, inactive tracks) and a lean
        // dynamic animation layer (spinning rotors, TranslateTransform pips, flow dashes, halos) so 30 FPS
        // animation frames trigger zero layout passes and zero DirectWrite/static re-rasterization (BL-123).
        double initScale = Math.Min(w / _currentLogicalWidth, h / LogicalHeight) * _zoomFactor;
        double initDpi = VisualTreeHelper.GetDpi(hostCanvas).DpiScaleX;
        _staticLayer = new Canvas
        {
            Width = _currentLogicalWidth,
            Height = LogicalHeight,
            Background = BgBrush,
            IsHitTestVisible = false,
            CacheMode = new BitmapCache
            {
                RenderAtScale = ComputeStaticCacheRenderScale(initScale, initDpi, _currentLogicalWidth),
                EnableClearType = true,
                SnapsToDevicePixels = true
            }
        };
        ApplyStaticTextSharpness(_staticLayer, initScale * initDpi);
        _animLayer = new Canvas
        {
            Width = _currentLogicalWidth,
            Height = LogicalHeight,
            Background = Brushes.Transparent,
            IsHitTestVisible = false
        };
        _breakerLayer = new Canvas
        {
            Width = _currentLogicalWidth,
            Height = LogicalHeight,
            Background = Brushes.Transparent,
            IsHitTestVisible = false
        };

        RenderLogicalWallboard(_staticLayer, model, _currentLogicalWidth);

        _logicalRoot.Children.Add(_staticLayer);
        _logicalRoot.Children.Add(_animLayer);
        _logicalRoot.Children.Add(_breakerLayer);

        hostCanvas.Children.Add(_logicalRoot);
        UpdateViewportFit(hostCanvas);
        ApplyCurrentAnimationPositions();

        return model;
    }

    private static bool HasStructuralOrStateChange(PlantGridMimicModel? a, PlantGridMimicModel? b)
    {
        if (a is null || b is null) return true;
        if (a.IsOffshore != b.IsOffshore
            || a.MaxFeederCount != b.MaxFeederCount
            || a.BuiltTurbineCount != b.BuiltTurbineCount
            || a.MaxPadCount != b.MaxPadCount
            || a.UtilityBlackoutActive != b.UtilityBlackoutActive
            || a.PlantEmergencyActive != b.PlantEmergencyActive
            || a.Bus34KvEnergized != b.Bus34KvEnergized
            || a.ConsumerAssessment.VisualState != b.ConsumerAssessment.VisualState
            || a.Substation.IsBuilt != b.Substation.IsBuilt
            || a.Substation.LotoLocked != b.Substation.LotoLocked
            || a.Substation.CommsLoss != b.Substation.CommsLoss
            || a.Substation.IsTrippedOrBlackout != b.Substation.IsTrippedOrBlackout
            || a.Substation.IsThermalWarning != b.Substation.IsThermalWarning
            || a.Substation.PoiSwitchKind != b.Substation.PoiSwitchKind
            || a.Substation.PoiBreakerClosed != b.Substation.PoiBreakerClosed
            || a.Substation.ConstructionOverlay != b.Substation.ConstructionOverlay
            || !string.Equals(a.Substation.BannerOverrideText, b.Substation.BannerOverrideText, StringComparison.Ordinal)
            || !string.Equals(a.Substation.StatusFooterText, b.Substation.StatusFooterText, StringComparison.Ordinal)
            || a.Bess.IsBuilt != b.Bess.IsBuilt
            || a.Bess.VisualMode != b.Bess.VisualMode
            || a.Bess.LotoLocked != b.Bess.LotoLocked
            || a.Bess.CommsLoss != b.Bess.CommsLoss
            || a.Bess.TopSwitchKind != b.Bess.TopSwitchKind
            || a.Bess.AuxSwitchKind != b.Bess.AuxSwitchKind
            || a.Bess.ConstructionOverlay != b.Bess.ConstructionOverlay
            || a.Bess.Racks.Count != b.Bess.Racks.Count
            || a.AuxBus.Source != b.AuxBus.Source
            || a.AuxBus.IsDeadBus != b.AuxBus.IsDeadBus
            || a.AuxBus.GridAuxFeedActive != b.AuxBus.GridAuxFeedActive
            || a.AuxBus.GridToAtsStandbyFlow != b.AuxBus.GridToAtsStandbyFlow
            || a.AuxBus.DieselToAtsFlowActive != b.AuxBus.DieselToAtsFlowActive
            || a.AuxBus.DieselToAtsStandbyFlow != b.AuxBus.DieselToAtsStandbyFlow
            || a.AuxBus.UpsToAtsFlowActive != b.AuxBus.UpsToAtsFlowActive
            || a.AuxBus.UpsToAtsStandbyFlow != b.AuxBus.UpsToAtsStandbyFlow
            || a.AuxBus.BessToAtsStandbyFlow != b.AuxBus.BessToAtsStandbyFlow
            || a.AuxBus.AtsPower.BessFeedLive != b.AuxBus.AtsPower.BessFeedLive
            || a.AuxBus.AtsToUpsFlowActive != b.AuxBus.AtsToUpsFlowActive
            || a.AuxBus.DieselRunning != b.AuxBus.DieselRunning
            || a.AuxBus.DieselTestOrSpooling != b.AuxBus.DieselTestOrSpooling
            || a.AuxBus.DieselBreakerClosed != b.AuxBus.DieselBreakerClosed
            || a.AuxBus.DieselLotoLocked != b.AuxBus.DieselLotoLocked
            || a.AuxBus.UpsBreakerClosed != b.AuxBus.UpsBreakerClosed
            || a.AuxBus.UpsLotoLocked != b.AuxBus.UpsLotoLocked
            || a.AuxBus.UpsBuilt != b.AuxBus.UpsBuilt
            || a.AuxBus.AtsBuilt != b.AuxBus.AtsBuilt
            || a.AuxBus.DieselBuilt != b.AuxBus.DieselBuilt
            || a.AuxBus.UpsConstructionOverlay != b.AuxBus.UpsConstructionOverlay
            || a.AuxBus.AtsConstructionOverlay != b.AuxBus.AtsConstructionOverlay
            || a.AuxBus.DieselConstructionOverlay != b.AuxBus.DieselConstructionOverlay
            || a.AuxBus.AtsSwitchKind != b.AuxBus.AtsSwitchKind
            || a.AuxBus.UpsSwitchKind != b.AuxBus.UpsSwitchKind
            || a.AuxBus.DieselSwitchKind != b.AuxBus.DieselSwitchKind
            || a.VisibleFeeders.Count != b.VisibleFeeders.Count)
        {
            return true;
        }

        for (int i = 0; i < a.Bess.Racks.Count; i++)
        {
            if (a.Bess.Racks[i].VisualState != b.Bess.Racks[i].VisualState) return true;
        }

        for (int i = 0; i < a.VisibleFeeders.Count; i++)
        {
            var fa = a.VisibleFeeders[i];
            var fb = b.VisibleFeeders[i];
            if (!string.Equals(fa.FeederId, fb.FeederId, StringComparison.Ordinal)
                || fa.BuiltTurbineCount != fb.BuiltTurbineCount
                || fa.BreakerClosed != fb.BreakerClosed
                || fa.LotoLocked != fb.LotoLocked
                || fa.BreakerFaulted != fb.BreakerFaulted
                || fa.IsExporting != fb.IsExporting
                || fa.SwitchKind != fb.SwitchKind
                || fa.ConstructionOverlay != fb.ConstructionOverlay
                || fa.Slots.Count != fb.Slots.Count)
            {
                return true;
            }

            for (int j = 0; j < fa.Slots.Count; j++)
            {
                // RotorSpeedMultiplier is updated in-place via SyncRotorSpeedsInPlace so wind gusts
                // and spin-down RPM ramps never force a full canvas teardown + BitmapCache re-rasterization.
                if (fa.Slots[j].VisualState != fb.Slots[j].VisualState
                    || !string.Equals(fa.Slots[j].TurbineId, fb.Slots[j].TurbineId, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Updates existing spinning rotor speeds in-place when a full visual rebuild is skipped,
    /// keeping spin-down and wind-gust RPM changes silky-smooth with zero WPF layout or BitmapCache churn.
    /// </summary>
    private void SyncRotorSpeedsInPlace(PlantGridMimicModel model)
    {
        if (_rotors.Count == 0)
        {
            return;
        }

        for (int i = 0; i < model.VisibleFeeders.Count; i++)
        {
            var slots = model.VisibleFeeders[i].Slots;
            for (int j = 0; j < slots.Count; j++)
            {
                var slot = slots[j];
                if (string.IsNullOrEmpty(slot.TurbineId))
                {
                    continue;
                }

                for (int r = 0; r < _rotors.Count; r++)
                {
                    if (string.Equals(_rotors[r].UnitKey, slot.TurbineId, StringComparison.OrdinalIgnoreCase))
                    {
                        _rotors[r].SpeedMult = slot.RotorSpeedMultiplier;
                        break;
                    }
                }
            }
        }
    }

    private static bool ModelsVisuallyEqual(PlantGridMimicModel? a, PlantGridMimicModel? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        if (!string.Equals(a.HeaderMapPillText, b.HeaderMapPillText, StringComparison.Ordinal)
            || a.IsOffshore != b.IsOffshore
            || a.MaxFeederCount != b.MaxFeederCount
            || a.BuiltTurbineCount != b.BuiltTurbineCount
            || a.MaxPadCount != b.MaxPadCount
            || a.UtilityBlackoutActive != b.UtilityBlackoutActive
            || a.PlantEmergencyActive != b.PlantEmergencyActive
            || a.Bus34KvEnergized != b.Bus34KvEnergized
            || Math.Abs(a.TotalFeederGenerationMw - b.TotalFeederGenerationMw) > 0.04
            || Math.Abs(a.WindToSubstationMw - b.WindToSubstationMw) > 0.04
            || Math.Abs(a.PoiExportMw - b.PoiExportMw) > 0.04
            || Math.Abs(a.PoiImportMw - b.PoiImportMw) > 0.04
            || Math.Abs(a.ExternalGridFeedMw - b.ExternalGridFeedMw) > 0.04
            || Math.Abs(a.GridDemandMw - b.GridDemandMw) > 0.04
            || Math.Abs(a.SpotPriceUsdPerMwh - b.SpotPriceUsdPerMwh) > 0.04
            || !Equals(a.ConsumerAssessment, b.ConsumerAssessment)
            || !Equals(a.PowerBalance, b.PowerBalance)
            || !Equals(a.Substation, b.Substation)
            || !Equals(a.AuxBus, b.AuxBus)
            || !BessVisuallyEqual(a.Bess, b.Bess)
            || a.VisibleFeeders.Count != b.VisibleFeeders.Count)
        {
            return false;
        }

        for (int i = 0; i < a.VisibleFeeders.Count; i++)
        {
            if (!FeederVisuallyEqual(a.VisibleFeeders[i], b.VisibleFeeders[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool BessVisuallyEqual(MimicBessModel a, MimicBessModel b)
    {
        if (a.IsBuilt != b.IsBuilt
            || a.VisualMode != b.VisualMode
            || a.ConstructionOverlay != b.ConstructionOverlay
            || !string.Equals(a.ModeBadgeText, b.ModeBadgeText, StringComparison.Ordinal)
            || !string.Equals(a.ModeDetailText, b.ModeDetailText, StringComparison.Ordinal)
            || Math.Abs(a.SocPct - b.SocPct) > 0.09
            || Math.Abs(a.SohPct - b.SohPct) > 0.09
            || Math.Abs(a.RatedPowerMw - b.RatedPowerMw) > 0.04
            || Math.Abs(a.CapacityMwh - b.CapacityMwh) > 0.04
            || a.LotoLocked != b.LotoLocked
            || a.CommsLoss != b.CommsLoss
            || a.TopSwitchKind != b.TopSwitchKind
            || a.AuxSwitchKind != b.AuxSwitchKind
            || Math.Abs(a.WindToBessMw - b.WindToBessMw) > 0.04
            || Math.Abs(a.GridToBessMw - b.GridToBessMw) > 0.04
            || Math.Abs(a.BessToSubMw - b.BessToSubMw) > 0.04
            || Math.Abs(a.DieselToBessMw - b.DieselToBessMw) > 0.04
            || Math.Abs(a.BessToAuxMw - b.BessToAuxMw) > 0.04
            || a.Racks.Count != b.Racks.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Racks.Count; i++)
        {
            if (!Equals(a.Racks[i], b.Racks[i])) return false;
        }

        return true;
    }

    private static bool FeederVisuallyEqual(MimicFeederModel a, MimicFeederModel b)
    {
        if (!string.Equals(a.FeederId, b.FeederId, StringComparison.Ordinal)
            || a.PlannedSlotCount != b.PlannedSlotCount
            || a.BuiltTurbineCount != b.BuiltTurbineCount
            || a.OnlineTurbineCount != b.OnlineTurbineCount
            || a.FaultTurbineCount != b.FaultTurbineCount
            || a.TimeoutTurbineCount != b.TimeoutTurbineCount
            || Math.Abs(a.ExportMw - b.ExportMw) > 0.04
            || a.BreakerClosed != b.BreakerClosed
            || a.LotoLocked != b.LotoLocked
            || a.BreakerFaulted != b.BreakerFaulted
            || a.IsExporting != b.IsExporting
            || a.ConstructionOverlay != b.ConstructionOverlay
            || a.SwitchKind != b.SwitchKind
            || !string.Equals(a.StatusBadgeText, b.StatusBadgeText, StringComparison.Ordinal)
            || a.Slots.Count != b.Slots.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Slots.Count; i++)
        {
            var sa = a.Slots[i];
            var sb = b.Slots[i];
            if (!string.Equals(sa.TurbineId, sb.TurbineId, StringComparison.Ordinal)
                || sa.VisualState != sb.VisualState
                || Math.Abs(sa.ActivePowerMw - sb.ActivePowerMw) > 0.04
                || Math.Abs(sa.RotorSpeedMultiplier - sb.RotorSpeedMultiplier) > 0.05)
            {
                return false;
            }
        }

        return true;
    }

    private void RenderLogicalWallboard(Canvas root, PlantGridMimicModel m, double logicalW)
    {
        bool isOffshore = m.IsOffshore;
        bool subUnbuilt = !m.Substation.IsBuilt;
        bool bessUnbuilt = !m.Bess.IsBuilt;

        // Distribute extra fluid horizontal width across the 3 primary columns (circles/rotors stay 1:1!)
        double extraW = Math.Max(0.0, logicalW - MinLogicalWidth);
        double extraLeft = Math.Round(extraW * 0.42);
        double extraCenter = Math.Round(extraW * 0.34);

        double fdrZoneX = 12.0;
        double fdrZoneW = (isOffshore ? 242.0 : 276.0) + extraLeft;
        double bus34X = fdrZoneX + fdrZoneW + 24.0;

        double ossX = bus34X + 22.0;
        const double ossW = 64.0;
        double shorelineX = ossX + ossW + 26.0;

        double subX = isOffshore ? (shorelineX + 46.0) : (bus34X + 54.0);
        double subW = (isOffshore ? 216.0 : 256.0) + extraCenter;
        const double auxGutterW = 24.0;
        double bessW = subW - auxGutterW;
        double auxGutterX = subX + subW - 10.0;

        double bus138X = subX + subW + 18.0;
        double poiBrkX = bus138X + 30.0;
        double rightX = poiBrkX + 32.0;
        double rightW = Math.Max(186.0, logicalW - rightX - 12.0);

        // Tight 392px vertical proportions tuned for 1080p (~2.5:1) with zero text shrinkage
        const double mainLineY = 86.0;
        const double subY = 10.0, subH = 114.0;
        const double bessY = 144.0, bessH = 114.0;
        const double auxY = 278.0, auxH = 104.0;

        // Offshore ocean backdrop & Shoreline boundary
        if (isOffshore)
        {
            double oceanW = shorelineX - 6.0;
            AddRect(root, 6, 8, oceanW, 376, 6, OceanBgBrush, OceanLineBrush, 1.0);
            AddText(root, 16, 12, "OFFSHORE LEASE BLOCK (ATLANTIC)", 9.4, SkyBrush, FontWeights.Bold);
            root.Children.Add(new Line
            {
                X1 = shorelineX, Y1 = 10, X2 = shorelineX, Y2 = 382,
                Stroke = SkyBrush, StrokeThickness = 1.2,
                StrokeDashArray = [4, 4], Opacity = 0.7
            });
            AddRect(root, shorelineX - 42, 366, 84, 16, 3, RecessedBrush, OceanLineBrush, 1.0);
            AddCenteredText(root, shorelineX, 368.5, "SHORELINE", 8.8, SkyBrush, FontWeights.Bold);
        }

        // =====================================================================
        // 1. LEFT ZONE: ACTIVE-ONLY MV COLLECTOR FEEDERS + EMPTY GROWTH SLOTS
        // =====================================================================
        double fdrTop = isOffshore ? 26.0 : 10.0;
        double fdrH = isOffshore ? 336.0 : 372.0;
        AddRect(root, fdrZoneX, fdrTop, fdrZoneW, fdrH, 5, CardBrush, BorderNominalBrush, 1.0);
        AddText(root, fdrZoneX + 10, fdrTop + 6, isOffshore ? "INTER-ARRAY FEEDERS (34.5 kV)" : "MV COLLECTOR FEEDERS (34.5 kV)", 9.6, TextMutedBrush, FontWeights.Bold);
        AddRightText(root, fdrZoneX + fdrZoneW - 10, fdrTop + 6, $"{m.TotalFeederGenerationMw:F1} MW", 10.4, m.TotalFeederGenerationMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw ? TealBrush : TextMutedBrush, FontWeights.Bold);

        if (m.VisibleFeeders.Count == 0)
        {
            AddRect(root, fdrZoneX + 12, fdrTop + 28, fdrZoneW - 24, fdrH - 40, 4, RecessedBrush, SlotBorderBrush, 1.2, dashArray: [5, 4]);
            AddCenteredText(root, fdrZoneX + (fdrZoneW * 0.5), fdrTop + (fdrH * 0.43), "0 TURBINES COMMISSIONED", 11.0, TextMutedBrush, FontWeights.Bold);
            AddCenteredText(root, fdrZoneX + (fdrZoneW * 0.5), fdrTop + (fdrH * 0.52), "No active collector feeders", 9.5, TextDimBrush);
        }
        else
        {
            int maxRows = Math.Max(m.MaxFeederCount, m.VisibleFeeders.Count);
            const double padX = 8.0, topPad = 26.0, botPad = 8.0;
            double gap = maxRows >= 7 ? 3.8 : 6.0;
            double availH = fdrH - topPad - botPad - (gap * Math.Max(0, maxRows - 1));
            double stripH = Math.Min(isOffshore ? 72.0 : 41.0, availH / Math.Max(1, maxRows));
            double startY = fdrTop + topPad;
            double stripW = fdrZoneW - (padX * 2.0);
            bool compact = stripH < 52.0;

            int unitSeed = 0;
            for (int fi = 0; fi < m.VisibleFeeders.Count; fi++)
            {
                var f = m.VisibleFeeders[fi];
                double sx = fdrZoneX + padX;
                double sy = startY + (fi * (stripH + gap));

                if (f.ConstructionOverlay != MimicConstructionOverlay.NONE)
                {
                    DrawConstructionFrame(root, sx, sy, stripW, stripH, 4, f.ConstructionOverlay == MimicConstructionOverlay.LOTO_REQUIRED, 2.5);
                }
                else
                {
                    Brush borderBrush = f.LotoLocked
                        ? LotoBorderBrush
                        : (f.BreakerFaulted || f.FaultTurbineCount > 0
                            ? RedBrush
                            : (!f.BreakerClosed || f.TimeoutTurbineCount > 0 ? AmberBrush : BorderNominalBrush));
                    double thickness = ReferenceEquals(borderBrush, BorderNominalBrush) ? 1.0 : 1.6;
                    AddRect(root, sx, sy, stripW, stripH, 4, f.LotoLocked ? LotoBgBrush : CardNestedBrush, borderBrush, thickness);
                }

                var (badgeFg, badgeBg) = ResolveFeederBadgeBrushes(f);
                double metaW = compact ? 54.0 : 62.0;

                AddText(root, sx + 7, sy + (compact ? 4 : 8), f.FeederId, compact ? 9.2 : 10.4, TextPrimaryBrush, FontWeights.Bold);
                AddText(root, sx + 7, sy + (compact ? 18 : 24), $"{f.ExportMw:F1}MW", compact ? 8.9 : 10.2, f.ExportMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw ? TealBrush : TextMutedBrush, FontWeights.Bold);
                if (!compact)
                {
                    AddRect(root, sx + 7, sy + 42, 44, 14, 2, badgeBg, null, 0);
                    AddCenteredText(root, sx + 29, sy + 43, f.StatusBadgeText, 8.4, badgeFg, FontWeights.Bold);
                }

                double bayX = sx + metaW;
                double bayW = stripW - metaW - (compact ? 39.0 : 8.0);
                int slotCount = f.Slots.Count;
                bool twoRowUnits = slotCount > 6 && stripH >= 58.0;
                int uCols = twoRowUnits ? (int)Math.Ceiling(slotCount / 2.0) : Math.Max(1, slotCount);
                int uRows = twoRowUnits ? 2 : 1;
                double cellW = bayW / uCols;
                double cellH = (stripH - 4.0) / uRows;
                double rotorR = Math.Min(compact ? 7.4 : (twoRowUnits ? 8.4 : 12.2), Math.Min(cellW * 0.35, cellH * 0.28));

                for (int si = 0; si < slotCount; si++)
                {
                    var slot = f.Slots[si];
                    int uc = si % uCols;
                    int ur = si / uCols;
                    double tcx = bayX + (uc * cellW) + (cellW * 0.5);
                    double cellMidY = sy + 2.0 + (ur * cellH) + (cellH * 0.5);
                    double tcy = sy + 2.0 + (ur * cellH) + (cellH * (compact ? 0.37 : 0.36));

                    if (slot.VisualState == MimicTurbineVisualState.EMPTY_SLOT)
                    {
                        DrawEmptyTurbineSlot(root, tcx, cellMidY, cellW, cellH);
                    }
                    else
                    {
                        unitSeed++;
                        string unitKey = slot.TurbineId ?? $"{f.FeederId}-S{si}";
                        DrawTurbineIcon(root, tcx, tcy, rotorR, slot, unitKey, isOffshore, unitSeed * 29.0);
                    }
                }

                if (compact)
                {
                    AddRect(root, sx + stripW - 37, sy + ((stripH - 14.0) * 0.5), 32, 14, 2, badgeBg, null, 0);
                    AddCenteredText(root, sx + stripW - 21, sy + ((stripH - 10.5) * 0.5), f.StatusBadgeText, 7.9, badgeFg, FontWeights.Bold);
                }

                double tapY = sy + (stripH * 0.5);
                Brush lineBrush = f.LotoLocked
                    ? LotoBorderBrush
                    : (f.BreakerFaulted ? RedBrush : ((!f.BreakerClosed || f.SwitchKind == MimicSwitchKind.COMMS_LOSS) ? AmberBrush : (f.FaultTurbineCount > 0 ? AmberBrush : TealBrush)));

                DrawHybridFlow(root, [new Point(fdrZoneX + fdrZoneW, tapY), new Point(bus34X, tapY)], lineBrush, f.IsExporting, compact ? 2.2 : 2.8, reverse: false, showChevron: false);
                DrawBreakerSymbol(_breakerLayer ?? root, (fdrZoneX + fdrZoneW + bus34X) * 0.5, tapY, f.SwitchKind, compact ? 10.5 : 12.0, isVertical: false, lineBrush);
            }
        }

        // =====================================================================
        // 2. 34.5 kV COLLECTOR BUSBAR (+ OFFSHORE OSS / SUBSEA) & PATH 1 (WIND -> BESS)
        // =====================================================================
        double bus34Top = fdrTop + 24.0;
        double bus34Bot = fdrTop + fdrH - 22.0;
        Brush bus34Brush = subUnbuilt ? TextDimBrush : (m.Substation.LotoLocked ? LotoBorderBrush : (m.Bus34KvEnergized ? SkyBrush : BorderNominalBrush));
        root.Children.Add(new Line
        {
            X1 = bus34X, Y1 = bus34Top, X2 = bus34X, Y2 = bus34Bot,
            Stroke = bus34Brush, StrokeThickness = 4.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        });
        AddCenteredText(root, bus34X, bus34Top - 15, "34.5 kV", 9.0, SkyBrush, FontWeights.Bold);

        bool windToSubActive = !subUnbuilt && !m.UtilityBlackoutActive && !m.Substation.IsTrippedOrBlackout && m.Substation.PoiBreakerClosed && !m.Substation.LotoLocked
            && m.WindToSubstationMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw;
        bool windToBessActive = !bessUnbuilt && !subUnbuilt && !m.UtilityBlackoutActive && !m.Substation.LotoLocked && !m.Bess.LotoLocked
            && m.Bess.WindToBessMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw;
        bool anyFaultTurbine = m.VisibleFeeders.Any(static f => f.FaultTurbineCount > 0);
        Brush windFlowBrush = anyFaultTurbine ? AmberBrush : TealBrush;
        double bessMidY = bessY + (bessH * 0.5);

        if (isOffshore)
        {
            const double ossY = 48.0, ossH = 76.0;
            double onshoreTapX = subX - 22.0;
            bool subseaActive = m.TotalFeederGenerationMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw && !m.UtilityBlackoutActive && !m.Substation.LotoLocked;

            DrawHybridFlow(root, [new Point(bus34X, mainLineY), new Point(ossX, mainLineY)], TealBrush, subseaActive, 3.0, reverse: false, showChevron: false);
            AddRect(root, ossX, ossY, ossW, ossH, 4, CardBrush, SkyBrush, 1.2);
            AddCenteredText(root, ossX + (ossW * 0.5), ossY + 4, "OSS", 10.2, SkyBrush, FontWeights.Bold);
            DrawTransformer(root, ossX + (ossW * 0.5), ossY + 38, 10.5, subseaActive, null);
            AddCenteredText(root, ossX + (ossW * 0.5), ossY + 56, "34.5→138kV", 8.2, TextMutedBrush);

            DrawHybridFlow(root, [new Point(ossX + ossW, mainLineY), new Point(onshoreTapX, mainLineY)], TealBrush, subseaActive, 3.4, reverse: false, showChevron: true);
            AddCenteredText(root, shorelineX, mainLineY - 20, "SUBSEA", 8.2, SkyBrush, FontWeights.Bold);
            DrawHybridFlow(root, [new Point(onshoreTapX, mainLineY), new Point(subX, mainLineY)], windFlowBrush, windToSubActive, 3.2, reverse: false, showChevron: false);

            if (!bessUnbuilt)
            {
                DrawHybridFlow(root, [new Point(onshoreTapX, mainLineY), new Point(onshoreTapX, bessMidY), new Point(subX, bessMidY)], SkyBrush, windToBessActive, 2.6, reverse: false, showChevron: windToBessActive, inactiveBrush: AuxInactiveTrackBrush);
                if (windToBessActive)
                {
                    AddCenteredText(root, onshoreTapX + 2, bessMidY - 18, "W→B", 8.0, SkyBrush, FontWeights.Bold);
                }
            }
        }
        else
        {
            DrawHybridFlow(root, [new Point(bus34X, mainLineY), new Point(subX, mainLineY)], windFlowBrush, windToSubActive, 3.2, reverse: false, showChevron: true, unbuiltDashed: subUnbuilt);
            if (!bessUnbuilt)
            {
                DrawHybridFlow(root, [new Point(bus34X, bessMidY), new Point(subX, bessMidY)], SkyBrush, windToBessActive, 2.8, reverse: false, showChevron: windToBessActive, inactiveBrush: AuxInactiveTrackBrush);
                if (windToBessActive)
                {
                    AddCenteredText(root, (bus34X + subX) * 0.5, bessMidY - 18, $"WIND {m.Bess.WindToBessMw:F1}", 8.2, SkyBrush, FontWeights.Bold);
                }
                else
                {
                    AddCenteredText(root, (bus34X + subX) * 0.5, bessMidY - 14, "34.5kV", 7.5, LabelFaintBrush);
                }
            }
        }

        // =====================================================================
        // 3. MAIN SUBSTATION (SUB-001)
        // =====================================================================
        var sub = m.Substation;
        if (sub.ConstructionOverlay != MimicConstructionOverlay.NONE)
        {
            DrawConstructionFrame(root, subX, subY, subW, subH, 5, sub.ConstructionOverlay == MimicConstructionOverlay.LOTO_REQUIRED, 3.0);
        }
        else
        {
            Brush subBorder = subUnbuilt
                ? TextDimBrush
                : (sub.LotoLocked ? LotoBorderBrush : (sub.IsTrippedOrBlackout ? RedBrush : (sub.CommsLoss || sub.IsThermalWarning ? AmberBrush : BorderNominalBrush)));
            double thickness = ReferenceEquals(subBorder, BorderNominalBrush) ? 1.0 : 1.7;
            DoubleCollection? dash = subUnbuilt ? [5, 4] : (sub.CommsLoss ? [4, 3] : null);
            AddRect(root, subX, subY, subW, subH, 5, subUnbuilt ? RecessedBrush : (sub.LotoLocked ? LotoBgBrush : CardBrush), subBorder, thickness, dash);
        }

        AddText(root, subX + 10, subY + 6, isOffshore ? "ONSHORE SUB (SUB-001)" : "MAIN SUBSTATION (SUB-001)", 9.5, sub.LotoLocked ? LotoTextBrush : TextMutedBrush, FontWeights.Bold);
        AddRect(root, subX + subW - 52, subY + 5, 44, 15, 3, RecessedBrush, sub.ConstructionOverlay != MimicConstructionOverlay.NONE ? HazardYellowBrush : BorderNominalBrush, 1.0);
        AddCenteredText(root, subX + subW - 30, subY + 7, $"TIER {sub.Tier}", 8.9, sub.ConstructionOverlay != MimicConstructionOverlay.NONE ? HazardYellowBrush : (subUnbuilt ? TextDimBrush : TealBrush), FontWeights.Bold);

        if (subUnbuilt)
        {
            AddCenteredText(root, subX + (subW * 0.5), subY + 52, "SUBSTATION NOT BUILT", 11.0, TextMutedBrush, FontWeights.Bold);
            AddCenteredText(root, subX + (subW * 0.5), subY + 70, "Tier 0 Site Pad", 9.4, TextDimBrush);
        }
        else
        {
            AddRect(root, subX + 10, subY + 23, subW - 20, 31, 3, RecessedBrush, sub.ConstructionOverlay != MimicConstructionOverlay.NONE ? HazardYellowBrush : BorderMutedBrush, 1.0);
            if (sub.ConstructionOverlay != MimicConstructionOverlay.NONE && !string.IsNullOrWhiteSpace(sub.BannerOverrideText))
            {
                AddText(root, subX + 16, subY + 26, sub.BannerOverrideText, 8.8, HazardYellowBrush, FontWeights.Bold);
                AddText(root, subX + 16, subY + 39, sub.LotoLocked ? "ISOLATED UNDER LOTO CLEARANCE" : "NON-LOTO SITE CONSTRUCTION ACTIVE", 8.1, sub.LotoLocked ? LotoTextBrush : TextMutedBrush);
            }
            else
            {
                AddText(root, subX + 16, subY + 26, sub.CommsLoss ? "Top-Oil: --- °C" : $"Top-Oil: {sub.TopOilTempC:F0}°C", 9.4, (sub.CommsLoss || sub.IsThermalWarning) ? AmberBrush : TextPrimaryBrush);
                AddRightText(root, subX + subW - 16, subY + 26, $"Cap: {sub.EffectivePoiCapMw:F0} MW", 9.4, TextMutedBrush);
                string subLine2 = sub.BannerOverrideText ?? (m.Bess.GridToBessMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw ? "REVERSE FLOW TO BESS BUS" : "34.5 kV → 138 kV STEP-UP");
                Brush subLine2Brush = m.PlantEmergencyActive || sub.IsTrippedOrBlackout
                    ? RedBrush
                    : (sub.BannerOverrideText is not null ? AmberBrush : (m.Bess.GridToBessMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw ? SkyBrush : TextMutedBrush));
                AddText(root, subX + 16, subY + 39, subLine2, 8.5, subLine2Brush, sub.BannerOverrideText is not null ? FontWeights.Bold : FontWeights.Normal);
            }

            double xfCx = subX + (subW * 0.48);
            const double xfCy = mainLineY;
            bool xfDe = sub.IsTrippedOrBlackout || sub.LotoLocked || sub.Tier == 0;
            root.Children.Add(new Line { X1 = subX, Y1 = xfCy, X2 = xfCx - 20, Y2 = xfCy, Stroke = xfDe ? TextDimBrush : SkyBrush, StrokeThickness = 2.2 });
            Brush? xfAbnormal = sub.IsTrippedOrBlackout ? RedBrush : (sub.LotoLocked ? LotoBorderBrush : ((sub.IsThermalWarning || sub.CommsLoss) ? AmberBrush : null));
            DrawTransformer(root, xfCx, xfCy, 12.5, !xfDe, xfAbnormal);
            root.Children.Add(new Line { X1 = xfCx + 20, Y1 = xfCy, X2 = subX + subW, Y2 = xfCy, Stroke = xfDe ? TextDimBrush : (m.Bess.GridToBessMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw ? SkyBrush : TealBrush), StrokeThickness = 2.2 });

            Brush footerBrush = sub.LotoLocked ? LotoTextBrush : (sub.IsTrippedOrBlackout ? RedBrush : (sub.CommsLoss ? AmberBrush : TealBrush));
            AddCenteredText(root, xfCx, subY + 99, sub.StatusFooterText, 8.6, footerBrush, FontWeights.Bold);
        }

        // =====================================================================
        // 4. DEDICATED RIGHT AUX CONDUIT GUTTER (ZERO CROSSING OVER BESS)
        // =====================================================================
        bool gridAuxActive = m.AuxBus.GridAuxFeedActive;
        bool gridAuxStandby = m.AuxBus.GridToAtsStandbyFlow;
        Brush gridAuxBrush = gridAuxActive ? TealBrush : (gridAuxStandby ? AmberBrush : AuxInactiveTrackBrush);
        DrawHybridFlow(root, [new Point(auxGutterX, subY + subH), new Point(auxGutterX, auxY)], gridAuxBrush, gridAuxActive || gridAuxStandby, 2.4, reverse: false, showChevron: true, inactiveBrush: AuxInactiveTrackBrush);
        var tapDot = new Ellipse { Width = 7.2, Height = 7.2, Fill = RecessedBrush, Stroke = (gridAuxActive || gridAuxStandby) ? gridAuxBrush : TextDimBrush, StrokeThickness = 1.3 };
        Canvas.SetLeft(tapDot, auxGutterX - 3.6);
        Canvas.SetTop(tapDot, subY + subH + 6.4);
        root.Children.Add(tapDot);
        AddText(root, auxGutterX + 6, bessY + (bessH * 0.5) - 4, "AUX", 7.8, (gridAuxActive || gridAuxStandby) ? gridAuxBrush : TextDimBrush, FontWeights.Bold);

        if (m.AuxBus.AtsSwitchKind != MimicSwitchKind.UNBUILT)
        {
            double auxBreakerRowY = bessY + bessH + ((auxY - (bessY + bessH)) * 0.5);
            DrawBreakerSymbol(_breakerLayer ?? root, auxGutterX, auxBreakerRowY, m.AuxBus.AtsSwitchKind, 10.5, isVertical: true, gridAuxBrush);
            Brush atsTagBrush = m.AuxBus.AtsSwitchKind switch
            {
                MimicSwitchKind.FAULT => RedBrush,
                MimicSwitchKind.LOTO => LotoTextBrush,
                MimicSwitchKind.OPEN or MimicSwitchKind.COMMS_LOSS => AmberBrush,
                _ => TextDimBrush
            };
            AddText(root, auxGutterX + 8.0, auxBreakerRowY - 4.5, "ATS", 7.0, atsTagBrush, FontWeights.Bold);
        }

        // =====================================================================
        // 5. BESS STORAGE YARD & PCS (BES-001) + PATH 2 (SUBSTATION <-> BESS TOP)
        // =====================================================================
        var bess = m.Bess;
        var bs = ResolveBessPalette(bess.VisualMode);
        double bessBusX = subX + (bessW * 0.5);
        bool subToBessImport = bess.GridToBessMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw;
        bool bessToSubDisch = bess.BessToSubMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw;
        bool bessTopActive = subToBessImport || bessToSubDisch;
        Brush bessTopBrush = subToBessImport ? SkyBrush : (bess.VisualMode == MimicBessVisualMode.AUTO ? CyanAutoBrush : TealBrush);

        DrawHybridFlow(root, [new Point(bessBusX, subY + subH), new Point(bessBusX, bessY)], bessTopBrush, bessTopActive, 3.2, reverse: bessToSubDisch, showChevron: false, unbuiltDashed: bessUnbuilt);
        if (!bessUnbuilt)
        {
            DrawBreakerSymbol(_breakerLayer ?? root, bessBusX, subY + subH + ((bessY - (subY + subH)) * 0.5), bess.TopSwitchKind, 11.0, isVertical: true, bessTopBrush);
            if (subToBessImport)
            {
                AddText(root, bessBusX + 11, subY + subH + 4, $"IMP {bess.GridToBessMw:F1} MW", 8.8, SkyBrush, FontWeights.Bold);
            }
            else if (bessToSubDisch)
            {
                AddText(root, bessBusX + 11, subY + subH + 4, $"DIS {bess.BessToSubMw:F1} MW", 8.8, bessTopBrush, FontWeights.Bold);
            }
        }

        if (bess.ConstructionOverlay != MimicConstructionOverlay.NONE)
        {
            DrawConstructionFrame(root, subX, bessY, bessW, bessH, 5, bess.ConstructionOverlay == MimicConstructionOverlay.LOTO_REQUIRED, 2.8);
        }
        else
        {
            AddRect(root, subX, bessY, bessW, bessH, 5, bs.Fill, bs.Border, bs.StrokeWidth, bs.DashArray);
        }

        bool narrowBess = bessW < 210.0;
        AddText(root, subX + 9, bessY + 6, narrowBess ? "BESS (BES-001)" : "BESS & PCS (BES-001)", narrowBess ? 8.8 : 9.5, bess.LotoLocked ? LotoTextBrush : TextMutedBrush, FontWeights.Bold);
        double pillW = Math.Min(82.0, (bess.ModeBadgeText.Length * 6.2) + 12.0);
        bool bessConstruct = bess.ConstructionOverlay != MimicConstructionOverlay.NONE;
        AddRect(root, subX + bessW - pillW - 8, bessY + 5, pillW, 14, 3, bessConstruct ? HazardPillBgBrush : bs.PillBg, bessConstruct ? HazardYellowBrush : bs.Border, 0.9);
        AddCenteredText(root, subX + bessW - (pillW * 0.5) - 8, bessY + 6.5, bess.ModeBadgeText, 8.3, bessConstruct ? HazardYellowBrush : bs.PillText, FontWeights.Bold);

        if (bessUnbuilt)
        {
            AddCenteredText(root, subX + (bessW * 0.5), bessY + 50, "0 BESS RACKS INSTALLED", 10.2, TextMutedBrush, FontWeights.Bold);
            AddCenteredText(root, subX + (bessW * 0.5), bessY + 68, "Uncommissioned Yard", 9.0, TextDimBrush);
        }
        else
        {
            double bx = subX + 10.0, by = bessY + 23.0, bw = bessW - 20.0;
            const double bh = 17.0;
            AddRect(root, bx, by, bw, bh, 3, RecessedBrush, BorderNominalBrush, 1.0);
            double socFrac = Math.Clamp(bess.SocPct / 100.0, 0.0, 1.0);
            var bessSocSeverity = ClassifyBessSocSeverity(bess.SocPct);
            Brush socFill = (bess.CommsLoss || bess.LotoLocked)
                ? TextDimBrush
                : (bessSocSeverity == SensorThresholdSeverity.CRITICAL
                    ? RedBrush
                    : (bessSocSeverity == SensorThresholdSeverity.WARNING
                        ? AmberBrush
                        : (ReferenceEquals(bs.Accent, TextMutedBrush) ? TealBrush : bs.Accent)));
            if (socFrac > 0.005)
            {
                bool isLight = ScadaThemeManager.CurrentMode != UiThemeMode.GraphiteDark;
                Brush barFill = isLight
                    ? ((bess.CommsLoss || bess.LotoLocked)
                        ? LotoBgBrush
                        : (bessSocSeverity == SensorThresholdSeverity.CRITICAL
                            ? RedDimBrush
                            : (bessSocSeverity == SensorThresholdSeverity.WARNING ? AmberDimBrush : TealSoftBrush)))
                    : socFill;
                AddRect(root, bx + 2, by + 2, Math.Max(4.0, (bw - 4.0) * socFrac), bh - 4.0, 2, barFill, isLight ? socFill : null, isLight ? 0.8 : 0);
            }
            AddCenteredText(root, bx + (bw * 0.5), by + 2.5, bess.CommsLoss ? "SoC ---%  •  COMMS LOSS" : $"SoC {bess.SocPct:F0}%  •  SoH {bess.SohPct:F1}%", 9.4, ScadaThemeManager.CurrentMode != UiThemeMode.GraphiteDark ? TextPrimaryBrush : WhiteBrush, FontWeights.Bold);

            AddRect(root, bx, by + 21, bw, 19, 3, RecessedBrush, BorderMutedBrush, 1.0);
            AddText(root, bx + 7, by + 24, bess.ModeDetailText, 8.4, bessConstruct ? HazardYellowBrush : bs.PillText, FontWeights.Bold);

            int failRacks = bess.Racks.Count(static r => r.VisualState == MimicBessRackVisualState.FAILED_EOL);
            int buildRacks = bess.Racks.Count(static r => r.VisualState is MimicBessRackVisualState.CONSTRUCTION_LOTO or MimicBessRackVisualState.CONSTRUCTION_NO_LOTO);
            AddText(root, bx, by + 44, $"RACKS ({bess.Racks.Count})", 8.1, bess.LotoLocked ? LotoTextBrush : TextMutedBrush, FontWeights.Bold);
            if (failRacks > 0 || buildRacks > 0)
            {
                string rNote = string.Join(" • ", new[] { failRacks > 0 ? $"{failRacks} EOL/FAIL" : null, buildRacks > 0 ? $"+{buildRacks} BUILD" : null }.Where(static s => s is not null));
                AddRightText(root, bx + bw, by + 44, rNote, 8.1, failRacks > 0 ? RedBrush : HazardYellowBrush, FontWeights.Bold);
            }
            else
            {
                AddRightText(root, bx + bw, by + 44, $"{bess.CapacityMwh:F0} MWh", 8.2, bess.LotoLocked ? LotoTextBrush : TextMutedBrush);
            }

            int rCount = Math.Min(bess.Racks.Count, 15);
            if (rCount > 0)
            {
                double rGap = rCount > 12 ? 2.0 : 3.0;
                double rw = Math.Min(18.0, (bw - ((rCount - 1) * rGap)) / rCount);
                double ry = by + 56.0;
                const double rh = 18.0;
                for (int ri = 0; ri < rCount; ri++)
                {
                    var rack = bess.Racks[ri];
                    double rx = bx + (ri * (rw + rGap));
                    switch (rack.VisualState)
                    {
                        case MimicBessRackVisualState.CONSTRUCTION_LOTO:
                        case MimicBessRackVisualState.CONSTRUCTION_NO_LOTO:
                            DrawConstructionFrame(root, rx, ry, rw, rh, 2, rack.VisualState == MimicBessRackVisualState.CONSTRUCTION_LOTO, 1.8);
                            AddCenteredText(root, rx + (rw * 0.5), ry + 2, "+", 9.8, HazardYellowBrush, FontWeights.Bold);
                            break;
                        case MimicBessRackVisualState.FAILED_EOL:
                            AddRect(root, rx, ry, rw, rh, 2, RedDimBrush, RedBrush, 1.3);
                            root.Children.Add(new Line { X1 = rx + 2.5, Y1 = ry + 2.5, X2 = rx + rw - 2.5, Y2 = ry + rh - 2.5, Stroke = RedBrush, StrokeThickness = 1.4 });
                            root.Children.Add(new Line { X1 = rx + rw - 2.5, Y1 = ry + 2.5, X2 = rx + 2.5, Y2 = ry + rh - 2.5, Stroke = RedBrush, StrokeThickness = 1.4 });
                            break;
                        case MimicBessRackVisualState.WARNING:
                        case MimicBessRackVisualState.COMMS_TIMEOUT:
                            AddRect(root, rx, ry, rw, rh, 2, AmberDimBrush, AmberBrush, 1.2, rack.VisualState == MimicBessRackVisualState.COMMS_TIMEOUT ? [2, 2] : null);
                            AddCenteredText(root, rx + (rw * 0.5), ry + 3, rack.VisualState == MimicBessRackVisualState.COMMS_TIMEOUT ? "?" : "!", 9.0, AmberBrush, FontWeights.Bold);
                            break;
                        default:
                            AddRect(root, rx, ry, rw, rh, 2, bs.PillBg, bs.Border, 0.9);
                            break;
                    }
                }
            }
        }

        // =====================================================================
        // 6. PATH 3: BIDIRECTIONAL BESS BOTTOM <-> STATION AUX BUS (BLACKOUT FLOWS)
        // =====================================================================
        bool bessIslandedActive = !bessUnbuilt && !bess.LotoLocked && m.AuxBus.AtsPower.BessFeedLive;
        bool bessIslandedStandby = !bessUnbuilt && !bess.LotoLocked && !bessIslandedActive && m.AuxBus.BessToAtsStandbyFlow;
        bool dieselChgBessActive = !bessUnbuilt && !bess.LotoLocked && bess.DieselToBessMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw;
        bool auxBessActive = bessIslandedActive || bessIslandedStandby || dieselChgBessActive;
        Brush auxBessBrush = dieselChgBessActive ? SkyBrush : (bessIslandedActive ? TealBrush : AmberBrush);

        DrawHybridFlow(root, [new Point(bessBusX, bessY + bessH), new Point(bessBusX, auxY)], auxBessBrush, auxBessActive, 3.0, reverse: dieselChgBessActive, showChevron: false, inactiveBrush: AuxInactiveTrackBrush);
        if (!bessUnbuilt && m.AuxBus.AnyAuxAssetBuilt && bess.AuxSwitchKind != MimicSwitchKind.UNBUILT)
        {
            double besAuxY = bessY + bessH + ((auxY - (bessY + bessH)) * 0.5);
            Brush besAuxColor = bess.AuxSwitchKind switch
            {
                MimicSwitchKind.LOTO => LotoBorderBrush,
                MimicSwitchKind.FAULT => RedBrush,
                MimicSwitchKind.OPEN or MimicSwitchKind.COMMS_LOSS => AmberBrush,
                _ => auxBessBrush
            };
            DrawBreakerSymbol(_breakerLayer ?? root, bessBusX, besAuxY, bess.AuxSwitchKind, 10.5, isVertical: true, besAuxColor);
            if (auxBessActive)
            {
                string path3Label = dieselChgBessActive
                    ? $"DSL CHG {bess.DieselToBessMw:F2} MW"
                    : (bessIslandedActive ? $"ISL AUX {bess.BessToAuxMw:F2} MW" : $"BLK STBY {bess.BessToAuxMw:F2} MW");
                AddText(root, bessBusX + 9.5, besAuxY - 4.5, path3Label, 8.0, auxBessBrush, FontWeights.Bold);
            }
            else if (bess.LotoLocked && bess.AuxSwitchKind == MimicSwitchKind.LOTO)
            {
                AddText(root, bessBusX + 9.5, besAuxY - 4.5, "BES-AUX • ZERO BACK-FEED", 7.3, LotoTextBrush, FontWeights.Bold);
            }
            else
            {
                AddText(root, bessBusX + 9.5, besAuxY - 4.5, "BES-AUX", 7.0, bess.AuxSwitchKind is MimicSwitchKind.OPEN or MimicSwitchKind.COMMS_LOSS ? AmberBrush : (bess.AuxSwitchKind == MimicSwitchKind.FAULT ? RedBrush : TextDimBrush), FontWeights.Bold);
            }
        }

        // =====================================================================
        // 7. STATION AUX & EMERGENCY BACKUP POWER BUS (INTERNAL FLOWS)
        // =====================================================================
        var aux = m.AuxBus;
        bool anyAuxConstruct = aux.UpsConstructionOverlay != MimicConstructionOverlay.NONE
            || aux.AtsConstructionOverlay != MimicConstructionOverlay.NONE
            || aux.DieselConstructionOverlay != MimicConstructionOverlay.NONE;
        bool auxUnbuilt = !m.Substation.IsBuilt && !aux.AnyAuxAssetBuilt && !anyAuxConstruct;
        bool upsFaultOrIsolated = aux.UpsBuilt && (aux.UpsLotoLocked || !aux.UpsBreakerClosed);
        bool dslFaultOrIsolated = aux.DieselBuilt && (aux.DieselStartFailed || aux.DieselLotoLocked || !aux.DieselBreakerClosed);
        bool atsAbnormal = aux.AtsBuilt && (aux.IsDeadBus || aux.AtsPower.ActiveInputFeed != MimicAtsInputFeed.GRID_STATION_SERVICE);
        bool auxAbnormal = !auxUnbuilt && (atsAbnormal || upsFaultOrIsolated || dslFaultOrIsolated);
        var upsSeverity = ClassifyUpsChargeSeverity(aux.UpsChargePct);
        Brush auxBorder = auxUnbuilt
            ? BorderNominalBrush
            : (aux.IsDeadBus || (aux.DieselBuilt && aux.DieselStartFailed) || (aux.AtsPower.UpsFeedLive && upsSeverity == SensorThresholdSeverity.CRITICAL))
                ? RedBrush
                : (auxAbnormal ? AmberBrush : BorderNominalBrush);

        AddRect(root, subX, auxY, subW, auxH, 5, aux.IsDeadBus ? DeadBusBgBrush : CardBrush, auxBorder, auxAbnormal ? 1.7 : 1.0, auxUnbuilt ? [4, 3] : null);
        bool narrowAux = subW < 235.0;
        AddText(
            root,
            subX + 10,
            auxY + 6,
            auxUnbuilt
                ? "STATION AUX & BLACK-START BUS (TIER 0 UNBUILT)"
                : (aux.IsDeadBus ? "STATION AUX BUS [DEAD BUS]" : "STATION AUX & BLACK-START BUS"),
            narrowAux ? 8.1 : 9.4,
            aux.IsDeadBus ? RedBrush : TextMutedBrush,
            FontWeights.Bold);

        double padA = narrowAux ? 6.0 : 8.0;
        double innerGap = narrowAux ? 18.0 : 22.0;
        const double bh3 = 66.0;
        double bw3 = (subW - (padA * 2.0) - (innerGap * 2.0)) / 3.0;
        double by3 = auxY + 24.0;
        double xUps = subX + padA;
        double xAts = xUps + bw3 + innerGap;
        double xDsl = xAts + bw3 + innerGap;
        double busMidY = by3 + (bh3 * 0.5);
        double auxBreakerSize = narrowAux ? 10.0 : 11.0;

        bool dslAnyFlow = aux.DieselToAtsFlowActive || aux.DieselToAtsStandbyFlow;
        Brush dslLinkBrush = aux.DieselToAtsFlowActive ? TealBrush : (aux.DieselToAtsStandbyFlow ? AmberBrush : AuxInactiveTrackBrush);
        DrawHybridFlow(root, [new Point(xDsl, busMidY), new Point(xAts + bw3, busMidY)], dslLinkBrush, dslAnyFlow, 2.6, reverse: false, showChevron: false, inactiveBrush: AuxInactiveTrackBrush);
        if (!auxUnbuilt && aux.DieselSwitchKind != MimicSwitchKind.UNBUILT)
        {
            double genSwX = xAts + bw3 + (innerGap * 0.5);
            DrawBreakerSymbol(_breakerLayer ?? root, genSwX, busMidY, aux.DieselSwitchKind, auxBreakerSize, isVertical: false, dslLinkBrush);
        }
        bool upsToAtsAny = aux.UpsToAtsFlowActive || aux.UpsToAtsStandbyFlow;
        bool upsFloatChg = !upsToAtsAny && aux.AtsToUpsFlowActive;
        Brush upsLinkBrush = aux.UpsToAtsFlowActive
            ? (upsSeverity == SensorThresholdSeverity.CRITICAL
                ? RedBrush
                : (upsSeverity == SensorThresholdSeverity.WARNING ? AmberBrush : TealBrush))
            : (aux.UpsToAtsStandbyFlow ? AmberBrush : (upsFloatChg ? SkyBrush : AuxInactiveTrackBrush));
        DrawHybridFlow(root, [new Point(xAts, busMidY), new Point(xUps + bw3, busMidY)], upsLinkBrush, upsToAtsAny || upsFloatChg, 2.4, reverse: upsToAtsAny, showChevron: false, inactiveBrush: AuxInactiveTrackBrush);
        if (!auxUnbuilt && aux.UpsSwitchKind != MimicSwitchKind.UNBUILT)
        {
            double upsSwX = xUps + bw3 + (innerGap * 0.5);
            DrawBreakerSymbol(_breakerLayer ?? root, upsSwX, busMidY, aux.UpsSwitchKind, auxBreakerSize, isVertical: false, upsLinkBrush);
        }

        bool upsCrit = aux.UpsBuilt && aux.AtsPower.UpsFeedLive && upsSeverity == SensorThresholdSeverity.CRITICAL;
        bool upsWarn = aux.UpsBuilt && aux.AtsPower.UpsFeedLive && upsSeverity == SensorThresholdSeverity.WARNING;
        Brush upsTileAccent = !aux.UpsBuilt
            ? TextDimBrush
            : (aux.UpsLotoLocked
                ? LotoBorderBrush
                : (!aux.UpsBreakerClosed
                    ? AmberBrush
                    : ((upsCrit || aux.IsDeadBus) ? RedBrush : (upsWarn ? AmberBrush : (aux.UpsToAtsFlowActive ? TealBrush : AmberBrush)))));
        string upsTileValue = aux.UpsConstructionOverlay != MimicConstructionOverlay.NONE && !aux.UpsBuilt
            ? "BUILD"
            : (!aux.UpsBuilt ? "UNBUILT" : $"{aux.UpsChargePct:F0}%");
        DrawAuxTile(
            root,
            xUps,
            by3,
            bw3,
            bh3,
            "125V UPS",
            upsTileValue,
            aux.UpsSubLabel,
            aux.UpsBuilt && (upsToAtsAny || aux.IsDeadBus || aux.UpsLotoLocked || !aux.UpsBreakerClosed),
            upsTileAccent,
            narrowAux,
            aux.UpsConstructionOverlay);
        DrawAuxTile(
            root,
            xAts,
            by3,
            bw3,
            bh3,
            "ATS BUS",
            aux.AtsLabel,
            aux.AtsSubLabel,
            aux.AtsBuilt && (aux.AtsPower.IsReceivingPower || aux.IsDeadBus),
            !aux.AtsBuilt ? TextDimBrush : (aux.IsDeadBus ? RedBrush : (atsAbnormal ? AmberBrush : TealBrush)),
            narrowAux,
            aux.AtsConstructionOverlay);
        Brush dslTileAccent = !aux.DieselBuilt
            ? TextDimBrush
            : (aux.DieselLotoLocked
                ? LotoBorderBrush
                : (!aux.DieselBreakerClosed
                    ? AmberBrush
                    : (aux.DieselStartFailed ? RedBrush : (aux.DieselTestOrSpooling ? SkyBrush : AmberBrush))));
        DrawAuxTile(
            root,
            xDsl,
            by3,
            bw3,
            bh3,
            "DIESEL",
            aux.DieselValueLabel,
            aux.DieselSubLabel,
            aux.DieselBuilt && (aux.DieselRunning || aux.DieselStartFailed || aux.DieselLotoLocked || !aux.DieselBreakerClosed),
            dslTileAccent,
            narrowAux,
            aux.DieselConstructionOverlay);

        // =====================================================================
        // 8. 138 kV BUSBAR, POI BREAKER, UTILITY GRID & CONNECTED LOAD + PUSH/PULL BAR
        // =====================================================================
        bool poiReverse = m.Bess.GridToBessMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw;
        bool poiActive = !m.UtilityBlackoutActive && !sub.LotoLocked && sub.PoiBreakerClosed
            && (m.PoiExportMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw || poiReverse);
        Brush poiBrush = m.UtilityBlackoutActive
            ? RedBrush
            : (poiReverse ? SkyBrush : (m.ConsumerAssessment.VisualState == ConsumerPowerVisualState.DEGRADED_FLICKERING ? AmberBrush : TealBrush));

        Brush bus138Brush = m.UtilityBlackoutActive ? RedBrush : ((subUnbuilt || sub.LotoLocked) ? TextDimBrush : poiBrush);
        root.Children.Add(new Line { X1 = subX + subW, Y1 = mainLineY, X2 = bus138X, Y2 = mainLineY, Stroke = bus138Brush, StrokeThickness = 3.0 });
        root.Children.Add(new Line
        {
            X1 = bus138X, Y1 = 40, X2 = bus138X, Y2 = 122,
            Stroke = bus138Brush, StrokeThickness = 4.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        });
        AddCenteredText(root, bus138X, 25, "138 kV", 9.0, m.UtilityBlackoutActive ? RedBrush : poiBrush, FontWeights.Bold);

        DrawHybridFlow(root, [new Point(bus138X, mainLineY), new Point(rightX, mainLineY)], poiBrush, poiActive, 3.4, reverse: poiReverse, showChevron: false);
        DrawBreakerSymbol(_breakerLayer ?? root, poiBrkX, mainLineY, sub.PoiSwitchKind, 13.0, isVertical: false, poiBrush);
        AddCenteredText(root, poiBrkX, mainLineY - 22, "POI CB", 8.8, TextMutedBrush, FontWeights.Bold);
        AddCenteredText(root, poiBrkX, mainLineY + 12, poiReverse ? $"←{m.Bess.GridToBessMw:F1}" : $"{m.PoiExportMw:F1}MW", 9.2, poiBrush, FontWeights.Bold);

        // Right Top: External 138 kV Grid
        const double gridBoxY = 10.0, gridBoxH = 92.0, consBoxY = 124.0, consBoxH = 258.0;
        AddRect(root, rightX, gridBoxY, rightW, gridBoxH, 5, CardBrush, m.UtilityBlackoutActive ? RedBrush : BorderNominalBrush, m.UtilityBlackoutActive ? 1.6 : 1.0);
        AddText(root, rightX + 10, gridBoxY + 6, "EXTERNAL 138 kV GRID", 9.4, TextMutedBrush, FontWeights.Bold);
        AddRect(root, rightX + 10, gridBoxY + 23, rightW - 20, 20, 3, m.UtilityBlackoutActive ? RedDimBrush : RecessedBrush, m.UtilityBlackoutActive ? RedBrush : BorderMutedBrush, 1.0);
        AddCenteredText(root, rightX + (rightW * 0.5), gridBoxY + 27, m.UtilityBlackoutActive ? "138 kV UTILITY BLACKOUT" : "UTILITY INTERTIE ONLINE", 8.8, m.UtilityBlackoutActive ? RedBrush : TealBrush, FontWeights.Bold);
        AddText(root, rightX + 10, gridBoxY + 51, $"Spot: ${m.SpotPriceUsdPerMwh:F2}/MWh", 9.4, m.SpotPriceUsdPerMwh < 0.0 ? RedBrush : TextPrimaryBrush);
        AddText(root, rightX + 10, gridBoxY + 67, m.ExternalGridFeedMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw ? $"Ext Feed: +{m.ExternalGridFeedMw:F1} MW" : "No Ext Supplement", 8.9, m.ExternalGridFeedMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw ? SkyBrush : TextMutedBrush);

        // Twin vertical delivery drops from Grid -> Connected Load
        double dropX1 = rightX + (rightW * 0.32);
        double dropX2 = rightX + (rightW * 0.68);
        bool plantDropActive = !m.UtilityBlackoutActive && m.PoiExportMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw;
        bool extDropActive = !m.UtilityBlackoutActive && m.ExternalGridFeedMw > PlantGridMimicModelBuilder.FlowActiveThresholdMw;
        DrawHybridFlow(root, [new Point(dropX1, gridBoxY + gridBoxH), new Point(dropX1, consBoxY)], m.ConsumerAssessment.VisualState == ConsumerPowerVisualState.DEGRADED_FLICKERING ? AmberBrush : TealBrush, plantDropActive, 3.0, reverse: false, showChevron: true);
        DrawHybridFlow(root, [new Point(dropX2, gridBoxY + gridBoxH), new Point(dropX2, consBoxY)], SkyBrush, extDropActive, 2.8, reverse: false, showChevron: true);
        if (extDropActive)
        {
            AddText(root, dropX2 + 10, gridBoxY + gridBoxH + 5, $"+{m.ExternalGridFeedMw:F1}", 8.5, SkyBrush, FontWeights.Bold);
        }

        // Right Bottom: Connected Load (Single Hero Demand + Simplified KPI Push/Pull Bar + Animated Buildings)
        var cState = m.ConsumerAssessment.VisualState;
        Brush consBorder = cState == ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE ? RedBrush : (cState == ConsumerPowerVisualState.DEGRADED_FLICKERING ? AmberBrush : BorderNominalBrush);
        AddRect(root, rightX, consBoxY, rightW, consBoxH, 5, CardBrush, consBorder, ReferenceEquals(consBorder, BorderNominalBrush) ? 1.0 : 1.6);
        AddText(root, rightX + 10, consBoxY + 6, "CONNECTED LOAD", 9.4, TextMutedBrush, FontWeights.Bold);
        string statusTxt = cState == ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE ? "OUTAGE" : (cState == ConsumerPowerVisualState.DEGRADED_FLICKERING ? "BROWNOUT" : "STEADY");
        Brush statusBrush = cState == ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE ? RedBrush : (cState == ConsumerPowerVisualState.DEGRADED_FLICKERING ? AmberBrush : TealBrush);
        AddRect(root, rightX + rightW - 68, consBoxY + 5, 58, 14, 3, RecessedBrush, statusBrush, 1.0);
        AddCenteredText(root, rightX + rightW - 39, consBoxY + 6.5, statusTxt, 8.6, statusBrush, FontWeights.Bold);

        // Single Hero Demand Number + Simplified KPI Push/Pull Bar (No GEN/DEM Pips)
        double hmX = rightX + 10.0, hmY = consBoxY + 24.0, hmW = rightW - 20.0;
        const double hmH = 66.0;
        AddRect(root, hmX, hmY, hmW, hmH, 4, RecessedBrush, BorderMutedBrush, 1.0);
        AddCenteredText(root, hmX + (hmW * 0.5), hmY + 5, "GRID DEMAND", 8.6, TextMutedBrush, FontWeights.Bold);
        AddCenteredText(root, hmX + (hmW * 0.5), hmY + 18, $"{m.GridDemandMw:F1} MW", 21.0, m.UtilityBlackoutActive ? RedBrush : TextPrimaryBrush, FontWeights.Bold);
        DrawSimplifiedPushPullBar(root, hmX + 10.0, hmY + 49.0, hmW - 20.0, 10.5, m.PowerBalance);

        DrawConsumerBuildings(root, rightX + 9.0, hmY + hmH + 8.0, rightW - 18.0, consBoxH - (hmH + 38.0), cState);
    }
}
