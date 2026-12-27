using System.Globalization;
using System.Windows.Controls;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;

namespace WindPark.UI.Rendering;

public sealed partial class TurbineMimicRenderer
{
    private static void RenderVestas4Mw(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        static double Txp(double sx) => 112 + (sx - 160) * 0.49;
        static double Typ(double sy) => 155 + (sy - 386) * 0.49;
        const double dx = 110;
        bool isDfig = m.Archetype == DrivetrainArchetype.GEARED_DFIG;
        bool hasSail = m.HasHighTempCooling || m.CoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER;
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;

        const double cx = 344 + dx;
        const double twL = 298 + dx;
        const double twR = 390 + dx;

        DrawBladeStubs(c, m, cad, 190 + dx, 220 + dx, 68, 138, 238, 286);

        // Tower
        AddPolygon(c, FormattableString.Invariant($"{twL},262 {twR},262 {twR + 10},356 {twL - 10},356"), cad.CadShellFill, cad.CadInk, 1.6);
        AddPolyline(c, FormattableString.Invariant($"{twL - 8},338 {cx - 16},338 {cx - 10},331 {cx - 4},345 {cx + 2},338 {twR + 8},338"), cad.CadDim, 0.9);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 260, -25, 294, cx + 2, 282, 44, 24);

        // Roof cooling & mast
        double mastTopX = Txp(948) + dx;
        double mastTopY;
        double coolLeaderX;
        double coolLeaderY;
        if (hasSail)
        {
            if (m.HasHighTempCooling)
            {
                AddPath(c, FormattableString.Invariant($"M {Txp(926):F1} {Typ(226):F1} L {Txp(760):F1} {Typ(386):F1} L {Txp(798):F1} {Typ(444):F1} L {Txp(968):F1} {Typ(444):F1} L {Txp(968):F1} {Typ(386):F1} Z"), cad.CadBlockFill, cad.CadInk, 1.3, dx: dx);
                DrawLineOn(c, Txp(768), Typ(386), Txp(926), Typ(386), cad.CadSub, 0.85, Dash42, dx);
            }
            AddPath(c, FormattableString.Invariant($"M {Txp(926):F1} {Typ(386):F1} L {Txp(926):F1} {Typ(234):F1} L {Txp(940):F1} {Typ(222):F1} L {Txp(976):F1} {Typ(222):F1} L {Txp(982):F1} {Typ(234):F1} L {Txp(982):F1} {Typ(386):F1} Z"), cad.CadBlockFill, cad.CadInk, 1.5, dx: dx);
            DrawLineOn(c, Txp(936), Typ(250), Txp(936), Typ(368), cad.CadCool, 0.75, dx: dx);
            DrawLineOn(c, Txp(952), Typ(250), Txp(952), Typ(368), cad.CadCool, 0.75, dx: dx);
            DrawLineOn(c, Txp(968), Typ(250), Txp(968), Typ(368), cad.CadCool, 0.75, dx: dx);
            DrawLineOn(c, Txp(982), Typ(344), Txp(1018), Typ(386), cad.CadInk, 1.6, dx: dx);
            mastTopY = Typ(132);
            AddLine(c, mastTopX, Typ(222), mastTopX, mastTopY, cad.CadInk, 1.2);
            DrawLineOn(c, Txp(958), Typ(222), Txp(964), Typ(184), cad.CadSub, 1.0, dx: dx);
            coolLeaderX = 515 + dx;
            coolLeaderY = 92;
        }
        else
        {
            AddRect(c, 468 + dx, 139, 68, 16, cad.CadBlockFill, cad.CadInk, 1.2);
            AddFanIcon(c, 486 + dx, 147, 5, cad.CadSub);
            AddFanIcon(c, 506 + dx, 147, 5, cad.CadSub);
            mastTopY = 108;
            AddLine(c, mastTopX, 139, mastTopX, mastTopY, cad.CadInk, 1.2);
            coolLeaderX = 528 + dx;
            coolLeaderY = 139;
        }
        DrawMastBeacon(c, m, cad, mastTopX, mastTopY);

        // Nacelle outer hull
        AddPath(c, FormattableString.Invariant($"M {Txp(462):F1} {Typ(386):F1} L {Txp(1122):F1} {Typ(386):F1} C {Txp(1138):F1} {Typ(386):F1} {Txp(1146):F1} {Typ(396):F1} {Txp(1152):F1} {Typ(418):F1} C {Txp(1160):F1} {Typ(448):F1} {Txp(1168):F1} {Typ(482):F1} {Txp(1168):F1} {Typ(504):F1} C {Txp(1168):F1} {Typ(538):F1} {Txp(1154):F1} {Typ(574):F1} {Txp(1136):F1} {Typ(594):F1} L {Txp(1118):F1} {Typ(608):F1} L {Txp(436):F1} {Typ(608):F1} Z"),
            cad.CadShellFill, cad.CadInk, 1.95, dx: dx);

        // Bulbous egg spinner
        AddPath(c, FormattableString.Invariant($"M {Txp(462):F1} {Typ(386):F1} C {Txp(430):F1} {Typ(356):F1} {Txp(396):F1} {Typ(340):F1} {Txp(348):F1} {Typ(340):F1} C {Txp(288):F1} {Typ(340):F1} {Txp(220):F1} {Typ(374):F1} {Txp(182):F1} {Typ(416):F1} C {Txp(166):F1} {Typ(434):F1} {Txp(159):F1} {Typ(446):F1} {Txp(159):F1} {Typ(462):F1} C {Txp(159):F1} {Typ(480):F1} {Txp(168):F1} {Typ(498):F1} {Txp(186):F1} {Typ(520):F1} C {Txp(216):F1} {Typ(554):F1} {Txp(268):F1} {Typ(584):F1} {Txp(328):F1} {Typ(598):F1} L {Txp(404):F1} {Typ(616):F1} L {Txp(436):F1} {Typ(608):F1} Z"),
            cad.CadBlockFill, cad.CadInk, 1.8, dx: dx);

        DrawLineOn(c, Txp(454), Typ(438), Txp(1156), Typ(438), cad.CadDim, 0.9, Dash63, dx);
        if (hasSail)
        {
            AddRect(c, Txp(924) + dx, Typ(386), 44 * 0.49, 52 * 0.49, cad.CadBlockFill, cad.CadInk, 1.1);
        }
        foreach (double sx in new[] { 548.0, 704.0, 816.0, 1086.0 })
        {
            DrawLineOn(c, Txp(sx), Typ(438), Txp(sx), Typ(608), cad.BorderMinor, 0.6, dx: dx);
        }
        AddCircle(c, Txp(352) + dx, Typ(414), 70 * 0.49, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.25, Dash42);
        if (m.PitchLocked)
        {
            DrawLineOn(c, 172, Typ(346), 240, Typ(346), cad.AccentLoto, 2.2, dx: dx);
            DrawLineOn(c, 172, Typ(482), 240, Typ(482), cad.AccentLoto, 2.2, dx: dx);
        }

        if (m.HasUltrasonicBat)
        {
            AddRect(c, 486 + dx, 263.8, 52, 14, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 512 + dx, 273.5, "BAT-US", cad.CadInk, 6.4, bold: true, align: "middle");
        }

        // Internals
        AddRect(c, 262 + dx, 250, 316, 9, cad.CadBlockFill, cad.CadInk, 1.0);
        DrawLineOn(c, 238, 214, 540, 214, cad.CadDim, 0.7, DashCenter, dx);
        DrawLineOn(c, 238, 209, 294, 209, shC, 1.7, dx: dx);
        DrawLineOn(c, 238, 219, 294, 219, shC, 1.7, dx: dx);
        AddRect(c, 264 + dx, 192, 26, 46, cad.CadBlockFill, cad.CadInk, 1.15);
        DrawLineOn(c, 267, 196, 287, 234, cad.CadSub, 0.85, dx: dx);
        DrawLineOn(c, 287, 196, 267, 234, cad.CadSub, 0.85, dx: dx);
        DrawGearbox(c, m, cad, shC, 294 + dx, 186, 84, 54);
        DrawLineOn(c, 378, 211, 424, 211, shC, 1.4, dx: dx);
        DrawLineOn(c, 378, 217, 424, 217, shC, 1.4, dx: dx);
        DrawHssOrRotorBrake(c, m, cad, 398 + dx, 192, 44, padH: 10);
        DrawGeneratorBlock(c, m, cad, 424 + dx, 186, 86, 54, isDfig, labelSz: 8.2);
        DrawPlcNac(c, m, cad, 538 + dx, 188, 28, 52, textSz: 5.8);

        string coolShort = m.HasHighTempCooling ? "HT COOLERTOP" : (hasSail ? "COOLERTOP" : "FORCED AIR");
        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 114, 118, 38, 142, 146, 134 + dx, 174),
            pitch: (24, 240, 128, 38, 152, 248, 182 + dx, 204),
            thirdCard: (342, 18, 110, 40, 408, 58, 330 + dx, 186), "GEARBOX", m.GearboxTempText, "Drivetrain & Bearings", m.GearboxTrip,
            fourthCard: (464, 18, 114, 40, 510, 58, 400 + dx, 188), "HSS BRAKE", m.MechBrakeLabel, true,
            coolingCard: (744, 54, 146, 40, 744, 74, coolLeaderX, coolLeaderY), coolShort,
            sixthCard: (744, 136, 146, 40, 744, 158, 502 + dx, 198), isDfig ? "GENERATOR (DFIG)" : "GENERATOR (PMG)", m.GeneratorTempText, "Drivetrain & Bearings", m.GeneratorFire, false,
            yawDrive: (212, 310, 134, 40, 346, 324, cx - 37, 298),
            yawBrake: (554, 310, 134, 40, 580, 310, twR + 6, 282));
    }

    private static void RenderVestasEnventus(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;
        const double cx = 396, twL = 354, twR = 438;

        DrawBladeStubs(c, m, cad, 276, 310, 58, 152, 236, 280);
        AddPolygon(c, FormattableString.Invariant($"{twL},250 {twR},250 {twR + 10},356 {twL - 10},356"), cad.CadShellFill, cad.CadInk, 1.6);
        AddPolyline(c, FormattableString.Invariant($"{twL - 8},338 {cx - 16},338 {cx - 10},331 {cx - 4},345 {cx + 2},338 {twR + 8},338"), cad.CadDim, 0.9);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 248, -28, 286, cx + 2, 276, 36, 22);

        if (m.HasUltrasonicBat)
        {
            AddRect(c, 570, 244, 52, 18, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 596, 257.5, "BAT-US", cad.CadInk, 6.2, bold: true, align: "middle");
        }

        double mastX, coolLeaderX;
        if (m.HasHighTempCooling)
        {
            AddLine(c, 602, 92, 550, 142, cad.CadInk, 1.55);
            AddLine(c, 602, 102, 562, 142, cad.CadSub, 1.0);
            AddLine(c, 590, 104, 594, 110, cad.CadSub, 0.8);
            AddLine(c, 578, 116, 582, 122, cad.CadSub, 0.8);
            AddLine(c, 566, 128, 570, 134, cad.CadSub, 0.8);
            AddRect(c, 602, 82, 56, 60, cad.CadBlockFill, cad.CadInk, 1.5);
            AddLine(c, 630, 82, 630, 142, cad.CadInk, 1.0);
            AddLine(c, 611, 90, 611, 134, cad.CadCool, 0.85);
            AddLine(c, 620, 90, 620, 134, cad.CadCool, 0.85);
            AddLine(c, 639, 90, 639, 134, cad.CadCool, 0.85);
            AddLine(c, 648, 90, 648, 134, cad.CadCool, 0.85);
            mastX = 630;
            coolLeaderX = 658;
        }
        else
        {
            AddLine(c, 628, 92, 574, 142, cad.CadInk, 1.55);
            AddLine(c, 628, 102, 586, 142, cad.CadSub, 1.0);
            AddLine(c, 616, 103, 620, 110, cad.CadSub, 0.8);
            AddLine(c, 604, 115, 608, 122, cad.CadSub, 0.8);
            AddLine(c, 592, 127, 596, 134, cad.CadSub, 0.8);
            AddRect(c, 628, 84, 24, 58, cad.CadBlockFill, cad.CadInk, 1.5);
            AddLine(c, 636, 92, 636, 134, cad.CadCool, 0.85);
            AddLine(c, 644, 92, 644, 134, cad.CadCool, 0.85);
            mastX = 640;
            coolLeaderX = 652;
        }
        AddLine(c, mastX, m.HasHighTempCooling ? 82 : 84, mastX, 66, cad.CadInk, 1.2);
        DrawMastBeacon(c, m, cad, mastX, 66);

        // Forward main-bearing dome collar + ISO-container nacelle
        AddPath(c, "M 326 144 C 326 132 336 128 348 128 L 368 128 C 378 128 384 134 384 142 Z", cad.CadBlockFill, cad.CadInk, 1.45);
        AddLine(c, 342, 134, 370, 134, cad.CadSub, 0.8);
        AddRect(c, 336, 142, 352, 108, cad.CadShellFill, cad.CadInk, 2.0);
        AddLine(c, 336, 160, 688, 160, cad.CadDim, 0.8);
        AddLine(c, 336, 240, 688, 240, cad.CadDim, 0.8);
        for (double rx = 346; rx < 680; rx += 10)
        {
            AddLine(c, rx, 143, rx, 159, cad.BorderMinor, 0.65);
            AddLine(c, rx, 241, rx, 249, cad.BorderMinor, 0.6);
        }
        AddRect(c, 336, 142, 6, 6, cad.CadBlockFill, cad.CadInk, 0.9);
        AddRect(c, 682, 142, 6, 6, cad.CadBlockFill, cad.CadInk, 0.9);
        AddRect(c, 336, 244, 6, 6, cad.CadBlockFill, cad.CadInk, 0.9);
        AddRect(c, 682, 244, 6, 6, cad.CadBlockFill, cad.CadInk, 0.9);

        AddPath(c, "M 336 148 L 298 148 C 270 148 252 168 252 194 C 252 222 270 244 298 244 L 336 244 Z", cad.CadBlockFill, cad.CadInk, 1.85);
        AddCircle(c, 292, 194, 27, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.15, Dash42);
        if (m.PitchLocked)
        {
            AddLine(c, 268, 161, 316, 161, cad.AccentLoto, 2.2);
            AddLine(c, 268, 227, 316, 227, cad.AccentLoto, 2.2);
        }

        // Internals
        AddRect(c, 346, 232, 330, 8, cad.CadBlockFill, cad.CadInk, 1.0);
        AddLine(c, 320, 194, 642, 194, cad.CadDim, 0.7, DashCenter);
        AddLine(c, 320, 188, 366, 188, shC, 1.75);
        AddLine(c, 320, 200, 366, 200, shC, 1.75);
        AddRect(c, 340, 174, 24, 44, cad.CadBlockFill, cad.CadInk, 1.15);
        AddLine(c, 343, 178, 361, 214, cad.CadSub, 0.85);
        AddLine(c, 361, 178, 343, 214, cad.CadSub, 0.85);
        DrawGearbox(c, m, cad, shC, 366, 168, 74, 52);
        AddLine(c, 440, 191, 476, 191, shC, 1.4);
        AddLine(c, 440, 197, 476, 197, shC, 1.4);
        DrawHssOrRotorBrake(c, m, cad, 456, 174, 40);
        DrawGeneratorBlock(c, m, cad, 476, 168, 64, 52, isDfig: false);
        DrawConverterBlock(c, m, cad, 550, 170, 78, 48, labelSz: 6.4);
        DrawPlcNac(c, m, cad, 642, 168, 30, 52, textSz: 5.7);

        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 118, 120, 38, 144, 148, 252, 188),
            pitch: (24, 236, 128, 38, 152, 246, 282, 212),
            thirdCard: (324, 12, 110, 38, 386, 50, 402, 168), "GEARBOX", m.GearboxTempText, "Drivetrain & Bearings", m.GearboxTrip,
            fourthCard: (444, 12, 112, 38, 486, 50, 458, 170), "HSS BRAKE", m.MechBrakeLabel, true,
            coolingCard: (744, 88, 148, 40, 744, 108, coolLeaderX, 108), m.HasHighTempCooling ? "HT COOLERTOP" : "COOLERTOP",
            sixthCard: (744, 206, 148, 40, 744, 226, 538, 214), "GENERATOR (PMG)", m.GeneratorTempText, "Drivetrain & Bearings", m.GeneratorFire, false,
            yawDrive: (188, 310, 134, 40, 322, 326, cx - 40, 288),
            yawBrake: (538, 310, 134, 40, 562, 310, twR + 9, 274));
    }

    private static void RenderVestasV52(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        static double Vxp(double sx) => 273 + (sx - 194) * 0.49;
        static double Vyp(double sy) => 132 + (sy - 124) * 0.49;
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;
        const double twL = 427, twR = 511, cx = 469;

        DrawBladeStubs(c, m, cad, 320, 352, 64, 150, 230, 276);
        AddPolygon(c, FormattableString.Invariant($"{twL},255 {twR},255 {twR + 10},356 {twL - 10},356"), cad.CadShellFill, cad.CadInk, 1.6);
        AddPolyline(c, FormattableString.Invariant($"{twL - 8},338 {cx - 16},338 {cx - 10},331 {cx - 4},345 {cx + 2},338 {twR + 8},338"), cad.CadDim, 0.9);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 253, -26, 291, cx + 2, 278, 36, 22);

        if (m.HasUltrasonicBat)
        {
            AddRect(c, 554, 242, 52, 18, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 580, 255.5, "BAT-US", cad.CadInk, 6.2, bold: true, align: "middle");
        }

        double coolLeaderX = 656, coolLeaderY = 166;
        if (m.HasHighTempCooling)
        {
            AddPath(c, "M 512 146 L 516 124 L 584 134 L 584 156 Z", cad.CadBlockFill, cad.CadInk, 1.35);
            AddFanIcon(c, 536, 139, 6.5, cad.CadSub);
            AddFanIcon(c, 562, 143, 6.5, cad.CadSub);
            coolLeaderX = 584;
            coolLeaderY = 140;
        }

        AddPolyline(c, FormattableString.Invariant($"{Vxp(424):F1},{Vyp(132):F1} {Vxp(474):F1},{Vyp(118):F1} {Vxp(518):F1},{Vyp(118):F1} {Vxp(946):F1},{Vyp(188):F1}"), cad.CadSub, 1.0);
        for (double px = 450; px <= 930; px += 60)
        {
            double pyTop = px <= 518 ? 118 : 118 + (px - 518) * (188 - 118) / (946 - 518);
            AddLine(c, Vxp(px), Vyp(pyTop), Vxp(px), Vyp(pyTop + 10), cad.CadDim, 0.75);
        }

        double mx = Vxp(948);
        double mBaseY = Vyp(192);
        double mTopY = Vyp(96);
        AddLine(c, mx, mBaseY, mx, mTopY, cad.CadInk, 1.2);
        AddLine(c, mx, Vyp(158), Vxp(880), Vyp(184), cad.CadSub, 1.05);
        if (m.HasRadarAviationStrobe)
        {
            DrawMastBeacon(c, m, cad, mx, mTopY);
        }
        else
        {
            AddEllipse(c, mx, Vyp(122), 5.5, 12.5, null, cad.CadInk, 1.05);
            AddText(c, mx + 9, Vyp(114), "OBS / ANEM", cad.CadDim, 6.0);
        }

        AddPath(c, FormattableString.Invariant($"M {Vxp(392):F1} {Vyp(344):F1} L {Vxp(392):F1} {Vyp(152):F1} C {Vxp(394):F1} {Vyp(142):F1} {Vxp(404):F1} {Vyp(136):F1} {Vxp(420):F1} {Vyp(134):F1} L {Vxp(474):F1} {Vyp(124):F1} L {Vxp(516):F1} {Vyp(124):F1} L {Vxp(982):F1} {Vyp(198):F1} C {Vxp(992):F1} {Vyp(200):F1} {Vxp(998):F1} {Vyp(210):F1} {Vxp(998):F1} {Vyp(224):F1} L {Vxp(994):F1} {Vyp(342):F1} C {Vxp(992):F1} {Vyp(352):F1} {Vxp(984):F1} {Vyp(358):F1} {Vxp(972):F1} {Vyp(358):F1} L {Vxp(504):F1} {Vyp(376):F1} C {Vxp(468):F1} {Vyp(376):F1} {Vxp(428):F1} {Vyp(364):F1} {Vxp(392):F1} {Vyp(344):F1} Z"),
            cad.CadShellFill, cad.CadInk, 1.95);
        AddCircle(c, Vxp(972), Vyp(322), 6.8, cad.BgWell, cad.CadSub, 1.0);
        AddLine(c, Vxp(972) - 5, Vyp(322), Vxp(972) + 5, Vyp(322), cad.CadDim, 0.7);
        AddLine(c, Vxp(396), Vyp(312), Vxp(992), Vyp(302), cad.BorderMinor, 0.65);

        AddPath(c, FormattableString.Invariant($"M {Vxp(390):F1} {Vyp(152):F1} L {Vxp(314):F1} {Vyp(146):F1} C {Vxp(242):F1} {Vyp(150):F1} {Vxp(194):F1} {Vyp(182):F1} {Vxp(194):F1} {Vyp(214):F1} C {Vxp(194):F1} {Vyp(252):F1} {Vxp(238):F1} {Vyp(292):F1} {Vxp(314):F1} {Vyp(310):F1} L {Vxp(390):F1} {Vyp(310):F1} Z"),
            cad.CadBlockFill, cad.CadInk, 1.85);
        AddCircle(c, 336, 198, 25, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.15, Dash42);
        if (m.PitchLocked)
        {
            AddLine(c, 314, 166, 358, 166, cad.AccentLoto, 2.2);
            AddLine(c, 314, 230, 358, 230, cad.AccentLoto, 2.2);
        }

        // Internals
        AddRect(c, 386, 236, 260, 7, cad.CadBlockFill, cad.CadInk, 1.0);
        AddLine(c, 360, 198, 608, 198, cad.CadDim, 0.7, DashCenter);
        AddLine(c, 360, 192, 408, 192, shC, 1.7);
        AddLine(c, 360, 204, 408, 204, shC, 1.7);
        AddRect(c, 378, 178, 24, 42, cad.CadBlockFill, cad.CadInk, 1.15);
        AddLine(c, 381, 182, 399, 216, cad.CadSub, 0.85);
        AddLine(c, 399, 182, 381, 216, cad.CadSub, 0.85);
        DrawGearbox(c, m, cad, shC, 408, 172, 72, 52);
        AddLine(c, 480, 195, 514, 195, shC, 1.4);
        AddLine(c, 480, 201, 514, 201, shC, 1.4);
        DrawHssOrRotorBrake(c, m, cad, 495, 178, 40);
        DrawGeneratorBlock(c, m, cad, 514, 176, 60, 46, isDfig: true, labelSz: 7.6);
        DrawPlcNac(c, m, cad, 595, 178, 26, 46, textSz: 5.5);

        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 118, 120, 38, 144, 148, 273, 180),
            pitch: (24, 236, 128, 38, 152, 246, 322, 212),
            thirdCard: (344, 12, 110, 38, 408, 50, 444, 172), "GEARBOX", m.GearboxTempText, "Drivetrain & Bearings", m.GearboxTrip,
            fourthCard: (464, 12, 112, 38, 508, 50, 497, 174), "HSS BRAKE", m.MechBrakeLabel, true,
            coolingCard: (744, 124, 148, 40, 744, 144, coolLeaderX, coolLeaderY), m.HasHighTempCooling ? "HT AUX HOOD" : "PASSIVE VENT",
            sixthCard: (744, 212, 148, 40, 744, 232, 574, 214), "GENERATOR (DFIG)", m.GeneratorTempText, "Drivetrain & Bearings", m.GeneratorFire, false,
            yawDrive: (216, 310, 134, 40, 350, 326, cx - 38, 292),
            yawBrake: (558, 310, 134, 40, 584, 310, twR + 9, 276));
    }

    private static void RenderVestasV164(Canvas c, TurbineMimicModel m, CadBrushSet cad, bool showCards, Action<string>? onTab)
    {
        var shC = m.GridConnected ? cad.CadInk : cad.CadDeenergized;
        const double cx = 429, twL = 382, twR = 476;

        DrawBladeStubs(c, m, cad, 272, 306, 58, 148, 238, 280);
        DrawOffshoreFoundation(c, cad, twL, twR, cx, 252);
        DrawYawDriveAndCalipers(c, m, cad, twL, twR, cx, 250, -31, 288, cx + 2, 276, 40, 24);

        if (m.HasUltrasonicBat)
        {
            AddRect(c, 540, 246, 52, 18, cad.CadBlockFill, cad.CadInk, 1.0);
            AddText(c, 566, 259.5, "BAT-US", cad.CadInk, 6.2, bold: true, align: "middle");
        }

        double coolLeaderX = 562, coolLeaderY = 104;
        AddRect(c, 506, 104, 158, 34, null, cad.CadInk, 1.2);
        AddLine(c, 506, 115, 664, 115, cad.CadSub, 0.75);
        AddLine(c, 506, 126, 664, 126, cad.CadSub, 0.75);
        for (double rx = 528; rx < 664; rx += 22)
        {
            AddLine(c, rx, 104, rx, 138, cad.CadSub, 0.75);
        }
        AddLine(c, 586, 138, 664, 108, cad.CadInk, 1.25);
        AddRect(c, 664, 104, 24, 42, cad.CadBlockFill, cad.CadInk, 1.55);
        AddLine(c, 672, 112, 682, 112, cad.CadSub, 0.75);
        AddLine(c, 672, 122, 682, 122, cad.CadSub, 0.75);

        if (m.HasHighTempCooling)
        {
            AddRect(c, 526, 96, 86, 40, cad.CadBlockFill, cad.CadInk, 1.35);
            AddLine(c, 569, 96, 569, 136, cad.CadSub, 0.85);
            AddLine(c, 534, 108, 561, 108, cad.CadCool, 0.9);
            AddLine(c, 534, 120, 561, 120, cad.CadCool, 0.9);
            AddLine(c, 577, 108, 604, 108, cad.CadCool, 0.9);
            AddLine(c, 577, 120, 604, 120, cad.CadCool, 0.9);
            coolLeaderX = 569;
            coolLeaderY = 96;
        }
        AddLine(c, 508, 104, 508, 72, cad.CadInk, 1.2);
        DrawMastBeacon(c, m, cad, 508, 72);
        AddText(c, m.HasHighTempCooling ? 640 : 620, 98, "HELI-HOIST DECK", cad.CadDim, 5.7, bold: true, align: "middle");

        // Deep sculpted whale hull
        AddPath(c, "M 334 142 C 338 134 348 132 364 134 L 492 142 L 506 136 L 642 136 C 658 140 666 164 666 196 C 666 228 652 248 624 252 L 366 252 L 334 244 Z", cad.CadShellFill, cad.CadInk, 2.0);
        AddLine(c, 336, 162, 654, 162, cad.CadDim, 0.75, Dash53);
        AddLine(c, 336, 232, 640, 232, cad.BorderMinor, 0.7);
        AddPath(c, "M 404 174 Q 444 174 468 250 L 414 250 Q 414 202 404 202 Z", cad.CadBlockFill, cad.CadSub, 1.0, opacity: 0.55);

        DrawShroudedOuterPmg(c, m, cad, shC, 336, 138, 70, 112);

        AddPath(c, "M 336 148 L 284 148 C 262 148 252 168 252 194 C 252 220 262 240 284 240 L 336 240 Z", cad.CadBlockFill, cad.CadInk, 1.85);
        AddCircle(c, 290, 194, 27, cad.BgWell, m.PitchLocked ? cad.AccentLoto : cad.CadSub, 1.15, Dash42);
        if (m.PitchLocked)
        {
            AddLine(c, 266, 161, 314, 161, cad.AccentLoto, 2.2);
            AddLine(c, 266, 227, 314, 227, cad.AccentLoto, 2.2);
        }

        DrawHssOrRotorBrake(c, m, cad, 330, 164, 60, padH: 10.5);
        if (m.HasOilDebrisCms)
        {
            AddRect(c, 308, 252, 26, 9, cad.CadBlockFill, cad.CadInk, 0.85);
            AddText(c, 321, 259, "ODM", cad.CadInk, 5.5, bold: true, align: "middle");
        }

        AddLine(c, 406, 194, 486, 194, shC, 1.75);
        DrawConverterBlock(c, m, cad, 486, 168, 98, 56, labelSz: 7.0);
        DrawPlcNac(c, m, cad, 600, 168, 34, 56, textSz: 6.0);

        DrawNineStandardCards(c, m, cad, showCards, onTab,
            rotor: (24, 118, 120, 38, 144, 148, 252, 188),
            pitch: (24, 236, 128, 38, 152, 246, 286, 212),
            thirdCard: (194, 12, 118, 38, 278, 50, 332, 158), "ROTOR BRAKE", m.MechBrakeLabel, "Drivetrain & Bearings", false,
            fourthCard: (324, 12, 118, 38, 382, 50, 372, 138), "RING GEN", m.GeneratorTempText, false,
            coolingCard: (564, 12, 138, 38, 586, 50, coolLeaderX, coolLeaderY), m.HasHighTempCooling ? "HT CHILLER" : "MARINE CHILLER",
            sixthCard: (744, 168, 148, 40, 744, 188, 584, 190), "CONVERTER", m.ConverterLoadText, "Power & Aero", false, m.ConverterTrip,
            yawDrive: (206, 310, 134, 40, 340, 326, cx - 42, 288),
            yawBrake: (544, 310, 134, 40, 568, 310, twR + 9, 272));
    }
}
