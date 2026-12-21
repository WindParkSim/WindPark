using WindPark.Contracts.Common;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.Session;

public sealed record TrackedActionButtonEntry(
    string ActionBtnTag,
    CommandType CommandType,
    ActionButtonKind Kind,
    string? TargetEntityId,
    string MutexGroupKey,
    ActionButtonLifecycleState State,
    long IssuedAtTick,
    long SequenceId,
    DateTimeOffset? OneShotCompletedAtUtc = null,
    string? StatusMessage = null);

/// <summary>
/// Session-wide, thread-safe ACTION_BTN lifecycle tracker shared by all open SCADA windows.
/// Guarantees zero-latency click feedback (t = 0 ms), mutex-group supersession, engine-verified
/// completion (zero artificial dwell or arbitrary tick timeouts), one-shot 3x outline-flash
/// completion tracking, and immediate rejection/offline abort handling.
/// Locked to docs/ui/action-btn-reference.html.
/// </summary>
public sealed class ScadaActionButtonTracker : IDisposable
{
    /// <summary>
    /// Matches the 3x Bright Teal outline flash duration (0.38s * 6 alternate = 2.28s + small buffer)
    /// before a confirmed one-shot action cleanly returns to IDLE slate.
    /// </summary>
    public static readonly TimeSpan OneShotFlashDuration = TimeSpan.FromMilliseconds(2350);

    private readonly object _lock = new();
    private readonly Dictionary<string, TrackedActionButtonEntry> _byMutexGroup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TrackedActionButtonEntry> _completedOneShots = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Timer> _pendingResetTimers = new();
    private long _sequence;
    private bool _isPaused;
    private bool _disposed;

    public event Action? StatesChanged;

    public bool IsPaused
    {
        get
        {
            lock (_lock) return _isPaused;
        }
    }

    public void SetPaused(bool paused)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_isPaused == paused) return;
            _isPaused = paused;
            foreach (var key in _byMutexGroup.Keys.ToList())
            {
                var entry = _byMutexGroup[key];
                if (paused && entry.State == ActionButtonLifecycleState.EXECUTING)
                {
                    _byMutexGroup[key] = entry with { State = ActionButtonLifecycleState.QUEUED_PAUSED };
                    changed = true;
                }
                else if (!paused && entry.State == ActionButtonLifecycleState.QUEUED_PAUSED)
                {
                    _byMutexGroup[key] = entry with { State = ActionButtonLifecycleState.EXECUTING };
                    changed = true;
                }
            }
        }

        if (changed)
        {
            StatesChanged?.Invoke();
        }
    }

    /// <summary>
    /// Synchronously records a newly submitted operator command at t = 0 ms (before any simulation tick).
    /// Supersedes any conflicting pending command in the same mutex group while leaving unrelated
    /// mutex groups untouched.
    /// </summary>
    public TrackedActionButtonEntry RecordSubmission(CommandEnvelope command, bool isPaused)
    {
        ArgumentNullException.ThrowIfNull(command);
        var desc = ActionButtonCatalog.Resolve(command);
        TrackedActionButtonEntry entry;
        lock (_lock)
        {
            _isPaused = isPaused;
            long seq = Interlocked.Increment(ref _sequence);
            var initialState = isPaused
                ? ActionButtonLifecycleState.QUEUED_PAUSED
                : ActionButtonLifecycleState.EXECUTING;

            entry = new TrackedActionButtonEntry(
                ActionBtnTag: desc.ActionBtnTag,
                CommandType: command.CommandType,
                Kind: desc.Kind,
                TargetEntityId: command.TargetEntityId,
                MutexGroupKey: desc.MutexGroupKey,
                State: initialState,
                IssuedAtTick: command.IssuedAtTick,
                SequenceId: seq);

            _byMutexGroup[desc.MutexGroupKey] = entry;
            // Clear any lingering one-shot flash for the same key so a re-click starts cleanly.
            _completedOneShots.Remove(BuildButtonKey(desc.ActionBtnTag, command.TargetEntityId));
        }

        StatesChanged?.Invoke();
        return entry;
    }

    /// <summary>
    /// Immediately marks a command rejected (e.g., CommandRouter validation failure) so any
    /// pulse stops immediately with no Bright Teal outline.
    /// </summary>
    public void RecordImmediateRejection(CommandEnvelope command, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var desc = ActionButtonCatalog.Resolve(command);
        bool changed;
        lock (_lock)
        {
            changed = _byMutexGroup.Remove(desc.MutexGroupKey);
            _completedOneShots.Remove(BuildButtonKey(desc.ActionBtnTag, command.TargetEntityId));
        }
        if (changed)
        {
            StatesChanged?.Invoke();
        }
    }

    /// <summary>
    /// Reconciles local optimistic pending entries against the engine-authoritative ScadaSnapshot.ActiveActuators.
    /// Never stops an active EXECUTING pulse prematurely — holds until engine confirms COMPLETED,
    /// aborts/REJECTED, or drops out of ActiveActuators after the command's execution tick.
    /// </summary>
    public void ReconcileSnapshot(ScadaSnapshot snapshot, bool suppressEvent = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        bool changed = false;
        var newlyCompletedOneShots = new List<(string Key, long Seq)>();

        lock (_lock)
        {
            var snapshotActuators = snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>();
            var executingByMutex = new Dictionary<string, ActiveActuatorRecord>(StringComparer.OrdinalIgnoreCase);

            // Pass 1: Index live EXECUTING records and apply explicit COMPLETED / REJECTED receipts.
            foreach (var rec in snapshotActuators)
            {
                if (rec.ProgressState == ActuatorProgressState.EXECUTING)
                {
                    executingByMutex[rec.MutexGroupKey] = rec;
                }
            }

            foreach (var rec in snapshotActuators)
            {
                if (rec.ProgressState == ActuatorProgressState.REJECTED)
                {
                    if (_byMutexGroup.Remove(rec.MutexGroupKey))
                    {
                        changed = true;
                    }
                    if (_completedOneShots.Remove(BuildButtonKey(rec.ActionBtnTag, rec.TargetEntityId)))
                    {
                        changed = true;
                    }
                }
                else if (rec.ProgressState == ActuatorProgressState.COMPLETED)
                {
                    _byMutexGroup.TryGetValue(rec.MutexGroupKey, out var existing);
                    if (_byMutexGroup.Remove(rec.MutexGroupKey))
                    {
                        changed = true;
                    }

                    if (rec.Kind == ActionButtonKind.ONE_SHOT)
                    {
                        string btnKey = BuildButtonKey(rec.ActionBtnTag, rec.TargetEntityId);
                        long seq = Interlocked.Increment(ref _sequence);
                        _completedOneShots[btnKey] = new TrackedActionButtonEntry(
                            ActionBtnTag: rec.ActionBtnTag,
                            CommandType: rec.CommandType,
                            Kind: ActionButtonKind.ONE_SHOT,
                            TargetEntityId: rec.TargetEntityId,
                            MutexGroupKey: rec.MutexGroupKey,
                            State: ActionButtonLifecycleState.CONFIRMED_COMPLETE,
                            IssuedAtTick: existing?.IssuedAtTick ?? rec.StartedTick,
                            SequenceId: seq,
                            OneShotCompletedAtUtc: DateTimeOffset.UtcNow,
                            StatusMessage: rec.StatusMessage);
                        newlyCompletedOneShots.Add((btnKey, seq));
                        changed = true;
                    }
                }
            }

            // Pass 2: Sync ongoing EXECUTING actuators from the snapshot (covers actions initiated from another window or headless script).
            foreach (var (mutexKey, rec) in executingByMutex)
            {
                var liveState = _isPaused
                    ? ActionButtonLifecycleState.QUEUED_PAUSED
                    : ActionButtonLifecycleState.EXECUTING;

                if (!_byMutexGroup.TryGetValue(mutexKey, out var existing)
                    || !string.Equals(existing.ActionBtnTag, rec.ActionBtnTag, StringComparison.OrdinalIgnoreCase)
                    || existing.State != liveState)
                {
                    _byMutexGroup[mutexKey] = new TrackedActionButtonEntry(
                        ActionBtnTag: rec.ActionBtnTag,
                        CommandType: rec.CommandType,
                        Kind: rec.Kind,
                        TargetEntityId: rec.TargetEntityId,
                        MutexGroupKey: mutexKey,
                        State: liveState,
                        IssuedAtTick: existing?.IssuedAtTick ?? rec.StartedTick,
                        SequenceId: existing?.SequenceId ?? Interlocked.Increment(ref _sequence),
                        StatusMessage: rec.StatusMessage);
                    changed = true;
                }
            }

            // Pass 3: Reconcile pending commands whose execution tick has already elapsed and have no active EXECUTING actuator remaining.
            foreach (var key in _byMutexGroup.Keys.ToList())
            {
                if (executingByMutex.ContainsKey(key))
                {
                    continue; // Still physically executing — NEVER cut pulse short!
                }

                var pending = _byMutexGroup[key];
                // Commands queued on tick T execute on tick T+1. Once snapshot.Tick > IssuedAtTick
                // and the engine reports no ongoing EXECUTING transition for this mutex group,
                // the command has finished (or settled synchronously on tick T+1).
                if (snapshot.Tick > pending.IssuedAtTick)
                {
                    _byMutexGroup.Remove(key);
                    changed = true;

                    // If a 1-tick ONE_SHOT command completed cleanly without emitting an explicit receipt,
                    // trigger its 3x Bright Teal outline flash -> Idle cleanly.
                    if (pending.Kind == ActionButtonKind.ONE_SHOT)
                    {
                        string btnKey = BuildButtonKey(pending.ActionBtnTag, pending.TargetEntityId);
                        if (!_completedOneShots.ContainsKey(btnKey))
                        {
                            long seq = Interlocked.Increment(ref _sequence);
                            _completedOneShots[btnKey] = pending with
                            {
                                State = ActionButtonLifecycleState.CONFIRMED_COMPLETE,
                                SequenceId = seq,
                                OneShotCompletedAtUtc = DateTimeOffset.UtcNow
                            };
                            newlyCompletedOneShots.Add((btnKey, seq));
                        }
                    }
                }
            }

            // Pass 4: Prune expired one-shot completion flashes.
            var now = DateTimeOffset.UtcNow;
            foreach (var key in _completedOneShots.Keys.ToList())
            {
                var done = _completedOneShots[key];
                if (done.OneShotCompletedAtUtc.HasValue && (now - done.OneShotCompletedAtUtc.Value) >= OneShotFlashDuration)
                {
                    _completedOneShots.Remove(key);
                    changed = true;
                }
            }
        }

        // Schedule deterministic auto-clear to IDLE after the 3x Bright Teal outline flash finishes (~2.35s).
        foreach (var (btnKey, seq) in newlyCompletedOneShots)
        {
            ScheduleOneShotFlashReset(btnKey, seq);
        }

        if (changed && !suppressEvent)
        {
            StatesChanged?.Invoke();
        }
    }

    /// <summary>
    /// Computes the exact canonical ActionButtonLifecycleState for a specific button across any window.
    /// </summary>
    public ActionButtonLifecycleState ResolveState(
        string actionBtnTag,
        string? targetEntityId,
        bool isConfirmedOnSnapshot,
        bool isLockedRed = false)
    {
        string btnKey = BuildButtonKey(actionBtnTag, targetEntityId);
        lock (_lock)
        {
            foreach (var entry in _byMutexGroup.Values)
            {
                if (string.Equals(entry.ActionBtnTag, actionBtnTag, StringComparison.OrdinalIgnoreCase)
                    && ScopeMatches(entry.TargetEntityId, targetEntityId))
                {
                    return entry.State;
                }
            }

            if (_completedOneShots.TryGetValue(btnKey, out var completed))
            {
                if (!completed.OneShotCompletedAtUtc.HasValue
                    || (DateTimeOffset.UtcNow - completed.OneShotCompletedAtUtc.Value) < OneShotFlashDuration)
                {
                    return ActionButtonLifecycleState.CONFIRMED_COMPLETE;
                }
            }
        }

        if (isLockedRed)
        {
            return ActionButtonLifecycleState.LOCKED_RED;
        }

        return isConfirmedOnSnapshot
            ? ActionButtonLifecycleState.CONFIRMED_SELECTED
            : ActionButtonLifecycleState.IDLE;
    }

    /// <summary>
    /// Returns true if the exact button is already queued or executing (repeat-click guard).
    /// </summary>
    public bool IsButtonBusy(string actionBtnTag, string? targetEntityId)
    {
        var state = ResolveState(actionBtnTag, targetEntityId, isConfirmedOnSnapshot: false);
        return state is ActionButtonLifecycleState.QUEUED_PAUSED or ActionButtonLifecycleState.EXECUTING;
    }

    /// <summary>
    /// Returns true if any command in the given mutex group is currently queued or executing.
    /// </summary>
    public bool TryGetPendingByMutex(string mutexGroupKey, out TrackedActionButtonEntry? entry)
    {
        lock (_lock)
        {
            return _byMutexGroup.TryGetValue(mutexGroupKey, out entry);
        }
    }

    /// <summary>
    /// Returns a snapshot copy of all currently tracked pending entries (for diagnostics & tests).
    /// </summary>
    public IReadOnlyList<TrackedActionButtonEntry> GetActiveEntries()
    {
        lock (_lock)
        {
            return _byMutexGroup.Values.ToList();
        }
    }

    /// <summary>
    /// Immediately clears all expired or active one-shot completion flashes (useful in deterministic tests).
    /// </summary>
    public void ClearCompletedOneShots()
    {
        bool changed;
        lock (_lock)
        {
            changed = _completedOneShots.Count > 0;
            _completedOneShots.Clear();
        }
        if (changed)
        {
            StatesChanged?.Invoke();
        }
    }

    public void Reset()
    {
        bool changed;
        lock (_lock)
        {
            changed = _byMutexGroup.Count > 0 || _completedOneShots.Count > 0;
            _byMutexGroup.Clear();
            _completedOneShots.Clear();
        }
        if (changed)
        {
            StatesChanged?.Invoke();
        }
    }

    private void ScheduleOneShotFlashReset(string btnKey, long seq)
    {
        Timer? timer = null;
        timer = new Timer(_ =>
        {
            bool changed = false;
            lock (_lock)
            {
                if (_completedOneShots.TryGetValue(btnKey, out var current) && current.SequenceId == seq)
                {
                    _completedOneShots.Remove(btnKey);
                    changed = true;
                }
                if (timer is not null)
                {
                    _pendingResetTimers.Remove(timer);
                }
            }
            timer?.Dispose();
            if (changed && !_disposed)
            {
                StatesChanged?.Invoke();
            }
        }, null, OneShotFlashDuration, Timeout.InfiniteTimeSpan);

        lock (_lock)
        {
            if (_disposed)
            {
                timer.Dispose();
            }
            else
            {
                _pendingResetTimers.Add(timer);
            }
        }
    }

    private static string BuildButtonKey(string actionBtnTag, string? targetEntityId)
    {
        string scope = string.IsNullOrWhiteSpace(targetEntityId) ? "PLANT" : targetEntityId.Trim().ToUpperInvariant();
        return $"{scope}|{actionBtnTag.Trim().ToUpperInvariant()}";
    }

    private static bool ScopeMatches(string? a, string? b)
    {
        string sa = string.IsNullOrWhiteSpace(a) ? "PLANT" : a.Trim();
        string sb = string.IsNullOrWhiteSpace(b) ? "PLANT" : b.Trim();
        return string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        List<Timer> toDispose;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            toDispose = _pendingResetTimers.ToList();
            _pendingResetTimers.Clear();
        }
        foreach (var t in toDispose)
        {
            t.Dispose();
        }
    }
}
