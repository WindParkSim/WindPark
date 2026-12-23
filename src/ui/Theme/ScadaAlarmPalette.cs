using System.Windows.Media;
using WindPark.Contracts.Common;

namespace WindPark.UI.Theme;

/// <summary>
/// Canonical visual brush bundle for a single SCADA alarm severity tier under the locked
/// BL-093 Palette 1A (Unified Red) contract (see docs/ui/scada-alarm-cards-mockup.html).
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
    // --- Tier 1: EMERGENCY / CRITICAL (1A Unified Red) ---
    public static readonly Brush CriticalBorderBrush = Freeze(Color.FromRgb(0xFF, 0x4D, 0x6D));
    public static readonly Brush CriticalUnreadBgBrush = Freeze(Color.FromRgb(0x3C, 0x10, 0x18));
    public static readonly Brush CriticalBadgeBgBrush = Freeze(Color.FromRgb(0x6E, 0x10, 0x20));
    public static readonly Brush CriticalInfoHeadBgBrush = Freeze(Color.FromRgb(0x3C, 0x10, 0x18));
    public static readonly Brush CriticalUnreadMetaBrush = Freeze(Color.FromRgb(0xFF, 0xC4, 0xCE));
    public static readonly Brush CriticalReadBgBrush = Freeze(Color.FromRgb(0x18, 0x0B, 0x0E));
    public static readonly Brush CriticalReadBorderBrush = Freeze(Color.FromRgb(0x64, 0x20, 0x2E));
    public static readonly Brush CriticalReadCodeBrush = Freeze(Color.FromRgb(0xA6, 0x6A, 0x76));
    public static readonly Brush CriticalReadMetaBrush = Freeze(Color.FromRgb(0x78, 0x4E, 0x56));

    // --- Tier 2: WARNING (Amber) ---
    public static readonly Brush WarningBorderBrush = Freeze(Color.FromRgb(0xFA, 0xCC, 0x15));
    public static readonly Brush WarningUnreadBgBrush = Freeze(Color.FromRgb(0x33, 0x27, 0x09));
    public static readonly Brush WarningBadgeBgBrush = Freeze(Color.FromRgb(0x42, 0x33, 0x09));
    public static readonly Brush WarningInfoHeadBgBrush = Freeze(Color.FromRgb(0x33, 0x27, 0x09));
    public static readonly Brush WarningCodeBrush = Freeze(Color.FromRgb(0xFD, 0xE0, 0x47));
    public static readonly Brush WarningUnreadMetaBrush = Freeze(Color.FromRgb(0xF6, 0xDF, 0x93));
    public static readonly Brush WarningReadBgBrush = Freeze(Color.FromRgb(0x1A, 0x15, 0x08));
    public static readonly Brush WarningReadBorderBrush = Freeze(Color.FromRgb(0x66, 0x52, 0x1A));
    public static readonly Brush WarningReadCodeBrush = Freeze(Color.FromRgb(0xA0, 0x8F, 0x48));
    public static readonly Brush WarningReadMetaBrush = Freeze(Color.FromRgb(0x7A, 0x6D, 0x42));

    // --- Tier 3: ADVISORY (Teal) ---
    public static readonly Brush AdvisoryBorderBrush = Freeze(Color.FromRgb(0x2D, 0xD4, 0xBF));
    public static readonly Brush AdvisoryUnreadBgBrush = Freeze(Color.FromRgb(0x0B, 0x2A, 0x2B));
    public static readonly Brush AdvisoryBadgeBgBrush = Freeze(Color.FromRgb(0x0F, 0x34, 0x35));
    public static readonly Brush AdvisoryInfoHeadBgBrush = Freeze(Color.FromRgb(0x0B, 0x2A, 0x2B));
    public static readonly Brush AdvisoryCodeBrush = Freeze(Color.FromRgb(0x5E, 0xEA, 0xD4));
    public static readonly Brush AdvisoryUnreadMetaBrush = Freeze(Color.FromRgb(0x9F, 0xE7, 0xDF));
    public static readonly Brush AdvisoryReadBgBrush = Freeze(Color.FromRgb(0x0B, 0x16, 0x19));
    public static readonly Brush AdvisoryReadBorderBrush = Freeze(Color.FromRgb(0x18, 0x44, 0x47));
    public static readonly Brush AdvisoryReadCodeBrush = Freeze(Color.FromRgb(0x4E, 0x8A, 0x84));
    public static readonly Brush AdvisoryReadMetaBrush = Freeze(Color.FromRgb(0x46, 0x6F, 0x6C));

    // --- Tier 4: INFO (Sky Blue) ---
    public static readonly Brush InfoBorderBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    public static readonly Brush InfoUnreadBgBrush = Freeze(Color.FromRgb(0x0E, 0x29, 0x42));
    public static readonly Brush InfoBadgeBgBrush = Freeze(Color.FromRgb(0x0E, 0x2F, 0x4D));
    public static readonly Brush InfoInfoHeadBgBrush = Freeze(Color.FromRgb(0x0E, 0x29, 0x42));
    public static readonly Brush InfoCodeBrush = Freeze(Color.FromRgb(0xBA, 0xE6, 0xFD));
    public static readonly Brush InfoUnreadMetaBrush = Freeze(Color.FromRgb(0xAE, 0xD7, 0xF5));
    public static readonly Brush InfoReadBgBrush = Freeze(Color.FromRgb(0x0B, 0x15, 0x20));
    public static readonly Brush InfoReadBorderBrush = Freeze(Color.FromRgb(0x1E, 0x43, 0x68));
    public static readonly Brush InfoReadCodeBrush = Freeze(Color.FromRgb(0x64, 0x8A, 0xB0));
    public static readonly Brush InfoReadMetaBrush = Freeze(Color.FromRgb(0x52, 0x70, 0x8E));

    // --- Tier 5: LOTO (Grey) ---
    public static readonly Brush LotoBorderBrush = Freeze(Color.FromRgb(0xCB, 0xD5, 0xE1));
    public static readonly Brush LotoUnreadBgBrush = Freeze(Color.FromRgb(0x2E, 0x35, 0x40));
    public static readonly Brush LotoBadgeBgBrush = Freeze(Color.FromRgb(0x3B, 0x43, 0x50));
    public static readonly Brush LotoInfoHeadBgBrush = Freeze(Color.FromRgb(0x2E, 0x35, 0x40));
    public static readonly Brush LotoUnreadMetaBrush = Freeze(Color.FromRgb(0xE2, 0xE8, 0xF0));
    public static readonly Brush LotoReadBgBrush = Freeze(Color.FromRgb(0x18, 0x1C, 0x23));
    public static readonly Brush LotoReadBorderBrush = Freeze(Color.FromRgb(0x46, 0x50, 0x60));
    public static readonly Brush LotoReadCodeBrush = Freeze(Color.FromRgb(0x88, 0x90, 0x9C));
    public static readonly Brush LotoReadMetaBrush = Freeze(Color.FromRgb(0x6C, 0x74, 0x82));

    // --- Option P1 Clickable Entity Link Brushes ---
    public static readonly Brush WhiteBrush = Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF));
    public static readonly Brush AssetLinkBrush = Freeze(Color.FromRgb(0x2D, 0xD4, 0xBF));      // Teal (Tier-2 Asset)
    public static readonly Brush ControllerLinkBrush = Freeze(Color.FromRgb(0xC4, 0xB5, 0xFD)); // Violet (Tier-3 Controller)
    public static readonly Brush SensorLinkBrush = Freeze(Color.FromRgb(0x93, 0xC5, 0xFD));     // Sky Blue (Tier-4 Sensor & Work Order WO-XXXX)
    public static readonly Brush PlainSourceBrush = Freeze(Color.FromRgb(0xCB, 0xD5, 0xE1));    // Slate (CMD: & non-clickable prose sources)
    public static readonly Brush MutedMetaBrush = Freeze(Color.FromRgb(0x8B, 0x9E, 0xB0));
    public static readonly Brush DebugLineBrush = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));

    private static readonly ScadaAlarmTierPalette EmergencyPalette = new(
        DisplayTierLabel: "EMERGENCY",
        UnreadBackground: CriticalUnreadBgBrush,
        UnreadBorder: CriticalBorderBrush,
        UnreadCodeForeground: WhiteBrush,
        UnreadMetaForeground: CriticalUnreadMetaBrush,
        ReadBackground: CriticalReadBgBrush,
        ReadBorder: CriticalReadBorderBrush,
        ReadCodeForeground: CriticalReadCodeBrush,
        ReadMetaForeground: CriticalReadMetaBrush,
        BadgeBackground: CriticalBadgeBgBrush,
        InfoHeaderBackground: CriticalInfoHeadBgBrush);

    private static readonly ScadaAlarmTierPalette CriticalPalette = EmergencyPalette with
    {
        DisplayTierLabel = "CRITICAL"
    };

    private static readonly ScadaAlarmTierPalette WarningPalette = new(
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

    private static readonly ScadaAlarmTierPalette AdvisoryPalette = new(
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

    private static readonly ScadaAlarmTierPalette InfoPalette = new(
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

    private static readonly ScadaAlarmTierPalette LotoPalette = new(
        DisplayTierLabel: "LOTO",
        UnreadBackground: LotoUnreadBgBrush,
        UnreadBorder: LotoBorderBrush,
        UnreadCodeForeground: WhiteBrush,
        UnreadMetaForeground: LotoUnreadMetaBrush,
        ReadBackground: LotoReadBgBrush,
        ReadBorder: LotoReadBorderBrush,
        ReadCodeForeground: LotoReadCodeBrush,
        ReadMetaForeground: LotoReadMetaBrush,
        BadgeBackground: LotoBadgeBgBrush,
        InfoHeaderBackground: LotoInfoHeadBgBrush);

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
        if (isLoto)
        {
            return LotoPalette;
        }

        return severity switch
        {
            AlarmSeverity.EMERGENCY => EmergencyPalette,
            AlarmSeverity.CRITICAL => CriticalPalette,
            AlarmSeverity.WARNING => WarningPalette,
            AlarmSeverity.ADVISORY => AdvisoryPalette,
            _ => InfoPalette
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
