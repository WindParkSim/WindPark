using System.Collections.ObjectModel;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record ActiveContractSlotRow(
    string ContractId,
    string Title,
    string TrackBadge,
    string StatusBadge,
    string ProgressDisplay,
    double ProgressPct,
    string PayoutDisplay,
    Brush StatusBrush);

public sealed record ContractCatalogRow(
    string ContractId,
    string Title,
    string IssuingAuthority,
    ContractTrack Track,
    string TrackBadge,
    string ModeDisplay,
    string AvailabilityDisplay,
    string PayoutDisplay,
    string Description,
    bool CanAccept,
    string? BlockReason,
    int TargetTier,
    Brush StatusBrush);

public sealed record CompletedContractHistoryRow(
    string ContractId,
    string Title,
    string TrackBadge,
    string TierDisplay,
    string CompletedDayDisplay,
    string PayoutDisplay);

public sealed class ContractsViewModel : ObservableBase
{
    private readonly ISimulationSessionHost _session;
    private string _slotCountSummary = "0/3 Active Slots";
    private string _headerSubline = "Opt-in Government Grants, Municipal Awards & Financial Awards";
    private string _statusText = "Select any contract to view details or enroll.";
    private string _statusBadgeText = "READY";
    private string _epaTelemetryNote = string.Empty;
    private ContractCatalogRow? _selectedContract;
    private bool _hasGrantsManager;

    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush InfoBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextMuted;

    public ContractsViewModel(ISimulationSessionHost session)
    {
        _session = session;
        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public ObservableCollection<ActiveContractSlotRow> ActiveSlots { get; } = new();
    public ObservableCollection<ContractCatalogRow> GovernmentRows { get; } = new();
    public ObservableCollection<ContractCatalogRow> MunicipalRows { get; } = new();
    public ObservableCollection<ContractCatalogRow> FinancialRows { get; } = new();
    public ObservableCollection<CompletedContractHistoryRow> CompletedRows { get; } = new();

    public string SlotCountSummary { get => _slotCountSummary; private set => SetProperty(ref _slotCountSummary, value); }
    public string HeaderSubline { get => _headerSubline; private set => SetProperty(ref _headerSubline, value); }
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    public string StatusBadgeText { get => _statusBadgeText; private set => SetProperty(ref _statusBadgeText, value); }
    public string EpaTelemetryNote { get => _epaTelemetryNote; private set => SetProperty(ref _epaTelemetryNote, value); }

    public ContractCatalogRow? SelectedContract
    {
        get => _selectedContract;
        set
        {
            if (SetProperty(ref _selectedContract, value))
            {
                OnPropertyChanged(nameof(SelectedTitle));
                OnPropertyChanged(nameof(SelectedAuthority));
                OnPropertyChanged(nameof(SelectedDescription));
                OnPropertyChanged(nameof(SelectedPayoutDisplay));
                OnPropertyChanged(nameof(SelectedAvailabilityNote));
                OnPropertyChanged(nameof(CanAcceptSelected));
            }
        }
    }

    public string SelectedTitle => _selectedContract?.Title ?? "Select a contract";
    public string SelectedAuthority => _selectedContract is not null
        ? $"{_selectedContract.IssuingAuthority}  |  {_selectedContract.TrackBadge}  |  {_selectedContract.ModeDisplay}"
        : "No contract selected";
    public string SelectedDescription => _selectedContract?.Description ?? "Choose an entry from the Government Grants, Municipal Awards, or Financial Awards tabs to inspect eligibility and payout terms.";
    public string SelectedPayoutDisplay => _selectedContract?.PayoutDisplay ?? "$0";
    public string SelectedAvailabilityNote => _selectedContract is null
        ? string.Empty
        : (_selectedContract.CanAccept ? "Eligible for enrollment in an open active slot." : (_selectedContract.BlockReason ?? _selectedContract.AvailabilityDisplay));
    public bool CanAcceptSelected => _selectedContract?.CanAccept == true;

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        var contracts = plant.SafeContractsState;
        var wx = snapshot.WeatherSite;
        var accessMode = wx.SiteAccessMode;
        bool residentialNoisePermit = wx.EffectiveResidentialNoisePermitEnabled;
        bool batActivityEnabled = wx.EffectiveBatActivityEnabled;
        int currentDay = Math.Max(1, wx.DayNumber);
        int commissionedTurbines = snapshot.TurbineFleet.Turbines.Count;
        _hasGrantsManager = plant.HasPlantUpgrade("HQ_GRANTS_MANAGER");
        double govMult = _hasGrantsManager ? 1.10 : 1.0;

        var active = contracts.SafeActiveSlots;
        SlotCountSummary = $"{active.Count}/{ContractsState.MaxConcurrentSlots} Active Slots";
        HeaderSubline = $"Day {currentDay}  •  Cash: ${_session.GetLedgerCashBalanceUsd():N0}  •  Commissioned Turbines: {commissionedTurbines}  •  Active Slots: {active.Count}/{ContractsState.MaxConcurrentSlots}";

        EpaTelemetryNote = residentialNoisePermit && commissionedTurbines > 0
            ? (contracts.AnyAcousticSensorOffline
                ? $"Fleet Peak Acoustic: {contracts.FleetPeakAcousticDba:F1} dB(A) ({contracts.FleetPeakAcousticUnitId ?? "-"})  •  SENSOR OFFLINE HOLD"
                : $"Fleet Peak Acoustic: {contracts.FleetPeakAcousticDba:F1} dB(A) ({contracts.FleetPeakAcousticUnitId ?? "-"})")
            : string.Empty;

        // 1. Active slots strip
        var nextActive = new List<ActiveContractSlotRow>(active.Count);
        foreach (var slot in active)
        {
            var spec = ContractCatalog.Find(slot.ContractId);
            if (spec is null) continue;
            double basePay = spec.ResolveBasePayoutUsd(slot.TargetTier);
            double totalPay = spec.Track == ContractTrack.GOVERNMENT_GRANT && _hasGrantsManager
                ? Math.Round(basePay * govMult, 2)
                : basePay;
            double pct = slot.TargetValue > 0.001
                ? Math.Clamp((slot.ProgressValue / slot.TargetValue) * 100.0, 0.0, 100.0)
                : 0.0;
            bool isHold = slot.Status == ContractSlotStatus.SENSOR_OFFLINE_HOLD;
            nextActive.Add(new ActiveContractSlotRow(
                ContractId: spec.ContractId,
                Title: spec.Title,
                TrackBadge: FormatTrackBadge(spec.Track),
                StatusBadge: isHold ? "SENSOR HOLD" : (spec.Tiers is { Count: > 0 } ? $"TIER {slot.TargetTier}" : "ACTIVE"),
                ProgressDisplay: slot.StatusDetail ?? $"{slot.ProgressValue:F0}/{slot.TargetValue:F0}",
                ProgressPct: Math.Round(pct, 1),
                PayoutDisplay: FormatPayout(spec.Track, basePay, totalPay, _hasGrantsManager),
                StatusBrush: isHold ? WarningBrush : InfoBrush));
        }
        SyncInPlace(ActiveSlots, nextActive);

        // 2. Track browser lists (filtered strictly by map ONSHORE/OFFSHORE access)
        var gov = new List<ContractCatalogRow>();
        var mun = new List<ContractCatalogRow>();
        var fin = new List<ContractCatalogRow>();

        bool slotsFull = active.Count >= ContractsState.MaxConcurrentSlots;
        foreach (var spec in ContractCatalog.All)
        {
            if (!spec.IsApplicableToSite(accessMode, residentialNoisePermit, batActivityEnabled)) continue;

            bool isActive = active.Any(s => string.Equals(s.ContractId, spec.ContractId, StringComparison.OrdinalIgnoreCase));
            bool isCompleted = contracts.SafeCompletedContractIds.Contains(spec.ContractId, StringComparer.OrdinalIgnoreCase);
            bool onCooldown = contracts.SafeCooldownUntilDayByContractId.TryGetValue(spec.ContractId, out int readyDay) && currentDay < readyDay;
            int doneTier = contracts.SafeCompletedTierByContractId.GetValueOrDefault(spec.ContractId, 0);
            int targetTier = spec.RepeatMode == ContractRepeatMode.TIERED && spec.Tiers is { Count: > 0 }
                ? (doneTier >= spec.Tiers.Count ? spec.Tiers.Count : doneTier + 1)
                : 1;

            bool canAccept = !isActive && !isCompleted && !onCooldown && !slotsFull;
            string statusText;
            string? blockReason = null;
            Brush statusBrush;
            if (isActive)
            {
                statusText = "ACTIVE";
                blockReason = "Already enrolled in an active slot.";
                statusBrush = InfoBrush;
            }
            else if (isCompleted)
            {
                statusText = "COMPLETED";
                blockReason = "One-time contract already completed.";
                statusBrush = NominalBrush;
            }
            else if (onCooldown)
            {
                int rem = Math.Max(1, readyDay - currentDay);
                statusText = $"COOLDOWN ({rem}d)";
                blockReason = $"Re-enrollment available in {rem} day(s) (Day {readyDay}).";
                statusBrush = WarningBrush;
            }
            else if (slotsFull)
            {
                statusText = "SLOTS FULL";
                blockReason = $"All {ContractsState.MaxConcurrentSlots} active contract slots are occupied.";
                statusBrush = MutedBrush;
            }
            else
            {
                statusText = spec.MinCommissionedTurbines > commissionedTurbines
                    ? $"AVAILABLE (MIN {spec.MinCommissionedTurbines} UNITS)"
                    : "AVAILABLE";
                statusBrush = NominalBrush;
            }

            double basePay = spec.ResolveBasePayoutUsd(targetTier);
            double totalPay = spec.Track == ContractTrack.GOVERNMENT_GRANT && _hasGrantsManager
                ? Math.Round(basePay * govMult, 2)
                : basePay;

            string modeLabel = spec.RepeatMode switch
            {
                ContractRepeatMode.ONE_TIME => "One-Time",
                ContractRepeatMode.TIERED => $"Tier {targetTier}/{spec.Tiers?.Count ?? 1}",
                _ => $"Repeatable ({spec.CooldownDays}d cd)"
            };

            var row = new ContractCatalogRow(
                ContractId: spec.ContractId,
                Title: spec.Title,
                IssuingAuthority: spec.IssuingAuthority,
                Track: spec.Track,
                TrackBadge: FormatTrackBadge(spec.Track),
                ModeDisplay: modeLabel,
                AvailabilityDisplay: statusText,
                PayoutDisplay: FormatPayout(spec.Track, basePay, totalPay, _hasGrantsManager),
                Description: spec.Description,
                CanAccept: canAccept,
                BlockReason: blockReason,
                TargetTier: targetTier,
                StatusBrush: statusBrush);

            switch (spec.Track)
            {
                case ContractTrack.GOVERNMENT_GRANT: gov.Add(row); break;
                case ContractTrack.MUNICIPAL_AWARD: mun.Add(row); break;
                default: fin.Add(row); break;
            }
        }

        SyncInPlace(GovernmentRows, gov);
        SyncInPlace(MunicipalRows, mun);
        SyncInPlace(FinancialRows, fin);

        // Keep selected row synced with fresh eligibility/payout
        if (_selectedContract is not null)
        {
            string selId = _selectedContract.ContractId;
            var refreshed = gov.Concat(mun).Concat(fin)
                .FirstOrDefault(r => string.Equals(r.ContractId, selId, StringComparison.OrdinalIgnoreCase));
            SelectedContract = refreshed;
        }
        else if (gov.Count > 0)
        {
            SelectedContract = gov[0];
        }

        // 3. Completed history
        var nextHist = new List<CompletedContractHistoryRow>(contracts.SafeCompletedHistory.Count);
        foreach (var h in contracts.SafeCompletedHistory)
        {
            string payText = h.BonusPayoutUsd > 0.01
                ? $"${h.TotalPayoutUsd:N0} (Base ${h.BasePayoutUsd:N0} + ${h.BonusPayoutUsd:N0})"
                : $"${h.TotalPayoutUsd:N0}";
            nextHist.Add(new CompletedContractHistoryRow(
                ContractId: h.ContractId,
                Title: h.Title,
                TrackBadge: FormatTrackBadge(h.Track),
                TierDisplay: $"Tier {h.CompletedTier}",
                CompletedDayDisplay: $"Day {h.CompletedDay}",
                PayoutDisplay: payText));
        }
        SyncInPlace(CompletedRows, nextHist);

        StatusBadgeText = active.Any(static s => s.Status == ContractSlotStatus.SENSOR_OFFLINE_HOLD)
            ? "HOLD"
            : $"{active.Count}/3";
    }

    public void AcceptSelected()
    {
        if (_selectedContract is null || !_selectedContract.CanAccept)
        {
            return;
        }

        var env = new CommandEnvelope(
            CommandId: $"cont-acc-{_selectedContract.ContractId}-{Guid.NewGuid():N}"[..32],
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "ADM-001",
            CommandType: CommandType.ACCEPT_CONTRACT,
            Payload: new Dictionary<string, string> { ["contractId"] = _selectedContract.ContractId });
        var result = _session.SubmitCommand(env);
        StatusText = result.IsValid
            ? $"Enrollment submitted: {_selectedContract.Title}."
            : $"Enrollment rejected: {result.RejectionReason}";
    }

    public void AbandonContract(string contractId, string title)
    {
        var env = new CommandEnvelope(
            CommandId: $"cont-abn-{contractId}-{Guid.NewGuid():N}"[..32],
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "ADM-001",
            CommandType: CommandType.ABANDON_CONTRACT,
            Payload: new Dictionary<string, string> { ["contractId"] = contractId });
        var result = _session.SubmitCommand(env);
        StatusText = result.IsValid
            ? $"Abandoned {title}. 7-day re-enrollment cooldown applied."
            : $"Abandon rejected: {result.RejectionReason}";
    }

    private static string FormatTrackBadge(ContractTrack track) => track switch
    {
        ContractTrack.GOVERNMENT_GRANT => "GOV GRANT",
        ContractTrack.MUNICIPAL_AWARD => "MUNICIPAL",
        _ => "FINANCIAL"
    };

    private static string FormatPayout(ContractTrack track, double basePay, double totalPay, bool hasGrantsManager)
    {
        if (track == ContractTrack.GOVERNMENT_GRANT && hasGrantsManager && totalPay > basePay + 0.01)
        {
            return $"${totalPay:N0} (+10%)";
        }
        return $"${basePay:N0}";
    }

    private static void SyncInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            if (i < target.Count)
            {
                if (!EqualityComparer<T>.Default.Equals(target[i], next[i]))
                {
                    target[i] = next[i];
                }
            }
            else
            {
                target.Add(next[i]);
            }
        }
        while (target.Count > next.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }
}
