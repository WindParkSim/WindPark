using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

/// </summary>
public sealed record SensorOemAlertDefinition(
    string MonitorKey,
    string SensorId,
    string AlarmCode,
    AlarmSeverity Severity,
    string ConditionDisplay,
    string Description);

/// <summary>
/// Canonical registry of pre-defined OEM SCADA alerts per sensor and strict allow-list gating
/// which sensor alarms may be silenced by operators.
/// </summary>
public static class SensorOemAlertCatalog
{
    public static string NormalizeSensorId(string sensorId) =>
        string.Equals(sensorId, "MET-001-ANEM-90", StringComparison.OrdinalIgnoreCase)
            ? "MET-001-ANEM-90"
            : sensorId.Trim();

    public static string BuildMonitorKey(string sensorId, string alarmCode) =>
        $"{NormalizeSensorId(sensorId).ToUpperInvariant()}::{alarmCode.Trim().ToUpperInvariant()}";

    public static bool TryParseMonitorKey(string monitorKey, out string sensorId, out string alarmCode)
    {
        sensorId = string.Empty;
        alarmCode = string.Empty;
        if (string.IsNullOrWhiteSpace(monitorKey)) return false;

        int sep = monitorKey.IndexOf("::", StringComparison.Ordinal);
        if (sep <= 0 || sep >= monitorKey.Length - 2) return false;

        sensorId = NormalizeSensorId(monitorKey[..sep]);
        alarmCode = monitorKey[(sep + 2)..].Trim().ToUpperInvariant();
        return !string.IsNullOrWhiteSpace(sensorId) && !string.IsNullOrWhiteSpace(alarmCode);
    }

    public static bool CanSilence(string sensorId, string? alarmCode)
    {
        if (string.IsNullOrWhiteSpace(sensorId) || string.IsNullOrWhiteSpace(alarmCode))
        {
            return false;
        }

        string normalizedCode = alarmCode.Trim().ToUpperInvariant();
        return GetPredefinedAlertsForSensor(sensorId)
            .Any(a => string.Equals(a.AlarmCode, normalizedCode, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsValidSilencedMonitorKey(string monitorKey) =>
        TryParseMonitorKey(monitorKey, out string sid, out string code) && CanSilence(sid, code);

    public static IReadOnlyList<SensorOemAlertDefinition> GetPredefinedAlertsForSensor(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return Array.Empty<SensorOemAlertDefinition>();
        }

        string canonical = NormalizeSensorId(sensorId);
        if (WeatherAndSecuritySensorDescriptors.TryGetBySensorId(canonical, out var wxDesc) && wxDesc is not null)
        {
            return wxDesc.BuildOemAlertDefinitions(canonical);
        }

        if (PlantAndBessSensorDescriptors.TryGetBySensorId(canonical, out var plantDesc) && plantDesc is not null)
        {
            return plantDesc.BuildOemAlertDefinitions(canonical);
        }

        string lower = canonical.ToUpperInvariant();

        // Per-Turbine Sensors ({turbineId}-<suffix>, strict 1:1 physical sensor alignment)
        if (lower.StartsWith("TUR-", StringComparison.Ordinal))
        {
            if (lower.EndsWith("-OIL-LVL", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "GEAR-201", AlarmSeverity.WARNING, "<= 30.0 % oil", "Low gearbox oil / main bearing lubrication level warning"),
                    Make(canonical, "GEAR-401", AlarmSeverity.CRITICAL, "<= 15.0 % oil", "Critical lubrication level. Seizure and thermal rise risk.")
                ];
            }

            if (lower.EndsWith("-OIL-DEBRIS", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "GEAR-205", AlarmSeverity.WARNING, ">= 65.0 ppm", "Gearbox oil ferrous wear debris concentration elevated")
                ];
            }

            if (lower.EndsWith("-OIL-TEMP", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "GBX-204", AlarmSeverity.WARNING, ">= 85.0 °C", "Gearbox sump oil temperature elevated")
                ];
            }

            if (lower.EndsWith("-CMS-VIB", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "VIB-201", AlarmSeverity.WARNING, ">= 2.8 mm/s", "Drivetrain CMS vibration amplitude elevated"),
                    Make(canonical, "GEAR-501", AlarmSeverity.EMERGENCY, ">= 8.0 mm/s", "Drivetrain CMS vibration critical limit exceeded")
                ];
            }

            if (lower.EndsWith("-GEAR-SPD", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "ROTOR-501", AlarmSeverity.CRITICAL, ">= 21.0 RPM", "Rotor overspeed detected; automated protective shutdown in progress")
                ];
            }

            if (lower.EndsWith("-STAT-RTD", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "THERM-201", AlarmSeverity.WARNING, ">= 95.0 °C", "Generator stator winding temperature elevated"),
                    Make(canonical, "THERM-401", AlarmSeverity.CRITICAL, ">= 112.0 °C", "Generator stator winding temperature critical limit exceeded")
                ];
            }

            if (lower.EndsWith("-CONV-TMP", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "CONV-201", AlarmSeverity.WARNING, ">= 82.0 °C", "Converter IGBT junction temperature elevated"),
                    Make(canonical, "CONV-401", AlarmSeverity.CRITICAL, ">= 96.0 °C", "Converter IGBT junction temperature critical limit exceeded")
                ];
            }

            if (lower.EndsWith("-PITCH-RESV", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "PITCH-201", AlarmSeverity.WARNING, "<= 75.0 %", "Pitch backup accumulator reserve low"),
                    Make(canonical, "PITCH-401", AlarmSeverity.CRITICAL, "<= 50.0 %", "Pitch backup accumulator reserve critical limit reached")
                ];
            }

            if (lower.EndsWith("-PITCH-ASYM", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "PITCH-402", AlarmSeverity.CRITICAL, ">= 3.0 deg Δ", "Blade pitch asymmetry limit exceeded")
                ];
            }

            if (lower.EndsWith("-ICE-DET", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "ICE-201", AlarmSeverity.WARNING, ">= 25 %", "Blade ice accretion warning threshold reached"),
                    Make(canonical, "ICE-401", AlarmSeverity.CRITICAL, ">= 60 %", "Blade ice accretion critical threshold reached")
                ];
            }

            if (lower.EndsWith("-SMOKE-OPT", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "FIRE-901", AlarmSeverity.EMERGENCY, "Smoke / Fire", "Nacelle optical smoke or flame detected"),
                    Make(canonical, "FIRE-902", AlarmSeverity.EMERGENCY, "E-Stop Fire", "Nacelle fire detected following emergency stop")
                ];
            }

            if (lower.EndsWith("-GND-IED", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "ELEC-402", AlarmSeverity.CRITICAL, "Ground Fault", "Electrical ground fault detected; breaker automatically opened")
                ];
            }

            if (lower.EndsWith("-BRK-WEAR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "BRAKE-202", AlarmSeverity.WARNING, ">= 65.0 % wear", "Rotor holding brake pad wear threshold exceeded.")
                ];
            }

            if (lower.EndsWith("-YAW-TWIST", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "YAW-202", AlarmSeverity.WARNING, ">= 2.2 turns", "Yaw cable twist warning. Approaching ±3.0 turn untwist limit."),
                    Make(canonical, "YAW-401", AlarmSeverity.CRITICAL, ">= 3.0 turns", "Maximum yaw cable twist limit reached. Protective untwist hold active.")
                ];
            }

            if (lower.EndsWith("-NAC-ENV", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "YAW-201", AlarmSeverity.WARNING, ">= 45.0 °C", "Elevated nacelle ambient thermal load & yaw-bay heat rise")
                ];
            }

            if (lower.EndsWith("-BASE-DOOR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "SEC-208", AlarmSeverity.WARNING, "Door Held Open", "Turbine tower base door left unlatched or held open"),
                    Make(canonical, "SEC-408", AlarmSeverity.CRITICAL, "Door Forced", "Turbine tower base door forced open without authorization")
                ];
            }

            if (lower.EndsWith("-HATCH-TMPR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "SEC-409", AlarmSeverity.CRITICAL, "Hatch Tamper", "Turbine nacelle roof maintenance hatch tamper switch tripped")
                ];
            }

            if (lower.EndsWith("-LADDER-PIR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "SEC-209", AlarmSeverity.WARNING, "Ladder Motion", "Turbine tower interior ladder PIR motion sensor triggered")
                ];
            }

            if (lower.EndsWith("-NAC-PIR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "SEC-219", AlarmSeverity.WARNING, "Nacelle Motion", "Turbine nacelle interior PIR motion sensor triggered")
                ];
            }

            if (lower.EndsWith("-AVIA-LGT", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "AVIA-201", AlarmSeverity.WARNING, "Strobe Fault", "FAA/ICAO aviation obstruction beacon strobe burned out (48-hour FAA repair grace window)")
                ];
            }

            if (lower.EndsWith("-HEAT-RLY", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "HTR-401", AlarmSeverity.CRITICAL, "Contactor Fault", "Blade anti-ice heater contactor failed to engage (output 0 kW)")
                ];
            }

            if (lower.EndsWith("-HVAC-RUN", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "HVAC-401", AlarmSeverity.CRITICAL, "Chiller Fault", "Nacelle HVAC chiller failed to run (status OFF, output 0 kW)")
                ];
            }

            if (lower.EndsWith("-AIR-FILT", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "COOL-201", AlarmSeverity.WARNING, ">= 220 Pa ΔP", "Nacelle intake air filter differential pressure elevated")
                ];
            }

            if (lower.EndsWith("-DAMP-POS", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "HVAC-402", AlarmSeverity.CRITICAL, "Damper Fault", "Nacelle intake louver damper actuator failed to reach commanded position")
                ];
            }

            if (lower.EndsWith("-YAW-BATT", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "YAW-205", AlarmSeverity.WARNING, "<= 35.0 % SoC", "Yaw storm backup battery state of charge low")
                ];
            }

            if (lower.EndsWith("-YAW-ERR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "YAW-405", AlarmSeverity.CRITICAL, ">= 35 deg error", "Yaw heading alignment fault; yaw setting cannot be maintained")
                ];
            }

            if (lower.EndsWith("-ROTOR-ACOUST", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "NOISE-201", AlarmSeverity.WARNING, "> 100.0 dBA (Night)", "Nighttime rotor acoustic reading exceeded residential permit limit")
                ];
            }
        }

        return Array.Empty<SensorOemAlertDefinition>();
    }

    private static SensorOemAlertDefinition Make(
        string sensorId,
        string alarmCode,
        AlarmSeverity severity,
        string conditionDisplay,
        string description) =>
        new(
            MonitorKey: BuildMonitorKey(sensorId, alarmCode),
            SensorId: sensorId,
            AlarmCode: alarmCode,
            Severity: severity,
            ConditionDisplay: conditionDisplay,
            Description: description);
}

/// <summary>
/// Canonical sensor specification factory and deterministic per-engine lifecycle helper.
/// Shared via WindPark.Contracts so each engine manages its own sensors with zero cross-engine imports.
/// </summary>
