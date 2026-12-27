using System.Globalization;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Contracts.Domains;
using WindPark.UI.Audio;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

/// <summary>
/// Strictly static, zero-animation, dirty-check cached IEEE/IEC electrical one-line renderer
/// for the dedicated Turbine Switching tab. Supports all 3 drivetrain topologies, unit-local
/// 480V INTERNAL AUX BUS, conditional YAW BACKUP BATT branch, and onshore 34.5 kV vs. offshore
/// 66 kV GIS ring-main export buses.
/// </summary>
public sealed class TurbineSwitchingRenderer
{
    public const double LogicalWidth = 940.0;
    public const double LogicalHeight = 370.0;

    private static readonly DoubleCollection Dash42 = FreezeDash(4, 2);
    private static readonly DoubleCollection Dash43 = FreezeDash(4, 3);
    private static readonly DoubleCollection Dash63 = FreezeDash(6, 3);

    private static readonly TurbineMimicRenderer.CadBrushSet DarkCad = BuildCad(light: false);
    private static readonly TurbineMimicRenderer.CadBrushSet LightCad = BuildCad(light: true);

    private TurbineMimicRenderKey? _lastKey;

    public TurbineMimicRenderKey? LastRenderKey => _lastKey;

    public void InvalidateCache() => _lastKey = null;

    public bool TryRender(Canvas canvas, TurbineMimicModel model, bool forceRebuild = false)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(model);

        var mode = ScadaThemeManager.CurrentMode;
        var key = model.ToRenderKey(mode, showCalloutCards: false);
        if (!forceRebuild && _lastKey.HasValue && _lastKey.Value.Equals(key))
        {
            return false;
        }

        _lastKey = key;

        var cad = mode == UiThemeMode.WinCcLight ? LightCad : DarkCad;
        canvas.Children.Clear();
        canvas.Width = LogicalWidth;
        canvas.Height = LogicalHeight;
        canvas.Background = cad.BgWell;

        // Engineering grid
        for (double x = 16; x < LogicalWidth; x += 16)
        {
            bool major = ((int)x % 64) == 0;
            TurbineMimicRenderer.AddLine(canvas, x, 6, x, LogicalHeight - 6, major ? cad.GridMajor : cad.GridMinor, major ? 0.8 : 0.55);
        }
        for (double y = 16; y < LogicalHeight; y += 16)
        {
            bool major = ((int)y % 64) == 0;
            TurbineMimicRenderer.AddLine(canvas, 6, y, LogicalWidth - 6, y, major ? cad.GridMajor : cad.GridMinor, major ? 0.8 : 0.55);
        }
        TurbineMimicRenderer.AddRect(canvas, 6, 6, LogicalWidth - 12, LogicalHeight - 12, null, cad.BorderMajor, 1.2);

        bool isDd = model.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        bool isDfig = model.Archetype == DrivetrainArchetype.GEARED_DFIG;
        string archLabel = model.Archetype switch
        {
            DrivetrainArchetype.GEARED_DFIG => "TYPE 3 GEARED DFIG",
            DrivetrainArchetype.GEARED_FULL_CONVERTER => "TYPE 4 GEARED FC",
            _ => "TYPE 4 DIRECT-DRIVE"
        };

        Brush busLv = model.GridConnected ? cad.AccentNom : (model.LotoLocked ? cad.AccentLoto : cad.CadDeenergized);
        Brush busMv = model.GroundSwitchClosed ? cad.AccentAmber : (model.IsolatorClosed ? (model.BreakerClosed ? cad.AccentNom : cad.AccentAmber) : cad.CadDeenergized);
        Brush genLine = model.GridConnected ? cad.AccentNom : cad.CadDeenergized;

        // Header
        TurbineMimicRenderer.AddText(canvas, 18, 26,
            $"SWITCHING  |  {model.DisplayName.ToUpperInvariant()}  |  {archLabel}  |  {model.VoltageRatioLabel}",
            cad.CadInk, 10.0, bold: true);
        string statusRight = model.GridConnected
            ? $"EXPORTING {model.ActivePowerText}"
            : (model.LotoLocked ? "LOTO GROUNDED" : "ISOLATED / 0.00 MW");
        Brush statusCol = model.GridConnected ? cad.AccentNom : (model.LotoLocked ? cad.AccentLoto : cad.AccentAmber);
        TurbineMimicRenderer.AddText(canvas, 922, 26, statusRight, statusCol, 9.8, bold: true, align: "end");

        // Generator & Converter Topology
        if (isDfig)
        {
            TurbineMimicRenderer.AddCircle(canvas, 98, 166, 40, cad.CadBlockFill, model.GeneratorFire ? cad.AccentDanger : cad.CadInk, 1.9);
            TurbineMimicRenderer.AddCircle(canvas, 98, 166, 30, null, cad.CadSub, 1.1, Dash43);
            TurbineMimicRenderer.AddText(canvas, 98, 163, "DFIG", cad.CadInk, 12.0, bold: true, align: "middle");
            TurbineMimicRenderer.AddText(canvas, 98, 178, "G ~", cad.CadSub, 10.0, bold: true, align: "middle");
            TurbineMimicRenderer.AddText(canvas, 98, 114, "TYPE 3 STATOR / ROTOR", cad.CadInk, 9.0, bold: true, align: "middle");

            TurbineMimicRenderer.AddLine(canvas, 126, 138, 206, 138, genLine, 2.4);
            DrawHDisconnect(canvas, cad, 222, 138, model.BreakerClosed && !model.LotoLocked, "K1-STAT", model.LotoLocked, genLine);
            TurbineMimicRenderer.AddLine(canvas, 238, 138, 368, 138, busLv, 2.4);
            TurbineMimicRenderer.AddText(canvas, 300, 128, "STATOR (~70%)", cad.CadSub, 8.4, bold: true, align: "middle");

            TurbineMimicRenderer.AddPolyline(canvas, "138,176 164,176 164,218 190,218", genLine, 2.0);
            DrawConvBlock(canvas, cad, 190, 192, 124, 52, "ROTOR CONV (~30%)", "RSC | 1.1kV DC | GSC", "CROWBAR ARMED", genLine, model.ConverterTrip);
            TurbineMimicRenderer.AddLine(canvas, 314, 218, 368, 218, busLv, 2.0);
        }
        else if (!isDd)
        {
            TurbineMimicRenderer.AddCircle(canvas, 88, 168, 38, cad.CadBlockFill, model.GeneratorFire ? cad.AccentDanger : cad.CadInk, 1.9);
            TurbineMimicRenderer.AddText(canvas, 88, 164, "PMG", cad.CadInk, 12.0, bold: true, align: "middle");
            TurbineMimicRenderer.AddText(canvas, 88, 179, "SYNC", cad.CadSub, 9.5, bold: true, align: "middle");
            TurbineMimicRenderer.AddText(canvas, 88, 118, "TYPE 4 GENERATOR", cad.CadInk, 9.0, bold: true, align: "middle");
            TurbineMimicRenderer.AddLine(canvas, 126, 168, 176, 168, genLine, 2.8);
            DrawConvBlock(canvas, cad, 176, 136, 142, 64, "FULL-SCALE CONV (100%)", "MSC | DC-LINK | GSC",
                model.StatcomEnabled ? "STATCOM: ENABLED" : "STATCOM: OFF", genLine, model.ConverterTrip);
            TurbineMimicRenderer.AddLine(canvas, 318, 168, 368, 168, busLv, 2.8);
        }
        else
        {
            TurbineMimicRenderer.AddCircle(canvas, 92, 168, 42, cad.CadBlockFill, model.GeneratorFire ? cad.AccentDanger : cad.CadInk, 2.0);
            TurbineMimicRenderer.AddCircle(canvas, 92, 168, 31, null, cad.CadSub, 1.2, Dash42);
            TurbineMimicRenderer.AddText(canvas, 92, 164, "RING", cad.CadInk, 11.5, bold: true, align: "middle");
            TurbineMimicRenderer.AddText(canvas, 92, 179, "GEN", cad.CadSub, 9.8, bold: true, align: "middle");
            TurbineMimicRenderer.AddText(canvas, 92, 114, "DUAL-WINDING PM", cad.CadInk, 9.0, bold: true, align: "middle");

            TurbineMimicRenderer.AddLine(canvas, 128, 132, 184, 132, genLine, 2.2);
            DrawConvBlock(canvas, cad, 184, 108, 132, 46, "CONV-A (50%)", "MSC | DC | GSC", string.Empty, genLine, model.ConverterTrip);
            TurbineMimicRenderer.AddLine(canvas, 316, 131, 368, 131, busLv, 2.2);

            TurbineMimicRenderer.AddLine(canvas, 128, 208, 184, 208, genLine, 2.2);
            DrawConvBlock(canvas, cad, 184, 186, 132, 46, "CONV-B (50%)", "MSC | DC | GSC",
                model.StatcomEnabled ? "STATCOM: ENABLED" : "STATCOM: OFF", genLine, model.ConverterTrip);
            TurbineMimicRenderer.AddLine(canvas, 316, 209, 368, 209, busLv, 2.2);
        }

        // 0.69 kV Collector Bus
        TurbineMimicRenderer.AddLine(canvas, 368, 108, 368, 232, busLv, 4.2);
        TurbineMimicRenderer.AddText(canvas, 368, 98, "0.69 kV BUS", cad.CadInk, 9.8, bold: true, align: "middle");

        // 480V INTERNAL AUX BUS (Unit-local, separate from plant ATS-001)
        TurbineMimicRenderer.AddLine(canvas, 368, 232, 368, 272, busLv, 2.0);
        TurbineMimicRenderer.AddCircle(canvas, 368, 282, 10, cad.CadBlockFill, busLv, 1.5);
        TurbineMimicRenderer.AddCircle(canvas, 368, 294, 10, null, busLv, 1.5);
        TurbineMimicRenderer.AddLine(canvas, 368, 304, 368, 318, busLv, 2.0);
        TurbineMimicRenderer.AddText(canvas, 384, 291, "UNIT AUX XFMR", cad.CadSub, 8.0, bold: true);
        TurbineMimicRenderer.AddRect(canvas, 244, 318, 212, 32, cad.CadBlockFill, cad.BorderMajor, 1.15);
        TurbineMimicRenderer.AddText(canvas, 350, 338, "480V INTERNAL AUX BUS", cad.CadInk, 8.8, bold: true, align: "middle");

        // Conditional YAW BACKUP BATT branch off 480V Internal Aux Bus (normal CAD ink)
        if (model.HasYawBackupBattery)
        {
            TurbineMimicRenderer.AddLine(canvas, 456, 334, 480, 334, cad.CadInk, 1.5);
            TurbineMimicRenderer.AddRect(canvas, 480, 322, 38, 24, cad.CadBlockFill, cad.CadInk, 1.1);
            TurbineMimicRenderer.AddLine(canvas, 480, 346, 518, 322, cad.CadSub, 0.9);
            TurbineMimicRenderer.AddText(canvas, 490, 332, "~", cad.CadSub, 8.5, bold: true, align: "middle");
            TurbineMimicRenderer.AddText(canvas, 509, 342, "=", cad.CadSub, 8.5, bold: true, align: "middle");
            TurbineMimicRenderer.AddLine(canvas, 518, 334, 536, 334, cad.CadInk, 1.5);
            TurbineMimicRenderer.AddRect(canvas, 536, 316, 152, 36, cad.CadBlockFill, cad.CadInk, 1.15);
            TurbineMimicRenderer.AddLine(canvas, 548, 326, 548, 342, cad.CadInk, 1.4);
            TurbineMimicRenderer.AddLine(canvas, 553, 329, 553, 339, cad.CadInk, 2.2);
            TurbineMimicRenderer.AddLine(canvas, 558, 326, 558, 342, cad.CadInk, 1.4);
            TurbineMimicRenderer.AddLine(canvas, 563, 329, 563, 339, cad.CadInk, 2.2);
            TurbineMimicRenderer.AddText(canvas, 573, 331, "YAW BACKUP BATT", cad.CadInk, 7.8, bold: true);
            TurbineMimicRenderer.AddText(canvas, 573, 343, model.YawBackupBatterySocText, cad.CadSub, 7.3);
        }

        // Breaker -> GSU -> 89G Earth -> 89-MV/GIS -> Grid
        TurbineMimicRenderer.AddLine(canvas, 368, 168, 434, 168, busLv, 2.8);
        DrawHBreaker(canvas, cad, 458, 168, model, busLv);
        TurbineMimicRenderer.AddLine(canvas, 482, 168, 540, 168, busLv, 2.8);

        TurbineMimicRenderer.AddCircle(canvas, 556, 168, 18, cad.CadBlockFill, busMv, 2.0);
        TurbineMimicRenderer.AddCircle(canvas, 578, 168, 18, null, busMv, 2.0);
        TurbineMimicRenderer.AddPolygon(canvas, "552,174 560,174 556,162", null, cad.CadSub, 1.2);
        TurbineMimicRenderer.AddLine(canvas, 578, 168, 578, 176, cad.CadSub, 1.2);
        TurbineMimicRenderer.AddLine(canvas, 578, 168, 571, 161, cad.CadSub, 1.2);
        TurbineMimicRenderer.AddLine(canvas, 578, 168, 585, 161, cad.CadSub, 1.2);
        TurbineMimicRenderer.AddText(canvas, 567, 138, "GSU XFMR", cad.CadInk, 10.0, bold: true, align: "middle");
        TurbineMimicRenderer.AddText(canvas, 567, 204, model.VoltageRatioLabel, cad.CadSub, 8.8, bold: true, align: "middle");
        TurbineMimicRenderer.AddText(canvas, 567, 217, $"OIL: {model.OilTempText}  TAP: NOM", cad.CadDim, 8.0, align: "middle");

        TurbineMimicRenderer.AddLine(canvas, 596, 168, 668, 168, busMv, 2.8);
        TurbineMimicRenderer.AddLine(canvas, 636, 168, 636, 226, busMv, 2.0);
        DrawVerticalSwitch(canvas, cad, 636, 242, model.GroundSwitchClosed, "89G", model.GroundSwitchClosed ? "GROUNDED" : "OPEN", busMv);
        DrawGroundSymbol(canvas, 636, 258, model.GroundSwitchClosed ? cad.AccentAmber : cad.CadSub);
        DrawHDisconnect(canvas, cad, 686, 168, model.IsolatorClosed, model.IsOffshore ? "89-GIS" : "89-MV", model.LotoLocked, busMv);
        TurbineMimicRenderer.AddLine(canvas, 702, 168, 792, 168, busMv, 2.8);

        if (model.IsOffshore)
        {
            TurbineMimicRenderer.AddLine(canvas, 792, 92, 792, 244, busMv, 4.6);
            TurbineMimicRenderer.AddPolygon(canvas, "792,168 782,161 782,175", busMv, busMv, 0.5);
            TurbineMimicRenderer.AddText(canvas, 792, 73, "66 kV GIS", cad.CadInk, 10.2, bold: true, align: "middle");
            TurbineMimicRenderer.AddText(canvas, 792, 85, "RING-MAIN BUS", cad.CadSub, 8.2, bold: true, align: "middle");
            TurbineMimicRenderer.AddLine(canvas, 792, 118, 902, 118, busMv, 2.2, Dash63);
            TurbineMimicRenderer.AddText(canvas, 812, 111, "ARRAY IN <-", cad.CadDim, 8.0, bold: true);
            TurbineMimicRenderer.AddLine(canvas, 792, 218, 902, 218, busMv, 2.2, Dash63);
            TurbineMimicRenderer.AddText(canvas, 812, 211, "-> ARRAY OUT", cad.CadDim, 8.0, bold: true);
            TurbineMimicRenderer.AddText(canvas, 808, 168, model.FeederId, cad.CadInk, 10.0, bold: true);
            TurbineMimicRenderer.AddText(canvas, 808, 184, model.ActivePowerText, model.GridConnected ? cad.AccentNom : cad.CadDeenergized, 11.2, bold: true);
        }
        else
        {
            TurbineMimicRenderer.AddLine(canvas, 792, 116, 792, 220, busMv, 4.6);
            TurbineMimicRenderer.AddPolygon(canvas, "792,168 782,161 782,175", busMv, busMv, 0.5);
            TurbineMimicRenderer.AddText(canvas, 808, 152, "34.5 kV", cad.CadInk, 11.0, bold: true);
            TurbineMimicRenderer.AddText(canvas, 808, 168, model.FeederId, cad.CadSub, 9.2, bold: true);
            TurbineMimicRenderer.AddText(canvas, 808, 186, model.ActivePowerText, model.GridConnected ? cad.AccentNom : cad.CadDeenergized, 11.5, bold: true);
        }

        // Compact legend (bottom-right)
        TurbineMimicRenderer.AddRect(canvas, 704, 318, 218, 32, cad.CadBlockFill, cad.BorderMajor, 1.0);
        TurbineMimicRenderer.AddCircle(canvas, 717, 334, 3.6, cad.AccentNom, cad.AccentNom, 0.4);
        TurbineMimicRenderer.AddText(canvas, 724, 337, "LIVE", cad.CadSub, 7.4, bold: true);
        TurbineMimicRenderer.AddCircle(canvas, 766, 334, 3.6, cad.AccentAmber, cad.AccentAmber, 0.4);
        TurbineMimicRenderer.AddText(canvas, 773, 337, "OPEN/GND", cad.CadSub, 7.4, bold: true);
        TurbineMimicRenderer.AddCircle(canvas, 840, 334, 3.6, cad.CadDeenergized, cad.CadDeenergized, 0.4);
        TurbineMimicRenderer.AddText(canvas, 847, 337, "DEAD", cad.CadSub, 7.4, bold: true);

        return true;
    }

    private static void DrawHBreaker(Canvas c, TurbineMimicRenderer.CadBrushSet cad, double cx, double cy, TurbineMimicModel m, Brush busCol)
    {
        var sc = m.LotoLocked ? cad.AccentLoto : (m.BreakerClosed ? cad.AccentNom : cad.AccentAmber);
        var bg = m.LotoLocked ? cad.AccentLotoBg : (m.BreakerClosed ? cad.BgWell : cad.AccentAmberBg);
        TurbineMimicRenderer.AddLine(c, cx - 24, cy, cx - 14, cy, busCol, 2.2);
        TurbineMimicRenderer.AddRect(c, cx - 14, cy - 14, 28, 28, bg, sc, 2.0);
        if (m.BreakerClosed)
        {
            TurbineMimicRenderer.AddLine(c, cx - 14, cy, cx + 14, cy, sc, 2.2);
            TurbineMimicRenderer.AddLine(c, cx - 8, cy - 8, cx + 8, cy + 8, sc, 1.5);
            TurbineMimicRenderer.AddLine(c, cx + 8, cy - 8, cx - 8, cy + 8, sc, 1.5);
        }
        else
        {
            TurbineMimicRenderer.AddLine(c, cx - 10, cy + 5, cx + 10, cy - 7, sc, 2.2);
        }
        TurbineMimicRenderer.AddLine(c, cx + 14, cy, cx + 24, cy, busCol, 2.2);
        TurbineMimicRenderer.AddText(c, cx, cy - 22, "52-WTG", cad.CadInk, 9.2, bold: true, align: "middle");
        TurbineMimicRenderer.AddText(c, cx, cy + 28, m.LotoLocked ? "LOTO LOCK" : (m.BreakerClosed ? "CLOSED" : "OPEN"), sc, 8.2, bold: true, align: "middle");
    }

    private static void DrawHDisconnect(Canvas c, TurbineMimicRenderer.CadBrushSet cad, double cx, double cy, bool closed, string label, bool isLoto, Brush busCol)
    {
        var sc = isLoto ? cad.AccentLoto : (closed ? busCol : cad.AccentAmber);
        TurbineMimicRenderer.AddCircle(c, cx - 12, cy, 3.0, cad.BgWell, sc, 1.5);
        TurbineMimicRenderer.AddCircle(c, cx + 12, cy, 3.0, cad.BgWell, sc, 1.5);
        TurbineMimicRenderer.AddLine(c, cx - 12, cy, closed ? cx + 12 : cx + 9, closed ? cy : cy - 12, sc, 2.2);
        TurbineMimicRenderer.AddText(c, cx, cy - 19, label, cad.CadInk, 8.6, bold: true, align: "middle");
        TurbineMimicRenderer.AddText(c, cx, cy + 16, closed ? "CLOSED" : "OPEN", cad.CadSub, 7.2, bold: true, align: "middle");
    }

    private static void DrawVerticalSwitch(Canvas c, TurbineMimicRenderer.CadBrushSet cad, double cx, double cy, bool closed, string label, string sub, Brush busCol)
    {
        var sc = closed ? cad.AccentAmber : busCol;
        TurbineMimicRenderer.AddCircle(c, cx, cy - 13, 3.2, cad.BgWell, sc, 1.5);
        TurbineMimicRenderer.AddCircle(c, cx, cy + 13, 3.2, cad.BgWell, sc, 1.5);
        TurbineMimicRenderer.AddLine(c, cx, cy - 13, closed ? cx : cx + 12, closed ? cy + 13 : cy + 8, sc, 2.2);
        TurbineMimicRenderer.AddText(c, cx + 18, cy - 2, label, cad.CadInk, 8.8, bold: true);
        TurbineMimicRenderer.AddText(c, cx + 18, cy + 10, sub, cad.CadSub, 7.2);
    }

    private static void DrawConvBlock(Canvas c, TurbineMimicRenderer.CadBrushSet cad, double x, double y, double w, double h, string topLbl, string midLbl, string botLbl, Brush stroke, bool isTrip)
    {
        var sc = isTrip ? cad.AccentDanger : stroke;
        TurbineMimicRenderer.AddRect(c, x, y, w, h, cad.CadBlockFill, sc, isTrip ? 2.0 : 1.5);
        TurbineMimicRenderer.AddLine(c, x, y + h, x + w, y, cad.BorderMinor, 1.0);
        TurbineMimicRenderer.AddText(c, x + w * 0.5, y + 14, topLbl, cad.CadInk, 7.6, bold: true, align: "middle");
        TurbineMimicRenderer.AddText(c, x + w * 0.5, y + h * 0.5 + 4, midLbl, cad.CadSub, 7.0, align: "middle");
        if (!string.IsNullOrEmpty(botLbl))
        {
            TurbineMimicRenderer.AddText(c, x + w * 0.5, y + h - 8, botLbl, isTrip ? cad.AccentDanger : cad.CadDim, 6.8, bold: true, align: "middle");
        }
    }

    private static void DrawGroundSymbol(Canvas c, double cx, double cy, Brush stroke)
    {
        TurbineMimicRenderer.AddLine(c, cx, cy, cx, cy + 12, stroke, 1.6);
        TurbineMimicRenderer.AddLine(c, cx - 10, cy + 12, cx + 10, cy + 12, stroke, 1.6);
        TurbineMimicRenderer.AddLine(c, cx - 6, cy + 17, cx + 6, cy + 17, stroke, 1.4);
        TurbineMimicRenderer.AddLine(c, cx - 3, cy + 22, cx + 3, cy + 22, stroke, 1.2);
    }

    private static TurbineMimicRenderer.CadBrushSet BuildCad(bool light) => light
        ? new(
            Freeze(0xFF, 0xFF, 0xFF), Freeze(0xF5, 0xF7, 0xF8), Freeze(0xC7, 0xCF, 0xD7),
            Freeze(0x85, 0x91, 0x9E), Freeze(0xBE, 0xC6, 0xCF), Freeze(0x15, 0x1A, 0x1F), Freeze(0x47, 0x53, 0x5E),
            Freeze(0x1C, 0x85, 0x91, 0x9E), Freeze(0x40, 0x85, 0x91, 0x9E),
            Freeze(0x1B, 0x24, 0x2D), Freeze(0x47, 0x53, 0x5E), Freeze(0x63, 0x70, 0x7C),
            Freeze(0xF1, 0xF4, 0xF7), Freeze(0xE7, 0xEB, 0xEF), Freeze(0x5B, 0x7D, 0x96), Freeze(0x85, 0x91, 0x9E), Freeze(0x4A, 0x5E, 0x70),
            Freeze(0x18, 0x5A, 0x87), Freeze(0x1E, 0x6B, 0x3E), Freeze(0xB8, 0x72, 0x0C), Freeze(0xF6, 0xEC, 0xD9),
            Freeze(0x6E, 0x7B, 0x88), Freeze(0xE3, 0xE7, 0xEB), Freeze(0xC9, 0x24, 0x2D), Freeze(0xF7, 0xDF, 0xE1))
        : new(
            Freeze(0x0E, 0x11, 0x14), Freeze(0x17, 0x1B, 0x20), Freeze(0x25, 0x2B, 0x33),
            Freeze(0x41, 0x4B, 0x56), Freeze(0x2C, 0x34, 0x3D), Freeze(0xD5, 0xDC, 0xE3), Freeze(0x94, 0xA1, 0xAE),
            Freeze(0x22, 0x41, 0x4B, 0x56), Freeze(0x52, 0x41, 0x4B, 0x56),
            Freeze(0xC8, 0xD2, 0xDC), Freeze(0x88, 0x96, 0xA4), Freeze(0x6C, 0x7A, 0x88),
            Freeze(0x15, 0x1A, 0x20), Freeze(0x1A, 0x20, 0x27), Freeze(0x4F, 0x6F, 0x87), Freeze(0x5A, 0x66, 0x73), Freeze(0x76, 0x8A, 0x9E),
            Freeze(0x58, 0xA4, 0xD6), Freeze(0x4E, 0xAD, 0x73), Freeze(0xE0, 0x9A, 0x2B), Freeze(0x2B, 0x21, 0x12),
            Freeze(0xA2, 0xAD, 0xB8), Freeze(0x22, 0x27, 0x2E), Freeze(0xCF, 0x34, 0x3C), Freeze(0x2D, 0x14, 0x17));

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private static DoubleCollection FreezeDash(params double[] values)
    {
        var dc = new DoubleCollection(values);
        dc.Freeze();
        return dc;
    }
}
