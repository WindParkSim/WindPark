using System.Windows.Threading;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Common;

namespace WindPark.UI.Audio;

/// <summary>
/// ISA-18.2 2-Channel SCADA Audio Annunciator & Settings Coordinator:
///   - Channel A: Monophonic strict-priority alarm bus (higher priority preempts lower; equal-priority bursts coalesce;
///                step-down on silence/ack; incident-wide manual mute with immediate resume on re-establish).
///   - Channel B: Independent short mechanical tactile cues (breaker switch clunk, ACK click) never muted by incident alarm hold.
///   - Preview:   Dedicated Settings audition slot.
/// </summary>
public sealed class ScadaAudioService : IDisposable
{
    private const int EqualPriorityCoalesceMs = 450;
    private const int InfoBellDebounceMs = 1500;
    private const int ChannelAPlayingWindowMs = 1550;
    private const string ImmediateGeneralEvacSyntheticId = "__immediate_general_evacuation__";

    private readonly UserSettingsStore _settingsStore;
    private readonly ScadaAudioAssetResolver _assetResolver;
    private readonly IScadaAudioBackend _backend;
    private readonly Func<DateTimeOffset> _clock;
    private readonly DispatcherTimer? _cadenceTimer;
    private readonly bool _suppressAllPlayback;

    private readonly HashSet<string> _seenEventIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _silencedEventIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AlarmAudioClassification> _activeAlarmClassifications = new(StringComparer.Ordinal);

    private UserSettingsDocument _settingsDocument;
    private bool _hasInitializedSessionSnapshot;
    private bool _isIncidentMuted;
    private bool _isSimulationPaused;
    private int _menuHornSuspendDepth;

    private ScadaAudioSoundId? _lastChannelASound;
    private int _lastChannelAPriority;
    private DateTimeOffset _lastChannelAPlayUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastInfoPlayUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastRepeatPulseUtc = DateTimeOffset.MinValue;
    private ScadaAudioSoundId? _activeRepeatingSound;
    private IReadOnlyList<EventEnvelope>? _lastProcessedAlertsRef;
    private IReadOnlyList<EventEnvelope>? _lastProcessedMessagesRef;
    private bool _disposed;

    public ScadaAudioService(
        UserSettingsStore? settingsStore = null,
        ScadaAudioAssetResolver? assetResolver = null,
        IScadaAudioBackend? backend = null,
        Func<DateTimeOffset>? clock = null,
        bool enableDispatcherTimer = true,
        bool suppressAllPlayback = false,
        bool startMuted = false)
    {
        _settingsStore = settingsStore ?? new UserSettingsStore();
        _assetResolver = assetResolver ?? new ScadaAudioAssetResolver();
        _backend = backend ?? new WpfMediaPlayerAudioBackend();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _suppressAllPlayback = suppressAllPlayback;
        _settingsDocument = _settingsStore.Load();
        if (startMuted)
        {
            // Session-only mute (--start-muted / WINDPARK_START_MUTED=1): never overwrite persisted user-settings.json.
            _settingsDocument.Audio.MasterVolumePct = 0;
        }

        if (enableDispatcherTimer && !suppressAllPlayback)
        {
            _cadenceTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _cadenceTimer.Tick += (_, _) =>
            {
                using var perfScope = WindParkPerfEventSource.Log.BeginScope(WindParkPerfMetric.TimerAudioCadenceMs);
                EvaluateRepeatingCadence();
            };
            _cadenceTimer.Start();
        }
    }

    public event Action? StateChanged;

    public UserSettingsStore SettingsStore => _settingsStore;
    public ScadaAudioAssetResolver AssetResolver => _assetResolver;
    public UserSettingsDocument CurrentSettings => _settingsDocument.Clone();
    public ScadaAudioSettings CurrentAudioSettings => _settingsDocument.Audio.Clone();

    public bool IsIncidentMuted => _isIncidentMuted;
    public bool IsSimulationPaused => _isSimulationPaused;
    public bool IsMenuHornSuspended => _menuHornSuspendDepth > 0;
    public bool IsMasterAudioEnabled => _settingsDocument.Audio.MasterEnabled;
    public bool HasActiveUnsilencedHorn => _activeRepeatingSound.HasValue;
    public string ActiveHornDisplayName => _activeRepeatingSound.HasValue
        ? ScadaAudioCatalog.Get(_activeRepeatingSound.Value).DisplayName
        : string.Empty;

    /// <summary>
    /// Resets session alarm tracking when switching save slots or starting a new career.
    /// Existing alarms on the first snapshot of the new/loaded session start horn-silenced so
    /// loading a save never immediately blares.
    /// </summary>
    public void ResetSessionTracking()
    {
        _seenEventIds.Clear();
        _silencedEventIds.Clear();
        _activeAlarmClassifications.Clear();
        _hasInitializedSessionSnapshot = false;
        _isSimulationPaused = false;
        _activeRepeatingSound = null;
        _lastProcessedAlertsRef = null;
        _lastProcessedMessagesRef = null;
        _lastChannelASound = null;
        _lastChannelAPriority = 0;
        _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        RaiseStateChanged();
    }

    /// <summary>
    /// Immediately sounds the ANSI S3.41 General Evacuation Alarm (P11) upon confirming PLANT EMERGENCY,
    /// even if the simulation is paused, and repeats every 4.0 s until silenced or EMERG-400 is acknowledged.
    /// </summary>
    public void TriggerImmediateGeneralEvacuationAlarm()
    {
        if (_disposed) return;

        var def = ScadaAudioCatalog.Get(ScadaAudioSoundId.GENERAL_EVACUATION_ALARM);
        var cls = new AlarmAudioClassification(def.SoundId, def.Priority, RepeatsWhenActive: true);
        _activeAlarmClassifications[ImmediateGeneralEvacSyntheticId] = cls;
        _silencedEventIds.Remove(ImmediateGeneralEvacSyntheticId);
        _activeRepeatingSound = def.SoundId;

        TryPlayChannelAAlarm(cls, isRepeatPulse: false, allowWhileSimulationPaused: true);
        RaiseStateChanged();
    }

    /// <summary>
    /// Processes the latest active alerts and active messages from ScadaSnapshot (read-only delta inspection).
    /// </summary>
    public void ProcessSnapshotEvents(
        IReadOnlyList<EventEnvelope>? activeAlerts,
        IReadOnlyList<EventEnvelope>? activeMessages)
    {
        if (_disposed || _suppressAllPlayback) return;

        var alerts = activeAlerts ?? Array.Empty<EventEnvelope>();
        var messages = activeMessages ?? Array.Empty<EventEnvelope>();
        if (_hasInitializedSessionSnapshot
            && ReferenceEquals(alerts, _lastProcessedAlertsRef)
            && ReferenceEquals(messages, _lastProcessedMessagesRef))
        {
            return; // Zero-alloc quiet-tick skip when event queue references are unchanged.
        }

        _lastProcessedAlertsRef = alerts;
        _lastProcessedMessagesRef = messages;
        if (messages.Count == 0)
        {
            ProcessSnapshotAlarms(alerts);
            return;
        }

        var combined = new List<EventEnvelope>(alerts.Count + messages.Count);
        combined.AddRange(alerts);
        combined.AddRange(messages);
        ProcessSnapshotAlarms(combined);
    }

    /// <summary>
    /// Processes the latest active alarm list from ScadaSnapshot (read-only delta inspection).
    /// </summary>
    public void ProcessSnapshotAlarms(IReadOnlyList<EventEnvelope>? activeAlarms)
    {
        if (_disposed || _suppressAllPlayback) return;

        var list = activeAlarms ?? Array.Empty<EventEnvelope>();

        // First snapshot after session load / save resume: seed seen & silenced sets so pre-existing
        // active alarms do NOT immediately blare upon resuming a save slot.
        if (!_hasInitializedSessionSnapshot)
        {
            _hasInitializedSessionSnapshot = true;
            _activeAlarmClassifications.Clear();
            foreach (var ev in list)
            {
                if (string.IsNullOrWhiteSpace(ev.EventId)) continue;
                _seenEventIds.Add(ev.EventId);
                _silencedEventIds.Add(ev.EventId);
                _activeAlarmClassifications[ev.EventId] = ScadaAlarmAudioClassifier.Classify(ev);
            }
            RecalculateActiveRepeatingHorn(playImmediatelyIfChanged: false);
            return;
        }

        var activeIdSet = new HashSet<string>(StringComparer.Ordinal);
        var newlyArrived = new List<(EventEnvelope Event, AlarmAudioClassification Classification)>();

        bool hasRealGeneralEvac = false;
        bool wasSyntheticEvacSilenced = _silencedEventIds.Contains(ImmediateGeneralEvacSyntheticId);
        bool hadSyntheticEvac = _activeAlarmClassifications.ContainsKey(ImmediateGeneralEvacSyntheticId);

        foreach (var ev in list)
        {
            if (string.IsNullOrWhiteSpace(ev.EventId)) continue;
            activeIdSet.Add(ev.EventId);

            if (!_activeAlarmClassifications.TryGetValue(ev.EventId, out var cls))
            {
                cls = ScadaAlarmAudioClassifier.Classify(ev);
                _activeAlarmClassifications[ev.EventId] = cls;
            }

            if (cls.SoundId == ScadaAudioSoundId.GENERAL_EVACUATION_ALARM)
            {
                hasRealGeneralEvac = true;
            }

            if (_seenEventIds.Add(ev.EventId))
            {
                if (cls.SoundId == ScadaAudioSoundId.GENERAL_EVACUATION_ALARM && hadSyntheticEvac)
                {
                    if (wasSyntheticEvacSilenced)
                    {
                        _silencedEventIds.Add(ev.EventId);
                    }
                    else
                    {
                        _silencedEventIds.Remove(ev.EventId);
                    }
                }
                else
                {
                    // Brand-new alarm arrival (never seen before in this session) -> un-silenced by default.
                    _silencedEventIds.Remove(ev.EventId);
                    newlyArrived.Add((ev, cls));
                }
            }
        }

        if (hadSyntheticEvac && !hasRealGeneralEvac)
        {
            activeIdSet.Add(ImmediateGeneralEvacSyntheticId);
        }

        // Prune alarms that were acknowledged or cleared from active list.
        var removedIds = _activeAlarmClassifications.Keys.Where(id => !activeIdSet.Contains(id)).ToList();
        foreach (string removedId in removedIds)
        {
            _activeAlarmClassifications.Remove(removedId);
            _silencedEventIds.Remove(removedId);
        }

        // Pick the single highest-priority newly arrived alarm for immediate Channel A audition.
        if (newlyArrived.Count > 0)
        {
            var topNewEntry = newlyArrived
                .OrderByDescending(static x => x.Classification.Priority)
                .ThenByDescending(static x => x.Classification.RepeatsWhenActive)
                .First();
            var topNew = topNewEntry.Classification;

            bool allowInitialWhilePaused = topNew.SoundId == ScadaAudioSoundId.GENERAL_EVACUATION_ALARM
                || string.Equals(topNewEntry.Event.AlarmCode, "EMERG-401", StringComparison.OrdinalIgnoreCase);
            TryPlayChannelAAlarm(topNew, isRepeatPulse: false, allowWhileSimulationPaused: allowInitialWhilePaused);
        }

        // Update repeating horn target (handles step-down if higher alarm cleared, or silence if all cleared).
        bool hadHornBefore = _activeRepeatingSound.HasValue;
        ScadaAudioSoundId? previousHorn = _activeRepeatingSound;
        RecalculateActiveRepeatingHorn(playImmediatelyIfChanged: false);

        if (hadHornBefore && !_activeRepeatingSound.HasValue)
        {
            _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            _lastChannelAPriority = 0;
            _lastChannelASound = null;
        }
        else if (previousHorn.HasValue && _activeRepeatingSound.HasValue && previousHorn.Value != _activeRepeatingSound.Value)
        {
            // Priority stepped down or escalated; let cadence timer re-pulse smoothly.
            _lastRepeatPulseUtc = _clock();
        }
    }

    /// <summary>
    /// ISA-18.2 Horn Silence (F9 / SILENCE button):
    /// Silences currently active alarm horns without acknowledging/clearing them.
    /// Any brand-new alarm arriving afterwards will ring normally.
    /// </summary>
    public void SilenceActiveHorns()
    {
        if (_disposed) return;

        foreach (string id in _activeAlarmClassifications.Keys)
        {
            _silencedEventIds.Add(id);
        }

        _activeRepeatingSound = null;
        _lastProcessedAlertsRef = null;
        _lastProcessedMessagesRef = null;
        _lastChannelAPriority = 0;
        _lastChannelASound = null;
        _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
        PlayAckClickCue();
        RaiseStateChanged();
    }

    /// <summary>
    /// Manual incident-wide alarm mute toggle (Ctrl+M / MUTE ALARMS button).
    /// Mutes Channel A alarm/warning audio only (preserving Channel B tactile breaker/ACK clicks).
    /// Re-establishing immediately resumes any active unsilenced repeating alarm at highest priority.
    /// </summary>
    public void ToggleIncidentMute() => SetIncidentMuted(!_isIncidentMuted);

    public void SetIncidentMuted(bool muted)
    {
        if (_disposed || _isIncidentMuted == muted) return;

        _isIncidentMuted = muted;
        if (_isIncidentMuted)
        {
            _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            _lastChannelAPriority = 0;
            _lastChannelASound = null;
        }
        else
        {
            RecalculateActiveRepeatingHorn(playImmediatelyIfChanged: false);
            if (_activeRepeatingSound.HasValue)
            {
                var def = ScadaAudioCatalog.Get(_activeRepeatingSound.Value);
                TryPlayChannelAAlarm(new AlarmAudioClassification(def.SoundId, def.Priority, true), isRepeatPulse: false);
            }
        }

        RaiseStateChanged();
    }

    /// <summary>
    /// Notifies the annunciator that the operator acknowledged specific alarms (or all alarms when eventIds is null).
    /// </summary>
    public void NotifyAlarmsAcknowledged(IEnumerable<string>? acknowledgedEventIds = null)
    {
        if (_disposed) return;

        if (acknowledgedEventIds is null)
        {
            _activeAlarmClassifications.Clear();
            _silencedEventIds.Clear();
        }
        else
        {
            foreach (string id in acknowledgedEventIds)
            {
                _activeAlarmClassifications.Remove(id);
                _silencedEventIds.Remove(id);
            }
        }
        _lastProcessedAlertsRef = null;
        _lastProcessedMessagesRef = null;

        ScadaAudioSoundId? previousHorn = _activeRepeatingSound;
        RecalculateActiveRepeatingHorn(playImmediatelyIfChanged: false);

        if (!_activeRepeatingSound.HasValue)
        {
            _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            _lastChannelAPriority = 0;
            _lastChannelASound = null;
        }
        else if (previousHorn != _activeRepeatingSound)
        {
            // Stepped down to lower remaining unacknowledged repeating alarm; stop higher siren cleanly.
            _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            _lastChannelAPriority = 0;
            _lastChannelASound = null;
            _lastRepeatPulseUtc = _clock();
        }

        PlayAckClickCue();
    }

    /// <summary>
    /// Temporarily suspends Channel A repeating alarm horns while a modal Game Menu or Settings
    /// window is open without altering <see cref="IsIncidentMuted"/> or suppressing Settings previews.
    /// </summary>
    public void SetMenuHornSuspended(bool suspended, bool resumeUnsilencedHorn = true)
    {
        if (_disposed) return;

        if (suspended)
        {
            _menuHornSuspendDepth++;
            if (_menuHornSuspendDepth == 1)
            {
                _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
                _lastChannelAPriority = 0;
                _lastChannelASound = null;
                _lastChannelAPlayUtc = DateTimeOffset.MinValue;
                RaiseStateChanged();
            }
            return;
        }

        if (_menuHornSuspendDepth <= 0)
        {
            return;
        }

        _menuHornSuspendDepth--;
        if (_menuHornSuspendDepth == 0)
        {
            RecalculateActiveRepeatingHorn(playImmediatelyIfChanged: false);
            if (resumeUnsilencedHorn && !_isIncidentMuted && !_isSimulationPaused && _activeRepeatingSound.HasValue)
            {
                var def = ScadaAudioCatalog.Get(_activeRepeatingSound.Value);
                _lastRepeatPulseUtc = _clock();
                TryPlayChannelAAlarm(new AlarmAudioClassification(def.SoundId, def.Priority, true), isRepeatPulse: false);
            }
            RaiseStateChanged();
        }
    }

    /// <summary>
    /// Suspends Channel A repeating alarm horns while the simulation is paused (manual pause or
    /// auto-pause in Game Menu / Settings) without modifying <see cref="IsIncidentMuted"/> or
    /// affecting Settings previews or the frame-0 Plant Emergency evacuation klaxon.
    /// </summary>
    public void SetSimulationPaused(bool paused, bool resumeUnsilencedHorn = true)
    {
        if (_disposed || _isSimulationPaused == paused) return;

        _isSimulationPaused = paused;
        if (paused)
        {
            _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            _lastChannelAPriority = 0;
            _lastChannelASound = null;
            _lastChannelAPlayUtc = DateTimeOffset.MinValue;
            RaiseStateChanged();
            return;
        }

        RecalculateActiveRepeatingHorn(playImmediatelyIfChanged: false);
        if (resumeUnsilencedHorn && !_isIncidentMuted && _menuHornSuspendDepth == 0 && _activeRepeatingSound.HasValue)
        {
            var def = ScadaAudioCatalog.Get(_activeRepeatingSound.Value);
            DateTimeOffset now = _clock();
            int minResumeGapMs = Math.Max(ChannelAPlayingWindowMs, def.RepeatIntervalMs);
            bool sameSoundStillInCycle = _lastChannelASound == def.SoundId
                && (now - _lastChannelAPlayUtc).TotalMilliseconds < minResumeGapMs;
            if (!sameSoundStillInCycle)
            {
                _lastRepeatPulseUtc = now;
                TryPlayChannelAAlarm(new AlarmAudioClassification(def.SoundId, def.Priority, true), isRepeatPulse: false);
            }
        }
        RaiseStateChanged();
    }

    public void PlayBreakerSwitchCue() => PlayChannelBCue(ScadaAudioSoundId.UI_BREAKER_SWITCH);

    public void PlayAckClickCue() => PlayChannelBCue(ScadaAudioSoundId.UI_ALARM_ACK);

    /// <summary>
    /// Plays the Opening Title / Startup audio track on its dedicated STARTUP_TITLE slot
    /// (honoring MasterEnabled, MasterVolumePct, per-sound startup_chime setting, and Tier 1/2/3 WAV resolution;
    /// plays smoothly across standby menu and control-room entry without being interrupted by tactile clicks).
    /// </summary>
    public void PlayStartupChime()
    {
        if (_disposed || _suppressAllPlayback) return;
        if (!_settingsDocument.Audio.IsSoundEffectivelyEnabled(ScadaAudioSoundId.STARTUP_CHIME))
        {
            return;
        }

        double vol = _settingsDocument.Audio.ComputeEffectiveVolume01(ScadaAudioSoundId.STARTUP_CHIME);
        if (vol <= 0.0) return;

        var resolved = _assetResolver.Resolve(ScadaAudioSoundId.STARTUP_CHIME);
        _backend.Play(ScadaAudioPlaybackSlot.STARTUP_TITLE, resolved.FilePath, vol);
    }

    public void StopStartupChime()
    {
        if (_disposed) return;
        _backend.Stop(ScadaAudioPlaybackSlot.STARTUP_TITLE);
    }

    public void PreviewSound(ScadaAudioSoundId soundId)
    {
        if (_disposed || _suppressAllPlayback) return;

        var resolved = _assetResolver.Resolve(soundId);
        // Preview still works cleanly even if the user is adjusting volume before enabling,
        // using MasterVolume * SoundVolume (minimum 0.15 floor only if both > 0 is not needed — exact effective volume!).
        double vol = _settingsDocument.Audio.ComputeEffectiveVolume01(soundId, ignoreMasterEnable: true);
        if (vol <= 0.0)
        {
            vol = 0.0;
            return;
        }

        _backend.Play(ScadaAudioPlaybackSlot.PREVIEW, resolved.FilePath, vol);
    }

    public void StopPreview()
    {
        if (_disposed) return;
        _backend.Stop(ScadaAudioPlaybackSlot.PREVIEW);
    }

    /// <summary>
    /// Updates and persists audio settings immediately (live effect during active session).
    /// </summary>
    public void UpdateAudioSettings(ScadaAudioSettings updatedAudio)
    {
        if (_disposed) return;

        updatedAudio.EnsureAllSoundsPopulated();
        _settingsDocument.Audio = updatedAudio.Clone();
        _settingsStore.Save(_settingsDocument);

        if (!_settingsDocument.Audio.MasterEnabled || _settingsDocument.Audio.MasterVolumePct <= 0)
        {
            _backend.Stop(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR);
            _backend.Stop(ScadaAudioPlaybackSlot.STARTUP_TITLE);
            _lastChannelAPriority = 0;
            _lastChannelASound = null;
        }
        else if (!_settingsDocument.Audio.IsSoundEffectivelyEnabled(ScadaAudioSoundId.STARTUP_CHIME))
        {
            _backend.Stop(ScadaAudioPlaybackSlot.STARTUP_TITLE);
        }

        RecalculateActiveRepeatingHorn(playImmediatelyIfChanged: false);
        RaiseStateChanged();
    }

    public ScadaAudioSettings ResetAudioDefaults()
    {
        var defaults = ScadaAudioSettings.CreateDefault();
        UpdateAudioSettings(defaults);
        return defaults;
    }

    public bool TryInstallUserWav(ScadaAudioSoundId soundId, string sourceFilePath, out string message)
    {
        // Release any active Windows file handles before overwriting destination WAV.
        _backend.StopAll();
        bool ok = _assetResolver.TryInstallUserWav(soundId, sourceFilePath, out message);
        if (ok) RaiseStateChanged();
        return ok;
    }

    public bool RemoveUserWav(ScadaAudioSoundId soundId, out string message)
    {
        _backend.StopAll();
        bool ok = _assetResolver.RemoveUserWav(soundId, out message);
        if (ok) RaiseStateChanged();
        return ok;
    }

    /// <summary>
    /// Publicly callable cadence tick (driven by DispatcherTimer in WPF and directly invocable in unit tests).
    /// </summary>
    public void EvaluateRepeatingCadence()
    {
        if (_disposed || _isIncidentMuted || _menuHornSuspendDepth > 0 || _isSimulationPaused || !_activeRepeatingSound.HasValue)
        {
            return;
        }

        var soundId = _activeRepeatingSound.Value;
        var def = ScadaAudioCatalog.Get(soundId);
        if (!_settingsDocument.Audio.IsSoundEffectivelyEnabled(soundId))
        {
            return;
        }

        int intervalMs = Math.Max(1500, def.RepeatIntervalMs);
        DateTimeOffset now = _clock();
        if ((now - _lastRepeatPulseUtc).TotalMilliseconds >= intervalMs)
        {
            TryPlayChannelAAlarm(new AlarmAudioClassification(soundId, def.Priority, true), isRepeatPulse: true);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cadenceTimer?.Stop();
        _backend.Dispose();
    }

    private void RecalculateActiveRepeatingHorn(bool playImmediatelyIfChanged)
    {
        ScadaAudioSoundId? bestSound = null;
        int bestPriority = -1;

        foreach (var (eventId, cls) in _activeAlarmClassifications)
        {
            if (!cls.RepeatsWhenActive) continue;
            if (_silencedEventIds.Contains(eventId)) continue;
            if (!_settingsDocument.Audio.IsSoundEffectivelyEnabled(cls.SoundId)) continue;

            if (cls.Priority > bestPriority)
            {
                bestPriority = cls.Priority;
                bestSound = cls.SoundId;
            }
        }

        bool changed = _activeRepeatingSound != bestSound;
        _activeRepeatingSound = bestSound;

        if (playImmediatelyIfChanged && changed && bestSound.HasValue && !_isIncidentMuted)
        {
            var def = ScadaAudioCatalog.Get(bestSound.Value);
            TryPlayChannelAAlarm(new AlarmAudioClassification(bestSound.Value, def.Priority, true), isRepeatPulse: false);
        }

        if (changed)
        {
            RaiseStateChanged();
        }
    }

    private void TryPlayChannelAAlarm(AlarmAudioClassification incoming, bool isRepeatPulse, bool allowWhileSimulationPaused = false)
    {
        if (_isIncidentMuted || _menuHornSuspendDepth > 0 || (_isSimulationPaused && !allowWhileSimulationPaused)) return;
        if (!_settingsDocument.Audio.IsSoundEffectivelyEnabled(incoming.SoundId)) return;

        DateTimeOffset now = _clock();
        double msSinceLastA = (now - _lastChannelAPlayUtc).TotalMilliseconds;

        // Info bell debounce so rapid fast-forward status updates don't machine-gun chime.
        if (!isRepeatPulse && incoming.SoundId == ScadaAudioSoundId.INFO_ADVISORY)
        {
            if ((now - _lastInfoPlayUtc).TotalMilliseconds < InfoBellDebounceMs)
            {
                return;
            }
        }

        // Strict Channel A monophonic priority rules:
        if (!isRepeatPulse && msSinceLastA < ChannelAPlayingWindowMs)
        {
            // Never cut off and restart the exact same alert sound while it is still playing.
            if (incoming.SoundId == _lastChannelASound)
            {
                return;
            }

            // Lower priority NEVER interrupts an active higher-priority alert.
            if (incoming.Priority < _lastChannelAPriority)
            {
                return;
            }

            // Equal priority within burst coalescing window coalesces to prevent stutter.
            if (incoming.Priority == _lastChannelAPriority && msSinceLastA < EqualPriorityCoalesceMs)
            {
                return;
            }
        }

        // Also never let a one-shot lower priority interrupt an active unsilenced higher repeating horn.
        if (!isRepeatPulse && _activeRepeatingSound.HasValue)
        {
            int activeHornPriority = ScadaAudioCatalog.Get(_activeRepeatingSound.Value).Priority;
            if (incoming.Priority < activeHornPriority)
            {
                return;
            }
        }

        if (_suppressAllPlayback) return;

        double vol = _settingsDocument.Audio.ComputeEffectiveVolume01(incoming.SoundId);
        if (vol <= 0.0) return;

        var resolved = _assetResolver.Resolve(incoming.SoundId);
        _backend.Play(ScadaAudioPlaybackSlot.CHANNEL_A_ANNUNCIATOR, resolved.FilePath, vol);

        _lastChannelASound = incoming.SoundId;
        _lastChannelAPriority = incoming.Priority;
        _lastChannelAPlayUtc = now;

        if (incoming.SoundId == ScadaAudioSoundId.INFO_ADVISORY)
        {
            _lastInfoPlayUtc = now;
        }

        if (incoming.RepeatsWhenActive)
        {
            _lastRepeatPulseUtc = now;
        }
    }

    private void PlayChannelBCue(ScadaAudioSoundId cueId)
    {
        if (_disposed || _suppressAllPlayback) return;
        // Per operator preference (A1): MUTE ALARMS mutes Channel A alarms only, keeping tactile Channel B cues
        // (respecting Master Audio Enable and per-sound Enable/Volume settings).
        if (!_settingsDocument.Audio.IsSoundEffectivelyEnabled(cueId)) return;

        double vol = _settingsDocument.Audio.ComputeEffectiveVolume01(cueId);
        if (vol <= 0.0) return;

        var resolved = _assetResolver.Resolve(cueId);
        _backend.Play(ScadaAudioPlaybackSlot.CHANNEL_B_TACTILE, resolved.FilePath, vol);
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();
}
