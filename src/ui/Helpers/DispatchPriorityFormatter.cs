using System.Windows.Media;
using WindPark.Contracts.Domains;
using WindPark.UI.Theme;

namespace WindPark.UI.Helpers;

/// <summary>
/// Single source of truth for player-facing Dispatch Priority labels, semantic brushes,
/// consistent Sky Blue informational cost styling, Jira-style project keys, and formatted ticket titles.
/// Wire/save enum values remain SCHEDULE / NORMAL / EMERGENCY for 100% save compatibility.
/// </summary>
public static class DispatchPriorityFormatter
{
    public static Brush ScheduledBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    public static Brush ScheduledBgBrush => ScadaThemeManager.CurrentPalette.AccentNomBg;
    public static Brush NormalBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    public static Brush NormalBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    public static Brush ImmediateBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    public static Brush ImmediateBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;

    /// <summary>
    /// Standard neutral informational Sky Blue for Estimated Cost on all work-order tickets.
    /// Red/Green cost coloring is reserved strictly for financial ledgers.
    /// </summary>
    public static Brush EstimatedCostBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    public static Brush EstimatedCostBgBrush => ScadaThemeManager.CurrentPalette.AccentInfoBg;

    public static (Brush Fg, Brush Bg, Brush Border) GetProjectKeyVisuals(string? projectKey)
    {
        var p = ScadaThemeManager.CurrentPalette;
        return (projectKey ?? "UNIT").Trim().ToUpperInvariant() switch
        {
            "PLANT" => (p.AccentNominal, p.AccentNomBg, p.AccentNominal),
            "LOC" => (p.AccentNominal, p.AccentNomBg, p.BorderMajor),
            "CTRLS" => (p.AccentWarn, p.AccentWarnBg, p.AccentWarn),
            "SENSR" => (p.ProceedBorder, p.BgWell, p.ProceedBorder),
            "CAPEX" => (p.AccentInfo, p.AccentInfoBg, p.AccentInfo),
            _ => (p.AccentInfo, p.AccentInfoBg, p.AccentSteel)
        };
    }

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
