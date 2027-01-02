using WindPark.Contracts.Common;

namespace WindPark.UI.Audio;

public sealed record AlarmAudioClassification(
    ScadaAudioSoundId SoundId,
    int Priority,
    bool RepeatsWhenActive);

/// <summary>
/// Deterministically maps any player-visible SCADA EventEnvelope (AlarmCode, EventType, Severity)
/// onto its canonical WindPark alert sound and repeating/one-shot annunciator behavior.
/// </summary>
public static class ScadaAlarmAudioClassifier
{
    public static AlarmAudioClassification Classify(EventEnvelope ev)
    {
        string code = (ev.AlarmCode ?? string.Empty).Trim().ToUpperInvariant();
        string eventType = (ev.EventType ?? string.Empty).Trim().ToUpperInvariant();

        // BL-184 first-class Message channel audio routing:
        // URGENT -> distinct P6 radio/dispatch cue; LOTO-200 hold -> P5 warning tone; PRIORITY/ROUTINE -> P4 inbox chime.
        if (!string.IsNullOrWhiteSpace(ev.MessageId) && ev.Channel == EventChannel.MESSAGE)
        {
            if (ev.Message?.Urgency == MessageUrgency.URGENT)
            {
                return FromDef(ScadaAudioSoundId.URGENT_RADIO_DISPATCH, repeats: false);
            }
            if (code == "LOTO-200")
            {
                return FromDef(ScadaAudioSoundId.WARNING_ALARM, repeats: false);
            }
            return FromDef(ScadaAudioSoundId.INBOX_MESSAGE, repeats: false);
        }

        // 0. [P11] Plant Emergency General Evacuation Alarm (ANSI S3.41 Klaxon — Top Priority)
        if (code == "EMERG-400"
            || eventType == "PLANT_EMERGENCY_SHUTDOWN_INITIATED")
        {
            return FromDef(ScadaAudioSoundId.GENERAL_EVACUATION_ALARM, repeats: true);
        }

        // 1. [P10] Plant Security Lockdown / Armed Threat (Top Security Emergency)
        if (code == "SEC-902"
            || eventType is "SECURITY_ARMED_INTRUDER_LOCKDOWN" or "INTERNAL_WORKER_ARMED_INTRUDER")
        {
            return FromDef(ScadaAudioSoundId.LOCKDOWN_ARMED_THREAT, repeats: true);
        }

        // 2. [P9] Fire Detection (Nacelle Fire, BESS Thermal Runaway Fire, Wildfire)
        if (code.StartsWith("FIRE-4", StringComparison.Ordinal)
            || code.StartsWith("FIRE-5", StringComparison.Ordinal)
            || (code.StartsWith("FIRE-", StringComparison.Ordinal) && ev.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
            || eventType is "TURBINE_NACELLE_FIRE" or "EMERGENCY_STOP_NACELLE_FIRE"
            || (eventType.Contains("WILDFIRE", StringComparison.Ordinal) && ev.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY))
        {
            return FromDef(ScadaAudioSoundId.FIRE_EMERGENCY, repeats: true);
        }

        // 3. [P9] Life Safety / EMS / Arc-Flash / LOTO Breach Rescue / E-Stop Lockout
        if (code.StartsWith("EMS-9", StringComparison.Ordinal)
            || code == "EMERG-401"
            || eventType is "LOTO_BREACH_EMERGENCY" or "TURBINE_EMERGENCY_STOP_LOCKOUT")
        {
            return FromDef(ScadaAudioSoundId.EMS_LIFE_SAFETY, repeats: true);
        }

        // 4. [P8] HV Circuit Breaker Trip / 138 kV Grid Blackout
        if (code == "GRID-401"
            || code.StartsWith("GRID-4", StringComparison.Ordinal)
            || code.StartsWith("GRID-5", StringComparison.Ordinal)
            || eventType == "GRID_POI_BLACKOUT_DEBUG")
        {
            return FromDef(ScadaAudioSoundId.HV_BREAKER_TRIP, repeats: true);
        }

        // 5. [P8] Perimeter Security & OT-IDS Cyber Intrusion (Electronic Growl)
        if (code.StartsWith("SEC-", StringComparison.Ordinal)
            || code.StartsWith("CYB-", StringComparison.Ordinal)
            || eventType.Contains("INTRUSION", StringComparison.Ordinal)
            || eventType.Contains("CYBER", StringComparison.Ordinal)
            || eventType.Contains("LATERAL_SCAN", StringComparison.Ordinal)
            || eventType == "TURBINE_DOOR_FORCED_TAMPER")
        {
            bool severeSecurity = ev.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY
                || code.StartsWith("SEC-4", StringComparison.Ordinal)
                || code.StartsWith("SEC-9", StringComparison.Ordinal)
                || code.StartsWith("CYB-4", StringComparison.Ordinal);

            // Severe security/cyber intrusions repeat on the P8 horn; lower warning/info perimeter advisories play once.
            int effectivePriority = severeSecurity
                ? ScadaAudioCatalog.Get(ScadaAudioSoundId.SECURITY_INTRUSION).Priority
                : (ev.Severity == AlarmSeverity.INFO ? 3 : 5);

            return new AlarmAudioClassification(
                ScadaAudioSoundId.SECURITY_INTRUSION,
                effectivePriority,
                RepeatsWhenActive: severeSecurity);
        }

        // 6. [P7] Severe Weather Emergency (Gale / Severe Rain / Site Flooding)
        if (code.StartsWith("WX-4", StringComparison.Ordinal)
            || eventType is "SEVERE_HIGH_WIND_ALERT" or "SEVERE_RAINFALL_ALERT" or "EXTREME_FLOODING_ALERT")
        {
            return FromDef(ScadaAudioSoundId.SEVERE_WEATHER_EMERGENCY, repeats: true);
        }

        // 6b. [P7] Turbine Ground Fault Trip (ELEC-402): same alert sound as AUX-402, one-shot.
        if (code == "ELEC-402" || eventType == "TURBINE_GROUND_FAULT_TRIP")
        {
            return FromDef(ScadaAudioSoundId.CRITICAL_ALARM, repeats: false);
        }

        // 7. [P7] General Critical Equipment, Drivetrain, Thermal, Sensor & System Faults
        bool isCriticalTier = ev.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY
            || code.StartsWith("ELEC-4", StringComparison.Ordinal)
            || code.StartsWith("SYS-9", StringComparison.Ordinal)
            || code.StartsWith("GEAR-4", StringComparison.Ordinal)
            || code.StartsWith("GEAR-5", StringComparison.Ordinal)
            || code.StartsWith("THRM-4", StringComparison.Ordinal)
            || code.StartsWith("SENS-4", StringComparison.Ordinal)
            || code.StartsWith("AUTH-4", StringComparison.Ordinal)
            || code.StartsWith("XFMR-4", StringComparison.Ordinal)
            || code.StartsWith("PITCH-4", StringComparison.Ordinal)
            || code.StartsWith("ROTOR-5", StringComparison.Ordinal);

        if (isCriticalTier)
        {
            return FromDef(ScadaAudioSoundId.CRITICAL_ALARM, repeats: true);
        }

        // 8. [P5] Warning / Caution Advisories (Long Steady Tone — One-Shot)
        bool isWarningTier = ev.Severity == AlarmSeverity.WARNING
            || code.StartsWith("WX-2", StringComparison.Ordinal)
            || code.StartsWith("MOIST-", StringComparison.Ordinal)
            || code.StartsWith("GEAR-2", StringComparison.Ordinal)
            || code.StartsWith("MAINT-2", StringComparison.Ordinal)
            || code.StartsWith("AUTH-2", StringComparison.Ordinal)
            || code.StartsWith("CREW-2", StringComparison.Ordinal)
            || code.StartsWith("SENS-2", StringComparison.Ordinal)
            || code.StartsWith("THRM-2", StringComparison.Ordinal)
            || code.StartsWith("XFMR-2", StringComparison.Ordinal)
            || code.StartsWith("BRAKE-2", StringComparison.Ordinal)
            || code.StartsWith("YAW-2", StringComparison.Ordinal)
            || code.StartsWith("WO-3", StringComparison.Ordinal)
            || code == "LOTO-200";

        if (isWarningTier)
        {
            return FromDef(ScadaAudioSoundId.WARNING_ALARM, repeats: false);
        }

        // 9. [P3] Messages (Locked Option A INBOX_MESSAGE rising fifth) vs. Ops Log / Advisories (INFO_ADVISORY bell)
        if (WindPark.UI.ViewModels.ScadaEventRouter.Classify(ev) == WindPark.UI.ViewModels.ScadaEventRoute.Message)
        {
            return FromDef(ScadaAudioSoundId.INBOX_MESSAGE, repeats: false);
        }

        return FromDef(ScadaAudioSoundId.INFO_ADVISORY, repeats: false);
    }

    private static AlarmAudioClassification FromDef(ScadaAudioSoundId id, bool repeats)
    {
        var def = ScadaAudioCatalog.Get(id);
        return new AlarmAudioClassification(id, def.Priority, repeats);
    }
}
