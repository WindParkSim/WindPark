using System.Windows.Media;

namespace WindPark.UI.Theme;

/// <summary>
/// Pre-frozen semantic brush bundle for WindPark's experimental flat clinical HMI
/// (Graphite Dark and WinCC Light) derived from Concept 01.
/// </summary>
public sealed class ScadaThemePalette
{
    public required SolidColorBrush BgChrome { get; init; }
    public required SolidColorBrush BgMenuBar { get; init; }
    public required SolidColorBrush BgToolbar { get; init; }
    public required SolidColorBrush BgSectionHdr { get; init; }
    public required SolidColorBrush BgPanel { get; init; }
    public required SolidColorBrush BgCanvas { get; init; }
    public required SolidColorBrush BgWell { get; init; }
    public required SolidColorBrush BgTableHdr { get; init; }
    public required SolidColorBrush BgTableZebra { get; init; }
    public required SolidColorBrush BgRowHover { get; init; }
    public required SolidColorBrush BgRowSelected { get; init; }
    public required SolidColorBrush BgTabInactive { get; init; }
    public required SolidColorBrush BgTabActive { get; init; }
    public required SolidColorBrush BgBtn { get; init; }
    public required SolidColorBrush BgBtnHover { get; init; }
    public required SolidColorBrush BgBtnActive { get; init; }
    public required SolidColorBrush BgBtnHi { get; init; }
    public required SolidColorBrush BgBtnLo { get; init; }

    public required SolidColorBrush BorderMajor { get; init; }
    public required SolidColorBrush BorderMinor { get; init; }
    public required SolidColorBrush BorderGrid { get; init; }

    public required SolidColorBrush TextPrimary { get; init; }
    public required SolidColorBrush TextSecondary { get; init; }
    public required SolidColorBrush TextMuted { get; init; }
    public required SolidColorBrush TextHdr { get; init; }

    public required SolidColorBrush AccentSteel { get; init; }
    public required SolidColorBrush AccentSteelBg { get; init; }
    public required SolidColorBrush AccentNominal { get; init; }
    public required SolidColorBrush AccentNomBg { get; init; }
    public required SolidColorBrush AccentWarn { get; init; }
    public required SolidColorBrush AccentWarnBar { get; init; }
    public required SolidColorBrush AccentWarnBg { get; init; }
    public required SolidColorBrush AccentCrit { get; init; }
    public required SolidColorBrush AccentCritBar { get; init; }
    public required SolidColorBrush AccentCritBg { get; init; }
    public required SolidColorBrush AccentInfo { get; init; }
    public required SolidColorBrush AccentInfoBar { get; init; }
    public required SolidColorBrush AccentInfoBg { get; init; }
    public required SolidColorBrush AccentLoto { get; init; }
    public required SolidColorBrush AccentLotoBar { get; init; }
    public required SolidColorBrush AccentLotoBg { get; init; }

    public required SolidColorBrush EstopBg { get; init; }
    public required SolidColorBrush EstopHover { get; init; }
    public required SolidColorBrush EstopBorder { get; init; }
    public required SolidColorBrush EstopText { get; init; }

    public required SolidColorBrush DispatchBtnBg { get; init; }
    public required SolidColorBrush DispatchBtnBorder { get; init; }
    public required SolidColorBrush DispatchBtnText { get; init; }

    public required SolidColorBrush Offline { get; init; }
    public required SolidColorBrush ProceedBorder { get; init; }
    public required SolidColorBrush SoftDangerText { get; init; }
    public required SolidColorBrush SoftDangerBg { get; init; }
    public required SolidColorBrush White { get; init; }

    public required SolidColorBrush AnnunciatorBg { get; init; }
    public required SolidColorBrush AnnunciatorText { get; init; }
    public required SolidColorBrush AnnunciatorDivider { get; init; }

    public static ScadaThemePalette GraphiteDark { get; } = new()
    {
        BgChrome = Freeze(0x1B, 0x1F, 0x24),
        BgMenuBar = Freeze(0x22, 0x27, 0x2E),
        BgToolbar = Freeze(0x1E, 0x23, 0x29),
        BgSectionHdr = Freeze(0x25, 0x2B, 0x33),
        BgPanel = Freeze(0x17, 0x1B, 0x20),
        BgCanvas = Freeze(0x12, 0x15, 0x19),
        BgWell = Freeze(0x0E, 0x11, 0x14),
        BgTableHdr = Freeze(0x20, 0x26, 0x2D),
        BgTableZebra = Freeze(0x16, 0x1A, 0x20),
        BgRowHover = Freeze(0x20, 0x2A, 0x34),
        BgRowSelected = Freeze(0x1B, 0x35, 0x4B),
        BgTabInactive = Freeze(0x1E, 0x23, 0x29),
        BgTabActive = Freeze(0x12, 0x15, 0x19),
        BgBtn = Freeze(0x26, 0x2D, 0x35),
        BgBtnHover = Freeze(0x30, 0x38, 0x42),
        BgBtnActive = Freeze(0x1C, 0x22, 0x28),
        BgBtnHi = Freeze(0x3C, 0x46, 0x52),
        BgBtnLo = Freeze(0x0C, 0x0F, 0x12),

        BorderMajor = Freeze(0x41, 0x4B, 0x56),
        BorderMinor = Freeze(0x2C, 0x34, 0x3D),
        BorderGrid = Freeze(0x22, 0x28, 0x30),

        TextPrimary = Freeze(0xD5, 0xDC, 0xE3),
        TextSecondary = Freeze(0x94, 0xA1, 0xAE),
        TextMuted = Freeze(0x70, 0x7E, 0x8C),
        TextHdr = Freeze(0xC8, 0xD2, 0xDC),

        AccentSteel = Freeze(0x58, 0xA4, 0xD6),
        AccentSteelBg = Freeze(0x18, 0x30, 0x44),
        AccentNominal = Freeze(0x4E, 0xAD, 0x73),
        AccentNomBg = Freeze(0x16, 0x2D, 0x20),
        AccentWarn = Freeze(0xE0, 0x9A, 0x2B),
        AccentWarnBar = Freeze(0xD9, 0x8A, 0x16),
        AccentWarnBg = Freeze(0x2D, 0x23, 0x12),
        AccentCrit = Freeze(0xE5, 0x59, 0x60),
        AccentCritBar = Freeze(0xCF, 0x34, 0x3C),
        AccentCritBg = Freeze(0x30, 0x16, 0x19),
        AccentInfo = Freeze(0x58, 0xA4, 0xD6),
        AccentInfoBar = Freeze(0x3B, 0x89, 0xBE),
        AccentInfoBg = Freeze(0x15, 0x29, 0x38),
        AccentLoto = Freeze(0xA2, 0xAD, 0xB8),
        AccentLotoBar = Freeze(0x7E, 0x8B, 0x98),
        AccentLotoBg = Freeze(0x24, 0x29, 0x30),

        EstopBg = Freeze(0x87, 0x1A, 0x20),
        EstopHover = Freeze(0xA3, 0x20, 0x28),
        EstopBorder = Freeze(0xC9, 0x38, 0x40),
        EstopText = Freeze(0xF5, 0xF7, 0xF9),

        DispatchBtnBg = Freeze(0x24, 0x3B, 0x4E),
        DispatchBtnBorder = Freeze(0x58, 0xA4, 0xD6),
        DispatchBtnText = Freeze(0xEF, 0xF6, 0xFC),

        Offline = Freeze(0x64, 0x74, 0x8B),
        ProceedBorder = Freeze(0xA8, 0x55, 0xF7),
        SoftDangerText = Freeze(0xFD, 0xA4, 0xAF),
        SoftDangerBg = Freeze(0x30, 0x16, 0x19),
        White = Freeze(0xFF, 0xFF, 0xFF),
        AnnunciatorBg = Freeze(0x0E, 0x11, 0x14),
        AnnunciatorText = Freeze(0xD5, 0xDC, 0xE3),
        AnnunciatorDivider = Freeze(0x2C, 0x34, 0x3D)
    };

    public static ScadaThemePalette WinCcLight { get; } = new()
    {
        BgChrome = Freeze(0xCF, 0xD5, 0xDB),
        BgMenuBar = Freeze(0xDF, 0xE4, 0xE9),
        BgToolbar = Freeze(0xD6, 0xDC, 0xE2),
        BgSectionHdr = Freeze(0xC7, 0xCF, 0xD7),
        BgPanel = Freeze(0xE7, 0xEB, 0xEF),
        BgCanvas = Freeze(0xF5, 0xF7, 0xF8),
        BgWell = Freeze(0xFF, 0xFF, 0xFF),
        BgTableHdr = Freeze(0xD9, 0xDF, 0xE5),
        BgTableZebra = Freeze(0xED, 0xF0, 0xF3),
        BgRowHover = Freeze(0xDC, 0xE6, 0xEF),
        BgRowSelected = Freeze(0xC5, 0xDC, 0xF0),
        BgTabInactive = Freeze(0xD1, 0xD7, 0xDE),
        BgTabActive = Freeze(0xF5, 0xF7, 0xF8),
        BgBtn = Freeze(0xE1, 0xE6, 0xEB),
        BgBtnHover = Freeze(0xEE, 0xF2, 0xF6),
        BgBtnActive = Freeze(0xC6, 0xD1, 0xDC),
        BgBtnHi = Freeze(0xF8, 0xFA, 0xFC),
        BgBtnLo = Freeze(0x96, 0xA1, 0xAD),

        BorderMajor = Freeze(0x85, 0x91, 0x9E),
        BorderMinor = Freeze(0xBE, 0xC6, 0xCF),
        BorderGrid = Freeze(0xD2, 0xD8, 0xDF),

        TextPrimary = Freeze(0x15, 0x1A, 0x1F),
        TextSecondary = Freeze(0x47, 0x53, 0x5E),
        TextMuted = Freeze(0x63, 0x70, 0x7C),
        TextHdr = Freeze(0x1B, 0x24, 0x2D),

        AccentSteel = Freeze(0x18, 0x5A, 0x87),
        AccentSteelBg = Freeze(0xD6, 0xE7, 0xF5),
        AccentNominal = Freeze(0x1E, 0x6B, 0x3E),
        AccentNomBg = Freeze(0xDF, 0xEE, 0xE5),
        AccentWarn = Freeze(0x9C, 0x56, 0x00),
        AccentWarnBar = Freeze(0xD6, 0x81, 0x00),
        AccentWarnBg = Freeze(0xFA, 0xED, 0xD4),
        AccentCrit = Freeze(0xA6, 0x1B, 0x22),
        AccentCritBar = Freeze(0xC9, 0x24, 0x2D),
        AccentCritBg = Freeze(0xF8, 0xDF, 0xDF),
        AccentInfo = Freeze(0x1A, 0x5C, 0x8A),
        AccentInfoBar = Freeze(0x25, 0x73, 0xAA),
        AccentInfoBg = Freeze(0xDC, 0xEB, 0xF7),
        AccentLoto = Freeze(0x4F, 0x59, 0x64),
        AccentLotoBar = Freeze(0x6E, 0x7A, 0x86),
        AccentLotoBg = Freeze(0xDF, 0xE4, 0xE8),

        EstopBg = Freeze(0x9E, 0x1C, 0x22),
        EstopHover = Freeze(0xB5, 0x22, 0x29),
        EstopBorder = Freeze(0x69, 0x10, 0x15),
        EstopText = Freeze(0xFF, 0xFF, 0xFF),

        DispatchBtnBg = Freeze(0xC9, 0xDC, 0xEC),
        DispatchBtnBorder = Freeze(0x18, 0x5A, 0x87),
        DispatchBtnText = Freeze(0x0E, 0x24, 0x36),

        Offline = Freeze(0x63, 0x70, 0x7C),
        ProceedBorder = Freeze(0x7E, 0x22, 0xCE),
        SoftDangerText = Freeze(0xA6, 0x1B, 0x22),
        SoftDangerBg = Freeze(0xF8, 0xDF, 0xDF),
        White = Freeze(0xFF, 0xFF, 0xFF),
        AnnunciatorBg = Freeze(0x2E, 0x35, 0x3E),
        AnnunciatorText = Freeze(0xE5, 0xEB, 0xF1),
        AnnunciatorDivider = Freeze(0x4A, 0x54, 0x60)
    };

    public static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static SolidColorBrush Freeze(byte r, byte g, byte b) =>
        Freeze(Color.FromRgb(r, g, b));

    public static SolidColorBrush Freeze(byte a, byte r, byte g, byte b) =>
        Freeze(Color.FromArgb(a, r, g, b));

    public static DoubleCollection FreezeDash(params ReadOnlySpan<double> values)
    {
        var dc = new DoubleCollection(values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            dc.Add(values[i]);
        }
        dc.Freeze();
        return dc;
    }

    public static DashStyle FreezeDashStyle(params ReadOnlySpan<double> values)
    {
        var ds = new DashStyle(FreezeDash(values), 0.0);
        ds.Freeze();
        return ds;
    }

    public static Pen FreezePen(Brush brush, double thickness, DashStyle? dashStyle = null, PenLineCap cap = PenLineCap.Flat)
    {
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = cap,
            EndLineCap = cap,
            DashStyle = dashStyle ?? DashStyles.Solid
        };
        pen.Freeze();
        return pen;
    }
}
