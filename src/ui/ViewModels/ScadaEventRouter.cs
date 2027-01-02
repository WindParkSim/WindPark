using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using WindPark.UI.Controls;

namespace WindPark.UI.ViewModels;

public enum ScadaEventRoute
{
    Alert = 0,
    Message = 1,
    OpsLogOnly = 2
}

/// <summary>
/// Pure typed BL-184 3-channel event router and priority/sender resolver.
/// Zero string-prefix or raw-summary heuristic tables; reads authoritative <see cref="EventEnvelope.Channel"/> and typed channel facets.
/// </summary>
public static class ScadaEventRouter
{
    public static ScadaEventRoute Classify(EventEnvelope ev) =>
        ev.Channel switch
        {
            EventChannel.MESSAGE => ScadaEventRoute.Message,
            EventChannel.NOTICE or EventChannel.INTERNAL => ScadaEventRoute.OpsLogOnly,
            _ => ScadaEventRoute.Alert
        };

    public static ScadaPriorityTier ResolvePriorityTier(EventEnvelope ev, bool isLoto) =>
        ResolvePriorityTier(ev.Severity, isLoto || ev.Alert?.IsLoto == true);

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

    public static string ResolveMessageSender(EventEnvelope ev, MessageCatalog? catalog = null)
    {
        if (!string.IsNullOrWhiteSpace(ev.Message?.SenderId))
        {
            return (catalog ?? MessageCatalog.Default).ResolveSenderDisplay(ev.Message!.SenderId);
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

        return ScadaAlarmPresentation.NormalizeAssetDisplay(ev.TargetEntityId);
    }
}
