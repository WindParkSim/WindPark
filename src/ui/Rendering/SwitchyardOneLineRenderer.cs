using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.UI.Audio;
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
    private static readonly Brush IecGreenLit = Freeze(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly Brush IecGreenRim = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly Brush IecGreenOff = Freeze(Color.FromRgb(0x13, 0x3A, 0x24));
    private static readonly Brush IecGreenOffRim = Freeze(Color.FromRgb(0x21, 0x5B, 0x3A));
    private static readonly Brush IecYellowLit = Freeze(Color.FromRgb(0xFA, 0xCC, 0x15));
    private static readonly Brush IecYellowRim = Freeze(Color.FromRgb(0xFE, 0xF0, 0x8A));

    private static Brush LampOffFill => IecGreenOff;

    private static readonly DoubleCollection FlowDashPattern = FreezeDash(DashOn, DashOff);
    private static readonly DoubleCollection UnbuiltDashPattern = FreezeDash(5, 4);
    private static readonly DoubleCollection NoFeedersDashPattern = FreezeDash(4, 3);

    private readonly List<Line> _forwardFlowLines = new();
    private readonly List<Line> _reverseFlowLines = new();
    private readonly Canvas _staticLayer = new() { IsHitTestVisible = true };
    private readonly Canvas _animLayer = new() { IsHitTestVisible = false };
    private double _dashPhase;
    private string? _lastRenderKey;

    public double CurrentDashPhase => _dashPhase;

    public void InvalidateCache() => _lastRenderKey = null;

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
        var f = AuxSwitchyardFlowEvaluator.Evaluate(snapshot);
        return new SwitchyardOneLineFlowState(
            AnyBuilt: f.AnyBuilt,
            GridOnline: f.GridOnline,
            SubLive: f.SubLive,
            AnyFeederLive: f.AnyFeederLive,
            AuxBusLive: f.AuxBusLive,
            UpsFeedLive: f.UpsFeedLive,
            GenFeedLive: f.GenFeedLive,
            BessFeedLive: f.BessFeedLive,
            GridToSubFlow: f.GridToSubFlow,
            SubToGridFlow: f.SubToGridFlow,
            FeedersToSubFlow: f.FeedersToSubFlow,
            GridToAtsFlow: f.GridToAtsFlow,
            UpsToAtsFlow: f.UpsToAtsFlow,
            AtsToUpsFlow: f.AtsToUpsFlow,
            DieselToAtsFlow: f.DieselToAtsFlow,
            BessToAtsFlow: f.BessToAtsFlow,
            AtsToBessFlow: f.AtsToBessFlow,
            GridToAtsStandbyFlow: f.GridToAtsStandbyFlow,
            UpsToAtsStandbyFlow: f.UpsToAtsStandbyFlow,
            DieselToAtsStandbyFlow: f.DieselToAtsStandbyFlow,
            BessToAtsStandbyFlow: f.BessToAtsStandbyFlow);
    }

    public void Render(Canvas canvas, ScadaSnapshot snapshot, Action<string> onSelectAsset)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(onSelectAsset);

        var plant = snapshot.PlantBessGrid;
        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var auxFlow = AuxSwitchyardFlowEvaluator.Evaluate(snapshot);
        string key = BuildRenderKey(snapshot, plant, assets, auxFlow, ScadaThemeManager.CurrentMode);
        if (canvas.Children.Count == 2
            && ReferenceEquals(canvas.Children[0], _staticLayer)
            && ReferenceEquals(canvas.Children[1], _animLayer)
            && string.Equals(_lastRenderKey, key, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderKey = key;

        _forwardFlowLines.Clear();
        _reverseFlowLines.Clear();
        _staticLayer.Children.Clear();
        _animLayer.Children.Clear();
        _staticLayer.Width = LogicalWidth;
        _staticLayer.Height = LogicalHeight;
        _animLayer.Width = LogicalWidth;
        _animLayer.Height = LogicalHeight;
        canvas.Children.Clear();
        canvas.Width = LogicalWidth;
        canvas.Height = LogicalHeight;
        canvas.Children.Add(_staticLayer);
        canvas.Children.Add(_animLayer);

        var bg = new Rectangle
        {
            Width = LogicalWidth,
            Height = LogicalHeight,
            RadiusX = 4,
            RadiusY = 4,
            Fill = DiagramBg
        };
        _staticLayer.Children.Add(bg);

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

        bool subBuilt = auxFlow.SubBuilt && sub is not null;
        bool atsBuilt = auxFlow.AtsBuilt && ats is not null;
        bool upsBuilt = auxFlow.UpsBuilt && ups is not null;
        bool genBuilt = auxFlow.GenBuilt && gen is not null;
        bool besBuilt = auxFlow.BessBuilt && bes is not null;
        bool besAuxBuilt = auxFlow.BesAuxBuilt && besAux is not null;

        var flow = ComputeFlowState(snapshot);
        if (!flow.AnyBuilt)
        {
            AddRect(_staticLayer, 150, 68, 560, 102, 6, EmptyCardBg, SlateDead, 1.4);
            AddText(_staticLayer, 430, 96, "TIER 0 SITE PREP: NO ELECTRICAL ASSETS BUILT", 14, Teal, bold: true, mono: true, centerX: true);
            AddText(_staticLayer, 430, 121, "Order SUB-001, ATS-001, UPS-001, or GEN-001 via Construction... to populate breakers here.", 12, TextMuted, bold: false, mono: false, centerX: true);
            AddText(_staticLayer, 430, 143, "FDR-001 builds with Turbine #1  |  FDR-002 builds with Turbine #2", 12, TextDim, bold: false, mono: true, centerX: true);
            return;
        }

        bool gridOnline = auxFlow.GridOnline;
        bool subLive = auxFlow.SubLive;
        bool upsOutLive = auxFlow.UpsOutputLive;
        bool genOutLive = auxFlow.GenOutputLive;
        bool bessHealthy = besBuilt && !IsFaulted(bes!) && !plant.BessThermalLockoutActive && plant.BessSocPct > PlantAndBessSensorDescriptors.BessSysSocCriticalPct;

        bool auxBusLive = auxFlow.AuxBusLive;
        bool upsToAts = auxFlow.UpsToAtsFlow;
        bool atsToUps = auxFlow.AtsToUpsFlow;
        bool dslFlow = auxFlow.DieselToAtsFlow;
        bool bessToAts = auxFlow.BessToAtsFlow;
        bool atsToBess = auxFlow.AtsToBessFlow;

        string atsFeedLabel = auxFlow.AtsCommsLoss
            ? "COMMS LOSS"
            : plant.AuxBusSource switch
            {
                AuxBusSource.GRID_STATION_SERVICE => "GRID",
                AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL",
                AuxBusSource.BESS_ISLANDED_PCS => "BESS",
                AuxBusSource.UPS_BATTERY => "UPS",
                _ => "DEAD"
            };

        // ---- 138 kV GRID <-> SUB-001 ----
        Brush gridLineColor = !gridOnline ? Red : (subLive ? Teal : SlateDead);
        AddFlowLine(_animLayer, 128, 60, 176, 60, gridLineColor, 3.0, forwardFlow: flow.GridToSubFlow, reverseFlow: flow.SubToGridFlow);
        AddRect(_staticLayer, 18, 32, 110, 56, 5, CardBg, !gridOnline ? Red : NeutralBorder, 1.5);
        AddText(_staticLayer, 73, 47, "138 kV GRID", 12, TextMuted, bold: true, mono: true, centerX: true);
        AddText(_staticLayer, 73, 67, !gridOnline ? "BLACKOUT" : "ONLINE", 12, !gridOnline ? Red : Teal, bold: true, mono: true, centerX: true);

        // ---- SUB-001 & APPROVED FEEDERS [X/Y] SUMMARY BLOCK ----
        if (subBuilt)
        {
            var subCp = BreakerControlPowerEvaluator.Evaluate("SUB-001", plant, healthMap);
            Brush subBorder = auxFlow.SubCommsLoss ? Amber : SwitchColor(sub!);
            var subRect = AddRect(_staticLayer, 176, 24, 160, 72, 5, CardBg, subBorder, 1.6, clickable: true, dash: auxFlow.SubCommsLoss ? NoFeedersDashPattern : null);
            AttachClick(subRect, "SUB-001", onSelectAsset, auxFlow.SubCommsLoss ? "SUB-001: COMMS LOSS | TELEMETRY TIMEOUT" : $"SUB-001: {AssetStateText(sub!)} | Control Power: {subCp.BackingSensorId} ({subCp.ReadingDisplay})");
            AddLedDot(_staticLayer, 194, 39, "SUB-001", subCp, auxFlow.SubCommsLoss);
            AddText(_staticLayer, 262, 34, "SUB-001", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "SUB-001", onSelectAsset: onSelectAsset);
            AddText(_staticLayer, 256, 55, auxFlow.SubCommsLoss ? "---" : AssetStateText(sub!), 12, auxFlow.SubCommsLoss ? Amber : TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "SUB-001", onSelectAsset: onSelectAsset);
            AddText(_staticLayer, 256, 74, auxFlow.SubCommsLoss ? "COMMS LOSS" : (subLive ? "ENERGIZED" : "ISOLATED"), 12, auxFlow.SubCommsLoss ? Amber : (subLive ? Teal : Amber), bold: true, mono: true, centerX: true, clickable: true, assetId: "SUB-001", onSelectAsset: onSelectAsset);
            AddSwitchSymbol(_staticLayer, 176, 60, sub!, subCp, onSelectAsset);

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

                AddFlowLine(_animLayer, 336, 60, 358, 60, fdrLineColor, 2.8, reverseFlow: flow.FeedersToSubFlow);
                var fdrBox = AddRect(_staticLayer, 358, 34, 158, 52, 5, CardBg, fdrBorder, 1.6, clickable: true);
                AttachClick(fdrBox, firstFeederId, onSelectAsset, $"Collector Feeders: {fdrTooltip}");
                AddText(_staticLayer, 437, 44, $"FEEDERS [{closedCount}/{builtCount}]", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: firstFeederId, onSelectAsset: onSelectAsset);
                AddText(_staticLayer, 437, 64, $"{builtCount} BUILT • {lotoCount} LOTO", 11, lotoCount > 0 ? LotoGrey : TextMuted, bold: lotoCount > 0, mono: true, centerX: true, clickable: true, assetId: firstFeederId, onSelectAsset: onSelectAsset);
            }
            else
            {
                AddRect(_staticLayer, 358, 40, 150, 40, 4, Brushes.Transparent, NeutralBorder, 1.2, dash: NoFeedersDashPattern);
                AddText(_staticLayer, 433, 53, "No Feeders Built", 12, TextDim, bold: false, mono: true, centerX: true);
            }

            // SUB-001 -> ATS Aux Drop
            bool gridAtsAny = flow.GridToAtsFlow || flow.GridToAtsStandbyFlow;
            Brush sstCol = flow.GridToAtsFlow ? Teal : (flow.GridToAtsStandbyFlow ? Amber : NeutralBorder);
            AddFlowLine(_animLayer, 256, 96, 256, 148, sstCol, 2.8, forwardFlow: gridAtsAny);
            AddFlowLine(_animLayer, 256, 148, 362, 148, sstCol, 2.8, forwardFlow: gridAtsAny, showChevron: true);
        }
        else
        {
            AddRect(_staticLayer, 176, 24, 160, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(_staticLayer, 256, 46, "SUB-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(_staticLayer, 256, 66, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }

        // ---- BES-001 & Dedicated BES-AUX Isolator ----
        if (besBuilt)
        {
            var besCp = BreakerControlPowerEvaluator.Evaluate("BES-001", plant, healthMap);
            Brush besBorder = auxFlow.BessCommsLoss ? Amber : SwitchColor(bes!);
            var besRect = AddRect(_staticLayer, 656, 24, 182, 72, 5, CardBg, besBorder, 1.6, clickable: true, dash: auxFlow.BessCommsLoss ? NoFeedersDashPattern : null);
            AttachClick(besRect, "BES-001", onSelectAsset, auxFlow.BessCommsLoss ? "BES-001: COMMS LOSS | TELEMETRY TIMEOUT" : $"BES-001: {AssetStateText(bes!)} | SoC {plant.BessSocPct:F1}% | Control Power: {besCp.BackingSensorId} ({besCp.ReadingDisplay})");
            AddLedDot(_staticLayer, 674, 39, "BES-001", besCp, auxFlow.BessCommsLoss);
            AddText(_staticLayer, 754, 34, auxFlow.BessCommsLoss ? "BES-001 (---)" : $"BES-001 ({plant.BessSocPct:F0}%)", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "BES-001", onSelectAsset: onSelectAsset);
            AddText(_staticLayer, 747, 55, auxFlow.BessCommsLoss ? "---" : AssetStateText(bes!), 12, auxFlow.BessCommsLoss ? Amber : TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "BES-001", onSelectAsset: onSelectAsset);
            string besSub = auxFlow.BessCommsLoss ? "COMMS LOSS" : (bessToAts ? "ISLANDED AUX" : (flow.BessToAtsStandbyFlow ? "BLK-START STBY" : (atsToBess ? "AUX CHARGING" : (bessHealthy ? "STANDBY" : "LOW / LOCK"))));
            AddText(_staticLayer, 747, 74, besSub, 12, auxFlow.BessCommsLoss ? Amber : (bessToAts ? Teal : (flow.BessToAtsStandbyFlow ? Amber : (atsToBess ? Sky : TextMuted))), bold: true, mono: true, centerX: true, clickable: true, assetId: "BES-001", onSelectAsset: onSelectAsset);

            bool bessForward = !auxFlow.BessCommsLoss && (bessToAts || flow.BessToAtsStandbyFlow);
            bool bessReverse = !auxFlow.BessCommsLoss && !bessForward && atsToBess;
            Brush tieCol = auxFlow.BessCommsLoss ? Amber : (bessToAts ? Teal : (flow.BessToAtsStandbyFlow ? Amber : (atsToBess ? Sky : ((besAux?.LotoLocked == true) ? LotoGrey : NeutralBorder))));
            AddFlowLine(_animLayer, 746, 96, 746, 124, tieCol, 2.8, forwardFlow: bessForward, reverseFlow: bessReverse);
            AddFlowLine(_animLayer, 746, 124, 440, 124, tieCol, 2.8, forwardFlow: bessForward, reverseFlow: bessReverse, showChevron: true, chevronT: 0.75);
            AddFlowLine(_animLayer, 440, 124, 440, 148, tieCol, 2.8, forwardFlow: bessForward, reverseFlow: bessReverse);

            if (besAuxBuilt)
            {
                var besAuxCp = BreakerControlPowerEvaluator.Evaluate("BES-AUX", plant, healthMap);
                AddSwitchSymbol(_staticLayer, 590, 124, besAux!, besAuxCp, onSelectAsset);
                AddLedDot(_staticLayer, 622, 108, "BES-AUX", besAuxCp, auxFlow.BessCommsLoss);
                AddText(_staticLayer, 590, 99, "BES-AUX", 12, besAux!.LotoLocked ? LotoGrey : TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "BES-AUX", onSelectAsset: onSelectAsset);
            }

            if (bes!.LotoLocked && besAux?.LotoLocked == true)
            {
                AddRect(_staticLayer, 462, 132, 110, 19, 3, LotoFillBg, LotoGrey, 1.0);
                AddText(_staticLayer, 517, 136, "ZERO BACK-FEED", 10, TextLotoBright, bold: true, mono: true, centerX: true);
            }

            AddSwitchSymbol(_staticLayer, 656, 60, bes!, besCp, onSelectAsset);
        }
        else
        {
            AddRect(_staticLayer, 656, 24, 182, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(_staticLayer, 747, 46, "BES-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(_staticLayer, 747, 66, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }

        // ---- UPS-001 <-> ATS-001 ----
        bool upsForward = !auxFlow.UpsCommsLoss && (upsToAts || flow.UpsToAtsStandbyFlow);
        bool upsReverse = !auxFlow.UpsCommsLoss && !upsForward && atsToUps;
        Brush upsLineCol = auxFlow.UpsCommsLoss ? Amber : (upsToAts ? Teal : (flow.UpsToAtsStandbyFlow ? Amber : (atsToUps ? Sky : NeutralBorder)));
        AddFlowLine(_animLayer, 204, 184, 362, 184, upsLineCol, 3.0, forwardFlow: upsForward, reverseFlow: upsReverse, showChevron: true);
        if (upsBuilt)
        {
            var upsCp = BreakerControlPowerEvaluator.Evaluate("UPS-001", plant, healthMap);
            Brush upsBorder = auxFlow.UpsCommsLoss ? Amber : SwitchColor(ups!);
            var upsRect = AddRect(_staticLayer, 28, 148, 176, 72, 5, CardBg, upsBorder, 1.6, clickable: true, dash: auxFlow.UpsCommsLoss ? NoFeedersDashPattern : null);
            AttachClick(upsRect, "UPS-001", onSelectAsset, auxFlow.UpsCommsLoss ? "UPS-001: COMMS LOSS | TELEMETRY TIMEOUT" : $"UPS-001: {AssetStateText(ups!)} | Mode: {plant.UpsOperatingMode} | Control Power: {upsCp.BackingSensorId} ({upsCp.ReadingDisplay})");
            AddLedDot(_staticLayer, 46, 163, "UPS-001", upsCp, auxFlow.UpsCommsLoss);
            AddText(_staticLayer, 122, 158, auxFlow.UpsCommsLoss ? "UPS-001 (---)" : $"UPS-001 ({plant.UpsChargePct:F0}%)", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "UPS-001", onSelectAsset: onSelectAsset);
            AddText(_staticLayer, 116, 179, auxFlow.UpsCommsLoss ? "---" : plant.UpsOperatingMode.ToString().Replace('_', '/'), 12, auxFlow.UpsCommsLoss ? Amber : TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "UPS-001", onSelectAsset: onSelectAsset);
            string upsStatus = auxFlow.UpsCommsLoss ? "COMMS LOSS" : (upsToAts ? "BRIDGING" : (atsToUps ? "FLOAT CHG" : (upsOutLive ? "125 V" : "0 V")));
            AddText(_staticLayer, 116, 198, upsStatus, 12, auxFlow.UpsCommsLoss ? Amber : (upsToAts ? Teal : (flow.UpsToAtsStandbyFlow ? Amber : (atsToUps ? Sky : (upsOutLive ? Teal : TextMuted)))), bold: true, mono: true, centerX: true, clickable: true, assetId: "UPS-001", onSelectAsset: onSelectAsset);
            AddSwitchSymbol(_staticLayer, 204, 184, ups!, upsCp, onSelectAsset);
        }
        else
        {
            AddRect(_staticLayer, 28, 148, 176, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(_staticLayer, 116, 170, "UPS-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(_staticLayer, 116, 190, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }

        // ---- ATS-001 Box (with embedded switch symbol top-right) ----
        if (atsBuilt)
        {
            var atsCp = BreakerControlPowerEvaluator.Evaluate("ATS-001", plant, healthMap);
            bool auxDead = !auxBusLive && !auxFlow.AtsCommsLoss;
            Brush atsBorder = auxFlow.AtsCommsLoss ? Amber : (auxDead ? Red : SwitchColor(ats!));
            var atsRect = AddRect(_staticLayer, 362, 148, 136, 72, 5, auxDead ? DeadAtsBg : CardBg, atsBorder, 1.8, clickable: true, dash: auxFlow.AtsCommsLoss ? NoFeedersDashPattern : null);
            AttachClick(atsRect, "ATS-001", onSelectAsset, auxFlow.AtsCommsLoss ? "ATS-001: COMMS LOSS | TELEMETRY TIMEOUT" : $"ATS-001: {AssetStateText(ats!)} | Mode: {plant.AtsTransferMode} | Control Power: {atsCp.BackingSensorId} ({atsCp.ReadingDisplay})");
            AddLedDot(_staticLayer, 378, 163, "ATS-001", atsCp, auxFlow.AtsCommsLoss);
            AddText(_staticLayer, 424, 158, "ATS-001", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "ATS-001", onSelectAsset: onSelectAsset);
            AddText(_staticLayer, 430, 179, atsFeedLabel, 12, auxFlow.AtsCommsLoss ? Amber : (auxDead ? Red : Teal), bold: true, mono: true, centerX: true, clickable: true, assetId: "ATS-001", onSelectAsset: onSelectAsset);
            AddText(_staticLayer, 430, 198, auxFlow.AtsCommsLoss ? "---" : plant.AtsTransferMode.ToString().Replace("MANUAL_", "MAN:"), 12, auxFlow.AtsCommsLoss ? Amber : TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "ATS-001", onSelectAsset: onSelectAsset);
            AddSwitchSymbol(_staticLayer, 482, 163, ats!, atsCp, onSelectAsset);
        }
        else
        {
            AddRect(_staticLayer, 362, 148, 136, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(_staticLayer, 430, 170, "ATS-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(_staticLayer, 430, 190, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }

        // ---- GEN-001 -> ATS-001 ----
        bool genForward = !auxFlow.GenCommsLoss && (dslFlow || flow.DieselToAtsStandbyFlow);
        Brush genLineCol = auxFlow.GenCommsLoss ? Amber : (dslFlow ? Teal : (flow.DieselToAtsStandbyFlow ? Amber : NeutralBorder));
        AddFlowLine(_animLayer, 656, 184, 498, 184, genLineCol, 3.0, forwardFlow: genForward, showChevron: true);
        if (genBuilt)
        {
            var genCp = BreakerControlPowerEvaluator.Evaluate("GEN-001", plant, healthMap);
            Brush genBorder = auxFlow.GenCommsLoss ? Amber : SwitchColor(gen!);
            var genRect = AddRect(_staticLayer, 656, 148, 182, 72, 5, CardBg, genBorder, 1.6, clickable: true, dash: auxFlow.GenCommsLoss ? NoFeedersDashPattern : null);
            AttachClick(genRect, "GEN-001", onSelectAsset, auxFlow.GenCommsLoss ? "GEN-001: COMMS LOSS | TELEMETRY TIMEOUT" : $"GEN-001: {AssetStateText(gen!)} | Fuel {plant.DieselFuelReservePct:F0}% | Control Power: {genCp.BackingSensorId} ({genCp.ReadingDisplay})");
            AddLedDot(_staticLayer, 674, 163, "GEN-001", genCp, auxFlow.GenCommsLoss);
            AddText(_staticLayer, 754, 158, auxFlow.GenCommsLoss ? "GEN-001 (---)" : $"GEN-001 ({plant.DieselFuelReservePct:F0}%)", 12, TextPrimary, bold: true, mono: true, centerX: true, clickable: true, assetId: "GEN-001", onSelectAsset: onSelectAsset);
            string genModeText = auxFlow.GenCommsLoss
                ? "---"
                : (plant.DieselSpoolUpTicksRemaining > 0
                    ? "SYNCHRONIZING"
                    : plant.DieselOperatingMode.ToString().Replace('_', '/'));
            AddText(_staticLayer, 747, 179, genModeText, 12, auxFlow.GenCommsLoss ? Amber : TextMuted, bold: false, mono: true, centerX: true, clickable: true, assetId: "GEN-001", onSelectAsset: onSelectAsset);
            if (auxFlow.GenCommsLoss)
            {
                AddText(_staticLayer, 747, 198, "COMMS LOSS", 12, Amber, bold: true, mono: true, centerX: true, clickable: true, assetId: "GEN-001", onSelectAsset: onSelectAsset);
            }
            else
            {
                AddGenBottomTelemetry(
                    _staticLayer,
                    747,
                    198,
                    plant.DieselStarterBatteryVoltageV,
                    genOutLive,
                    dslFlow ? Teal : (flow.DieselToAtsStandbyFlow ? Amber : (genOutLive ? Teal : TextMuted)),
                    onSelectAsset);
            }
            AddSwitchSymbol(_staticLayer, 656, 184, gen!, genCp, onSelectAsset);
        }
        else
        {
            AddRect(_staticLayer, 656, 148, 182, 72, 5, Brushes.Transparent, SlateDead, 1.2, dash: UnbuiltDashPattern);
            AddText(_staticLayer, 747, 170, "GEN-001", 12, TextDim, bold: true, mono: true, centerX: true);
            AddText(_staticLayer, 747, 190, "UNBUILT", 12, TextDim, bold: false, mono: true, centerX: true);
        }
    }

    private static string BuildRenderKey(
        ScadaSnapshot snapshot,
        PlantBessGridState plant,
        IReadOnlyList<ElectricalAssetState> assets,
        AuxSwitchyardFlowState f,
        UiThemeMode mode)
    {
        var sb = new System.Text.StringBuilder(256);
        sb.Append((int)mode).Append('|')
          .Append(f.GetHashCode()).Append('|')
          .Append(plant.AuxBusSource).Append('|')
          .Append(plant.AtsTransferMode).Append('|')
          .Append(plant.UpsOperatingMode).Append('|')
          .Append(plant.DieselOperatingMode).Append('|')
          .Append(plant.DieselSpoolUpTicksRemaining).Append('|')
          .Append(plant.BessSocPct.ToString("F0")).Append('|')
          .Append(plant.UpsChargePct.ToString("F0")).Append('|')
          .Append(plant.DieselFuelReservePct.ToString("F0")).Append('|')
          .Append(plant.DieselStarterBatteryVoltageV.ToString("F1")).Append('|')
          .Append(plant.UpsOutputVoltageV.ToString("F0")).Append('|')
          .Append(plant.DieselOutputVoltageV.ToString("F0")).Append('|')
          .Append(plant.SafeSubstationTelemetry.StationDcBusVoltageV.ToString("F0")).Append('|')
          .Append(snapshot.PlantKpis.TotalOutputMw.ToString("F1"));
        for (int i = 0; i < assets.Count; i++)
        {
            var a = assets[i];
            sb.Append('|').Append(a.AssetId).Append(':')
              .Append(a.BreakerClosed ? '1' : '0')
              .Append(a.LotoLocked ? '1' : '0')
              .Append(IsFaulted(a) ? '1' : '0');
        }
        return sb.ToString();
    }

    private void AddSwitchSymbol(
        Canvas canvas,
        double cx,
        double cy,
        ElectricalAssetState asset,
        BreakerControlPowerResult cp,
        Action<string> onSelectAsset)
    {
        var themePal = ScadaThemeManager.CurrentPalette;
        Brush color = SwitchColor(asset);
        var box = new Rectangle
        {
            Width = 20,
            Height = 20,
            RadiusX = 3,
            RadiusY = 3,
            Fill = asset.LotoLocked ? themePal.LotoZebraBrush : RecessedBg,
            Stroke = asset.LotoLocked ? themePal.LotoBadgeBg : color,
            StrokeThickness = asset.LotoLocked ? 1.8 : 1.6,
            Cursor = Cursors.Hand
        };
        Canvas.SetLeft(box, cx - 10);
        Canvas.SetTop(box, cy - 10);
        AttachClick(box, asset.AssetId, onSelectAsset, $"{asset.AssetId}: {AssetStateText(asset)} | Control Power: {cp.BackingSensorId} ({cp.ReadingDisplay})");
        canvas.Children.Add(box);

        var blade = new Line
        {
            Stroke = asset.LotoLocked ? themePal.LotoBadgeFg : color,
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

        if (asset.LotoLocked)
        {
            var padlock = LotoVisualHelper.CreatePadlockBadge(11.0, themePal);
            Canvas.SetLeft(padlock, cx + 3.0);
            Canvas.SetTop(padlock, cy - 13.0);
            canvas.Children.Add(padlock);
        }
    }

    private static void AddLedDot(Canvas canvas, double cx, double cy, string assetId, BreakerControlPowerResult cp, bool commsLoss = false)
    {
        // IEC 60073 flat 4-color parity: Green energized, Yellow sensor fault, dimmed off when unpowered or on COMMS_LOSS.
        var (fill, stroke) = commsLoss
            ? (IecGreenOff, IecGreenOffRim)
            : cp.State switch
            {
                BreakerControlPowerState.ENERGIZED => (IecGreenLit, IecGreenRim),
                BreakerControlPowerState.SENSOR_FAULT => (IecYellowLit, IecYellowRim),
                _ => (IecGreenOff, IecGreenOffRim)
            };
        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = 1.2,
            ToolTip = commsLoss
                ? $"{assetId} Control Power: COMMS LOSS"
                : $"{assetId} Control Power: {cp.State} ({cp.BackingSensorId}: {cp.ReadingDisplay})"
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
        if (el is Shape shape)
        {
            Brush? restingStroke = shape.Stroke;
            double restingThickness = shape.StrokeThickness;
            shape.MouseEnter += (_, _) =>
            {
                shape.Stroke = Theme.ScadaThemeManager.CurrentPalette.AccentSteel;
                shape.StrokeThickness = Math.Max(restingThickness, 2.2);
            };
            shape.MouseLeave += (_, _) =>
            {
                shape.Stroke = restingStroke;
                shape.StrokeThickness = restingThickness;
            };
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

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);

    private static DoubleCollection FreezeDash(params double[] values) =>
        Theme.ScadaThemePalette.FreezeDash(values);
}
