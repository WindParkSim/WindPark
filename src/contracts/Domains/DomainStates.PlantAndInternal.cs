using System.Text.Json.Serialization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

public sealed record PlantUpgradeProjectRecord(
    string ProjectId,
    string UpgradeId,
    string DisplayName,
    string Category,
    string TargetScope,
    double CapexUsd,
    int TicksRemaining,
    int TotalTicks,
    UpgradeLotoGateKind LotoGateKind = UpgradeLotoGateKind.NONE,
    string? GateBlockedReason = null);

public sealed record BessConstructionProjectRecord(
    string ProjectId,
    string TargetRackId,
    int SlotIndex,
    double NominalPowerMw,
    double NominalCapacityKwh,
    double CapexUsd,
    int TicksRemaining,
    int TotalTicks = 2160,
    string RackSpecLabel = "Utility Standard LFP Rack",
    bool SocGateCleared = false,
    bool LotoGateCleared = false,
    string? GateBlockedReason = null,
    bool IsDemobilizing = false,
    string ModelId = "bess-tesla-megapack-2xl-4mwh",
    double RoundTripEfficiencyRatio = 0.90,
    double CycleWearMultiplier = 1.0,
    bool IsRepower = false,
    double GrossCapexUsd = 0.0,
    double SalvageCreditUsd = 0.0)
{
    public const int DefaultBuildTicks = 2160;
    public const int DefaultRepowerTicks = 1440;
}

public sealed record BessRackTelemetry(
    string RackId,
    double MinCellMv = 3285.0,
    double MaxCellMv = 3296.0,
    double DeltaCellMv = 11.0,
    double MinTempC = 23.5,
    double MaxTempC = 26.2,
    int SlotIndex = 1,
    double NominalPowerMw = 1.0,
    double NominalCapacityKwh = 4000.0,
    double EffectiveCapacityKwh = 4000.0,
    double StoredEnergyKwh = 2200.0,
    double RackSocPct = 55.0,
    double RackVoltageV = 1320.0,
    double RackTempC = 25.0,
    double RestingBaselineTempC = 23.5,
    double ChargeCurrentA = 0.0,
    double DischargeCurrentA = 0.0,
    double DcAcInverterTempC = 32.0,
    double AcDcChargerTempC = 31.0,
    double CellHealthPct = 99.0,
    double EquivalentChargeCycles = 0.0,
    double CoolantFlowPct = 100.0,
    bool IsEolIsolated = false,
    double InitialCapexUsd = 240_000.0,
    bool CellHealthWarnRaised = false,
    bool CellHealthEolRaised = false,
    string ModelId = "bess-tesla-megapack-2xl-4mwh",
    double RoundTripEfficiencyRatio = 0.90,
    double CycleWearMultiplier = 1.0)
{
    public const double MaxCapacityFadeRatio = 0.20;
    public const double FullLifeThermalCycles = 2000.0;
    public const double CellHealthWarningThresholdPct = 20.0;
    public const double ConstructionMaxSocPct = 45.0;
    public const double ThermalWearDeltaThresholdC = 3.5;

    public static double ComputeEffectiveCapacityKwh(double nominalCapacityKwh, double cellHealthPct)
    {
        double healthRatio = Math.Clamp(cellHealthPct, 0.0, 100.0) / 100.0;
        double retention = (1.0 - MaxCapacityFadeRatio) + (MaxCapacityFadeRatio * healthRatio);
        return Math.Round(Math.Max(0.0, nominalCapacityKwh * retention), 1);
    }

    public static BessRackTelemetry CreateCommissionedRack(
        string rackId,
        int slotIndex,
        double nominalPowerMw,
        double nominalCapacityKwh,
        double initialCapexUsd,
        string? modelId = null,
        double? roundTripEfficiencyRatio = null,
        double? cycleWearMultiplier = null)
    {
        var inferred = WindPark.Contracts.Presets.BessModelPreset.InferLegacySpecs(nominalCapacityKwh);
        double initSoc = ConstructionMaxSocPct;
        return new BessRackTelemetry(
            RackId: rackId,
            MinCellMv: 3260.0,
            MaxCellMv: 3268.0,
            DeltaCellMv: 8.0,
            MinTempC: 21.5,
            MaxTempC: 23.0,
            SlotIndex: slotIndex,
            NominalPowerMw: nominalPowerMw,
            NominalCapacityKwh: nominalCapacityKwh,
            EffectiveCapacityKwh: nominalCapacityKwh,
            StoredEnergyKwh: Math.Round(nominalCapacityKwh * (initSoc / 100.0), 1),
            RackSocPct: initSoc,
            RackVoltageV: Math.Round(1215.0 + (initSoc * 2.15), 1),
            RackTempC: 22.0,
            RestingBaselineTempC: 22.0,
            ChargeCurrentA: 0.0,
            DischargeCurrentA: 0.0,
            DcAcInverterTempC: 24.0,
            AcDcChargerTempC: 24.0,
            CellHealthPct: 100.0,
            EquivalentChargeCycles: 0.0,
            CoolantFlowPct: 92.0,
            IsEolIsolated: false,
            InitialCapexUsd: initialCapexUsd,
            CellHealthWarnRaised: false,
            CellHealthEolRaised: false,
            ModelId: string.IsNullOrWhiteSpace(modelId) ? inferred.ModelId : modelId,
            RoundTripEfficiencyRatio: roundTripEfficiencyRatio ?? inferred.Rte,
            CycleWearMultiplier: cycleWearMultiplier ?? inferred.CycleWear);
    }

    public static BessRackTelemetry EqualizeToStorageSoc(BessRackTelemetry rack)
    {
        double storageSoc = ConstructionMaxSocPct;
        double effCap = ComputeEffectiveCapacityKwh(rack.NominalCapacityKwh, rack.CellHealthPct);
        return rack with
        {
            MinCellMv = 3260.0,
            MaxCellMv = 3268.0,
            DeltaCellMv = 8.0,
            RackSocPct = storageSoc,
            EffectiveCapacityKwh = effCap,
            StoredEnergyKwh = Math.Round(effCap * (storageSoc / 100.0), 1),
            RackVoltageV = Math.Round(1215.0 + (storageSoc * 2.15), 1),
            ChargeCurrentA = 0.0,
            DischargeCurrentA = 0.0
        };
    }
}

public sealed record PlantBessSubstationTelemetry(
    double BessBankDcVoltageV = 1320.0,
    double BessBankDcCurrentA = 0.0,
    double BessPcsIgbtTempC = 42.0,
    double BessPcsPowerFactor = 0.99,
    double BessOffGasPpm = 0.0,
    double BessHvacTempC = 22.5,
    double BessInsulationMohm = 480.0,
    IReadOnlyList<BessRackTelemetry>? BessRacks = null,
    double MainXfmrTopOilTempC = 52.0,
    double MainXfmrDgaH2Ppm = 24.0,
    bool MainXfmrBuchholzNormal = true,
    double MainXfmrCoolingFoulingPct = 0.0,
    bool MainXfmrThermalDerateActive = false,
    double PoiBreakerSf6PressureBar = 6.2,
    double PoiSyncDeltaHz = 0.01,
    double PoiPowerFactor = 0.98,
    double StationDcBusVoltageV = 128.4,
    double PtpSyncOffsetNs = 42.0,
    SecuritySensorStatus SubstationSecurityStatus = SecuritySensorStatus.ARMED,
    SecuritySensorStatus BessSecurityStatus = SecuritySensorStatus.ARMED,
    SecuritySensorStatus SubstationThermalCamStatus = SecuritySensorStatus.ARMED,
    double SubstationThermalCamMaxTempC = 44.0,
    SecuritySensorStatus BessThermalCamStatus = SecuritySensorStatus.ARMED,
    double BessThermalCamMaxTempC = 28.0,
    SecuritySensorStatus SubstationOtIdsStatus = SecuritySensorStatus.SECURE,
    SecuritySensorStatus BessOtIdsStatus = SecuritySensorStatus.SECURE,
    double BessOffGasCoPpm = 0.0,
    double DieselTempC = 22.0,
    double DieselOilPressureBar = 0.0,
    int DieselRunState = 0,
    double PoiDynamicLineRatingMw = 0.0,
    double DieselActivePowerKw = 0.0,
    double DieselStatorWindingTempC = 22.0,
    double DieselPadVibrationMms = 0.0,
    double DieselLubeOilTempC = 22.0,
    double DieselFuelFlowRateGph = 0.0,
    double DieselRpm = 0.0)
{
    public static readonly IReadOnlyList<BessRackTelemetry> DefaultRacks =
    [
        new("BES-101", 3286.0, 3296.0, 10.0, 23.4, 25.8, SlotIndex: 1, RackTempC: 25.2),
        new("BES-102", 3284.0, 3296.0, 12.0, 23.7, 26.3, SlotIndex: 2, RackTempC: 25.5),
        new("BES-103", 3285.0, 3295.0, 10.0, 23.2, 25.6, SlotIndex: 3, RackTempC: 25.0),
        new("BES-104", 3283.0, 3297.0, 14.0, 23.8, 26.7, SlotIndex: 4, RackTempC: 25.8)
    ];

    public static readonly PlantBessSubstationTelemetry Default = new(BessRacks: DefaultRacks);
    public IReadOnlyList<BessRackTelemetry> SafeRacks => BessRacks ?? DefaultRacks;
}

public enum BessAutoChargePriority
{
    PLANT_WIND_FIRST,
    GRID_OVERRIDE,
    WIND_ONLY
}

public enum BessChargeSource
{
    NONE,
    PLANT_WIND,
    GRID_IMPORT,
    WIND_AND_GRID,
    DIESEL_MANUAL
}

public enum BessThermalLoopMode
{
    MAXIMUM,
    AUTO_RUN,
    IDLE_OFF
}

public enum BessThermalLoopState
{
    OFF,
    STANDBY,
    COOLING,
    HEATING,
    FAULT
}

/// <summary>
/// Operator-configurable BESS EMS Arbitrage, Charge Priority &amp; Bidirectional Thermal Management rules.
/// </summary>
public sealed record BessEmsRules(
    bool AutoArbitrageEnabled = false,
    double ChargeBelowUsdPerMwh = 6.0,
    double DischargeAboveUsdPerMwh = 70.0,
    double ReserveSocFloorPct = 20.0,
    double MaxAutoSocPct = 90.0,
    BessAutoChargePriority ChargeSourcePriority = BessAutoChargePriority.PLANT_WIND_FIRST,
    bool ThermalManagementEnabled = true,
    double MaxChargePowerPct = 100.0,
    double MaxDischargePowerPct = 100.0,
    double ThermalAutoPauseTempC = 40.0,
    BessThermalLoopMode ThermalLoopMode = BessThermalLoopMode.AUTO_RUN)
{
    public static readonly BessEmsRules Default = new();
}

public enum CurtailmentCause
{
    NONE,
    AGC_GRID_ORDER,
    TRANSMISSION_CONGESTION,
    ECONOMIC_FLOOR,
    MANUAL_POI_CAP
}

public enum SeasonPreset
{
    SPRING_FALL,
    SUMMER,
    WINTER
}

/// <summary>
/// One hourly point in the projected 24-hour grid market, export ceiling, price &amp; BESS SoC forecast (BL-047 / BL-049).
/// </summary>
public sealed record MarketForecastSlot(
    int HourOffset,
    int HourOfDay,
    double ForecastWindAvailableMw,
    double ForecastDemandMw,
    double ForecastMaxExportMw,
    double ForecastSpotPriceUsdPerMwh,
    double ProjectedBessSocPct,
    bool IsGoodMaintenanceWindow,
    CurtailmentCause ExpectedCurtailmentCause);

public sealed record PlantBessGridState(
    string SchemaVersion,
    long Tick,
    PlantPosture PlantPosture,
    AuxBusSource AuxBusSource,
    BessPcsMode BessPcsMode,
    double BessSocPct,
    double BessSohPct,
    double PoiExportMw,
    double SpotPriceUsdPerMwh,
    double CashBalanceUsd,
    double TickRevenueUsd,
    double TickOpexUsd,
    double LostMwhByCurtailment = 0.0,
    double LostMwhByFaultDerate = 0.0,
    double LostMwhByMaintenanceLoto = 0.0,
    double GridDemandMw = 12.0,
    PlantPosture? TargetPlantPosture = null,
    int PostureTransitionTicksRemaining = 0,
    IReadOnlyList<ElectricalAssetState>? ElectricalAssets = null,
    IReadOnlyList<SensorHealthRecord>? SensorHealth = null,
    PlantBessSubstationTelemetry? BessSubstationTelemetry = null,
    double BessRatedPowerMw = 4.0,
    double BessCapacityMwh = 16.0,
    BessEmsRules? EmsArbitrageRules = null,
    double BessRackTempC = 24.5,
    bool BessHvacFaulted = false,
    bool BessThermalLockoutActive = false,
    bool BessOffGasDetected = false,
    bool UtilityBlackoutActive = false,
    double DieselFuelReservePct = 92.0,
    double UpsChargePct = 100.0,
    bool SequentialRampInActive = false,
    int SequentialRampInRemainingTicks = 0,
    int SubstationTier = 1,
    double ExternalGridFeedMw = 0.0,
    double MaxExportMw = 145.0,
    double EffectivePoiCapMw = 145.0,
    CurtailmentCause ActiveCurtailmentCause = CurtailmentCause.NONE,
    double? AgcCurtailmentCapMw = null,
    double TransmissionCongestionCapMw = 145.0,
    double? ManualPoiCapMw = null,
    bool EconomicCurtailmentEnabled = false,
    double EconomicCurtailmentFloorUsdPerMwh = 0.0,
    double PpaShareRatio = 0.60,
    double PpaPriceUsdPerMwh = 44.0,
    double PoiRampRateLimitMwPerMin = 8.0,
    int RampRateViolationCount = 0,
    double SpilledExcessMwh = 0.0,
    double BessCapturedCurtailmentMwh = 0.0,
    double LostMwhByWindDeficit = 0.0,
    double LostMwhByAgcCurtailment = 0.0,
    double LostMwhByTransmissionCongestion = 0.0,
    double LostMwhByEconomicCurtailment = 0.0,
    SeasonPreset SeasonPreset = SeasonPreset.SPRING_FALL,
    double BaseloadCapacityBoostMw = 0.0,
    double BaseloadPriceMultiplier = 1.0,
    int BaseloadEventTicksRemaining = 0,
    string? ActiveBaseloadEventLabel = null,
    IReadOnlyList<MarketForecastSlot>? Forecast24h = null,
    int BessContainerCount = 4,
    double BessUnitEnergyMwh = 4.0,
    double BessFootprintAcres = 0.56,
    BessUseCaseProfile BessUseCaseProfile = BessUseCaseProfile.DIURNAL_ARBITRAGE,
    BessAutoBalanceSubState AutoBalanceSubState = BessAutoBalanceSubState.IDLE,
    double PoiImportMw = 0.0,
    double TickGridImportCostUsd = 0.0,
    double TickBaseAndPayrollOpexUsd = 0.0,
    double TickMaintenanceUsd = 0.0,
    double TickCapexUsd = 0.0,
    double TickPenaltyUsd = 0.0,
    double TickCashAdjustmentUsd = 0.0,
    double SystemCapacityKwh = 16000.0,
    double SystemStoredEnergyKwh = 8800.0,
    double SystemChargeCurrentA = 0.0,
    double SystemDischargeCurrentA = 0.0,
    double SystemAvgVoltageV = 1320.0,
    double DieselTankCapacityGal = 10_000.0,
    double DieselTotalRuntimeHours = 0.0,
    double DieselHoursSinceLastService = 0.0,
    int DieselLastTestDay = 1,
    int DieselLastTestMinuteOfDay = 360,
    bool DieselFailedToStartLocked = false,
    int DieselTestRunTicksRemaining = 0,
    int DieselSpoolUpTicksRemaining = 0,
    double PoiVoltagePu = 1.0,
    double PoiReactiveTargetMvar = 0.0,
    double PoiReactiveSupportMvar = 0.0,
    double AncillaryReactiveRevenueUsd = 0.0,
    bool PlantEmergencyActive = false,
    long? PlantEmergencyInitiatedTick = null,
    int PlantEmergencyHoldMinutesRemaining = 0,
    PlantEmergencyPhase PlantEmergencyPhase = PlantEmergencyPhase.NONE,
    bool PlantSafetyInspectionPassed = false,
    int PlantEmergencyArmingTicksRemaining = 0,
    IReadOnlyList<string>? InstalledPlantUpgrades = null,
    double DieselStarterBatteryVoltageV = 26.4,
    bool DieselAtsAutoStarted = false,
    int DieselAtsRetransferTicksRemaining = 0,
    int DieselAtsStartDelayTicksRemaining = 0,
    bool IsUpsBuilt = true,
    bool IsAtsBuilt = true,
    bool IsDieselBuilt = true,
    AuxUnitOperatingMode UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
    AuxUnitOperatingMode DieselOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
    AtsTransferMode AtsTransferMode = AtsTransferMode.AUTO,
    int UpsEnergizeTicksRemaining = 0,
    double UpsOutputVoltageV = 125.0,
    double DieselOutputVoltageV = 0.0,
    double AtsBusVoltageV = 480.0,
    double StationAuxLoadKw = DispatchPricingPolicy.StationAuxBaseLoadKw,
    double BessNetPowerMw = 0.0,
    BessChargeSource BessActiveChargeSource = BessChargeSource.NONE,
    double BessRoundTripEfficiencyRatio = 0.90,
    bool BessThermalAutoPaused = false,
    bool BessColdChargeLockoutActive = false,
    BessThermalLoopState BessThermalLoopState = BessThermalLoopState.STANDBY,
    double BessThermalLoopLoadKw = 0.0,
    int UtilityBlackoutTicksRemaining = 0,
    int AgcCurtailmentEventTicksRemaining = 0,
    bool BessFireDamageActive = false,
    IReadOnlyList<OtControllerRuntimeState>? ControllerStates = null,
    double TickPtcRevenueUsd = 0.0,
    double TickRecRevenueUsd = 0.0,
    double TickContractAwardUsd = 0.0,
    ContractsState? ContractsState = null)
{
    [JsonIgnore]
    public ContractsState SafeContractsState => ContractsState ?? ContractsState.Empty;
    [JsonIgnore]
    public IReadOnlyList<OtControllerRuntimeState> SafeControllerStates => ControllerStates ?? Array.Empty<OtControllerRuntimeState>();
    [JsonIgnore]
    public double SystemAvgTempC
    {
        get
        {
            var racks = SafeSubstationTelemetry.SafeRacks;
            if (racks.Count == 0)
            {
                return Math.Round(BessRackTempC, 1);
            }

            double sum = 0.0;
            for (int i = 0; i < racks.Count; i++)
            {
                sum += racks[i].RackTempC;
            }

            return Math.Round(sum / racks.Count, 1);
        }
    }

    public PlantBessSubstationTelemetry SafeSubstationTelemetry => BessSubstationTelemetry ?? PlantBessSubstationTelemetry.Default;
    public BessEmsRules SafeEmsRules => EmsArbitrageRules ?? BessEmsRules.Default;
    public IReadOnlyList<MarketForecastSlot> SafeForecast24h => Forecast24h ?? Array.Empty<MarketForecastSlot>();
    public IReadOnlyList<string> SafeInstalledPlantUpgrades => InstalledPlantUpgrades ?? Array.Empty<string>();
    public bool HasPlantUpgrade(string upgradeId) =>
        InstalledPlantUpgrades is not null
        && InstalledPlantUpgrades.Contains(upgradeId, StringComparer.OrdinalIgnoreCase);
}

public sealed record DailyFinancialSummary(
    int DayNumber,
    double ExportedMwh,
    double RevenueUsd,
    double BaseAndPayrollOpexUsd,
    double MaintenanceSpendUsd,
    double PenaltiesUsd,
    double NetProfitUsd,
    double LostMwhCurtailment,
    double LostMwhFaultDerate,
    double LostMwhMaintenanceLoto,
    double LostMwhWindDeficit = 0.0,
    double LostMwhAgcCurtailment = 0.0,
    double LostMwhTransmissionCongestion = 0.0,
    double LostMwhEconomicCurtailment = 0.0,
    double SpilledExcessMwh = 0.0,
    double BessCapturedCurtailmentMwh = 0.0,
    double CapexSpendUsd = 0.0,
    double CashAdjustmentsUsd = 0.0,
    double ClosingCashBalanceUsd = 0.0,
    double ImportedMwh = 0.0,
    double GridImportRevenueUsd = 0.0,
    double PtcRevenueUsd = 0.0,
    double RecRevenueUsd = 0.0,
    double ContractAwardsUsd = 0.0);

public sealed record CrewResignationNotice(
    string NoticeId,
    string CrewId,
    string CrewName,
    string UnitCode,
    long Tick,
    string Message);

public sealed record WorkEmergencyState(
    string SchemaVersion,
    long Tick,
    double CrewFatiguePct,
    int AvailableCrewSlots,
    int ActiveWorkOrderCount,
    int ActiveEmergencyDispatchCount,
    IReadOnlyList<WorkOrderRecord>? WorkOrders = null,
    int InjuredCrewCount = 0,
    int InjuredCrewRecoveryTicksRemaining = 0,
    IReadOnlyList<CrewUnitState>? CrewRoster = null,
    int MaxHireablePlantCrews = 5,
    int RemoteEmergencyActiveCount = 0,
    IReadOnlyList<int>? FalseEmergencyDispatchDays = null,
    AuthorityFineNotice? PendingAuthorityFine = null,
    IReadOnlyList<PartsShipmentRecord>? PartsShipments = null,
    IReadOnlyList<CraneBookingRecord>? CraneBookings = null,
    ConstructionProjectRecord? ActiveConstructionProject = null,
    SubstationUpgradeProjectRecord? ActiveSubstationUpgrade = null,
    BessConstructionProjectRecord? ActiveBessConstructionProject = null,
    IReadOnlyList<int>? OshaProceduralViolationDays = null,
    IReadOnlyList<PlantUpgradeProjectRecord>? ActivePlantUpgrades = null,
    CrewResignationNotice? PendingCrewResignation = null,
    IReadOnlyList<OpenPositionPosting>? OpenPositionPostings = null)
{
    public IReadOnlyList<PartsShipmentRecord> SafePartsShipments => PartsShipments ?? Array.Empty<PartsShipmentRecord>();
    public IReadOnlyList<CraneBookingRecord> SafeCraneBookings => CraneBookings ?? Array.Empty<CraneBookingRecord>();
    public IReadOnlyList<PlantUpgradeProjectRecord> SafeActivePlantUpgrades => ActivePlantUpgrades ?? Array.Empty<PlantUpgradeProjectRecord>();
    public IReadOnlyList<OpenPositionPosting> SafeOpenPositionPostings => OpenPositionPostings ?? Array.Empty<OpenPositionPosting>();
}

public sealed record ActiveHiddenRootCause(
    string InstanceId,
    string RuleId,
    string TargetEntityId,
    string RequiredWorkOrderSubsystem,
    string SurfaceAlarmCode,
    string SurfaceAlarmText,
    bool ClearedByControllerReboot,
    double IngressProgress = 0.0);

public enum HiddenPropertyKind
{
    BOOL_FLAG,
    HEALTH_PCT,
    COUNTDOWN_TIMER,
    RATE_MODIFIER
}

/// <summary>
/// INTERNAL_ONLY hidden property attached to any plant asset or SCADA sensor for scenario &amp; Chaos Engine logic.
/// Never projected into ScadaSnapshot or surfaced directly to players.
/// </summary>
public sealed record HiddenPropertyRecord(
    string EntityId,
    string PropertyKey,
    HiddenPropertyKind Kind,
    bool BoolValue = false,
    double NumericValue = 0.0,
    int TicksRemaining = 0);

/// <summary>
/// INTERNAL_ONLY per-event/per-zone runtime tracker holding trigger counts, long-horizon cooldowns
/// (e.g., 730-day wildfire vegetation regrowth lockout), and event flags (BL-046).
/// </summary>
public sealed record EventRuntimeTracker(
    string EventId,
    string ZoneScope,
    int TriggerCount = 0,
    int CooldownTicksRemaining = 0,
    long LastTriggeredTick = 0,
    string? LastTriggerSource = null,
    bool Active = false,
    IReadOnlyDictionary<string, string>? Flags = null);

/// <summary>
/// INTERNAL_ONLY bounded cooldown and trigger ledger for ambient Chaos Wrenches (BL-046).
/// </summary>
public sealed record WrenchHistoryRecord(
    string WrenchId,
    string TargetEntityId,
    int TriggerCount = 0,
    int CooldownTicksRemaining = 0,
    long LastTriggeredTick = 0);

/// <summary>
/// INTERNAL_ONLY: Owned exclusively by CHAOS_ENGINE.
/// Must NEVER be projected into ScadaSnapshot or referenced by WindPark.UI.
/// </summary>
public sealed record ChaosInternalState(
    string SchemaVersion,
    long Tick,
    string VisibilityClassification,
    int CalmStreakTicks,
    double CurrentStressScore,
    double MaxAllowedStressScore,
    int CooldownTicksRemaining,
    IReadOnlyList<string> ActiveHiddenRootCauseIds,
    IReadOnlyList<ActiveHiddenRootCause>? ActiveHiddenRootCauses = null,
    IReadOnlyList<HiddenPropertyRecord>? HiddenProperties = null,
    double PublicSentimentScore = 100.0,
    IReadOnlyList<EventRuntimeTracker>? EventTrackers = null,
    IReadOnlyList<WrenchHistoryRecord>? WrenchHistory = null,
    bool DayOneTriggerFired = false,
    int? DayOneTargetMinuteOfDay = null);

public enum WeatherEventMode
{
    NONE,
    FORECAST_PENDING,
    LIGHT_RAIN,
    HIGH_WIND_CAUTION,
    RAIN_FRONT,
    SEVERE_RAIN,
    SEVERE_FLOOD,
    SEVERE_GALE
}

/// <summary>
/// INTERNAL_ONLY: Owned exclusively by WEATHER_SITE.
/// Holds the 7-day rolling weather queue and synoptic/gust/diurnal/front generator state
/// persisted for zero-drift save/load parity. Never projected into ScadaSnapshot.
/// </summary>
/// <summary>
/// INTERNAL_ONLY wind-style regime classification for WindDynamicsSubsystem (BL-136).
/// Never projected into ScadaSnapshot.
/// </summary>
public enum WindStyleKind
{
    SMOOTH_PREVAILING,
    THERMAL_LULL,
    COASTAL_SEA_BREEZE,
    SYNOPTIC_FRONT,
    PRE_FRONTAL_GUSTY,
    SQUALL_GUST_FRONT,
    MARINE_GALE,
    DOWNSLOPE_FOEHN
}

/// <summary>
/// INTERNAL_ONLY boundary-transition easing profile between WindStyleKind regimes (BL-136).
/// </summary>
public enum WindTransitionProfile
{
    S_CURVE,
    SHARP_FRONT,
    VEER_ROTATION
}

/// <summary>
/// INTERNAL_ONLY wind-style state machine and boundary-transition state owned exclusively by WEATHER_SITE (BL-136).
/// Persisted in save-game files for zero-drift deterministic replay; never projected into ScadaSnapshot.
/// </summary>
public sealed record WindDynamicsInternalState(
    WindStyleKind CurrentStyle = WindStyleKind.SMOOTH_PREVAILING,
    WindStyleKind TargetStyle = WindStyleKind.SMOOTH_PREVAILING,
    WindTransitionProfile TransitionProfile = WindTransitionProfile.S_CURVE,
    int TransitionElapsedTicks = 0,
    int TransitionDurationTicks = 0,
    double StartDirectionOffsetDeg = 0.0,
    double TargetDirectionOffsetDeg = 0.0,
    double StartSpeedScale = 1.0,
    double TargetSpeedScale = 1.0,
    int ActiveStyleHoldTicksRemaining = 0)
{
    public static readonly WindDynamicsInternalState Default = new();
}

/// <summary>
/// Shared hysteresis deadband evaluator preventing repeat threshold alarm chatter on continuous sensors (BL-183).
/// </summary>
public static class AlarmHysteresis
{
    public static bool EvaluateRising(ref uint mask, uint flag, double value, double triggerAt, double clearAt)
    {
        bool latched = (mask & flag) != 0;
        if (!latched && value >= triggerAt)
        {
            mask |= flag;
            return true;
        }
        if (latched && value <= clearAt)
        {
            mask &= ~flag;
        }
        return false;
    }

    public static bool EvaluateFalling(ref uint mask, uint flag, double value, double triggerAt, double clearAt)
    {
        bool latched = (mask & flag) != 0;
        if (!latched && value <= triggerAt)
        {
            mask |= flag;
            return true;
        }
        if (latched && value >= clearAt)
        {
            mask &= ~flag;
        }
        return false;
    }

    public static void ClearIfAtOrBelow(ref uint mask, uint flag, double value, double clearAt)
    {
        if ((mask & flag) != 0 && value <= clearAt)
        {
            mask &= ~flag;
        }
    }

    public static void ClearIfAtOrAbove(ref uint mask, uint flag, double value, double clearAt)
    {
        if ((mask & flag) != 0 && value >= clearAt)
        {
            mask &= ~flag;
        }
    }
}

[Flags]
public enum TurbineAlarmHysteresisFlags : uint
{
    None = 0u,
    StatorWarn = 1u << 0,
    StatorDerate = 1u << 1,
    StatorTrip = 1u << 2,
    ConvWarn = 1u << 3,
    ConvDerate = 1u << 4,
    ConvTrip = 1u << 5,
    AmbientDerate = 1u << 6,
    IntakeFouling = 1u << 7,
    CoolerTopDeltaT = 1u << 8,
    VibWarn = 1u << 9,
    NoiseWarn = 1u << 10,
    YawAmbientWarn = 1u << 11,
    YawMotorWarn = 1u << 12,
    YawMotorTrip = 1u << 13,
    GearOilDebris = 1u << 14,
    BladeIceWarn = 1u << 15,
    BladeIceCrit = 1u << 16
}

[Flags]
public enum PlantAlarmHysteresisFlags : uint
{
    None = 0u,
    XfmrOilWarn = 1u << 0,
    XfmrDgaWarn = 1u << 1,
    SubThermalCamWarn = 1u << 2,
    BessThermalCamWarn = 1u << 3
}

[Flags]
public enum WeatherAlarmHysteresisFlags : uint
{
    None = 0u,
    LightRain = 1u << 0,
    ModerateRain = 1u << 1,
    SevereRain = 1u << 2,
    ExtremeFlood = 1u << 3,
    HighWind = 1u << 4,
    SevereGale = 1u << 5
}

public sealed record WeatherInternalState(
    IReadOnlyList<ScheduledWeatherQueueEntry>? InternalWeatherQueue = null,
    WeatherEventMode ActiveEvent = WeatherEventMode.NONE,
    WeatherEventMode PendingArrivalEvent = WeatherEventMode.NONE,
    int EventTicksRemaining = 0,
    int CooldownTicksRemaining = 90,
    bool ForecastAnnounced = false,
    double SynopticWindOffsetMps = 0.0,
    double GustPerturbationMps = 0.0,
    double DiurnalPhaseShiftHours = 0.0,
    double DiurnalAmplitudeScale = 1.0,
    bool CycleModifiersInitialized = false,
    WindDynamicsInternalState? WindDynamics = null,
    uint AlarmHysteresisMask = 0u)
{
    public static readonly WeatherInternalState Default = new(
        InternalWeatherQueue: Array.Empty<ScheduledWeatherQueueEntry>(),
        WindDynamics: WindDynamicsInternalState.Default);

    [JsonIgnore]
    public IReadOnlyList<ScheduledWeatherQueueEntry> SafeInternalWeatherQueue =>
        InternalWeatherQueue ?? Array.Empty<ScheduledWeatherQueueEntry>();

    [JsonIgnore]
    public WindDynamicsInternalState SafeWindDynamics =>
        WindDynamics ?? WindDynamicsInternalState.Default;
}

/// <summary>
/// INTERNAL_ONLY: Owned exclusively by PLANT_BESS_GRID.
/// Holds hidden backup diesel mechanical health/lifespan and AR(1) demand noise state.
/// Never projected into ScadaSnapshot.
/// </summary>
public sealed record PlantBessGridInternalState(
    double DieselHealthPct = 100.0,
    double DieselLifespanPct = 100.0,
    double DemandNoiseOffsetRatio = 0.0,
    uint AlarmHysteresisMask = 0u)
{
    public static readonly PlantBessGridInternalState Default = new();
}

/// <summary>
/// INTERNAL_ONLY: Owned exclusively by TURBINE_SUBSYSTEMS.
/// Holds per-turbine hidden wear, latent composite delamination, pitch seal seepage,
/// LPS receptor integrity, and yaw backup battery capacity health. Never projected into ScadaSnapshot.
/// </summary>
public sealed record TurbineInternalState(
    double BearingMicroPittingStage = 0.0,
    double YawBackupBatteryHealthPct = 100.0,
    bool SubsurfaceDelaminationLatent = false,
    double PitchSealSeepageRate = 0.0,
    double LpsReceptorIntegrityPct = 100.0,
    double YawMotorWearPct = 0.0,
    double YawBrakeDragMultiplier = 1.0,
    double GearboxPumpWearPct = 0.0,
    double CoolingFanWearPct = 0.0,
    double ConverterPumpWearPct = 0.0,
    double ConverterCoolantSeepageRate = 0.0,
    double CoolerTopFoulingPct = 0.0,
    double MainBearingWearPct = 0.0,
    double GearboxBearingWearPct = 0.0,
    double GeneratorBearingWearPct = 0.0,
    double PitchBearingWearPct = 0.0,
    double YawBearingWearPct = 0.0,
    int BearingTripOverrideCount = 0,
    BearingAssemblyKind TrippedBearingAssembly = BearingAssemblyKind.NONE,
    uint AlarmHysteresisMask = 0u)
{
    public static readonly TurbineInternalState Default = new();
}

/// <summary>
/// INTERNAL_ONLY: Hidden per-crew chronic-overwork burnout state (BL-112).
/// Never projected into ScadaSnapshot or exposed numerically in UI.
/// </summary>
public sealed record CrewBurnoutInternalState(
    double BurnoutPct = 0.0,
    bool BurnoutWarningEmitted = false,
    int LastResignationRollDay = 0)
{
    public static readonly CrewBurnoutInternalState Default = new();
}

/// <summary>
/// INTERNAL_ONLY: Hidden per-crew within-tier XP progression state (BL-110).
/// Never projected into ScadaSnapshot or exposed numerically in UI.
/// </summary>
public sealed record CrewExperienceInternalState(
    double ExperienceXp = 0.0,
    int CompletedQualifiedJobs = 0)
{
    public static readonly CrewExperienceInternalState Default = new();
}

/// <summary>
/// INTERNAL_ONLY: Symmetric LOG-201/LOG-104 crane weather standby alert tracking persisted in save-game state (BL-183).
/// </summary>
public sealed record CraneStandbyAlertState(
    long LastChangeTick = 0,
    bool StandbyAlertActive = false);

/// <summary>
/// INTERNAL_ONLY: Hidden WORK_FLEET_EMERGENCY internal state persisted in save-game.schema.json.
/// </summary>
public sealed record WorkEmergencyInternalState(
    IReadOnlyDictionary<string, CrewBurnoutInternalState>? CrewBurnout = null,
    IReadOnlyDictionary<string, CrewExperienceInternalState>? CrewExperience = null,
    IReadOnlyDictionary<string, CraneStandbyAlertState>? CraneStandbyAlerts = null)
{
    private static readonly IReadOnlyDictionary<string, CrewBurnoutInternalState> EmptyCrewBurnout =
        new Dictionary<string, CrewBurnoutInternalState>(0, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, CrewExperienceInternalState> EmptyCrewExperience =
        new Dictionary<string, CrewExperienceInternalState>(0, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, CraneStandbyAlertState> EmptyCraneStandbyAlerts =
        new Dictionary<string, CraneStandbyAlertState>(0, StringComparer.OrdinalIgnoreCase);

    public static readonly WorkEmergencyInternalState Default = new(EmptyCrewBurnout, EmptyCrewExperience, EmptyCraneStandbyAlerts);

    [JsonIgnore]
    public IReadOnlyDictionary<string, CrewBurnoutInternalState> SafeCrewBurnout => CrewBurnout ?? EmptyCrewBurnout;

    [JsonIgnore]
    public IReadOnlyDictionary<string, CrewExperienceInternalState> SafeCrewExperience => CrewExperience ?? EmptyCrewExperience;

    [JsonIgnore]
    public IReadOnlyDictionary<string, CraneStandbyAlertState> SafeCraneStandbyAlerts => CraneStandbyAlerts ?? EmptyCraneStandbyAlerts;

    public CrewExperienceInternalState GetCrewExperience(string crewId)
    {
        if (string.IsNullOrWhiteSpace(crewId) || CrewExperience is null)
        {
            return CrewExperienceInternalState.Default;
        }

        if (CrewExperience.TryGetValue(crewId, out var found))
        {
            return found;
        }

        foreach (var kv in CrewExperience)
        {
            if (string.Equals(kv.Key, crewId, StringComparison.OrdinalIgnoreCase))
            {
                return kv.Value;
            }
        }

        return CrewExperienceInternalState.Default;
    }

    public CrewBurnoutInternalState GetCrewBurnout(string crewId)
    {
        if (string.IsNullOrWhiteSpace(crewId) || CrewBurnout is null)
        {
            return CrewBurnoutInternalState.Default;
        }

        if (CrewBurnout.TryGetValue(crewId, out var found))
        {
            return found;
        }

        foreach (var kv in CrewBurnout)
        {
            if (string.Equals(kv.Key, crewId, StringComparison.OrdinalIgnoreCase))
            {
                return kv.Value;
            }
        }

        return CrewBurnoutInternalState.Default;
    }

    public WorkEmergencyInternalState WithCrewBurnout(string crewId, CrewBurnoutInternalState state)
    {
        var next = new Dictionary<string, CrewBurnoutInternalState>(SafeCrewBurnout.Count + 1, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in SafeCrewBurnout)
        {
            next[kv.Key] = kv.Value;
        }
        next[crewId] = state;
        return this with { CrewBurnout = next };
    }

    public WorkEmergencyInternalState WithoutCrewBurnout(string crewId)
    {
        if (CrewBurnout is null || CrewBurnout.Count == 0)
        {
            return this;
        }

        var next = new Dictionary<string, CrewBurnoutInternalState>(SafeCrewBurnout.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in SafeCrewBurnout)
        {
            if (!string.Equals(kv.Key, crewId, StringComparison.OrdinalIgnoreCase))
            {
                next[kv.Key] = kv.Value;
            }
        }
        return this with { CrewBurnout = next };
    }
}

/// <summary>
/// INTERNAL_ONLY: Compile-time firewalled domain-engine internal state sibling alongside ChaosInternalState.
/// Persisted in save-game.schema.json and omitted structurally from ScadaSnapshot.
/// </summary>
public sealed record DomainInternalState(
    string SchemaVersion = "0.5.0",
    long Tick = 0,
    string VisibilityClassification = "INTERNAL_ONLY",
    WeatherInternalState? Weather = null,
    PlantBessGridInternalState? PlantBessGrid = null,
    IReadOnlyDictionary<string, TurbineInternalState>? Turbines = null,
    WorkEmergencyInternalState? WorkEmergency = null)
{
    private static readonly IReadOnlyDictionary<string, TurbineInternalState> EmptyTurbines =
        new Dictionary<string, TurbineInternalState>(0, StringComparer.OrdinalIgnoreCase);

    public static readonly DomainInternalState Default = new(
        SchemaVersion: "0.5.0",
        Tick: 0,
        VisibilityClassification: "INTERNAL_ONLY",
        Weather: WeatherInternalState.Default,
        PlantBessGrid: PlantBessGridInternalState.Default,
        Turbines: EmptyTurbines,
        WorkEmergency: WorkEmergencyInternalState.Default);

    [JsonIgnore]
    public WeatherInternalState SafeWeather => Weather ?? WeatherInternalState.Default;

    [JsonIgnore]
    public PlantBessGridInternalState SafePlantBessGrid => PlantBessGrid ?? PlantBessGridInternalState.Default;

    [JsonIgnore]
    public IReadOnlyDictionary<string, TurbineInternalState> SafeTurbines => Turbines ?? EmptyTurbines;

    [JsonIgnore]
    public WorkEmergencyInternalState SafeWorkEmergency => WorkEmergency ?? WorkEmergencyInternalState.Default;

    public TurbineInternalState GetTurbine(string turbineId)
    {
        if (string.IsNullOrWhiteSpace(turbineId) || Turbines is null)
        {
            return TurbineInternalState.Default;
        }

        if (Turbines.TryGetValue(turbineId, out var found))
        {
            return found;
        }

        foreach (var kv in Turbines)
        {
            if (string.Equals(kv.Key, turbineId, StringComparison.OrdinalIgnoreCase))
            {
                return kv.Value;
            }
        }

        return TurbineInternalState.Default;
    }

    public DomainInternalState WithTurbine(string turbineId, TurbineInternalState state)
    {
        var next = new Dictionary<string, TurbineInternalState>(SafeTurbines.Count + 1, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in SafeTurbines)
        {
            next[kv.Key] = kv.Value;
        }
        next[turbineId] = state;
        return this with { Turbines = next };
    }
}

public sealed record SimulationWorldState(
    long Tick,
    WeatherSiteState WeatherSite,
    TurbineFleetState TurbineFleet,
    PlantBessGridState PlantBessGrid,
    WorkEmergencyState WorkEmergency,
    ChaosInternalState ChaosInternal,
    DomainInternalState? DomainInternal = null)
{
    [JsonIgnore]
    public DomainInternalState SafeDomainInternal => DomainInternal ?? DomainInternalState.Default;
}
