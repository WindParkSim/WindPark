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
        string lower = canonical.ToUpperInvariant();

        // Site Weather & Flood Sensors
        if (lower == "MET-001-RAIN")
        {
            return
            [
                Make(canonical, "WX-102", AlarmSeverity.INFO, ">= 0.8 mm/h", "Light rain detected on site"),
                Make(canonical, "WX-201", AlarmSeverity.WARNING, ">= 5.0 mm/h", "Moderate rainfall active. Wet site road surfaces."),
                Make(canonical, "WX-402", AlarmSeverity.CRITICAL, ">= 12.0 mm/h", "Severe rainfall alert. Heavy runoff and reduced road transit.")
            ];
        }

        if (lower == "CLV-001-FLOOD")
        {
            return
            [
                Make(canonical, "WX-403", AlarmSeverity.CRITICAL, ">= 18.0 mm/h", "Extreme rainfall & south culvert flooding / road washout")
            ];
        }

        if (lower == "MET-001-AVIAN-RDR")
        {
            return
            [
                Make(canonical, "WILD-201", AlarmSeverity.WARNING, ">= 55% density", "High migratory raptor / seabird flock activity in rotor corridor")
            ];
        }

        if (lower == "MET-001-BAT-DET")
        {
            return
            [
                Make(canonical, "WILD-202", AlarmSeverity.WARNING, ">= 55% activity", "High warm calm-evening ultrasonic bat activity in rotor corridor")
            ];
        }

        if (lower == "MET-001-ANEM-90")
        {
            return
            [
                Make(canonical, "WX-202", AlarmSeverity.WARNING, ">= 14.0 m/s", "High-wind advisory. Crane mobilization limit exceeded.")
            ];
        }

        if (lower == "MET-002-LIDAR")
        {
            return
            [
                Make(canonical, "WX-401", AlarmSeverity.CRITICAL, ">= 22.0 m/s", "Severe wind gale. Approaching turbine high-wind cut-out.")
            ];
        }

        // Plant / Substation / Grid Sensors (strict 1:1 physical sensor alignment)
        if (lower == "SUB-001-POI-SYNC")
        {
            return
            [
                Make(canonical, "GRID-401", AlarmSeverity.CRITICAL, "Grid Loss", "138 kV utility grid blackout / POI interconnection loss")
            ];
        }

        if (lower == "SUB-001-POI-DLR")
        {
            return
            [
                Make(canonical, "GRID-215", AlarmSeverity.WARNING, ">= 95% DLR Ampacity", "138 kV POI HTLS conductor approaching live Dynamic Line Rating thermal ceiling")
            ];
        }

        if (lower == "SUB-001-POI-KV")
        {
            return
            [
                Make(canonical, "GRID-210", AlarmSeverity.WARNING, "< 0.95 or > 1.05 p.u.", "138 kV POI bus voltage outside nominal band (0.950 to 1.050 p.u.)")
            ];
        }

        if (lower == "SUB-001-AUX-BUSV")
        {
            return
            [
                Make(canonical, "AUX-403", AlarmSeverity.CRITICAL, "0 V AC", "Station auxiliary bus de-energized; remote SCADA switching disabled")
            ];
        }

        if (lower == "GEN-001-AUX-DSL")
        {
            return
            [
                Make(canonical, "AUX-401", AlarmSeverity.CRITICAL, "<= 0.0 % fuel", "Backup diesel fuel tank depleted; generator shut down")
            ];
        }

        // Strict BL-116 gameplay invariant: GEN-001-BATT-V intentionally has ZERO predefined OEM alerts
        // (idle decay stays silent unless the operator configures a custom USR-* threshold or tests GEN-001).

        if (lower == "GEN-001-DSL-HRS")
        {
            return
            [
                Make(canonical, "AUX-404", AlarmSeverity.CRITICAL, ">= 720.0 hr", "Backup diesel continuous service hour limit reached; automated shutdown complete")
            ];
        }

        if (lower == "SUB-001-XFMR-OIL")
        {
            return
            [
                Make(canonical, "XFMR-201", AlarmSeverity.WARNING, ">= 82.0 °C", "Main 138 kV transformer top-oil temperature elevated"),
                Make(canonical, "XFMR-401", AlarmSeverity.CRITICAL, ">= 95.0 °C", "Main 138 kV transformer top-oil temperature critical limit exceeded")
            ];
        }

        if (lower == "SUB-001-XFMR-DGA")
        {
            return
            [
                Make(canonical, "XFMR-202", AlarmSeverity.WARNING, ">= 120 ppm H₂", "Main 138 kV transformer dissolved gas (H₂) concentration elevated"),
                Make(canonical, "XFMR-402", AlarmSeverity.CRITICAL, ">= 250 ppm H₂", "Main 138 kV transformer dissolved gas (H₂) critical limit exceeded")
            ];
        }

        // Physical Security (PIDS, PACS, Radar, Buried Seismic, Thermal Cameras, Biometric, Glass Break) & Lateral OT-IDS (BL-024)
        if (lower == "FNC-001-PIDS")
        {
            return
            [
                Make(canonical, "SEC-201", AlarmSeverity.WARNING, "Motion / Fence Vib", "West perimeter fence PIDS vibration or wildlife/wind motion alert"),
                Make(canonical, "SEC-401", AlarmSeverity.CRITICAL, "Fence Cut / Breach", "West perimeter fence PIDS confirmed cut or physical breach")
            ];
        }

        if (lower == "FNC-001-RADAR")
        {
            return
            [
                Make(canonical, "SEC-213", AlarmSeverity.WARNING, "Radar Track", "West perimeter surveillance radar detected moving track in obscured terrain"),
                Make(canonical, "SEC-413", AlarmSeverity.CRITICAL, "Confirmed Intruder", "West perimeter surveillance radar confirmed sustained intrusion track")
            ];
        }

        if (lower == "FNC-001-SEISMIC")
        {
            return
            [
                Make(canonical, "SEC-215", AlarmSeverity.WARNING, "Ground Vib", "West fence buried seismic array detected footsteps or digging vibration"),
                Make(canonical, "SEC-415", AlarmSeverity.CRITICAL, "Tunneling Alert", "West fence buried seismic array confirmed tunneling or sub-grade breach")
            ];
        }

        if (lower == "FNC-002-PIDS")
        {
            return
            [
                Make(canonical, "SEC-202", AlarmSeverity.WARNING, "Motion / Fence Vib", "East perimeter fence PIDS vibration or wildlife/wind motion alert"),
                Make(canonical, "SEC-402", AlarmSeverity.CRITICAL, "Fence Cut / Breach", "East perimeter fence PIDS confirmed cut or physical breach")
            ];
        }

        if (lower == "FNC-002-RADAR")
        {
            return
            [
                Make(canonical, "SEC-214", AlarmSeverity.WARNING, "Radar Track", "East perimeter surveillance radar detected moving track in obscured terrain"),
                Make(canonical, "SEC-414", AlarmSeverity.CRITICAL, "Confirmed Intruder", "East perimeter surveillance radar confirmed sustained intrusion track")
            ];
        }

        if (lower == "FNC-002-SEISMIC")
        {
            return
            [
                Make(canonical, "SEC-216", AlarmSeverity.WARNING, "Ground Vib", "East fence buried seismic array detected footsteps or digging vibration"),
                Make(canonical, "SEC-416", AlarmSeverity.CRITICAL, "Tunneling Alert", "East fence buried seismic array confirmed tunneling or sub-grade breach")
            ];
        }

        if (lower == "GAT-001-PACS")
        {
            return
            [
                Make(canonical, "SEC-203", AlarmSeverity.WARNING, "Badge / Gate Held", "South entry gate badge denied, held open, or protest gathering detected"),
                Make(canonical, "SEC-403", AlarmSeverity.CRITICAL, "Gate Forced", "South entry gate forced open or perimeter barrier bypassed")
            ];
        }

        if (lower == "GAT-002-PACS")
        {
            return
            [
                Make(canonical, "SEC-204", AlarmSeverity.WARNING, "Badge / Gate Held", "North service gate badge denied or gate contact held open"),
                Make(canonical, "SEC-404", AlarmSeverity.CRITICAL, "Gate Forced", "North service gate forced open without valid PACS credential")
            ];
        }

        if (lower == "ADM-001-PACS")
        {
            return
            [
                Make(canonical, "SEC-205", AlarmSeverity.WARNING, "Door Held / Motion", "Admin HQ door held open or after-hours interior motion detected"),
                Make(canonical, "SEC-405", AlarmSeverity.CRITICAL, "Door Forced", "Admin HQ exterior door forced open")
            ];
        }

        if (lower == "ADM-001-BIOM")
        {
            return
            [
                Make(canonical, "SEC-217", AlarmSeverity.WARNING, "Auth Rejected", "Admin HQ biometric access reader rejected unauthorized entry attempt"),
                Make(canonical, "SEC-417", AlarmSeverity.CRITICAL, "Reader Tamper", "Admin HQ biometric access reader tampered or bypassed")
            ];
        }

        if (lower == "ADM-001-GLASS")
        {
            return
            [
                Make(canonical, "SEC-418", AlarmSeverity.CRITICAL, "Glass Break", "Admin HQ acoustic glass-break detector triggered. Window breach detected.")
            ];
        }

        if (lower == "SUB-001-DOOR-PACS")
        {
            return
            [
                Make(canonical, "SEC-206", AlarmSeverity.WARNING, "Door Held Open", "Substation control house door left unlatched or held open"),
                Make(canonical, "SEC-406", AlarmSeverity.CRITICAL, "Forced / Tamper", "Substation control house door forced or relay cabinet tamper")
            ];
        }

        if (lower == "SUB-001-THRM-CAM")
        {
            return
            [
                Make(canonical, "THRM-201", AlarmSeverity.WARNING, ">= 78.0 °C", "HV switchyard thermal camera detected exterior transformer/busbar hot-spot"),
                Make(canonical, "THRM-401", AlarmSeverity.CRITICAL, ">= 95.0 °C", "HV switchyard thermal camera detected critical exterior thermal excursion")
            ];
        }

        if (lower == "SUB-001-MOT-CAM")
        {
            return
            [
                Make(canonical, "SEC-211", AlarmSeverity.WARNING, "Yard Motion", "HV switchyard perimeter motion detector detected movement"),
                Make(canonical, "SEC-411", AlarmSeverity.CRITICAL, "HV Yard Intrusion", "HV switchyard perimeter motion detector confirmed unauthorized person in energized yard")
            ];
        }

        if (lower == "BES-001-OFFGAS-H2")
        {
            return
            [
                Make(canonical, "BESS-401", AlarmSeverity.EMERGENCY, ">= 25 ppm H₂", "LFP battery off-gas hydrogen venting detected in BESS container")
            ];
        }

        if (lower == "BES-001-HVAC-TMP")
        {
            return
            [
                Make(canonical, "BESS-201", AlarmSeverity.WARNING, ">= 34.0 °C", "BESS container HVAC chiller supply temperature elevated")
            ];
        }

        if (lower == "BES-001-SYS-TEMP")
        {
            return
            [
                Make(canonical, "BESS-301", AlarmSeverity.CRITICAL, ">= 55.0 °C", "BESS bank temperature exceeded BMS thermal lockout threshold")
            ];
        }

        if (lower.StartsWith("BES-1", StringComparison.Ordinal))
        {
            if (lower.EndsWith("-CELL-HLTH", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "BESS-208", AlarmSeverity.WARNING, "<= 20.0 %", "BESS rack LFP cell health degraded to <= 20%. Usable capacity reduced."),
                    Make(canonical, "BESS-408", AlarmSeverity.CRITICAL, "<= 0.0 %", "BESS rack LFP cells reached End-of-Life. Rack auto-isolated offline.")
                ];
            }
        }

        if (lower == "BES-001-CAB-TMPR")
        {
            return
            [
                Make(canonical, "SEC-207", AlarmSeverity.WARNING, "Cabinet Held Open", "BESS enclosure door or inverter panel left unlatched"),
                Make(canonical, "SEC-407", AlarmSeverity.CRITICAL, "Cabinet Tamper", "BESS enclosure door forced or PCS cabinet tamper switch tripped")
            ];
        }

        if (lower == "BES-001-THRM-CAM")
        {
            return
            [
                Make(canonical, "THRM-202", AlarmSeverity.WARNING, ">= 50.0 °C", "BESS thermal camera detected exterior container or PCS cabinet hot-spot"),
                Make(canonical, "THRM-402", AlarmSeverity.CRITICAL, ">= 68.0 °C", "BESS thermal camera detected critical exterior thermal runaway excursion")
            ];
        }

        if (lower == "BES-001-MOT-CAM")
        {
            return
            [
                Make(canonical, "SEC-212", AlarmSeverity.WARNING, "Yard Motion", "BESS yard perimeter motion detector detected movement"),
                Make(canonical, "SEC-412", AlarmSeverity.CRITICAL, "BESS Intrusion", "BESS yard perimeter motion detector confirmed unauthorized person at battery containers")
            ];
        }

        if (lower == "ADM-001-OT-IDS")
        {
            return
            [
                Make(canonical, "CYB-201", AlarmSeverity.WARNING, "Lateral Scan", "Admin SCADA OT-IDS detected anomalous lateral network scan from field OT device"),
                Make(canonical, "CYB-401", AlarmSeverity.CRITICAL, "OT Intrusion", "Admin SCADA OT-IDS detected unauthorized control-plane intrusion attempt")
            ];
        }

        if (lower == "SUB-001-OT-IDS")
        {
            return
            [
                Make(canonical, "CYB-202", AlarmSeverity.WARNING, "Lateral Scan", "Substation OT-IDS TAP detected unauthorized lateral Modbus/IEC-61850 probe"),
                Make(canonical, "CYB-402", AlarmSeverity.CRITICAL, "Relay Hack Attempt", "Substation OT-IDS TAP blocked unauthorized remote breaker/IED command injection")
            ];
        }

        if (lower == "BES-001-OT-IDS")
        {
            return
            [
                Make(canonical, "CYB-203", AlarmSeverity.WARNING, "Lateral Scan", "BESS OT-IDS TAP detected anomalous lateral scan targeting BMS/PCS VLAN"),
                Make(canonical, "CYB-403", AlarmSeverity.CRITICAL, "PCS Hack Attempt", "BESS OT-IDS TAP detected unauthorized PCS/BMS remote command injection")
            ];
        }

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
