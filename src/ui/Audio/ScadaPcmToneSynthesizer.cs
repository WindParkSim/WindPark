using System.IO;
using System.Text;

namespace WindPark.UI.Audio;

/// <summary>
/// Pure-C# deterministic 44.1 kHz / 16-bit mono PCM synthesizer generating all 11 distinct
/// WindPark industrial SCADA alert tones and tactile mechanical cues (zero external dependencies).
/// </summary>
public static class ScadaPcmToneSynthesizer
{
    public const int SampleRateHz = 44100;
    public const short BitsPerSample = 16;
    public const short Channels = 1;
    public const string SynthCacheVersion = "v2";
    public const long MaxCustomWavBytes = 10 * 1024 * 1024; // 10 MB safety cap

    private const double TwoPi = Math.PI * 2.0;

    public static byte[] SynthesizeWavBytes(ScadaAudioSoundId soundId)
    {
        double[] samples = soundId switch
        {
            ScadaAudioSoundId.GENERAL_EVACUATION_ALARM => SynthGeneralEvacuationKlaxon(),
            ScadaAudioSoundId.LOCKDOWN_ARMED_THREAT => SynthLockdownKlaxon(),
            ScadaAudioSoundId.FIRE_EMERGENCY => SynthFireTemporal3Horn(),
            ScadaAudioSoundId.EMS_LIFE_SAFETY => SynthEmsRescueYelp(),
            ScadaAudioSoundId.HV_BREAKER_TRIP => SynthHvBreakerTripRelay(),
            ScadaAudioSoundId.SECURITY_INTRUSION => SynthSecurityElectronicGrowl(),
            ScadaAudioSoundId.SEVERE_WEATHER_EMERGENCY => SynthSevereWeatherSwell(),
            ScadaAudioSoundId.CRITICAL_ALARM => SynthCriticalAlternatingHiLo(),
            ScadaAudioSoundId.URGENT_RADIO_DISPATCH => SynthUrgentRadioDispatch(),
            ScadaAudioSoundId.WARNING_ALARM => SynthWarningLongTone(),
            ScadaAudioSoundId.INFO_ADVISORY => SynthInfoElectronicBell(),
            ScadaAudioSoundId.INBOX_MESSAGE => SynthInboxMessageRisingFifth(),
            ScadaAudioSoundId.UI_BREAKER_SWITCH => SynthBreakerMechanicalClunk(),
            ScadaAudioSoundId.UI_ALARM_ACK => SynthAckTactileClick(),
            ScadaAudioSoundId.STARTUP_CHIME => SynthStartupChime(),
            _ => SynthInfoElectronicBell()
        };

        return EncodePcm16MonoWav(samples);
    }

    /// <summary>
    /// Validates that a user-selected file is a genuine, playable RIFF WAVE (.wav) audio file within size limits.
    /// </summary>
    public static bool TryValidateWavFile(string filePath, out string errorMessage)
    {
        errorMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            errorMessage = "Selected audio file could not be found.";
            return false;
        }

        try
        {
            var info = new FileInfo(filePath);
            if (info.Length < 44)
            {
                errorMessage = "File is too small to be a valid WAV audio file.";
                return false;
            }
            if (info.Length > MaxCustomWavBytes)
            {
                errorMessage = "WAV file exceeds the 10 MB custom alert limit.";
                return false;
            }

            Span<byte> header = stackalloc byte[44];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            int read = fs.Read(header);
            if (read < 12)
            {
                errorMessage = "Unable to read WAV file header.";
                return false;
            }

            bool isRiff = header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F';
            bool isWave = header[8] == (byte)'W' && header[9] == (byte)'A' && header[10] == (byte)'V' && header[11] == (byte)'E';
            if (!isRiff || !isWave)
            {
                errorMessage = "File is not a standard RIFF WAVE (.wav) file.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Unable to read WAV file: {ex.Message}";
            return false;
        }
    }

    public static int ExportAllBuiltInWavs(string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);
        int count = 0;
        foreach (var def in ScadaAudioCatalog.All)
        {
            string outPath = Path.Combine(targetDirectory, def.WavFileName);
            byte[] wav = SynthesizeWavBytes(def.SoundId);
            File.WriteAllBytes(outPath, wav);
            count++;
        }
        return count;
    }

    // -------------------------------------------------------------------------
    // 0. [P11] Plant General Evacuation Alarm — ANSI S3.41 Temporal-3 Two-Tone Discordant Klaxon
    //    Exact ANSI S3.41 cycle (4.000 s total):
    //      0.0-0.5s ON, 0.5-1.0s OFF, 1.0-1.5s ON, 1.5-2.0s OFF, 2.0-2.5s ON, 2.5-4.0s OFF.
    // -------------------------------------------------------------------------
    private static double[] SynthGeneralEvacuationKlaxon()
    {
        const double totalSec = 4.0;
        const double pulseSec = 0.5;
        const double pulseStrideSec = 1.0; // 0.5 s ON + 0.5 s OFF
        const int pulses = 3;
        var buf = new double[(int)Math.Round(totalSec * SampleRateHz)];

        for (int p = 0; p < pulses; p++)
        {
            int startIdx = (int)Math.Round(p * pulseStrideSec * SampleRateHz);
            int len = (int)Math.Round(pulseSec * SampleRateHz);
            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                double t = i / (double)SampleRateHz;
                // Two-tone discordant tritone pair (520 Hz + 735 Hz) with saturated electronic klaxon harmonics
                double toneA =
                    0.58 * Math.Sin(TwoPi * 520.0 * t) +
                    0.34 * Math.Sin(TwoPi * 1040.0 * t) +
                    0.24 * Math.Sin(TwoPi * 1560.0 * t) +
                    0.14 * Math.Sin(TwoPi * 2080.0 * t);
                double toneB =
                    0.56 * Math.Sin(TwoPi * 735.0 * t) +
                    0.30 * Math.Sin(TwoPi * 2205.0 * t) +
                    0.18 * Math.Sin(TwoPi * 3675.0 * t);
                double buzzMod = 1.0 + (0.08 * Math.Sin(TwoPi * 18.0 * t));
                double klaxon = SoftClip((toneA + toneB) * 0.68 * buzzMod, 1.85);
                double env = TrapezoidEnvelope(i, len, attackMs: 4, releaseMs: 4);
                buf[startIdx + i] = env * klaxon;
            }
        }

        return NormalizePeak(buf, 0.90);
    }

    // -------------------------------------------------------------------------
    // 1. [P10] Plant Lockdown (Armed Threat) — 3 Descending Metallic Klaxon Blasts
    // -------------------------------------------------------------------------
    private static double[] SynthLockdownKlaxon()
    {
        const double blastSec = 0.26;
        const double gapSec = 0.105;
        const int pulses = 3;
        double totalSec = (pulses * blastSec) + ((pulses - 1) * gapSec) + 0.08;
        var buf = new double[(int)(totalSec * SampleRateHz)];

        for (int p = 0; p < pulses; p++)
        {
            double startSec = p * (blastSec + gapSec);
            int startIdx = (int)(startSec * SampleRateHz);
            int len = (int)(blastSec * SampleRateHz);
            double phase1 = 0.0;
            double phase2 = 0.0;
            double subPhase = 0.0;

            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                double tNorm = i / (double)len;
                double freq = 395.0 - (140.0 * tNorm * tNorm); // Urgent downward metallic sweep
                phase1 += TwoPi * freq / SampleRateHz;
                phase2 += TwoPi * (freq * 1.018) / SampleRateHz; // Slight detune for industrial klaxon grit
                subPhase += TwoPi * 130.0 / SampleRateHz;

                double saw1 = SoftClip(Math.Sin(phase1) + 0.55 * Math.Sin(2.0 * phase1) + 0.35 * Math.Sin(3.0 * phase1) + 0.22 * Math.Sin(4.0 * phase1), 1.6);
                double sq2 = SoftClip(Math.Sin(phase2) + 0.45 * Math.Sin(3.0 * phase2), 1.4);
                double sub = 0.28 * Math.Sin(subPhase);
                double env = TrapezoidEnvelope(i, len, attackMs: 10, releaseMs: 28);

                buf[startIdx + i] += env * 0.72 * ((0.55 * saw1) + (0.35 * sq2) + sub);
            }
        }

        return NormalizePeak(buf, 0.88);
    }

    // -------------------------------------------------------------------------
    // 2. [P9] Fire Detection — Authentic NFPA 72 Temporal-3 (T3) Industrial Horn
    // -------------------------------------------------------------------------
    private static double[] SynthFireTemporal3Horn()
    {
        const double pulseSec = 0.48;
        const double gapSec = 0.44;
        const int pulses = 3;
        double totalSec = (pulses * pulseSec) + ((pulses - 1) * gapSec) + 0.08;
        var buf = new double[(int)(totalSec * SampleRateHz)];

        for (int p = 0; p < pulses; p++)
        {
            int startIdx = (int)(p * (pulseSec + gapSec) * SampleRateHz);
            int len = (int)(pulseSec * SampleRateHz);
            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                double t = i / (double)SampleRateHz;
                double flutter = 1.0 + (0.09 * Math.Sin(TwoPi * 38.0 * t));
                double horn =
                    0.55 * Math.Sin(TwoPi * 520.0 * t) +
                    0.38 * Math.Sin(TwoPi * 1040.0 * t) +
                    0.26 * Math.Sin(TwoPi * 1560.0 * t) +
                    0.14 * Math.Sin(TwoPi * 2080.0 * t);
                double shaped = SoftClip(horn * flutter, 1.35);
                double env = TrapezoidEnvelope(i, len, attackMs: 12, releaseMs: 24);
                buf[startIdx + i] += env * 0.75 * shaped;
            }
        }

        return NormalizePeak(buf, 0.88);
    }

    // -------------------------------------------------------------------------
    // 3. [P9] Life Safety / EMS / LOTO Rescue — Rapid Dual-Tone Medical Yelp
    // -------------------------------------------------------------------------
    private static double[] SynthEmsRescueYelp()
    {
        const double stepSec = 0.175;
        const int steps = 8; // 4 Hi-Lo cycles
        double totalSec = (steps * stepSec) + 0.06;
        var buf = new double[(int)(totalSec * SampleRateHz)];
        double phase = 0.0;

        for (int s = 0; s < steps; s++)
        {
            double freq = (s % 2 == 0) ? 1040.0 : 780.0;
            int startIdx = (int)(s * stepSec * SampleRateHz);
            int len = (int)(stepSec * SampleRateHz);
            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                phase += TwoPi * freq / SampleRateHz;
                double tone = 0.72 * Math.Sin(phase) + 0.22 * Math.Sin(2.0 * phase) + 0.08 * Math.Sin(3.0 * phase);
                double env = TrapezoidEnvelope(i, len, attackMs: 8, releaseMs: 10);
                buf[startIdx + i] = env * tone;
            }
        }

        return NormalizePeak(buf, 0.85);
    }

    // -------------------------------------------------------------------------
    // 3b. [P6] Urgent Radio / Dispatch Transmission — Crisp Dual-Pulse VHF Trunked Radio Chirp
    // -------------------------------------------------------------------------
    private static double[] SynthUrgentRadioDispatch()
    {
        const double totalSec = 0.52;
        var buf = new double[(int)Math.Round(totalSec * SampleRateHz)];

        // Two crisp trunked-radio PTT chirps (1240 Hz -> 1560 Hz) followed by a brief 980 Hz dispatch ack pip.
        (double StartSec, double DurSec, double FreqHz, double Gain)[] pips =
        [
            (0.015, 0.085, 1240.0, 0.78),
            (0.125, 0.085, 1560.0, 0.84),
            (0.245, 0.140, 1320.0, 0.72)
        ];

        foreach (var (startSec, durSec, freq, gain) in pips)
        {
            int startIdx = (int)Math.Round(startSec * SampleRateHz);
            int len = (int)Math.Round(durSec * SampleRateHz);
            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                double t = i / (double)SampleRateHz;
                double tone = 0.76 * Math.Sin(TwoPi * freq * t)
                    + 0.18 * Math.Sin(TwoPi * (freq * 2.0) * t)
                    + 0.06 * Math.Sin(TwoPi * (freq * 3.0) * t);
                double env = TrapezoidEnvelope(i, len, attackMs: 4, releaseMs: 12);
                buf[startIdx + i] += env * gain * tone;
            }
        }

        return NormalizePeak(buf, 0.82);
    }

    // -------------------------------------------------------------------------
    // 4. [P8] HV Circuit Breaker Trip — Heavy SF6 Mechanical Snap + Relay Horn
    // -------------------------------------------------------------------------
    private static double[] SynthHvBreakerTripRelay()
    {
        const double totalSec = 0.96;
        var buf = new double[(int)(totalSec * SampleRateHz)];
        var rng = new DeterministicNoise(0xB4EA7E11UL);

        // Phase 1 (0..85ms): Heavy 138 kV SF6 breaker spring-release THUNK-CLACK
        int snapLen = (int)(0.085 * SampleRateHz);
        double thumpPhase = 0.0;
        for (int i = 0; i < snapLen; i++)
        {
            double t = i / (double)SampleRateHz;
            double thumpFreq = 125.0 * Math.Exp(-t * 18.0) + 48.0;
            thumpPhase += TwoPi * thumpFreq / SampleRateHz;
            double thump = Math.Sin(thumpPhase) * Math.Exp(-t * 28.0);
            double clackNoise = rng.NextSigned() * Math.Exp(-t * 95.0);
            double metallic = Math.Sin(TwoPi * 1680.0 * t) * Math.Exp(-t * 110.0);
            buf[i] = (0.68 * thump) + (0.45 * clackNoise) + (0.22 * metallic);
        }

        // Phase 2 (110ms..860ms): Two-stage substation protective relay drop-out buzz (440 Hz -> 330 Hz)
        AddRelayStage(buf, startSec: 0.11, durationSec: 0.34, baseFreq: 440.0);
        AddRelayStage(buf, startSec: 0.49, durationSec: 0.37, baseFreq: 330.0);

        return NormalizePeak(buf, 0.87);
    }

    private static void AddRelayStage(double[] buf, double startSec, double durationSec, double baseFreq)
    {
        int startIdx = (int)(startSec * SampleRateHz);
        int len = (int)(durationSec * SampleRateHz);
        for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
        {
            double t = i / (double)SampleRateHz;
            double relayBuzz =
                0.56 * Math.Sin(TwoPi * baseFreq * t) +
                0.30 * Math.Sin(TwoPi * baseFreq * 2.0 * t) +
                0.20 * Math.Sin(TwoPi * baseFreq * 3.0 * t) +
                0.15 * Math.Sin(TwoPi * 60.0 * t); // Subtle 60 Hz substation hum undertone
            double env = TrapezoidEnvelope(i, len, attackMs: 10, releaseMs: 25);
            buf[startIdx + i] += env * 0.72 * SoftClip(relayBuzz, 1.3);
        }
    }

    // -------------------------------------------------------------------------
    // 5. [P8] Security & OT-IDS Intrusion — Gritty Electronic Growl (2 Pulses)
    // -------------------------------------------------------------------------
    private static double[] SynthSecurityElectronicGrowl()
    {
        const double pulseSec = 0.34;
        const double gapSec = 0.135;
        const int pulses = 2;
        double totalSec = (pulses * pulseSec) + gapSec + 0.08;
        var buf = new double[(int)(totalSec * SampleRateHz)];

        for (int p = 0; p < pulses; p++)
        {
            int startIdx = (int)(p * (pulseSec + gapSec) * SampleRateHz);
            int len = (int)(pulseSec * SampleRateHz);
            double carrierPhase = 0.0;
            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                double t = i / (double)SampleRateHz;
                double tNorm = i / (double)len;

                // FM + ring-mod electronic growl: dark 148 Hz carrier modulated at 28 Hz
                double lfo = Math.Sin(TwoPi * 28.0 * t);
                double instFreq = 148.0 - (14.0 * tNorm) + (38.0 * lfo);
                carrierPhase += TwoPi * instFreq / SampleRateHz;

                double ring = 0.65 + (0.35 * Math.Sign(Math.Sin(TwoPi * 28.0 * t)));
                double harmonicGrit =
                    0.55 * Math.Sin(carrierPhase) +
                    0.40 * Math.Sin(2.0 * carrierPhase) +
                    0.28 * Math.Sin(3.0 * carrierPhase) +
                    0.18 * Math.Sin(4.0 * carrierPhase);
                double env = TrapezoidEnvelope(i, len, attackMs: 16, releaseMs: 36);
                buf[startIdx + i] += env * ring * SoftClip(harmonicGrit, 1.7);
            }
        }

        return NormalizePeak(buf, 0.86);
    }

    // -------------------------------------------------------------------------
    // 6. [P7] Severe Weather Emergency — Dual-Tone Broadcast Attention Swell
    // -------------------------------------------------------------------------
    private static double[] SynthSevereWeatherSwell()
    {
        const double pulseSec = 0.42;
        const double gapSec = 0.16;
        const int pulses = 2;
        double totalSec = (pulses * pulseSec) + gapSec + 0.08;
        var buf = new double[(int)(totalSec * SampleRateHz)];

        for (int p = 0; p < pulses; p++)
        {
            int startIdx = (int)(p * (pulseSec + gapSec) * SampleRateHz);
            int len = (int)(pulseSec * SampleRateHz);
            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                double t = i / (double)SampleRateHz;
                // Classic weather-alert dual attention interval (853 Hz + 960 Hz), softened for pleasant control-room clarity
                double dual =
                    0.48 * Math.Sin(TwoPi * 853.0 * t) +
                    0.48 * Math.Sin(TwoPi * 960.0 * t) +
                    0.10 * Math.Sin(TwoPi * 426.5 * t);
                double env = TrapezoidEnvelope(i, len, attackMs: 38, releaseMs: 55);
                buf[startIdx + i] += env * dual;
            }
        }

        return NormalizePeak(buf, 0.80);
    }

    // -------------------------------------------------------------------------
    // 7. [P7] Critical Equipment / System Fault — Alternating High/Low Pitch
    // -------------------------------------------------------------------------
    private static double[] SynthCriticalAlternatingHiLo()
    {
        const double stepSec = 0.17;
        const int steps = 6; // 3 full High (880 Hz) / Low (620 Hz) cycles
        double totalSec = (steps * stepSec) + 0.06;
        var buf = new double[(int)(totalSec * SampleRateHz)];
        double phase = 0.0;

        for (int s = 0; s < steps; s++)
        {
            double freq = (s % 2 == 0) ? 880.0 : 620.0;
            int startIdx = (int)(s * stepSec * SampleRateHz);
            int len = (int)(stepSec * SampleRateHz);
            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                phase += TwoPi * freq / SampleRateHz;
                // Crisp industrial annunciator timbre (blended fundamental + odd harmonics)
                double sig = 0.68 * Math.Sin(phase) + 0.24 * Math.Sin(3.0 * phase) + 0.10 * Math.Sin(5.0 * phase);
                double env = TrapezoidEnvelope(i, len, attackMs: 7, releaseMs: 12);
                buf[startIdx + i] = env * SoftClip(sig, 1.2);
            }
        }

        return NormalizePeak(buf, 0.84);
    }

    // -------------------------------------------------------------------------
    // 8. [P5] Warning / Caution Advisory — Long Steady Warm Tone
    // -------------------------------------------------------------------------
    private static double[] SynthWarningLongTone()
    {
        const double totalSec = 0.86;
        int len = (int)(totalSec * SampleRateHz);
        var buf = new double[len];

        for (int i = 0; i < len; i++)
        {
            double t = i / (double)SampleRateHz;
            double sig =
                0.76 * Math.Sin(TwoPi * 640.0 * t) +
                0.18 * Math.Sin(TwoPi * 960.0 * t) +
                0.06 * Math.Sin(TwoPi * 1280.0 * t);
            double env = TrapezoidEnvelope(i, len, attackMs: 22, releaseMs: 95);
            buf[i] = env * sig;
        }

        return NormalizePeak(buf, 0.78);
    }

    // -------------------------------------------------------------------------
    // 9. [P3] Informational Advisory — Short Non-Intrusive Electronic Bell
    // -------------------------------------------------------------------------
    private static double[] SynthInfoElectronicBell()
    {
        const double totalSec = 0.30;
        int len = (int)(totalSec * SampleRateHz);
        var buf = new double[len];

        for (int i = 0; i < len; i++)
        {
            double t = i / (double)SampleRateHz;
            double attack = Math.Min(1.0, t / 0.005);
            double decayMain = Math.Exp(-t * 14.5);
            double decayOvertone = Math.Exp(-t * 26.0);
            double bell =
                0.78 * Math.Sin(TwoPi * 1046.5 * t) * decayMain +
                0.24 * Math.Sin(TwoPi * 2093.0 * t) * decayOvertone +
                0.08 * Math.Sin(TwoPi * 3139.5 * t) * Math.Exp(-t * 38.0);
            buf[i] = attack * bell;
        }

        return NormalizePeak(buf, 0.72);
    }

    // -------------------------------------------------------------------------
    // 10. [CH-B] Manual Breaker / LOTO Switch — Mechanical Switchgear Clunk
    // -------------------------------------------------------------------------
    private static double[] SynthBreakerMechanicalClunk()
    {
        const double totalSec = 0.11;
        int len = (int)(totalSec * SampleRateHz);
        var buf = new double[len];
        var rng = new DeterministicNoise(0xC10C4B77UL);
        double phase = 0.0;

        for (int i = 0; i < len; i++)
        {
            double t = i / (double)SampleRateHz;
            double freq = 115.0 * Math.Exp(-t * 22.0) + 52.0;
            phase += TwoPi * freq / SampleRateHz;
            double thump = 0.75 * Math.Sin(phase) * Math.Exp(-t * 36.0);
            double latchSnap = (t < 0.020)
                ? (0.42 * rng.NextSigned() * Math.Exp(-t * 140.0) + 0.25 * Math.Sin(TwoPi * 1950.0 * t) * Math.Exp(-t * 160.0))
                : 0.0;
            buf[i] = thump + latchSnap;
        }

        return NormalizePeak(buf, 0.82);
    }

    // -------------------------------------------------------------------------
    // 11. [CH-B] Alarm ACK / Silence — Soft Control-Panel Confirmation Click
    // -------------------------------------------------------------------------
    private static double[] SynthInboxMessageRisingFifth()
    {
        // Locked Rev 6 Option A: soft rising fifth (587.33 Hz D5 -> 880 Hz A5 warm sine bell).
        const double totalSec = 0.48;
        var buf = new double[(int)Math.Round(totalSec * SampleRateHz)];

        static void AddBell(double[] target, double freqHz, double startSec, double durSec, double gain)
        {
            int startIdx = (int)Math.Round(startSec * SampleRateHz);
            int len = (int)Math.Round(durSec * SampleRateHz);
            for (int i = 0; i < len && (startIdx + i) < target.Length; i++)
            {
                double t = i / (double)SampleRateHz;
                double attack = Math.Min(1.0, t / 0.008);
                double decay = Math.Exp(-t * (6.2 / durSec));
                double env = attack * decay;
                target[startIdx + i] += env * gain * Math.Sin(TwoPi * freqHz * t);
            }
        }

        AddBell(buf, 587.33, 0.00, 0.24, 0.55);
        AddBell(buf, 880.00, 0.10, 0.34, 0.50);
        return NormalizePeak(buf, 0.78);
    }

    private static double[] SynthAckTactileClick()
    {
        const double totalSec = 0.055;
        int len = (int)(totalSec * SampleRateHz);
        var buf = new double[len];

        for (int i = 0; i < len; i++)
        {
            double t = i / (double)SampleRateHz;
            double attack = Math.Min(1.0, t / 0.0025);
            double decay = Math.Exp(-t * 88.0);
            double click = 0.75 * Math.Sin(TwoPi * 1320.0 * t) + 0.25 * Math.Sin(TwoPi * 2640.0 * t);
            buf[i] = attack * decay * click;
        }

        return NormalizePeak(buf, 0.68);
    }

    // -------------------------------------------------------------------------
    // Helpers & RIFF WAVE Encoder
    // -------------------------------------------------------------------------
    private static double TrapezoidEnvelope(int idx, int totalLen, double attackMs, double releaseMs)
    {
        int attackSamples = Math.Max(1, (int)(attackMs * SampleRateHz / 1000.0));
        int releaseSamples = Math.Max(1, (int)(releaseMs * SampleRateHz / 1000.0));

        if (idx < attackSamples)
        {
            return idx / (double)attackSamples;
        }

        int remaining = totalLen - 1 - idx;
        if (remaining < releaseSamples)
        {
            return Math.Max(0.0, remaining / (double)releaseSamples);
        }

        return 1.0;
    }

    // -------------------------------------------------------------------------
    // 12. [STARTUP] SCADA Control Room Power-On Telemetry Link-Up Chime (1.55s)
    // -------------------------------------------------------------------------
    private static double[] SynthStartupChime()
    {
        const double totalSec = 1.55;
        var buf = new double[(int)(totalSec * SampleRateHz)];

        // Subtle console relay energize click at t = 0.02s
        int clickStart = (int)(0.02 * SampleRateHz);
        int clickLen = (int)(0.032 * SampleRateHz);
        for (int i = 0; i < clickLen && (clickStart + i) < buf.Length; i++)
        {
            double t = i / (double)SampleRateHz;
            double env = Math.Exp(-t * 115.0);
            buf[clickStart + i] += env * 0.24 * Math.Sin(TwoPi * 240.0 * t);
        }

        // Three-note ascending clean control-room harmonic triad (D4 -> A4 -> D5 + warm fifth shimmer)
        (double StartSec, double DurSec, double FreqHz, double Amp)[] notes =
        [
            (0.06, 0.55, 293.66, 0.42),
            (0.24, 0.62, 440.00, 0.48),
            (0.44, 1.05, 587.33, 0.58),
            (0.44, 1.05, 880.00, 0.22)
        ];

        foreach (var note in notes)
        {
            int startIdx = (int)(note.StartSec * SampleRateHz);
            int len = (int)(note.DurSec * SampleRateHz);
            for (int i = 0; i < len && (startIdx + i) < buf.Length; i++)
            {
                double t = i / (double)SampleRateHz;
                double attack = Math.Min(1.0, t / 0.018);
                double decay = Math.Exp(-t * (note.DurSec > 0.8 ? 2.6 : 4.8));
                double env = attack * decay;
                double tone =
                    0.74 * Math.Sin(TwoPi * note.FreqHz * t) +
                    0.20 * Math.Sin(TwoPi * note.FreqHz * 2.0 * t) +
                    0.06 * Math.Sin(TwoPi * note.FreqHz * 3.0 * t);
                buf[startIdx + i] += note.Amp * env * tone;
            }
        }

        return NormalizePeak(buf, 0.80);
    }

    private static double SoftClip(double value, double drive) => Math.Tanh(value * drive) / Math.Tanh(drive);

    private static double[] NormalizePeak(double[] samples, double targetPeak)
    {
        double maxAbs = 0.0;
        for (int i = 0; i < samples.Length; i++)
        {
            double a = Math.Abs(samples[i]);
            if (a > maxAbs) maxAbs = a;
        }

        if (maxAbs > 1e-6)
        {
            double scale = targetPeak / maxAbs;
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] *= scale;
            }
        }

        return samples;
    }

    private static byte[] EncodePcm16MonoWav(double[] samples)
    {
        int dataBytes = samples.Length * (BitsPerSample / 8) * Channels;
        int byteRate = SampleRateHz * Channels * (BitsPerSample / 8);
        short blockAlign = (short)(Channels * (BitsPerSample / 8));

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);               // PCM format chunk size
        bw.Write((short)1);         // AudioFormat = 1 (uncompressed PCM)
        bw.Write(Channels);
        bw.Write(SampleRateHz);
        bw.Write(byteRate);
        bw.Write(blockAlign);
        bw.Write(BitsPerSample);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);

        for (int i = 0; i < samples.Length; i++)
        {
            double clamped = Math.Clamp(samples[i], -1.0, 1.0);
            short pcm = (short)Math.Round(clamped * short.MaxValue);
            bw.Write(pcm);
        }

        bw.Flush();
        return ms.ToArray();
    }

    private struct DeterministicNoise(ulong seed)
    {
        private ulong _state = seed;

        public double NextSigned()
        {
            _state ^= _state >> 12;
            _state ^= _state << 25;
            _state ^= _state >> 27;
            ulong raw = _state * 2685821657736338717UL;
            return ((raw >> 11) * (1.0 / (1UL << 53))) * 2.0 - 1.0;
        }
    }
}
