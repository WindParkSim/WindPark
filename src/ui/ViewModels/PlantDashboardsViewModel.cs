using System.Collections.ObjectModel;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public enum PlantDashboardTab
{
    Generation,
    WindHistorian,
    DemandAndBess,
    MarketAndPrices,
    Financials
}

public sealed record DashboardKpiCardItem(
    string Label,
    string Value,
    Brush ValueBrush);

public sealed record DashboardLegendItem(
    string Symbol,
    string Text,
    Brush Brush);

/// <summary>
/// ViewModel backing the unified 4-tab Plant Analytics &amp; Historical Dashboards window
/// (Generation &amp; Fleet, Grid Demand &amp; BESS, Market &amp; Prices, Financials &amp; P&amp;L) (BL-068).
/// Strictly reads Chaos-firewalled ScadaSnapshots and bounded session historians.
/// </summary>
public sealed class PlantDashboardsViewModel : ObservableBase
{
    private static Brush NominalBarBrush => ScadaThemeManager.CurrentPalette.NominalBar;
    private static Brush SkyBlueBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush CriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush LotoBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush LightTextBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextMuted;

    private readonly ISimulationSessionHost _session;
    private ScadaSnapshot _latestSnapshot;
    private PlantDashboardTab _activeTab;
    private int _horizonHours = 24;

    private string _chartTitle = string.Empty;
    private string _chartSubtitle = string.Empty;
    private string _contextActionLabel = "Open Financial Ledger...";

    public PlantDashboardsViewModel(ISimulationSessionHost session, PlantDashboardTab initialTab = PlantDashboardTab.Generation)
    {
        _session = session;
        _latestSnapshot = session.CurrentSnapshot;
        _activeTab = initialTab;
        Refresh();
    }

    public event Action? ChartDataChanged;

    public PlantDashboardTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (_activeTab == value) return;
            _activeTab = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsGenerationTab));
            OnPropertyChanged(nameof(IsWindTab));
            OnPropertyChanged(nameof(WindTabActionState));
            OnPropertyChanged(nameof(IsDemandTab));
            OnPropertyChanged(nameof(IsMarketTab));
            OnPropertyChanged(nameof(IsFinancialsTab));
            Refresh();
        }
    }

    public int HorizonHours
    {
        get => _horizonHours;
        set
        {
            if (_horizonHours == value) return;
            _horizonHours = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Is2hRange));
            OnPropertyChanged(nameof(Is24hRange));
            OnPropertyChanged(nameof(Is7dRange));
            OnPropertyChanged(nameof(Is30dRange));
            Refresh();
        }
    }

    public bool IsGenerationTab => _activeTab == PlantDashboardTab.Generation;
    public bool IsWindTab => _activeTab == PlantDashboardTab.WindHistorian;
    public ActionButtonLifecycleState WindTabActionState => ActionButtonDispatch.ResolveInstantToggle(IsWindTab);
    public bool IsDemandTab => _activeTab == PlantDashboardTab.DemandAndBess;
    public bool IsMarketTab => _activeTab == PlantDashboardTab.MarketAndPrices;
    public bool IsFinancialsTab => _activeTab == PlantDashboardTab.Financials;

    public bool Is2hRange => _horizonHours == 2;
    public bool Is24hRange => _horizonHours == 24;
    public bool Is7dRange => _horizonHours == 168;
    public bool Is30dRange => _horizonHours == 720;

    public string ChartTitle { get => _chartTitle; private set => SetProperty(ref _chartTitle, value); }
    public string ChartSubtitle { get => _chartSubtitle; private set => SetProperty(ref _chartSubtitle, value); }
    public string ContextActionLabel { get => _contextActionLabel; private set => SetProperty(ref _contextActionLabel, value); }

    public ObservableCollection<DashboardKpiCardItem> KpiCards { get; } = new();
    public ObservableCollection<DashboardLegendItem> LegendItems { get; } = new();

    public ScadaSnapshot LatestSnapshot => _latestSnapshot;

    public IReadOnlyList<HistorianSample> GetCurrentHistorianSeries() =>
        _session.GetPlantHistorian(_horizonHours);

    public IReadOnlyList<HistorianSample> GetCurrentWindHistorianSeries() =>
        _session.GetWindHistorian(_horizonHours);

    public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() =>
        _session.GetDailyFinancialLedger();

    public int FinancialChartDayCount => _horizonHours switch
    {
        <= 24 => 7,
        <= 168 => 7,
        _ => 30
    };

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        _latestSnapshot = snapshot;
        Refresh();
    }

    public void Refresh()
    {
        var snap = _latestSnapshot;
        var plant = snap.PlantBessGrid;
        var wx = snap.WeatherSite;
        var kpis = snap.PlantKpis;
        var turbines = snap.TurbineFleet.Turbines;
        var balance = PlantOverviewMetricsCalculator.ComputePowerBalance(snap);
        var price = PlantOverviewMetricsCalculator.ComputeMarketPrice(snap);

        string rangeTag = _horizonHours switch
        {
            2 => "2H",
            24 => "24H",
            168 => "7D",
            _ => "30D"
        };

        var nextKpis = new List<DashboardKpiCardItem>(8);
        var nextLegend = new List<DashboardLegendItem>(4);

        switch (_activeTab)
        {
            case PlantDashboardTab.Generation:
            {
                double ratedMw = turbines.Sum(static t => t.RatedPowerMw);
                int online = turbines.Count(static t => t.OperationalState is
                    TurbineOperationalState.NOMINAL
                    or TurbineOperationalState.POWER_MAX
                    or TurbineOperationalState.HIGH_WIND_WARN
                    or TurbineOperationalState.DERATED
                    or TurbineOperationalState.CURTAILMENT);
                int loto = turbines.Count(static t => t.LotoLocked || t.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE);
                int faults = turbines.Count(static t =>
                    t.OperationalState == TurbineOperationalState.FAULT_TRIP
                    || t.CatastrophicFailure || t.NacelleFireActive || t.EmergencyStopLockout);
                var series = GetCurrentHistorianSeries();
                double latestCurtMw = series.Count > 0 ? series[^1].CurtailedMw : 0.0;
                string curtCause = PlantOverviewMetricsCalculator.FormatCurtailmentShort(plant, wx);

                ChartTitle = $"PLANT GENERATION & CURTAILMENT ({rangeTag})";
                ChartSubtitle = "Actual fleet output compared against installed rated capacity and active POI export ceilings.";
                ContextActionLabel = "Open Plant Policies...";

                nextLegend.Add(new("●", $"Actual Output ({kpis.TotalOutputMw:F1} MW)", NominalBarBrush));
                nextLegend.Add(new("--", $"Rated Capacity ({ratedMw:F1} MW)", MutedBrush));
                if (latestCurtMw > 0.1 || balance.IsCurtailed)
                {
                    nextLegend.Add(new("--", "POI Cap / Curtailed", WarningBrush));
                }

                nextKpis.Add(new("Live Generation", $"{kpis.TotalOutputMw:F1} MW", balance.IsBlackout ? CriticalBrush : LightTextBrush));
                nextKpis.Add(new("Installed Rated Capacity", $"{ratedMw:F1} MW", LightTextBrush));
                nextKpis.Add(new("Fleet Availability", $"{kpis.PlantAvailabilityPct:F0}% ({online}/{turbines.Count} online)", kpis.PlantAvailabilityPct < 90.0 ? WarningBrush : LightTextBrush));
                nextKpis.Add(new("Capacity Factor", $"{kpis.CapacityFactorPct:F1}%", LightTextBrush));
                nextKpis.Add(new("Current Curtailed Power", $"{latestCurtMw:F1} MW", latestCurtMw > 0.1 ? WarningBrush : MutedBrush));
                nextKpis.Add(new("Active Curtailment Cause", curtCause == "NONE" ? "None" : curtCause, curtCause == "NONE" ? MutedBrush : WarningBrush));
                nextKpis.Add(new("Faulted / LOTO Units", $"{faults} Fault  •  {loto} LOTO", faults > 0 ? CriticalBrush : (loto > 0 ? LotoBrush : LightTextBrush)));
                nextKpis.Add(new("Effective POI Ceiling", $"{plant.EffectivePoiCapMw:F1} MW (Tier {plant.SubstationTier})", LightTextBrush));
                break;
            }

            case PlantDashboardTab.WindHistorian:
            {
                var series = GetCurrentWindHistorianSeries();
                bool hasStudy = series.Any(static s => s.Tick < 0);
                double meanWind = series.Count > 0 ? series.Average(static s => s.FreeStreamWindSpeedMps) : wx.FreeStreamWindSpeedMps;
                double peakWind = series.Count > 0 ? series.Max(static s => s.FreeStreamWindSpeedMps) : wx.FreeStreamWindSpeedMps;
                string accessLabel = wx.SiteAccessMode == SiteAccessMode.OFFSHORE ? "Offshore" : "Onshore";
                string craneLabel = wx.CraneMobilizationAllowed ? "Crane OK" : "Crane Held";

                ChartTitle = $"SITE WIND SPEED HISTORIAN ({rangeTag})";
                ChartSubtitle = hasStudy
                    ? "Free-stream meteorological mast wind speed against cut-in, rated, and cut-out limits (includes pre-Day-1 site wind study)."
                    : "Free-stream meteorological mast wind speed against fleet cut-in, rated, and cut-out operating envelopes.";
                ContextActionLabel = "Open Plant Policies...";

                nextLegend.Add(new("●", $"Free-Stream Wind ({wx.FreeStreamWindSpeedMps:F1} m/s)", NominalBarBrush));
                nextLegend.Add(new("--", "Cut-In", MutedBrush));
                nextLegend.Add(new("--", "Rated", SkyBlueBrush));
                nextLegend.Add(new("--", "Cut-Out", CriticalBrush));

                nextKpis.Add(new("Live Free-Stream Wind", $"{wx.FreeStreamWindSpeedMps:F1} m/s", wx.FreeStreamWindSpeedMps >= 22.0 ? CriticalBrush : LightTextBrush));
                nextKpis.Add(new("Gust Wind Speed", $"{wx.GustWindSpeedMps:F1} m/s", wx.GustWindSpeedMps >= 25.0 ? WarningBrush : LightTextBrush));
                nextKpis.Add(new("Wind Direction", $"{wx.WindDirectionDeg:F0}°", LightTextBrush));
                nextKpis.Add(new($"Period Mean ({rangeTag})", $"{meanWind:F1} m/s", LightTextBrush));
                nextKpis.Add(new($"Period Peak ({rangeTag})", $"{peakWind:F1} m/s", peakWind >= 25.0 ? WarningBrush : LightTextBrush));
                nextKpis.Add(new("Ambient Temperature", $"{wx.AmbientTempC:F1} °C", wx.AmbientTempC <= 0.0 ? SkyBlueBrush : LightTextBrush));
                nextKpis.Add(new("Precipitation / Icing", wx.IceThrowExclusionActive ? "Ice Exclusion Active" : $"{wx.PrecipitationMmph:F1} mm/hr", wx.IceThrowExclusionActive ? WarningBrush : LightTextBrush));
                nextKpis.Add(new("Site Access & Crane", $"{accessLabel}  •  {craneLabel}", wx.CraneMobilizationAllowed ? LightTextBrush : WarningBrush));
                break;
            }

            case PlantDashboardTab.DemandAndBess:
            {
                bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
                string bessFlow = !hasBess
                    ? "Not Installed"
                    : (balance.BessPowerMw > 0.15
                        ? $"+{balance.BessPowerMw:F1} MW Discharging"
                        : (balance.BessPowerMw < -0.15 ? $"{balance.BessPowerMw:F1} MW Charging" : "0.0 MW Standby"));
                string auxLabel = plant.AuxBusSource switch
                {
                    AuxBusSource.BESS_ISLANDED_PCS => "BESS Islanded",
                    AuxBusSource.BACKUP_DIESEL_GENERATOR => "Backup Diesel",
                    AuxBusSource.UPS_BATTERY => "Station UPS",
                    AuxBusSource.DE_ENERGIZED => "Dead Bus",
                    _ => "138 kV Grid Aux"
                };

                ChartTitle = $"PLANT SUPPLY VS. UTILITY GRID DEMAND ({rangeTag})";
                ChartSubtitle = "Net plant supply (wind generation plus or minus BESS flow) overlaid against live utility grid demand.";
                ContextActionLabel = "Open BESS & Switchyard...";

                nextLegend.Add(new("●", $"Plant Supply ({balance.EffectiveSupplyMw:F1} MW)", NominalBarBrush));
                nextLegend.Add(new("--", $"Grid Demand ({plant.GridDemandMw:F1} MW)", SkyBlueBrush));

                nextKpis.Add(new("Utility Grid Demand", $"{plant.GridDemandMw:F1} MW", SkyBlueBrush));
                nextKpis.Add(new("Effective Plant Supply", $"{balance.EffectiveSupplyMw:F1} MW", LightTextBrush));
                nextKpis.Add(new("Live Power Balance", balance.BalanceBadgeText, balance.ZoneKind == PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS || balance.IsBlackout ? CriticalBrush : (balance.ZoneKind == PowerBalanceZoneKind.DEFICIT_EXTERNAL ? SkyBlueBrush : LightTextBrush)));
                nextKpis.Add(new("External Utility Feed", $"{plant.ExternalGridFeedMw:F1} MW", LightTextBrush));
                nextKpis.Add(new("BESS State of Charge", hasBess ? $"{plant.BessSocPct:F0}% ({plant.BessCapacityMwh:F0} MWh)" : "Not Built", !hasBess ? MutedBrush : (plant.BessSocPct < PlantAndBessSensorDescriptors.BessSysSocWarningPct ? WarningBrush : LightTextBrush)));
                nextKpis.Add(new("BESS Power Flow", bessFlow, hasBess ? SkyBlueBrush : MutedBrush));
                nextKpis.Add(new("Station Auxiliary Bus", auxLabel, plant.AuxBusSource == AuxBusSource.DE_ENERGIZED ? CriticalBrush : (plant.AuxBusSource == AuxBusSource.GRID_STATION_SERVICE ? LightTextBrush : WarningBrush)));
                nextKpis.Add(new("Substation Max Export", $"{plant.MaxExportMw:F0} MW", LightTextBrush));
                break;
            }

            case PlantDashboardTab.MarketAndPrices:
            {
                double netPerHourUsd = (plant.TickRevenueUsd - plant.TickOpexUsd) * 60.0;
                string netSign = netPerHourUsd >= 0.0 ? "+" : "-";
                var series = GetCurrentHistorianSeries();
                double avgPrice = series.Count > 0 ? series.Average(static s => s.SpotPriceUsdPerMwh) : plant.SpotPriceUsdPerMwh;
                int negSamples = series.Count(static s => s.SpotPriceUsdPerMwh < 0.0);
                double negHours = _horizonHours <= 2 ? negSamples / 60.0 : (_horizonHours <= 24 ? negSamples * 0.25 : negSamples);
                Brush priceBrush = price.Tier switch
                {
                    MarketPriceTier.NEGATIVE => CriticalBrush,
                    MarketPriceTier.LOW or MarketPriceTier.HIGH => WarningBrush,
                    MarketPriceTier.GRID_OFFLINE => MutedBrush,
                    _ => LightTextBrush
                };

                ChartTitle = $"WHOLESALE SPOT LMP VS. CONTRACTED PPA ({rangeTag})";
                ChartSubtitle = "Real-time wholesale Locational Marginal Price with split-color rendering across the $0 break-even axis.";
                ContextActionLabel = "Open Standalone Financial Ledger...";

                nextLegend.Add(new("●", "Positive Spot LMP", NominalBarBrush));
                nextLegend.Add(new("●", "Negative Spot LMP (< $0)", CriticalBrush));
                nextLegend.Add(new("--", $"PPA Contract (${plant.PpaPriceUsdPerMwh:F0}/MWh)", MutedBrush));

                nextKpis.Add(new("Live Spot Market Price", $"{price.FormattedPrice} /MWh", priceBrush));
                nextKpis.Add(new("Price Classification", price.TierLabel, priceBrush));
                nextKpis.Add(new("Estimated Net Cashflow", $"{netSign}${Math.Abs(netPerHourUsd):N0} /hr", netPerHourUsd >= 0.0 ? LightTextBrush : CriticalBrush));
                nextKpis.Add(new("Contracted PPA Share", $"{plant.PpaShareRatio * 100.0:F0}% @ ${plant.PpaPriceUsdPerMwh:F0}/MWh", LightTextBrush));
                nextKpis.Add(new("Open Spot Exposure", $"{(1.0 - plant.PpaShareRatio) * 100.0:F0}% of Export", LightTextBrush));
                nextKpis.Add(new("Average Spot Price", avgPrice < 0 ? $"-${Math.Abs(avgPrice):F1} /MWh" : $"${avgPrice:F1} /MWh", avgPrice < 0 ? CriticalBrush : LightTextBrush));
                nextKpis.Add(new($"Negative-LMP Time ({rangeTag})", $"{negHours:F1} hrs", negHours > 0.01 ? CriticalBrush : MutedBrush));
                nextKpis.Add(new("Economic Floor Rule", plant.EconomicCurtailmentEnabled ? $"Active (< ${plant.EconomicCurtailmentFloorUsdPerMwh:F0})" : "Disabled", plant.EconomicCurtailmentEnabled ? LightTextBrush : MutedBrush));
                break;
            }

            case PlantDashboardTab.Financials:
            {
                var ledger = GetDailyFinancialLedger();
                double totalRev = ledger.Sum(static d => d.RevenueUsd);
                double totalBase = ledger.Sum(static d => d.BaseAndPayrollOpexUsd);
                double totalMaint = ledger.Sum(static d => d.MaintenanceSpendUsd);
                double totalCapex = ledger.Sum(static d => d.CapexSpendUsd);
                double totalPenalties = ledger.Sum(static d => d.PenaltiesUsd);
                double totalNet = ledger.Sum(static d => d.NetProfitUsd);
                double cashBal = _session.GetLedgerCashBalanceUsd();
                double lostCurt = plant.LostMwhByAgcCurtailment + plant.LostMwhByTransmissionCongestion + plant.LostMwhByEconomicCurtailment;

                ChartTitle = $"DAILY REVENUE VS. OPERATING COST (LAST {FinancialChartDayCount} DAYS)";
                ChartSubtitle = "Visual profit and operating expense trends alongside cumulative lost-generation attribution.";
                ContextActionLabel = "Open Standalone Financial Ledger...";

                nextLegend.Add(new("■", "Daily Electricity Revenue", NominalBarBrush));
                nextLegend.Add(new("■", "OpEx, Maintenance & Penalties", WarningBrush));

                nextKpis.Add(new("Cash Balance On Hand", $"${cashBal:N0}", LightTextBrush));
                nextKpis.Add(new("Cumulative Revenue", $"${totalRev:N0}", LightTextBrush));
                nextKpis.Add(new("Payroll & Maintenance", $"${(totalBase + totalMaint):N0}", WarningBrush));
                nextKpis.Add(new("Cumulative Net P&L", $"{(totalNet >= 0 ? "+" : "-")}${Math.Abs(totalNet):N0}", totalNet >= 0 ? LightTextBrush : CriticalBrush));
                nextKpis.Add(new("Capital Outlays (CapEx)", $"${totalCapex:N0}", SkyBlueBrush));
                nextKpis.Add(new("Regulatory Penalties", $"${totalPenalties:N0}", totalPenalties > 0 ? CriticalBrush : MutedBrush));
                nextKpis.Add(new("Lost MWh: Curtailment", $"{lostCurt:F1} MWh", lostCurt > 0.1 ? WarningBrush : MutedBrush));
                nextKpis.Add(new("Lost MWh: Faults & LOTO", $"{(plant.LostMwhByFaultDerate + plant.LostMwhByMaintenanceLoto):F1} MWh", (plant.LostMwhByFaultDerate + plant.LostMwhByMaintenanceLoto) > 0.1 ? CriticalBrush : MutedBrush));
                break;
            }
        }

        ObservableCollectionSync.SyncInPlace(LegendItems, nextLegend);
        ObservableCollectionSync.SyncInPlace(KpiCards, nextKpis);

        ChartDataChanged?.Invoke();
    }
}
