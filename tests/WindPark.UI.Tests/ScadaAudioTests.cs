using System.IO;
using System.Security.Cryptography;
using System.Text;
using WindPark.Contracts.Common;
using WindPark.UI.Audio;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class ScadaAudioTests
{
    private sealed record PlayRecord(ScadaAudioPlaybackSlot Slot, string FilePath, double Volume01);

    private sealed class RecordingAudioBackend : IScadaAudioBackend
    {
        public List<PlayRecord> Plays { get; } = new();
        public List<ScadaAudioPlaybackSlot> Stops { get; } = new();
        public int StopAllCount { get; private set; }

        public void Play(ScadaAudioPlaybackSlot slot, string wavFilePath, double volume01)
        {
            Plays.Add(new PlayRecord(slot, wavFilePath, volume01));
        }

        public void Stop(ScadaAudioPlaybackSlot slot)
        {
            Stops.Add(slot);
        }

        public void StopAll()
        {
            StopAllCount++;
        }

        public void Dispose()
        {
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"windpark-audio-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static EventEnvelope MakeAlarm(string eventId, string alarmCode, AlarmSeverity severity, string eventType = "TEST_EVENT") =>
        TestEventFactory.Create(
            EventId: eventId,
            Tick: 100,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            EventType: eventType,
            Severity: severity,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: $"Test alarm {alarmCode}");

    [Fact]
    public void Synthesizer_ProducesValidDistinctDeterministicPcmWavBuffers_ForAll11Sounds()
    {
        Assert.Equal(15, ScadaAudioCatalog.All.Count);

        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var def in ScadaAudioCatalog.All)
        {
            byte[] wav1 = ScadaPcmToneSynthesizer.SynthesizeWavBytes(def.SoundId);
            byte[] wav2 = ScadaPcmToneSynthesizer.SynthesizeWavBytes(def.SoundId);

            // Deterministic synthesis
            Assert.Equal(wav1, wav2);

            // Valid RIFF WAVE PCM 16-bit mono 44.1 kHz header
            Assert.True(wav1.Length > 440, $"WAV buffer for {def.Key} too small.");
            Assert.Equal("RIFF", Encoding.ASCII.GetString(wav1, 0, 4));
            Assert.Equal("WAVE", Encoding.ASCII.GetString(wav1, 8, 4));
            Assert.Equal("fmt ", Encoding.ASCII.GetString(wav1, 12, 4));
            Assert.Equal((short)1, BitConverter.ToInt16(wav1, 20)); // PCM
            Assert.Equal((short)1, BitConverter.ToInt16(wav1, 22)); // Mono
            Assert.Equal(44100, BitConverter.ToInt32(wav1, 24));    // 44.1 kHz
            Assert.Equal((short)16, BitConverter.ToInt16(wav1, 34)); // 16-bit
            Assert.Equal("data", Encoding.ASCII.GetString(wav1, 36, 4));

            int dataBytes = BitConverter.ToInt32(wav1, 40);
            Assert.Equal(wav1.Length - 44, dataBytes);

            // Non-silent audio payload
            short peak = 0;
            for (int offset = 44; offset + 1 < wav1.Length; offset += 2)
            {
                short sample = BitConverter.ToInt16(wav1, offset);
                int abs = sample == short.MinValue ? short.MaxValue : Math.Abs((int)sample);
                if (abs > peak) peak = (short)abs;
            }
            Assert.True(peak > 10000, $"Peak sample for {def.Key} unexpectedly quiet ({peak}).");

            string hash = Convert.ToHexString(SHA256.HashData(wav1));
            Assert.True(hashes.Add(hash), $"Sound {def.Key} produced a duplicate waveform hash.");
        }
    }

    [Fact]
    public void AssetResolver_Enforces3TierPriority_ValidatesWavUploads_AndSupportsRevertAndExport()
    {
        string root = CreateTempDir();
        try
        {
            string userDir = Path.Combine(root, "user-audio");
            string packDir = Path.Combine(root, "pack-audio");
            string cacheDir = Path.Combine(root, "audio-cache");
            string exportDir = Path.Combine(root, "exported");

            var resolver = new ScadaAudioAssetResolver(userDir, packDir, cacheDir);

            // Tier 3: Built-in synth cache fallback
            var tier3 = resolver.Resolve(ScadaAudioSoundId.FIRE_EMERGENCY);
            Assert.Equal(ScadaAudioSourceKind.BUILTIN_SYNTH, tier3.SourceKind);
            Assert.True(File.Exists(tier3.FilePath));

            // Tier 2: Distributed pack override takes priority over built-in synth
            Directory.CreateDirectory(packDir);
            byte[] validWav = ScadaPcmToneSynthesizer.SynthesizeWavBytes(ScadaAudioSoundId.INFO_ADVISORY);
            string packFirePath = Path.Combine(packDir, "fire_emergency.wav");
            File.WriteAllBytes(packFirePath, validWav);

            var tier2 = resolver.Resolve(ScadaAudioSoundId.FIRE_EMERGENCY);
            Assert.Equal(ScadaAudioSourceKind.PACK_WAV, tier2.SourceKind);
            Assert.Equal(packFirePath, tier2.FilePath);

            // Invalid upload rejected without creating Tier 1 override
            string fakeFile = Path.Combine(root, "not-a-wav.wav");
            File.WriteAllText(fakeFile, "THIS IS NOT A RIFF WAVE FILE CONTENT LONGER THAN 44 BYTES.......");
            Assert.False(resolver.TryInstallUserWav(ScadaAudioSoundId.FIRE_EMERGENCY, fakeFile, out string err));
            Assert.Contains("RIFF WAVE", err, StringComparison.OrdinalIgnoreCase);

            // Tier 1: Valid user upload overrides Tier 2 pack WAV
            string uploadSrc = Path.Combine(root, "my-custom-fire.wav");
            File.WriteAllBytes(uploadSrc, ScadaPcmToneSynthesizer.SynthesizeWavBytes(ScadaAudioSoundId.WARNING_ALARM));
            Assert.True(resolver.TryInstallUserWav(ScadaAudioSoundId.FIRE_EMERGENCY, uploadSrc, out _));

            var tier1 = resolver.Resolve(ScadaAudioSoundId.FIRE_EMERGENCY);
            Assert.Equal(ScadaAudioSourceKind.USER_WAV, tier1.SourceKind);
            Assert.StartsWith(userDir, tier1.FilePath, StringComparison.OrdinalIgnoreCase);

            // Revert removes Tier 1 and cleanly falls back to Tier 2 pack WAV
            Assert.True(resolver.RemoveUserWav(ScadaAudioSoundId.FIRE_EMERGENCY, out _));
            var afterRevert = resolver.Resolve(ScadaAudioSoundId.FIRE_EMERGENCY);
            Assert.Equal(ScadaAudioSourceKind.PACK_WAV, afterRevert.SourceKind);

            // Export built-in WAVs writes all 15 valid files
            int exported = resolver.ExportBuiltInWavs(exportDir);
            Assert.Equal(15, exported);
            foreach (var def in ScadaAudioCatalog.All)
            {
                string exportedFile = Path.Combine(exportDir, def.WavFileName);
                Assert.True(File.Exists(exportedFile));
                Assert.True(ScadaPcmToneSynthesizer.TryValidateWavFile(exportedFile, out _));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AlarmClassifier_MapsAllMajorEmergenciesSecurityWeatherCriticalWarningAndInfoAccurately()
    {
        Assert.Equal(
            (ScadaAudioSoundId.LOCKDOWN_ARMED_THREAT, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e1", "SEC-902", AlarmSeverity.EMERGENCY, "SECURITY_ARMED_INTRUDER_LOCKDOWN"))));

        Assert.Equal(
            (ScadaAudioSoundId.FIRE_EMERGENCY, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e2", "FIRE-901", AlarmSeverity.EMERGENCY, "TURBINE_NACELLE_FIRE"))));

        Assert.Equal(
            (ScadaAudioSoundId.FIRE_EMERGENCY, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e3", "FIRE-904", AlarmSeverity.EMERGENCY))));

        Assert.Equal(
            (ScadaAudioSoundId.EMS_LIFE_SAFETY, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e4", "EMS-910", AlarmSeverity.EMERGENCY, "LOTO_BREACH_EMERGENCY"))));

        Assert.Equal(
            (ScadaAudioSoundId.EMS_LIFE_SAFETY, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e4b", "EMERG-401", AlarmSeverity.CRITICAL, "TURBINE_EMERGENCY_STOP_LOCKOUT"))));

        Assert.Equal(
            (ScadaAudioSoundId.WARNING_ALARM, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e4c", "BRAKE-201", AlarmSeverity.WARNING, "TURBINE_EMERGENCY_STOP"))));

        Assert.Equal(
            (ScadaAudioSoundId.HV_BREAKER_TRIP, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e5", "GRID-401", AlarmSeverity.CRITICAL, "GRID_POI_BLACKOUT_DEBUG"))));

        Assert.Equal(
            (ScadaAudioSoundId.CRITICAL_ALARM, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e6", "ELEC-402", AlarmSeverity.CRITICAL, "TURBINE_GROUND_FAULT_TRIP"))));

        Assert.Equal(
            (ScadaAudioSoundId.SECURITY_INTRUSION, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e7", "SEC-408", AlarmSeverity.CRITICAL, "TURBINE_DOOR_FORCED_TAMPER"))));

        Assert.Equal(
            (ScadaAudioSoundId.SECURITY_INTRUSION, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e8", "CYB-402", AlarmSeverity.CRITICAL, "SUBSTATION_OT_CYBER_INTRUSION"))));

        Assert.Equal(
            (ScadaAudioSoundId.SECURITY_INTRUSION, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e9", "SEC-206", AlarmSeverity.WARNING))));

        Assert.Equal(
            (ScadaAudioSoundId.SEVERE_WEATHER_EMERGENCY, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e10", "WX-403", AlarmSeverity.CRITICAL, "EXTREME_FLOODING_ALERT"))));

        Assert.Equal(
            (ScadaAudioSoundId.CRITICAL_ALARM, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e11", "GEAR-401", AlarmSeverity.CRITICAL))));

        Assert.Equal(
            (ScadaAudioSoundId.WARNING_ALARM, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e12", "GEAR-201", AlarmSeverity.WARNING))));

        Assert.Equal(
            (ScadaAudioSoundId.INFO_ADVISORY, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("e13", "MAINT-101", AlarmSeverity.INFO))));

        // Only SYS-9xx supervision faults sound the repeating critical horn; routine SYS-1xx/2xx stay non-repeating.
        Assert.Equal(
            (ScadaAudioSoundId.CRITICAL_ALARM, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("sys901", "SYS-901", AlarmSeverity.CRITICAL))));
        Assert.Equal(
            (ScadaAudioSoundId.CRITICAL_ALARM, true),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("sys902", "SYS-902", AlarmSeverity.CRITICAL))));
        Assert.Equal(
            (ScadaAudioSoundId.INFO_ADVISORY, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("sys110", "SYS-110", AlarmSeverity.INFO))));
        Assert.Equal(
            (ScadaAudioSoundId.INFO_ADVISORY, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("sys112", "SYS-112", AlarmSeverity.INFO))));
        Assert.Equal(
            (ScadaAudioSoundId.INFO_ADVISORY, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("sys210", "SYS-210", AlarmSeverity.ADVISORY))));
        Assert.Equal(
            (ScadaAudioSoundId.INFO_ADVISORY, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("sys212", "SYS-212", AlarmSeverity.ADVISORY))));
        Assert.Equal(
            (ScadaAudioSoundId.WARNING_ALARM, false),
            ToTuple(ScadaAlarmAudioClassifier.Classify(MakeAlarm("sys211", "SYS-211", AlarmSeverity.WARNING))));

        static (ScadaAudioSoundId, bool) ToTuple(AlarmAudioClassification c) => (c.SoundId, c.RepeatsWhenActive);
    }

    [Fact]
    public void Annunciator_StartsPreExistingSaveAlarmsSilenced_PreemptsHigherPriority_AndStepsDownOnAck()
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            var store = new UserSettingsStore(Path.Combine(root, "user-settings.json"));
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(root, "user"),
                Path.Combine(root, "pack"),
                Path.Combine(root, "cache"));

            using var svc = new ScadaAudioService(store, resolver, backend, () => now, enableDispatcherTimer: false);

            // 1. Initial snapshot on save resume has an existing FIRE alarm -> starts horn-silenced (no blaring on load!)
            var oldFire = MakeAlarm("old-fire", "FIRE-901", AlarmSeverity.EMERGENCY);
            svc.ProcessSnapshotAlarms([oldFire]);
            Assert.Empty(backend.Plays);
            Assert.False(svc.HasActiveUnsilencedHorn);

            // 2. New WARNING arrives -> plays warning_alarm
            var warn = MakeAlarm("w-1", "GEAR-201", AlarmSeverity.WARNING);
            svc.ProcessSnapshotAlarms([warn, oldFire]);
            Assert.Single(backend.Plays);
            Assert.EndsWith("warning_alarm.wav", backend.Plays[^1].FilePath, StringComparison.OrdinalIgnoreCase);

            // 3. 200ms later, new FIRE-902 (P9) + GEAR-401 (P7) arrive together -> P9 preempts warning and wins!
            now = now.AddMilliseconds(200);
            var newFire = MakeAlarm("fire-2", "FIRE-902", AlarmSeverity.EMERGENCY);
            var critGear = MakeAlarm("gear-crit", "GEAR-401", AlarmSeverity.CRITICAL);
            svc.ProcessSnapshotAlarms([newFire, critGear, warn, oldFire]);
            Assert.Equal(2, backend.Plays.Count);
            Assert.EndsWith("fire_emergency.wav", backend.Plays[^1].FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(svc.HasActiveUnsilencedHorn);

            // 4. Lower-priority INFO arriving during active P9 fire horn does NOT interrupt Channel A!
            now = now.AddMilliseconds(300);
            var info = MakeAlarm("info-1", "MAINT-101", AlarmSeverity.INFO);
            svc.ProcessSnapshotAlarms([info, newFire, critGear, warn, oldFire]);
            Assert.Equal(2, backend.Plays.Count);

            // 5. Acknowledge ONLY the P9 fire -> annunciator steps down cleanly to remaining P7 GEAR-401 horn!
            now = now.AddSeconds(1);
            svc.NotifyAlarmsAcknowledged(["fire-2"]);
            svc.ProcessSnapshotAlarms([info, critGear, warn, oldFire]);
            Assert.True(svc.HasActiveUnsilencedHorn);
            Assert.Contains("Critical Equipment", svc.ActiveHornDisplayName, StringComparison.OrdinalIgnoreCase);

            // Advance past P7 repeat cadence (4.5s) -> P7 critical_alarm pulses cleanly on Channel A!
            now = now.AddSeconds(5);
            svc.EvaluateRepeatingCadence();
            var channelAPlays = backend.Plays.Where(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR).ToList();
            Assert.Equal(3, channelAPlays.Count);
            Assert.EndsWith("critical_alarm.wav", channelAPlays[^1].FilePath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Annunciator_SilenceReRingsOnNewAlarm_AndIncidentMuteHoldsChannelAOnlyThenResumes()
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            var store = new UserSettingsStore(Path.Combine(root, "user-settings.json"));
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(root, "user"),
                Path.Combine(root, "pack"),
                Path.Combine(root, "cache"));

            using var svc = new ScadaAudioService(store, resolver, backend, () => now, enableDispatcherTimer: false);
            svc.ProcessSnapshotAlarms([]); // Init empty session

            // New Fire alarm rings
            var fire = MakeAlarm("f1", "FIRE-901", AlarmSeverity.EMERGENCY);
            svc.ProcessSnapshotAlarms([fire]);
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);

            // SILENCE HORN -> stops f1 repeats (plays ACK click on Channel B)
            svc.SilenceActiveHorns();
            Assert.False(svc.HasActiveUnsilencedHorn);
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_B_TACTILE);

            now = now.AddSeconds(10);
            svc.EvaluateRepeatingCadence();
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);

            // Brand-new HV Breaker Trip arrives -> re-rings immediately!
            var trip = MakeAlarm("g1", "GRID-401", AlarmSeverity.CRITICAL);
            svc.ProcessSnapshotAlarms([trip, fire]);
            Assert.Equal(2, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));
            Assert.True(svc.HasActiveUnsilencedHorn);

            // Engage manual MUTE ALARMS (Ctrl+M) -> holds Channel A even on new P10 Lockdown, while Channel B stays active!
            svc.SetIncidentMuted(true);
            Assert.True(svc.IsIncidentMuted);

            now = now.AddSeconds(2);
            var lockdown = MakeAlarm("sec-lock", "SEC-902", AlarmSeverity.EMERGENCY, "SECURITY_ARMED_INTRUDER_LOCKDOWN");
            svc.ProcessSnapshotAlarms([lockdown, trip, fire]);
            now = now.AddSeconds(10);
            svc.EvaluateRepeatingCadence();
            Assert.Equal(2, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR));

            // Channel B tactile breaker switch click still plays while Channel A is muted!
            svc.PlayBreakerSwitchCue();
            Assert.Equal(2, backend.Plays.Count(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_B_TACTILE));
            Assert.EndsWith("ui_breaker_switch.wav", backend.Plays[^1].FilePath, StringComparison.OrdinalIgnoreCase);

            // Re-establish audible warnings -> active unsilenced P10 Lockdown horn immediately resumes!
            svc.SetIncidentMuted(false);
            Assert.False(svc.IsIncidentMuted);
            var channelAPlays = backend.Plays.Where(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR).ToList();
            Assert.Equal(3, channelAPlays.Count);
            Assert.EndsWith("lockdown_armed_threat.wav", channelAPlays[^1].FilePath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UserSettingsStore_AndSettingsViewModel_PersistPerSoundEnableVolumeAndResetDefaults()
    {
        string root = CreateTempDir();
        try
        {
            string settingsPath = Path.Combine(root, "user-settings.json");
            var store = new UserSettingsStore(settingsPath);
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(root, "user"),
                Path.Combine(root, "pack"),
                Path.Combine(root, "cache"));
            var backend = new RecordingAudioBackend();

            using (var svc = new ScadaAudioService(store, resolver, backend, enableDispatcherTimer: false))
            {
                var settingsVm = new SettingsViewModel(svc);
                Assert.Equal(3, settingsVm.Sections.Count);
                Assert.Equal("audio", settingsVm.Sections[0].SectionId);
                Assert.Equal(12, settingsVm.AudioSection.AlarmSounds.Count);
                Assert.Equal(3, settingsVm.AudioSection.TactileSounds.Count);

                settingsVm.AudioSection.MasterVolumePct = 50;
                var infoRow = settingsVm.AudioSection.AlarmSounds.Single(r => r.SoundId == ScadaAudioSoundId.INFO_ADVISORY);
                infoRow.Enabled = false;

                var fireRow = settingsVm.AudioSection.AlarmSounds.Single(r => r.SoundId == ScadaAudioSoundId.FIRE_EMERGENCY);
                fireRow.VolumePct = 80;
                settingsVm.AudioSection.PreviewRow(fireRow);

                // Preview volume = 50% master * 80% fire = 0.40
                Assert.Single(backend.Plays);
                Assert.Equal(ScadaAudioPlaybackSlot.PREVIEW, backend.Plays[0].Slot);
                Assert.InRange(backend.Plays[0].Volume01, 0.39, 0.41);
            }

            // Reload fresh store and verify persistence
            var reloaded = store.Load();
            Assert.Equal(50, reloaded.Audio.MasterVolumePct);
            Assert.False(reloaded.Audio.GetSoundSetting(ScadaAudioSoundId.INFO_ADVISORY).Enabled);
            Assert.Equal(80, reloaded.Audio.GetSoundSetting(ScadaAudioSoundId.FIRE_EMERGENCY).VolumePct);

            // Disabled info_advisory does not play, while enabled warning_alarm still plays!
            var backend2 = new RecordingAudioBackend();
            using var svc2 = new ScadaAudioService(store, resolver, backend2, enableDispatcherTimer: false);
            svc2.ProcessSnapshotAlarms([]);
            svc2.ProcessSnapshotAlarms([MakeAlarm("i1", "MAINT-101", AlarmSeverity.INFO)]);
            Assert.Empty(backend2.Plays);

            svc2.ProcessSnapshotAlarms([MakeAlarm("w1", "GEAR-201", AlarmSeverity.WARNING)]);
            Assert.Single(backend2.Plays);
            Assert.EndsWith("warning_alarm.wav", backend2.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void GeneralEvacuationKlaxon_MatchesExactAnsiS341Temporal3Envelope_AndTriggersImmediatelyWhilePaused()
    {
        // 1. Verify synthesized PCM16 WAV matches exact ANSI S3.41 cycle:
        //    0.5s ON, 0.5s OFF, 0.5s ON, 0.5s OFF, 0.5s ON, 1.5s OFF = 4.000s total.
        byte[] wav = ScadaPcmToneSynthesizer.SynthesizeWavBytes(ScadaAudioSoundId.GENERAL_EVACUATION_ALARM);
        int dataBytes = BitConverter.ToInt32(wav, 40);
        int sampleCount = dataBytes / 2;
        Assert.Equal(ScadaPcmToneSynthesizer.SampleRateHz * 4, sampleCount);

        double WindowPeak(double startSec, double endSec)
        {
            int s0 = (int)(startSec * ScadaPcmToneSynthesizer.SampleRateHz);
            int s1 = Math.Min(sampleCount, (int)(endSec * ScadaPcmToneSynthesizer.SampleRateHz));
            double peak = 0.0;
            for (int i = s0; i < s1; i++)
            {
                short sample = BitConverter.ToInt16(wav, 44 + (i * 2));
                peak = Math.Max(peak, Math.Abs(sample) / 32768.0);
            }
            return peak;
        }

        // Three 0.5s ON phases
        Assert.True(WindowPeak(0.05, 0.45) > 0.5);
        Assert.True(WindowPeak(1.05, 1.45) > 0.5);
        Assert.True(WindowPeak(2.05, 2.45) > 0.5);

        // Exact OFF gaps (0.5s, 0.5s, 1.5s)
        Assert.Equal(0.0, WindowPeak(0.51, 0.99));
        Assert.Equal(0.0, WindowPeak(1.51, 1.99));
        Assert.Equal(0.0, WindowPeak(2.51, 3.99));

        // 2. Verify EMERG-400 classifies as P11 GENERAL_EVACUATION_ALARM and immediate trigger works even while paused!
        var emergEv = MakeAlarm("emerg-400-t1", "EMERG-400", AlarmSeverity.CRITICAL, "PLANT_EMERGENCY_SHUTDOWN_INITIATED");
        var cls = ScadaAlarmAudioClassifier.Classify(emergEv);
        Assert.Equal(ScadaAudioSoundId.GENERAL_EVACUATION_ALARM, cls.SoundId);
        Assert.Equal(11, cls.Priority);
        Assert.True(cls.RepeatsWhenActive);

        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero);
            var store = new UserSettingsStore(Path.Combine(root, "settings.json"));
            var resolver = new ScadaAudioAssetResolver(Path.Combine(root, "u"), Path.Combine(root, "p"), Path.Combine(root, "c"));
            var backend = new RecordingAudioBackend();
            using var svc = new ScadaAudioService(store, resolver, backend, () => now, enableDispatcherTimer: false);

            svc.ProcessSnapshotAlarms([]);
            svc.TriggerImmediateGeneralEvacuationAlarm();
            Assert.Single(backend.Plays);
            Assert.EndsWith("general_evacuation_alarm.wav", backend.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(svc.HasActiveUnsilencedHorn);

            // Real EMERG-400 arriving on next tick hands off cleanly without double-playing!
            now = now.AddMilliseconds(500);
            svc.ProcessSnapshotAlarms([emergEv]);
            Assert.Single(backend.Plays);

            // Repeats on exact 4.0s ANSI S3.41 cadence!
            now = now.AddMilliseconds(3500);
            svc.EvaluateRepeatingCadence();
            Assert.Equal(2, backend.Plays.Count);

            // Silencing stops the repeating klaxon immediately!
            svc.SilenceActiveHorns();
            Assert.False(svc.HasActiveUnsilencedHorn);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PlantEmergencyProceed_RaisesScadaAlarmAndKlaxonSimultaneouslyAtFrame0_AndStopsOnAckWhilePaused()
    {
        string root = CreateTempDir();
        try
        {
            string dataDir = WindPark.Core.Presets.MapPresetLoader.LocateDataDirectory();
            var bundle = WindPark.Core.Presets.MapPresetLoader.LoadMap(dataDir, WindPark.Core.Presets.MapPresetLoader.DefaultMapId);
            var world = WindPark.Core.Presets.MapPresetLoader.CreateInitialWorld(bundle);
            var orch = new WindPark.Core.Orchestrator.SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);
            await using var session = new WindPark.Adapters.Session.SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
            session.SetPaused(true);

            var now = new DateTimeOffset(2026, 12, 22, 6, 0, 0, TimeSpan.Zero);
            var store = new UserSettingsStore(Path.Combine(root, "settings.json"));
            var resolver = new ScadaAudioAssetResolver(Path.Combine(root, "u"), Path.Combine(root, "p"), Path.Combine(root, "c"));
            var backend = new RecordingAudioBackend();
            using var svc = new ScadaAudioService(store, resolver, backend, () => now, enableDispatcherTimer: false);

            var vm = new WindPark.UI.ViewModels.ScadaMainViewModel(session, false, svc)
            {
                ConfirmFleetEmergencyStop = _ => true
            };
            session.SnapshotUpdated += snap => vm.ApplySnapshot(snap);

            Assert.Empty(vm.ActiveAlarms);
            Assert.Empty(backend.Plays);

            // Confirming Plant Emergency while paused must raise EMERG-400 AND trigger the klaxon simultaneously at t = 0 ms (single play).
            vm.PlantEmergencyStopCommand.Execute(null);

            var emergRow = Assert.Single(vm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-400");
            Assert.Equal("GENERAL ALARM: ALL CREWS EVACUATE TO SAFETY ZONES. IMMEDIATE PLANT ISOLATION AND SHUTDOWN.", emergRow.Summary);
            Assert.Single(backend.Plays);
            Assert.EndsWith("general_evacuation_alarm.wav", backend.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(svc.HasActiveUnsilencedHorn);

            // Acknowledging the alarm while paused clears both the alarm row and the repeating klaxon cleanly.
            vm.SelectedAlarm = emergRow;
            vm.AcknowledgeSelectedAlarmCommand.Execute(null);
            Assert.Empty(vm.ActiveAlarms);
            Assert.False(svc.HasActiveUnsilencedHorn);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UnitEmergencyProceed_RaisesEmerg401AndHornCueSimultaneouslyAtFrame0_DoesNotRepeatWhilePaused_AndStopsOnAck()
    {
        string root = CreateTempDir();
        try
        {
            string dataDir = WindPark.Core.Presets.MapPresetLoader.LocateDataDirectory();
            var bundle = WindPark.Core.Presets.MapPresetLoader.LoadMap(dataDir, WindPark.Core.Presets.MapPresetLoader.DefaultMapId);
            var world = WindPark.Core.Presets.MapPresetLoader.CreateInitialWorld(bundle);
            var orch = new WindPark.Core.Orchestrator.SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);
            await using var session = new WindPark.Adapters.Session.SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
            session.SetPaused(true);

            var now = new DateTimeOffset(2026, 12, 24, 6, 0, 0, TimeSpan.Zero);
            var store = new UserSettingsStore(Path.Combine(root, "settings.json"));
            var resolver = new ScadaAudioAssetResolver(Path.Combine(root, "u"), Path.Combine(root, "p"), Path.Combine(root, "c"));
            var backend = new RecordingAudioBackend();
            using var svc = new ScadaAudioService(store, resolver, backend, () => now, enableDispatcherTimer: false);
            svc.SetSimulationPaused(true, resumeUnsilencedHorn: false);

            var vm = new WindPark.UI.ViewModels.ScadaMainViewModel(session, false, svc)
            {
                ConfirmUnitEmergencyStop = (_, _) => true
            };
            session.SnapshotUpdated += snap => vm.ApplySnapshot(snap);

            Assert.Empty(vm.ActiveAlarms);
            Assert.Empty(backend.Plays);

            // Confirming Unit Emergency while paused raises EMERG-401 AND plays a single frame-0 horn cue.
            vm.EmergencyStopTurbineCommand.Execute(null);

            var emergRow = Assert.Single(vm.ActiveAlarms, a => a.AlarmCodeDisplay == "EMERG-401");
            Assert.Equal("TURBINE_EMERGENCY_STOP_LOCKOUT", emergRow.EventType);
            Assert.Single(backend.Plays);
            Assert.EndsWith("ems_life_safety.wav", backend.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);

            // Cadence ticks while paused MUST NOT repeat the horn (BL-143).
            now = now.AddSeconds(30);
            svc.EvaluateRepeatingCadence();
            Assert.Single(backend.Plays);

            // Acknowledging the alarm while paused clears both the alarm row and active horn state.
            vm.SelectedAlarm = emergRow;
            vm.AcknowledgeSelectedAlarmCommand.Execute(null);
            Assert.Empty(vm.ActiveAlarms);
            Assert.False(svc.HasActiveUnsilencedHorn);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UnitEmergencyStop_FollowUpBrake201AndSameSoundBurst_DoNotInterruptEmsLifeSafetyHorn()
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 24, 18, 45, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            var store = new UserSettingsStore(Path.Combine(root, "user-settings.json"));
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(root, "user"),
                Path.Combine(root, "pack"),
                Path.Combine(root, "cache"));

            using var svc = new ScadaAudioService(store, resolver, backend, () => now, enableDispatcherTimer: false);
            svc.ProcessSnapshotAlarms([]); // Initialize empty session.

            // 1. Immediate EMERG-401 at t = 0 ms starts EMS_LIFE_SAFETY (1460 ms clip).
            var emerg401T1 = MakeAlarm("emerg-401-init-TUR-001-t1", "EMERG-401", AlarmSeverity.CRITICAL, "TURBINE_EMERGENCY_STOP_LOCKOUT");
            svc.ProcessSnapshotAlarms([emerg401T1]);
            Assert.Single(backend.Plays);
            Assert.EndsWith("ems_life_safety.wav", backend.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);

            // 2. Next tick 750 ms later emits BRAKE-201 (TURBINE_EMERGENCY_STOP) alongside EMERG-401 -> must NOT re-trigger or interrupt.
            now = now.AddMilliseconds(750);
            var brake201T1 = MakeAlarm("estop-TUR-001-t2", "BRAKE-201", AlarmSeverity.WARNING, "TURBINE_EMERGENCY_STOP");
            svc.ProcessSnapshotAlarms([brake201T1, emerg401T1]);
            Assert.Single(backend.Plays);

            // 3. A second turbine's EMERG-401 arriving 700 ms later (still within 1550 ms playing window) must NOT cut off and restart itself.
            var emerg401T2 = MakeAlarm("emerg-401-init-TUR-002-t2", "EMERG-401", AlarmSeverity.CRITICAL, "TURBINE_EMERGENCY_STOP_LOCKOUT");
            svc.ProcessSnapshotAlarms([emerg401T2, brake201T1, emerg401T1]);
            Assert.Single(backend.Plays);

            // 4. Acknowledge both EMERG-401 alarms while BRAKE-201 remains unacknowledged -> P9 repeating horn MUST stop!
            svc.NotifyAlarmsAcknowledged([emerg401T1.EventId, emerg401T2.EventId]);
            svc.ProcessSnapshotAlarms([brake201T1]);
            Assert.False(svc.HasActiveUnsilencedHorn);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PlantEmergencyTriggeredWhilePaused_UnpauseDuringKlaxonCycle_DoesNotRestartEarly_AndRepeatsAt4Seconds()
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 24, 18, 55, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            var store = new UserSettingsStore(Path.Combine(root, "user-settings.json"));
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(root, "user"),
                Path.Combine(root, "pack"),
                Path.Combine(root, "cache"));

            using var svc = new ScadaAudioService(store, resolver, backend, () => now, enableDispatcherTimer: false);
            svc.ProcessSnapshotAlarms([]);
            svc.SetSimulationPaused(true, resumeUnsilencedHorn: false);

            // Trigger EMERG-400 while paused at t = 0 ms -> plays the 4.0 s ANSI S3.41 klaxon once.
            var emerg400 = MakeAlarm("plant-emerg-init-t0", "EMERG-400", AlarmSeverity.CRITICAL, "PLANT_EMERGENCY_SHUTDOWN_INITIATED");
            svc.ProcessSnapshotAlarms([emerg400]);
            Assert.Single(backend.Plays);
            Assert.EndsWith("general_evacuation_alarm.wav", backend.Plays[0].FilePath, StringComparison.OrdinalIgnoreCase);

            // Unpause at t = 2.0 s (midway through the 4.0 s klaxon cycle) -> MUST NOT cut off and restart early.
            now = now.AddSeconds(2);
            svc.SetSimulationPaused(false);
            Assert.Single(backend.Plays);

            // At t = 3.9 s, still inside the 4.0 s cycle -> no early repeat.
            now = now.AddMilliseconds(1900);
            svc.EvaluateRepeatingCadence();
            Assert.Single(backend.Plays);

            // At t = 4.0 s, normal cadence repeat fires on schedule.
            now = now.AddMilliseconds(100);
            svc.EvaluateRepeatingCadence();
            Assert.Equal(2, backend.Plays.Count);
            Assert.EndsWith("general_evacuation_alarm.wav", backend.Plays[1].FilePath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SynthesizedWavDurations_AreShorterThanRepeatIntervals_AndCoveredByPlaybackGuards()
    {
        const int ChannelAPlayingWindowMs = 1550;

        foreach (var def in ScadaAudioCatalog.All)
        {
            byte[] wav = ScadaPcmToneSynthesizer.SynthesizeWavBytes(def.SoundId);
            Assert.True(wav.Length > 44, $"{def.SoundId} synthesized empty WAV.");
            double durationMs = ((wav.Length - 44) / 2.0) / ScadaPcmToneSynthesizer.SampleRateHz * 1000.0;

            if (def.RepeatsWhenActive)
            {
                Assert.True(
                    def.RepeatIntervalMs >= durationMs - 1.0,
                    $"{def.SoundId} repeat interval ({def.RepeatIntervalMs} ms) is shorter than its clip duration ({durationMs:F1} ms).");

                int resumeGuardMs = Math.Max(ChannelAPlayingWindowMs, def.RepeatIntervalMs);
                Assert.True(
                    resumeGuardMs >= durationMs - 1.0,
                    $"{def.SoundId} resume guard ({resumeGuardMs} ms) is shorter than its clip duration ({durationMs:F1} ms).");

                if (def.SoundId is not ScadaAudioSoundId.GENERAL_EVACUATION_ALARM and not ScadaAudioSoundId.FIRE_EMERGENCY)
                {
                    Assert.True(
                        durationMs <= ChannelAPlayingWindowMs,
                        $"{def.SoundId} clip duration ({durationMs:F1} ms) exceeds ChannelAPlayingWindowMs ({ChannelAPlayingWindowMs} ms).");
                }
            }
        }
    }

    [Theory]
    [InlineData("EMERG-400", AlarmSeverity.CRITICAL, "PLANT_EMERGENCY_SHUTDOWN_INITIATED", ScadaAudioSoundId.GENERAL_EVACUATION_ALARM, 11, true)]
    [InlineData("SEC-902", AlarmSeverity.EMERGENCY, "SECURITY_ARMED_INTRUDER_LOCKDOWN", ScadaAudioSoundId.LOCKDOWN_ARMED_THREAT, 10, true)]
    [InlineData("FIRE-901", AlarmSeverity.EMERGENCY, "TURBINE_NACELLE_FIRE", ScadaAudioSoundId.FIRE_EMERGENCY, 9, true)]
    [InlineData("FIRE-902", AlarmSeverity.EMERGENCY, "EMERGENCY_STOP_NACELLE_FIRE", ScadaAudioSoundId.FIRE_EMERGENCY, 9, true)]
    [InlineData("FIRE-904", AlarmSeverity.EMERGENCY, "WILDFIRE_ALERT", ScadaAudioSoundId.FIRE_EMERGENCY, 9, true)]
    [InlineData("EMS-910", AlarmSeverity.EMERGENCY, "LOTO_BREACH_EMERGENCY", ScadaAudioSoundId.EMS_LIFE_SAFETY, 9, true)]
    [InlineData("EMERG-401", AlarmSeverity.CRITICAL, "TURBINE_EMERGENCY_STOP_LOCKOUT", ScadaAudioSoundId.EMS_LIFE_SAFETY, 9, true)]
    [InlineData("GRID-401", AlarmSeverity.CRITICAL, "GRID_POI_BLACKOUT_DEBUG", ScadaAudioSoundId.HV_BREAKER_TRIP, 8, true)]
    [InlineData("ELEC-402", AlarmSeverity.CRITICAL, "TURBINE_GROUND_FAULT_TRIP", ScadaAudioSoundId.CRITICAL_ALARM, 7, false)]
    [InlineData("SEC-408", AlarmSeverity.CRITICAL, "TURBINE_DOOR_FORCED_TAMPER", ScadaAudioSoundId.SECURITY_INTRUSION, 8, true)]
    [InlineData("CYB-402", AlarmSeverity.CRITICAL, "SUBSTATION_OT_CYBER_INTRUSION", ScadaAudioSoundId.SECURITY_INTRUSION, 8, true)]
    [InlineData("WX-403", AlarmSeverity.CRITICAL, "EXTREME_FLOODING_ALERT", ScadaAudioSoundId.SEVERE_WEATHER_EMERGENCY, 7, true)]
    [InlineData("GEAR-401", AlarmSeverity.CRITICAL, "GEARBOX_FAILURE", ScadaAudioSoundId.CRITICAL_ALARM, 7, true)]
    [InlineData("ROTOR-501", AlarmSeverity.CRITICAL, "ROTOR_OVERSPEED", ScadaAudioSoundId.CRITICAL_ALARM, 7, true)]
    [InlineData("BRAKE-201", AlarmSeverity.WARNING, "TURBINE_EMERGENCY_STOP", ScadaAudioSoundId.WARNING_ALARM, 5, false)]
    [InlineData("EMERG-101", AlarmSeverity.WARNING, "PLANT_EMERGENCY_TURBINES_PARKED", ScadaAudioSoundId.WARNING_ALARM, 5, false)]
    [InlineData("EMERG-102", AlarmSeverity.INFO, "PLANT_EMERGENCY_BESS_IDLE", ScadaAudioSoundId.INFO_ADVISORY, 3, false)]
    [InlineData("EMERG-103", AlarmSeverity.WARNING, "PLANT_EMERGENCY_ELECTRICAL_ISOLATED", ScadaAudioSoundId.WARNING_ALARM, 5, false)]
    [InlineData("EMERG-104", AlarmSeverity.INFO, "PLANT_EMERGENCY_FLEET_NORMALIZED", ScadaAudioSoundId.INFO_ADVISORY, 3, false)]
    [InlineData("EMERG-105", AlarmSeverity.INFO, "PLANT_EMERGENCY_SAFETY_INSPECTION_REQUIRED", ScadaAudioSoundId.INFO_ADVISORY, 3, false)]
    [InlineData("EMERG-201", AlarmSeverity.INFO, "PLANT_EMERGENCY_RESET_BLOCKED", ScadaAudioSoundId.INFO_ADVISORY, 3, false)]
    [InlineData("EMERG-203", AlarmSeverity.INFO, "PLANT_EMERGENCY_COMMAND_BLOCKED", ScadaAudioSoundId.INFO_ADVISORY, 3, false)]
    [InlineData("LOCK-201", AlarmSeverity.WARNING, "LOCKOUT_BLOCKED", ScadaAudioSoundId.WARNING_ALARM, 5, false)]
    [InlineData("LOTO-200", AlarmSeverity.WARNING, "LOTO_BLOCKED", ScadaAudioSoundId.WARNING_ALARM, 5, false)]
    [InlineData("MAINT-105", AlarmSeverity.INFO, "EMERGENCY_LOCKOUT_READY_FOR_SYS_ARM", ScadaAudioSoundId.INFO_ADVISORY, 3, false)]
    public void AlarmClassifier_TheoryMatrix_EnforcesPriorityAndRepeatContracts_AcrossAllAlarmFamilies(
        string alarmCode,
        AlarmSeverity severity,
        string eventType,
        ScadaAudioSoundId expectedSound,
        int expectedPriority,
        bool expectedRepeats)
    {
        var cls = ScadaAlarmAudioClassifier.Classify(MakeAlarm($"ev-{alarmCode}", alarmCode, severity, eventType));
        Assert.Equal(expectedSound, cls.SoundId);
        Assert.Equal(expectedPriority, cls.Priority);
        Assert.Equal(expectedRepeats, cls.RepeatsWhenActive);
    }

    [Fact]
    public void EmergencyPreemption_PlantEmergencyPreemptsUnitEmergency_AndStepsDownCleanlyOnAck()
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 24, 19, 20, 0, TimeSpan.Zero);
            var backend = new RecordingAudioBackend();
            var store = new UserSettingsStore(Path.Combine(root, "user-settings.json"));
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(root, "user"),
                Path.Combine(root, "pack"),
                Path.Combine(root, "cache"));

            using var svc = new ScadaAudioService(store, resolver, backend, () => now, enableDispatcherTimer: false);
            svc.ProcessSnapshotAlarms([]);

            // 1. Unit emergency (P9) sounds first.
            var emerg401 = MakeAlarm("emerg-401-t1", "EMERG-401", AlarmSeverity.CRITICAL, "TURBINE_EMERGENCY_STOP_LOCKOUT");
            svc.ProcessSnapshotAlarms([emerg401]);
            Assert.Single(backend.Plays);
            Assert.EndsWith("ems_life_safety.wav", backend.Plays[^1].FilePath, StringComparison.OrdinalIgnoreCase);

            // 2. Plant emergency (P11) arrives 200 ms later -> preempts immediately!
            now = now.AddMilliseconds(200);
            var emerg400 = MakeAlarm("emerg-400-t1", "EMERG-400", AlarmSeverity.CRITICAL, "PLANT_EMERGENCY_SHUTDOWN_INITIATED");
            svc.ProcessSnapshotAlarms([emerg400, emerg401]);
            Assert.Equal(2, backend.Plays.Count);
            Assert.EndsWith("general_evacuation_alarm.wav", backend.Plays[^1].FilePath, StringComparison.OrdinalIgnoreCase);

            // 3. Acknowledge EMERG-400 -> steps down cleanly to remaining P9 EMERG-401 horn!
            now = now.AddSeconds(1);
            svc.NotifyAlarmsAcknowledged([emerg400.EventId]);
            svc.ProcessSnapshotAlarms([emerg401]);
            Assert.True(svc.HasActiveUnsilencedHorn);
            Assert.Contains("Life Safety", svc.ActiveHornDisplayName, StringComparison.OrdinalIgnoreCase);

            now = now.AddSeconds(4);
            svc.EvaluateRepeatingCadence();
            var channelAPlays = backend.Plays.Where(p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR).ToList();
            Assert.Equal(3, channelAPlays.Count);
            Assert.EndsWith("ems_life_safety.wav", channelAPlays[^1].FilePath, StringComparison.OrdinalIgnoreCase);

            // 4. Acknowledge EMERG-401 -> silences completely.
            svc.NotifyAlarmsAcknowledged([emerg401.EventId]);
            svc.ProcessSnapshotAlarms([]);
            Assert.False(svc.HasActiveUnsilencedHorn);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void StartMuted_SetsSessionMasterVolumeZeroWithoutOverwritingPersistedSettings_AndSilencesAllChannels()
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
            string settingsPath = Path.Combine(root, "user-settings.json");
            var store = new UserSettingsStore(settingsPath);
            var persisted = store.Load();
            persisted.Audio.MasterEnabled = true;
            persisted.Audio.MasterVolumePct = 85;
            store.Save(persisted);

            var backend = new RecordingAudioBackend();
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(root, "user"),
                Path.Combine(root, "pack"),
                Path.Combine(root, "cache"));

            using var svc = new ScadaAudioService(
                store,
                resolver,
                backend,
                () => now,
                enableDispatcherTimer: false,
                startMuted: true);

            // Session master volume is 0%, while disk user-settings.json remains untouched at 85%.
            Assert.Equal(0, svc.CurrentAudioSettings.MasterVolumePct);
            Assert.Equal(85, store.Load().Audio.MasterVolumePct);

            // Startup chime, Channel A alarms, immediate evac klaxon, Channel B tactile cues, and previews stay silent.
            svc.PlayStartupChime();
            svc.ProcessSnapshotAlarms([]);
            svc.ProcessSnapshotAlarms([MakeAlarm("fire-muted", "FIRE-901", AlarmSeverity.EMERGENCY)]);
            svc.TriggerImmediateGeneralEvacuationAlarm();
            svc.PlayBreakerSwitchCue();
            svc.PlayAckClickCue();
            svc.PreviewSound(ScadaAudioSoundId.WARNING_ALARM);
            Assert.Empty(backend.Plays);

            // Persisted user-settings.json still retains 85% until the user explicitly changes it in Settings.
            Assert.Equal(85, store.Load().Audio.MasterVolumePct);

            // Explicitly adjusting MasterVolumePct in AudioSettingsViewModel persists and restores audio.
            var settingsVm = new AudioSettingsViewModel(svc, _ => { });
            Assert.Equal(0, settingsVm.MasterVolumePct);
            settingsVm.MasterVolumePct = 70;
            Assert.Equal(70, svc.CurrentAudioSettings.MasterVolumePct);
            Assert.Equal(70, store.Load().Audio.MasterVolumePct);

            svc.PlayBreakerSwitchCue();
            Assert.Single(backend.Plays, p => p.Slot == ScadaAudioPlaybackSlot.CHANNEL_B_TACTILE);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SuppressAllPlayback_SilencesStartupChannelAChannelBAndPreview()
    {
        string root = CreateTempDir();
        try
        {
            var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
            var store = new UserSettingsStore(Path.Combine(root, "user-settings.json"));
            var backend = new RecordingAudioBackend();
            var resolver = new ScadaAudioAssetResolver(
                Path.Combine(root, "user"),
                Path.Combine(root, "pack"),
                Path.Combine(root, "cache"));

            using var svc = new ScadaAudioService(
                store,
                resolver,
                backend,
                () => now,
                enableDispatcherTimer: false,
                suppressAllPlayback: true);

            svc.PlayStartupChime();
            svc.ProcessSnapshotAlarms([]);
            svc.ProcessSnapshotAlarms([MakeAlarm("fire-suppressed", "FIRE-901", AlarmSeverity.EMERGENCY)]);
            svc.TriggerImmediateGeneralEvacuationAlarm();
            svc.PlayBreakerSwitchCue();
            svc.PlayAckClickCue();
            svc.PreviewSound(ScadaAudioSoundId.CRITICAL_ALARM);
            Assert.Empty(backend.Plays);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FireInformationalAndAdvisoryCodes_DoNotTriggerRepeatingFireHorn()
    {
        var fireActive = ScadaAlarmAudioClassifier.Classify(MakeAlarm("fire-402", "FIRE-402", AlarmSeverity.EMERGENCY));
        Assert.Equal(ScadaAudioSoundId.FIRE_EMERGENCY, fireActive.SoundId);
        Assert.True(fireActive.RepeatsWhenActive);

        foreach (var (code, sev, expectedSound) in new[]
        {
            ("FIRE-100", AlarmSeverity.ADVISORY, ScadaAudioSoundId.INFO_ADVISORY),
            ("FIRE-101", AlarmSeverity.INFO, ScadaAudioSoundId.INBOX_MESSAGE),
            ("FIRE-102", AlarmSeverity.INFO, ScadaAudioSoundId.INBOX_MESSAGE)
        })
        {
            var cls = ScadaAlarmAudioClassifier.Classify(MakeAlarm(code.ToLowerInvariant(), code, sev));
            Assert.Equal(expectedSound, cls.SoundId);
            Assert.False(cls.RepeatsWhenActive);
        }

        var urgentMsg = ScadaEventEmitter.WeatherSite.EmitMsgWxSecCrewArmedSighting(
            eventId: "pol-urgent-1",
            tick: 120,
            targetEntityId: "FNC-001");
        var urgentCls = ScadaAlarmAudioClassifier.Classify(urgentMsg);
        Assert.Equal(ScadaAudioSoundId.URGENT_RADIO_DISPATCH, urgentCls.SoundId);
        Assert.False(urgentCls.RepeatsWhenActive);
    }
}
