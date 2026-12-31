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
/// Deterministic 3-layer event classifier separating actionable SCADA ALERTS (P1-P3 + LOTO),
/// human/external field MESSAGES (crew, contractor, 911, logistics, projects, contracts),
/// and non-message operational log items (automation mode switches, routine controller tests).
/// </summary>
public static class ScadaEventRouter
{
    private static readonly HashSet<string> MessagePrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "CREW", "LOG", "EXP", "UPGRD", "RETROFIT", "CONT",
        "WO", "DISP", "INSP", "COM", "SCADA", "EMS", "SAFE"
    };

    public static ScadaEventRoute Classify(EventEnvelope ev)
    {
        string code = (ev.AlarmCode ?? string.Empty).Trim().ToUpperInvariant();
        // Hard-coded override: keep the startup welcome alert SCADA-100 visible in ALERTS.
        if (string.Equals(code, UiWalkthroughCatalog.WelcomeAlarmCode, StringComparison.OrdinalIgnoreCase)
            || string.Equals(ev.EventId, UiWalkthroughCatalog.WelcomeAlarmEventId, StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventRoute.Alert;
        }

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

        // Remaining INFO-level events partition strictly into MESSAGES vs. OpsLogOnly.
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
            if (ev.Metadata.TryGetValue("workOrderId", out string? woId)
                && !string.IsNullOrWhiteSpace(woId))
            {
                return ScadaEventRoute.Message;
            }
        }

        if (MessagePrefixes.Contains(prefix))
        {
            return ScadaEventRoute.Message;
        }

        if (code.StartsWith("SEC-1", StringComparison.Ordinal)
            || code.StartsWith("WILD-1", StringComparison.Ordinal))
        {
            return ScadaEventRoute.Message;
        }

        if (ev.SourceEngine == EngineId.WORK_FLEET_EMERGENCY)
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

    public static string ResolveMessageSender(EventEnvelope ev)
    {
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
            "SEC" => "POLICE (911)",
            "CREW" when target.StartsWith("PLT-", StringComparison.Ordinal) || target.StartsWith("EXT-", StringComparison.Ordinal) => target,
            "CREW" => "SITE HR",
            "LOG" => "LOGISTICS",
            "EXP" or "UPGRD" or "RETROFIT" => "PROJECTS",
            "CONT" => "CONTRACTS",
            "SCADA" => "SCADA OPS",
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
            or OperationalLogCategory.EMERGENCY)
        {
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
            // Pure human/external report lines live in MESSAGES, while automated equipment/mode switches stay in Log.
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
