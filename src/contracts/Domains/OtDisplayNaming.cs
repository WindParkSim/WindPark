using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Pure-domain display name and classification formatters for Tier-3 OT controllers
/// and supervision health states (zero UI/brush dependencies).
/// </summary>
public static class OtDisplayNaming
{
    public static string FormatControllerKind(ControllerModuleKind kind) => kind switch
    {
        ControllerModuleKind.PLC => "PLC",
        ControllerModuleKind.RTU => "RTU",
        ControllerModuleKind.IED => "IED",
        ControllerModuleKind.IO_MODULE => "I/O Module",
        ControllerModuleKind.PIDS_PACS_PANEL => "PIDS / PACS",
        ControllerModuleKind.OT_SECURITY_GATEWAY => "OT Gateway",
        _ => kind.ToString()
    };

    public static string ClassifyControllerDomain(ControllerModuleDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);

        if (def.Kind is ControllerModuleKind.PIDS_PACS_PANEL or ControllerModuleKind.OT_SECURITY_GATEWAY)
        {
            return "Site Security";
        }

        if (def.HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            return "Turbines";
        }

        if (def.HostEntityId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase))
        {
            return "BESS";
        }

        if (def.OwnerEngine == EngineId.WEATHER_SITE
            || def.HostEntityId.StartsWith("MET-", StringComparison.OrdinalIgnoreCase)
            || def.HostEntityId.StartsWith("CLV-", StringComparison.OrdinalIgnoreCase))
        {
            return "Weather & Civil";
        }

        return "Switchyard & Feeders";
    }

    public static string FormatSupervisionStatus(SupervisionHealthState state, bool hasActiveOverride = false) => state switch
    {
        SupervisionHealthState.ONLINE when hasActiveOverride => "OVERRIDE",
        SupervisionHealthState.ONLINE => "ONLINE",
        SupervisionHealthState.DEGRADED => "DEGRADED",
        SupervisionHealthState.ISOLATED_RESTARTING => "RESTARTING",
        SupervisionHealthState.WATCHDOG_FAULT => "WATCHDOG FLT",
        SupervisionHealthState.COMMS_LOSS => "COMMS LOSS",
        _ => state.ToString().Replace('_', ' ')
    };

    public static bool IsOfflineOrFaulted(SupervisionHealthState state) =>
        state is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;
}
