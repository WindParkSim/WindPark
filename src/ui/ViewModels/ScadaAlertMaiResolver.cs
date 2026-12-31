using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Controls;

namespace WindPark.UI.ViewModels;

public sealed record ScadaAlertMaiModel(
    string Label,
    double MinValue,
    double MaxValue,
    double NormalLow,
    double NormalHigh,
    double WarnThreshold,
    double CritThreshold,
    double CurrentValue,
    string Unit,
    ScadaMaiTrend Trend,
    bool IsCritical);

/// <summary>
/// Derives inline Moving Analog Indicator (MAI) models strictly from canonical SensorDescriptors
/// metadata exposed via ScadaSensorStatusBuilder (zero magic thresholds).
/// </summary>
public static class ScadaAlertMaiResolver
{
    public static ScadaAlertMaiModel? TryResolve(ScadaAlarmCardModel card, ScadaSnapshot snapshot)
    {
        if (card.IsLoto || card.SourceLinkKind != AlarmEntityLinkKind.SENSOR || string.IsNullOrWhiteSpace(card.SourceLinkEntityId))
        {
            return null;
        }

        var sensor = ScadaSensorStatusBuilder.FindSensorById(snapshot, card.SourceLinkEntityId);
        if (sensor is null
            || sensor.HealthLevel == ScadaSensorHealthLevel.COMMS_LOSS
            || sensor.ThresholdMode is SensorThresholdMode.NONE or SensorThresholdMode.DISCRETE_STATUS
            || IsDiscreteUnit(sensor.Unit)
            || !double.IsFinite(sensor.CurrentNumericValue))
        {
            return null;
        }

        double val = sensor.CurrentNumericValue;
        double min;
        double max;
        double normalLow;
        double normalHigh;
        double warn;
        double crit;
        ScadaMaiTrend trend;
        bool isCrit;
        bool isPct = string.Equals(sensor.Unit?.Trim(), "%", StringComparison.Ordinal);
        bool isTempC = !string.IsNullOrWhiteSpace(sensor.Unit)
            && (sensor.Unit.Contains("°C", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sensor.Unit.Trim(), "C", StringComparison.OrdinalIgnoreCase));

        switch (sensor.ThresholdMode)
        {
            case SensorThresholdMode.UPPER_BOUND:
            {
                warn = sensor.WarningThreshold;
                crit = sensor.CriticalThreshold;
                if (!double.IsFinite(warn) || !double.IsFinite(crit)) return null;
                double span = Math.Max(Math.Abs(crit - warn), Math.Max(Math.Abs(crit) * 0.25, 1.0));
                min = isPct ? 0.0 : Math.Min(0.0, Math.Min(val, warn - (span * 1.5)));
                if (isTempC && warn > 40.0)
                {
                    min = Math.Min(val - 5.0, Math.Max(0.0, warn - (span * 2.5)));
                }
                max = isPct ? 100.0 : Math.Max(crit + (span * 0.5), val + (span * 0.2));
                normalLow = min + ((warn - min) * 0.2);
                normalHigh = warn;
                trend = val >= warn ? ScadaMaiTrend.Up : ScadaMaiTrend.Flat;
                isCrit = sensor.HealthLevel == ScadaSensorHealthLevel.CRITICAL || val >= crit;
                break;
            }
            case SensorThresholdMode.LOWER_BOUND:
            {
                warn = sensor.WarningThreshold;
                crit = sensor.CriticalThreshold;
                if (!double.IsFinite(warn) || !double.IsFinite(crit)) return null;
                max = isPct ? 100.0 : Math.Max(warn * 2.0, val * 1.15);
                min = Math.Min(0.0, Math.Min(crit - Math.Abs(warn - crit), val));
                normalLow = warn;
                normalHigh = max - ((max - warn) * 0.08);
                trend = val <= warn ? ScadaMaiTrend.Down : ScadaMaiTrend.Flat;
                isCrit = sensor.HealthLevel == ScadaSensorHealthLevel.CRITICAL || val <= crit;
                break;
            }
            case SensorThresholdMode.TWO_SIDED_BAND:
            {
                double wLow = sensor.WarningLowThreshold;
                double wHigh = sensor.WarningThreshold;
                double cLow = sensor.CriticalLowThreshold;
                double cHigh = sensor.CriticalThreshold;
                if (!double.IsFinite(wLow) || !double.IsFinite(wHigh)
                    || !double.IsFinite(cLow) || !double.IsFinite(cHigh))
                {
                    return null;
                }

                double span = Math.Max(Math.Abs(cHigh - cLow), 1.0);
                min = Math.Min(cLow - (span * 0.25), val - (span * 0.05));
                max = Math.Max(cHigh + (span * 0.25), val + (span * 0.05));
                normalLow = wLow;
                normalHigh = wHigh;

                double distLow = Math.Abs(val - wLow);
                double distHigh = Math.Abs(val - wHigh);
                if (distLow < distHigh && sensor.HasLowerCritical)
                {
                    warn = wLow;
                    crit = cLow;
                    trend = val <= wLow ? ScadaMaiTrend.Down : ScadaMaiTrend.Flat;
                    isCrit = sensor.HealthLevel == ScadaSensorHealthLevel.CRITICAL || val <= cLow;
                }
                else
                {
                    warn = wHigh;
                    crit = cHigh;
                    trend = val >= wHigh ? ScadaMaiTrend.Up : ScadaMaiTrend.Flat;
                    isCrit = sensor.HealthLevel == ScadaSensorHealthLevel.CRITICAL || val >= cHigh;
                }
                break;
            }
            default:
                return null;
        }

        if (max - min <= 1e-6 || !double.IsFinite(min) || !double.IsFinite(max))
        {
            return null;
        }

        return new ScadaAlertMaiModel(
            Label: BuildShortLabel(sensor.SensorName),
            MinValue: min,
            MaxValue: max,
            NormalLow: Math.Clamp(normalLow, min, max),
            NormalHigh: Math.Clamp(normalHigh, min, max),
            WarnThreshold: Math.Clamp(warn, min, max),
            CritThreshold: Math.Clamp(crit, min, max),
            CurrentValue: val,
            Unit: sensor.Unit ?? string.Empty,
            Trend: trend,
            IsCritical: isCrit);
    }

    private static bool IsDiscreteUnit(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit)) return false;
        string u = unit.Trim().ToUpperInvariant();
        return u is "STATE" or "BOOL" or "FLAG" or "STATUS" or "MODE" or "CONTACT" or "ALARM" or "EVENT";
    }

    private static string BuildShortLabel(string? sensorName)
    {
        if (string.IsNullOrWhiteSpace(sensorName)) return "VALUE";
        string upper = sensorName.Trim().ToUpperInvariant();
        if (upper.Contains("OIL LEVEL", StringComparison.Ordinal)) return "OIL LVL";
        if (upper.Contains("OIL TEMP", StringComparison.Ordinal)) return "OIL TMP";
        if (upper.Contains("STATOR", StringComparison.Ordinal)) return "STATOR";
        if (upper.Contains("CONVERTER", StringComparison.Ordinal)) return "CONV";
        if (upper.Contains("VIB", StringComparison.Ordinal)) return "VIB";
        if (upper.Contains("HUMID", StringComparison.Ordinal) || upper.Contains("MOIST", StringComparison.Ordinal)) return "RH";
        if (upper.Contains("WIND", StringComparison.Ordinal) || upper.Contains("ANEM", StringComparison.Ordinal)) return "WIND";
        if (upper.Contains("SOC", StringComparison.Ordinal)) return "SOC";
        if (upper.Contains("BRAKE", StringComparison.Ordinal)) return "BRAKE";
        if (upper.Contains("BEARING", StringComparison.Ordinal)) return "BRG";
        if (upper.Contains("RACK", StringComparison.Ordinal)) return "RACK";
        if (upper.Contains("PRESS", StringComparison.Ordinal)) return "PRESS";
        if (upper.Contains("VOLT", StringComparison.Ordinal)) return "VOLT";

        string[] words = upper.Split([' ', '-', '_', '/'], StringSplitOptions.RemoveEmptyEntries);
        string compact = words.Length >= 2 ? $"{words[0]} {words[1]}" : upper;
        return compact.Length <= 10 ? compact : compact[..10].TrimEnd();
    }
}
