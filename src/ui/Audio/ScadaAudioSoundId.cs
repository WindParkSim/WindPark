namespace WindPark.UI.Audio;

public enum ScadaAudioChannel
{
    ANNUNCIATOR_ALARM,
    TACTILE_UI
}

public enum ScadaAudioSoundId
{
    GENERAL_EVACUATION_ALARM,
    LOCKDOWN_ARMED_THREAT,
    FIRE_EMERGENCY,
    EMS_LIFE_SAFETY,
    HV_BREAKER_TRIP,
    SECURITY_INTRUSION,
    SEVERE_WEATHER_EMERGENCY,
    CRITICAL_ALARM,
    URGENT_RADIO_DISPATCH,
    WARNING_ALARM,
    INFO_ADVISORY,
    INBOX_MESSAGE,
    UI_BREAKER_SWITCH,
    UI_ALARM_ACK,
    STARTUP_CHIME
}

public enum ScadaAudioSourceKind
{
    BUILTIN_SYNTH,
    PACK_WAV,
    USER_WAV
}

public sealed record ScadaAudioSoundDefinition(
    ScadaAudioSoundId SoundId,
    string Key,
    string DisplayName,
    string CategoryLabel,
    ScadaAudioChannel Channel,
    int Priority,
    bool RepeatsWhenActive,
    int RepeatIntervalMs,
    int DefaultVolumePct,
    string TriggersSummary,
    string AcousticDescription)
{
    public string WavFileName => $"{Key}.wav";
}

public static class ScadaAudioCatalog
{
    public static readonly IReadOnlyList<ScadaAudioSoundDefinition> All =
    [
        new(
            SoundId: ScadaAudioSoundId.GENERAL_EVACUATION_ALARM,
            Key: "general_evacuation_alarm",
            DisplayName: "Plant General Evacuation Alarm (ANSI S3.41)",
            CategoryLabel: "EMERGENCY • P11",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 11,
            RepeatsWhenActive: true,
            RepeatIntervalMs: 4000,
            DefaultVolumePct: 95,
            TriggersSummary: "EMERG-400 operator-initiated Plant Emergency Shutdown & general evacuation",
            AcousticDescription: "Jarring two-tone discordant electronic klaxon (520 + 735 Hz) in strict ANSI S3.41 temporal-3 cadence (3x 0.5 s ON / 0.5 s OFF + 1.5 s OFF = 4.0 s cycle)."),
        new(
            SoundId: ScadaAudioSoundId.LOCKDOWN_ARMED_THREAT,
            Key: "lockdown_armed_threat",
            DisplayName: "Plant Lockdown (Armed Threat)",
            CategoryLabel: "EMERGENCY • P10",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 10,
            RepeatsWhenActive: true,
            RepeatIntervalMs: 3500,
            DefaultVolumePct: 95,
            TriggersSummary: "SEC-902 armed intruder lockdown & shelter-in-place",
            AcousticDescription: "Three descending metallic klaxon blasts (395→255 Hz) with low sub-harmonic pulse."),
        new(
            SoundId: ScadaAudioSoundId.FIRE_EMERGENCY,
            Key: "fire_emergency",
            DisplayName: "Fire Detection (Nacelle / BESS / Wildfire)",
            CategoryLabel: "EMERGENCY • P9",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 9,
            RepeatsWhenActive: true,
            RepeatIntervalMs: 3200,
            DefaultVolumePct: 95,
            TriggersSummary: "FIRE-901..904 nacelle fire, BESS thermal runaway fire, wildfire ignition",
            AcousticDescription: "Authentic NFPA 72 Temporal-3 brassy industrial horn (3× 500 ms pulses + pause)."),
        new(
            SoundId: ScadaAudioSoundId.EMS_LIFE_SAFETY,
            Key: "ems_life_safety",
            DisplayName: "Life Safety / EMS / LOTO Breach Rescue",
            CategoryLabel: "EMERGENCY • P9",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 9,
            RepeatsWhenActive: true,
            RepeatIntervalMs: 3800,
            DefaultVolumePct: 90,
            TriggersSummary: "EMS-902..911 arc-flash, man-down, trauma, LOTO breach rescue & E-Stop",
            AcousticDescription: "Rapid dual-tone medical/rescue alternating yelp (780 ↔ 1040 Hz, 4 crisp cycles)."),
        new(
            SoundId: ScadaAudioSoundId.HV_BREAKER_TRIP,
            Key: "hv_breaker_trip",
            DisplayName: "HV Circuit Breaker Trip / Grid Blackout",
            CategoryLabel: "CRITICAL • P8",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 8,
            RepeatsWhenActive: true,
            RepeatIntervalMs: 4500,
            DefaultVolumePct: 90,
            TriggersSummary: "GRID-401 138 kV blackout & substation HV protective relay trips",
            AcousticDescription: "Heavy 138 kV SF₆ switchgear trip snap followed by two-stage substation relay buzz (440→330 Hz)."),
        new(
            SoundId: ScadaAudioSoundId.SECURITY_INTRUSION,
            Key: "security_intrusion",
            DisplayName: "Security & Cyber OT-IDS Intrusion",
            CategoryLabel: "SECURITY • P8",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 8,
            RepeatsWhenActive: true,
            RepeatIntervalMs: 5000,
            DefaultVolumePct: 85,
            TriggersSummary: "SEC-2*/4*/901 perimeter/door tamper, thermal intrusion & CYB-2*/4* OT-IDS attacks",
            AcousticDescription: "Two low-frequency FM/ring-modulated gritty electronic growl pulses (148 Hz / 28 Hz LFO)."),
        new(
            SoundId: ScadaAudioSoundId.SEVERE_WEATHER_EMERGENCY,
            Key: "severe_weather_emergency",
            DisplayName: "Severe Weather Emergency (Gale / Flood)",
            CategoryLabel: "WEATHER • P7",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 7,
            RepeatsWhenActive: true,
            RepeatIntervalMs: 5000,
            DefaultVolumePct: 80,
            TriggersSummary: "WX-401 severe wind gale, WX-402 severe rainfall & WX-403 site flooding",
            AcousticDescription: "Dual-tone weather attention swell (853 + 960 Hz) pulsing smoothly twice."),
        new(
            SoundId: ScadaAudioSoundId.CRITICAL_ALARM,
            Key: "critical_alarm",
            DisplayName: "Critical Equipment & System Fault",
            CategoryLabel: "CRITICAL • P7",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 7,
            RepeatsWhenActive: true,
            RepeatIntervalMs: 4500,
            DefaultVolumePct: 85,
            TriggersSummary: "GEAR-401/501, THRM-401/402, SYS-901/902, SENS-401, AUTH-401, AUX-402, ELEC-402 (one-shot) & critical USR-* alerts",
            AcousticDescription: "Classic industrial alternating high/low pitch annunciator (880 ↔ 620 Hz, 3 cycles)."),
        new(
            SoundId: ScadaAudioSoundId.URGENT_RADIO_DISPATCH,
            Key: "urgent_radio_dispatch",
            DisplayName: "Urgent Radio / Dispatch Transmission",
            CategoryLabel: "MESSAGE • P6",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 6,
            RepeatsWhenActive: false,
            RepeatIntervalMs: 0,
            DefaultVolumePct: 80,
            TriggersSummary: "URGENT field radio, NWS severe weather warnings, and emergency responder messages",
            AcousticDescription: "Crisp dual-pulse VHF trunked-radio dispatch chirp (1240 → 1560 Hz) with subtle squelch tail."),
        new(
            SoundId: ScadaAudioSoundId.WARNING_ALARM,
            Key: "warning_alarm",
            DisplayName: "Warning / Caution Advisory",
            CategoryLabel: "WARNING • P5",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 5,
            RepeatsWhenActive: false,
            RepeatIntervalMs: 0,
            DefaultVolumePct: 70,
            TriggersSummary: "WX-2*, GEAR-201, BRAKE-2*, YAW-2*, THRM-2*, XFMR-2*, LOTO-200, MAINT-205, CREW-2* & warning USR-*",
            AcousticDescription: "Long steady warm industrial caution tone (640 Hz + subtle 960 Hz fifth, 720 ms sustain)."),
        new(
            SoundId: ScadaAudioSoundId.INFO_ADVISORY,
            Key: "info_advisory",
            DisplayName: "Informational Alert / Advisory",
            CategoryLabel: "INFO • P3",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 3,
            RepeatsWhenActive: false,
            RepeatIntervalMs: 0,
            DefaultVolumePct: 55,
            TriggersSummary: "WX-1*, MAINT-1*, DISP-1*, WO-1*, LOTO-1*, SENS-1*, CREW-1* & info USR-* alerts",
            AcousticDescription: "Short, non-intrusive simple electronic bell (1046.5 Hz C6 + soft overtone, 260 ms decay)."),
        new(
            SoundId: ScadaAudioSoundId.INBOX_MESSAGE,
            Key: "inbox_message",
            DisplayName: "New Field Message (Inbox)",
            CategoryLabel: "MESSAGE • P4",
            Channel: ScadaAudioChannel.ANNUNCIATOR_ALARM,
            Priority: 4,
            RepeatsWhenActive: false,
            RepeatIntervalMs: 0,
            DefaultVolumePct: 60,
            TriggersSummary: "Crew, contractor, logistics, contracts, and 911 field messages routed to MESSAGES",
            AcousticDescription: "Soft rising fifth warm sine bell (587.33 Hz D5 -> 880 Hz A5, overlapping onset)."),
        new(
            SoundId: ScadaAudioSoundId.UI_BREAKER_SWITCH,
            Key: "ui_breaker_switch",
            DisplayName: "Switchgear / Circuit Breaker Operation",
            CategoryLabel: "TACTILE • CH-B",
            Channel: ScadaAudioChannel.TACTILE_UI,
            Priority: 2,
            RepeatsWhenActive: false,
            RepeatIntervalMs: 0,
            DefaultVolumePct: 65,
            TriggersSummary: "Manual Turbine, Feeder, BESS, or 138 kV POI breaker & LOTO switch actions",
            AcousticDescription: "Heavy 95 ms mechanical switchgear solenoid thump (115→52 Hz) with crisp metallic latch snap."),
        new(
            SoundId: ScadaAudioSoundId.UI_ALARM_ACK,
            Key: "ui_alarm_ack",
            DisplayName: "Alarm Acknowledge / Horn Silence Click",
            CategoryLabel: "TACTILE • CH-B",
            Channel: ScadaAudioChannel.TACTILE_UI,
            Priority: 1,
            RepeatsWhenActive: false,
            RepeatIntervalMs: 0,
            DefaultVolumePct: 55,
            TriggersSummary: "Clicking ACK ALARMS, acknowledging a single alarm, or pressing SILENCE",
            AcousticDescription: "Soft 45 ms damped control-panel tactile confirmation pip (1320 Hz)."),
        new(
            SoundId: ScadaAudioSoundId.STARTUP_CHIME,
            Key: "startup_chime",
            DisplayName: "Opening Title / Startup Music",
            CategoryLabel: "STARTUP • TITLE",
            Channel: ScadaAudioChannel.TACTILE_UI,
            Priority: 1,
            RepeatsWhenActive: false,
            RepeatIntervalMs: 0,
            DefaultVolumePct: 80,
            TriggersSummary: "Played once on cold launch across the startup menu into the control room",
            AcousticDescription: "Shipped WindPark opening title theme WAV (30.2 s wind-turbine sweep & synth intro; user-overridable).")
    ];

    private static readonly Dictionary<ScadaAudioSoundId, ScadaAudioSoundDefinition> ById =
        All.ToDictionary(static d => d.SoundId);

    private static readonly Dictionary<string, ScadaAudioSoundDefinition> ByKey =
        All.ToDictionary(static d => d.Key, StringComparer.OrdinalIgnoreCase);

    public static ScadaAudioSoundDefinition Get(ScadaAudioSoundId id) => ById[id];

    public static bool TryGetByKey(string key, out ScadaAudioSoundDefinition definition) =>
        ByKey.TryGetValue(key, out definition!);
}
