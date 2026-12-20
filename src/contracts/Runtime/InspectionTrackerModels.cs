namespace WindPark.Contracts.Runtime;

public enum InspectionTrackerType
{
    SAFETY,
    MAINTENANCE,
    OTHER
}

/// <summary>
/// Operator-authored recurring inspection, safety compliance, or maintenance tracker record.
/// Purely an operator logbook/planning tool: never emits SCADA alarms or forced calls to action.
/// </summary>
public sealed record CustomInspectionTracker(
    string TrackerId,
    string LocationId,
    string Description,
    InspectionTrackerType Type,
    int IntervalDays,
    int? LastCompletedDay = null,
    string? LinkedTemplateId = null,
    string? Notes = null)
{
    public const int MaxDescriptionLength = 120;
    public const int MaxNotesLength = 240;
    public const int MinIntervalDays = 1;
    public const int MaxIntervalDays = 3650;

    public static string SanitizeDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string cleaned = new string(raw.Trim().Where(static c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length > MaxDescriptionLength ? cleaned[..MaxDescriptionLength].TrimEnd() : cleaned;
    }

    public static string? SanitizeNotes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string cleaned = new string(raw.Trim().Where(static c => !char.IsControl(c) || c == '\n' || c == '\r').ToArray()).Trim();
        if (cleaned.Length == 0) return null;
        return cleaned.Length > MaxNotesLength ? cleaned[..MaxNotesLength].TrimEnd() : cleaned;
    }

    public static int ClampIntervalDays(int rawDays) =>
        Math.Clamp(rawDays, MinIntervalDays, MaxIntervalDays);
}
