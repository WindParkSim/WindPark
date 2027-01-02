using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public enum ScadaEventRoute
{
    Alert = 0,
    Message = 1,
    OpsLogOnly = 2
}

/// <summary>
/// Deterministic 3-layer event classifier separating actionable SCADA ALERTS (P1-P3 + interlock blocks),
/// simulated human/field radio MESSAGES (LOTO requests/clearances, crew inspections, test reports, field comms),
/// and non-human operational log notices (WO open/close, LOTO state receipts, benign security, policies, projects).
/// </summary>
public static class ScadaEventRouter
{
    private static readonly HashSet<string> HumanMessagePrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "CREW", "DISP", "INSP", "COM", "EMS", "SAFE", "FIRE"
    };

    private static readonly HashSet<string> HumanMessageEventTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "CREW_LOTO_REQUESTED",
        "WORK_ORDER_CREW_ENTERED",
        "WORK_ORDER_CREW_CLEAR",
        "DIESEL_GEN_INSPECTION_REPORT",
        "BLADE_DRONE_INSPECTION_REPORT",
        "INSPECTION_REPORT_READY",
        "YAW_BATTERY_TEST_COMPLETED",
        "POST_INCIDENT_INSPECTION_REPORT",
        "SECURITY_TEST_INSPECTION_REPORT",
        "SECURITY_PATROL_ALL_CLEAR",
        "SECURITY_SENTRY_COMPLETED",
        "PARTS_SHIPMENT_ARRIVED",
        "CRANE_MOBILIZED_ON_SITE",
        "CRANE_WEATHER_CLEAR",
        "ROUTINE_INSPECTION_CANCELLED_WEATHER",
        "CREW_TRANSIT_FRICTION"
    };

    private static readonly HashSet<string> OpsLogOnlyEventTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "TURBINE_LOTO_ENGAGED",
        "TURBINE_LOTO_REMOVED",
        "ELECTRICAL_LOTO_ENGAGED",
        "ELECTRICAL_LOTO_REMOVED",
        "WORK_ORDER_CREATED",
        "WORK_ORDER_APPROVED",
        "WORK_ORDER_PRIORITY_UPDATED",
        "WORK_ORDER_CANCELLED",
        "WORK_ORDER_METADATA_UPDATED",
        "WORK_ORDER_COMPLETED",
        "AUTHORIZED_CREW_PACS_ENTRY",
        "AUTHORIZED_CREW_PACS_EXIT",
        "CREW_PACS_ACCESS",
        "PIDS_ZONE_REARMED",
        "PACS_REMOTE_RELOCK",
        "PACS_ACCESS_LOCKDOWN_CLEARED",
        "AVIAN_CURTAILMENT_POLICY_UPDATED",
        "BAT_CURTAILMENT_POLICY_UPDATED",
        "CRANE_RELEASED",
        "ISO_AGC_CURTAILMENT_NOTICE",
        "TRANSMISSION_CONGESTION_NOTICE"
    };

    private static readonly HashSet<string> OpsLogOnlyPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "WO", "EXP", "UPGRD", "RETROFIT", "CONT"
    };

    public static ScadaEventRoute Classify(EventEnvelope ev)
    {
        if (!string.IsNullOrWhiteSpace(ev.MessageId))
        {
            return ev.Channel switch
            {
                EventChannel.MESSAGE => ScadaEventRoute.Message,
                EventChannel.NOTICE => ScadaEventRoute.OpsLogOnly,
                _ => ScadaEventRoute.Alert
            };
        }

        string code = (ev.AlarmCode ?? string.Empty).Trim().ToUpperInvariant();
        string eventType = (ev.EventType ?? string.Empty).Trim();

        // Hard-coded override: keep the startup welcome alert SCADA-100 visible in ALERTS.
        if (string.Equals(code, UiWalkthroughCatalog.WelcomeAlarmCode, StringComparison.OrdinalIgnoreCase)
            || string.Equals(ev.EventId, UiWalkthroughCatalog.WelcomeAlarmEventId, StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventRoute.Alert;
        }

        // Playtest #6 / #22: Simulated human LOTO radio comms (request, entered, clear) go strictly to MESSAGES.
        if (code is "LOTO-200" or "LOTO-102" or "LOTO-103"
            || string.Equals(eventType, "CREW_LOTO_REQUESTED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "WORK_ORDER_CREW_ENTERED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "WORK_ORDER_CREW_CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventRoute.Message;
        }

        // Playtest #6 / #22: Non-human LOTO state receipts (LOTO-101/104) go strictly to Log, not Alerts or Messages.
        if (code is "LOTO-101" or "LOTO-104"
            || string.Equals(eventType, "TURBINE_LOTO_ENGAGED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "TURBINE_LOTO_REMOVED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "ELECTRICAL_LOTO_ENGAGED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "ELECTRICAL_LOTO_REMOVED", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventRoute.OpsLogOnly;
        }

        // Remaining LOTO interlock rejections / violations stay in ALERTS.
        if (ScadaAlarmPalette.ResolveIsLoto(ev.Severity, ev.AlarmCode, ev.Metadata))
        {
            return ScadaEventRoute.Alert;
        }

        if (ev.Severity is AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL or AlarmSeverity.WARNING or AlarmSeverity.ADVISORY)
        {
            return ScadaEventRoute.Alert;
        }

        int dashIdx = code.IndexOf('-');
        string prefix = dashIdx > 0 ? code[..dashIdx] : code;

        // Plant emergency sequence notifications (e.g. EMERG-105) stay in ALERTS.
        if (string.Equals(prefix, "EMERG", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventRoute.Alert;
        }

        // Playtest #6 / #22: Explicit non-human benign notices & WO open/close go to Log (never Messages).
        if (OpsLogOnlyEventTypes.Contains(eventType)
            || code is "SEC-101" or "SEC-102" or "SEC-115" or "SEC-116" or "SEC-117" or "WILD-101" or "WILD-103" or "LOG-103" or "LOG-105" or "GRID-115" or "GRID-116"
            || OpsLogOnlyPrefixes.Contains(prefix))
        {
            return ScadaEventRoute.OpsLogOnly;
        }

        // Explicit simulated human inspection/test/field reports (including AUX-105, BLD-105, CMS-100, SEC-104/105).
        if (HumanMessageEventTypes.Contains(eventType)
            || code is "AUX-105" or "BLD-105" or "CMS-100" or "YAW-105" or "SEC-104" or "SEC-105" or "INSP-106" or "LOG-101" or "LOG-102" or "LOG-104" or "MAINT-103" or "OPS-105")
        {
            return ScadaEventRoute.Message;
        }

        // Remaining INFO-level events: route to MESSAGES only if explicitly tagged or human-crew prefix.
        if (ev.Metadata is not null)
        {
            if (ev.Metadata.TryGetValue("route", out string? route)
                && string.Equals(route, "message", StringComparison.OrdinalIgnoreCase))
            {
                return ScadaEventRoute.Message;
            }
            if (ev.Metadata.TryGetValue("eventClass", out string? evClass)
                && string.Equals(evClass, "message", StringComparison.OrdinalIgnoreCase))
            {
                return ScadaEventRoute.Message;
            }
        }

        if (HumanMessagePrefixes.Contains(prefix))
        {
            return ScadaEventRoute.Message;
        }

        return ScadaEventRoute.OpsLogOnly;
    }

    public static ScadaPriorityTier ResolvePriorityTier(EventEnvelope ev, bool isLoto) =>
        ResolvePriorityTier(ev.Severity, isLoto);

    public static ScadaPriorityTier ResolvePriorityTier(AlarmSeverity severity, bool isLoto = false)
    {
        if (isLoto)
        {
            return ScadaPriorityTier.Loto;
        }

        return severity switch
        {
            AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL => ScadaPriorityTier.Critical,
            AlarmSeverity.WARNING => ScadaPriorityTier.Warning,
            AlarmSeverity.ADVISORY => ScadaPriorityTier.Advisory,
            _ => ScadaPriorityTier.Info
        };
    }

    public static string ResolveMessageSender(EventEnvelope ev, WindPark.Adapters.Catalog.MessageCatalog? catalog = null)
    {
        if (!string.IsNullOrWhiteSpace(ev.Message?.SenderId))
        {
            return (catalog ?? WindPark.Adapters.Catalog.MessageCatalog.Default).ResolveSenderDisplay(ev.Message!.SenderId);
        }

        if (ev.Metadata is not null)
        {
            string[] senderKeys = ["unitCode", "crewCallsign", "assignedUnit", "sender", "responderUnit"];
            foreach (string key in senderKeys)
            {
                if (ev.Metadata.TryGetValue(key, out string? val) && !string.IsNullOrWhiteSpace(val))
                {
                    return val.Trim().ToUpperInvariant();
                }
            }
        }

        string code = (ev.AlarmCode ?? string.Empty).Trim().ToUpperInvariant();
        int dashIdx = code.IndexOf('-');
        string prefix = dashIdx > 0 ? code[..dashIdx] : code;
        string target = (ev.TargetEntityId ?? string.Empty).Trim().ToUpperInvariant();

        return prefix switch
        {
            "EMS" => "EMS (911)",
            "FIRE" => "FIRE (911)",
            "SEC" when code is "SEC-104" or "SEC-105" => "SECURITY TEAM",
            "SEC" => "POLICE (911)",
            "LOTO" => "FIELD CREW",
            "CREW" when target.StartsWith("PLT-", StringComparison.Ordinal) || target.StartsWith("EXT-", StringComparison.Ordinal) => target,
            "CREW" => "SITE HR",
            "LOG" => "LOGISTICS",
            "EXP" or "UPGRD" or "RETROFIT" => "PROJECTS",
            "CONT" => "CONTRACTS",
            "SCADA" => "SCADA OPS",
            "AUX" or "BLD" or "CMS" => !string.IsNullOrWhiteSpace(target) ? target : "FIELD CREW",
            "WO" or "DISP" or "INSP" or "MAINT" => !string.IsNullOrWhiteSpace(target) && target is not "PLANT-WIDE" and not "PLANT_WIDE"
                ? target
                : "FIELD OPS",
            _ => ScadaAlarmPresentation.NormalizeAssetDisplay(ev.TargetEntityId)
        };
    }

    public static bool ShouldShowInLeftRailLog(OperationalLogEntry entry)
    {
        if (entry.Category is OperationalLogCategory.COMMAND
            or OperationalLogCategory.OPERATOR_NOTE
            or OperationalLogCategory.EMERGENCY
            or OperationalLogCategory.WORK_ORDER)
        {
            string woActor = (entry.Actor ?? string.Empty).Trim();
            // Hide pure human radio chatter lines (LOTO-102/103/200) from the compact Log; show WO open/close/status notices.
            if (string.Equals(woActor, "Field Crew", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
        }

        string actor = (entry.Actor ?? string.Empty).Trim();
        if (string.Equals(actor, "Field Crew", StringComparison.OrdinalIgnoreCase)
            || string.Equals(actor, "Emergency Services", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string summary = (entry.Summary ?? string.Empty).Trim();
        if (entry.Category == OperationalLogCategory.SYSTEM_MILESTONE)
        {
            // Pure human/external radio reports live in MESSAGES; benign system/security/WO/crane notices stay in Log.
            if (summary.StartsWith("OPS: Open position posted", StringComparison.OrdinalIgnoreCase)
                || summary.StartsWith("Crew ", StringComparison.OrdinalIgnoreCase)
                || summary.StartsWith("Fire Department ", StringComparison.OrdinalIgnoreCase)
                || summary.StartsWith("EMS ", StringComparison.OrdinalIgnoreCase)
                || summary.StartsWith("Heavy crane delivery", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
