using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.SnapshotProjector;

public static partial class ScadaSensorStatusBuilder
{
    public static IReadOnlyDictionary<string, SensorHealthRecord> BuildHealthMapFast(
        IReadOnlyList<SensorHealthRecord>? existing)
    {
        if (existing is not { Count: > 0 })
        {
            return EmptySensorHealthMap;
        }

        var map = new Dictionary<string, SensorHealthRecord>(existing.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < existing.Count; i++)
        {
            var rec = existing[i];
            if (!string.IsNullOrWhiteSpace(rec.SensorId))
            {
                map[rec.SensorId] = rec;
            }
        }
        return map;
    }

    private static readonly IReadOnlyDictionary<string, SensorHealthRecord> EmptySensorHealthMap =
        new Dictionary<string, SensorHealthRecord>(0, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Zero-allocation, zero-LINQ, zero-boxing generic evaluator that projects a pre-allocated table
    /// of <see cref="SensorDescriptor{TEntity, TContext}"/> entries into <see cref="ScadaSensorStatusItem"/>
    /// records with single-pass persistent health overlay and Tier-3 controller <c>COMMS_LOSS</c> cascading.
    /// </summary>
    public static void EvaluateDescriptors<TEntity, TContext>(
        List<ScadaSensorStatusItem> destination,
        SensorDescriptor<TEntity, TContext>[] descriptors,
        TEntity entity,
        TContext context,
        long tick,
        IReadOnlyDictionary<string, SensorHealthRecord> healthMap,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap,
        DrivetrainArchetype turbineArchetype = DrivetrainArchetype.GEARED_DFIG,
        int defaultLastServicedDay = 1)
    {
        for (int i = 0; i < descriptors.Length; i++)
        {
            var descriptor = descriptors[i];
            if (!descriptor.CheckInstalled(entity, context))
            {
                continue;
            }

            string sensorId = descriptor.GetSensorId(entity, context);
            string hostEntityId = descriptor.GetHostEntityId(entity, context);
            string displayName = descriptor.GetDisplayName(entity, context);
            double numericValue = descriptor.ReadValue(entity, context);
            var eval = descriptor.EvaluateReading(entity, context, numericValue);
            string valueDisplay = descriptor.FormatReading(entity, context, numericValue, in eval);
            var (baseMs, jitterMs) = descriptor.GetLatency(entity, context);

            destination.Add(MakeSensorFromDescriptor(
                descriptor: descriptor,
                sensorId: sensorId,
                displayName: displayName,
                hostEntityId: hostEntityId,
                controllerModuleId: descriptor.GetControllerModuleId(entity, context),
                level: MapThresholdSeverity(eval.Severity),
                statusLabel: eval.StatusLabel,
                baseMs: baseMs,
                jitterMs: jitterMs,
                tick: tick,
                numericVal: numericValue,
                valDisplay: valueDisplay,
                healthMap: healthMap,
                systemHealthMap: systemHealthMap,
                forceTimeout: eval.ForceTimeout,
                archetype: turbineArchetype,
                defaultLastServicedDay: defaultLastServicedDay));
        }
    }

    public static ScadaSensorHealthLevel MapThresholdSeverity(SensorThresholdSeverity severity) => severity switch
    {
        SensorThresholdSeverity.ONLINE => ScadaSensorHealthLevel.ONLINE,
        SensorThresholdSeverity.WARNING => ScadaSensorHealthLevel.WARNING,
        SensorThresholdSeverity.CRITICAL => ScadaSensorHealthLevel.CRITICAL,
        SensorThresholdSeverity.COMMS_LOSS => ScadaSensorHealthLevel.COMMS_LOSS,
        _ => ScadaSensorHealthLevel.ONLINE
    };

    private static ScadaSensorStatusItem MakeSensorFromDescriptor(
        SensorDescriptorBase descriptor,
        string sensorId,
        string displayName,
        string hostEntityId,
        string controllerModuleId,
        ScadaSensorHealthLevel level,
        string statusLabel,
        int baseMs,
        int jitterMs,
        long tick,
        double numericVal,
        string valDisplay,
        IReadOnlyDictionary<string, SensorHealthRecord> healthMap,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap,
        bool forceTimeout,
        DrivetrainArchetype archetype,
        int defaultLastServicedDay)
    {
        healthMap.TryGetValue(sensorId, out var hr);

        var catThresholds = descriptor.EffectiveCatalogThresholds;
        double healthPct = hr?.HealthPct ?? descriptor.DefaultHealthPct;
        int lifespanDays = hr?.ExpectedLifespanDays ?? descriptor.ExpectedLifespanDays;
        int lastServicedDay = hr?.LastServicedDay ?? defaultLastServicedDay;
        bool softGlitch = hr?.SoftGlitchActive ?? false;
        bool hardFault = hr?.HardwareFaultActive ?? false;
        int rebootRem = hr?.RebootTicksRemaining ?? 0;
        bool isCritical = hr?.IsCriticalControlSensor ?? descriptor.IsCriticalControlSensor;
        bool highStrain = hr?.HighMechanicalStrain ?? descriptor.HighMechanicalStrain;
        string strainDesc = hr?.StrainDescription ?? descriptor.StrainDescription;
        string unit = !string.IsNullOrEmpty(hr?.Unit) ? hr.Unit : descriptor.Unit;
        double warnT = hr is not null ? hr.WarningThreshold : catThresholds.WarningThreshold;
        double critT = hr is not null ? hr.CriticalThreshold : catThresholds.CriticalThreshold;
        bool lowerBound = hr is not null ? hr.ThresholdIsLowerBound : catThresholds.IsLowerBound;
        int recommendedIntervalDays = hr?.RecommendedServiceIntervalDays ?? descriptor.RecommendedServiceIntervalDays;
        string locationDisplay = ResolveLocationDisplay(hostEntityId);
        string resolvedComponentKey = !string.IsNullOrWhiteSpace(descriptor.ComponentKey)
            ? descriptor.ComponentKey
            : (hr?.ComponentKey ?? string.Empty);
        string componentDisplay = SensorCatalog.ResolveComponentDisplay(resolvedComponentKey);
        string resolvedControllerId = !string.IsNullOrWhiteSpace(hr?.ControllerModuleId)
            ? hr.ControllerModuleId
            : controllerModuleId;
        var controllerDef = ControllerModuleCatalog.ResolveByModuleId(resolvedControllerId, archetype);
        string controllerDisplayName = controllerDef?.DisplayName
            ?? (string.IsNullOrWhiteSpace(resolvedControllerId) ? "SCADA Controller" : resolvedControllerId);
        SupervisionHealthState controllerHealth = ResolveControllerHealth(systemHealthMap, controllerDef, resolvedControllerId);
        bool controllerDown = controllerHealth is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;

        // Exact precedence parity with MakeSensor + ApplyLiveControllerMetadata:
        // 1. Rebooting -> 2. Hardware Fault -> 3. Tier-3 Controller COMMS_LOSS/WATCHDOG_FAULT -> 4. Soft Glitch -> 5. Degraded Health
        bool timedOut = forceTimeout;
        if (rebootRem > 0)
        {
            level = ScadaSensorHealthLevel.WARNING;
            statusLabel = "REBOOTING";
            timedOut = true;
            valDisplay = $"Rebooting ({rebootRem} min left)...";
        }
        else if (hardFault || healthPct <= 0.0)
        {
            level = ScadaSensorHealthLevel.CRITICAL;
            statusLabel = "HW FAULT";
            timedOut = true;
            valDisplay = "NO SIGNAL (Hardware Failure)";
        }
        else if (controllerDown)
        {
            level = ScadaSensorHealthLevel.COMMS_LOSS;
            statusLabel = "COMMS LOSS";
            timedOut = true;
            valDisplay = $"COMMS LOSS ({controllerDisplayName} {controllerHealth})";
        }
        else if (softGlitch)
        {
            level = ScadaSensorHealthLevel.COMMS_LOSS;
            statusLabel = "TIMEOUT";
            timedOut = true;
            valDisplay = "COMMS TIMEOUT";
        }
        else if (healthPct <= SensorCatalog.DegradedHealthWarningPct && level == ScadaSensorHealthLevel.ONLINE)
        {
            level = ScadaSensorHealthLevel.WARNING;
            statusLabel = "DEGRADED";
        }

        int latencyMs;
        string latencyDisplay;
        if (timedOut)
        {
            latencyMs = 0;
            latencyDisplay = rebootRem > 0 ? "REBOOT" : "TIMEOUT";
        }
        else
        {
            uint h = 2166136261u;
            for (int cIdx = 0; cIdx < sensorId.Length; cIdx++)
            {
                h = (h ^ sensorId[cIdx]) * 16777619u;
            }
            h = (h ^ (uint)(tick & 0xFFFFFFFF)) * 16777619u;
            int offset = (int)(h % (uint)((jitterMs * 2) + 1)) - jitterMs;
            latencyMs = Math.Max(8, baseMs + offset);
            latencyDisplay = latencyMs >= 1000
                ? $"{latencyMs / 1000.0:F1} s"
                : $"{latencyMs} ms";
        }

        return new ScadaSensorStatusItem(
            SensorId: sensorId,
            Category: descriptor.Category,
            SensorName: displayName,
            HealthLevel: level,
            StatusLabel: statusLabel,
            LatencyMs: latencyMs,
            LatencyDisplay: latencyDisplay,
            HostEntityId: hostEntityId,
            OwnerEngine: descriptor.OwnerEngine,
            HealthPct: healthPct,
            ExpectedLifespanDays: lifespanDays,
            LastServicedDay: lastServicedDay,
            SoftGlitchActive: softGlitch,
            HardwareFaultActive: hardFault,
            RebootTicksRemaining: rebootRem,
            IsCriticalControlSensor: isCritical,
            HighMechanicalStrain: highStrain,
            StrainDescription: strainDesc,
            CurrentNumericValue: numericVal,
            CurrentValueDisplay: valDisplay,
            Unit: unit,
            WarningThreshold: warnT,
            CriticalThreshold: critT,
            ThresholdIsLowerBound: lowerBound,
            RecommendedServiceIntervalDays: recommendedIntervalDays,
            LocationDisplay: locationDisplay,
            ComponentKey: resolvedComponentKey,
            ComponentDisplay: componentDisplay,
            ControllerModuleId: resolvedControllerId,
            ControllerDisplayName: controllerDisplayName,
            ControllerHealthState: controllerHealth);
    }
}
