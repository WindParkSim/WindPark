WindPark SCADA Audio Overrides (Tier 2: Shipped Audio Pack)
==========================================================================

WindPark loads every Supervisory Control and Data Acquisition (SCADA)
alert tone and control-room cue in a three-tier priority order:

  1. USER CUSTOM AUDIO (Highest Priority, Survives Game Updates):
       %LOCALAPPDATA%\WindPark\audio\<soundId>.wav
     Upload, preview, export default tones, or revert any sound inside
     WindPark by opening MENU, then Settings..., then Audio & Alerts.

  2. SHIPPED AUDIO PACK (This Folder):
       <InstallDir>\data\audio\<soundId>.wav
     Any .wav file placed in this folder replaces the built-in tone
     unless you have installed a personal override in Tier 1.

  3. BUILT-IN PROCEDURAL AUDIO SYNTHESIZER (Automatic Fallback):
     Generated automatically on demand as 44,100 Hz, 16-bit mono
     Pulse-Code Modulation (PCM) audio.

Recommended Custom Audio Format
-------------------------------
- Container: Standard RIFF WAVE (.wav)
- Encoding:  Uncompressed 16-bit signed PCM, 44,100 Hz (mono or stereo)
- Size cap:  10 MB per audio clip

Canonical Sound Filenames (12 Sounds)
-------------------------------------
Channel A (Priority Alarm Annunciator, Highest to Lowest Priority):
  [P10] lockdown_armed_threat.wav    Plant security lockdown or armed threat (repeating every 3.5s)
  [P9]  fire_emergency.wav           Fire detection: nacelle, Battery Energy Storage System (BESS), or wildfire (repeating every 3.2s)
  [P9]  ems_life_safety.wav          Personnel injury, Emergency Medical Services (EMS) rescue, arc-flash, or Lock-Out / Tag-Out (LOTO) breach (repeating every 3.8s)
  [P8]  hv_breaker_trip.wav          High-Voltage (HV) breaker trip, 138 kV grid blackout, or ground fault (repeating every 4.5s)
  [P8]  security_intrusion.wav       Perimeter security breach or Operational Technology (OT) intrusion alert (repeating every 5.0s for Critical+, one-shot for Warning)
  [P7]  severe_weather_emergency.wav Severe weather emergency: gale, heavy rain, or site flooding (repeating every 5.0s)
  [P7]  critical_alarm.wav           Critical equipment, drivetrain, thermal, sensor, and controller faults (repeating every 4.5s)
  [P5]  warning_alarm.wav            Warning and caution advisories (one-shot)
  [P3]  info_advisory.wav            Informational alerts and advisories (one-shot)

Channel B (Control-Room Tactile Mechanical Cues & Opening Title):
  [UI]    ui_breaker_switch.wav      Manual circuit breaker or LOTO switch operation
  [UI]    ui_alarm_ack.wav           Alarm acknowledge or horn silence click
  [TITLE] startup_chime.wav          Opening title sequence music played on cold launch (shipped in data/audio/)
