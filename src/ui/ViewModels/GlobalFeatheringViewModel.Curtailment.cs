using System.Globalization;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed partial class GlobalFeatheringViewModel
{
    private bool _economicCurtailmentEnabled;
    private bool? _pendingEconomicCurtailment;
    private double _economicCurtailmentFloorUsdPerMwh;
    private string _manualPoiCapText = string.Empty;
    private string _curtailmentSummary = "POI Export Cap: 145.0 MW (NONE)";
    private Brush _curtailmentSummaryBrush = PolicyNominalBrush;

    public RelayCommand ApplyEconomicCurtailmentCommand { get; private set; } = null!;
    public RelayCommand SetEconomicCurtailmentEnabledCommand { get; private set; } = null!;
    public RelayCommand ApplyManualPoiCapCommand { get; private set; } = null!;
    public RelayCommand ClearManualPoiCapCommand { get; private set; } = null!;

    public bool EconomicCurtailmentEnabled
    {
        get => _economicCurtailmentEnabled;
        set => SetProperty(ref _economicCurtailmentEnabled, value);
    }

    public double EconomicCurtailmentFloorUsdPerMwh
    {
        get => _economicCurtailmentFloorUsdPerMwh;
        set => SetProperty(ref _economicCurtailmentFloorUsdPerMwh, value);
    }

    public string ManualPoiCapText
    {
        get => _manualPoiCapText;
        set => SetProperty(ref _manualPoiCapText, value);
    }

    public string CurtailmentSummary
    {
        get => _curtailmentSummary;
        private set => SetProperty(ref _curtailmentSummary, value);
    }

    public Brush CurtailmentSummaryBrush
    {
        get => _curtailmentSummaryBrush;
        private set => SetProperty(ref _curtailmentSummaryBrush, value);
    }

    public ActionButtonLifecycleState EconCurtailEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState EconCurtailDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ApplyEconFloorActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState SetPoiCapActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ClearPoiCapActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public ScadaButtonVisualState EconCurtailEnableVisualState => ActionButtonDispatch.ToLegacy(EconCurtailEnableActionState);
    public ScadaButtonVisualState EconCurtailDisableVisualState => ActionButtonDispatch.ToLegacy(EconCurtailDisableActionState);

    private void InitializeCurtailmentControls(ISimulationSessionHost session)
    {
        var plant = session.CurrentSnapshot.PlantBessGrid;
        _economicCurtailmentEnabled = plant.EconomicCurtailmentEnabled;
        _economicCurtailmentFloorUsdPerMwh = plant.EconomicCurtailmentFloorUsdPerMwh;
        _manualPoiCapText = plant.ManualPoiCapMw.HasValue
            ? plant.ManualPoiCapMw.Value.ToString("F1", CultureInfo.InvariantCulture)
            : string.Empty;

        ApplyEconomicCurtailmentCommand = new RelayCommand(_ => ApplyEconomicCurtailmentRule());
        SetEconomicCurtailmentEnabledCommand = new RelayCommand(p => SetEconomicCurtailmentEnabled(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)));
        ApplyManualPoiCapCommand = new RelayCommand(_ => ApplyManualPoiCap(clear: false));
        ClearManualPoiCapCommand = new RelayCommand(_ => ApplyManualPoiCap(clear: true));
    }

    private void RefreshCurtailmentFromSnapshot(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        if (_pendingEconomicCurtailment.HasValue && plant.EconomicCurtailmentEnabled == _pendingEconomicCurtailment.Value)
        {
            _pendingEconomicCurtailment = null;
        }

        bool actualEconCurt = plant.EconomicCurtailmentEnabled;
        bool effEconCurt = _pendingEconomicCurtailment ?? actualEconCurt;
        bool econCurtExec = _pendingEconomicCurtailment.HasValue && _pendingEconomicCurtailment.Value != actualEconCurt;
        var pausedOrExec = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;

        EconCurtailEnableActionState = effEconCurt ? (econCurtExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        EconCurtailDisableActionState = !effEconCurt ? (econCurtExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        ApplyEconFloorActionState = _session.ResolveOneShot("ACTION_BTN:GRID:ECON_CURTAIL:APPLY", "SUB-001", false);
        SetPoiCapActionState = _session.ResolveOneShot("ACTION_BTN:GRID:POI_CAP:SET", "SUB-001", false);
        ClearPoiCapActionState = _session.ResolveOneShot("ACTION_BTN:GRID:POI_CAP:CLEAR", "SUB-001", false);

        string manualCapLabel = plant.ManualPoiCapMw.HasValue ? $"{plant.ManualPoiCapMw.Value:F1} MW" : "NONE";
        CurtailmentSummary =
            $"Active Cause: {plant.ActiveCurtailmentCause}  •  POI Cap: {plant.MaxExportMw:F1} MW (Manual: {manualCapLabel})  •  " +
            $"Econ Floor: {(plant.EconomicCurtailmentEnabled ? $"${plant.EconomicCurtailmentFloorUsdPerMwh:F0}/MWh" : "OFF")}  •  " +
            $"BESS Cap: {plant.BessCapturedCurtailmentMwh:F1} MWh  •  Spilled: {plant.SpilledExcessMwh:F1} MWh";
        CurtailmentSummaryBrush = plant.ActiveCurtailmentCause != CurtailmentCause.NONE ? PolicyWarningBrush : PolicyNominalBrush;

        OnPropertyChanged(nameof(EconCurtailEnableActionState));
        OnPropertyChanged(nameof(EconCurtailDisableActionState));
        OnPropertyChanged(nameof(ApplyEconFloorActionState));
        OnPropertyChanged(nameof(SetPoiCapActionState));
        OnPropertyChanged(nameof(ClearPoiCapActionState));
        OnPropertyChanged(nameof(EconCurtailEnableVisualState));
        OnPropertyChanged(nameof(EconCurtailDisableVisualState));
    }

    private void SetEconomicCurtailmentEnabled(bool enabled)
    {
        EconomicCurtailmentEnabled = enabled;
        ApplyEconomicCurtailmentRule();
    }

    private void ApplyEconomicCurtailmentRule()
    {
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-econ-curt-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_ECONOMIC_CURTAILMENT_RULE,
            Payload: new Dictionary<string, string>
            {
                ["enabled"] = EconomicCurtailmentEnabled ? "true" : "false",
                ["floorUsdPerMwh"] = EconomicCurtailmentFloorUsdPerMwh.ToString(CultureInfo.InvariantCulture)
            }));

        if (res.IsValid)
        {
            _pendingEconomicCurtailment = EconomicCurtailmentEnabled;
            RefreshCurtailmentFromSnapshot(_session.CurrentSnapshot);
            string pendingNote = EconomicCurtailmentEnabled
                ? $"PENDING → Economic Curtailment ENABLED (Floor ${EconomicCurtailmentFloorUsdPerMwh:F0}/MWh)"
                : "PENDING → Economic Curtailment DISABLED";
            CurtailmentSummary = $"{pendingNote}  •  Reconciling on next tick...";
            CurtailmentSummaryBrush = PolicyWarningBrush;
            StatusMessage = $"Economic Curtailment rule queued ({(EconomicCurtailmentEnabled ? $"ON <= ${EconomicCurtailmentFloorUsdPerMwh:F0}/MWh" : "OFF")}).";
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Economic Curtailment rule rejected.";
        }
    }

    private void ApplyManualPoiCap(bool clear)
    {
        string payloadValue = "CLEAR";
        if (!clear)
        {
            if (!double.TryParse(ManualPoiCapText, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedCap) || parsedCap < 0.0)
            {
                StatusMessage = "Enter a valid non-negative Manual POI Cap in MW (or click Clear Cap).";
                return;
            }
            payloadValue = Math.Round(parsedCap, 2).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            ManualPoiCapText = string.Empty;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-manual-poi-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_MANUAL_POI_CAP,
            Payload: new Dictionary<string, string> { ["capMw"] = payloadValue },
            ActionBtnTag: clear ? "ACTION_BTN:GRID:POI_CAP:CLEAR" : "ACTION_BTN:GRID:POI_CAP:SET"));

        if (res.IsValid)
        {
            string pendingNote = clear
                ? "PENDING → Clearing Manual POI Export Cap"
                : $"PENDING → Manual POI Export Cap {payloadValue} MW";
            CurtailmentSummary = $"{pendingNote}  •  Reconciling on next tick...";
            CurtailmentSummaryBrush = PolicyWarningBrush;
            StatusMessage = clear
                ? "Manual POI Export Cap cleared (reconciles on next tick)."
                : $"Manual POI Export Cap set to {payloadValue} MW (reconciles on next tick).";
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Manual POI Cap rejected.";
        }
    }
}
