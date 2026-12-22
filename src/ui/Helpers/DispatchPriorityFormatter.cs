using System.Windows.Media;
using WindPark.Contracts.Domains;

namespace WindPark.UI.Helpers;

/// <summary>
/// Single source of truth for player-facing Dispatch Priority labels, semantic brushes,
/// consistent Sky Blue informational cost styling, Jira-style project keys, and formatted ticket titles.
/// Wire/save enum values remain SCHEDULE / NORMAL / EMERGENCY for 100% save compatibility.
/// </summary>
public static class DispatchPriorityFormatter
{
    public static readonly Brush ScheduledBrush = Freeze(Color.FromRgb(45, 212, 191));    // #2DD4BF
    public static readonly Brush ScheduledBgBrush = Freeze(Color.FromRgb(12, 42, 44));    // #0C2A2C
    public static readonly Brush NormalBrush = Freeze(Color.FromRgb(250, 204, 21));       // #FACC15
    public static readonly Brush NormalBgBrush = Freeze(Color.FromRgb(54, 42, 12));       // #362A0C
    public static readonly Brush ImmediateBrush = Freeze(Color.FromRgb(244, 63, 94));     // #F43F5E
    public static readonly Brush ImmediateBgBrush = Freeze(Color.FromRgb(74, 17, 29));    // #4A111D

    /// <summary>
    /// Standard neutral informational Sky Blue for Estimated Cost on all work-order tickets.
    /// Red/Green cost coloring is reserved strictly for financial ledgers.
    /// </summary>
    public static readonly Brush EstimatedCostBrush = Freeze(Color.FromRgb(56, 189, 248));   // #38BDF8
    public static readonly Brush EstimatedCostBgBrush = Freeze(Color.FromRgb(15, 41, 66));   // #0F2942

    // Color-coded Jira-style Project Key badges matching dispatch-ticket-mockups.html
    private static readonly (Brush Fg, Brush Bg, Brush Border) PlantKeyVisuals = (
        Freeze(Color.FromRgb(45, 212, 191)), Freeze(Color.FromRgb(12, 42, 44)), Freeze(Color.FromRgb(31, 122, 115)));
    private static readonly (Brush Fg, Brush Bg, Brush Border) LocKeyVisuals = (
        Freeze(Color.FromRgb(110, 231, 183)), Freeze(Color.FromRgb(20, 43, 36)), Freeze(Color.FromRgb(52, 211, 153)));
    private static readonly (Brush Fg, Brush Bg, Brush Border) UnitKeyVisuals = (
        Freeze(Color.FromRgb(56, 189, 248)), Freeze(Color.FromRgb(15, 41, 66)), Freeze(Color.FromRgb(43, 98, 144)));
    private static readonly (Brush Fg, Brush Bg, Brush Border) CtrlsKeyVisuals = (
        Freeze(Color.FromRgb(250, 204, 21)), Freeze(Color.FromRgb(45, 35, 11)), Freeze(Color.FromRgb(138, 101, 24)));
    private static readonly (Brush Fg, Brush Bg, Brush Border) SensrKeyVisuals = (
        Freeze(Color.FromRgb(216, 180, 254)), Freeze(Color.FromRgb(36, 25, 54)), Freeze(Color.FromRgb(107, 63, 160)));
    private static readonly (Brush Fg, Brush Bg, Brush Border) CapexKeyVisuals = (
        Freeze(Color.FromRgb(56, 189, 248)), Freeze(Color.FromRgb(27, 39, 56)), Freeze(Color.FromRgb(56, 189, 248)));

    public static (Brush Fg, Brush Bg, Brush Border) GetProjectKeyVisuals(string? projectKey) =>
        (projectKey ?? "UNIT").Trim().ToUpperInvariant() switch
        {
            "PLANT" => PlantKeyVisuals,
            "LOC" => LocKeyVisuals,
            "CTRLS" => CtrlsKeyVisuals,
            "SENSR" => SensrKeyVisuals,
            "CAPEX" => CapexKeyVisuals,
            _ => UnitKeyVisuals
        };

    public static (string CodePart, string NamePart) SplitFormattedTitle(string fullTitle)
    {
        if (string.IsNullOrWhiteSpace(fullTitle))
        {
            return (string.Empty, string.Empty);
        }
        int sep = fullTitle.IndexOf("] - ", StringComparison.Ordinal);
        if (fullTitle.StartsWith('[') && sep > 0)
        {
            return (fullTitle[..(sep + 1)], fullTitle[(sep + 1)..]);
        }
        return (string.Empty, fullTitle);
    }

    public static string FormatLabel(DispatchPriority priority) => priority switch
    {
        DispatchPriority.SCHEDULE => "Scheduled",
        DispatchPriority.EMERGENCY => "Immediate",
        _ => "Normal"
    };

    public static string FormatGridLabel(WorkOrderRecord order) =>
        order.IsCapitalExpansion ? "CapEx" : FormatLabel(order.Priority);

    public static Brush GetForegroundBrush(DispatchPriority priority) => priority switch
    {
        DispatchPriority.EMERGENCY => ImmediateBrush,
        DispatchPriority.NORMAL => NormalBrush,
        _ => ScheduledBrush
    };

    public static Brush GetBackgroundBrush(DispatchPriority priority) => priority switch
    {
        DispatchPriority.EMERGENCY => ImmediateBgBrush,
        DispatchPriority.NORMAL => NormalBgBrush,
        _ => ScheduledBgBrush
    };

    public static string ResolveProjectKey(
        DispatchTargetTier tier,
        SiteLocationDefinition? location = null,
        bool isCapitalExpansion = false)
    {
        if (isCapitalExpansion) return "CAPEX";
        return tier switch
        {
            DispatchTargetTier.PLANT_WIDE => "PLANT",
            DispatchTargetTier.CONTROLLER_SUBSYSTEM => "CTRLS",
            DispatchTargetTier.SENSOR => "SENSR",
            _ => location?.ProjectKey ?? "UNIT"
        };
    }

    public static string FormatTeamLabel(DispatchResourceType resourceType) => resourceType switch
    {
        DispatchResourceType.EXTERNAL_CONTRACTOR => "Contractor",
        DispatchResourceType.EMERGENCY_SERVICES => "911 / USCG",
        _ => "Plant Crew"
    };

    public static string FormatTeamLabel(DispatchResponderGroup group) => group switch
    {
        DispatchResponderGroup.EXTERNAL_CONTRACTOR => "Contractor",
        DispatchResponderGroup.EMERGENCY_SERVICES => "911 / USCG",
        _ => "Plant Crew"
    };

    /// <summary>
    /// Formats a work-order ticket title consistently as "[SHORT-CODE] - Detailed Title".
    /// </summary>
    public static string FormatTicketTitle(DispatchOrderTemplate? template, WorkOrderRecord? order = null)
    {
        if (order is not null)
        {
            string rawTitle = !string.IsNullOrWhiteSpace(order.DisplayTitle)
                ? order.DisplayTitle.Trim()
                : (template?.DisplayName ?? $"{order.WorkType} ({order.TargetSubsystem})");

            if (rawTitle.StartsWith('[') && rawTitle.Contains("] - ", StringComparison.Ordinal))
            {
                return rawTitle;
            }

            string code = template is not null
                ? $"{template.EffectiveWorkOrderTypeCode}-{template.EffectiveWorkOrderRoleCode}"
                : (order.IsCapitalExpansion
                    ? "CAPEX"
                    : (order.JobActionType.HasValue
                        ? DispatchOrderTemplate.NormalizeJobAction(order.JobActionType.Value).ToString()
                        : "WO"));
            return $"[{code}] - {rawTitle}";
        }

        if (template is not null)
        {
            return template.FormattedTicketTitle;
        }

        return "Select a target scope and work order template";
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
