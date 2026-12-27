using System.Windows.Media;
using WindPark.Contracts.Domains;
using WindPark.UI.Theme;

namespace WindPark.UI.Helpers;

public sealed record WorkOrderStatusPresentation(
    string GridLabel,
    string DetailTooltip,
    Brush ForegroundBrush,
    Brush BackgroundBrush);

/// <summary>
/// Single source of truth for plain-English, fact-based Work Order status labels,
/// blocker diagnostics, and semantic colors across the main Work Orders grid,
/// WorkOrderDetailWindow, and TurbineDetailWindow (BL-080).
/// Strictly honors operator-competency rules:
///   1. Zero ETAs or remaining-duration countdowns inside status text or tooltips.
///   2. Zero specific LOTO target IDs or LOTO action suggestions on held/waiting states.
/// </summary>
public static class WorkOrderStatusFormatter
{
    private static Brush TealBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush TealBgBrush => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush BlueBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush BlueBgBrush => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush AmberBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush AmberBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush RedBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush RedBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextMuted;
    private static Brush MutedBgBrush => ScadaThemeManager.CurrentPalette.BgWell;

    public static WorkOrderStatusPresentation Format(
        WorkOrderRecord wo,
        bool plantEmergencyActive = false,
        int plantEmergencyHoldMinutes = 0)
    {
        string metric = wo.StatusReasonMetric?.Trim() ?? string.Empty;

        // 1. Explicit typed reason codes override generic status labels so stuck/held/terminal causes are always crystal clear.
        switch (wo.StatusReasonCode)
        {
            case WorkOrderStatusReason.SECURITY_LOCKDOWN_HOLD:
                return new(
                    "Security Lockdown Hold",
                    "Facility Security Lockdown active. Non-emergency personnel sheltered in place.",
                    RedBrush,
                    RedBgBrush);

            case WorkOrderStatusReason.MANDATORY_SAFETY_HOLD:
                return new(
                    "Mandatory Safety Hold",
                    "Plant Emergency Shutdown active. Mandatory safety hold in effect.",
                    RedBrush,
                    RedBgBrush);

            case WorkOrderStatusReason.EMERGENCY_HOLD_AWAITING_RESET:
                return new(
                    "Emergency Hold",
                    "Plant Emergency Shutdown active. Awaiting plant-wide safety inspection and emergency system reset.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE:
                return new(
                    "Shelter in Place",
                    "Plant Emergency Shutdown active. Contractor crew paused and sheltering in place until emergency system reset.",
                    RedBrush,
                    RedBgBrush);

            case WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING:
                return new(
                    string.IsNullOrEmpty(metric) ? "Safety Tour: En Route" : $"En Route: {metric}",
                    string.IsNullOrEmpty(metric)
                        ? "Plant-wide post-emergency safety inspection crew traveling to next inspection area."
                        : $"Plant-wide post-emergency safety inspection crew en route to {metric}.",
                    BlueBrush,
                    BlueBgBrush);

            case WorkOrderStatusReason.SAFETY_INSPECTION_INSPECTING:
                return new(
                    string.IsNullOrEmpty(metric) ? "Safety Tour: Inspecting" : $"Inspecting: {metric}",
                    string.IsNullOrEmpty(metric)
                        ? "Plant-wide post-emergency safety inspection in progress."
                        : $"Plant-wide post-emergency visual safety inspection in progress at {metric}.",
                    TealBrush,
                    TealBgBrush);

            case WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE:
                return new(
                    "Waiting: LOTO Clearance",
                    "Crew holding outside work zone. Required LOTO safety clearance is not verified.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.AWAITING_ZERO_ENERGY_STATE:
                return new(
                    "Waiting: Zero-Energy State",
                    "Equipment transition in progress. Zero-energy safety state is not yet verified.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.AWAITING_BESS_SAFETY_GATE:
                return new(
                    "Waiting: BESS Safety Gate",
                    "BESS work held. Required energy-storage limit and LOTO clearance are not verified.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.AWAITING_BESS_SOC_LIMIT:
                return new(
                    "Waiting: BESS <=45% SoC",
                    "BESS work held. Stored charge exceeds 45% safe maintenance limit.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.AWAITING_ADJACENT_LOTO:
                return new(
                    "Waiting: Adjacent LOTO",
                    "Construction held. Required adjacent work-zone LOTO clearance is not verified.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.AWAITING_CORRIDOR_CLEAR:
                return new(
                    "Waiting: Corridor Clear",
                    "Crane transit held. Required haul-corridor shutdown clearance is not verified.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.AWAITING_PLANT_OUTAGE:
                return new(
                    "Waiting: Plant Outage",
                    "Electrical tie-in held. Full-plant de-energization clearance is not verified.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.MASTER_LOTO_HOLD:
                return new(
                    string.IsNullOrEmpty(metric) ? "LOTO Hold" : $"LOTO Hold ({metric} tickets)",
                    "Plant-wide order held. One or more child tickets are waiting on LOTO safety clearance.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.HELD_ACTIVE_PLANT_FAULT:
                return new(
                    "Held: Active Plant Fault",
                    "Routine compliance deferred while active warning or critical plant faults remain unresolved.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WEATHER_HOLD_WIND_RAIN:
                return new(
                    "Weather Hold: Wind/Rain",
                    string.IsNullOrEmpty(metric)
                        ? "Routine inspection held. Site wind or precipitation exceeds safe limit."
                        : $"Routine inspection held. Site weather ({metric}) exceeds safe limit.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.HOLD_ICE_THROW_EXCLUSION:
                return new(
                    "Hold: Ice-Throw Exclusion",
                    "Field entry blocked. Ice-Throw Exclusion active with spinning rotor or significant blade ice.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WAITING_ROTOR_STOPPED:
                return new(
                    "Waiting: Rotor Stopped",
                    "Drone blade survey held while turbine rotor is energized or spinning.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WEATHER_HOLD_DRONE_LIMIT:
                return new(
                    "Weather Hold: Drone Limit",
                    string.IsNullOrEmpty(metric)
                        ? "Drone blade survey held. Wind or precipitation exceeds flight limit."
                        : $"Drone blade survey held. Wind ({metric}, limit < 10.0 m/s) or precipitation exceeds flight limit.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WEATHER_HOLD_ROPE_ACCESS:
                return new(
                    "Weather Hold: Rope Access",
                    string.IsNullOrEmpty(metric)
                        ? "Rope-access blade work held. Wind or precipitation exceeds safe limit."
                        : $"Rope-access blade work held. Wind ({metric}, limit < 8.0 m/s) or precipitation exceeds safe limit.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WEATHER_HOLD_CRANE_WIND:
                return new(
                    "Weather Hold: Crane Wind",
                    string.IsNullOrEmpty(metric)
                        ? "Heavy lift suspended on weather standby. Conditions exceed crane safe lift envelope."
                        : $"Heavy lift suspended on weather standby ({metric}). Wind exceeds crane safe lift envelope.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WEATHER_HOLD_SEA_STATE:
                return new(
                    "Weather Hold: Sea State",
                    "Offshore lift suspended on weather standby. Sea state exceeds vessel safe lift envelope.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.MASTER_WEATHER_HOLD:
                return new(
                    string.IsNullOrEmpty(metric) ? "Weather Hold" : $"Weather Hold ({metric} tickets)",
                    "Plant-wide order held. One or more child tickets are holding for weather or site gates.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WAITING_PARTS_SHIPMENT:
                return new(
                    "Waiting: Parts Shipment",
                    string.IsNullOrEmpty(metric)
                        ? "Work order held pending delivery of required major replacement component."
                        : $"Work order held pending delivery of required major replacement component ({metric}).",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WAITING_CRANE_MOBILIZING:
                return new(
                    "Waiting: Crane Mobilizing",
                    "Work order held pending arrival and mobilization of heavy lift equipment.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WAITING_VESSEL_MOBILIZING:
                return new(
                    "Waiting: Vessel Mobilizing",
                    "Work order held pending arrival and mobilization of offshore jack-up lift vessel.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WAITING_PARTS_AND_CRANE:
                return new(
                    "Waiting: Parts & Crane",
                    string.IsNullOrEmpty(metric)
                        ? "Work order held pending component delivery and heavy lift mobilization."
                        : $"Work order held pending component delivery ({metric}) and heavy lift mobilization.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WEATHER_HOLD_WIND_GUSTS:
                return new(
                    "Weather Hold: Wind Gusts",
                    string.IsNullOrEmpty(metric)
                        ? "Dispatch held. Peak wind gusts exceed crew safe field-work limit."
                        : $"Dispatch held. Peak wind gusts ({metric}) exceed crew safe field-work limit.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.QUEUED_CREWS_BUSY:
                return new(
                    "Queued: Crews Busy",
                    "Waiting for a qualified plant crew to complete current assignment.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.QUEUED_CONTRACTORS_BUSY:
                return new(
                    "Queued: Contractors Busy",
                    "Waiting for a qualified specialist contractor crew to complete current assignment.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.QUEUED_CREWS_RESTING:
                return new(
                    "Queued: Crews Resting",
                    "Qualified crews are currently in mandatory rest or recovery.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.QUEUED_CREW_UNAVAILABLE:
                return new(
                    "Queued: Crew Unavailable",
                    "Qualified crews are currently unavailable for field dispatch.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.WAITING_PRIOR_PHASE:
                return new(
                    string.IsNullOrEmpty(metric) ? "Waiting: Prior Phase" : $"Waiting: Phase {metric}",
                    string.IsNullOrEmpty(metric)
                        ? "Queued pending completion of prior capital project phase."
                        : $"Queued pending completion of Capital Project Phase {metric}.",
                    MutedBrush,
                    MutedBgBrush);

            case WorkOrderStatusReason.PENDING_OPERATOR_APPROVAL:
                return new(
                    "Pending Approval",
                    "Follow-up work order queued by post-incident inspection. Pending operator approval.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.FIRE_ACTIVE_SUPPRESSION:
                return new(
                    "Fire: Active Suppression",
                    "Fire Department actively suppressing and extinguishing fire on scene.",
                    RedBrush,
                    RedBgBrush);

            case WorkOrderStatusReason.FIRE_OVERHAUL_AND_SMOKE_CLEARING:
                return new(
                    "Fire: Overhaul & Smoke Clearing",
                    "Active fire extinguished. Fire Department performing hot-spot monitoring, overhaul, and smoke clearing.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE:
                return new(
                    "Held: Fire Scene Active",
                    "Work held until Fire Department completes overhaul, demobilizes, and releases the scene.",
                    AmberBrush,
                    AmberBgBrush);

            case WorkOrderStatusReason.CANCELLED_OPERATOR:
                return new("Cancelled", "Cancelled by operator.", MutedBrush, MutedBgBrush);

            case WorkOrderStatusReason.CANCELLED_WEATHER:
                return new("Cancelled: Weather", "Routine inspection cancelled due to inclement weather.", MutedBrush, MutedBgBrush);

            case WorkOrderStatusReason.CANCELLED_LOTO_BREACH:
                return new("Cancelled: LOTO Breach", "Work order terminated due to LOTO safety breach during active work.", RedBrush, RedBgBrush);

            case WorkOrderStatusReason.CANCELLED_NO_EMERGENCY:
                return new("Cancelled: No Emergency", "Emergency dispatch closed. No qualifying emergency present on arrival.", MutedBrush, MutedBgBrush);

            case WorkOrderStatusReason.CANCELLED_PLANT_EMERGENCY:
                return new("Cancelled: Plant Emergency", "Cancelled when Plant Emergency Shutdown was initiated.", MutedBrush, MutedBgBrush);

            case WorkOrderStatusReason.FAILED_CREW_FATIGUE:
                return new("Failed: Crew Fatigue", "Work order aborted. Fatigued crew unable to complete task.", RedBrush, RedBgBrush);

            case WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION:
                return wo.Status == WorkOrderStatus.RETURNING
                    ? new(
                        "Evacuating -> Bay",
                        "GENERAL ALARM evacuation active. Project aborted; dispatched crew returning immediately to maintenance bay.",
                        RedBrush,
                        RedBgBrush)
                    : new(
                        "Aborted: Evacuation",
                        "Project aborted due to GENERAL ALARM plant evacuation.",
                        RedBrush,
                        RedBgBrush);

            case WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD:
                return wo.Status == WorkOrderStatus.RETURNING
                    ? new(
                        "Failed: Returning",
                        string.IsNullOrEmpty(metric)
                            ? "Plant-wide safety inspection failed due to an active hazard or 911 response. Crew returning to bay; restart inspection once clear."
                            : $"Plant-wide safety inspection failed at {metric} due to an active hazard or 911 response. Crew returning to bay; restart inspection once clear.",
                        RedBrush,
                        RedBgBrush)
                    : new(
                        "Failed: Safety Hazard",
                        string.IsNullOrEmpty(metric)
                            ? "Plant-wide safety inspection failed due to an active hazard or 911 response. Restart inspection once clear."
                            : $"Plant-wide safety inspection failed at {metric} due to an active hazard or 911 response. Restart inspection once clear.",
                        RedBrush,
                        RedBgBrush);

            case WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE:
                return wo.Status == WorkOrderStatus.RETURNING
                    ? new(
                        "Evacuating (Damage)",
                        "Work order aborted with accidental equipment damage during evacuation. Crew returning to maintenance bay.",
                        RedBrush,
                        RedBgBrush)
                    : new("Aborted: Fatigue Damage", "Work order aborted. Fatigued crew caused accidental equipment damage.", RedBrush, RedBgBrush);
        }

        // 2. Fallback & active progression states when StatusReasonCode == NONE.
        return wo.Status switch
        {
            WorkOrderStatus.PENDING_APPROVAL => new(
                "Pending Approval",
                "Follow-up work order queued by post-incident inspection. Pending operator approval.",
                AmberBrush,
                AmberBgBrush),

            WorkOrderStatus.SCHEDULED when wo.TwoHourHeadsUpSent => new(
                "Arriving Soon",
                "Scheduled crew approaching dispatch window.",
                TealBrush,
                TealBgBrush),

            WorkOrderStatus.SCHEDULED => new(
                "Scheduled",
                "Scheduled for future dispatch window.",
                TealBrush,
                TealBgBrush),

            WorkOrderStatus.STAGING when wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES => new(
                "Dispatched (Staging)",
                "Emergency services unit mobilizing for dispatch.",
                BlueBrush,
                BlueBgBrush),

            WorkOrderStatus.STAGING => new(
                "Staging at Bay",
                "Crew preparing tools, PPE, and job briefing before departure.",
                BlueBrush,
                BlueBgBrush),

            WorkOrderStatus.EN_ROUTE_STAGING when wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES => new(
                "911 En Route",
                "Emergency services responding in transit to site.",
                BlueBrush,
                BlueBgBrush),

            WorkOrderStatus.EN_ROUTE_STAGING => new(
                "En Route",
                "Crew in transit to assigned work location.",
                BlueBrush,
                BlueBgBrush),

            WorkOrderStatus.QUEUED when plantEmergencyActive && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES =>
                new("Emergency Hold", "Plant Emergency Shutdown active. Awaiting plant-wide safety inspection and emergency system reset.", AmberBrush, AmberBgBrush),

            WorkOrderStatus.QUEUED => new(
                "Queued",
                "Prerequisites clear. Awaiting crew pickup.",
                AmberBrush,
                AmberBgBrush),

            WorkOrderStatus.WAITING_OFFLINE_WINDOW => new(
                "Waiting: LOTO Clearance",
                "Crew holding outside work zone. Required LOTO safety clearance is not verified.",
                AmberBrush,
                AmberBgBrush),

            WorkOrderStatus.WAITING_WEATHER_GATE => new(
                "Weather Hold: Wind/Rain",
                "Work held pending safe site weather or operational clearance.",
                AmberBrush,
                AmberBgBrush),

            WorkOrderStatus.WAITING_PARTS_OR_CRANE => new(
                "Waiting: Parts & Crane",
                "Work order held pending delivery of parts or heavy lift equipment.",
                AmberBrush,
                AmberBgBrush),

            WorkOrderStatus.EMERGENCY_HOLD =>
                new("Shelter in Place", "Plant Emergency Shutdown active. Crew paused and sheltering in place until emergency system reset.", RedBrush, RedBgBrush),

            WorkOrderStatus.LOTO_ISOLATION => new(
                "Entering LOTO Zone",
                "LOTO clearance verified. Crew tagging in and entering work zone.",
                BlueBrush,
                BlueBgBrush),

            WorkOrderStatus.IN_PROGRESS when wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES => new(
                "911 On Scene",
                "Emergency services actively managing incident on scene.",
                TealBrush,
                TealBgBrush),

            WorkOrderStatus.IN_PROGRESS when wo.IsCapitalExpansion && wo.PhaseIndex is int px && wo.PhaseTotalCount is int pt => new(
                $"In Progress (Phase {px}/{pt})",
                $"Capital project Phase {px}/{pt} actively underway.",
                TealBrush,
                TealBgBrush),

            WorkOrderStatus.IN_PROGRESS when string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase) && wo.PhaseIndex is int bpx && wo.PhaseTotalCount is int bpt => new(
                bpx == 1 ? $"Phase {bpx}/{bpt}: Rack Removal" : $"Phase {bpx}/{bpt}: Install & Equalize",
                bpx == 1
                    ? "Phase 1/2: Removing damaged BESS rack modules and clearing enclosure."
                    : "Phase 2/2: Installing replacement rack, commissioning, and equalizing bank to 45% storage SoC.",
                TealBrush,
                TealBgBrush),

            WorkOrderStatus.IN_PROGRESS when !wo.RequiresVehicleExit => new(
                "On Site",
                "Crew on site conducting external inspection or patrol.",
                TealBrush,
                TealBgBrush),

            WorkOrderStatus.IN_PROGRESS => new(
                "In Progress",
                "Crew actively performing assigned work on site.",
                TealBrush,
                TealBgBrush),

            WorkOrderStatus.DEMOBILIZING when wo.EmergencyAgency == EmergencyAgencyType.FIRE => new(
                "Fire: Demobilizing",
                "Fire overhaul complete. Apparatus packing gear and clearing scene.",
                BlueBrush,
                BlueBgBrush),

            WorkOrderStatus.DEMOBILIZING when wo.RequiresLoto => new(
                "Demobilizing (LOTO)",
                "Work complete. Crew packing tools inside active LOTO work zone.",
                AmberBrush,
                AmberBgBrush),

            WorkOrderStatus.DEMOBILIZING => new(
                "Demobilizing",
                "Work complete. Crew packing tools and clearing work area.",
                BlueBrush,
                BlueBgBrush),

            WorkOrderStatus.RETURNING => new(
                "Returning to Bay",
                "Crew departed work zone and returning to maintenance bay.",
                BlueBrush,
                BlueBgBrush),

            WorkOrderStatus.COMPLETED => new(
                "Completed",
                "Work order completed.",
                MutedBrush,
                MutedBgBrush),

            WorkOrderStatus.CANCELLED => new(
                "Cancelled",
                "Work order cancelled.",
                MutedBrush,
                MutedBgBrush),

            WorkOrderStatus.ABORTED_FAILED => new(
                "Failed: Crew Fatigue",
                "Work order aborted before completion.",
                RedBrush,
                RedBgBrush),

            _ => new("Active", "Work order active.", MutedBrush, MutedBgBrush)
        };
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
