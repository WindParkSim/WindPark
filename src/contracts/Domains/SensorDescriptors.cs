using System.Globalization;
using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Contract-layer sensor evaluation severity decoupled from adapter/UI enums.
/// Maps 1:1 to <c>ScadaSensorHealthLevel</c> in <c>WindPark.Adapters</c> while allowing
/// simulation engines (<c>src/engines/*</c>) to evaluate sensor health directly via <c>WindPark.Contracts</c>.
/// </summary>
public enum SensorThresholdSeverity
{
    ONLINE = 0,
    WARNING = 1,
    CRITICAL = 2,
    COMMS_LOSS = 3
}

/// <summary>
/// Declarative threshold evaluation shape supported natively by <see cref="SensorDescriptor{TEntity, TContext}"/>.
/// </summary>
public enum SensorThresholdMode
{
    /// <summary>Informational or non-thresholded reading (defaults to ONLINE unless overridden).</summary>
    NONE = 0,

    /// <summary>Reading worsens as value rises (e.g., temperatures, vibration, wear, current, wind speed).</summary>
    UPPER_BOUND = 1,

    /// <summary>Reading worsens as value drops (e.g., oil level, SoC, brake pad depth, coolant flow, battery V).</summary>
    LOWER_BOUND = 2,

    /// <summary>Reading must stay within a nominal band [WarningLow..WarningHigh] / [CriticalLow..CriticalHigh] (e.g., POI bus p.u. voltage, ambient temp).</summary>
    TWO_SIDED_BAND = 3,

    /// <summary>Discrete contact, relay, switch, security, or enum-backed state sensor.</summary>
    DISCRETE_STATUS = 4
}

/// <summary>
/// Compact value-type threshold specification stored inline on a sensor descriptor (zero extra heap allocation).
/// </summary>
public readonly record struct SensorThresholdSpec(
    SensorThresholdMode Mode,
    double WarningThreshold = 0.0,
    double CriticalThreshold = 0.0,
    double WarningLow = 0.0,
    double CriticalLow = 0.0,
    bool ExclusiveWarning = false,
    bool ExclusiveCritical = false,
    bool HasLowerCritical = true,
    bool HasUpperCritical = true)
{
    public static readonly SensorThresholdSpec None = new(SensorThresholdMode.NONE);
    public static readonly SensorThresholdSpec Discrete = new(SensorThresholdMode.DISCRETE_STATUS);

    public bool IsLowerBound => Mode == SensorThresholdMode.LOWER_BOUND;

    public static SensorThresholdSpec Upper(
        double warning,
        double critical,
        bool exclusiveWarning = false,
        bool exclusiveCritical = false) =>
        new(SensorThresholdMode.UPPER_BOUND,
            WarningThreshold: warning,
            CriticalThreshold: critical,
            ExclusiveWarning: exclusiveWarning,
            ExclusiveCritical: exclusiveCritical);

    public static SensorThresholdSpec Lower(
        double warning,
        double critical,
        bool exclusiveWarning = false,
        bool exclusiveCritical = false) =>
        new(SensorThresholdMode.LOWER_BOUND,
            WarningThreshold: warning,
            CriticalThreshold: critical,
            ExclusiveWarning: exclusiveWarning,
            ExclusiveCritical: exclusiveCritical);

    public static SensorThresholdSpec Band(
        double warningLow,
        double warningHigh,
        double criticalLow,
        double criticalHigh,
        bool exclusiveWarning = false,
        bool exclusiveCritical = false,
        bool hasLowerCritical = true,
        bool hasUpperCritical = true) =>
        new(SensorThresholdMode.TWO_SIDED_BAND,
            WarningThreshold: warningHigh,
            CriticalThreshold: criticalHigh,
            WarningLow: warningLow,
            CriticalLow: criticalLow,
            ExclusiveWarning: exclusiveWarning,
            ExclusiveCritical: exclusiveCritical,
            HasLowerCritical: hasLowerCritical,
            HasUpperCritical: hasUpperCritical);

    public SensorThresholdSeverity Evaluate(double value)
    {
        switch (Mode)
        {
            case SensorThresholdMode.UPPER_BOUND:
                if (ExclusiveCritical ? value > CriticalThreshold : value >= CriticalThreshold)
                {
                    return SensorThresholdSeverity.CRITICAL;
                }
                if (ExclusiveWarning ? value > WarningThreshold : value >= WarningThreshold)
                {
                    return SensorThresholdSeverity.WARNING;
                }
                return SensorThresholdSeverity.ONLINE;

            case SensorThresholdMode.LOWER_BOUND:
                if (ExclusiveCritical ? value < CriticalThreshold : value <= CriticalThreshold)
                {
                    return SensorThresholdSeverity.CRITICAL;
                }
                if (ExclusiveWarning ? value < WarningThreshold : value <= WarningThreshold)
                {
                    return SensorThresholdSeverity.WARNING;
                }
                return SensorThresholdSeverity.ONLINE;

            case SensorThresholdMode.TWO_SIDED_BAND:
                bool lowCrit = HasLowerCritical && (ExclusiveCritical ? value < CriticalLow : value <= CriticalLow);
                bool highCrit = HasUpperCritical && (ExclusiveCritical ? value > CriticalThreshold : value >= CriticalThreshold);
                if (lowCrit || highCrit)
                {
                    return SensorThresholdSeverity.CRITICAL;
                }
                bool lowWarn = ExclusiveWarning ? value < WarningLow : value <= WarningLow;
                bool highWarn = ExclusiveWarning ? value > WarningThreshold : value >= WarningThreshold;
                if (lowWarn || highWarn)
                {
                    return SensorThresholdSeverity.WARNING;
                }
                return SensorThresholdSeverity.ONLINE;

            default:
                return SensorThresholdSeverity.ONLINE;
        }
    }
}

/// <summary>
/// Declarative 1:1 OEM SCADA alert specification owned directly by a Tier-4 sensor descriptor.
/// Instantiated into <see cref="SensorOemAlertDefinition"/> for any concrete sensor ID.
/// </summary>
public sealed record SensorOemAlertSpec(
    string AlarmCode,
    AlarmSeverity Severity,
    string AlertName,
    string ConditionDisplay,
    string Description)
{
    public SensorOemAlertDefinition ToDefinition(string canonicalSensorId) =>
        new(
            MonitorKey: SensorOemAlertCatalog.BuildMonitorKey(canonicalSensorId, AlarmCode),
            SensorId: canonicalSensorId,
            AlarmCode: AlarmCode,
            Severity: Severity,
            AlertName: AlertName,
            ConditionDisplay: ConditionDisplay,
            Description: Description);
}

/// <summary>
/// Stack-allocated status evaluation output returned by custom status evaluators (zero heap allocation).
/// </summary>
public readonly record struct SensorEvaluationResult(
    SensorThresholdSeverity Severity,
    string StatusLabel,
    bool ForceTimeout = false,
    string? ValueDisplayOverride = null);

/// <summary>
/// Non-generic descriptor metadata base holding all static 4-tier OT/SCADA properties,
/// thresholds, service-life metadata, sampling cadence, and 1:1 OEM alert specs.
/// </summary>
public abstract class SensorDescriptorBase
{
    /// <summary>
    /// Exact sensor ID for singleton plant/site sensors (e.g., <c>SUB-001-POI-MW</c>) or
    /// canonical suffix for templated multi-unit assets (e.g., <c>GEAR-SPD</c>, <c>VOLT</c>).
    /// </summary>
    public required string Key { get; init; }

    public required string Category { get; init; }
    public required string ComponentKey { get; init; }
    public required EngineId OwnerEngine { get; init; }
    public required string Unit { get; init; }
    public SensorThresholdSpec Thresholds { get; init; } = SensorThresholdSpec.None;

    /// <summary>
    /// Optional catalog-stored thresholds when <see cref="SensorHealthRecord"/> exposes slightly different
    /// operator reference thresholds than live status evaluation (null means use <see cref="Thresholds"/> directly).
    /// </summary>
    public SensorThresholdSpec? CatalogThresholdsOverride { get; init; }

    public double DefaultHealthPct { get; init; } = 97.0;
    public int ExpectedLifespanDays { get; init; } = 180;
    public bool IsCriticalControlSensor { get; init; }
    public bool HighMechanicalStrain { get; init; }
    public string StrainDescription { get; init; } = "Standard Industrial Service Life";
    public int RecommendedServiceIntervalDays { get; init; } = 180;

    /// <summary>
    /// Default telemetry historian sampling interval in simulation ticks (1 = use sensor-class smart default).
    /// Valid selectable cadences: 1, 5, 15, 30, 60, 240 ticks (1 tick = 1 simulated minute).
    /// </summary>
    public int DefaultSampleIntervalTicks { get; init; } = 1;

    private int _cachedEffectiveSampleIntervalTicks;

    /// <summary>
    /// Resolves the smart per-sensor-class sampling cadence in simulation ticks:
    /// 5m (fast/safety/protection/discrete/tachometer/vibration/off-gas/POI freq &amp; voltage),
    /// 30m (slow weather/environmental/cycle counters/runtime hours), or 15m (standard thermal/electrical/rack).
    /// Cached once per static descriptor instance for zero per-tick string allocations.
    /// </summary>
    public int EffectiveDefaultSampleIntervalTicks
    {
        get
        {
            int cached = _cachedEffectiveSampleIntervalTicks;
            if (cached > 0)
            {
                return cached;
            }

            int computed = ComputeEffectiveDefaultSampleIntervalTicks();
            _cachedEffectiveSampleIntervalTicks = computed;
            return computed;
        }
    }

    private int ComputeEffectiveDefaultSampleIntervalTicks()
    {
        if (DefaultSampleIntervalTicks > 1)
        {
            return DefaultSampleIntervalTicks;
        }

        if (Thresholds.Mode == SensorThresholdMode.DISCRETE_STATUS)
        {
            return 5;
        }

        string k = Key.ToUpperInvariant();
        if (k.Contains("OFFGAS", StringComparison.Ordinal)
            || k.Contains("SMOKE", StringComparison.Ordinal)
            || k.Contains("FIRE", StringComparison.Ordinal)
            || k.Contains("RPM", StringComparison.Ordinal)
            || k.Contains("SPD", StringComparison.Ordinal)
            || k.Contains("VIB", StringComparison.Ordinal)
            || k.Contains("FREQ", StringComparison.Ordinal)
            || k.Contains("POI-V", StringComparison.Ordinal)
            || k.Contains("SYNC", StringComparison.Ordinal)
            || k.Contains("BRK", StringComparison.Ordinal)
            || k.Contains("LOTO", StringComparison.Ordinal)
            || k.Contains("DOOR", StringComparison.Ordinal)
            || k.Contains("HATCH", StringComparison.Ordinal)
            || k.Contains("MOTION", StringComparison.Ordinal)
            || k.Contains("PIR", StringComparison.Ordinal)
            || k.Contains("PIDS", StringComparison.Ordinal)
            || k.Contains("SEIS", StringComparison.Ordinal)
            || k.Contains("RADAR", StringComparison.Ordinal)
            || k.Contains("GLASS", StringComparison.Ordinal)
            || k.Contains("IDS", StringComparison.Ordinal))
        {
            return 5;
        }

        if (k.Contains("CYCLES", StringComparison.Ordinal)
            || k.Contains("HRS", StringComparison.Ordinal)
            || k.Contains("SOH", StringComparison.Ordinal)
            || k.Contains("CELL-HLTH", StringComparison.Ordinal)
            || k.Contains("DENS", StringComparison.Ordinal)
            || k.Contains("BARO", StringComparison.Ordinal)
            || k.Contains("HUM", StringComparison.Ordinal)
            || k.Contains("RAIN", StringComparison.Ordinal)
            || k.Contains("AMB", StringComparison.Ordinal)
            || k.Contains("TEMP-AIR", StringComparison.Ordinal)
            || k.Contains("STRIKE", StringComparison.Ordinal)
            || k.Contains("CLV-", StringComparison.Ordinal))
        {
            return 30;
        }

        return IsCriticalControlSensor ? 5 : 15;
    }

    public int BaseLatencyMs { get; init; } = 100;
    public int JitterLatencyMs { get; init; } = 15;

    /// <summary>
    /// 1:1 physical OEM SCADA alerts bound to this sensor. Empty when the sensor intentionally
    /// carries no predefined OEM alert (e.g., <c>GEN-001-BATT-V</c>).
    /// </summary>
    public IReadOnlyList<SensorOemAlertSpec> OemAlerts { get; init; } = Array.Empty<SensorOemAlertSpec>();

    public SensorThresholdSpec EffectiveCatalogThresholds => CatalogThresholdsOverride ?? Thresholds;

    public IReadOnlyList<SensorOemAlertDefinition> BuildOemAlertDefinitions(string canonicalSensorId)
    {
        if (OemAlerts.Count == 0)
        {
            return Array.Empty<SensorOemAlertDefinition>();
        }

        var result = new SensorOemAlertDefinition[OemAlerts.Count];
        for (int i = 0; i < OemAlerts.Count; i++)
        {
            result[i] = OemAlerts[i].ToDefinition(canonicalSensorId);
        }
        return result;
    }
}

/// <summary>
/// Single-source declarative Tier-4 sensor descriptor unifying catalog instantiation,
/// 4-tier controller linkage, 1:1 OEM alerts, numeric telemetry extraction, formatting,
/// threshold evaluation, and dynamic installation gating with zero closures or boxing.
/// </summary>
public sealed class SensorDescriptor<TEntity, TContext> : SensorDescriptorBase
{
    /// <summary>Constant HostEntityId for singleton sensors; ignored when <see cref="ResolveHostEntityId"/> is set.</summary>
    public string HostEntityId { get; init; } = string.Empty;

    /// <summary>Constant ControllerModuleId for singleton sensors; ignored when <see cref="ResolveControllerModuleId"/> is set.</summary>
    public string ControllerModuleId { get; init; } = string.Empty;

    /// <summary>Constant DisplayName for singleton sensors; ignored when <see cref="ResolveDisplayName"/> is set.</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>Optional numeric format string (e.g. <c>"F1"</c>, <c>"N0"</c>); combined with <see cref="DisplayUnitSuffix"/> when <see cref="FormatValue"/> is null.</summary>
    public string NumericFormat { get; init; } = "F1";

    /// <summary>Optional display suffix appended after <see cref="NumericFormat"/> (e.g. <c>" °C"</c>, <c>"%"</c>).</summary>
    public string DisplayUnitSuffix { get; init; } = string.Empty;

    /// <summary>Static delegate resolving concrete SensorId (defaults to <see cref="SensorDescriptorBase.Key"/>).</summary>
    public Func<TEntity, TContext, string>? ResolveSensorId { get; init; }

    /// <summary>Static delegate resolving concrete Tier-2 HostEntityId (defaults to <see cref="HostEntityId"/>).</summary>
    public Func<TEntity, TContext, string>? ResolveHostEntityId { get; init; }

    /// <summary>Static delegate resolving concrete Tier-3 ControllerModuleId (defaults to <see cref="ControllerModuleId"/>).</summary>
    public Func<TEntity, TContext, string>? ResolveControllerModuleId { get; init; }

    /// <summary>Static delegate resolving concrete DisplayName (defaults to <see cref="DisplayName"/>).</summary>
    public Func<TEntity, TContext, string>? ResolveDisplayName { get; init; }

    /// <summary>Static delegate gating whether this sensor is physically installed for the entity/context (null = always installed).</summary>
    public Func<TEntity, TContext, bool>? IsInstalled { get; init; }

    /// <summary>Static delegate computing dynamic polling latency (baseMs, jitterMs) when it varies per instance (e.g. BESS racks).</summary>
    public Func<TEntity, TContext, (int BaseMs, int JitterMs)>? ResolveLatency { get; init; }

    /// <summary>Canonical static numeric value extractor.</summary>
    public required Func<TEntity, TContext, double> ReadValue { get; init; }

    /// <summary>Optional static value formatter overriding <see cref="NumericFormat"/> + <see cref="DisplayUnitSuffix"/>.</summary>
    public Func<TEntity, TContext, double, string>? FormatValue { get; init; }

    /// <summary>
    /// Optional static status evaluator for custom status labels, multi-condition faults, or discrete contacts.
    /// When null, status is derived automatically from <see cref="SensorDescriptorBase.Thresholds"/>.
    /// </summary>
    public Func<TEntity, TContext, double, SensorEvaluationResult>? EvaluateStatus { get; init; }

    public bool CheckInstalled(TEntity entity, TContext context) =>
        IsInstalled is null || IsInstalled(entity, context);

    public string GetSensorId(TEntity entity, TContext context) =>
        ResolveSensorId is not null ? ResolveSensorId(entity, context) : Key;

    public string GetHostEntityId(TEntity entity, TContext context) =>
        ResolveHostEntityId is not null ? ResolveHostEntityId(entity, context) : HostEntityId;

    public string GetControllerModuleId(TEntity entity, TContext context) =>
        ResolveControllerModuleId is not null ? ResolveControllerModuleId(entity, context) : ControllerModuleId;

    public string GetDisplayName(TEntity entity, TContext context) =>
        ResolveDisplayName is not null ? ResolveDisplayName(entity, context) : DisplayName;

    public (int BaseMs, int JitterMs) GetLatency(TEntity entity, TContext context) =>
        ResolveLatency is not null ? ResolveLatency(entity, context) : (BaseLatencyMs, JitterLatencyMs);

    public SensorEvaluationResult EvaluateReading(TEntity entity, TContext context, double numericValue)
    {
        if (EvaluateStatus is not null)
        {
            return EvaluateStatus(entity, context, numericValue);
        }

        var severity = Thresholds.Evaluate(numericValue);
        return new SensorEvaluationResult(severity, FormatDefaultStatusLabel(severity));
    }

    public string FormatReading(TEntity entity, TContext context, double numericValue, in SensorEvaluationResult eval)
    {
        if (eval.ValueDisplayOverride is not null)
        {
            return eval.ValueDisplayOverride;
        }

        if (FormatValue is not null)
        {
            return FormatValue(entity, context, numericValue);
        }

        return string.Concat(numericValue.ToString(NumericFormat, CultureInfo.CurrentCulture), DisplayUnitSuffix);
    }

    /// <summary>
    /// Creates the canonical initial <see cref="SensorHealthRecord"/> for catalog population and legacy save backfill.
    /// </summary>
    public SensorHealthRecord CreateHealthRecord(TEntity entity, TContext context, int startDay = 1)
    {
        var catThresholds = EffectiveCatalogThresholds;
        return new SensorHealthRecord(
            SensorId: GetSensorId(entity, context),
            HostEntityId: GetHostEntityId(entity, context),
            Category: Category,
            DisplayName: GetDisplayName(entity, context),
            HealthPct: DefaultHealthPct,
            ExpectedLifespanDays: ExpectedLifespanDays,
            LastServicedDay: startDay,
            IsCriticalControlSensor: IsCriticalControlSensor,
            HighMechanicalStrain: HighMechanicalStrain,
            Unit: Unit,
            WarningThreshold: catThresholds.WarningThreshold,
            CriticalThreshold: catThresholds.CriticalThreshold,
            ThresholdIsLowerBound: catThresholds.IsLowerBound,
            StrainDescription: StrainDescription,
            RecommendedServiceIntervalDays: RecommendedServiceIntervalDays,
            ComponentKey: ComponentKey,
            ControllerModuleId: GetControllerModuleId(entity, context),
            InstalledDay: startDay,
            LastServiceType: SensorServiceType.FACTORY_INSTALL,
            LastServiceAction: SensorServiceAction.NONE);
    }

    public static string FormatDefaultStatusLabel(SensorThresholdSeverity severity) => severity switch
    {
        SensorThresholdSeverity.ONLINE => "ONLINE",
        SensorThresholdSeverity.WARNING => "WARNING",
        SensorThresholdSeverity.CRITICAL => "CRITICAL",
        SensorThresholdSeverity.COMMS_LOSS => "COMMS_LOSS",
        _ => "ONLINE"
    };
}
