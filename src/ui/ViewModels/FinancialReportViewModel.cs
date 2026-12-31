using System.Collections.ObjectModel;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record DailyFinancialRowItem(
    int DayNumber,
    string DayLabel,
    string ExportedMwhDisplay,
    string RevenueDisplay,
    string AwardsDisplay,
    string BaseOpexDisplay,
    string MaintDisplay,
    string CapexDisplay,
    string PenaltiesDisplay,
    string NetProfitDisplay,
    Brush NetProfitBrush,
    string ClosingBalanceDisplay,
    string LostCurtailDisplay,
    string LostFaultDisplay,
    string LostLotoDisplay,
    DailyFinancialSummary RawSummary);

public sealed class FinancialReportViewModel : ObservableBase
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush CriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush InfoBrush => ScadaThemeManager.CurrentPalette.AccentInfo;

    private readonly ISimulationSessionHost _session;
    private string _cashBalanceDisplay = "$0";
    private string _totalRevenueDisplay = "$0";
    private string _totalOpexMaintDisplay = "$0";
    private string _totalCapexDisplay = "$0";
    private string _totalPenaltiesDisplay = "$0";
    private string _totalNetProfitDisplay = "$0";
    private Brush _totalNetProfitBrush = NominalBrush;
    private string _spotPriceDisplay = "$0/MWh";
    private string _lostSummaryLine = string.Empty;
    private string _bessCaptureVsSpillLine = string.Empty;
    private string _lostWindDeficitLabel = "Wind Deficit: 0.00 MWh";
    private string _lostAgcLabel = "Grid Curtail (AGC): 0.00 MWh";
    private string _lostTxCongLabel = "TX Congestion: 0.00 MWh";
    private string _lostEconLabel = "Econ Curtail: 0.00 MWh";
    private string _lostCurtailLabel = "0.0 MWh";
    private string _lostFaultLabel = "0.0 MWh";
    private string _lostLotoLabel = "0.0 MWh";
    private double _lostWindDeficitPct;
    private double _lostAgcPct;
    private double _lostTxCongPct;
    private double _lostEconPct;
    private double _lostCurtailPct;
    private double _lostFaultPct;
    private double _lostLotoPct;
    private string _selectedDayDetail = "Double-click any day in the ledger to view detailed P&L & lost-MWh breakdown.";

    public FinancialReportViewModel(ISimulationSessionHost session)
    {
        _session = session;
        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public ObservableCollection<DailyFinancialRowItem> DailyRows { get; } = new();

    public string CashBalanceDisplay { get => _cashBalanceDisplay; private set => SetProperty(ref _cashBalanceDisplay, value); }
    public string TotalRevenueDisplay { get => _totalRevenueDisplay; private set => SetProperty(ref _totalRevenueDisplay, value); }
    public string TotalOpexMaintDisplay { get => _totalOpexMaintDisplay; private set => SetProperty(ref _totalOpexMaintDisplay, value); }
    public string TotalCapexDisplay { get => _totalCapexDisplay; private set => SetProperty(ref _totalCapexDisplay, value); }
    public string TotalPenaltiesDisplay { get => _totalPenaltiesDisplay; private set => SetProperty(ref _totalPenaltiesDisplay, value); }
    public string TotalNetProfitDisplay { get => _totalNetProfitDisplay; private set => SetProperty(ref _totalNetProfitDisplay, value); }
    public Brush TotalNetProfitBrush { get => _totalNetProfitBrush; private set => SetProperty(ref _totalNetProfitBrush, value); }
    public string SpotPriceDisplay { get => _spotPriceDisplay; private set => SetProperty(ref _spotPriceDisplay, value); }
    public string LostSummaryLine { get => _lostSummaryLine; private set => SetProperty(ref _lostSummaryLine, value); }
    public string BessCaptureVsSpillLine { get => _bessCaptureVsSpillLine; private set => SetProperty(ref _bessCaptureVsSpillLine, value); }
    public string LostWindDeficitLabel { get => _lostWindDeficitLabel; private set => SetProperty(ref _lostWindDeficitLabel, value); }
    public string LostAgcLabel { get => _lostAgcLabel; private set => SetProperty(ref _lostAgcLabel, value); }
    public string LostTxCongLabel { get => _lostTxCongLabel; private set => SetProperty(ref _lostTxCongLabel, value); }
    public string LostEconLabel { get => _lostEconLabel; private set => SetProperty(ref _lostEconLabel, value); }
    public string LostCurtailLabel { get => _lostCurtailLabel; private set => SetProperty(ref _lostCurtailLabel, value); }
    public string LostFaultLabel { get => _lostFaultLabel; private set => SetProperty(ref _lostFaultLabel, value); }
    public string LostLotoLabel { get => _lostLotoLabel; private set => SetProperty(ref _lostLotoLabel, value); }
    public double LostWindDeficitPct { get => _lostWindDeficitPct; private set => SetProperty(ref _lostWindDeficitPct, value); }
    public double LostAgcPct { get => _lostAgcPct; private set => SetProperty(ref _lostAgcPct, value); }
    public double LostTxCongPct { get => _lostTxCongPct; private set => SetProperty(ref _lostTxCongPct, value); }
    public double LostEconPct { get => _lostEconPct; private set => SetProperty(ref _lostEconPct, value); }
    public double LostCurtailPct { get => _lostCurtailPct; private set => SetProperty(ref _lostCurtailPct, value); }
    public double LostFaultPct { get => _lostFaultPct; private set => SetProperty(ref _lostFaultPct, value); }
    public double LostLotoPct { get => _lostLotoPct; private set => SetProperty(ref _lostLotoPct, value); }
    public string SelectedDayDetail { get => _selectedDayDetail; set => SetProperty(ref _selectedDayDetail, value); }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        var ledger = _session.GetDailyFinancialLedger();
        double ledgerCash = _session.GetLedgerCashBalanceUsd();

        CashBalanceDisplay = $"${ledgerCash:N0}";
        string importSuffix = plant.PoiImportMw > 0.05
            ? (plant.SpotPriceUsdPerMwh < 0.0
                ? $"  •  POI Import: {plant.PoiImportMw:F2} MW (Neg-LMP Rev +${plant.PoiImportMw * Math.Abs(plant.SpotPriceUsdPerMwh):N0}/hr)"
                : $"  •  POI Import: {plant.PoiImportMw:F2} MW")
            : string.Empty;
        SpotPriceDisplay = $"Live Spot: ${plant.SpotPriceUsdPerMwh:F2}/MWh ({plant.SeasonPreset})  •  POI Export: {plant.PoiExportMw:F2} MW{importSuffix}  •  Ext Grid Feed: {plant.ExternalGridFeedMw:F2} MW";

        double sumRev = ledger.Sum(static d => d.RevenueUsd);
        double sumPtc = ledger.Sum(static d => d.PtcRevenueUsd);
        double sumRec = ledger.Sum(static d => d.RecRevenueUsd);
        double sumAwards = ledger.Sum(static d => d.ContractAwardsUsd);
        double sumBase = ledger.Sum(static d => d.BaseAndPayrollOpexUsd);
        double sumMaint = ledger.Sum(static d => d.MaintenanceSpendUsd);
        double sumCapex = ledger.Sum(static d => d.CapexSpendUsd);
        double sumPen = ledger.Sum(static d => d.PenaltiesUsd);
        double sumAdj = ledger.Sum(static d => d.CashAdjustmentsUsd);
        double sumNet = Math.Round(sumRev + sumAwards + sumAdj - sumBase - sumMaint - sumCapex - sumPen, 2);

        TotalRevenueDisplay = $"${sumRev:N0}";
        TotalOpexMaintDisplay = $"${(sumBase + sumMaint):N0}";
        TotalCapexDisplay = $"${sumCapex:N0}";
        TotalPenaltiesDisplay = $"${sumPen:N0}";
        TotalNetProfitDisplay = sumNet >= 0 ? $"+${sumNet:N0}" : $"-${Math.Abs(sumNet):N0}";
        TotalNetProfitBrush = sumNet >= 0 ? NominalBrush : CriticalBrush;
        if (sumPtc > 0.01 || sumRec > 0.01 || sumAwards > 0.01)
        {
            SpotPriceDisplay += $"  •  PTC: ${sumPtc:N0}  •  REC: ${sumRec:N0}  •  Awards: ${sumAwards:N0}";
        }

        double windDef = plant.LostMwhByWindDeficit;
        double agc = plant.LostMwhByAgcCurtailment;
        double txCong = plant.LostMwhByTransmissionCongestion;
        double econ = plant.LostMwhByEconomicCurtailment;
        double curt = plant.LostMwhByCurtailment;
        double fault = plant.LostMwhByFaultDerate;
        double loto = plant.LostMwhByMaintenanceLoto;
        double totalOperationalLost = curt + fault + loto;
        double totalAllBuckets = windDef + agc + txCong + econ + fault + loto;
        double estLostUsd = totalOperationalLost * Math.Max(20.0, plant.SpotPriceUsdPerMwh);

        double sumImportMwh = ledger.Sum(static d => d.ImportedMwh);
        double sumGridImportRev = ledger.Sum(static d => d.GridImportRevenueUsd);
        string negLmpNote = sumGridImportRev > 0.005
            ? $"  •  Neg-LMP Grid Import Rev: +${sumGridImportRev:N0} ({sumImportMwh:F2} MWh)"
            : string.Empty;
        LostSummaryLine = $"Operational Lost Generation (excl. Wind Deficit): {totalOperationalLost:F2} MWh (~${estLostUsd:N0})  •  Total Capacity Gap (6 Buckets): {totalAllBuckets:F2} MWh";
        BessCaptureVsSpillLine = $"Excess Wind Routing: BESS Captured {plant.BessCapturedCurtailmentMwh:F2} MWh  •  Unstored Spilled Excess {plant.SpilledExcessMwh:F2} MWh{negLmpNote}  •  POI Ramp Violations: {plant.RampRateViolationCount}";
        LostWindDeficitLabel = $"Wind Deficit: {windDef:F2} MWh";
        LostAgcLabel = $"Grid Curtail (AGC): {agc:F2} MWh";
        LostTxCongLabel = $"TX Congestion: {txCong:F2} MWh";
        LostEconLabel = $"Econ Curtail: {econ:F2} MWh";
        LostCurtailLabel = $"Curtailment: {curt:F2} MWh";
        LostFaultLabel = $"Fault / Derate: {fault:F2} MWh";
        LostLotoLabel = $"Maintenance / LOTO: {loto:F2} MWh";

        double denom = Math.Max(0.001, totalAllBuckets);
        LostWindDeficitPct = totalAllBuckets > 0 ? Math.Round((windDef / denom) * 100.0, 1) : 0.0;
        LostAgcPct = totalAllBuckets > 0 ? Math.Round((agc / denom) * 100.0, 1) : 0.0;
        LostTxCongPct = totalAllBuckets > 0 ? Math.Round((txCong / denom) * 100.0, 1) : 0.0;
        LostEconPct = totalAllBuckets > 0 ? Math.Round((econ / denom) * 100.0, 1) : 0.0;
        LostCurtailPct = totalOperationalLost > 0 ? Math.Round((curt / Math.Max(0.001, totalOperationalLost)) * 100.0, 1) : 0.0;
        LostFaultPct = totalAllBuckets > 0 ? Math.Round((fault / denom) * 100.0, 1) : 0.0;
        LostLotoPct = totalAllBuckets > 0 ? Math.Round((loto / denom) * 100.0, 1) : 0.0;

        var nextRows = new List<DailyFinancialRowItem>(ledger.Count);
        foreach (var d in ledger)
        {
            nextRows.Add(new DailyFinancialRowItem(
                DayNumber: d.DayNumber,
                DayLabel: $"Day {d.DayNumber}",
                ExportedMwhDisplay: $"{d.ExportedMwh:F2}",
                RevenueDisplay: $"${d.RevenueUsd:N0}",
                AwardsDisplay: $"${d.ContractAwardsUsd:N0}",
                BaseOpexDisplay: $"${d.BaseAndPayrollOpexUsd:N0}",
                MaintDisplay: $"${d.MaintenanceSpendUsd:N0}",
                CapexDisplay: $"${d.CapexSpendUsd:N0}",
                PenaltiesDisplay: $"${d.PenaltiesUsd:N0}",
                NetProfitDisplay: d.NetProfitUsd >= 0 ? $"+${d.NetProfitUsd:N0}" : $"-${Math.Abs(d.NetProfitUsd):N0}",
                NetProfitBrush: d.NetProfitUsd >= 0 ? NominalBrush : CriticalBrush,
                ClosingBalanceDisplay: $"${d.ClosingCashBalanceUsd:N0}",
                LostCurtailDisplay: $"{d.LostMwhCurtailment:F2}",
                LostFaultDisplay: $"{d.LostMwhFaultDerate:F2}",
                LostLotoDisplay: $"{d.LostMwhMaintenanceLoto:F2}",
                RawSummary: d));
        }

        for (int i = 0; i < nextRows.Count; i++)
        {
            if (i < DailyRows.Count)
            {
                if (!EqualityComparer<DailyFinancialRowItem>.Default.Equals(DailyRows[i], nextRows[i]))
                {
                    DailyRows[i] = nextRows[i];
                }
            }
            else
            {
                DailyRows.Add(nextRows[i]);
            }
        }
        while (DailyRows.Count > nextRows.Count)
        {
            DailyRows.RemoveAt(DailyRows.Count - 1);
        }
    }

    public void InspectDay(DailyFinancialRowItem row)
    {
        var d = row.RawSummary;
        string adjNote = Math.Abs(d.CashAdjustmentsUsd) >= 0.01
            ? $" | Adj {(d.CashAdjustmentsUsd >= 0 ? "+" : "-")}${Math.Abs(d.CashAdjustmentsUsd):N2}"
            : string.Empty;
        string importNote = d.ImportedMwh > 0.001 || d.GridImportRevenueUsd > 0.005
            ? $" | Grid Import {d.ImportedMwh:F2} MWh{(d.GridImportRevenueUsd > 0.005 ? $" (+${d.GridImportRevenueUsd:N2} Neg-LMP Rev)" : string.Empty)}"
            : string.Empty;
        string incentiveNote = (d.PtcRevenueUsd > 0.01 || d.RecRevenueUsd > 0.01 || d.ContractAwardsUsd > 0.01)
            ? $" (PTC ${d.PtcRevenueUsd:N2} / REC ${d.RecRevenueUsd:N2}) | Awards ${d.ContractAwardsUsd:N2}"
            : string.Empty;
        SelectedDayDetail =
            $"Day {d.DayNumber} P&L: Export {d.ExportedMwh:F2} MWh{importNote} | Rev ${d.RevenueUsd:N2}{incentiveNote} | CapEx ${d.CapexSpendUsd:N2}{adjNote} | Net {(d.NetProfitUsd >= 0 ? "+" : "-")}${Math.Abs(d.NetProfitUsd):N2} | Balance ${d.ClosingCashBalanceUsd:N2} | " +
            $"Lost MWh: Wind {d.LostMwhWindDeficit:F2} / AGC {d.LostMwhAgcCurtailment:F2} / TX {d.LostMwhTransmissionCongestion:F2} / Econ {d.LostMwhEconomicCurtailment:F2} / Fault {d.LostMwhFaultDerate:F2} / LOTO {d.LostMwhMaintenanceLoto:F2}";
    }

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
