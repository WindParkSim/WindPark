using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.Session;

/// <summary>
/// Thread-safe store and evaluator for operator-defined custom SCADA sensor alarms (USR-1, USR-2, ...).
/// Evaluates enabled threshold rules against ScadaSensorStatusBuilder readings with hysteresis latching
/// so active excursions raise a single clean SCADA alert until the reading returns within normal bounds.
/// </summary>
public sealed class UserSensorAlarmStore
{
    private readonly object _lock = new();
    private readonly List<UserSensorAlarmRule> _rules = new();
    private int _nextRuleSequence = 1;

    public IReadOnlyList<UserSensorAlarmRule> GetRules(string? sensorId = null)
    {
        string? canonical = string.IsNullOrWhiteSpace(sensorId)
            ? null
            : ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);

        lock (_lock)
        {
            return canonical is null
                ? _rules.ToList()
                : _rules.Where(r => string.Equals(r.SensorId, canonical, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    public UserSensorAlarmRule AddRule(
        string sensorId,
        SensorAlarmComparisonOp comparisonOp,
        double thresholdValue,
        AlarmSeverity severity,
        string? customLabel)
    {
        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId.Trim());
        AlarmSeverity normalizedSeverity = severity is AlarmSeverity.INFO or AlarmSeverity.WARNING or AlarmSeverity.CRITICAL
            ? severity
            : AlarmSeverity.WARNING;

        lock (_lock)
        {
            int seq = _nextRuleSequence++;
            var rule = new UserSensorAlarmRule(
                RuleId: $"usr-rule-{seq}",
                AlarmCode: $"USR-{seq}",
                SensorId: canonical,
                ComparisonOp: comparisonOp,
                ThresholdValue: Math.Round(thresholdValue, 3),
                Severity: normalizedSeverity,
                Enabled: true,
                CustomLabel: (customLabel ?? string.Empty).Trim(),
                IsTriggered: false);
            _rules.Add(rule);
            return rule;
        }
    }

    public bool UpdateRule(
        string ruleId,
        SensorAlarmComparisonOp comparisonOp,
        double thresholdValue,
        AlarmSeverity severity,
        string? customLabel,
        bool enabled)
    {
        AlarmSeverity normalizedSeverity = severity is AlarmSeverity.INFO or AlarmSeverity.WARNING or AlarmSeverity.CRITICAL
            ? severity
            : AlarmSeverity.WARNING;

        lock (_lock)
        {
            int idx = _rules.FindIndex(r => string.Equals(r.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;

            var existing = _rules[idx];
            _rules[idx] = existing with
            {
                ComparisonOp = comparisonOp,
                ThresholdValue = Math.Round(thresholdValue, 3),
                Severity = normalizedSeverity,
                CustomLabel = (customLabel ?? string.Empty).Trim(),
                Enabled = enabled,
                // Reset latch on threshold/enabled edit so updated thresholds evaluate cleanly.
                IsTriggered = false
            };
            return true;
        }
    }

    public bool DeleteRule(string ruleId)
    {
        lock (_lock)
        {
            return _rules.RemoveAll(r => string.Equals(r.RuleId, ruleId, StringComparison.OrdinalIgnoreCase)) > 0;
        }
    }

    /// <summary>
    /// Copies an existing user alarm rule onto each target sensor that does not already have an
    /// identical rule (same ComparisonOp, ThresholdValue, and Severity), preserving Enabled and CustomLabel.
    /// </summary>
    public (int CopiedCount, int SkippedExistingCount, UserSensorAlarmRule? SourceRule) CopyRuleToSensors(
        string ruleId,
        IEnumerable<string> targetSensorIds)
    {
        lock (_lock)
        {
            var source = _rules.FirstOrDefault(r => string.Equals(r.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
            if (source is null)
            {
                return (0, 0, null);
            }

            int copied = 0;
            int skipped = 0;
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source.SensorId };

            foreach (string rawTarget in targetSensorIds)
            {
                if (string.IsNullOrWhiteSpace(rawTarget)) continue;
                string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(rawTarget.Trim());
                if (!seenTargets.Add(canonical)) continue;

                bool alreadyExists = _rules.Any(r =>
                    string.Equals(r.SensorId, canonical, StringComparison.OrdinalIgnoreCase)
                    && r.ComparisonOp == source.ComparisonOp
                    && Math.Abs(r.ThresholdValue - source.ThresholdValue) < 0.0005
                    && r.Severity == source.Severity);
                if (alreadyExists)
                {
                    skipped++;
                    continue;
                }

                int seq = _nextRuleSequence++;
                _rules.Add(new UserSensorAlarmRule(
                    RuleId: $"usr-rule-{seq}",
                    AlarmCode: $"USR-{seq}",
                    SensorId: canonical,
                    ComparisonOp: source.ComparisonOp,
                    ThresholdValue: source.ThresholdValue,
                    Severity: source.Severity,
                    Enabled: source.Enabled,
                    CustomLabel: source.CustomLabel,
                    IsTriggered: false));
                copied++;
            }

            return (copied, skipped, source);
        }
    }

    /// <summary>
    /// Builds a preview of copying an existing user alarm rule onto each target sensor without mutating state.
    /// </summary>
    public (UserSensorAlarmRule? SourceRule, IReadOnlyList<(string SensorId, bool AlreadyExists)> Targets) PreviewCopyRuleToSensors(
        string ruleId,
        IEnumerable<string> targetSensorIds)
    {
        lock (_lock)
        {
            var source = _rules.FirstOrDefault(r => string.Equals(r.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
            if (source is null)
            {
                return (null, Array.Empty<(string, bool)>());
            }

            var list = new List<(string SensorId, bool AlreadyExists)>();
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source.SensorId };

            foreach (string rawTarget in targetSensorIds)
            {
                if (string.IsNullOrWhiteSpace(rawTarget)) continue;
                string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(rawTarget.Trim());
                if (!seenTargets.Add(canonical)) continue;

                bool alreadyExists = _rules.Any(r =>
                    string.Equals(r.SensorId, canonical, StringComparison.OrdinalIgnoreCase)
                    && r.ComparisonOp == source.ComparisonOp
                    && Math.Abs(r.ThresholdValue - source.ThresholdValue) < 0.0005
                    && r.Severity == source.Severity);
                list.Add((canonical, alreadyExists));
            }

            return (source, list);
        }
    }

    public (int NextSequence, IReadOnlyList<UserSensorAlarmRule> Rules) ExportState()
    {
        lock (_lock)
        {
            return (_nextRuleSequence, _rules.ToList());
        }
    }

    public void RestoreState(int nextSequence, IEnumerable<UserSensorAlarmRule>? rules)
    {
        lock (_lock)
        {
            _rules.Clear();
            int maxSeq = 0;
            if (rules is not null)
            {
                foreach (var rule in rules)
                {
                    _rules.Add(rule);
                    if (rule.AlarmCode.StartsWith("USR-", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(rule.AlarmCode[4..], out int parsed)
                        && parsed > maxSeq)
                    {
                        maxSeq = parsed;
                    }
                }
            }
            _nextRuleSequence = Math.Max(Math.Max(1, nextSequence), maxSeq + 1);
        }
    }

    /// <summary>
    /// Evaluates all enabled custom rules against live sensor readings and returns newly triggered PLAYER_SCADA events.
    /// </summary>
    public IReadOnlyList<EventEnvelope> Evaluate(ScadaSnapshot snapshot)
    {
        List<EventEnvelope>? triggered = null;

        lock (_lock)
        {
            if (_rules.Count == 0)
            {
                return Array.Empty<EventEnvelope>();
            }

            Dictionary<string, ScadaSensorStatusItem?>? evaluatedCache = null;
            IReadOnlyDictionary<string, SupervisionHealthState>? sharedSystemHealthMap = null;
            Dictionary<string, TurbineUnitState>? sharedTurbinesById = null;

            for (int i = 0; i < _rules.Count; i++)
            {
                var rule = _rules[i];
                if (!rule.Enabled)
                {
                    if (rule.IsTriggered)
                    {
                        _rules[i] = rule with { IsTriggered = false };
                    }
                    continue;
                }

                evaluatedCache ??= new Dictionary<string, ScadaSensorStatusItem?>(StringComparer.OrdinalIgnoreCase);
                if (!evaluatedCache.TryGetValue(rule.SensorId, out var sensor))
                {
                    ScadaSensorStatusBuilder.TryBuildSingleSensorShared(
                        snapshot,
                        rule.SensorId,
                        ref sharedSystemHealthMap,
                        ref sharedTurbinesById,
                        out sensor);
                    evaluatedCache[rule.SensorId] = sensor;
                }
                if (sensor is null)
                {
                    continue;
                }

                // Do not evaluate threshold crossings while sensor telemetry is offline/faulted/rebooting.
                if (sensor.RebootTicksRemaining > 0 || sensor.HardwareFaultActive || sensor.SoftGlitchActive || sensor.HealthLevel == ScadaSensorHealthLevel.COMMS_LOSS)
                {
                    continue;
                }

                double val = sensor.CurrentNumericValue;
                bool conditionMet = rule.ComparisonOp == SensorAlarmComparisonOp.GREATER_OR_EQUAL
                    ? val >= rule.ThresholdValue
                    : val <= rule.ThresholdValue;

                if (conditionMet && !rule.IsTriggered)
                {
                    _rules[i] = rule with { IsTriggered = true };
                    string opText = rule.ComparisonOp == SensorAlarmComparisonOp.GREATER_OR_EQUAL ? ">=" : "<=";
                    string cmpTermKey = rule.ComparisonOp == SensorAlarmComparisonOp.GREATER_OR_EQUAL ? "cmp.gte" : "cmp.lte";
                    string unitSuffix = string.IsNullOrWhiteSpace(sensor.Unit) ? string.Empty : $" {sensor.Unit}";
                    string readingText = $"{val:F1}{unitSuffix}";
                    string thresholdText = $"{rule.ThresholdValue:F1}{unitSuffix}";
                    string labelPart = string.IsNullOrWhiteSpace(rule.CustomLabel) ? string.Empty : $" ({rule.CustomLabel})";

                    triggered ??= new List<EventEnvelope>();
                    triggered.Add(ScadaEventEmitter.SensorOemPlantSite.EmitAltUsrThresholdTriggered(
                        sourceEngine: sensor.OwnerEngine,
                        eventId: $"usr-alm-{rule.RuleId}-t{snapshot.Tick}",
                        tick: snapshot.Tick,
                        targetEntityId: sensor.HostEntityId,
                        sensorId: sensor.SensorId,
                        sensorName: sensor.SensorName,
                        readingDisplay: readingText,
                        comparisonKey: cmpTermKey,
                        thresholdDisplay: thresholdText,
                        ruleLabelSuffix: labelPart,
                        severity: rule.Severity,
                        alarmCodeOverride: rule.AlarmCode,
                        controllerModuleId: sensor.ControllerModuleId,
                        readingValue: val,
                        conditionKey: $"usr:{rule.RuleId}",
                        metadata: new Dictionary<string, string>
                        {
                            ["sensorId"] = sensor.SensorId,
                            ["controllerModuleId"] = sensor.ControllerModuleId,
                            ["readingDisplay"] = $"{readingText} ({opText} {thresholdText})",
                            ["sensorSource"] = $"User Custom SCADA Rule ({rule.AlarmCode})",
                            ["ruleId"] = rule.RuleId
                        }));
                }
                else if (!conditionMet && rule.IsTriggered)
                {
                    // Hysteresis release once reading moves cleanly past threshold by at least 2% (or 0.2 units).
                    double margin = Math.Max(0.2, Math.Abs(rule.ThresholdValue) * 0.02);
                    bool released = rule.ComparisonOp == SensorAlarmComparisonOp.GREATER_OR_EQUAL
                        ? val < rule.ThresholdValue - margin
                        : val > rule.ThresholdValue + margin;
                    if (released)
                    {
                        _rules[i] = rule with { IsTriggered = false };
                    }
                }
            }
        }

        return triggered ?? (IReadOnlyList<EventEnvelope>)Array.Empty<EventEnvelope>();
    }
}
