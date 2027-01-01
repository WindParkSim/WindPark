using System.Globalization;

namespace WindPark.Contracts.Common;

/// <summary>
/// Canonical cross-engine and session EventEnvelope.EventType constants (zero JSON/save-schema break).
/// Eliminates typo-prone magic strings across orchestrator routing, financial settlement, and session historians.
/// </summary>
public static class EventTypes
{
    // Internal bus handoffs (INTERNAL_BUS_ONLY / DEV_DIAGNOSTIC_ONLY)
    public const string ActuatorReceipt = ActionButtonCatalog.ActuatorReceiptEventType;
    public const string InternalWrenchEffect = "INTERNAL_WRENCH_EFFECT";
    public const string InternalEventEffect = "INTERNAL_EVENT_EFFECT";
    public const string InternalGroundFaultTrigger = "INTERNAL_GROUND_FAULT_TRIGGER";
    public const string InternalQualitativeClue = "INTERNAL_QUALITATIVE_CLUE";
    public const string InternalSkillLatentDefect = "INTERNAL_SKILL_LATENT_DEFECT";
    public const string InternalWildlifeStrikeDiscovered = "INTERNAL_WILDLIFE_STRIKE_DISCOVERED";
    public const string InternalPublicSentimentDelta = "INTERNAL_PUBLIC_SENTIMENT_DELTA";
    public const string InternalDebugChaosTrigger = "INTERNAL_DEBUG_CHAOS_TRIGGER";
    public const string InternalSecurityIncidentTrigger = "INTERNAL_SECURITY_INCIDENT_TRIGGER";
    public const string InternalSecurityTargetImpact = "INTERNAL_SECURITY_TARGET_IMPACT";
    public const string InternalWorkerArmedIntruder = "INTERNAL_WORKER_ARMED_INTRUDER";
    public const string InternalPlantEmergencyInitiated = "INTERNAL_PLANT_EMERGENCY_INITIATED";
    public const string InternalPlantEmergencyEvacuate = "INTERNAL_PLANT_EMERGENCY_EVACUATE";
    public const string InternalPlantEmergencyNormalizeControls = "INTERNAL_PLANT_EMERGENCY_NORMALIZE_CONTROLS";
    public const string InternalPlantEmergencyReset = "INTERNAL_PLANT_EMERGENCY_RESET";
    public const string InternalWeatherForecastRequested = "INTERNAL_WEATHER_FORECAST_REQUESTED";
    public const string InternalWeatherQueuePush = "INTERNAL_WEATHER_QUEUE_PUSH";
    public const string InternalWeatherShiftRequest = "INTERNAL_WEATHER_SHIFT_REQUEST";
    public const string ChaosRootCauseResolved = "CHAOS_ROOT_CAUSE_RESOLVED";

    // Work orders, logistics, & workforce
    public const string WorkOrderCreated = "WORK_ORDER_CREATED";
    public const string WorkOrderApproved = "WORK_ORDER_APPROVED";
    public const string WorkOrderCompleted = "WORK_ORDER_COMPLETED";
    public const string WorkOrderCancelled = "WORK_ORDER_CANCELLED";
    public const string WorkOrderRejected = "WORK_ORDER_REJECTED";
    public const string WorkOrderUpfrontCost = "WORK_ORDER_UPFRONT_COST";
    public const string WorkOrderUpfrontRefund = "WORK_ORDER_UPFRONT_REFUND";
    public const string WorkOrderAbortedPenalty = "WORK_ORDER_ABORTED_PENALTY";
    public const string PartsExpediteFee = "PARTS_EXPEDITE_FEE";
    public const string CraneStandbyFee = "CRANE_STANDBY_FEE";
    public const string CraneReleased = "CRANE_RELEASED";
    public const string CrewPositionPosted = "CREW_POSITION_POSTED";
    public const string CrewPositionCancelled = "CREW_POSITION_CANCELLED";
    public const string PlantCrewHired = "PLANT_CREW_HIRED";
    public const string CrewPacsAccess = "CREW_PACS_ACCESS";
    public const string EmergencyRescueCompleted = "EMERGENCY_RESCUE_COMPLETED";

    // Capital construction, upgrades & retrofits
    public const string ConstructionCapex = "CONSTRUCTION_CAPEX";
    public const string BearingReplacementProjectStarted = "BEARING_REPLACEMENT_PROJECT_STARTED";
    public const string TurbineBearingReplaced = "TURBINE_BEARING_REPLACED";
    public const string TurbineCommissioned = "TURBINE_COMMISSIONED";
    public const string TurbineRepowered = "TURBINE_REPOWERED";
    public const string SubstationUpgradeCapex = "SUBSTATION_UPGRADE_CAPEX";
    public const string BessConstructionCapex = "BESS_CONSTRUCTION_CAPEX";
    public const string BessRackCellsRefreshed = "BESS_RACK_CELLS_REFRESHED";
    public const string BessRackRepowered = "BESS_RACK_REPOWERED";
    public const string PlantUpgradeCapex = "PLANT_UPGRADE_CAPEX";
    public const string PlantUpgradeCommissioned = "PLANT_UPGRADE_COMMISSIONED";

    // Emergency, security, compliance & fines
    public const string PlantEmergencyShutdownInitiated = "PLANT_EMERGENCY_SHUTDOWN_INITIATED";
    public const string TurbineEmergencyStopLockout = "TURBINE_EMERGENCY_STOP_LOCKOUT";
    public const string EmergencyStopNacelleFire = "EMERGENCY_STOP_NACELLE_FIRE";
    public const string PoliceSecurityCleared = "POLICE_SECURITY_CLEARED";
    public const string FireOverhaulComplete = "FIRE_OVERHAUL_COMPLETE";
    public const string FireSceneReleased = "FIRE_SCENE_RELEASED";
    public const string SecurityForensicRecovery = "SECURITY_FORENSIC_RECOVERY";
    public const string SecurityFinancialLoss = "SECURITY_FINANCIAL_LOSS";
    public const string ComplianceFineLevied = "COMPLIANCE_FINE_LEVIED";
    public const string LotoBreachEmergency = "LOTO_BREACH_EMERGENCY";
    public const string OshaLotoProceduralViolation = "OSHA_LOTO_PROCEDURAL_VIOLATION";
    public const string AuthorityFalseDispatchFine = "AUTHORITY_FALSE_DISPATCH_FINE";
    public const string ProtestRegulatoryFine = "PROTEST_REGULATORY_FINE";
    public const string WildlifeProtectedSpeciesFine = "WILDLIFE_PROTECTED_SPECIES_FINE";
    public const string ShadowFlickerPermitFine = "SHADOW_FLICKER_PERMIT_FINE";
    public const string FaaAviationBeaconFine = "FAA_AVIATION_BEACON_FINE";
    public const string NighttimeAcousticBreach = "NIGHTTIME_ACOUSTIC_BREACH";

    // OT controllers & sensors
    public const string OtControllerRebootCompleted = "OT_CONTROLLER_REBOOT_COMPLETED";
    public const string OtControllerHwFaultPersists = "OT_CONTROLLER_HW_FAULT_PERSISTS";
    public const string OtControllerRebootSafeStop = "OT_CONTROLLER_REBOOT_SAFE_STOP";
    public const string OtControllerSelfTest = "OT_CONTROLLER_SELF_TEST";
    public const string OtControllerCommsLoss = "OT_CONTROLLER_COMMS_LOSS";
    public const string OtControllerHardwareFault = "OT_CONTROLLER_HARDWARE_FAULT";
    public const string OtControllerBufferStall = "OT_CONTROLLER_BUFFER_STALL";
    public const string OtControllerCommandRejected = "OT_CONTROLLER_OFFLINE_COMMAND_REJECTED";
    public const string OtIdsSegmentIsolated = "OT_IDS_SEGMENT_ISOLATED";
    public const string OtIdsSegmentRestored = "OT_IDS_SEGMENT_RESTORED";

    // Contracts, Grants & Awards (BL-108)
    public const string ContractEnrolled = "CONTRACT_ENROLLED";
    public const string ContractCompleted = "CONTRACT_COMPLETED";
    public const string ContractAbandoned = "CONTRACT_ABANDONED";
    public const string ContractStreakReset = "CONTRACT_STREAK_RESET";
    public const string ContractSensorHold = "CONTRACT_SENSOR_HOLD";

    // Grid & Feeder Protection / Curtailment Notices
    public const string TurbineFeederLoadRejectionTrip = "TURBINE_FEEDER_LOAD_REJECTION_TRIP";
    public const string TurbineStartBlockedFeederOpen = "TURBINE_START_BLOCKED_FEEDER_OPEN";
    public const string IsoAgcCurtailmentNotice = "ISO_AGC_CURTAILMENT_NOTICE";
    public const string TransmissionCongestionNotice = "TRANSMISSION_CONGESTION_NOTICE";
}

/// <summary>
/// Canonical EventEnvelope.Metadata dictionary keys.
/// </summary>
public static class EventMetadataKeys
{
    public const string SensorId = "sensorId";
    public const string SensorIds = "sensorIds";
    public const string TargetSensorId = "targetSensorId";
    public const string ControllerModuleId = "controllerModuleId";
    public const string TargetControllerModuleId = "targetControllerModuleId";
    public const string SensorSource = "sensorSource";
    public const string ReadingDisplay = "readingDisplay";
    public const string WorkOrderId = "workOrderId";
    public const string TemplateId = "templateId";
    public const string TargetSubsystem = "targetSubsystem";
    public const string WorkType = "workType";
    public const string CostUsd = "costUsd";
    public const string RefundUsd = "refundUsd";
    public const string RecoveryUsd = "recoveryUsd";
    public const string DiscoveredStrikes = "discoveredStrikes";
}

/// <summary>
/// Canonical CommandEnvelope.Payload keys and alias-tolerant typed readers so UI, ActionButtonCatalog,
/// SimulationSessionHost operational log formatting, and engines never diverge on parameter names.
/// </summary>
public static class CommandPayloadKeys
{
    public const string Posture = "posture";
    public const string Mode = "mode";
    public const string Source = "source";
    public const string DerateCapPct = "derateCapPct";
    public const string Algorithm = "algorithm";
    public const string ControllerModuleId = "controllerModuleId";
    public const string SensorId = "sensorId";
    public const string WorkOrderId = "workOrderId";
    public const string TemplateId = "templateId";
    public const string DispatchPriority = "dispatchPriority";
    public const string EventId = "eventId";
    public const string EventIds = "eventIds";
    public const string Note = "note";
    public const string Action = "action";
    public const string Isolated = "isolated";
    public const string Bypassed = "bypassed";
    public const string Locked = "locked";
    public const string BearingKind = "bearingKind";
    public const string TargetTier = "targetTier";
    public const string ManualPoiCapMw = "manualPoiCapMw";

    public static string? ReadFirst(IReadOnlyDictionary<string, string>? payload, params ReadOnlySpan<string> keys)
    {
        if (payload is null || payload.Count == 0)
        {
            return null;
        }

        for (int i = 0; i < keys.Length; i++)
        {
            if (payload.TryGetValue(keys[i], out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    public static bool TryReadDouble(IReadOnlyDictionary<string, string>? payload, out double result, params ReadOnlySpan<string> keys)
    {
        string? raw = ReadFirst(payload, keys);
        if (raw is not null && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        result = 0.0;
        return false;
    }

    public static bool TryReadBool(IReadOnlyDictionary<string, string>? payload, out bool result, params ReadOnlySpan<string> keys)
    {
        string? raw = ReadFirst(payload, keys);
        if (raw is not null && bool.TryParse(raw, out result))
        {
            return true;
        }

        result = false;
        return false;
    }

    public static string? ReadPosture(IReadOnlyDictionary<string, string>? payload) =>
        ReadFirst(payload, Posture, "plantPosture");

    public static string? ReadBessMode(IReadOnlyDictionary<string, string>? payload) =>
        ReadFirst(payload, Mode, "pcsMode");

    public static string? ReadAuxSource(IReadOnlyDictionary<string, string>? payload) =>
        ReadFirst(payload, Source, "auxSource");

    public static string? ReadDerateCapPct(IReadOnlyDictionary<string, string>? payload) =>
        ReadFirst(payload, DerateCapPct, "pct", "capPct");

    public static string? ReadPitchAlgorithm(IReadOnlyDictionary<string, string>? payload) =>
        ReadFirst(payload, Algorithm, "pitchAlgorithm");

    public static string? ReadManualPoiCapMw(IReadOnlyDictionary<string, string>? payload) =>
        ReadFirst(payload, ManualPoiCapMw, "capMw");
}
