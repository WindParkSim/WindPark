using System.Windows.Media;
using WindPark.Contracts.Common;

namespace WindPark.UI.Theme;

/// <summary>
/// Canonical visual brush bundle for a single SCADA alarm severity tier under the locked
/// BL-093 Palette 1A (Unified Red) contract, with dual Graphite Dark and WinCC Light palettes
/// for the experimental flat clinical HMI.
/// Driven strictly by (AlarmSeverity, IsLoto) with zero legacy alarm-code prefix overrides.
/// </summary>
public sealed record ScadaAlarmTierPalette(
    string DisplayTierLabel,
    Brush UnreadBackground,
    Brush UnreadBorder,
    Brush UnreadCodeForeground,
    Brush UnreadMetaForeground,
    Brush ReadBackground,
    Brush ReadBorder,
    Brush ReadCodeForeground,
    Brush ReadMetaForeground,
    Brush BadgeBackground,
    Brush InfoHeaderBackground);

/// <summary>
/// Single source of truth for all SCADA alarm visual colors across Short (S2), Long (L2 + H1),
/// Info (I2), unit alarm pills, SensorDetail OEM/USR rules, and AlertsManagementWindow.
/// </summary>
public static class ScadaAlarmPalette
{
    // --- Dark Tier 1: EMERGENCY / CRITICAL (1A Unified Red) ---
    public static readonly Brush CriticalBorderBrush = Freeze(Color.FromRgb(0xE5, 0x59, 0x60));
    public static readonly Brush CriticalUnreadBgBrush = Freeze(Color.FromRgb(0x30, 0x16, 0x19));
    public static readonly Brush CriticalBadgeBgBrush = Freeze(Color.FromRgb(0x4F, 0x1A, 0x20));
    public static readonly Brush CriticalInfoHeadBgBrush = Freeze(Color.FromRgb(0x30, 0x16, 0x19));
    public static readonly Brush CriticalUnreadMetaBrush = Freeze(Color.FromRgb(0xF5, 0xC2, 0xC6));
    public static readonly Brush CriticalReadBgBrush = Freeze(Color.FromRgb(0x14, 0x0B, 0x0D));
    public static readonly Brush CriticalReadBorderBrush = Freeze(Color.FromRgb(0x4A, 0x18, 0x1D));
    public static readonly Brush CriticalReadCodeBrush = Freeze(Color.FromRgb(0x8F, 0x48, 0x4D));
    public static readonly Brush CriticalReadMetaBrush = Freeze(Color.FromRgb(0x78, 0x56, 0x5C));

    // --- Dark Tier 2: WARNING (Clinical Amber) ---
    public static readonly Brush WarningBorderBrush = Freeze(Color.FromRgb(0xE0, 0x9A, 0x2B));
    public static readonly Brush WarningUnreadBgBrush = Freeze(Color.FromRgb(0x2D, 0x23, 0x12));
    public static readonly Brush WarningBadgeBgBrush = Freeze(Color.FromRgb(0x3D, 0x2E, 0x12));
    public static readonly Brush WarningInfoHeadBgBrush = Freeze(Color.FromRgb(0x2D, 0x23, 0x12));
    public static readonly Brush WarningCodeBrush = Freeze(Color.FromRgb(0xF0, 0xAE, 0x43));
    public static readonly Brush WarningUnreadMetaBrush = Freeze(Color.FromRgb(0xE8, 0xCF, 0x9E));
    public static readonly Brush WarningReadBgBrush = Freeze(Color.FromRgb(0x14, 0x11, 0x0B));
    public static readonly Brush WarningReadBorderBrush = Freeze(Color.FromRgb(0x54, 0x39, 0x12));
    public static readonly Brush WarningReadCodeBrush = Freeze(Color.FromRgb(0x8E, 0x6B, 0x32));
    public static readonly Brush WarningReadMetaBrush = Freeze(Color.FromRgb(0x78, 0x69, 0x4F));

    // --- Dark Tier 3: ADVISORY (Clinical Green) ---
    public static readonly Brush AdvisoryBorderBrush = Freeze(Color.FromRgb(0x4E, 0xAD, 0x73));
    public static readonly Brush AdvisoryUnreadBgBrush = Freeze(Color.FromRgb(0x16, 0x2D, 0x20));
    public static readonly Brush AdvisoryBadgeBgBrush = Freeze(Color.FromRgb(0x1B, 0x38, 0x28));
    public static readonly Brush AdvisoryInfoHeadBgBrush = Freeze(Color.FromRgb(0x16, 0x2D, 0x20));
    public static readonly Brush AdvisoryCodeBrush = Freeze(Color.FromRgb(0x6D, 0xC4, 0x8E));
    public static readonly Brush AdvisoryUnreadMetaBrush = Freeze(Color.FromRgb(0xB4, 0xDE, 0xC4));
    public static readonly Brush AdvisoryReadBgBrush = Freeze(Color.FromRgb(0x0E, 0x16, 0x11));
    public static readonly Brush AdvisoryReadBorderBrush = Freeze(Color.FromRgb(0x1F, 0x47, 0x2F));
    public static readonly Brush AdvisoryReadCodeBrush = Freeze(Color.FromRgb(0x48, 0x75, 0x59));
    public static readonly Brush AdvisoryReadMetaBrush = Freeze(Color.FromRgb(0x4D, 0x6B, 0x58));

    // --- Dark Tier 4: INFO (Steel Blue) ---
    public static readonly Brush InfoBorderBrush = Freeze(Color.FromRgb(0x58, 0xA4, 0xD6));
    public static readonly Brush InfoUnreadBgBrush = Freeze(Color.FromRgb(0x15, 0x29, 0x38));
    public static readonly Brush InfoBadgeBgBrush = Freeze(Color.FromRgb(0x1B, 0x35, 0x4B));
    public static readonly Brush InfoInfoHeadBgBrush = Freeze(Color.FromRgb(0x15, 0x29, 0x38));
    public static readonly Brush InfoCodeBrush = Freeze(Color.FromRgb(0x78, 0xBC, 0xE8));
    public static readonly Brush InfoUnreadMetaBrush = Freeze(Color.FromRgb(0xB8, 0xD3, 0xE6));
    public static readonly Brush InfoReadBgBrush = Freeze(Color.FromRgb(0x0E, 0x14, 0x19));
    public static readonly Brush InfoReadBorderBrush = Freeze(Color.FromRgb(0x20, 0x3E, 0x54));
    public static readonly Brush InfoReadCodeBrush = Freeze(Color.FromRgb(0x4C, 0x6E, 0x88));
    public static readonly Brush InfoReadMetaBrush = Freeze(Color.FromRgb(0x54, 0x6B, 0x7D));

    // --- Dark Tier 5: LOTO (Clinical Slate Grey) ---
    public static readonly Brush LotoBorderBrush = Freeze(Color.FromRgb(0xA2, 0xAD, 0xB8));
    public static readonly Brush LotoUnreadBgBrush = Freeze(Color.FromRgb(0x28, 0x2E, 0x36));
    public static readonly Brush LotoBadgeBgBrush = Freeze(Color.FromRgb(0x30, 0x37, 0x40));
    public static readonly Brush LotoInfoHeadBgBrush = Freeze(Color.FromRgb(0x28, 0x2E, 0x36));
    public static readonly Brush LotoUnreadMetaBrush = Freeze(Color.FromRgb(0xC8, 0xD2, 0xDC));
    public static readonly Brush LotoReadBgBrush = Freeze(Color.FromRgb(0x12, 0x15, 0x19));
    public static readonly Brush LotoReadBorderBrush = Freeze(Color.FromRgb(0x38, 0x41, 0x4B));
    public static readonly Brush LotoReadCodeBrush = Freeze(Color.FromRgb(0x73, 0x7D, 0x87));
    public static readonly Brush LotoReadMetaBrush = Freeze(Color.FromRgb(0x60, 0x6A, 0x74));

    // --- Option P1 Clickable Entity Link Brushes (theme-safe contrast) ---
    public static readonly Brush WhiteBrush = Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF));
    public static readonly Brush AssetLinkBrush = Freeze(Color.FromRgb(0x58, 0xA4, 0xD6));      // Steel Blue (Tier-2 Asset)
    public static readonly Brush ControllerLinkBrush = Freeze(Color.FromRgb(0xA7, 0x8B, 0xFA)); // Muted Violet (Tier-3 Controller)
    public static readonly Brush SensorLinkBrush = Freeze(Color.FromRgb(0x4E, 0xAD, 0x73));     // Clinical Green (Tier-4 Sensor & WO)
    public static readonly Brush PlainSourceBrush = Freeze(Color.FromRgb(0x94, 0xA1, 0xAE));
    public static readonly Brush MutedMetaBrush = Freeze(Color.FromRgb(0x70, 0x7E, 0x8C));
    public static readonly Brush DebugLineBrush = Freeze(Color.FromRgb(0xE0, 0x9A, 0x2B));

    // --- Dark Palettes ---
    private static readonly ScadaAlarmTierPalette DarkEmergencyPalette = new(
        DisplayTierLabel: "EMERGENCY",
        UnreadBackground: CriticalUnreadBgBrush,
        UnreadBorder: CriticalBorderBrush,
        UnreadCodeForeground: Freeze(Color.FromRgb(0xFF, 0x7A, 0x80)),
        UnreadMetaForeground: CriticalUnreadMetaBrush,
        ReadBackground: CriticalReadBgBrush,
        ReadBorder: CriticalReadBorderBrush,
        ReadCodeForeground: CriticalReadCodeBrush,
        ReadMetaForeground: CriticalReadMetaBrush,
        BadgeBackground: CriticalBadgeBgBrush,
        InfoHeaderBackground: CriticalInfoHeadBgBrush);

    private static readonly ScadaAlarmTierPalette DarkCriticalPalette = DarkEmergencyPalette with { DisplayTierLabel = "CRITICAL" };

    private static readonly ScadaAlarmTierPalette DarkWarningPalette = new(
        DisplayTierLabel: "WARNING",
        UnreadBackground: WarningUnreadBgBrush,
        UnreadBorder: WarningBorderBrush,
        UnreadCodeForeground: WarningCodeBrush,
        UnreadMetaForeground: WarningUnreadMetaBrush,
        ReadBackground: WarningReadBgBrush,
        ReadBorder: WarningReadBorderBrush,
        ReadCodeForeground: WarningReadCodeBrush,
        ReadMetaForeground: WarningReadMetaBrush,
        BadgeBackground: WarningBadgeBgBrush,
        InfoHeaderBackground: WarningInfoHeadBgBrush);

    private static readonly ScadaAlarmTierPalette DarkAdvisoryPalette = new(
        DisplayTierLabel: "ADVISORY",
        UnreadBackground: AdvisoryUnreadBgBrush,
        UnreadBorder: AdvisoryBorderBrush,
        UnreadCodeForeground: AdvisoryCodeBrush,
        UnreadMetaForeground: AdvisoryUnreadMetaBrush,
        ReadBackground: AdvisoryReadBgBrush,
        ReadBorder: AdvisoryReadBorderBrush,
        ReadCodeForeground: AdvisoryReadCodeBrush,
        ReadMetaForeground: AdvisoryReadMetaBrush,
        BadgeBackground: AdvisoryBadgeBgBrush,
        InfoHeaderBackground: AdvisoryInfoHeadBgBrush);

    private static readonly ScadaAlarmTierPalette DarkInfoPalette = new(
        DisplayTierLabel: "INFO",
        UnreadBackground: InfoUnreadBgBrush,
        UnreadBorder: InfoBorderBrush,
        UnreadCodeForeground: InfoCodeBrush,
        UnreadMetaForeground: InfoUnreadMetaBrush,
        ReadBackground: InfoReadBgBrush,
        ReadBorder: InfoReadBorderBrush,
        ReadCodeForeground: InfoReadCodeBrush,
        ReadMetaForeground: InfoReadMetaBrush,
        BadgeBackground: InfoBadgeBgBrush,
        InfoHeaderBackground: InfoInfoHeadBgBrush);

    private static readonly ScadaAlarmTierPalette DarkLotoPalette = new(
        DisplayTierLabel: "LOTO",
        UnreadBackground: LotoUnreadBgBrush,
        UnreadBorder: LotoBorderBrush,
        UnreadCodeForeground: Freeze(Color.FromRgb(0xD5, 0xDC, 0xE3)),
        UnreadMetaForeground: LotoUnreadMetaBrush,
        ReadBackground: LotoReadBgBrush,
        ReadBorder: LotoReadBorderBrush,
        ReadCodeForeground: LotoReadCodeBrush,
        ReadMetaForeground: LotoReadMetaBrush,
        BadgeBackground: LotoBadgeBgBrush,
        InfoHeaderBackground: LotoInfoHeadBgBrush);

    // --- WinCC Light Palettes ---
    private static readonly ScadaAlarmTierPalette LightEmergencyPalette = new(
        DisplayTierLabel: "EMERGENCY",
        UnreadBackground: Freeze(Color.FromRgb(0xF8, 0xDF, 0xDF)),
        UnreadBorder: Freeze(Color.FromRgb(0xC9, 0x24, 0x2D)),
        UnreadCodeForeground: Freeze(Color.FromRgb(0xA6, 0x1B, 0x22)),
        UnreadMetaForeground: Freeze(Color.FromRgb(0x47, 0x53, 0x5E)),
        ReadBackground: Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF)),
        ReadBorder: Freeze(Color.FromRgb(0xD8, 0xA8, 0xAB)),
        ReadCodeForeground: Freeze(Color.FromRgb(0xA6, 0x4E, 0x52)),
        ReadMetaForeground: Freeze(Color.FromRgb(0x63, 0x70, 0x7C)),
        BadgeBackground: Freeze(Color.FromRgb(0xF2, 0xCA, 0xCA)),
        InfoHeaderBackground: Freeze(Color.FromRgb(0xF8, 0xDF, 0xDF)));

    private static readonly ScadaAlarmTierPalette LightCriticalPalette = LightEmergencyPalette with { DisplayTierLabel = "CRITICAL" };

    private static readonly ScadaAlarmTierPalette LightWarningPalette = new(
        DisplayTierLabel: "WARNING",
        UnreadBackground: Freeze(Color.FromRgb(0xFA, 0xED, 0xD4)),
        UnreadBorder: Freeze(Color.FromRgb(0xD6, 0x81, 0x00)),
        UnreadCodeForeground: Freeze(Color.FromRgb(0x9C, 0x56, 0x00)),
        UnreadMetaForeground: Freeze(Color.FromRgb(0x47, 0x53, 0x5E)),
        ReadBackground: Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF)),
        ReadBorder: Freeze(Color.FromRgb(0xE0, 0xC4, 0x92)),
        ReadCodeForeground: Freeze(Color.FromRgb(0x9C, 0x6F, 0x35)),
        ReadMetaForeground: Freeze(Color.FromRgb(0x63, 0x70, 0x7C)),
        BadgeBackground: Freeze(Color.FromRgb(0xF2, 0xDC, 0xB3)),
        InfoHeaderBackground: Freeze(Color.FromRgb(0xFA, 0xED, 0xD4)));

    private static readonly ScadaAlarmTierPalette LightAdvisoryPalette = new(
        DisplayTierLabel: "ADVISORY",
        UnreadBackground: Freeze(Color.FromRgb(0xDF, 0xEE, 0xE5)),
        UnreadBorder: Freeze(Color.FromRgb(0x1E, 0x6B, 0x3E)),
        UnreadCodeForeground: Freeze(Color.FromRgb(0x1E, 0x6B, 0x3E)),
        UnreadMetaForeground: Freeze(Color.FromRgb(0x47, 0x53, 0x5E)),
        ReadBackground: Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF)),
        ReadBorder: Freeze(Color.FromRgb(0xA8, 0xCB, 0xB6)),
        ReadCodeForeground: Freeze(Color.FromRgb(0x49, 0x78, 0x5D)),
        ReadMetaForeground: Freeze(Color.FromRgb(0x63, 0x70, 0x7C)),
        BadgeBackground: Freeze(Color.FromRgb(0xC8, 0xE2, 0xD2)),
        InfoHeaderBackground: Freeze(Color.FromRgb(0xDF, 0xEE, 0xE5)));

    private static readonly ScadaAlarmTierPalette LightInfoPalette = new(
        DisplayTierLabel: "INFO",
        UnreadBackground: Freeze(Color.FromRgb(0xDC, 0xEB, 0xF7)),
        UnreadBorder: Freeze(Color.FromRgb(0x25, 0x73, 0xAA)),
        UnreadCodeForeground: Freeze(Color.FromRgb(0x1A, 0x5C, 0x8A)),
        UnreadMetaForeground: Freeze(Color.FromRgb(0x47, 0x53, 0x5E)),
        ReadBackground: Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF)),
        ReadBorder: Freeze(Color.FromRgb(0xAC, 0xC9, 0xDF)),
        ReadCodeForeground: Freeze(Color.FromRgb(0x4C, 0x73, 0x91)),
        ReadMetaForeground: Freeze(Color.FromRgb(0x63, 0x70, 0x7C)),
        BadgeBackground: Freeze(Color.FromRgb(0xC5, 0xDC, 0xF0)),
        InfoHeaderBackground: Freeze(Color.FromRgb(0xDC, 0xEB, 0xF7)));

    private static readonly ScadaAlarmTierPalette LightLotoPalette = new(
        DisplayTierLabel: "LOTO",
        UnreadBackground: Freeze(Color.FromRgb(0xDF, 0xE4, 0xE8)),
        UnreadBorder: Freeze(Color.FromRgb(0x6E, 0x7A, 0x86)),
        UnreadCodeForeground: Freeze(Color.FromRgb(0x4F, 0x59, 0x64)),
        UnreadMetaForeground: Freeze(Color.FromRgb(0x47, 0x53, 0x5E)),
        ReadBackground: Freeze(Color.FromRgb(0xF5, 0xF7, 0xF8)),
        ReadBorder: Freeze(Color.FromRgb(0xBE, 0xC6, 0xCF)),
        ReadCodeForeground: Freeze(Color.FromRgb(0x63, 0x70, 0x7C)),
        ReadMetaForeground: Freeze(Color.FromRgb(0x76, 0x82, 0x8E)),
        BadgeBackground: Freeze(Color.FromRgb(0xCF, 0xD5, 0xDB)),
        InfoHeaderBackground: Freeze(Color.FromRgb(0xDF, 0xE4, 0xE8)));

    /// <summary>
    /// Resolves whether an alarm event should render in the LOTO Grey visual tier.
    /// Critical OSHA violations (LOTO-401) and Warning crew holds (LOTO-200) remain Red/Amber.
    /// </summary>
    public static bool ResolveIsLoto(AlarmSeverity severity, string? alarmCode, IReadOnlyDictionary<string, string>? metadata = null)
    {
        if (severity is AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL or AlarmSeverity.WARNING)
        {
            return false;
        }

        if (metadata is not null
            && metadata.TryGetValue("isLoto", out var flag)
            && string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(alarmCode)
            && alarmCode.Trim().StartsWith("LOTO-", StringComparison.OrdinalIgnoreCase);
    }

    public static ScadaAlarmTierPalette Resolve(AlarmSeverity severity, bool isLoto = false)
    {
        bool light = ScadaThemeManager.IsLightMode;
        if (isLoto)
        {
            return light ? LightLotoPalette : DarkLotoPalette;
        }

        return severity switch
        {
            AlarmSeverity.EMERGENCY => light ? LightEmergencyPalette : DarkEmergencyPalette,
            AlarmSeverity.CRITICAL => light ? LightCriticalPalette : DarkCriticalPalette,
            AlarmSeverity.WARNING => light ? LightWarningPalette : DarkWarningPalette,
            AlarmSeverity.ADVISORY => light ? LightAdvisoryPalette : DarkAdvisoryPalette,
            _ => light ? LightInfoPalette : DarkInfoPalette
        };
    }

    public static Brush ResolveAccentBrush(AlarmSeverity severity, bool isLoto = false) =>
        Resolve(severity, isLoto).UnreadBorder;

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
