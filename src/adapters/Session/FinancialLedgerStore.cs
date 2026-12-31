using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Adapters.Session;

/// <summary>
/// Thread-safe, bounded 60-day daily P&amp;L, CapEx, cash-balance, and Lost-MWh attribution ledger.
/// Maintains exact 1:1 accounting identity:
///   CurrentCashBalanceUsd == OpeningCashBalanceUsd + Sum(RetainedDays.NetProfitUsd)
/// where OpeningCashBalanceUsd rolls forward automatically whenever days older than 60 are evicted.
/// </summary>
public sealed class FinancialLedgerStore
{
    public const int MaxDaysRetained = 60;

    private readonly object _lock = new();
    private readonly List<DailyFinancialSummary> _days = new();
    private double _openingCashBalanceUsd;
    private double _currentCashBalanceUsd;
    private double _prevLostCurtailMwh;
    private double _prevLostFaultMwh;
    private double _prevLostLotoMwh;
    private double _prevLostWindMwh;
    private double _prevLostAgcMwh;
    private double _prevLostTxMwh;
    private double _prevLostEconMwh;
    private double _prevSpilledMwh;
    private double _prevBessCapMwh;
    private bool _hasBaseline;

    /// <summary>
    /// Carried-forward cash balance immediately prior to the oldest day retained in the 60-day ledger window.
    /// </summary>
    public double OpeningCashBalanceUsd
    {
        get { lock (_lock) { return _openingCashBalanceUsd; } }
    }

    /// <summary>
    /// Authoritative account cash balance derived strictly from OpeningCashBalanceUsd + all ledger entries.
    /// </summary>
    public double CurrentCashBalanceUsd
    {
        get { lock (_lock) { return _currentCashBalanceUsd; } }
    }

    public void InitializeBaseline(PlantBessGridState plant)
    {
        lock (_lock)
        {
            _days.Clear();
            _openingCashBalanceUsd = Math.Round(plant.CashBalanceUsd, 2);
            _currentCashBalanceUsd = _openingCashBalanceUsd;
            _prevLostCurtailMwh = plant.LostMwhByCurtailment;
            _prevLostFaultMwh = plant.LostMwhByFaultDerate;
            _prevLostLotoMwh = plant.LostMwhByMaintenanceLoto;
            _prevLostWindMwh = plant.LostMwhByWindDeficit;
            _prevLostAgcMwh = plant.LostMwhByAgcCurtailment;
            _prevLostTxMwh = plant.LostMwhByTransmissionCongestion;
            _prevLostEconMwh = plant.LostMwhByEconomicCurtailment;
            _prevSpilledMwh = plant.SpilledExcessMwh;
            _prevBessCapMwh = plant.BessCapturedCurtailmentMwh;
            _hasBaseline = true;
        }
    }

    public void RecordTick(
        int dayNumber,
        int stepMinutes,
        PlantBessGridState plant,
        IReadOnlyList<EventEnvelope> tickEvents)
    {
        _ = tickEvents; // Engine-settled buckets on PlantBessGridState are the single authoritative source (zero 1-tick skew/double-count).

        int day = Math.Max(1, dayNumber);
        double tickHours = Math.Max(1, stepMinutes) / 60.0;
        double exportedMwh = Math.Max(0.0, plant.PoiExportMw) * tickHours;
        double importedMwh = Math.Max(0.0, plant.PoiImportMw) * tickHours;
        double gridImportRevenueUsd = plant.TickGridImportCostUsd < 0.0
            ? Math.Round(-plant.TickGridImportCostUsd, 2)
            : 0.0;

        double revenue = Math.Round(plant.TickRevenueUsd, 2);
        double ptcRevenue = Math.Round(Math.Max(0.0, plant.TickPtcRevenueUsd), 2);
        double recRevenue = Math.Round(Math.Max(0.0, plant.TickRecRevenueUsd), 2);
        double contractAwards = Math.Round(Math.Max(0.0, plant.TickContractAwardUsd), 2);
        bool hasExplicitBuckets = plant.TickBaseAndPayrollOpexUsd > 0.0
            || plant.TickMaintenanceUsd > 0.0
            || plant.TickCapexUsd > 0.0
            || plant.TickPenaltyUsd > 0.0
            || contractAwards > 0.0
            || Math.Abs(plant.TickCashAdjustmentUsd) > 0.0001;

        double baseAndPayrollOpex = hasExplicitBuckets
            ? Math.Round(Math.Max(0.0, plant.TickBaseAndPayrollOpexUsd), 2)
            : Math.Round(Math.Max(0.0, plant.TickOpexUsd), 2);
        double maintSpend = hasExplicitBuckets
            ? Math.Round(Math.Max(0.0, plant.TickMaintenanceUsd), 2)
            : 0.0;
        double capexSpend = hasExplicitBuckets
            ? Math.Round(Math.Max(0.0, plant.TickCapexUsd), 2)
            : 0.0;
        double penalties = hasExplicitBuckets
            ? Math.Round(Math.Max(0.0, plant.TickPenaltyUsd), 2)
            : 0.0;
        double adjustments = hasExplicitBuckets
            ? Math.Round(plant.TickCashAdjustmentUsd, 2)
            : 0.0;

        double tickNet = Math.Round(revenue + contractAwards + adjustments - baseAndPayrollOpex - maintSpend - capexSpend - penalties, 2);

        lock (_lock)
        {
            if (!_hasBaseline)
            {
                _openingCashBalanceUsd = Math.Round(plant.CashBalanceUsd - tickNet, 2);
                _currentCashBalanceUsd = _openingCashBalanceUsd;
                _prevLostCurtailMwh = plant.LostMwhByCurtailment;
                _prevLostFaultMwh = plant.LostMwhByFaultDerate;
                _prevLostLotoMwh = plant.LostMwhByMaintenanceLoto;
                _prevLostWindMwh = plant.LostMwhByWindDeficit;
                _prevLostAgcMwh = plant.LostMwhByAgcCurtailment;
                _prevLostTxMwh = plant.LostMwhByTransmissionCongestion;
                _prevLostEconMwh = plant.LostMwhByEconomicCurtailment;
                _prevSpilledMwh = plant.SpilledExcessMwh;
                _prevBessCapMwh = plant.BessCapturedCurtailmentMwh;
                _hasBaseline = true;
            }

            _currentCashBalanceUsd = Math.Round(_currentCashBalanceUsd + tickNet, 2);

            double dCurt = Math.Max(0.0, plant.LostMwhByCurtailment - _prevLostCurtailMwh);
            double dFault = Math.Max(0.0, plant.LostMwhByFaultDerate - _prevLostFaultMwh);
            double dLoto = Math.Max(0.0, plant.LostMwhByMaintenanceLoto - _prevLostLotoMwh);
            double dWind = Math.Max(0.0, plant.LostMwhByWindDeficit - _prevLostWindMwh);
            double dAgc = Math.Max(0.0, plant.LostMwhByAgcCurtailment - _prevLostAgcMwh);
            double dTx = Math.Max(0.0, plant.LostMwhByTransmissionCongestion - _prevLostTxMwh);
            double dEcon = Math.Max(0.0, plant.LostMwhByEconomicCurtailment - _prevLostEconMwh);
            double dSpill = Math.Max(0.0, plant.SpilledExcessMwh - _prevSpilledMwh);
            double dBessCap = Math.Max(0.0, plant.BessCapturedCurtailmentMwh - _prevBessCapMwh);
            _prevLostCurtailMwh = plant.LostMwhByCurtailment;
            _prevLostFaultMwh = plant.LostMwhByFaultDerate;
            _prevLostLotoMwh = plant.LostMwhByMaintenanceLoto;
            _prevLostWindMwh = plant.LostMwhByWindDeficit;
            _prevLostAgcMwh = plant.LostMwhByAgcCurtailment;
            _prevLostTxMwh = plant.LostMwhByTransmissionCongestion;
            _prevLostEconMwh = plant.LostMwhByEconomicCurtailment;
            _prevSpilledMwh = plant.SpilledExcessMwh;
            _prevBessCapMwh = plant.BessCapturedCurtailmentMwh;

            int idx = _days.FindIndex(d => d.DayNumber == day);
            if (idx < 0)
            {
                _days.Insert(0, new DailyFinancialSummary(
                    DayNumber: day,
                    ExportedMwh: Math.Round(exportedMwh, 3),
                    RevenueUsd: revenue,
                    BaseAndPayrollOpexUsd: baseAndPayrollOpex,
                    MaintenanceSpendUsd: maintSpend,
                    PenaltiesUsd: penalties,
                    NetProfitUsd: tickNet,
                    LostMwhCurtailment: Math.Round(dCurt, 3),
                    LostMwhFaultDerate: Math.Round(dFault, 3),
                    LostMwhMaintenanceLoto: Math.Round(dLoto, 3),
                    LostMwhWindDeficit: Math.Round(dWind, 3),
                    LostMwhAgcCurtailment: Math.Round(dAgc, 3),
                    LostMwhTransmissionCongestion: Math.Round(dTx, 3),
                    LostMwhEconomicCurtailment: Math.Round(dEcon, 3),
                    SpilledExcessMwh: Math.Round(dSpill, 3),
                    BessCapturedCurtailmentMwh: Math.Round(dBessCap, 3),
                    CapexSpendUsd: capexSpend,
                    CashAdjustmentsUsd: adjustments,
                    ClosingCashBalanceUsd: _currentCashBalanceUsd,
                    ImportedMwh: Math.Round(importedMwh, 3),
                    GridImportRevenueUsd: gridImportRevenueUsd,
                    PtcRevenueUsd: ptcRevenue,
                    RecRevenueUsd: recRevenue,
                    ContractAwardsUsd: contractAwards));

                while (_days.Count > MaxDaysRetained)
                {
                    var evicted = _days[^1];
                    _openingCashBalanceUsd = Math.Round(_openingCashBalanceUsd + evicted.NetProfitUsd, 2);
                    _days.RemoveAt(_days.Count - 1);
                }
            }
            else
            {
                var cur = _days[idx];
                double nextRev = Math.Round(cur.RevenueUsd + revenue, 2);
                double nextPtc = Math.Round(cur.PtcRevenueUsd + ptcRevenue, 2);
                double nextRec = Math.Round(cur.RecRevenueUsd + recRevenue, 2);
                double nextAwards = Math.Round(cur.ContractAwardsUsd + contractAwards, 2);
                double nextBase = Math.Round(cur.BaseAndPayrollOpexUsd + baseAndPayrollOpex, 2);
                double nextMaint = Math.Round(cur.MaintenanceSpendUsd + maintSpend, 2);
                double nextCapex = Math.Round(cur.CapexSpendUsd + capexSpend, 2);
                double nextPen = Math.Round(cur.PenaltiesUsd + penalties, 2);
                double nextAdj = Math.Round(cur.CashAdjustmentsUsd + adjustments, 2);
                double nextNet = Math.Round(nextRev + nextAwards + nextAdj - nextBase - nextMaint - nextCapex - nextPen, 2);

                _days[idx] = cur with
                {
                    ExportedMwh = Math.Round(cur.ExportedMwh + exportedMwh, 3),
                    RevenueUsd = nextRev,
                    PtcRevenueUsd = nextPtc,
                    RecRevenueUsd = nextRec,
                    ContractAwardsUsd = nextAwards,
                    BaseAndPayrollOpexUsd = nextBase,
                    MaintenanceSpendUsd = nextMaint,
                    CapexSpendUsd = nextCapex,
                    PenaltiesUsd = nextPen,
                    CashAdjustmentsUsd = nextAdj,
                    NetProfitUsd = nextNet,
                    ClosingCashBalanceUsd = _currentCashBalanceUsd,
                    ImportedMwh = Math.Round(cur.ImportedMwh + importedMwh, 3),
                    GridImportRevenueUsd = Math.Round(cur.GridImportRevenueUsd + gridImportRevenueUsd, 2),
                    LostMwhCurtailment = Math.Round(cur.LostMwhCurtailment + dCurt, 3),
                    LostMwhFaultDerate = Math.Round(cur.LostMwhFaultDerate + dFault, 3),
                    LostMwhMaintenanceLoto = Math.Round(cur.LostMwhMaintenanceLoto + dLoto, 3),
                    LostMwhWindDeficit = Math.Round(cur.LostMwhWindDeficit + dWind, 3),
                    LostMwhAgcCurtailment = Math.Round(cur.LostMwhAgcCurtailment + dAgc, 3),
                    LostMwhTransmissionCongestion = Math.Round(cur.LostMwhTransmissionCongestion + dTx, 3),
                    LostMwhEconomicCurtailment = Math.Round(cur.LostMwhEconomicCurtailment + dEcon, 3),
                    SpilledExcessMwh = Math.Round(cur.SpilledExcessMwh + dSpill, 3),
                    BessCapturedCurtailmentMwh = Math.Round(cur.BessCapturedCurtailmentMwh + dBessCap, 3)
                };
            }

            // Recompute running balance strictly from Opening + retained ledger rows so zero drift can ever accumulate.
            _currentCashBalanceUsd = Math.Round(_openingCashBalanceUsd + _days.Sum(static d => d.NetProfitUsd), 2);
        }
    }

    public IReadOnlyList<DailyFinancialSummary> GetLedger()
    {
        lock (_lock)
        {
            return _days.ToList();
        }
    }

    public void Restore(
        IEnumerable<DailyFinancialSummary>? summaries,
        PlantBessGridState plant,
        double? openingCashBalanceUsd = null)
    {
        lock (_lock)
        {
            _days.Clear();
            if (summaries is not null)
            {
                _days.AddRange(summaries.Take(MaxDaysRetained));
            }

            double sumNet = Math.Round(_days.Sum(static d => d.NetProfitUsd), 2);
            if (openingCashBalanceUsd.HasValue)
            {
                _openingCashBalanceUsd = Math.Round(openingCashBalanceUsd.Value, 2);
                _currentCashBalanceUsd = Math.Round(_openingCashBalanceUsd + sumNet, 2);
            }
            else
            {
                _currentCashBalanceUsd = Math.Round(plant.CashBalanceUsd, 2);
                _openingCashBalanceUsd = Math.Round(_currentCashBalanceUsd - sumNet, 2);
            }

            // Reconstruct closing balances chronologically (oldest -> newest) for legacy saves missing ClosingCashBalanceUsd.
            double running = _openingCashBalanceUsd;
            for (int i = _days.Count - 1; i >= 0; i--)
            {
                running = Math.Round(running + _days[i].NetProfitUsd, 2);
                if (Math.Abs(_days[i].ClosingCashBalanceUsd - running) >= 0.01)
                {
                    _days[i] = _days[i] with { ClosingCashBalanceUsd = running };
                }
            }
            _currentCashBalanceUsd = running;

            _prevLostCurtailMwh = plant.LostMwhByCurtailment;
            _prevLostFaultMwh = plant.LostMwhByFaultDerate;
            _prevLostLotoMwh = plant.LostMwhByMaintenanceLoto;
            _prevLostWindMwh = plant.LostMwhByWindDeficit;
            _prevLostAgcMwh = plant.LostMwhByAgcCurtailment;
            _prevLostTxMwh = plant.LostMwhByTransmissionCongestion;
            _prevLostEconMwh = plant.LostMwhByEconomicCurtailment;
            _prevSpilledMwh = plant.SpilledExcessMwh;
            _prevBessCapMwh = plant.BessCapturedCurtailmentMwh;
            _hasBaseline = true;
        }
    }
}
