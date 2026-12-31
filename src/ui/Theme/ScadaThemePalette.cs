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

    // Rev 6 4-Tier ISA-18.2 Priority & LOTO Tokens
    public required SolidColorBrush Priority1Bg { get; init; }
    public required SolidColorBrush Priority1Fg { get; init; }
    public required SolidColorBrush Priority1Txt { get; init; }
    public required SolidColorBrush Priority2Bg { get; init; }
    public required SolidColorBrush Priority2Fg { get; init; }
    public required SolidColorBrush Priority2Txt { get; init; }
    public required SolidColorBrush Priority3Bg { get; init; }
    public required SolidColorBrush Priority3Fg { get; init; }
    public required SolidColorBrush Priority3Txt { get; init; }
    public required SolidColorBrush Priority4Bg { get; init; }
    public required SolidColorBrush Priority4Fg { get; init; }
    public required SolidColorBrush Priority4Txt { get; init; }
    public required SolidColorBrush LotoBadgeBg { get; init; }
    public required SolidColorBrush LotoBadgeFg { get; init; }
    public required SolidColorBrush LotoBadgeTxt { get; init; }
    public required SolidColorBrush LotoSleepText { get; init; }
    public required Brush LotoZebraBrush { get; init; }

    // Rev 6 Quiet Nominal, MAI & Alerts Tokens
    public required SolidColorBrush NominalFg { get; init; }
    public required SolidColorBrush NominalBar { get; init; }
    public required SolidColorBrush NominalDot { get; init; }
    public required SolidColorBrush MaiTrack { get; init; }
    public required SolidColorBrush MaiNormal { get; init; }
    public required SolidColorBrush MaiPointer { get; init; }
    public required SolidColorBrush AlertReadBg { get; init; }
    public required SolidColorBrush AlertUnreadBg { get; init; }
    public required SolidColorBrush AlertExpandBg { get; init; }
    public required SolidColorBrush AlertReadText { get; init; }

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
        TextMuted = Freeze(0x7D, 0x8B, 0x99),
        TextHdr = Freeze(0xC8, 0xD2, 0xDC),

        AccentSteel = Freeze(0x58, 0xA4, 0xD6),
        AccentSteelBg = Freeze(0x18, 0x30, 0x44),
        AccentNominal = Freeze(0x94, 0xA1, 0xAE),
        AccentNomBg = Freeze(0x1E, 0x23, 0x29),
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

        DispatchBtnBg = Freeze(0x26, 0x2D, 0x35),
        DispatchBtnBorder = Freeze(0x41, 0x4B, 0x56),
        DispatchBtnText = Freeze(0xD5, 0xDC, 0xE3),

        Offline = Freeze(0x64, 0x74, 0x8B),
        ProceedBorder = Freeze(0xA8, 0x55, 0xF7),
        SoftDangerText = Freeze(0xFD, 0xA4, 0xAF),
        SoftDangerBg = Freeze(0x30, 0x16, 0x19),
        White = Freeze(0xFF, 0xFF, 0xFF),
        AnnunciatorBg = Freeze(0x0E, 0x11, 0x14),
        AnnunciatorText = Freeze(0xD5, 0xDC, 0xE3),
        AnnunciatorDivider = Freeze(0x2C, 0x34, 0x3D),

        Priority1Bg = Freeze(0xCF, 0x34, 0x3C),
        Priority1Fg = Freeze(0xFF, 0xFF, 0xFF),
        Priority1Txt = Freeze(0xE5, 0x59, 0x60),
        Priority2Bg = Freeze(0xD9, 0x8A, 0x16),
        Priority2Fg = Freeze(0x15, 0x1A, 0x1F),
        Priority2Txt = Freeze(0xE0, 0x9A, 0x2B),
        Priority3Bg = Freeze(0xCB, 0xB2, 0x3B),
        Priority3Fg = Freeze(0x15, 0x1A, 0x1F),
        Priority3Txt = Freeze(0xD9, 0xC3, 0x59),
        Priority4Bg = Freeze(0x23, 0x66, 0x96),
        Priority4Fg = Freeze(0xFF, 0xFF, 0xFF),
        Priority4Txt = Freeze(0x6B, 0xB1, 0xE0),
        LotoBadgeBg = Freeze(0x6E, 0x7A, 0x86),
        LotoBadgeFg = Freeze(0xF1, 0xF5, 0xF9),
        LotoBadgeTxt = Freeze(0xA2, 0xAD, 0xB8),
        LotoSleepText = Freeze(0x5B, 0x66, 0x73),
        LotoZebraBrush = FreezeDiagonalStripeBrush(Color.FromRgb(0x3A, 0x43, 0x4E), Color.FromRgb(0x24, 0x2B, 0x33)),

        NominalFg = Freeze(0xD5, 0xDC, 0xE3),
        NominalBar = Freeze(0x6C, 0x7A, 0x89),
        NominalDot = Freeze(0x6C, 0x7A, 0x89),
        MaiTrack = Freeze(0x1A, 0x20, 0x27),
        MaiNormal = Freeze(0x34, 0x42, 0x50),
        MaiPointer = Freeze(0xEF, 0xF4, 0xF8),
        AlertReadBg = Freeze(0x14, 0x18, 0x1E),
        AlertUnreadBg = Freeze(0x19, 0x21, 0x2A),
        AlertExpandBg = Freeze(0x0F, 0x13, 0x18),
        AlertReadText = Freeze(0x9C, 0xA8, 0xB5)
    };

    public static ScadaThemePalette WarmSoft { get; } = new()
    {
        BgChrome = Freeze(0xCB, 0xC6, 0xBE),
        BgMenuBar = Freeze(0xD9, 0xD4, 0xCC),
        BgToolbar = Freeze(0xD2, 0xCD, 0xC5),
        BgSectionHdr = Freeze(0xC5, 0xBF, 0xB6),
        BgPanel = Freeze(0xDF, 0xDB, 0xD4),
        BgCanvas = Freeze(0xE6, 0xE2, 0xDC),
        BgWell = Freeze(0xEC, 0xE9, 0xE3),
        BgTableHdr = Freeze(0xD5, 0xD0, 0xC8),
        BgTableZebra = Freeze(0xE0, 0xDC, 0xD5),
        BgRowHover = Freeze(0xD7, 0xD2, 0xCA),
        BgRowSelected = Freeze(0xCF, 0xD7, 0xDF),
        BgTabInactive = Freeze(0xCF, 0xCA, 0xC2),
        BgTabActive = Freeze(0xE6, 0xE2, 0xDC),
        BgBtn = Freeze(0xDC, 0xD7, 0xCF),
        BgBtnHover = Freeze(0xE7, 0xE3, 0xDC),
        BgBtnActive = Freeze(0xC4, 0xBE, 0xB5),
        BgBtnHi = Freeze(0xF5, 0xF2, 0xEC),
        BgBtnLo = Freeze(0x8B, 0x86, 0x7E),

        BorderMajor = Freeze(0x8B, 0x86, 0x7E),
        BorderMinor = Freeze(0xBE, 0xB9, 0xB0),
        BorderGrid = Freeze(0xCF, 0xCA, 0xC1),

        TextPrimary = Freeze(0x1F, 0x1D, 0x1A),
        TextSecondary = Freeze(0x4F, 0x4B, 0x45),
        TextMuted = Freeze(0x5C, 0x57, 0x50),
        TextHdr = Freeze(0x24, 0x21, 0x1D),

        AccentSteel = Freeze(0x2C, 0x5E, 0x80),
        AccentSteelBg = Freeze(0xD2, 0xDC, 0xE4),
        AccentNominal = Freeze(0x4F, 0x4B, 0x45),
        AccentNomBg = Freeze(0xEF, 0xEC, 0xE7),
        AccentWarn = Freeze(0x8A, 0x51, 0x00),
        AccentWarnBar = Freeze(0xC4, 0x7A, 0x12),
        AccentWarnBg = Freeze(0xEF, 0xE3, 0xCE),
        AccentCrit = Freeze(0x96, 0x1E, 0x24),
        AccentCritBar = Freeze(0xBA, 0x32, 0x38),
        AccentCritBg = Freeze(0xEE, 0xD6, 0xD4),
        AccentInfo = Freeze(0x2C, 0x5E, 0x80),
        AccentInfoBar = Freeze(0x2C, 0x5E, 0x80),
        AccentInfoBg = Freeze(0xD2, 0xDC, 0xE4),
        AccentLoto = Freeze(0x52, 0x4E, 0x48),
        AccentLotoBar = Freeze(0x6F, 0x6B, 0x64),
        AccentLotoBg = Freeze(0xDD, 0xD8, 0xD0),

        EstopBg = Freeze(0x9B, 0x23, 0x28),
        EstopHover = Freeze(0xAE, 0x2B, 0x31),
        EstopBorder = Freeze(0x66, 0x12, 0x16),
        EstopText = Freeze(0xFA, 0xF7, 0xF2),

        DispatchBtnBg = Freeze(0xDC, 0xD7, 0xCF),
        DispatchBtnBorder = Freeze(0x8B, 0x86, 0x7E),
        DispatchBtnText = Freeze(0x1F, 0x1D, 0x1A),

        Offline = Freeze(0x5C, 0x57, 0x50),
        ProceedBorder = Freeze(0x7E, 0x22, 0xCE),
        SoftDangerText = Freeze(0x8E, 0x1E, 0x24),
        SoftDangerBg = Freeze(0xEE, 0xD6, 0xD4),
        White = Freeze(0xFA, 0xF7, 0xF2),
        AnnunciatorBg = Freeze(0x2E, 0x35, 0x3E),
        AnnunciatorText = Freeze(0xE5, 0xEB, 0xF1),
        AnnunciatorDivider = Freeze(0x4A, 0x54, 0x60),

        Priority1Bg = Freeze(0xBA, 0x32, 0x38),
        Priority1Fg = Freeze(0xFA, 0xF7, 0xF2),
        Priority1Txt = Freeze(0x96, 0x1E, 0x24),
        Priority2Bg = Freeze(0xD4, 0x88, 0x18),
        Priority2Fg = Freeze(0x1F, 0x1D, 0x1A),
        Priority2Txt = Freeze(0x8A, 0x51, 0x00),
        Priority3Bg = Freeze(0xB5, 0x9B, 0x28),
        Priority3Fg = Freeze(0x1F, 0x1D, 0x1A),
        Priority3Txt = Freeze(0x6E, 0x5B, 0x08),
        Priority4Bg = Freeze(0x25, 0x5A, 0x80),
        Priority4Fg = Freeze(0xFA, 0xF7, 0xF2),
        Priority4Txt = Freeze(0x23, 0x4E, 0x6B),
        LotoBadgeBg = Freeze(0x6F, 0x6B, 0x64),
        LotoBadgeFg = Freeze(0xF5, 0xF2, 0xEC),
        LotoBadgeTxt = Freeze(0x52, 0x4E, 0x48),
        LotoSleepText = Freeze(0x78, 0x73, 0x6B),
        LotoZebraBrush = FreezeDiagonalStripeBrush(Color.FromRgb(0x5B, 0x57, 0x50), Color.FromRgb(0x42, 0x3E, 0x38)),

        NominalFg = Freeze(0x1F, 0x1D, 0x1A),
        NominalBar = Freeze(0x6B, 0x66, 0x5E),
        NominalDot = Freeze(0x6B, 0x66, 0x5E),
        MaiTrack = Freeze(0xD5, 0xD0, 0xC8),
        MaiNormal = Freeze(0xBA, 0xB5, 0xAC),
        MaiPointer = Freeze(0x1F, 0x1D, 0x1A),
        AlertReadBg = Freeze(0xDD, 0xD8, 0xD0),
        AlertUnreadBg = Freeze(0xF0, 0xED, 0xE7),
        AlertExpandBg = Freeze(0xE4, 0xE0, 0xD9),
        AlertReadText = Freeze(0x50, 0x4C, 0x46)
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
        TextMuted = Freeze(0x51, 0x5D, 0x68),
        TextHdr = Freeze(0x1B, 0x24, 0x2D),

        AccentSteel = Freeze(0x18, 0x5A, 0x87),
        AccentSteelBg = Freeze(0xD6, 0xE7, 0xF5),
        AccentNominal = Freeze(0x47, 0x53, 0x5E),
        AccentNomBg = Freeze(0xFF, 0xFF, 0xFF),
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

        DispatchBtnBg = Freeze(0xE1, 0xE6, 0xEB),
        DispatchBtnBorder = Freeze(0x85, 0x91, 0x9E),
        DispatchBtnText = Freeze(0x15, 0x1A, 0x1F),

        Offline = Freeze(0x51, 0x5D, 0x68),
        ProceedBorder = Freeze(0x7E, 0x22, 0xCE),
        SoftDangerText = Freeze(0xA6, 0x1B, 0x22),
        SoftDangerBg = Freeze(0xF8, 0xDF, 0xDF),
        White = Freeze(0xFF, 0xFF, 0xFF),
        AnnunciatorBg = Freeze(0x2E, 0x35, 0x3E),
        AnnunciatorText = Freeze(0xE5, 0xEB, 0xF1),
        AnnunciatorDivider = Freeze(0x4A, 0x54, 0x60),

        Priority1Bg = Freeze(0xC9, 0x24, 0x2D),
        Priority1Fg = Freeze(0xFF, 0xFF, 0xFF),
        Priority1Txt = Freeze(0xA6, 0x1B, 0x22),
        Priority2Bg = Freeze(0xDC, 0x89, 0x08),
        Priority2Fg = Freeze(0x15, 0x1A, 0x1F),
        Priority2Txt = Freeze(0x9C, 0x56, 0x00),
        Priority3Bg = Freeze(0xC2, 0xA4, 0x18),
        Priority3Fg = Freeze(0x15, 0x1A, 0x1F),
        Priority3Txt = Freeze(0x7D, 0x65, 0x00),
        Priority4Bg = Freeze(0x1A, 0x5C, 0x8A),
        Priority4Fg = Freeze(0xFF, 0xFF, 0xFF),
        Priority4Txt = Freeze(0x1A, 0x5C, 0x8A),
        LotoBadgeBg = Freeze(0x6E, 0x7A, 0x86),
        LotoBadgeFg = Freeze(0xFF, 0xFF, 0xFF),
        LotoBadgeTxt = Freeze(0x4F, 0x59, 0x64),
        LotoSleepText = Freeze(0x7A, 0x86, 0x92),
        LotoZebraBrush = FreezeDiagonalStripeBrush(Color.FromRgb(0x48, 0x53, 0x60), Color.FromRgb(0x31, 0x3A, 0x44)),

        NominalFg = Freeze(0x15, 0x1A, 0x1F),
        NominalBar = Freeze(0x5C, 0x6B, 0x7A),
        NominalDot = Freeze(0x5C, 0x6B, 0x7A),
        MaiTrack = Freeze(0xDC, 0xE2, 0xE8),
        MaiNormal = Freeze(0xB9, 0xC7, 0xD6),
        MaiPointer = Freeze(0x15, 0x1A, 0x1F),
        AlertReadBg = Freeze(0xEC, 0xEF, 0xF3),
        AlertUnreadBg = Freeze(0xF8, 0xFA, 0xFC),
        AlertExpandBg = Freeze(0xEE, 0xF2, 0xF6),
        AlertReadText = Freeze(0x47, 0x53, 0x5E)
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

    public static DrawingBrush FreezeDiagonalStripeBrush(Color baseColor, Color stripeColor, double tileSize = 10.0)
    {
        double h = tileSize * 0.5;
        double d = tileSize * 1.5;
        var baseBrush = Freeze(baseColor);
        var stripeBrush = Freeze(stripeColor);
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(baseBrush, null, new RectangleGeometry(new System.Windows.Rect(0, 0, tileSize, tileSize))));
        var stripeGeo = Geometry.Parse(
            FormattableString.Invariant(
                $"M {-h},{h} L {h},{-h} L {tileSize},{-h} L {-h},{tileSize} Z M 0,{tileSize} L {tileSize},0 L {d},0 L {h},{tileSize} Z M {h},{d} L {d},{h} L {d},{tileSize} L {tileSize},{d} Z"));
        stripeGeo.Freeze();
        group.Children.Add(new GeometryDrawing(stripeBrush, null, stripeGeo));
        group.Freeze();

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new System.Windows.Rect(0, 0, tileSize, tileSize),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new System.Windows.Rect(0, 0, tileSize, tileSize),
            ViewboxUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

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
