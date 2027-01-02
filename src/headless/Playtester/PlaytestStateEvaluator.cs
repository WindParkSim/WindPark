using System.Globalization;
using System.Text.Json;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Headless.Playtester;

/// <summary>
/// Explicit, AOT-safe (zero reflection) state-path evaluator for declarative playtest procedures.
/// Reads strictly from the player-safe <see cref="ScadaSnapshot"/> projection so assertions
/// obey the Chaos Visibility Firewall.
/// </summary>
public static class PlaytestStateEvaluator
{
    private static readonly string[] ForbiddenSnapshotTokens =
    [
        "chaosInternal",
        "domainInternal",
        "trueRootCause",
        "pacingBudget",
        "causalGraphId",
        "publicSentimentScore",
        "eventTrackers",
        "wrenchHistory",
        "scenarioTrackers"
    ];

    public static bool TryResolvePath(
        ScadaSnapshot snapshot,
        string path,
        out object? value,
        out string error)
    {
        value = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Empty state path.";
            return false;
        }

        string normalized = path.Trim();
        if (normalized.StartsWith("turbine[", StringComparison.OrdinalIgnoreCase))
        {
            return TryResolveTurbinePath(snapshot, normalized, out value, out error);
        }

        var plant = snapshot.PlantBessGrid;
        var work = snapshot.WorkEmergency;
        var weather = snapshot.WeatherSite;

        switch (normalized.ToLowerInvariant())
        {
            case "tick":
                value = snapshot.Tick;
                return true;
            case "plant.activealarmcount":
                value = snapshot.PlantKpis.ActiveAlarmCount;
                return true;
            case "plant.totaloutputmw":
                value = snapshot.PlantKpis.TotalOutputMw;
                return true;
            case "plant.cashbalanceusd":
                value = plant.CashBalanceUsd;
                return true;
            case "bess.hvacfaulted":
                value = plant.BessHvacFaulted;
                return true;
            case "bess.racktempc":
                value = plant.BessRackTempC;
                return true;
            case "bess.pcsmode":
                value = plant.BessPcsMode.ToString();
                return true;
            case "bess.socpct":
                value = plant.BessSocPct;
                return true;
            case "bess.firedamageactive":
                value = plant.BessFireDamageActive;
                return true;
            case "substation.utilityblackoutactive":
                value = plant.UtilityBlackoutActive;
                return true;
            case "substation.auxbussource":
                value = plant.AuxBusSource.ToString();
                return true;
            case "substation.substationtier":
                value = plant.SubstationTier;
                return true;
            case "substation.poibreakerclosed":
                var sub = plant.ElectricalAssets?.FirstOrDefault(a =>
                    string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                value = sub?.BreakerClosed ?? false;
                return true;
            case "substation.bessbreakerclosed":
                var bessAsset = plant.ElectricalAssets?.FirstOrDefault(a =>
                    string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
                value = bessAsset?.BreakerClosed ?? false;
                return true;
            case "substation.besslotolocked":
                var bessLoto = plant.ElectricalAssets?.FirstOrDefault(a =>
                    string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
                value = bessLoto?.LotoLocked ?? false;
                return true;
            case "work.activeworkordercount":
                value = work.ActiveWorkOrderCount;
                return true;
            case "work.completedworkordercount":
                value = work.WorkOrders?.Count(w => w.Status == WorkOrderStatus.COMPLETED) ?? 0;
                return true;
            case "work.haspendingfine":
                value = work.PendingAuthorityFine is not null;
                return true;
            case "work.falseemergencydispatchdays":
                value = work.FalseEmergencyDispatchDays?.Count ?? 0;
                return true;
            case "controllers.totalcount":
                value = snapshot.SystemHealth.Count;
                return true;
            case "controllers.onlinecount":
                value = snapshot.SystemHealth.Count(c => c.HealthState == SupervisionHealthState.ONLINE);
                return true;
            case "controllers.faultedcount":
                value = snapshot.SystemHealth.Count(c => c.HealthState != SupervisionHealthState.ONLINE);
                return true;
            case "weather.windspeedmps":
                value = weather.FreeStreamWindSpeedMps;
                return true;
            case "weather.winddirectiondeg":
                value = weather.WindDirectionDeg;
                return true;
            case "weather.ambienttempc":
                value = weather.AmbientTempC;
                return true;
            default:
                error = $"Unknown state path '{path}'.";
                return false;
        }
    }

    private static bool TryResolveTurbinePath(
        ScadaSnapshot snapshot,
        string path,
        out object? value,
        out string error)
    {
        value = null;
        error = string.Empty;

        int closeBracket = path.IndexOf(']');
        if (closeBracket <= 8 || closeBracket + 2 > path.Length || path[closeBracket + 1] != '.')
        {
            error = $"Invalid turbine path syntax '{path}'. Expected turbine[<index>].<field>.";
            return false;
        }

        string indexStr = path[8..closeBracket];
        if (!int.TryParse(indexStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
        {
            error = $"Invalid turbine index '{indexStr}' in '{path}'.";
            return false;
        }

        if (index < 0 || index >= snapshot.TurbineFleet.Turbines.Count)
        {
            error = $"Turbine index {index} out of range (fleet size {snapshot.TurbineFleet.Turbines.Count}).";
            return false;
        }

        var unit = snapshot.TurbineFleet.Turbines[index];
        string field = path[(closeBracket + 2)..].ToLowerInvariant();
        switch (field)
        {
            case "operationalstate":
                value = unit.OperationalState.ToString();
                return true;
            case "breakerclosed":
                value = unit.BreakerClosed;
                return true;
            case "lotolocked":
                value = unit.LotoLocked;
                return true;
            case "yawbrakedragactive":
                value = unit.YawBrakeDragActive;
                return true;
            case "yawmotorfailed":
                value = unit.YawMotorFailed;
                return true;
            case "activepowermw":
                value = unit.ActivePowerMw;
                return true;
            case "plcheartbeatok":
                value = unit.PlcHeartbeatOk;
                return true;
            case "commslosssensorcount":
            {
                var offlineControllers = snapshot.SystemHealth
                    .Where(c => c.HealthState != SupervisionHealthState.ONLINE)
                    .Select(c => c.ModuleId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                value = !unit.PlcHeartbeatOk
                    ? (unit.Sensors?.Count ?? 0)
                    : (unit.Sensors?.Count(s => offlineControllers.Contains(s.ControllerModuleId)) ?? 0);
                return true;
            }
            case "nacelletempc":
                value = unit.SafeTelemetry.NacelleAmbientTempC;
                return true;
            case "yawangledeg":
                value = unit.SafeTelemetry.YawAngleDeg;
                return true;
            case "holdingbrakeengaged":
                value = unit.SafeTelemetry.HoldingBrakeEngaged;
                return true;
            case "transitionphase":
                value = unit.TransitionPhase.ToString();
                return true;
            default:
                error = $"Unknown turbine field '{field}' in '{path}'.";
                return false;
        }
    }

    public static PlaytestAssertionResult EvaluateAssertion(
        ScadaSnapshot snapshot,
        IReadOnlySet<string> alarmsSeen,
        PlaytestStep step)
    {
        string op = (step.Op ?? string.Empty).Trim().ToUpperInvariant();
        string desc = !string.IsNullOrWhiteSpace(step.Message)
            ? step.Message!
            : $"{op} {step.Path ?? step.AlarmCode ?? string.Empty}".Trim();

        var activeInbox = snapshot.SafeActiveAlerts.Concat(snapshot.SafeActiveMessages);
        switch (op)
        {
            case "ALARM_ACTIVE":
            {
                string code = step.AlarmCode ?? ExtractString(step.Value);
                bool active = activeInbox.Any(a => string.Equals(a.AlarmCode, code, StringComparison.OrdinalIgnoreCase));
                return new PlaytestAssertionResult(active, desc, $"Active alarm '{code}'", active ? "Active" : "Not active");
            }
            case "ALARM_NOT_ACTIVE":
            {
                string code = step.AlarmCode ?? ExtractString(step.Value);
                bool active = activeInbox.Any(a => string.Equals(a.AlarmCode, code, StringComparison.OrdinalIgnoreCase));
                return new PlaytestAssertionResult(!active, desc, $"Alarm '{code}' inactive", active ? "Active" : "Inactive");
            }
            case "ALARM_SEEN":
            {
                string code = step.AlarmCode ?? ExtractString(step.Value);
                bool seen = alarmsSeen.Contains(code);
                return new PlaytestAssertionResult(seen, desc, $"Alarm '{code}' seen", seen ? "Seen" : "Never seen");
            }
            case "ALARM_NOT_SEEN":
            {
                string code = step.AlarmCode ?? ExtractString(step.Value);
                bool seen = alarmsSeen.Contains(code);
                return new PlaytestAssertionResult(!seen, desc, $"Alarm '{code}' never seen", seen ? "Seen" : "Never seen");
            }
            case "ALARM_COUNT_GTE":
            {
                double threshold = ExtractNumber(step.Value);
                int count = string.IsNullOrWhiteSpace(step.AlarmCode)
                    ? snapshot.SafeActiveAlerts.Count
                    : activeInbox.Count(a => string.Equals(a.AlarmCode, step.AlarmCode, StringComparison.OrdinalIgnoreCase));
                return new PlaytestAssertionResult(count >= threshold, desc, $">= {threshold}", count.ToString(CultureInfo.InvariantCulture));
            }
            case "ALARM_COUNT_EQ":
            {
                double threshold = ExtractNumber(step.Value);
                int count = string.IsNullOrWhiteSpace(step.AlarmCode)
                    ? snapshot.SafeActiveAlerts.Count
                    : activeInbox.Count(a => string.Equals(a.AlarmCode, step.AlarmCode, StringComparison.OrdinalIgnoreCase));
                return new PlaytestAssertionResult(Math.Abs(count - threshold) < 1e-6, desc, $"== {threshold}", count.ToString(CultureInfo.InvariantCulture));
            }
        }

        if (!TryResolvePath(snapshot, step.Path ?? string.Empty, out object? actual, out string err))
        {
            return new PlaytestAssertionResult(false, desc, FormatJsonElement(step.Value), $"ERROR: {err}");
        }

        string actualStr = FormatValue(actual);
        string expectedStr = FormatJsonElement(step.Value);

        bool passed = op switch
        {
            "EQ" => AreEqual(actual, step.Value),
            "NEQ" => !AreEqual(actual, step.Value),
            "GT" => TryCompareNumbers(actual, step.Value, out int cmpGt) && cmpGt > 0,
            "GTE" => TryCompareNumbers(actual, step.Value, out int cmpGte) && cmpGte >= 0,
            "LT" => TryCompareNumbers(actual, step.Value, out int cmpLt) && cmpLt < 0,
            "LTE" => TryCompareNumbers(actual, step.Value, out int cmpLte) && cmpLte <= 0,
            "CONTAINS" => actualStr.Contains(ExtractString(step.Value), StringComparison.OrdinalIgnoreCase),
            _ => false
        };

        return new PlaytestAssertionResult(passed, desc, $"{op} {expectedStr}", actualStr);
    }

    public static bool CheckChaosFirewall(ScadaSnapshot snapshot, out string violation)
    {
        string json = JsonSerializer.Serialize(snapshot);
        foreach (string token in ForbiddenSnapshotTokens)
        {
            if (json.Contains(token, StringComparison.Ordinal))
            {
                violation = $"Forbidden Chaos/internal token '{token}' leaked into ScadaSnapshot at tick {snapshot.Tick}.";
                return false;
            }
        }

        violation = string.Empty;
        return true;
    }

    public static bool CheckNoNaNOrInfinity(ScadaSnapshot snapshot, out string violation)
    {
        if (!double.IsFinite(snapshot.PlantKpis.TotalOutputMw)
            || !double.IsFinite(snapshot.PlantBessGrid.CashBalanceUsd)
            || !double.IsFinite(snapshot.PlantBessGrid.BessRackTempC)
            || !double.IsFinite(snapshot.PlantBessGrid.BessSocPct)
            || !double.IsFinite(snapshot.WeatherSite.FreeStreamWindSpeedMps)
            || !double.IsFinite(snapshot.WeatherSite.AmbientTempC))
        {
            violation = $"Non-finite KPI/telemetry detected at tick {snapshot.Tick}.";
            return false;
        }

        foreach (var unit in snapshot.TurbineFleet.Turbines)
        {
            if (!double.IsFinite(unit.ActivePowerMw)
                || !double.IsFinite(unit.SafeTelemetry.NacelleAmbientTempC)
                || !double.IsFinite(unit.SafeTelemetry.YawAngleDeg))
            {
                violation = $"Non-finite turbine telemetry on {unit.TurbineId} at tick {snapshot.Tick}.";
                return false;
            }
        }

        violation = string.Empty;
        return true;
    }

    private static bool AreEqual(object? actual, JsonElement? expected)
    {
        if (expected is null || expected.Value.ValueKind == JsonValueKind.Null)
        {
            return actual is null;
        }

        var exp = expected.Value;
        if (actual is bool b && exp.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return b == exp.GetBoolean();
        }

        if (exp.ValueKind == JsonValueKind.Number && TryToDouble(actual, out double aNum))
        {
            return Math.Abs(aNum - exp.GetDouble()) < 1e-4;
        }

        return string.Equals(FormatValue(actual), ExtractString(expected), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryCompareNumbers(object? actual, JsonElement? expected, out int comparison)
    {
        comparison = 0;
        if (!TryToDouble(actual, out double aNum) || expected is null || expected.Value.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        comparison = aNum.CompareTo(expected.Value.GetDouble());
        return true;
    }

    private static bool TryToDouble(object? value, out double number)
    {
        switch (value)
        {
            case double d:
                number = d;
                return true;
            case float f:
                number = f;
                return true;
            case int i:
                number = i;
                return true;
            case long l:
                number = l;
                return true;
            default:
                number = 0.0;
                return false;
        }
    }

    private static double ExtractNumber(JsonElement? el) =>
        el is { ValueKind: JsonValueKind.Number } n ? n.GetDouble() : 0.0;

    private static string ExtractString(JsonElement? el) =>
        el is null ? string.Empty :
        el.Value.ValueKind == JsonValueKind.String ? (el.Value.GetString() ?? string.Empty) :
        el.Value.ToString();

    private static string FormatJsonElement(JsonElement? el) =>
        el is null ? "null" : el.Value.ToString();

    private static string FormatValue(object? val) => val switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        double d => d.ToString("G6", CultureInfo.InvariantCulture),
        float f => f.ToString("G6", CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        _ => val.ToString() ?? string.Empty
    };
}
