using System.Globalization;
using System.Windows.Controls;

namespace WindPark.UI.Rendering;

public sealed partial class TurbineMimicRenderer
{
    private static void RenderGeCypress(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        static double Cxp(double sx) => 252 + (sx - 318) * 1.30;
        static double Cyp(double sy) => 136 + (sy - 236) * 1.30;
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;
        const double twL = 379, twR = 457, cx = 418;

        DrawBladeStubs(c, m, cad, 292, 326, 58, 160, 248, 294);
        AddPolygon(c, FormattableString.Invariant($"{twL},258 {twR},258 {twR + 10},356 {twL - 10},356"), cad.CadShellFill, cad.CadInk, 1.6);
        AddPolyline(c, FormattableString.Invariant($"{twL - 8},338 {cx - 16},338 {cx - 10},331 {cx - 4},345 {cx + 2},338 {twR + 8},338"), cad.CadDim, 0.9);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 256, -23, 294, cx, 282, 34, 22);

        double mastX = Cxp(604);
        const double mastTopY = 58;
        double coolLeaderX, coolLeaderY;
        if (m.HasHighTempCooling)
        {
            AddRect(c, 530, 88, 108, 52, cad.CadBlockFill, cad.CadInk, 1.4);
            AddLine(c, 540, 102, 628, 102, cad.CadCool, 0.9);
            AddLine(c, 540, 114, 628, 114, cad.CadCool, 0.9);
            AddLine(c, 540, 126, 628, 126, cad.CadCool, 0.9);
            AddLine(c, 530, 118, 502, 144, cad.CadInk, 1.4);
            AddLine(c, mastX, 88, mastX, mastTopY, cad.CadInk, 1.2);
            coolLeaderX = 638;
            coolLeaderY = 108;
        }
        else
        {
            AddPath(c, FormattableString.Invariant($"M {Cxp(590):F1} {Cyp(245):F1} L {Cxp(590):F1} {Cyp(210):F1} L {Cxp(618):F1} {Cyp(206):F1} L {Cxp(618):F1} {Cyp(246):F1} Z"), cad.CadBlockFill, cad.CadInk, 1.45);
            AddLine(c, Cxp(598), Cyp(214), Cxp(598), Cyp(242), cad.CadCool, 0.8);
            AddLine(c, Cxp(608), Cyp(213), Cxp(608), Cyp(242), cad.CadCool, 0.8);
            AddLine(c, Cxp(590), Cyp(226), Cxp(572), Cyp(244), cad.CadInk, 1.4);
            AddLine(c, mastX, Cyp(206), mastX, mastTopY, cad.CadInk, 1.2);
            coolLeaderX = Cxp(618);
            coolLeaderY = Cyp(224);
        }
        DrawMastBeacon(c, m, cad, mastX, mastTopY);

        AddPath(c, FormattableString.Invariant($"M {Cxp(406):F1} {Cyp(238):F1} L {Cxp(418):F1} {Cyp(236):F1} L {Cxp(612):F1} {Cyp(246):F1} L {Cxp(612):F1} {Cyp(260):F1} L {Cxp(654):F1} {Cyp(260):F1} L {Cxp(654):F1} {Cyp(322):F1} L {Cxp(612):F1} {Cyp(322):F1} L {Cxp(612):F1} {Cyp(330):F1} L {Cxp(406):F1} {Cyp(330):F1} Z"),
            cad.CadShellFill, cad.CadInk, 1.95);
        AddPath(c, FormattableString.Invariant($"M {Cxp(406):F1} {Cyp(254):F1} L {Cxp(352):F1} {Cyp(258):F1} C {Cxp(328):F1} {Cyp(260):F1} {Cxp(318):F1} {Cyp(274):F1} {Cxp(318):F1} {Cyp(290):F1} C {Cxp(318):F1} {Cyp(308):F1} {Cxp(330):F1} {Cyp(322):F1} {Cxp(356):F1} {Cyp(324):F1} L {Cxp(406):F1} {Cyp(326):F1} Z"),
            cad.CadBlockFill, cad.CadInk, 1.8);
        AddCircle(c, Cxp(362), Cyp(290), 34, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.2, Dash42);
        if (m.PitchLocked)
        {
            AddLine(c, 286, 152, 338, 152, cad.AccentLoto, 2.2);
            AddLine(c, 286, 254, 338, 254, cad.AccentLoto, 2.2);
        }

        AddLine(c, Cxp(518), Cyp(241), Cxp(518), Cyp(330), cad.BorderMinor, 0.7);
        AddLine(c, Cxp(556), Cyp(243), Cxp(556), Cyp(330), cad.BorderMinor, 0.7);
        AddRect(c, 371, 178, 30, 20, null, cad.BorderMinor, 0.7, Dash32);
        AddRect(c, 371, 206, 30, 20, null, cad.BorderMinor, 0.7, Dash32);

        if (m.HasUltrasonicBat)
        {
            AddRect(c, 552, 258, 52, 14, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 578, 267.5, "BAT-US", cad.CadInk, 6.4, bold: true, align: "middle");
        }

        // Direct-drive internals
        AddRect(c, 374, 246, 254, 8, cad.CadBlockFill, cad.CadInk, 1.0);
        AddLine(c, 346, 198, 636, 198, cad.CadDim, 0.7, DashCenter);
        AddLine(c, 346, 191, 418, 191, shC, 2.0);
        AddLine(c, 346, 205, 418, 205, shC, 2.0);
        DrawHssOrRotorBrake(c, m, cad, 390, 174, 48, padH: 11, padW: 4.2);

        var genStroke = m.GeneratorFire ? cad.AccentDanger : cad.CadInk;
        AddRect(c, 418, 154, 96, 86, cad.CadBlockFill, genStroke, m.GeneratorFire ? 1.85 : 1.3);
        AddRect(c, 429, 165, 74, 64, cad.CadShellFill, m.GeneratorFire ? cad.AccentDanger : cad.CadSub, 1.0, Dash32);
        AddRect(c, 442, 176, 48, 42, cad.BgWell, cad.BorderMajor, 0.9);
        for (double pt = 436; pt <= 496; pt += 12)
        {
            AddLine(c, pt, 165, pt, 171, cad.CadDim, 0.85);
            AddLine(c, pt, 223, pt, 229, cad.CadDim, 0.85);
        }
        AddText(c, 466, 200.5, "RING GEN", m.GeneratorFire ? cad.AccentDanger : cad.CadInk, 7.4, bold: true, align: "middle");
        if (m.HasOilDebrisCms)
        {
            AddRect(c, 422, 238, 28, 9, cad.CadBlockFill, cad.CadInk, 0.85);
            AddText(c, 436, 245, "ODM", cad.CadInk, 5.5, bold: true, align: "middle");
        }

        AddLine(c, 514, 198, 530, 198, shC, 1.8);
        DrawConverterBlock(c, m, cad, 530, 168, 92, 60, labelSz: 7.0);
        DrawPlcNac(c, m, cad, 642, 178, 34, 60, textSz: 6.2);

        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 118, 120, 38, 144, 148, 258, 196),
            pitch: (24, 242, 128, 38, 152, 252, 286, 224),
            thirdCard: (344, 18, 114, 40, 392, 58, 392, 168), "ROTOR BRAKE", m.MechBrakeLabel, "Drivetrain & Bearings", false,
            fourthCard: (470, 18, 114, 40, 496, 58, 470, 154), "RING GEN", m.GeneratorTempText, false,
            coolingCard: (724, 52, 148, 40, 724, 72, coolLeaderX, coolLeaderY), m.HasHighTempCooling ? "HT COOLER" : "ROOF COOLER",
            sixthCard: (724, 134, 148, 40, 724, 156, 610, 174), "CONVERTER", m.ConverterLoadText, "Power & Aero", false, m.ConverterTrip,
            yawDrive: (176, 310, 134, 40, 310, 324, cx - 35, 298),
            yawBrake: (524, 310, 134, 40, 548, 310, twR + 6, 276));
    }

    private static void RenderGeHaliadeX(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;
        const double cx = 494, twL = 442, twR = 546;

        DrawBladeStubs(c, m, cad, 306, 338, 52, 142, 218, 268);
        DrawOffshoreFoundation(c, cad, twL, twR, cx, 256);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 254, -31, 292, cx + 2, 280, 40, 24);

        const double mastX = 472, mastTopY = 48;
        double coolLeaderX = 486, coolLeaderY = 86;
        if (m.HasHighTempCooling)
        {
            AddRect(c, 454, 72, 102, 36, cad.CadBlockFill, cad.CadInk, 1.35);
            AddLine(c, 464, 84, 546, 84, cad.CadCool, 0.9);
            AddLine(c, 464, 96, 546, 96, cad.CadCool, 0.9);
            AddLine(c, mastX, 72, mastX, mastTopY, cad.CadInk, 1.2);
            coolLeaderX = 556;
            coolLeaderY = 82;
        }
        else
        {
            AddRect(c, 458, 82, 28, 26, cad.CadBlockFill, cad.CadInk, 1.3);
            AddLine(c, 458, 92, 446, 106, cad.CadInk, 1.2);
            AddLine(c, 466, 86, 466, 104, cad.CadCool, 0.8);
            AddLine(c, 476, 86, 476, 104, cad.CadCool, 0.8);
            AddLine(c, mastX, 82, mastX, mastTopY, cad.CadInk, 1.2);
        }
        DrawMastBeacon(c, m, cad, mastX, mastTopY);

        // Full-length rooftop Heli-Hoist railing deck
        AddRect(c, 496, 104, 148, 20, null, cad.CadInk, 1.15);
        AddLine(c, 496, 111, 644, 111, cad.CadSub, 0.75);
        for (double rx = 514; rx < 644; rx += 18)
        {
            AddLine(c, rx, 104, rx, 124, cad.CadSub, 0.75);
        }
        AddText(c, m.HasHighTempCooling ? 598 : 570, 99, "HELI-HOIST DECK", cad.CadDim, 5.8, bold: true, align: "middle");

        // Compact tall marine machinery house
        AddPath(c, "M 444 108 L 490 108 L 492 124 L 646 124 C 658 124 660 134 660 148 C 660 160 652 164 646 164 L 646 254 L 444 254 Z", cad.CadShellFill, cad.CadInk, 2.0);
        AddRect(c, 526, 180, 22, 50, null, cad.BorderMinor, 0.7, Dash32);
        AddRect(c, 618, 178, 14, 24, null, cad.BorderMinor, 0.7, Dash32);
        AddRect(c, 618, 208, 14, 24, null, cad.BorderMinor, 0.7, Dash32);
        AddPath(c, "M 444 166 Q 486 166 518 252 L 456 252 Q 456 196 444 196 Z", cad.CadBlockFill, cad.CadSub, 1.0, opacity: 0.55);

        // Exposed external outer-rotor ribbed ring generator drum
        DrawShroudedOuterPmg(c, m, cad, shC, 374, 100, 72, 160, exposedRibs: true);

        AddPath(c, "M 374 140 L 314 146 C 288 150 278 164 278 180 C 278 196 288 210 314 214 L 374 220 Z", cad.CadBlockFill, cad.CadInk, 1.8);
        AddCircle(c, 322, 180, 28, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.15, Dash42);
        if (m.PitchLocked)
        {
            AddLine(c, 296, 146, 348, 146, cad.AccentLoto, 2.2);
            AddLine(c, 296, 214, 348, 214, cad.AccentLoto, 2.2);
        }

        DrawHssOrRotorBrake(c, m, cad, 366, 152, 56, padH: 11, padW: 4.2);
        if (m.HasOilDebrisCms)
        {
            AddRect(c, 368, 260, 26, 9, cad.CadBlockFill, cad.CadInk, 0.85);
            AddText(c, 381, 267, "ODM", cad.CadInk, 5.4, bold: true, align: "middle");
        }
        if (m.HasUltrasonicBat)
        {
            AddRect(c, 574, 254, 52, 14, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 600, 263.5, "BAT-US", cad.CadInk, 6.4, bold: true, align: "middle");
        }

        AddLine(c, 446, 178, 486, 178, shC, 1.8);
        DrawConverterBlock(c, m, cad, 486, 146, 100, 62, labelSz: 7.2);
        DrawPlcNac(c, m, cad, 602, 146, 32, 62, textSz: 6.0);

        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 118, 120, 38, 144, 148, 282, 178),
            pitch: (24, 236, 128, 38, 152, 246, 306, 206),
            thirdCard: (176, 18, 118, 40, 272, 58, 368, 146), "ROTOR BRAKE", m.MechBrakeLabel, "Drivetrain & Bearings", false,
            fourthCard: (342, 18, 118, 40, 406, 58, 406, 100), "RING GEN", m.GeneratorTempText, false,
            coolingCard: (578, 18, 144, 40, 604, 58, coolLeaderX, coolLeaderY), m.HasHighTempCooling ? "HT COOLER" : "ROOF COOLER",
            sixthCard: (724, 134, 148, 40, 724, 158, 578, 174), "CONVERTER", m.ConverterLoadText, "Power & Aero", false, m.ConverterTrip,
            yawDrive: (212, 310, 134, 40, 346, 326, cx - 42, 294),
            yawBrake: (574, 310, 134, 40, 598, 310, twR + 6, 276));
    }

    private static void RenderGeOnshoreGeared(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        static double Gxp(double sx) => 242 + (sx - 14) * 3.25;
        static double Gyp(double sy) => 136 + (sy - 232) * 3.25;
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;
        const double twL = 413, twR = 507, cx = 460;

        DrawBladeStubs(c, m, cad, 284, 318, 60, 158, 242, 288);
        AddPolygon(c, FormattableString.Invariant($"{twL},259 {twR},259 {twR + 10},356 {twL - 10},356"), cad.CadShellFill, cad.CadInk, 1.6);
        AddPolyline(c, FormattableString.Invariant($"{twL - 8},338 {cx - 16},338 {cx - 10},331 {cx - 4},345 {cx + 2},338 {twR + 8},338"), cad.CadDim, 0.9);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 257, -23, 291, cx + 2, 280, 40, 24);

        double mastBaseX = Gxp(129);
        double mastX = Gxp(132.5);
        double mastTopY = Gyp(212);
        double coolLeaderX = 576, coolLeaderY = 152;
        if (m.HasHighTempCooling)
        {
            AddRect(c, 508, 108, 98, 28, cad.CadBlockFill, cad.CadInk, 1.35);
            AddFanIcon(c, 532, 122, 7.5, cad.CadSub);
            AddFanIcon(c, 560, 122, 7.5, cad.CadSub);
            AddFanIcon(c, 586, 122, 7.5, cad.CadSub);
            AddLine(c, 508, 136, 502, 146, cad.CadSub, 0.9);
            AddLine(c, 606, 136, 610, 146, cad.CadSub, 0.9);
            coolLeaderX = 584;
            coolLeaderY = 108;
        }
        AddPolyline(c, FormattableString.Invariant($"{mastBaseX:F1},{Gyp(232):F1} {mastX:F1},{Gyp(227):F1} {mastX:F1},{mastTopY:F1}"), cad.CadInk, 1.2);
        AddLine(c, mastX - 7, mastTopY + 8, mastX + 7, mastTopY + 8, cad.CadSub, 0.95);
        DrawMastBeacon(c, m, cad, mastX, mastTopY);

        if (m.HasUltrasonicBat)
        {
            AddRect(c, 544, 249, 50, 16, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 569, 261.5, "BAT-US", cad.CadInk, 6.2, bold: true, align: "middle");
        }

        // Sleek duck-tail nacelle hull & low hatch
        AddPath(c, FormattableString.Invariant($"M {Gxp(48):F1} {Gyp(268):F1} L {Gxp(48):F1} {Gyp(236):F1} C {Gxp(48):F1} {Gyp(233):F1} {Gxp(50):F1} {Gyp(232):F1} {Gxp(54):F1} {Gyp(232):F1} L {Gxp(136):F1} {Gyp(232):F1} L {Gxp(145):F1} {Gyp(237):F1} L {Gxp(150):F1} {Gyp(245):F1} L {Gxp(154):F1} {Gyp(247):F1} L {Gxp(146):F1} {Gyp(248):F1} L {Gxp(143):F1} {Gyp(261):F1} C {Gxp(142):F1} {Gyp(264):F1} {Gxp(140):F1} {Gyp(265):F1} {Gxp(136):F1} {Gyp(266):F1} L {Gxp(96):F1} {Gyp(270):F1} L {Gxp(66):F1} {Gyp(270):F1} Z"),
            cad.CadShellFill, cad.CadInk, 1.95);
        AddPath(c, FormattableString.Invariant($"M {Gxp(65):F1} {Gyp(232):F1} L {Gxp(66):F1} {Gyp(229.5):F1} L {Gxp(89):F1} {Gyp(229.5):F1} L {Gxp(91):F1} {Gyp(232):F1}"), cad.CadBlockFill, cad.CadInk, 1.15);
        AddLine(c, Gxp(48), Gyp(241), Gxp(147), Gyp(241), cad.CadDim, 0.75, Dash53);
        AddLine(c, Gxp(48), Gyp(262), Gxp(141), Gyp(262), cad.BorderMinor, 0.65);

        AddPath(c, FormattableString.Invariant($"M {Gxp(48):F1} {Gyp(238):F1} L {Gxp(32):F1} {Gyp(238):F1} C {Gxp(20):F1} {Gyp(238):F1} {Gxp(14):F1} {Gyp(242):F1} {Gxp(14):F1} {Gyp(248):F1} C {Gxp(14):F1} {Gyp(255):F1} {Gxp(21):F1} {Gyp(262):F1} {Gxp(34):F1} {Gyp(265):F1} L {Gxp(48):F1} {Gyp(266):F1} Z"),
            cad.CadBlockFill, cad.CadInk, 1.8);
        AddCircle(c, 301, 200, 29, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.25, Dash42);
        if (m.PitchLocked)
        {
            AddLine(c, 262, 162, 336, 162, cad.AccentLoto, 2.2);
            AddLine(c, 262, 238, 336, 238, cad.AccentLoto, 2.2);
        }

        // Internals (GE 1.5sle Fig. 2 layout)
        AddRect(c, 366, 238, 272, 8, cad.CadBlockFill, cad.CadInk, 1.0);
        AddLine(c, 330, 201, 616, 201, cad.CadDim, 0.7, DashCenter);
        AddLine(c, 330, 195, 408, 195, shC, 1.75);
        AddLine(c, 330, 207, 408, 207, shC, 1.75);
        AddRect(c, 374, 180, 26, 46, cad.CadBlockFill, cad.CadInk, 1.15);
        AddLine(c, 377, 184, 397, 222, cad.CadSub, 0.85);
        AddLine(c, 397, 184, 377, 222, cad.CadSub, 0.85);
        DrawGearbox(c, m, cad, shC, 408, 174, 78, 52);
        // Compact internal oil cooler above gearbox
        AddRect(c, 416, 152, 46, 17, cad.CadShellFill, cad.CadInk, 1.0);
        foreach (double ox in new[] { 424.0, 434.0, 444.0, 454.0 })
        {
            AddLine(c, ox, 156, ox, 165, cad.CadCool, 0.85);
        }
        AddLine(c, 431, 169, 431, 174, cad.CadCool, 0.9);
        AddLine(c, 447, 169, 447, 174, cad.CadCool, 0.9);

        AddLine(c, 486, 198, 528, 198, shC, 1.4);
        AddLine(c, 486, 204, 528, 204, shC, 1.4);
        DrawHssOrRotorBrake(c, m, cad, 504, 180, 42);
        // Angled air-to-air heat exchanger above DFIG
        AddPath(c, "M 532 176 L 542 152 L 586 152 L 592 176 Z", cad.CadShellFill, cad.CadInk, 1.05);
        AddLine(c, 548, 159, 581, 159, cad.CadCool, 0.85);
        AddLine(c, 546, 166, 583, 166, cad.CadCool, 0.85);
        DrawGeneratorBlock(c, m, cad, 528, 176, 68, 50, isDfig: true);
        DrawPlcNac(c, m, cad, 615, 176, 25, 50, textSz: 5.5);
        // Rear ventilation duct exiting duck-tail beak
        AddPolyline(c, "642,178 660,178 666,184 642,184", cad.CadSub, 0.85);
        AddLine(c, 644, 189, 661, 189, cad.CadDim, 0.7, Dash32);
        AddLine(c, 644, 194, 658, 194, cad.CadDim, 0.7, Dash32);

        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 114, 118, 38, 142, 146, 244, 186),
            pitch: (24, 240, 128, 38, 152, 248, 280, 216),
            thirdCard: (354, 12, 110, 38, 422, 50, 474, 174), "GEARBOX", m.GearboxTempText, "Drivetrain & Bearings", m.GearboxTrip,
            fourthCard: (476, 12, 114, 38, 522, 50, 506, 176), "HSS BRAKE", m.MechBrakeLabel, true,
            coolingCard: (602, 12, 132, 38, 608, 50, coolLeaderX, coolLeaderY), m.HasHighTempCooling ? "HT AUX HOOD" : "FORCED AIR HX",
            sixthCard: (744, 206, 146, 40, 744, 226, 594, 214), "GENERATOR (DFIG)", m.GeneratorTempText, "Drivetrain & Bearings", m.GeneratorFire, false,
            yawDrive: (216, 310, 134, 40, 350, 324, cx - 35, 294),
            yawBrake: (558, 310, 134, 40, 584, 310, twR + 6, 276));
    }

    private static void RenderSgOffshoreDirectDrive(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;
        const double cx = 448, twL = 400, twR = 496;

        DrawBladeStubs(c, m, cad, 268, 302, 58, 148, 238, 280);
        DrawOffshoreFoundation(c, cad, twL, twR, cx, 252);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 250, -31, 288, cx + 2, 276, 40, 24);

        if (m.HasUltrasonicBat)
        {
            AddRect(c, 540, 246, 52, 18, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 566, 259.5, "BAT-US", cad.CadInk, 6.2, bold: true, align: "middle");
        }

        double coolLeaderX = 444, coolLeaderY = 108;
        AddPath(c, "M 396 135 L 468 86 L 476 86 L 476 140 Z", cad.CadBlockFill, cad.CadInk, 1.55);
        AddLine(c, 424, 128, 464, 100, cad.CadCool, 0.9);
        AddLine(c, 440, 128, 468, 109, cad.CadCool, 0.9);
        AddLine(c, 454, 130, 468, 121, cad.CadCool, 0.9);
        AddRect(c, 476, 102, 12, 7, cad.CadBlockFill, cad.CadInk, 0.95);

        AddRect(c, 476, 114, 198, 28, null, cad.CadInk, 1.15);
        AddLine(c, 476, 123, 674, 123, cad.CadSub, 0.75);
        AddLine(c, 476, 132, 674, 132, cad.CadSub, 0.75);
        for (double rx = 498; rx < 674; rx += 22)
        {
            AddLine(c, rx, 114, rx, 142, cad.CadSub, 0.75);
        }
        if (m.HasHighTempCooling)
        {
            AddRect(c, 478, 104, 88, 36, cad.CadBlockFill, cad.CadInk, 1.35);
            AddLine(c, 522, 104, 522, 140, cad.CadSub, 0.85);
            AddLine(c, 486, 114, 514, 114, cad.CadCool, 0.9);
            AddLine(c, 486, 124, 514, 124, cad.CadCool, 0.9);
            AddLine(c, 530, 114, 558, 114, cad.CadCool, 0.9);
            AddLine(c, 530, 124, 558, 124, cad.CadCool, 0.9);
            coolLeaderX = 518;
            coolLeaderY = 104;
        }
        AddLine(c, 588, 140, 588, 74, cad.CadInk, 1.2);
        DrawMastBeacon(c, m, cad, 588, 74);
        AddText(c, m.HasHighTempCooling ? 630 : 576, 108, "HELI-HOIST DECK", cad.CadDim, 5.7, bold: true, align: "middle");

        // Cylindrical barrel + rear dome
        AddPath(c, "M 392 134 L 408 134 L 476 140 L 668 142 C 682 142 692 162 692 197 C 692 232 680 252 664 252 L 392 252 Z", cad.CadShellFill, cad.CadInk, 2.0);
        AddLine(c, 476, 158, 678, 158, cad.CadDim, 0.75, Dash53);
        AddRect(c, 488, 180, 32, 34, null, cad.BorderMinor, 0.85, Dash32);
        AddPath(c, "M 396 174 Q 444 174 472 250 L 414 250 Q 414 202 396 202 Z", cad.CadBlockFill, cad.CadSub, 1.0, opacity: 0.55);

        DrawShroudedOuterPmg(c, m, cad, shC, 324, 134, 72, 118);

        // Blunt cylindrical hub fairing
        AddPath(c, "M 324 148 L 266 148 C 254 148 248 164 248 193 C 248 222 254 238 266 238 L 324 238 Z", cad.CadBlockFill, cad.CadInk, 1.85);
        AddCircle(c, 286, 193, 27, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.15, Dash42);
        if (m.PitchLocked)
        {
            AddLine(c, 262, 160, 310, 160, cad.AccentLoto, 2.2);
            AddLine(c, 262, 226, 310, 226, cad.AccentLoto, 2.2);
        }

        DrawHssOrRotorBrake(c, m, cad, 319, 164, 58, padH: 10.5);
        if (m.HasOilDebrisCms)
        {
            AddRect(c, 326, 252, 26, 9, cad.CadBlockFill, cad.CadInk, 0.85);
            AddText(c, 339, 259, "ODM", cad.CadInk, 5.5, bold: true, align: "middle");
        }

        AddLine(c, 396, 193, 486, 193, shC, 1.75);
        DrawConverterBlock(c, m, cad, 486, 168, 106, 58, labelSz: 7.2);
        DrawPlcNac(c, m, cad, 610, 168, 34, 58, textSz: 6.0);

        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 118, 120, 38, 144, 148, 248, 186),
            pitch: (24, 236, 128, 38, 152, 246, 274, 212),
            thirdCard: (194, 12, 118, 38, 278, 50, 321, 158), "ROTOR BRAKE", m.MechBrakeLabel, "Drivetrain & Bearings", false,
            fourthCard: (324, 12, 118, 38, 382, 50, 366, 134), "RING GEN", m.GeneratorTempText, false,
            coolingCard: (454, 12, 130, 38, 492, 50, coolLeaderX, coolLeaderY), m.HasHighTempCooling ? "HT CHILLER" : "DORSAL FIN",
            sixthCard: (744, 148, 148, 40, 744, 168, 592, 186), "CONVERTER", m.ConverterLoadText, "Power & Aero", false, m.ConverterTrip,
            yawDrive: (206, 310, 134, 40, 340, 326, cx - 42, 290),
            yawBrake: (544, 310, 134, 40, 568, 310, twR + 6, 272));
    }

    private static void RenderSgOnshore4x(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;
        const double cx = 382, twL = 342, twR = 422;

        DrawBladeStubs(c, m, cad, 276, 310, 58, 154, 234, 280);
        AddPolygon(c, FormattableString.Invariant($"{twL},252 {twR},252 {twR + 10},356 {twL - 10},356"), cad.CadShellFill, cad.CadInk, 1.6);
        AddPolyline(c, FormattableString.Invariant($"{twL - 8},338 {cx - 16},338 {cx - 10},331 {cx - 4},345 {cx + 2},338 {twR + 8},338"), cad.CadDim, 0.9);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 250, -26, 288, cx + 2, 278, 34, 22);

        if (m.HasUltrasonicBat)
        {
            AddRect(c, 568, 246, 52, 18, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 594, 259.5, "BAT-US", cad.CadInk, 6.2, bold: true, align: "middle");
        }

        // Signature under-slung AUX / CONV belly pod (31px east of released caliper)
        AddRect(c, 468, 250, 80, 44, cad.CadBlockFill, cad.CadInk, 1.6);
        AddLine(c, 476, 258, 540, 258, cad.CadDim, 0.75, Dash32);
        AddLine(c, 488, 252, 488, 294, cad.BorderMinor, 0.7);
        AddText(c, 514, 276, "AUX / CONV", cad.CadSub, 6.2, bold: true, align: "middle");

        double mastX, coolLeaderX, coolLeaderY;
        if (m.HasHighTempCooling)
        {
            AddPath(c, "M 526 140 L 534 90 L 622 90 L 622 140 Z", cad.CadBlockFill, cad.CadInk, 1.45);
            AddLine(c, 576, 90, 576, 140, cad.CadInk, 1.05);
            foreach (double y in new[] { 102.0, 114.0, 126.0 })
            {
                AddLine(c, 540, y, 568, y, cad.CadCool, 0.9);
                AddLine(c, 584, y, 614, y, cad.CadCool, 0.9);
            }
            AddRect(c, 622, 116, 26, 24, null, cad.CadSub, 0.95);
            AddLine(c, 622, 128, 648, 128, cad.CadSub, 0.7);
            mastX = 636;
            coolLeaderX = 576;
            coolLeaderY = 90;
        }
        else
        {
            AddPath(c, "M 532 140 L 552 98 L 610 98 L 610 140 Z", cad.CadBlockFill, cad.CadInk, 1.45);
            AddLine(c, 554, 110, 604, 110, cad.CadCool, 0.9);
            AddLine(c, 548, 120, 604, 120, cad.CadCool, 0.9);
            AddLine(c, 542, 130, 604, 130, cad.CadCool, 0.9);
            mastX = 618;
            coolLeaderX = 578;
            coolLeaderY = 98;
        }
        AddLine(c, mastX, 140, mastX, 70, cad.CadInk, 1.2);
        DrawMastBeacon(c, m, cad, mastX, 70);

        AddPath(c, "M 322 140 L 648 140 L 652 150 L 684 150 L 684 244 L 652 252 L 322 252 Z", cad.CadShellFill, cad.CadInk, 1.95);
        AddLine(c, 322, 160, 682, 160, cad.CadDim, 0.75, Dash63);
        AddLine(c, 322, 232, 682, 232, cad.BorderMinor, 0.7);
        AddPolyline(c, "624,252 632,257 664,257 676,246", cad.CadSub, 1.0);

        AddPath(c, "M 322 152 L 290 152 C 266 152 256 170 256 194 C 256 218 266 238 290 238 L 322 238 Z", cad.CadBlockFill, cad.CadInk, 1.85);
        AddCircle(c, 290, 194, 26, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.15, Dash42);
        if (m.PitchLocked)
        {
            AddLine(c, 266, 162, 314, 162, cad.AccentLoto, 2.2);
            AddLine(c, 266, 226, 314, 226, cad.AccentLoto, 2.2);
        }

        // Internals
        AddRect(c, 334, 236, 308, 8, cad.CadBlockFill, cad.CadInk, 1.0);
        AddLine(c, 316, 194, 618, 194, cad.CadDim, 0.7, DashCenter);
        AddLine(c, 316, 188, 356, 188, shC, 1.75);
        AddLine(c, 316, 200, 356, 200, shC, 1.75);
        AddRect(c, 328, 174, 24, 44, cad.CadBlockFill, cad.CadInk, 1.15);
        AddLine(c, 331, 178, 349, 214, cad.CadSub, 0.85);
        AddLine(c, 349, 178, 331, 214, cad.CadSub, 0.85);
        DrawGearbox(c, m, cad, shC, 356, 168, 74, 52);
        AddLine(c, 430, 191, 468, 191, shC, 1.4);
        AddLine(c, 430, 197, 468, 197, shC, 1.4);
        DrawHssOrRotorBrake(c, m, cad, 446, 174, 40);
        DrawGeneratorBlock(c, m, cad, 468, 168, 66, 52, isDfig: false);
        DrawConverterBlock(c, m, cad, 544, 170, 58, 48, labelSz: 6.2);
        AddPolyline(c, "558,218 558,236 524,236 524,250", shC, 1.15, null, Dash32);
        AddPolyline(c, "566,218 566,240 532,240 532,250", shC, 1.15, null, Dash32);
        DrawPlcNac(c, m, cad, 618, 168, 28, 52, textSz: 5.6);

        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 118, 120, 38, 144, 148, 256, 188),
            pitch: (24, 236, 128, 38, 152, 246, 280, 212),
            thirdCard: (318, 12, 110, 38, 380, 50, 392, 168), "GEARBOX", m.GearboxTempText, "Drivetrain & Bearings", m.GearboxTrip,
            fourthCard: (438, 12, 112, 38, 480, 50, 448, 170), "HSS BRAKE", m.MechBrakeLabel, true,
            coolingCard: (560, 12, 138, 38, 584, 50, coolLeaderX, coolLeaderY), m.HasHighTempCooling ? "HT V-RADIATOR" : "DESERT RADIATOR",
            sixthCard: (744, 206, 148, 40, 744, 226, 534, 212), "GENERATOR (PMG)", m.GeneratorTempText, "Drivetrain & Bearings", m.GeneratorFire, false,
            yawDrive: (176, 310, 134, 40, 310, 326, cx - 38, 290),
            yawBrake: (436, 310, 130, 40, 446, 310, twR + 9, 276));
    }
}
