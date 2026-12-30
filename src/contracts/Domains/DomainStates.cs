using System.Text.Json.Serialization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

public enum TurbineOperationalState
{
    STANDBY,
    NOMINAL,
    POWER_MAX,
    PITCH_TO_FEATHER,
    HIGH_WIND_WARN,
    DERATED,
    CURTAILMENT,
    YAW_CABLE_UNTWIST,
    FAULT_TRIP,
    LOTO_MAINTENANCE
}

public enum DrivetrainArchetype
{
    GEARED_DFIG,
    GEARED_FULL_CONVERTER,
    DIRECT_DRIVE_SYNCHRONOUS
}

public enum WindExposureTier
{
    LEADING_EDGE,
    MID_ARRAY,
    TRAILING_WAKE
}

public enum PlantPosture
{
    NORMAL_AUTO_DISPATCH,
    STORM_HIGH_WIND_SAFE_MODE,
    CURTAILMENT_GRID_HOLD,
    EMERGENCY_PLANT_TRIP
}

public enum PlantEmergencyPhase
{
    NONE,
    STEP_1_GENERAL_ALARM_EVACUATION,
    STEP_4_BESS_IDLE,
    STEP_5_TURBINE_SPIN_DOWN,
    STEP_6_ISOLATE_SWITCHYARD,
    STEP_7_NORMALIZE_CONTROLS,
    STEP_8_AWAITING_SAFETY_INSPECTION,
    STEP_8_READY_FOR_RESET,
    STEP_9_SYS_ARMING
}

public enum AuxBusSource
{
    GRID_STATION_SERVICE,
    BACKUP_DIESEL_GENERATOR,
    BESS_ISLANDED_PCS,
    UPS_BATTERY,
    DE_ENERGIZED
}

public enum AuxUnitOperatingMode
{
    IDLE_OFF,
    AUTO_STANDBY,
    START_RUN
}

public enum AtsTransferMode
{
    AUTO,
    MANUAL_GRID,
    MANUAL_DIESEL,
    MANUAL_BESS,
    MANUAL_UPS,
    MANUAL_OFF
}

public enum BessPcsMode
{
    IDLE,
    CHARGE_CURTAILMENT,
    CHARGE_ARBITRAGE,
    DISCHARGE_FIRM,
    DISCHARGE_ARBITRAGE,
    AUTO_PLANT_BALANCE,
    ISLANDED_BLACK_START,
    FAULT_ISOLATED
}

public enum BessAutoBalanceSubState
{
    IDLE,
    CHARGING,
    DISCHARGING,
    INHIBITED
}

public enum BessUseCaseProfile
{
    RAMP_STABILIZATION,
    CURTAILMENT_CAPTURE,
    DIURNAL_ARBITRAGE,
    HYBRID_FULL_FIRM
}

public sealed record BessExpansionBlockSpec(
    string BlockType,
    string DisplayName,
    double AddedPowerMw,
    double AddedEnergyMwh,
    int AddedContainers,
    double CapExUsd,
    string Description);

/// <summary>
/// Real-world modular containerized LFP BESS sizing, footprint, Substation Tier ceilings &amp; use-case classification (BL-045).
/// </summary>
public static class BessSizingCatalog
{
    public const double DefaultUnitEnergyMwh = 4.0;

    public static readonly IReadOnlyList<BessExpansionBlockSpec> Blocks =
    [
        new("PCS_POWER_2MW", "+2 MW PCS Inverter Skid", 2.0, 0.0, 0, 480_000.0, "Adds 2 MW bidirectional PCS capacity to raise charge/discharge power & firming ramp rate."),
        new("LFP_RACK_2MWH", "+2 MWh LFP Cell Rack", 0.0, 2.0, 1, 380_000.0, "Adds a compact 2.0 MWh liquid-cooled LFP battery cell rack to top off storage capacity."),
        new("LFP_CONTAINER_4MWH", "+4 MWh LFP Container", 0.0, 4.0, 1, 720_000.0, "Adds one 40-ft liquid-cooled 4.0 MWh LFP enclosure to extend storage duration & lower C-rate thermal wear."),
        new("HYBRID_BLOCK_2MW_10MWH", "+2 MW / 10 MWh Block", 2.0, 10.0, 3, 2_150_000.0, "Modular utility storage block: 10 MWh LFP containers + 2 MW PCS inverter skid."),
        new("HYBRID_BLOCK_4MW_16MWH", "+4 MW / 16 MWh 4-Hr Block", 4.0, 16.0, 4, 3_400_000.0, "Turnkey utility block: 4 × 4.0 MWh LFP containers + 4 MW PCS + MV step-up skid.")
    ];

    public static BessExpansionBlockSpec? FindBlock(string? blockType) =>
        Blocks.FirstOrDefault(b => string.Equals(b.BlockType, blockType, StringComparison.OrdinalIgnoreCase));

    public static (double MaxPowerMw, double MaxEnergyMwh, int MaxContainers) GetTierCeilings(int substationTier, int mapMaxPads = 48) =>
        ExpansionPricingPolicy.GetMaxBessCeilingsForTier(substationTier, mapMaxPads);

    public static int ComputeContainerCount(double capacityMwh, double unitEnergyMwh = DefaultUnitEnergyMwh) =>
        capacityMwh <= 0.01 ? 0 : Math.Max(1, (int)Math.Ceiling(capacityMwh / Math.Max(1.0, unitEnergyMwh)));

    public static double ComputeFootprintAcres(double ratedPowerMw, double capacityMwh) =>
        (ratedPowerMw <= 0.01 && capacityMwh <= 0.01)
            ? 0.0
            : Math.Round(Math.Max(0.40, (capacityMwh / 35.0) + (ratedPowerMw * 0.025)), 2);

    public static BessUseCaseProfile ClassifyUseCase(double ratedPowerMw, double capacityMwh)
    {
        if (ratedPowerMw <= 0.01 || capacityMwh <= 0.01) return BessUseCaseProfile.RAMP_STABILIZATION;
        double durationHours = capacityMwh / Math.Max(0.5, ratedPowerMw);
        return durationHours switch
        {
            < 1.5 => BessUseCaseProfile.RAMP_STABILIZATION,
            < 2.75 => BessUseCaseProfile.CURTAILMENT_CAPTURE,
            <= 4.5 => BessUseCaseProfile.DIURNAL_ARBITRAGE,
            _ => BessUseCaseProfile.HYBRID_FULL_FIRM
        };
    }
}

public enum WorkOrderSubsystem
{
    ROTOR_BLADES_PITCH,
    DRIVETRAIN_GEARBOX,
    GENERATOR_STATOR,
    BRAKING_SPEED,
    YAW_TOWER_NACELLE,
    NACELLE_HOUSING_SEAL,
    CONVERTER_ELECTRICAL,
    CMS_ANCILLARY,
    MV_FEEDER_SUBSTATION,
    BESS_PCS,
    CIVIL_ROAD_PAD
}

public enum WorkOrderType
{
    PREVENTIVE,
    CORRECTIVE,
    MAJOR_COMPONENT_SWAP,
    LONGEVITY_INSPECTION,
    ROUTINE_COMPLIANCE,
    EMERGENCY_SAFETY_INSPECTION,
    EMERGENCY_RESCUE_RESPONSE,
    CIVIL_REPAIR
}

public static class WorkOrderPolicy
{
    /// <summary>
    /// Returns true for any work order requiring field crews to enter a wind turbine nacelle
    /// or work on the immediate turbine grounds/pad (requires operator Park + LOTO).
    /// Non-turbine equipment (BESS, transmission/substation feeders, civil roads) and immediate
    /// emergency rescue extraction do not require turbine LOTO.
    /// </summary>
    public static bool RequiresTurbineLoto(WorkOrderSubsystem subsystem, WorkOrderType workType)
    {
        if (workType is WorkOrderType.EMERGENCY_RESCUE_RESPONSE or WorkOrderType.CIVIL_REPAIR)
        {
            return false;
        }

        return subsystem is not (
            WorkOrderSubsystem.BESS_PCS
            or WorkOrderSubsystem.MV_FEEDER_SUBSTATION
            or WorkOrderSubsystem.CIVIL_ROAD_PAD);
    }
}

public enum RoutineInspectionKind
{
    COMPLIANCE_INSPECTION,
    SAFETY_INSPECTION,
    GROUNDS_INSPECTION
}

public enum PitchFeatherAlgorithm
{
    BALANCED_NOMINAL,
    WAKE_SHADOW_RECOVERY,
    LEADING_LOW_WIND_BOOST,
    HIGH_WIND_LOAD_SHED,
    AGGRESSIVE_MAX_OUTPUT,
    CONSERVATIVE_LOW_WEAR,
    NOISE_SUPPRESSION_TIP_TURBULENCE
}

    public enum BladeHeaterMode
    {
        AUTO,
        MANUAL_ON,
        OFF
    }

    public enum HvacRecirculationMode
    {
        FRESH_AIR,
        SMOKE_RECIRC
    }

    public enum HvacCoolingMode
    {
        AUTO,
        ECO_OFF
    }

    public enum HighWindOperationMode
    {
        STANDARD_CUTOUT,
        HIGH_WIND_RIDE_THROUGH
    }

    public enum ReactivePowerMode
    {
        UNITY_PF,
        AUTO_VOLTAGE_Q,
        MANUAL_MVAR,
        STOPPED_ROTOR_STATCOM
    }

    public enum ComplianceOverrideSetting
    {
        INHERIT,
        FORCE_ON,
        FORCE_OFF
    }

    public sealed record TurbineEnvironmentalOverrides(
        bool InheritFleet = true,
        bool NightLowNoiseEnabled = false,
        ComplianceOverrideSetting ShadowFlickerOverride = ComplianceOverrideSetting.INHERIT,
        ComplianceOverrideSetting BatCurtailmentOverride = ComplianceOverrideSetting.INHERIT)
    {
        public static readonly TurbineEnvironmentalOverrides Default = new();
    }

    public enum WildlifeCurtailmentPolicy
    {
        MANUAL,
        AUTO_SMART
    }

    public enum FleetAutomationProgramId
    {
        WIND,
        SCHEDULE,
        DEFAULT
    }

    public enum FleetWindHwrtAction
    {
        RIDE_THROUGH,
        PARK
    }

    public enum FleetWindStdAction
    {
        DERATE_70,
        DERATE_50,
        PARK
    }

    public enum FleetAcousticMode
    {
        STANDARD,
        LOW_NOISE
    }

    public enum FleetDefaultRunPosture
    {
        RUN,
        PARKED
    }

    public enum FleetAutomationHistoryCategory
    {
        TRIGGERS,
        EDITS,
        UNITS
    }

    public sealed record FleetWindProgramConfig(
        bool Enabled = false,
        double ThresholdMps = 22.0,
        FleetWindHwrtAction HwrtAction = FleetWindHwrtAction.RIDE_THROUGH,
        FleetWindStdAction StdAction = FleetWindStdAction.DERATE_70,
        PitchFeatherAlgorithm PitchAlgorithm = PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED);

    public sealed record FleetScheduleProgramConfig(
        bool Enabled = false,
        int StartMinuteOfDay = 1320,
        int EndMinuteOfDay = 360,
        FleetAcousticMode AcousticMode = FleetAcousticMode.LOW_NOISE,
        int PowerLimitPct = 85,
        bool BatSmartCurtailment = true);

    public sealed record FleetDefaultProgramConfig(
        FleetDefaultRunPosture RunPosture = FleetDefaultRunPosture.RUN,
        int PowerLimitPct = 100,
        PitchFeatherAlgorithm PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL,
        HighWindOperationMode HighWindMode = HighWindOperationMode.STANDARD_CUTOUT,
        FleetAcousticMode AcousticMode = FleetAcousticMode.STANDARD,
        bool BatSmartCurtailment = false);

    public sealed record FleetAutomationHistoryEntry(
        int DayNumber,
        int MinuteOfDay,
        FleetAutomationHistoryCategory Category,
        string EventLabel,
        string Target,
        string Details);

    /// <summary>
    /// Simplified fleet-wide best-effort automation state owned by TURBINE_SUBSYSTEMS (BL-161).
    /// Fixed priority: 1. WIND -> 2. SCHEDULE -> 3. DEFAULT.
    /// </summary>
    public sealed record FleetAutomationState(
        FleetAutomationProgramId ActiveProgram,
        bool WindProgramLatched,
        int WindDwellRemainingMin,
        FleetWindProgramConfig Wind,
        FleetScheduleProgramConfig Schedule,
        FleetDefaultProgramConfig DefaultProgram,
        IReadOnlyList<FleetAutomationHistoryEntry> History,
        bool ManualOverrideHold = false,
        bool BumplessSuppressWindUntilClear = false,
        bool BumplessSuppressScheduleUntilClear = false,
        FleetAcousticMode? TargetDefaultAcousticMode = null,
        int DefaultAcousticTransitionTicks = 0,
        FleetAcousticMode? TargetScheduleAcousticMode = null,
        int ScheduleAcousticTransitionTicks = 0)
    {
        public const int MaxHistoryEntries = 80;
        public const double WindReleaseDeadbandMps = 2.0;
        public const int WindReleaseDwellMin = 10;
        public const int AcousticTransitionTicks = 2;

        public static readonly FleetAutomationState Default = CreateDefault(preconfigureTexasBaseline: false);

        [JsonIgnore]
        public IReadOnlyList<FleetAutomationHistoryEntry> SafeHistory => History ?? Array.Empty<FleetAutomationHistoryEntry>();

        public static FleetAutomationState CreateDefault(bool preconfigureTexasBaseline = false)
        {
            if (preconfigureTexasBaseline)
            {
                return CreateTexasStarterBaseline();
            }

            return new FleetAutomationState(
                ActiveProgram: FleetAutomationProgramId.DEFAULT,
                WindProgramLatched: false,
                WindDwellRemainingMin: 0,
                Wind: new FleetWindProgramConfig(Enabled: false),
                Schedule: new FleetScheduleProgramConfig(Enabled: false),
                DefaultProgram: new FleetDefaultProgramConfig(),
                History: Array.Empty<FleetAutomationHistoryEntry>());
        }

        public static FleetAutomationState CreateTexasStarterBaseline() =>
            new(
                ActiveProgram: FleetAutomationProgramId.DEFAULT,
                WindProgramLatched: false,
                WindDwellRemainingMin: 0,
                Wind: new FleetWindProgramConfig(
                    Enabled: true,
                    ThresholdMps: 22.0,
                    HwrtAction: FleetWindHwrtAction.RIDE_THROUGH,
                    StdAction: FleetWindStdAction.DERATE_70,
                    PitchAlgorithm: PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED),
                Schedule: new FleetScheduleProgramConfig(
                    Enabled: true,
                    StartMinuteOfDay: 1320,
                    EndMinuteOfDay: 360,
                    AcousticMode: FleetAcousticMode.LOW_NOISE,
                    PowerLimitPct: 85,
                    BatSmartCurtailment: true),
                DefaultProgram: new FleetDefaultProgramConfig(
                    RunPosture: FleetDefaultRunPosture.RUN,
                    PowerLimitPct: 100,
                    PitchAlgorithm: PitchFeatherAlgorithm.BALANCED_NOMINAL,
                    HighWindMode: HighWindOperationMode.STANDARD_CUTOUT,
                    AcousticMode: FleetAcousticMode.STANDARD,
                    BatSmartCurtailment: false),
                History:
                [
                    new FleetAutomationHistoryEntry(
                        DayNumber: 1,
                        MinuteOfDay: 360,
                        Category: FleetAutomationHistoryCategory.TRIGGERS,
                        EventLabel: "Baseline Started",
                        Target: "Default",
                        Details: "Baseline program started (Wind >= 22.0 m/s, Schedule 22:00 to 06:00, Default 100%).")
                ]);

        public static bool IsMinuteInWindow(int minuteOfDay, int startMinuteOfDay, int endMinuteOfDay)
        {
            int now = ((minuteOfDay % 1440) + 1440) % 1440;
            int start = ((startMinuteOfDay % 1440) + 1440) % 1440;
            int end = ((endMinuteOfDay % 1440) + 1440) % 1440;
            if (start == end) return true;
            return start < end
                ? (now >= start && now < end)
                : (now >= start || now < end);
        }

        public static string FormatProgramDisplayName(FleetAutomationProgramId id) => id switch
        {
            FleetAutomationProgramId.WIND => "Wind",
            FleetAutomationProgramId.SCHEDULE => "Schedule",
            _ => "Default"
        };

        public static string FormatActiveModeDisplayName(FleetAutomationState state) =>
            state.ManualOverrideHold ? "Override / Hold" : FormatProgramDisplayName(state.ActiveProgram);

        public static string FormatMinuteOfDay(int minuteOfDay)
        {
            int m = ((minuteOfDay % 1440) + 1440) % 1440;
            return $"{m / 60:D2}:{m % 60:D2}";
        }

        public FleetAutomationState AppendHistory(
            int dayNumber,
            int minuteOfDay,
            FleetAutomationHistoryCategory category,
            string eventLabel,
            string target,
            string details)
        {
            string safeLabel = eventLabel.Length > 48 ? eventLabel[..48] : eventLabel;
            string safeTarget = target.Length > 64 ? target[..64] : target;
            string safeDetails = details.Length > 240 ? details[..240] : details;
            var entry = new FleetAutomationHistoryEntry(
                DayNumber: Math.Max(1, dayNumber),
                MinuteOfDay: Math.Clamp(minuteOfDay, 0, 1439),
                Category: category,
                EventLabel: safeLabel,
                Target: safeTarget,
                Details: safeDetails);

            var current = SafeHistory;
            int keepCount = Math.Min(current.Count, MaxHistoryEntries - 1);
            var next = new List<FleetAutomationHistoryEntry>(keepCount + 1) { entry };
            for (int i = 0; i < keepCount; i++)
            {
                next.Add(current[i]);
            }
            return this with { History = next };
        }
    }

public enum TurbineTransitionPhase
{
    NONE,
    SPINNING_DOWN_PITCH,
    SPINNING_DOWN_BREAKER,
    SPINNING_DOWN_BRAKE,
    STARTING_YAW_ALIGNMENT,
    STARTING_BRAKE_RELEASE,
    STARTING_GRID_SYNC,
    PLC_REBOOTING,
    EMERGENCY_SYS_ARMING,
    YAW_UNTWISTING,
    ROTOR_INDEXING,
    PITCH_EXERCISING
}

public sealed record PitchAlgorithmSpec(
    PitchFeatherAlgorithm Algorithm,
    string DisplayName,
    string ShortBadge,
    string OperationalSummary,
    double WakeWidthScale,
    double WakeDepthScale,
    double WakeRangeScale,
    double BaseWearScale);

public static class PitchAlgorithmCatalog
{
    private static readonly IReadOnlyDictionary<PitchFeatherAlgorithm, PitchAlgorithmSpec> Specs =
        new Dictionary<PitchFeatherAlgorithm, PitchAlgorithmSpec>
        {
            [PitchFeatherAlgorithm.BALANCED_NOMINAL] = new(
                PitchFeatherAlgorithm.BALANCED_NOMINAL,
                "Balanced Nominal (OEM Default)",
                "NOMINAL",
                "Standard OEM pitch schedule balanced for moderate winds (1.0x yield, 1.0x wake, 1.0x wear).",
                WakeWidthScale: 1.00, WakeDepthScale: 1.00, WakeRangeScale: 1.00, BaseWearScale: 1.00),

            [PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY] = new(
                PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY,
                "Wake-Shadow Recovery",
                "WAKE-REC",
                "Tuned for turbulent downwind wake air: +13% power recovery when wake-shadowed (>= 5% deficit), slightly lower wear (0.94x) and slimmer wake.",
                WakeWidthScale: 0.92, WakeDepthScale: 0.90, WakeRangeScale: 0.95, BaseWearScale: 0.94),

            [PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST] = new(
                PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST,
                "Leading-Edge Low-Wind Capture",
                "LOW-WND",
                "Fine-pitch high-lift curve for calm leading-edge air (< 9.0 m/s: +15% power); heavier cyclic load in strong wind (> 11.5 m/s: 1.22x wear).",
                WakeWidthScale: 1.14, WakeDepthScale: 1.12, WakeRangeScale: 1.06, BaseWearScale: 1.05),

            [PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED] = new(
                PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED,
                "High-Wind Load Shedding",
                "HI-SHED",
                "Proactive gust-alleviation feathering: cuts wear by ~28% in high winds (>= 12.5 m/s) and narrows wake (0.84x), trading ~7% power in lighter winds.",
                WakeWidthScale: 0.84, WakeDepthScale: 0.82, WakeRangeScale: 0.90, BaseWearScale: 0.78),

            [PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT] = new(
                PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT,
                "Aggressive Over-Boost (Max Yield)",
                "MAX-YLD",
                "Aggressive thrust & tip-speed: +12% yield (up to 1.06x peak), BUT casts an extra-deep wake cone (1.85x range, 1.58x width, 1.65x deficit; can reach 2 downstream turbines!) and 1.42x wear.",
                WakeWidthScale: 1.58, WakeDepthScale: 1.65, WakeRangeScale: 1.85, BaseWearScale: 1.42),

            [PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR] = new(
                PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR,
                "Conservative Low-Demand / Low-Wear",
                "LOW-PWR",
                "Feathered conservation mode: reduces output to ~74% while remaining NOMINAL, slashes mechanical wear & oil burn (0.65x), and shrinks downstream wake (0.72x width, 0.78x range).",
                WakeWidthScale: 0.72, WakeDepthScale: 0.70, WakeRangeScale: 0.78, BaseWearScale: 0.65),

            [PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE] = new(
                PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE,
                "Noise Suppression / Reduce Tip Turbulence",
                "QUIET",
                "Acoustic tip-vortex suppression pitch schedule: 3% generating capacity reduction (0.97x yield) for a -15 dBA acoustic noise reduction and smoother tip wake (0.92x wake, 0.94x wear).",
                WakeWidthScale: 0.92, WakeDepthScale: 0.92, WakeRangeScale: 0.95, BaseWearScale: 0.94)
        };

    public static IReadOnlyList<PitchAlgorithmSpec> All { get; } = Enum.GetValues<PitchFeatherAlgorithm>().Select(a => Specs[a]).ToList();

    public static PitchAlgorithmSpec Get(PitchFeatherAlgorithm algorithm) =>
        Specs.TryGetValue(algorithm, out var spec) ? spec : Specs[PitchFeatherAlgorithm.BALANCED_NOMINAL];
}

public enum WorkSchedulingMode
{
    PLANNED_WINDOW,
    SCHEDULED_OFFLINE_WINDOW,
    EMERGENCY_EXPEDITED
}

public enum WorkOrderStatus
{
    PENDING_APPROVAL,
    SCHEDULED,
    STAGING,
    EN_ROUTE_STAGING,
    QUEUED,
    WAITING_OFFLINE_WINDOW,
    WAITING_WEATHER_GATE,
    WAITING_PARTS_OR_CRANE,
    EMERGENCY_HOLD,
    LOTO_ISOLATION,
    IN_PROGRESS,
    DEMOBILIZING,
    RETURNING,
    COMPLETED,
    CANCELLED,
    ABORTED_FAILED
}

public enum WorkOrderStatusReason
{
    NONE,
    AWAITING_LOTO_CLEARANCE,
    AWAITING_ZERO_ENERGY_STATE,
    AWAITING_BESS_SAFETY_GATE,
    AWAITING_BESS_SOC_LIMIT,
    AWAITING_ADJACENT_LOTO,
    AWAITING_CORRIDOR_CLEAR,
    AWAITING_PLANT_OUTAGE,
    MASTER_LOTO_HOLD,
    HELD_ACTIVE_PLANT_FAULT,
    WEATHER_HOLD_WIND_RAIN,
    HOLD_ICE_THROW_EXCLUSION,
    WAITING_ROTOR_STOPPED,
    WEATHER_HOLD_DRONE_LIMIT,
    WEATHER_HOLD_ROPE_ACCESS,
    WEATHER_HOLD_CRANE_WIND,
    WEATHER_HOLD_SEA_STATE,
    MASTER_WEATHER_HOLD,
    WAITING_PARTS_SHIPMENT,
    WAITING_CRANE_MOBILIZING,
    WAITING_VESSEL_MOBILIZING,
    WAITING_PARTS_AND_CRANE,
    SECURITY_LOCKDOWN_HOLD,
    WEATHER_HOLD_WIND_GUSTS,
    QUEUED_CREWS_BUSY,
    QUEUED_CONTRACTORS_BUSY,
    QUEUED_CREWS_RESTING,
    QUEUED_CREW_UNAVAILABLE,
    WAITING_PRIOR_PHASE,
    MANDATORY_SAFETY_HOLD,
    EMERGENCY_HOLD_AWAITING_RESET,
    CANCELLED_OPERATOR,
    CANCELLED_WEATHER,
    CANCELLED_LOTO_BREACH,
    CANCELLED_NO_EMERGENCY,
    CANCELLED_PLANT_EMERGENCY,
    FAILED_CREW_FATIGUE,
    ABORTED_FATIGUE_DAMAGE,
    ABORTED_EMERGENCY_EVACUATION,
    CONTRACTOR_SHELTER_IN_PLACE,
    SAFETY_INSPECTION_TRAVELING,
    SAFETY_INSPECTION_INSPECTING,
    FAILED_SAFETY_INSPECTION_HAZARD,
    PENDING_OPERATOR_APPROVAL,
    FIRE_ACTIVE_SUPPRESSION,
    FIRE_OVERHAUL_AND_SMOKE_CLEARING,
    AWAITING_FIRE_SCENE_RELEASE
}

public sealed record WorkOrderRecord(
    string WorkOrderId,
    string TargetEntityId,
    WorkOrderSubsystem TargetSubsystem,
    WorkOrderType WorkType,
    WorkSchedulingMode SchedulingMode,
    WorkOrderStatus Status,
    bool RequiresLoto,
    int RemainingWorkTicks,
    double EstimatedCostUsd,
    DispatchResourceType ResourceType = DispatchResourceType.PLANT_WORKFORCE,
    DispatchPriority Priority = DispatchPriority.NORMAL,
    EmergencyAgencyType EmergencyAgency = EmergencyAgencyType.NONE,
    EmergencyUnitRole EmergencyRole = EmergencyUnitRole.NONE,
    string? TemplateId = null,
    string? DisplayTitle = null,
    string? AssignedCrewId = null,
    string? AssignedCrewName = null,
    long? ScheduledArrivalTick = null,
    int RemainingTravelTicks = 0,
    bool TwoHourHeadsUpSent = false,
    bool LotoRequestRaised = false,
    string? OperatorNotes = null,
    LotoScope LotoScope = LotoScope.TURBINE,
    string? TargetSensorId = null,
    int ScheduledLeadDays = 2,
    double BaseCostUsd = 0.0,
    bool RequiresHeavyCrane = false,
    bool ExpeditedFreight = false,
    string? MajorComponentName = null,
    DispatchTargetTier TargetTier = DispatchTargetTier.ASSET_LOCATION,
    string? TargetControllerModuleId = null,
    DispatchResponderGroup? ResponderGroup = null,
    DispatchJobActionType? JobActionType = null,
    bool IsMasterWorkOrder = false,
    bool IsCapitalExpansion = false,
    string? ParentWorkOrderId = null,
    string? ExpansionProjectId = null,
    int? PhaseIndex = null,
    int? PhaseTotalCount = null,
    string? GateBlockedReason = null,
    long CreatedAtTick = 0,
    long ArrivalSequence = 0,
    string? AssignedUnitCallsign = null,
    int RemainingStagingTicks = 0,
    bool RequiresVehicleExit = true,
    double StagingDelayMultiplier = 1.0,
    int RemainingDemobTicks = 0,
    int RemainingReturnTicks = 0,
    bool OshaProceduralViolationLogged = false,
    WorkOrderStatus? PreEmergencyStatus = null,
    WorkOrderStatusReason StatusReasonCode = WorkOrderStatusReason.NONE,
    string? StatusReasonMetric = null,
    int SafetyInspectionZoneIndex = 0,
    bool SafetyInspectionInTransit = false,
    string? SafetyInspectionZoneLabel = null,
    int SafetyInspectionZoneTicksRemaining = 0,
    string? RequestedCrewId = null,
    IReadOnlyList<string>? LinkedChildWorkOrderIds = null,
    int FireOverhaulTicksRemaining = 0,
    bool FireSuppressionCompleted = false,
    string? InspectionReportSummary = null,
    bool UpfrontCostSettled = false,
    bool IsContractWindTechDispatch = false);

public enum CraneBookingStatus
{
    MOBILIZING,
    READY,
    WEATHER_STANDBY,
    LIFTING,
    RELEASED
}

public sealed record PartsShipmentRecord(
    string ShipmentId,
    string WorkOrderId,
    string TargetEntityId,
    string ComponentName,
    int DeliveryTicksRemaining,
    int InitialDeliveryTicks,
    bool Expedited,
    double ExpediteFeeUsd,
    bool Arrived);

public sealed record CraneBookingRecord(
    string BookingId,
    string WorkOrderId,
    string TargetEntityId,
    string AssetLabel,
    CraneBookingStatus Status,
    int MobilizationTicksRemaining,
    double DailyStandbyRateUsd,
    double AccruedStandbyFeesUsd,
    bool IsOffshoreJackUp);

public enum ConstructionStage
{
    FOUNDATION_STAGING,
    CRANE_TRANSIT,
    TOWER_ERECTION,
    ELECTRICAL_TIE_IN,
    COMMISSIONED
}

public enum ConstructionProjectKind
{
    NEW_PAD,
    REPOWER_EXISTING,
    REPLACE_MAIN_BEARING,
    REPLACE_PITCH_BEARING,
    REPLACE_YAW_BEARING
}

public enum BearingAssemblyKind
{
    NONE,
    MAIN_SHAFT,
    GEARBOX,
    GENERATOR,
    PITCH,
    YAW
}

public sealed record ConstructionProjectRecord(
    string ProjectId,
    int PadIndex,
    string TurbineId,
    string ModelId,
    string FeederId,
    Point2D Position,
    ConstructionStage Stage,
    int StageTicksRemaining,
    IReadOnlyList<string> RequiredAdjacentLotoUnitIds,
    IReadOnlyList<string> RequiredCorridorShutdownUnitIds,
    bool RequiresFullFarmOutage,
    double CapexUsd,
    string? GateBlockedReason = null,
    ConstructionProjectKind ProjectKind = ConstructionProjectKind.NEW_PAD,
    double SalvageCreditUsd = 0.0,
    string? PreviousModelId = null);

public sealed record SubstationUpgradeProjectRecord(
    string UpgradeId,
    int TargetTier,
    double CapexUsd,
    int TicksRemaining,
    bool RequiresFullSubstationLoto,
    string? GateBlockedReason = null);

public enum WeatherSensorType
{
    ANEMOMETER_HUB,
    ANEMOMETER_LOWER,
    RAIN_GAUGE,
    ATMOSPHERIC_STATION,
    LIDAR_PROFILER,
    FLOOD_CULVERT_SENSOR,
    ICE_DETECTOR,
    NACELLE_ANEMOMETER
}

public enum WeatherSensorStatus
{
    ONLINE,
    WARNING,
    CRITICAL,
    FAULT_COMMS
}

public sealed record WeatherSensorReading(
    string SensorId,
    string DisplayName,
    WeatherSensorType SensorType,
    string LocationLabel,
    WeatherSensorStatus Status,
    string PrimaryReading,
    string SecondaryReading,
    long LastUpdatedTick);

public sealed record TurbineWindSample(
    double EffectiveWindSpeedMps,
    double WakeDeficitRatio,
    double LocalTurbulenceRatio,
    double BladeIceAccumulationPct);

public enum SiteAccessMode
{
    ONSHORE,
    OFFSHORE
}

public enum SecuritySensorStatus
{
    SECURE,
    ARMED,
    ACCESS_GRANTED,
    MOTION_ALERT,
    DOOR_FORCED,
    DOOR_HELD_OPEN,
    TAMPER,
    BYPASSED,
    COMMS_LOSS
}

public enum SecurityIncidentStage
{
    PROBE,
    TRESPASS,
    SABOTAGE_RISK,
    PROTEST,
    ACTIVE_EMERGENCY,
    RESOLVED
}

public enum SecurityIncidentOutcome
{
    NONE,
    SIMPLE_TRESPASS,
    PUBLIC_SENTIMENT_LEAK,
    DEFACEMENT_GRAFFITI,
    THEFT,
    VANDALISM,
    SABOTAGE_SUBTERFUGE,
    INTRUDER_INJURY,
    ARSON,
    ARMED_ASSAULT
}

public sealed record ActiveSecurityIncident(
    string IncidentId,
    string ZoneId,
    string? TargetEntityId,
    SecurityIncidentStage Stage,
    long StartedAtTick,
    int ElapsedTicks = 0,
    bool Unresolved = true,
    SecurityIncidentOutcome ResolvedOutcome = SecurityIncidentOutcome.NONE,
    bool RequiresEms = false,
    bool RequiresFire = false,
    bool ShelterInPlaceActive = false,
    bool ForensicEvidencePending = false,
    double EstimatedLossUsd = 0.0,
    bool CyberLateralAttempt = false,
    bool TunnelingAttempt = false);

public sealed record SiteSecurityState(
    IReadOnlyDictionary<string, SecuritySensorStatus> ZoneStatuses,
    IReadOnlyList<ActiveSecurityIncident> ActiveIncidents,
    bool ShelterInPlaceActive = false,
    int ActiveNuisanceTicksRemaining = 0,
    string? ActiveNuisanceSensorId = null,
    int TotalIntrusionsResolved = 0,
    int TotalForensicRecoveries = 0)
{
    public static readonly SiteSecurityState Default = new(
        ZoneStatuses: new Dictionary<string, SecuritySensorStatus>(StringComparer.OrdinalIgnoreCase),
        ActiveIncidents: Array.Empty<ActiveSecurityIncident>());
}

public sealed record TurbineSecurityPacsState(
    SecuritySensorStatus SecurityStatus = SecuritySensorStatus.ARMED,
    bool TowerBaseDoorOpen = false,
    bool NacelleHatchTamper = false,
    bool TowerLadderMotion = false,
    bool NacelleMotion = false,
    bool IntrusionLockoutActive = false)
{
    public static readonly TurbineSecurityPacsState Default = new();
}

public sealed record WeatherSiteState(
    string SchemaVersion,
    long Tick,
    double FreeStreamWindSpeedMps,
    double GustWindSpeedMps,
    double WindDirectionDeg,
    double AirDensityKgM3,
    double AmbientTempC,
    double PrecipitationMmph,
    bool CraneMobilizationAllowed,
    double RoadTransitMultiplier,
    IReadOnlyDictionary<string, TurbineWindSample> TurbineWindSamples,
    IReadOnlyList<WeatherSensorReading>? WeatherSensors = null,
    int DayNumber = 1,
    int MinuteOfDay = 360,
    double PrevailingWindCorridorDeg = 240.0,
    IReadOnlyList<SensorHealthRecord>? SensorHealth = null,
    SiteAccessMode SiteAccessMode = SiteAccessMode.ONSHORE,
    SiteSecurityState? SiteSecurity = null,
    bool IceThrowExclusionActive = false,
    double SmokePlumeDensityRatio = 0.0,
    double DustStormIntensityRatio = 0.0,
    WildlifeCurtailmentPolicy WildlifeCurtailmentPolicy = WildlifeCurtailmentPolicy.MANUAL,
    double AvianFlockActivityRatio = 0.0,
    double BatActivityRatio = 0.0,
    bool WildlifeCurtailmentActive = false,
    bool ActiveWildfireFront = false,
    bool ShadowFlickerCurtailmentEnabled = false,
    bool ShadowFlickerWindowActive = false,
    double AnnualShadowFlickerHours = 0.0,
    bool ShadowFlickerFineLevied = false,
    double RelativeHumidityPct = 48.0,
    double CloudCoverPct = 25.0,
    string MapId = "texas-high-plains",
    double BaselineAmbientTempC = 15.0,
    double SeasonalTempAmplitudeC = 14.0,
    int SeasonStartDayOfYear = SeasonalClimateMath.DefaultSeasonStartDayOfYear,
    WindRegimeProfile? WindRegimeProfile = null,
    double? ActiveSynopticBearingDeg = null,
    bool SynopticFrontFlipped = false,
    int RegimePhaseMinutesRemaining = 0,
    bool DesertLullActive = false,
    bool SustainedGaleActive = false,
    IReadOnlyList<OtControllerRuntimeState>? ControllerStates = null)
{
    public SiteSecurityState SafeSiteSecurity => SiteSecurity ?? SiteSecurityState.Default;
    public WindRegimeProfile SafeWindRegimeProfile => WindRegimeProfile ?? WindRegimeProfile.Default;
    [JsonIgnore]
    public IReadOnlyList<OtControllerRuntimeState> SafeControllerStates => ControllerStates ?? Array.Empty<OtControllerRuntimeState>();
}

/// <summary>
/// Shared 365-day 4-season calendar &amp; temperature helper used across WeatherSiteEngine,
/// PlantBessGridEngine, MapPresetLoader, and the SCADA UI with zero cross-engine imports (BL-059).
/// </summary>
public static class SeasonalClimateMath
{
    /// <summary>
    /// Career Day 1 defaults to April 1 (DOY 91 — Spring) so new players start in mild spring
    /// weather and progress naturally through Spring -> Summer -> Autumn -> Winter.
    /// </summary>
    public const int DefaultSeasonStartDayOfYear = 91;

    /// <summary>
    /// Maps career DayNumber (1+) and SeasonStartDayOfYear (1..365) to calendar day-of-year (1..365).
    /// </summary>
    public static int ResolveCalendarDayOfYear(int dayNumber, int seasonStartDayOfYear = DefaultSeasonStartDayOfYear)
    {
        int startDoy = seasonStartDayOfYear is >= 1 and <= 365
            ? seasonStartDayOfYear
            : DefaultSeasonStartDayOfYear;
        int offset = (Math.Max(1, dayNumber) - 1) + (startDoy - 1);
        return (offset % 365) + 1;
    }

    /// <summary>
    /// Computes authentic 4-season + diurnal target ambient air temperature (C) from the map's
    /// annual mean (baselineAmbientTempC) and half-peak-to-peak seasonal swing (seasonalTempAmplitudeC).
    /// Peak winter occurs around DOY 15 (mid-Jan), spring mean at DOY 105 (mid-Apr),
    /// peak summer around DOY 196 (mid-Jul), and autumn mean at DOY 288 (mid-Oct).
    /// </summary>
    public static double ComputeSeasonalDiurnalTargetTempC(
        int dayOfYear,
        double hourOfDay,
        double baselineAmbientTempC,
        double seasonalTempAmplitudeC)
    {
        double seasonalOffset = seasonalTempAmplitudeC * Math.Sin(2.0 * Math.PI * (dayOfYear - 105.0) / 365.0);
        double diurnalOffset = -5.5 * Math.Cos((hourOfDay - 5.0) * (Math.PI / 12.0));
        return Math.Round(Math.Clamp(baselineAmbientTempC + seasonalOffset + diurnalOffset, -38.0, 50.0), 2);
    }

    /// <summary>
    /// Returns a crisp 4-season operator label (SPRING, SUMMER PEAK, AUTUMN, WINTER) for calendar DOY.
    /// </summary>
    public static string ResolveFourSeasonLabel(int dayOfYear) => dayOfYear switch
    {
        >= 60 and <= 151 => "SPRING",
        >= 152 and <= 243 => "SUMMER PEAK",
        >= 244 and <= 334 => "AUTUMN",
        _ => "WINTER"
    };
}

public enum CoolingLoopKind
{
    GEARBOX_OIL,
    GENERATOR,
    CONVERTER_GLYCOL
}

public enum CoolingLoopMode
{
    AUTO,
    MANUAL_BOOST
}

public enum CoolingPumpSelection
{
    PRIMARY,
    STANDBY
}

public sealed record TurbineComponentTelemetry(
    double RotorRpm = 11.4,
    double PitchAngleDeg = 2.5,
    double LeadingEdgeErosionPct = 6.0,
    int RotorLastServiceDay = 1,
    double GearboxOilLevelPct = 92.0,
    double GearboxOilTempC = 58.0,
    double GearboxOilPressureBar = 3.2,
    double GearboxVibrationMmS = 1.4,
    double GearboxWearPct = 8.0,
    int GearboxLastServiceDay = 1,
    double GeneratorRpm = 1480.0,
    double StatorWindingTempC = 68.0,
    double MainBearingTempC = 52.0,
    double CoolingFlowPct = 96.0,
    double GeneratorWearPct = 7.0,
    int GeneratorLastServiceDay = 1,
    bool HoldingBrakeEngaged = false,
    double BrakePadWearPct = 11.0,
    double BrakeDiscTempC = 34.0,
    int BrakeLastServiceDay = 1,
    double YawAngleDeg = 240.0,
    double YawErrorDeg = 0.8,
    double CableTwistTurns = 0.2,
    double TowerVibrationMmS = 0.9,
    double YawWearPct = 6.0,
    int YawLastServiceDay = 1,
    int SealLastServiceDay = 1,
    bool SmokeDetected = false,
    bool FireSuppressionArmed = true,
    double ConverterTempC = 48.0,
    double TransformerTempC = 54.0,
    double ConverterWearPct = 5.0,
    int ConverterLastServiceDay = 1,
    double NacelleAmbientTempC = 24.0,
    double NacelleHumidityPct = 46.0,
    bool HeatersActive = false,
    bool LpsIntact = true,
    int CmsLastServiceDay = 1,
    double AcousticNoiseDba = 42.0,
    double DcLinkVoltageV = 1120.0,
    double GridSyncDeltaHz = 0.01,
    double PowerFactor = 0.99,
    double ConverterCoolantTempC = 44.0,
    double StatorPhaseDeltaC = 2.4,
    double GenBearingDeTempC = 54.0,
    double GenBearingNdeTempC = 49.0,
    double OilDebrisPpm = 14.0,
    double LubeFilterDeltaPBar = 0.45,
    double BladePitchDeltaDeg = 0.2,
    double PitchReservePct = 98.0,
    double BladeRootStrainUe = 420.0,
    int LightningStrikeCount = 0,
    double IntakeFilterDeltaPPa = 68.0,
    double YawBrakePadDepthMm = 18.0,
    double YawMotorTempC = 28.0,
    int YawBrakeLastServicedDay = 1,
    double RotorHubAzimuthDeg = 0.0,
    double LidarPreviewWindSpeedMps = 0.0,
    double LocalTurbulenceIntensityPct = 10.0,
    SensorQualityFlag AnemometerQuality = SensorQualityFlag.GOOD,
    double GearboxOilCoolerFlowPct = 96.0,
    bool GearboxCoolerFanRunning = true,
    double ConverterGlycolPressureBar = 2.4,
    bool ConverterPumpRunning = true,
    double CoolerTopDeltaTC = 12.0)
{
    public static readonly TurbineComponentTelemetry Default = new();
}

public sealed record TurbineUnitState(
    string TurbineId,
    string ModelId,
    DrivetrainArchetype Archetype,
    string FeederId,
    Point2D Position,
    TurbineOperationalState OperationalState,
    double ActivePowerMw,
    double DerateCapPct,
    bool BreakerClosed,
    double HousingSealIntegrityPct,
    bool PlcHeartbeatOk,
    bool NacelleMoistureAlert,
    [property: JsonConverter(typeof(TurbineLockoutReasonJsonConverter))]
    TurbineLockoutReason LockoutReasons = TurbineLockoutReason.None,
    double? InspectedSealIntegrityPct = null,
    int InspectionBoostTicksRemaining = 0,
    double RotorDiameterM = 127.0,
    double RatedPowerMw = 3.0,
    double OverallHealthPct = 100.0,
    double WearRateMultiplier = 1.0,
    WindExposureTier WindExposureTier = WindExposureTier.LEADING_EDGE,
    int LastServiceDay = 1,
    int LastServiceMinuteOfDay = 360,
    TurbineComponentTelemetry? Telemetry = null,
    int LastComplianceInspectionDay = 0,
    int NextComplianceDueDay = 30,
    int? ComplianceRequestRaisedDay = null,
    RoutineInspectionKind? PendingComplianceKind = null,
    bool OperatedWithoutCompliance = false,
    bool ComplianceFineLeviedForCycle = false,
    PitchFeatherAlgorithm PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL,
    bool EmergencyInspectionCompleted = false,
    bool EmergencyRepairCompleted = false,
    TurbineTransitionPhase TransitionPhase = TurbineTransitionPhase.NONE,
    int TransitionTicksRemaining = 0,
    int TransitionTotalTicks = 0,
    bool SpinDownEmergencyBraking = false,
    double? TargetDerateCapPct = null,
    PitchFeatherAlgorithm? TargetPitchAlgorithm = null,
    int PitchAlgorithmTransitionTicks = 0,
    IReadOnlyList<SensorHealthRecord>? Sensors = null,
    TurbineSecurityPacsState? SecurityPacs = null,
    BladeHeaterMode BladeHeaterMode = BladeHeaterMode.AUTO,
    double BladeHeaterDrawMw = 0.0,
    double BladeIceAccumulationPct = 0.0,
    double BladeHeaterRuntimeHours = 0.0,
    double BladeHeaterHoursSinceService = 0.0,
    int BladeHeaterLastCheckedDay = 1,
    bool BladeHeaterFaulted = false,
    double? InspectedLeadingEdgeErosionPct = null,
    int? LastBladeDroneInspectionDay = null,
    bool LepCoatingActive = false,
    bool BladeDelaminationDetected = false,
    int PitchTripCount = 0,
    HvacRecirculationMode HvacRecirculationMode = HvacRecirculationMode.FRESH_AIR,
    HvacCoolingMode HvacCoolingMode = HvacCoolingMode.AUTO,
    double AmbientThermalDeratePct = 0.0,
    double HvacDrawMw = 0.0,
    double HvacRuntimeHours = 0.0,
    double HvacHoursSinceLastService = 0.0,
    int HvacLastCheckedDay = 1,
    bool HvacCoolingFaulted = false,
    bool HvacDamperJammed = false,
    double IntakeFilterFoulingPct = 0.0,
    bool ThermalDerateActive = false,
    int LastLpsCheckDay = 1,
    double WakeSteeringOffsetDeg = 0.0,
    double? TargetWakeSteeringOffsetDeg = null,
    bool YawUntwistAfterSpinDown = false,
    bool YawUntwistRealigning = false,
    bool YawBrakeDragActive = false,
    long? AviationBeaconFaultTick = null,
    bool AviationBeaconFineLevied = false,
    string? CustomName = null,
    bool BoostAutoBackoffActive = false,
    HighWindOperationMode HighWindOperationMode = HighWindOperationMode.STANDARD_CUTOUT,
    bool HwrtActive = false,
    ReactivePowerMode ReactivePowerMode = ReactivePowerMode.UNITY_PF,
    double ReactivePowerTargetMvar = 0.0,
    double ReactivePowerMvar = 0.0,
    double YawBackupBatterySocPct = 100.0,
    int YawBackupBatteryLastTestedDay = 1,
    TurbineEnvironmentalOverrides? EnvironmentalOverrides = null,
    IReadOnlyList<string>? InstalledRetrofits = null,
    bool YawMotorThermalLockout = false,
    bool YawMotorFailed = false,
    bool RotorLockPinEngaged = false,
    bool ManualFeatherOverride = false,
    double? TargetRotorHubAzimuthDeg = null,
    CoolingLoopMode GearboxCoolingMode = CoolingLoopMode.AUTO,
    CoolingPumpSelection GearboxActivePump = CoolingPumpSelection.PRIMARY,
    bool GearboxPrimaryPumpFaulted = false,
    bool GearboxFanFaulted = false,
    CoolingLoopMode GeneratorCoolingMode = CoolingLoopMode.AUTO,
    bool GeneratorFanFaulted = false,
    CoolingLoopMode ConverterCoolingMode = CoolingLoopMode.AUTO,
    CoolingPumpSelection ConverterActivePump = CoolingPumpSelection.PRIMARY,
    bool ConverterPrimaryPumpFaulted = false,
    bool ConverterCoolantLowFault = false,
    double CoolingBoostDrawMw = 0.0,
    int LastGearboxOilChangeDay = 1,
    int LastPitchExerciseDay = 1,
    IReadOnlyList<OtControllerRuntimeState>? ControllerStates = null,
    bool RemoteFleetControl = false)
{
    [JsonIgnore]
    public IReadOnlyList<OtControllerRuntimeState> SafeControllerStates => ControllerStates ?? Array.Empty<OtControllerRuntimeState>();
    [JsonIgnore]
    public bool EffectiveRotorLockPinEngaged =>
        LotoLocked
        || RotorLockPinEngaged
        || TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING
        || OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST;
    public const int MaxCustomNameLength = 40;
    public const double YawSlewRateDegPerMin = 27.0;

    public static int ComputeYawUntwistDurationTicks(
        double cableTwistTurns,
        double? yawAngleDeg = null,
        double? windDirectionDeg = null)
    {
        double unwindDeg = Math.Abs(cableTwistTurns) * 360.0;
        int unwindMin = unwindDeg <= 0.05 ? 0 : Math.Max(1, (int)Math.Ceiling(unwindDeg / YawSlewRateDegPerMin));
        int realignMin = 0;
        if (yawAngleDeg.HasValue && windDirectionDeg.HasValue)
        {
            double neutralYaw = yawAngleDeg.Value - (cableTwistTurns * 360.0);
            double diff = (windDirectionDeg.Value - neutralYaw) % 360.0;
            if (diff > 180.0) diff -= 360.0;
            if (diff <= -180.0) diff += 360.0;
            double realignDeg = Math.Abs(diff);
            realignMin = realignDeg <= 1.0 ? 0 : Math.Max(1, (int)Math.Ceiling(realignDeg / YawSlewRateDegPerMin));
        }
        return Math.Max(1, unwindMin + realignMin);
    }

    [JsonIgnore]
    public bool IsYawUntwistSequenceActive =>
        TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING
        || YawUntwistAfterSpinDown
        || OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST;

    [JsonIgnore]
    public int ActiveYawUntwistTicksRemaining =>
        TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING
            ? Math.Max(0, TransitionTicksRemaining)
            : (YawUntwistAfterSpinDown
                ? Math.Max(0, TransitionTicksRemaining) + ComputeYawUntwistDurationTicks(SafeTelemetry.CableTwistTurns)
                : 0);

    public bool HasLockout(TurbineLockoutReason mask) => (LockoutReasons & mask) != 0;
    public TurbineUnitState WithLockouts(TurbineLockoutReason add) => this with { LockoutReasons = LockoutReasons | add };
    public TurbineUnitState WithoutLockouts(TurbineLockoutReason clear) => this with { LockoutReasons = LockoutReasons & ~clear };

    // Compile-time single-source [JsonIgnore] wrappers backed solely by LockoutReasons (zero separate boolean fields in memory or JSON).
    [JsonIgnore]
    public bool LotoLocked
    {
        get => (LockoutReasons & TurbineLockoutReason.Loto) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.Loto) : (LockoutReasons & ~TurbineLockoutReason.Loto);
    }

    [JsonIgnore]
    public bool EmergencyStopLockout
    {
        get => (LockoutReasons & TurbineLockoutReason.EmergencyStop) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.EmergencyStop) : (LockoutReasons & ~TurbineLockoutReason.EmergencyStop);
    }

    [JsonIgnore]
    public bool CatastrophicFailure
    {
        get => (LockoutReasons & TurbineLockoutReason.CatastrophicFailure) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.CatastrophicFailure) : (LockoutReasons & ~TurbineLockoutReason.CatastrophicFailure);
    }

    [JsonIgnore]
    public bool NacelleFireActive
    {
        get => (LockoutReasons & TurbineLockoutReason.NacelleFire) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.NacelleFire) : (LockoutReasons & ~TurbineLockoutReason.NacelleFire);
    }

    [JsonIgnore]
    public bool SecurityIntrusionLockout
    {
        get => (LockoutReasons & TurbineLockoutReason.SecurityIntrusion) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.SecurityIntrusion) : (LockoutReasons & ~TurbineLockoutReason.SecurityIntrusion);
    }

    [JsonIgnore]
    public bool PitchLockoutActive
    {
        get => (LockoutReasons & TurbineLockoutReason.PitchSafetyLockout) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.PitchSafetyLockout) : (LockoutReasons & ~TurbineLockoutReason.PitchSafetyLockout);
    }

    [JsonIgnore]
    public bool StormBroadsideDamageActive
    {
        get => (LockoutReasons & TurbineLockoutReason.StormBroadsideLockout) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.StormBroadsideLockout) : (LockoutReasons & ~TurbineLockoutReason.StormBroadsideLockout);
    }

    [JsonIgnore]
    public bool YawBrakeDepletedLockout
    {
        get => (LockoutReasons & TurbineLockoutReason.YawBrakeDepletedLockout) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.YawBrakeDepletedLockout) : (LockoutReasons & ~TurbineLockoutReason.YawBrakeDepletedLockout);
    }

    [JsonIgnore]
    public bool YawTwistHangFault
    {
        get => (LockoutReasons & TurbineLockoutReason.YawTwistHang) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.YawTwistHang) : (LockoutReasons & ~TurbineLockoutReason.YawTwistHang);
    }

    [JsonIgnore]
    public bool GroundFaultAlarm
    {
        get => (LockoutReasons & TurbineLockoutReason.GroundFaultTrip) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.GroundFaultTrip) : (LockoutReasons & ~TurbineLockoutReason.GroundFaultTrip);
    }

    [JsonIgnore]
    public bool ParkedByOperator
    {
        get => (LockoutReasons & TurbineLockoutReason.OperatorParked) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.OperatorParked) : (LockoutReasons & ~TurbineLockoutReason.OperatorParked);
    }

    [JsonIgnore]
    public bool HighWindCutOutLatched
    {
        get => (LockoutReasons & TurbineLockoutReason.HighWindCutOut) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.HighWindCutOut) : (LockoutReasons & ~TurbineLockoutReason.HighWindCutOut);
    }

    [JsonIgnore]
    public bool BearingOverridableTripActive
    {
        get => (LockoutReasons & TurbineLockoutReason.BearingOverridableTrip) != 0;
        init => LockoutReasons = value ? (LockoutReasons | TurbineLockoutReason.BearingOverridableTrip) : (LockoutReasons & ~TurbineLockoutReason.BearingOverridableTrip);
    }

    public TurbineComponentTelemetry SafeTelemetry => Telemetry ?? TurbineComponentTelemetry.Default;
    public TurbineSecurityPacsState SafeSecurityPacs => SecurityPacs ?? TurbineSecurityPacsState.Default;
    public TurbineEnvironmentalOverrides SafeEnvironmentalOverrides => EnvironmentalOverrides ?? TurbineEnvironmentalOverrides.Default;
    public IReadOnlyList<string> SafeInstalledRetrofits => InstalledRetrofits ?? Array.Empty<string>();
    public bool HasRetrofit(string retrofitId) =>
        InstalledRetrofits is not null && InstalledRetrofits.Contains(retrofitId, StringComparer.OrdinalIgnoreCase);

    public static string? SanitizeCustomName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var filtered = new string(raw.Trim().Where(static c => !char.IsControl(c)).ToArray()).Trim();
        if (filtered.Length == 0) return null;
        return filtered.Length > MaxCustomNameLength ? filtered[..MaxCustomNameLength].TrimEnd() : filtered;
    }
}

public sealed record TurbineFleetState(
    string SchemaVersion,
    long Tick,
    IReadOnlyList<TurbineUnitState> Turbines,
    FleetAutomationState? FleetAutomation = null)
{
    [JsonIgnore]
    public FleetAutomationState SafeFleetAutomation => FleetAutomation ?? FleetAutomationState.Default;
}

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
    int TotalTicks = 4320,
    string RackSpecLabel = "Utility Standard LFP Rack",
    bool SocGateCleared = false,
    bool LotoGateCleared = false,
    string? GateBlockedReason = null)
{
    public const int DefaultBuildTicks = 4320;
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
    double InitialCapexUsd = 740_000.0,
    bool CellHealthWarnRaised = false,
    bool CellHealthEolRaised = false)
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
        double initialCapexUsd)
    {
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
            CellHealthEolRaised: false);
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
    IReadOnlyList<OtControllerRuntimeState>? ControllerStates = null)
{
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
    double GridImportRevenueUsd = 0.0);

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
    WindDynamicsInternalState? WindDynamics = null)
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
    double DemandNoiseOffsetRatio = 0.0)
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
    BearingAssemblyKind TrippedBearingAssembly = BearingAssemblyKind.NONE)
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
/// INTERNAL_ONLY: Hidden WORK_FLEET_EMERGENCY internal state persisted in save-game.schema.json.
/// </summary>
public sealed record WorkEmergencyInternalState(
    IReadOnlyDictionary<string, CrewBurnoutInternalState>? CrewBurnout = null,
    IReadOnlyDictionary<string, CrewExperienceInternalState>? CrewExperience = null)
{
    private static readonly IReadOnlyDictionary<string, CrewBurnoutInternalState> EmptyCrewBurnout =
        new Dictionary<string, CrewBurnoutInternalState>(0, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, CrewExperienceInternalState> EmptyCrewExperience =
        new Dictionary<string, CrewExperienceInternalState>(0, StringComparer.OrdinalIgnoreCase);

    public static readonly WorkEmergencyInternalState Default = new(EmptyCrewBurnout, EmptyCrewExperience);

    [JsonIgnore]
    public IReadOnlyDictionary<string, CrewBurnoutInternalState> SafeCrewBurnout => CrewBurnout ?? EmptyCrewBurnout;

    [JsonIgnore]
    public IReadOnlyDictionary<string, CrewExperienceInternalState> SafeCrewExperience => CrewExperience ?? EmptyCrewExperience;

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
