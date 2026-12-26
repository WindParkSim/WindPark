using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

/// <summary>
/// Pure directional flow state for the Switchyard &amp; Auxiliary Power one-line diagram.
/// </summary>
public sealed record SwitchyardOneLineFlowState(
    bool AnyBuilt,
    bool GridOnline,
    bool SubLive,
    bool AnyFeederLive,
    bool AuxBusLive,
    bool UpsFeedLive,
    bool GenFeedLive,
    bool BessFeedLive,
    bool GridToSubFlow,
    bool SubToGridFlow,
    bool FeedersToSubFlow,
    bool GridToAtsFlow,
    bool UpsToAtsFlow,
    bool AtsToUpsFlow,
    bool DieselToAtsFlow,
    bool BessToAtsFlow,
    bool AtsToBessFlow,
    bool GridToAtsStandbyFlow = false,
    bool UpsToAtsStandbyFlow = false,
    bool DieselToAtsStandbyFlow = false,
    bool BessToAtsStandbyFlow = false);

/// <summary>
/// Renders the simplified 2-row 860x238 Switchyard &amp; Auxiliary Power one-line diagram
/// (Dedicated BES-AUX isolator topology) with the approved FEEDERS [X/Y] summary block,
/// sensor-verified control-power LED dots, clickable breaker/unit jump targets, and
/// timer-driven dashed power-flow animation (zero XAML BeginStoryboard).
/// </summary>
public sealed class SwitchyardOneLineRenderer
{
    public const double LogicalWidth = 860.0;
    public const double LogicalHeight = 238.0;
    public const double DashOn = 2.8;
    public const double DashOff = 3.2;
    public const double DashPeriod = DashOn + DashOff;

    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly FontFamily SansFont = new("Segoe UI");

    private static Brush DiagramBg => ScadaThemeManager.CurrentPalette.BgWell;
    private static Brush CardBg => ScadaThemeManager.CurrentPalette.BgPanel;
    private static Brush EmptyCardBg => ScadaThemeManager.CurrentPalette.BgCanvas;
    private static Brush RecessedBg => ScadaThemeManager.CurrentPalette.BgWell;
    private static Brush LotoFillBg => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush DeadAtsBg => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush NeutralBorder => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush SlateDead => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static Brush TextPrimary => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush TextMuted => ScadaThemeManager.CurrentPalette.TextMuted;
    private static Brush TextDim => ScadaThemeManager.CurrentPalette.TextSecondary;
    private static Brush TextLotoBright => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush Teal => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush TealStroke => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush Amber => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush AmberStroke => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush Red => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush Sky => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush LotoGrey => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush LampOffFill => ScadaThemeManager.CurrentPalette.BgToolbar;

    private static readonly DoubleCollection FlowDashPattern = FreezeDash(DashOn, DashOff);
    private static readonly DoubleCollection UnbuiltDashPattern = FreezeDash(5, 4);
    private static readonly DoubleCollection NoFeedersDashPattern = FreezeDash(4, 3);

    private readonly List<Line> _forwardFlowLines = new();
    private readonly List<Line> _reverseFlowLines = new();
    private double _dashPhase;

    public double CurrentDashPhase => _dashPhase;

    public void AdvanceFlowDash(double delta)
    {
        if (_forwardFlowLines.Count == 0 && _reverseFlowLines.Count == 0)
        {
            return;
        }

        _dashPhase = (_dashPhase + delta) % DashPeriod;
        double forwardOffset = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(_dashPhase, DashPeriod, reverse: false);
        double reverseOffset = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(_dashPhase, DashPeriod, reverse: true);
        for (int i = 0; i < _forwardFlowLines.Count; i++)
        {
            _forwardFlowLines[i].StrokeDashOffset = forwardOffset;
        }
        for (int i = 0; i < _reverseFlowLines.Count; i++)
        {
            _reverseFlowLines[i].StrokeDashOffset = reverseOffset;
        }
    }

    public static SwitchyardOneLineFlowState ComputeFlowState(ScadaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var plant = snapshot.PlantBessGrid;
        var tel = plant.SafeSubstationTelemetry;
        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();

        ElectricalAssetState? Find(string id) =>
            assets.FirstOrDefault(a => string.Equals(a.AssetId, id, StringComparison.OrdinalIgnoreCase));

        var sub = Find("SUB-001");
        var ats = Find("ATS-001");
        var ups = Find("UPS-001");
        var gen = Find("GEN-001");
        var bes = Find("BES-001");
        var besAux = Find("BES-AUX");
        var feeders = assets
            .Where(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            .ToList();

        bool subBuilt = plant.SubstationTier >= 1 && sub is not null;
        bool atsBuilt = plant.IsAtsBuilt && ats is not null;
        bool upsBuilt = plant.IsUpsBuilt && ups is not null;
        bool genBuilt = plant.IsDieselBuilt && gen is not null;
        bool besBuilt = plant.BessCapacityMwh > 0.01 && bes is not null;
        bool besAuxBuilt = besBuilt && besAux is not null;
        bool anyBuilt = subBuilt || atsBuilt || upsBuilt || genBuilt || besBuilt || feeders.Count > 0;

        bool gridOnline = !plant.UtilityBlackoutActive;
        bool subLive = subBuilt && gridOnline && !IsFaulted(sub!) && !sub!.LotoLocked && sub.BreakerClosed;
        bool closedFeederExists = feeders.Any(static f => f.BreakerClosed && !f.LotoLocked && !IsFaulted(f));
        bool anyFeederLive = subLive && closedFeederExists;

        bool upsFeedLive = upsBuilt && !IsFaulted(ups!) && !ups!.LotoLocked && ups.BreakerClosed
            && plant.UpsOperatingMode != AuxUnitOperatingMode.IDLE_OFF
            && plant.UpsChargePct > 0.1
            && plant.UpsEnergizeTicksRemaining == 0
            && plant.UpsOutputVoltageV >= 100.0;
        bool genFeedLive = genBuilt && !IsFaulted(gen!) && !gen!.LotoLocked && gen.BreakerClosed
            && (plant.DieselOutputVoltageV >= 400.0
                || plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                || (tel.DieselRunState == 1 && plant.DieselSpoolUpTicksRemaining == 0));
        bool besTieLive = besBuilt && !IsFaulted(bes!) && !bes!.LotoLocked && bes.BreakerClosed
            && (!besAuxBuilt || (!IsFaulted(besAux!) && !besAux!.LotoLocked && besAux.BreakerClosed));
        bool bessInBlackStart = plant.BessPcsMode == BessPcsMode.ISLANDED_BLACK_START
            || plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS;
        double bessMinSoc = plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS ? 8.0 : 10.0;
        bool bessFeedLive = besTieLive && !plant.BessThermalLockoutActive && plant.BessSocPct > bessMinSoc && bessInBlackStart;

        bool auxBusLive = atsBuilt && !IsFaulted(ats!) && !ats!.LotoLocked && ats.BreakerClosed
            && plant.AtsTransferMode != AtsTransferMode.MANUAL_OFF
            && plant.AuxBusSource != AuxBusSource.DE_ENERGIZED;

        bool gridToAts = auxBusLive && subLive && plant.AuxBusSource == AuxBusSource.GRID_STATION_SERVICE;
        bool upsToAts = auxBusLive && upsFeedLive && plant.AuxBusSource == AuxBusSource.UPS_BATTERY;
        bool dieselToAts = auxBusLive && genFeedLive && plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR;
        bool bessToAts = auxBusLive && bessFeedLive && plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS;
        bool gridToAtsStandby = atsBuilt && subLive && !gridToAts;
        bool upsToAtsStandby = atsBuilt && upsFeedLive && plant.UpsOperatingMode == AuxUnitOperatingMode.START_RUN && !upsToAts;
        bool dieselToAtsStandby = atsBuilt && genFeedLive && !dieselToAts;
        bool bessToAtsStandby = atsBuilt && bessFeedLive && !bessToAts;
        bool atsToUps = auxBusLive
            && (gridToAts || dieselToAts || bessToAts)
            && upsBuilt && !IsFaulted(ups!) && !ups!.LotoLocked && ups.BreakerClosed
            && plant.UpsOperatingMode == AuxUnitOperatingMode.AUTO_STANDBY;
        bool bessChargingMode = plant.BessPcsMode is BessPcsMode.CHARGE_CURTAILMENT or BessPcsMode.CHARGE_ARBITRAGE;
        bool atsToBess = dieselToAts
            && !subLive
            && besTieLive
            && bessChargingMode
            && plant.BessSocPct < 99.9;

        bool subToGrid = subLive && plant.PoiExportMw > 0.01;
        bool gridToSub = subLive
            && !subToGrid
            && (plant.PoiExportMw < -0.01 || gridToAts || (besBuilt && bessChargingMode && plant.BessSocPct < 99.9));
        bool feedersToSub = anyFeederLive && snapshot.PlantKpis.TotalOutputMw > 0.01;

        return new SwitchyardOneLineFlowState(
            AnyBuilt: anyBuilt,
            GridOnline: gridOnline,
            SubLive: subLive,
            AnyFeederLive: anyFeederLive,
            AuxBusLive: auxBusLive,
            UpsFeedLive: upsFeedLive,
            GenFeedLive: genFeedLive,
            BessFeedLive: bessFeedLive,
            GridToSubFlow: gridToSub,
            SubToGridFlow: subToGrid,
            FeedersToSubFlow: feedersToSub,
            GridToAtsFlow: gridToAts,
            UpsToAtsFlow: upsToAts,
            AtsToUpsFlow: atsToUps,
            DieselToAtsFlow: dieselToAts,
            BessToAtsFlow: bessToAts,
            AtsToBessFlow: atsToBess,
            GridToAtsStandbyFlow: gridToAtsStandby,
            UpsToAtsStandbyFlow: upsToAtsStandby,
            DieselToAtsStandbyFlow: dieselToAtsStandby,
            BessToAtsStandbyFlow: bessToAtsStandby);
    }

    public void Render(Canvas canvas, ScadaSnapshot snapshot, Action<string> onSelectAsset)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(onSelectAsset);

        _forwardFlowLines.Clear();
        _reverseFlowLines.Clear();
        canvas.Children.Clear();
        canvas.Width = LogicalWidth;
        canvas.Height = LogicalHeight;

        var bg = new Rectangle
        {
            Width = LogicalWidth,
            Height = LogicalHeight,
            RadiusX = 4,
            RadiusY = 4,
            Fill = DiagramBg
        };
        canvas.Children.Add(bg);

        var plant = snapshot.PlantBessGrid;
        var tel = plant.SafeSubstationTelemetry;
        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var healthMap = snapshot.SystemHealth.ToDictionary(static h => h.ModuleId, static h => h.HealthState, StringComparer.OrdinalIgnoreCase);

        ElectricalAssetState? Find(string id) =>
            assets.FirstOrDefault(a => string.Equals(a.AssetId, id, StringComparison.OrdinalIgnoreCase));

        var sub = Find("SUB-001");
        var ats = Find("ATS-001");
        var ups = Find("UPS-001");
        var gen = Find("GEN-001");
        var bes = Find("BES-001");
        var besAux = Find("BES-AUX");
        var feeders = assets
            .Where(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static a => a.AssetId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        bool subBuilt = plant.SubstationTier >= 1 && sub is not null;
        bool atsBuilt = plant.IsAtsBuilt && ats is not null;
        bool upsBuilt = plant.IsUpsBuilt && ups is not null;
        bool genBuilt = plant.IsDieselBuilt && gen is not null;
        bool besBuilt = plant.BessCapacityMwh > 0.01 && bes is not null;
        bool besAuxBuilt = besBuilt && besAux is not null;
        bool anyBuilt = subBuilt || atsBuilt || upsBuilt || genBuilt || besBuilt || feeders.Count > 0;

        var flow = ComputeFlowState(snapshot);
        if (!flow.AnyBuilt)
        {
            AddRect(canvas, 150, 68, 560, 102, 6, EmptyCardBg, SlateDead, 1.4);
            AddText(canvas, 430, 96, "TIER 0 SITE PREP: NO ELECTRICAL ASSETS BUILT", 14, Teal, bold: true, mono: true, centerX: true);
            AddText(canvas, 430, 121, "Order SUB-001, ATS-001, UPS-001, or GEN-001 via Construction... to populate breakers here.", 12, TextMuted, bold: false, mono: false, centerX: true);
            AddText(canvas, 430, 143, "FDR-001 builds with Turbine #1  |  FDR-002 builds with Turbine #2", 12, TextDim, bold: false, mono: true, centerX: true);
            return;
        }

        bool gridOnline = flow.GridOnline;
        bool subLive = flow.SubLive;
        bool upsOutLive = flow.UpsFeedLive;
        bool genOutLive = genBuilt && !IsFaulted(gen!) && (tel.DieselRunState == 1 || plant.DieselOutputVoltageV >= 400.0);
        bool bessHealthy = besBuilt && !IsFaulted(bes!) && !plant.BessThermalLockoutActive && plant.BessSocPct > 10.0;

        bool auxBusLive = flow.AuxBusLive;
        bool gridFeedToAts = flow.GridToAtsFlow;
        bool dslFlow = flow.DieselToAtsFlow;
        bool upsToAts = flow.UpsToAtsFlow;
        bool atsToUps = flow.AtsToUpsFlow;
        bool bessToAts = flow.BessToAtsFlow;
        bool atsToBess = flow.AtsToBessFlow;

        string atsFeedLabel = plant.AuxBusSource switch
        {
            AuxBusSource.GRID_STATION_SERVICE => "GRID",
            AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL",
            AuxBusSource.BESS_ISLANDED_PCS => "BESS",
            AuxBusSource.UPS_BATTERY => "UPS",
            _ => "DEAD"
        };

        // ---- 138 kV GRID <-> SUB-001 ----
        Brush gridLineColor = !gridOnline ? Red : (subLive ? Teal : SlateDead);
        AddFlowLine(canvas, 128, 60, 176, 60, gridLineColor, 3.0, forwardFlow: flow.GridToSubFlow, reverseFlow: flow.SubToGridFlow);
        AddRect(canvas, 18, 32, 110, 56, 5, CardBg, !gridOnline ? Red : NeutralBorder, 1.5);
        AddText(canvas, 73, 47, "138 kV GRID", 12, TextMuted, bold: true, mono: true, centerX: true);
        AddText(canvas, 73, 67, !gridOnline ? "BLACKOUT" : "ONLINE", 12, !gridOnline ? Red : Teal, bold: true, mono: true, centerX: true);

        // ---- SUB-001 & APPROVED FEEDERS [X/Y] SUMMARY BLOCK ----
        if (subBuilt)
        {
            var subCp = BreakerControlPowerEvaluator.Evaluate("SUB-001", plant, healthMap);
            var subRect = AddRect(canvas, 176, 24, 160, 72, 5, CardBg, SwitchColor(sub!), 1.6, clickable: true);
            AttachClick(subRect, "SUB-001", onSelectAsset, $"SUB-001: {AssetStateText(sub!)} | Control Power: {subCp.BackingSensorId} ({subCp.ReadingDisplay})");
            AddLedDot(canvas, 194, 39, "SUB-001", subCp);
            AddText(canvas, 262, 34, "SUB-001", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "SUB-001", onSelectAsset: onSelectAsset);
            AddText(canvas, 256, 55, AssetStateText(sub!), 12, TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "SUB-001", onSelectAsset: onSelectAsset);
            AddText(canvas, 256, 74, subLive ? "ENERGIZED" : "ISOLATED", 12, subLive ? Teal : Amber, bold: true, mono: true, centerX: true, clickable: true, assetId: "SUB-001", onSelectAsset: onSelectAsset);
            AddSwitchSymbol(canvas, 176, 60, sub!, subCp, onSelectAsset);

            // Approved override: single FEEDERS [X/Y] summary block instead of individual feeder branches
            if (feeders.Count > 0)
            {
                int builtCount = feeders.Count;
                int closedCount = feeders.Count(static f => f.BreakerClosed && !f.LotoLocked && !IsFaulted(f));
                int lotoCount = feeders.Count(static f => f.LotoLocked);
                int faultCount = feeders.Count(static f => IsFaulted(f));
                bool anyFeederLive = flow.AnyFeederLive;
                Brush fdrBorder = faultCount > 0
                    ? Red
                    : (lotoCount > 0
                        ? LotoGrey
                        : (closedCount < builtCount
                            ? Amber
                            : (anyFeederLive ? Teal : SlateDead)));
                Brush fdrLineColor = anyFeederLive ? Teal : (lotoCount == builtCount ? LotoGrey : SlateDead);
                string firstFeederId = feeders[0].AssetId;
                string fdrTooltip = string.Join(", ", feeders.Select(static f => $"{f.AssetId}: {AssetStateText(f)}"));

                AddFlowLine(canvas, 336, 60, 358, 60, fdrLineColor, 2.8, reverseFlow: flow.FeedersToSubFlow);
                var fdrBox = AddRect(canvas, 358, 34, 158, 52, 5, CardBg, fdrBorder, 1.6, clickable: true);
                AttachClick(fdrBox, firstFeederId, onSelectAsset, $"Collector Feeders: {fdrTooltip}");
                AddText(canvas, 437, 44, $"FEEDERS [{closedCount}/{builtCount}]", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: firstFeederId, onSelectAsset: onSelectAsset);
                AddText(canvas, 437, 64, $"{builtCount} BUILT • {lotoCount} LOTO", 11, lotoCount > 0 ? LotoGrey : TextMuted, bold: lotoCount > 0, mono: true, centerX: true, clickable: true, assetId: firstFeederId, onSelectAsset: onSelectAsset);
            }
            else
            {
                AddRect(canvas, 358, 40, 150, 40, 4, Brushes.Transparent, NeutralBorder, 1.2, dash: NoFeedersDashPattern);
                AddText(canvas, 433, 53, "No Feeders Built", 12, TextDim, bold: false, mono: true, centerX: true);
            }

            // SUB-001 -> ATS Aux Drop
            bool gridAtsAny = flow.GridToAtsFlow || flow.GridToAtsStandbyFlow;
            Brush sstCol = flow.GridToAtsFlow ? Teal : (flow.GridToAtsStandbyFlow ? Amber : NeutralBorder);
            AddFlowLine(canvas, 256, 96, 256, 148, sstCol, 2.8, forwardFlow: gridAtsAny);
            AddFlowLine(canvas, 256, 148, 362, 148, sstCol, 2.8, forwardFlow: gridAtsAny, showChevron: true);
        }
        else
        {
            AddRect(canvas, 176, 24, 160, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(canvas, 256, 46, "SUB-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(canvas, 256, 66, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }

        // ---- BES-001 & Dedicated BES-AUX Isolator ----
        if (besBuilt)
        {
            var besCp = BreakerControlPowerEvaluator.Evaluate("BES-001", plant, healthMap);
            var besRect = AddRect(canvas, 656, 24, 182, 72, 5, CardBg, SwitchColor(bes!), 1.6, clickable: true);
            AttachClick(besRect, "BES-001", onSelectAsset, $"BES-001: {AssetStateText(bes!)} | SoC {plant.BessSocPct:F1}% | Control Power: {besCp.BackingSensorId} ({besCp.ReadingDisplay})");
            AddLedDot(canvas, 674, 39, "BES-001", besCp);
            AddText(canvas, 754, 34, $"BES-001 ({plant.BessSocPct:F0}%)", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "BES-001", onSelectAsset: onSelectAsset);
            AddText(canvas, 747, 55, AssetStateText(bes!), 12, TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "BES-001", onSelectAsset: onSelectAsset);
            string besSub = bessToAts ? "ISLANDED AUX" : (flow.BessToAtsStandbyFlow ? "BLK-START STBY" : (atsToBess ? "AUX CHARGING" : (bessHealthy ? "STANDBY" : "LOW / LOCK")));
            AddText(canvas, 747, 74, besSub, 12, bessToAts ? Teal : (flow.BessToAtsStandbyFlow ? Amber : (atsToBess ? Sky : TextMuted)), bold: true, mono: true, centerX: true, clickable: true, assetId: "BES-001", onSelectAsset: onSelectAsset);

            bool bessForward = bessToAts || flow.BessToAtsStandbyFlow;
            bool bessReverse = !bessForward && atsToBess;
            Brush tieCol = bessToAts ? Teal : (flow.BessToAtsStandbyFlow ? Amber : (atsToBess ? Sky : ((besAux?.LotoLocked == true) ? LotoGrey : NeutralBorder)));
            AddFlowLine(canvas, 746, 96, 746, 124, tieCol, 2.8, forwardFlow: bessForward, reverseFlow: bessReverse);
            AddFlowLine(canvas, 746, 124, 440, 124, tieCol, 2.8, forwardFlow: bessForward, reverseFlow: bessReverse, showChevron: true, chevronT: 0.75);
            AddFlowLine(canvas, 440, 124, 440, 148, tieCol, 2.8, forwardFlow: bessForward, reverseFlow: bessReverse);

            if (besAuxBuilt)
            {
                var besAuxCp = BreakerControlPowerEvaluator.Evaluate("BES-AUX", plant, healthMap);
                AddSwitchSymbol(canvas, 590, 124, besAux!, besAuxCp, onSelectAsset);
                AddLedDot(canvas, 612, 114, "BES-AUX", besAuxCp);
                AddText(canvas, 590, 99, "BES-AUX", 12, besAux!.LotoLocked ? LotoGrey : TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "BES-AUX", onSelectAsset: onSelectAsset);
            }

            if (bes!.LotoLocked && besAux?.LotoLocked == true)
            {
                AddRect(canvas, 462, 132, 110, 19, 3, LotoFillBg, LotoGrey, 1.0);
                AddText(canvas, 517, 136, "ZERO BACK-FEED", 10, TextLotoBright, bold: true, mono: true, centerX: true);
            }

            AddSwitchSymbol(canvas, 656, 60, bes!, besCp, onSelectAsset);
        }
        else
        {
            AddRect(canvas, 656, 24, 182, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(canvas, 747, 46, "BES-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(canvas, 747, 66, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }

        // ---- UPS-001 <-> ATS-001 ----
        bool upsForward = upsToAts || flow.UpsToAtsStandbyFlow;
        bool upsReverse = !upsForward && atsToUps;
        Brush upsLineCol = upsToAts ? Teal : (flow.UpsToAtsStandbyFlow ? Amber : (atsToUps ? Sky : NeutralBorder));
        AddFlowLine(canvas, 204, 184, 362, 184, upsLineCol, 3.0, forwardFlow: upsForward, reverseFlow: upsReverse, showChevron: true);
        if (upsBuilt)
        {
            var upsCp = BreakerControlPowerEvaluator.Evaluate("UPS-001", plant, healthMap);
            var upsRect = AddRect(canvas, 28, 148, 176, 72, 5, CardBg, SwitchColor(ups!), 1.6, clickable: true);
            AttachClick(upsRect, "UPS-001", onSelectAsset, $"UPS-001: {AssetStateText(ups!)} | Mode: {plant.UpsOperatingMode} | Control Power: {upsCp.BackingSensorId} ({upsCp.ReadingDisplay})");
            AddLedDot(canvas, 46, 163, "UPS-001", upsCp);
            AddText(canvas, 122, 158, $"UPS-001 ({plant.UpsChargePct:F0}%)", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "UPS-001", onSelectAsset: onSelectAsset);
            AddText(canvas, 116, 179, plant.UpsOperatingMode.ToString().Replace('_', '/'), 12, TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "UPS-001", onSelectAsset: onSelectAsset);
            string upsStatus = upsToAts ? "BRIDGING" : (atsToUps ? "FLOAT CHG" : (upsOutLive ? "125 V" : "0 V"));
            AddText(canvas, 116, 198, upsStatus, 12, upsToAts ? Teal : (flow.UpsToAtsStandbyFlow ? Amber : (atsToUps ? Sky : (upsOutLive ? Teal : TextMuted))), bold: true, mono: true, centerX: true, clickable: true, assetId: "UPS-001", onSelectAsset: onSelectAsset);
            AddSwitchSymbol(canvas, 204, 184, ups!, upsCp, onSelectAsset);
        }
        else
        {
            AddRect(canvas, 28, 148, 176, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(canvas, 116, 170, "UPS-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(canvas, 116, 190, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }

        // ---- ATS-001 Box (with embedded switch symbol top-right) ----
        if (atsBuilt)
        {
            var atsCp = BreakerControlPowerEvaluator.Evaluate("ATS-001", plant, healthMap);
            bool auxDead = !auxBusLive;
            var atsRect = AddRect(canvas, 362, 148, 136, 72, 5, auxDead ? DeadAtsBg : CardBg, auxDead ? Red : SwitchColor(ats!), 1.8, clickable: true);
            AttachClick(atsRect, "ATS-001", onSelectAsset, $"ATS-001: {AssetStateText(ats!)} | Mode: {plant.AtsTransferMode} | Control Power: {atsCp.BackingSensorId} ({atsCp.ReadingDisplay})");
            AddLedDot(canvas, 378, 163, "ATS-001", atsCp);
            AddText(canvas, 424, 158, "ATS-001", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "ATS-001", onSelectAsset: onSelectAsset);
            AddText(canvas, 430, 179, atsFeedLabel, 12, auxDead ? Red : Teal, bold: true, mono: true, centerX: true, clickable: true, assetId: "ATS-001", onSelectAsset: onSelectAsset);
            AddText(canvas, 430, 198, plant.AtsTransferMode.ToString().Replace("MANUAL_", "MAN:"), 12, TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "ATS-001", onSelectAsset: onSelectAsset);
            AddSwitchSymbol(canvas, 482, 163, ats!, atsCp, onSelectAsset);
        }
        else
        {
            AddRect(canvas, 362, 148, 136, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(canvas, 430, 170, "ATS-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(canvas, 430, 190, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }

        // ---- GEN-001 -> ATS-001 ----
        bool genForward = dslFlow || flow.DieselToAtsStandbyFlow;
        Brush genLineCol = dslFlow ? Teal : (flow.DieselToAtsStandbyFlow ? Amber : NeutralBorder);
        AddFlowLine(canvas, 656, 184, 498, 184, genLineCol, 3.0, forwardFlow: genForward, showChevron: true);
        if (genBuilt)
        {
            var genCp = BreakerControlPowerEvaluator.Evaluate("GEN-001", plant, healthMap);
            var genRect = AddRect(canvas, 656, 148, 182, 72, 5, CardBg, SwitchColor(gen!), 1.6, clickable: true);
            AttachClick(genRect, "GEN-001", onSelectAsset, $"GEN-001: {AssetStateText(gen!)} | Fuel {plant.DieselFuelReservePct:F0}% | Control Power: {genCp.BackingSensorId} ({genCp.ReadingDisplay})");
            AddLedDot(canvas, 674, 163, "GEN-001", genCp);
            AddText(canvas, 754, 158, $"GEN-001 ({plant.DieselFuelReservePct:F0}%)", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "GEN-001", onSelectAsset: onSelectAsset);
            string genModeText = plant.DieselSpoolUpTicksRemaining > 0
                ? "SYNCHRONIZING"
                : plant.DieselOperatingMode.ToString().Replace('_', '/');
            AddText(canvas, 747, 179, genModeText, 12, TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "GEN-001", onSelectAsset: onSelectAsset);
            AddGenBottomTelemetry(
                canvas,
                747,
                198,
                plant.DieselStarterBatteryVoltageV,
                genOutLive,
                dslFlow ? Teal : (flow.DieselToAtsStandbyFlow ? Amber : (genOutLive ? Teal : TextMuted)),
                onSelectAsset);
            AddSwitchSymbol(canvas, 656, 184, gen!, genCp, onSelectAsset);
        }
        else
        {
            AddRect(canvas, 656, 148, 182, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(canvas, 747, 170, "GEN-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(canvas, 747, 190, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }
    }

    private void AddSwitchSymbol(
        Canvas canvas,
        double cx,
        double cy,
        ElectricalAssetState asset,
        BreakerControlPowerResult cp,
        Action<string> onSelectAsset)
    {
        Brush color = SwitchColor(asset);
        var box = new Rectangle
        {
            Width = 20,
            Height = 20,
            RadiusX = 3,
            RadiusY = 3,
            Fill = asset.LotoLocked ? LotoFillBg : RecessedBg,
            Stroke = color,
            StrokeThickness = 1.6,
            Cursor = Cursors.Hand
        };
        Canvas.SetLeft(box, cx - 10);
        Canvas.SetTop(box, cy - 10);
        AttachClick(box, asset.AssetId, onSelectAsset, $"{asset.AssetId}: {AssetStateText(asset)} | Control Power: {cp.BackingSensorId} ({cp.ReadingDisplay})");
        canvas.Children.Add(box);

        var blade = new Line
        {
            Stroke = color,
            StrokeThickness = asset.BreakerClosed && !asset.LotoLocked && !IsFaulted(asset) ? 2.6 : 2.2,
            IsHitTestVisible = false
        };
        if (asset.BreakerClosed && !asset.LotoLocked && !IsFaulted(asset))
        {
            blade.X1 = cx;
            blade.Y1 = cy - 6;
            blade.X2 = cx;
            blade.Y2 = cy + 6;
        }
        else
        {
            blade.X1 = cx - 5;
            blade.Y1 = cy + 5;
            blade.X2 = cx + 5;
            blade.Y2 = cy - 5;
        }
        canvas.Children.Add(blade);
    }

    private static void AddLedDot(Canvas canvas, double cx, double cy, string assetId, BreakerControlPowerResult cp)
    {
        var (fill, stroke) = cp.State switch
        {
            BreakerControlPowerState.ENERGIZED => (Teal, TealStroke),
            BreakerControlPowerState.SENSOR_FAULT => (Amber, AmberStroke),
            _ => (LampOffFill, SlateDead)
        };
        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = 1.2,
            ToolTip = $"{assetId} Control Power: {cp.State} ({cp.BackingSensorId}: {cp.ReadingDisplay})"
        };
        Canvas.SetLeft(dot, cx - 5);
        Canvas.SetTop(dot, cy - 5);
        canvas.Children.Add(dot);
    }

    private void AddFlowLine(
        Canvas canvas,
        double x1,
        double y1,
        double x2,
        double y2,
        Brush stroke,
        double thickness,
        bool forwardFlow = false,
        bool reverseFlow = false,
        bool showChevron = false,
        double chevronT = 0.5)
    {
        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = stroke,
            StrokeThickness = thickness
        };
        if (forwardFlow || reverseFlow)
        {
            bool isReverse = reverseFlow && !forwardFlow;
            line.StrokeDashArray = FlowDashPattern;
            line.StrokeDashOffset = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(_dashPhase, DashPeriod, isReverse);
            if (!isReverse) _forwardFlowLines.Add(line);
            else _reverseFlowLines.Add(line);
        }
        canvas.Children.Add(line);

        if (showChevron && (forwardFlow || reverseFlow))
        {
            bool isReverse = reverseFlow && !forwardFlow;
            double angDeg = Math.Atan2(y2 - y1, x2 - x1) * (180.0 / Math.PI);
            if (isReverse) angDeg += 180.0;
            double mx = x1 + ((x2 - x1) * chevronT);
            double my = y1 + ((y2 - y1) * chevronT);
            AddFlowChevron(canvas, mx, my, angDeg, stroke);
        }
    }

    private static void AddFlowChevron(Canvas canvas, double mx, double my, double angleDeg, Brush fill)
    {
        var chevron = new Polygon
        {
            Points = [new Point(-4.0, -3.5), new Point(4.5, 0.0), new Point(-4.0, 3.5)],
            Fill = fill,
            IsHitTestVisible = false,
            RenderTransform = new RotateTransform(angleDeg)
        };
        Canvas.SetLeft(chevron, mx);
        Canvas.SetTop(chevron, my);
        canvas.Children.Add(chevron);
    }

    private static Rectangle AddRect(
        Canvas canvas,
        double x,
        double y,
        double w,
        double h,
        double radius,
        Brush fill,
        Brush stroke,
        double strokeThickness,
        bool clickable = false,
        DoubleCollection? dash = null)
    {
        var r = new Rectangle
        {
            Width = w,
            Height = h,
            RadiusX = radius,
            RadiusY = radius,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = strokeThickness,
            Cursor = clickable ? Cursors.Hand : Cursors.Arrow
        };
        if (dash is not null)
        {
            r.StrokeDashArray = dash;
        }
        Canvas.SetLeft(r, x);
        Canvas.SetTop(r, y);
        canvas.Children.Add(r);
        return r;
    }

    private static void AddText(
        Canvas canvas,
        double x,
        double y,
        string text,
        double fontSize,
        Brush foreground,
        bool bold,
        bool mono,
        bool centerX,
        bool clickable = false,
        string? assetId = null,
        Action<string>? onSelectAsset = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = mono ? MonoFont : SansFont,
            FontSize = fontSize,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Foreground = foreground,
            Cursor = clickable ? Cursors.Hand : Cursors.Arrow,
            IsHitTestVisible = clickable
        };
        if (clickable && assetId is not null && onSelectAsset is not null)
        {
            AttachClick(tb, assetId, onSelectAsset, null);
        }

        if (centerX)
        {
            tb.Measure(new Size(LogicalWidth, LogicalHeight));
            Canvas.SetLeft(tb, x - (tb.DesiredSize.Width / 2.0));
        }
        else
        {
            Canvas.SetLeft(tb, x);
        }
        Canvas.SetTop(tb, y);
        canvas.Children.Add(tb);
    }

    public static Brush ResolveDieselStarterBatteryBrush(double voltageV) =>
        voltageV > PlantAndBessSensorDescriptors.DieselStarterBatteryWarningV
            ? Teal
            : (voltageV > DispatchPricingPolicy.DieselStarterBatteryMinCrankV ? Amber : Red);

    private static void AddGenBottomTelemetry(
        Canvas canvas,
        double cx,
        double y,
        double batteryVoltageV,
        bool genOutLive,
        Brush outputBrush,
        Action<string> onSelectAsset)
    {
        var tb = new TextBlock
        {
            FontFamily = MonoFont,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Cursor = Cursors.Hand,
            IsHitTestVisible = true
        };
        tb.Inlines.Add(new System.Windows.Documents.Run($"{batteryVoltageV:F1} V")
        {
            Foreground = ResolveDieselStarterBatteryBrush(batteryVoltageV)
        });
        tb.Inlines.Add(new System.Windows.Documents.Run(" | ")
        {
            Foreground = TextMuted
        });
        tb.Inlines.Add(new System.Windows.Documents.Run(genOutLive ? "480 V" : "0 V")
        {
            Foreground = outputBrush
        });
        AttachClick(tb, "GEN-001", onSelectAsset, null);
        tb.Measure(new Size(LogicalWidth, LogicalHeight));
        Canvas.SetLeft(tb, cx - (tb.DesiredSize.Width / 2.0));
        Canvas.SetTop(tb, y);
        canvas.Children.Add(tb);
    }

    private static void AttachClick(FrameworkElement el, string assetId, Action<string> onSelectAsset, string? toolTip)
    {
        if (!string.IsNullOrWhiteSpace(toolTip))
        {
            el.ToolTip = toolTip;
        }
        el.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onSelectAsset(assetId);
        };
    }

    private static bool IsFaulted(ElectricalAssetState a) => a.Faulted || a.FireActive || a.EmergencyLockout;

    private static string AssetStateText(ElectricalAssetState a) =>
        IsFaulted(a) ? "FAULT" : (a.LotoLocked ? "LOTO" : (a.BreakerClosed ? "CLOSED" : "OPEN"));

    private static Brush SwitchColor(ElectricalAssetState a) =>
        IsFaulted(a) ? Red : (a.LotoLocked ? LotoGrey : (!a.BreakerClosed ? Amber : Teal));

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static DoubleCollection FreezeDash(params double[] values)
    {
        var col = new DoubleCollection(values);
        col.Freeze();
        return col;
    }
}
