namespace WindPark.Contracts.Common;

/// <summary>
/// Declarative routing and ownership table for every canonical <see cref="CommandType"/>.
/// Prevents commands from silently vanishing when dispatched with a mismatched <see cref="EngineId"/>.
/// </summary>
public static class CommandMetadataCatalog
{
    private static readonly EngineId[] WeatherOnly = [EngineId.WEATHER_SITE];
    private static readonly EngineId[] TurbineOnly = [EngineId.TURBINE_SUBSYSTEMS];
    private static readonly EngineId[] PlantOnly = [EngineId.PLANT_BESS_GRID];
    private static readonly EngineId[] WorkOnly = [EngineId.WORK_FLEET_EMERGENCY];
    private static readonly EngineId[] TurbineOrPlant = [EngineId.TURBINE_SUBSYSTEMS, EngineId.PLANT_BESS_GRID];
    private static readonly EngineId[] WeatherOrPlant = [EngineId.WEATHER_SITE, EngineId.PLANT_BESS_GRID];
    private static readonly EngineId[] AllOtDeviceEngines = [EngineId.WEATHER_SITE, EngineId.TURBINE_SUBSYSTEMS, EngineId.PLANT_BESS_GRID];
    private static readonly EngineId[] SessionInterceptedAnyNonChaos =
    [
        EngineId.WEATHER_SITE,
        EngineId.TURBINE_SUBSYSTEMS,
        EngineId.PLANT_BESS_GRID,
        EngineId.WORK_FLEET_EMERGENCY
    ];

    public static bool IsSessionInterceptedCommand(CommandType commandType) => commandType is
        CommandType.ACKNOWLEDGE_ALARM
        or CommandType.REACTIVATE_ALARM
        or CommandType.ADD_OPERATIONAL_LOG_NOTE
        or CommandType.SHELVE_ALARM;

    public static bool IsReservedSchemaCommand(CommandType commandType) => commandType is
        CommandType.ACTIVATE_FIRE_SUPPRESSION
        or CommandType.SCHEDULE_OFFLINE_WINDOW
        or CommandType.HIRE_EXTERNAL_SPECIALIST
        or CommandType.SHELVE_ALARM;

    public static IReadOnlyList<EngineId> GetAllowedTargetEngines(CommandType commandType) => commandType switch
    {
        // Session-level alarm & operational log commands (handled in SimulationSessionHost before engine queue)
        CommandType.ACKNOWLEDGE_ALARM
            or CommandType.REACTIVATE_ALARM
            or CommandType.ADD_OPERATIONAL_LOG_NOTE
            or CommandType.SHELVE_ALARM => SessionInterceptedAnyNonChaos,

        // Weather & Site Security Engine
        CommandType.SET_CURTAILMENT_MODE
            or CommandType.ENFORCE_EXCLUSION_LOCKOUT
            or CommandType.SET_PIDS_ZONE_BYPASS
            or CommandType.SET_PACS_ACCESS_CONTROL
            or CommandType.DEBUG_SET_WEATHER
            or CommandType.DEBUG_SET_WIND_STYLE
            or CommandType.DEBUG_TRIGGER_EVENT
            or CommandType.DEBUG_TRIGGER_WRENCH => WeatherOnly,

        // Turbine & Subsystems Engine
        CommandType.SET_TURBINE_DERATE_CAP
            or CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK
            or CommandType.ENGAGE_TURBINE_LOTO
            or CommandType.REMOVE_TURBINE_LOTO
            or CommandType.EMERGENCY_STOP_TURBINE
            or CommandType.ARM_TURBINE_EMERGENCY
            or CommandType.SET_TURBINE_PITCH_ALGORITHM
            or CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER
            or CommandType.COMMAND_TURBINE_PITCH_EXERCISE
            or CommandType.SET_TURBINE_ROTOR_LOCK_PIN
            or CommandType.COMMAND_TURBINE_ROTOR_INDEX
            or CommandType.SET_TURBINE_BLADE_HEATER_MODE
            or CommandType.SET_TURBINE_HVAC_MODE
            or CommandType.SET_TURBINE_HVAC_COOLING_MODE
            or CommandType.SET_COOLING_LOOP_MODE
            or CommandType.SWITCH_COOLING_STANDBY_PUMP
            or CommandType.SET_TURBINE_HIGH_WIND_MODE
            or CommandType.SET_TURBINE_REACTIVE_MODE
            or CommandType.SET_TURBINE_ENV_OVERRIDES
            or CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS
            or CommandType.SET_TURBINE_REMOTE_CONTROL
            or CommandType.RENAME_TURBINE
            or CommandType.COMMAND_TURBINE_RESTART
            or CommandType.COMMAND_YAW_UNTWIST
            or CommandType.SET_WAKE_STEERING_OFFSET
            or CommandType.REBOOT_TURBINE_CONTROLLER
            or CommandType.DEBUG_INJECT_TURBINE_FAULT
            or CommandType.DEBUG_CLEAR_TURBINE_FAULTS => TurbineOnly,

        // Plant, BESS, Switchyard & Grid Engine
        CommandType.SET_PLANT_POSTURE
            or CommandType.SET_AUX_BLACK_START_SOURCE
            or CommandType.SET_AUX_UNIT_MODE
            or CommandType.SET_ATS_TRANSFER_MODE
            or CommandType.START_SEQUENTIAL_RAMP_IN
            or CommandType.RESET_PLANT_EMERGENCY
            or CommandType.ISOLATE_ELECTRICAL_ASSET
            or CommandType.RESTORE_ELECTRICAL_ASSET
            or CommandType.ENGAGE_ELECTRICAL_LOTO
            or CommandType.REMOVE_ELECTRICAL_LOTO
            or CommandType.RESET_IED_86_LOCKOUT
            or CommandType.SET_BESS_PCS_MODE
            or CommandType.SET_BESS_EMS_RULES
            or CommandType.EXPAND_BESS_BLOCK
            or CommandType.SET_ECONOMIC_CURTAILMENT_RULE
            or CommandType.SET_MANUAL_POI_CAP
            or CommandType.ACCEPT_CONTRACT
            or CommandType.ABANDON_CONTRACT
            or CommandType.DEBUG_GRID_ECONOMY_OVERRIDE => PlantOnly,

        // Dual-target Turbine or Plant commands
        CommandType.PLANT_EMERGENCY_STOP
            or CommandType.OPEN_ELECTRICAL_BREAKER
            or CommandType.CLOSE_ELECTRICAL_BREAKER
            or CommandType.ACTIVATE_FIRE_SUPPRESSION => TurbineOrPlant,

        // Dual-target Weather or Plant OT-IDS gateways
        CommandType.SET_OT_IDS_ISOLATION => WeatherOrPlant,

        // Tri-domain OT controller, sensor & security commands
        CommandType.REBOOT_OT_CONTROLLER
            or CommandType.RUN_CONTROLLER_DIAGNOSTIC
            or CommandType.FORCE_POLL_RTU
            or CommandType.REBOOT_SENSOR
            or CommandType.DEBUG_SET_SENSOR_STATE
            or CommandType.DEBUG_SET_CONTROLLER_STATE
            or CommandType.DEBUG_SECURITY_OVERRIDE => AllOtDeviceEngines,

        // Work Orders, Fleet, Construction & Emergency Engine
        CommandType.ORDER_TURBINE_RETROFIT
            or CommandType.ACKNOWLEDGE_AUTHORITY_FINE
            or CommandType.ACKNOWLEDGE_CREW_RESIGNATION
            or CommandType.CREATE_WORK_ORDER
            or CommandType.APPROVE_WORK_ORDER
            or CommandType.UPDATE_WORK_ORDER_PRIORITY
            or CommandType.UPDATE_WORK_ORDER_METADATA
            or CommandType.CANCEL_WORK_ORDER
            or CommandType.SCHEDULE_OFFLINE_WINDOW
            or CommandType.EXPEDITE_WORK_ORDER
            or CommandType.HIRE_EXTERNAL_SPECIALIST
            or CommandType.HIRE_PLANT_CREW
            or CommandType.POST_OPEN_POSITION
            or CommandType.CANCEL_OPEN_POSITION
            or CommandType.DISMISS_PLANT_CREW
            or CommandType.ORDER_CREW_REST
            or CommandType.RENAME_PLANT_CREW
            or CommandType.BOOK_INSPECTION_SERVICE
            or CommandType.DISPATCH_EMERGENCY_SERVICE
            or CommandType.ORDER_NEW_TURBINE
            or CommandType.ORDER_TURBINE_REPOWER
            or CommandType.ORDER_TURBINE_BEARING_REPLACEMENT
            or CommandType.ORDER_SUBSTATION_UPGRADE
            or CommandType.ORDER_NEW_BESS_RACK
            or CommandType.ORDER_BESS_RACK_REPOWER
            or CommandType.ORDER_PLANT_UPGRADE
            or CommandType.DEBUG_WORKFORCE_OVERRIDE => WorkOnly,

        _ => Array.Empty<EngineId>()
    };

    public static bool IsValidTargetEngine(CommandType commandType, EngineId targetEngine)
    {
        if (targetEngine == EngineId.CHAOS_ENGINE)
        {
            return false;
        }

        var allowed = GetAllowedTargetEngines(commandType);
        for (int i = 0; i < allowed.Count; i++)
        {
            if (allowed[i] == targetEngine)
            {
                return true;
            }
        }

        return false;
    }
}
