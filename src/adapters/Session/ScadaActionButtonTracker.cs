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
    DateTimeOffset? RejectedAtUtc = null,
    string? StatusMessage = null);

/// <summary>
/// Session-wide, thread-safe ACTION_BTN lifecycle tracker shared by all open SCADA windows.
/// Guarantees zero-latency click feedback (t = 0 ms), mutex-group supersession, engine-verified
/// completion (zero artificial dwell or arbitrary tick timeouts), quiet ISA-101 1.4s solid
/// CONFIRMED_COMPLETE hold (zero blink), quiet 1.0s dim-amber REJECTED hold, and inverted
/// LOTO_SELECTED resolution. Locked to docs/ui/action-btn-reference.html (Rev 7).
/// </summary>
public sealed class ScadaActionButtonTracker : IDisposable
{
    /// <summary>
    /// Quiet ISA-101 solid Steel Blue confirmation hold duration (1.4s, zero blink)
    /// before a confirmed one-shot action cleanly returns to IDLE slate.
    /// </summary>
    public static readonly TimeSpan OneShotConfirmHoldDuration = TimeSpan.FromMilliseconds(1400);

    /// <summary>
    /// Quiet IEC 60073 dim-amber caution outline hold duration (1.0s, zero blink)
    /// when a command is rejected or aborted before returning cleanly to last-known state.
    /// </summary>
    public static readonly TimeSpan RejectionHoldDuration = TimeSpan.FromMilliseconds(1000);

    private readonly object _lock = new();
    private readonly Dictionary<string, TrackedActionButtonEntry> _byMutexGroup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TrackedActionButtonEntry> _completedOneShots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TrackedActionButtonEntry> _rejectedButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _consumedRejectedTicks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _consumedCompletedOneShotTicks = new(StringComparer.OrdinalIgnoreCase);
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
            string btnKey = BuildButtonKey(desc.ActionBtnTag, command.TargetEntityId);
            _completedOneShots.Remove(btnKey);
            _rejectedButtons.Remove(btnKey);
        }

        StatesChanged?.Invoke();
        return entry;
    }

    /// <summary>
    /// Immediately marks a command rejected (e.g., CommandRouter validation failure) so any
    /// pulse stops immediately into the quiet 1.0s dim-amber REJECTED outline hold.
    /// </summary>
    public void RecordImmediateRejection(CommandEnvelope command, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var desc = ActionButtonCatalog.Resolve(command);
        string btnKey = BuildButtonKey(desc.ActionBtnTag, command.TargetEntityId);
        long seq;
        lock (_lock)
        {
            _byMutexGroup.Remove(desc.MutexGroupKey);
            _completedOneShots.Remove(btnKey);
            seq = Interlocked.Increment(ref _sequence);
            _rejectedButtons[btnKey] = new TrackedActionButtonEntry(
                ActionBtnTag: desc.ActionBtnTag,
                CommandType: command.CommandType,
                Kind: desc.Kind,
                TargetEntityId: command.TargetEntityId,
                MutexGroupKey: desc.MutexGroupKey,
                State: ActionButtonLifecycleState.REJECTED,
                IssuedAtTick: command.IssuedAtTick,
                SequenceId: seq,
                RejectedAtUtc: DateTimeOffset.UtcNow,
                StatusMessage: reason);
        }

        ScheduleRejectionReset(btnKey, seq);
        StatesChanged?.Invoke();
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
        var newlyRejected = new List<(string Key, long Seq)>();

        lock (_lock)
        {
            var snapshotActuators = snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>();
            var executingByMutex = new Dictionary<string, ActiveActuatorRecord>(StringComparer.OrdinalIgnoreCase);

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
                    _byMutexGroup.TryGetValue(rec.MutexGroupKey, out var existing);
                    if (existing is not null && IsStaleReceiptForPending(existing, rec))
                    {
                        continue;
                    }
                    if (existing is not null && _byMutexGroup.Remove(rec.MutexGroupKey))
                    {
                        changed = true;
                    }
                    string btnKey = BuildButtonKey(rec.ActionBtnTag, rec.TargetEntityId);
                    long receiptTick = rec.CompletedTick ?? rec.StartedTick;
                    if ((_rejectedButtons.TryGetValue(btnKey, out var prevRej) && prevRej.IssuedAtTick == receiptTick)
                        || (_consumedRejectedTicks.TryGetValue(btnKey, out long lastConsumedRejTick) && receiptTick <= lastConsumedRejTick))
                    {
                        continue;
                    }
                    if (_completedOneShots.Remove(btnKey))
                    {
                        changed = true;
                    }
                    long seq = Interlocked.Increment(ref _sequence);
                    _consumedRejectedTicks[btnKey] = receiptTick;
                    _rejectedButtons[btnKey] = new TrackedActionButtonEntry(
                        ActionBtnTag: rec.ActionBtnTag,
                        CommandType: rec.CommandType,
                        Kind: rec.Kind,
                        TargetEntityId: rec.TargetEntityId,
                        MutexGroupKey: rec.MutexGroupKey,
                        State: ActionButtonLifecycleState.REJECTED,
                        IssuedAtTick: receiptTick,
                        SequenceId: seq,
                        RejectedAtUtc: DateTimeOffset.UtcNow,
                        StatusMessage: rec.StatusMessage);
                    newlyRejected.Add((btnKey, seq));
                    changed = true;
                }
                else if (rec.ProgressState == ActuatorProgressState.COMPLETED)
                {
                    _byMutexGroup.TryGetValue(rec.MutexGroupKey, out var existing);
                    if (existing is not null && IsStaleReceiptForPending(existing, rec))
                    {
                        continue;
                    }
                    if (existing is not null && _byMutexGroup.Remove(rec.MutexGroupKey))
                    {
                        changed = true;
                    }

                    string btnKey = BuildButtonKey(rec.ActionBtnTag, rec.TargetEntityId);
                    if (_rejectedButtons.Remove(btnKey))
                    {
                        changed = true;
                    }

                    if (rec.Kind == ActionButtonKind.ONE_SHOT)
                    {
                        long receiptTick = rec.CompletedTick ?? rec.StartedTick;
                        if ((_completedOneShots.TryGetValue(btnKey, out var prevDone) && prevDone.IssuedAtTick == receiptTick)
                            || (_consumedCompletedOneShotTicks.TryGetValue(btnKey, out long lastDoneTick) && receiptTick <= lastDoneTick))
                        {
                            continue;
                        }
                        long seq = Interlocked.Increment(ref _sequence);
                        _consumedCompletedOneShotTicks[btnKey] = receiptTick;
                        _completedOneShots[btnKey] = new TrackedActionButtonEntry(
                            ActionBtnTag: rec.ActionBtnTag,
                            CommandType: rec.CommandType,
                            Kind: ActionButtonKind.ONE_SHOT,
                            TargetEntityId: rec.TargetEntityId,
                            MutexGroupKey: rec.MutexGroupKey,
                            State: ActionButtonLifecycleState.CONFIRMED_COMPLETE,
                            IssuedAtTick: receiptTick,
                            SequenceId: seq,
                            OneShotCompletedAtUtc: DateTimeOffset.UtcNow,
                            StatusMessage: rec.StatusMessage);
                        newlyCompletedOneShots.Add((btnKey, seq));
                        changed = true;
                    }
                }
            }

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

            foreach (var key in _byMutexGroup.Keys.ToList())
            {
                if (executingByMutex.ContainsKey(key))
                {
                    continue;
                }

                var pending = _byMutexGroup[key];
                if (snapshot.Tick > pending.IssuedAtTick)
                {
                    _byMutexGroup.Remove(key);
                    changed = true;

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

            var now = DateTimeOffset.UtcNow;
            foreach (var key in _completedOneShots.Keys.ToList())
            {
                var done = _completedOneShots[key];
                if (done.OneShotCompletedAtUtc.HasValue && (now - done.OneShotCompletedAtUtc.Value) >= OneShotConfirmHoldDuration)
                {
                    _completedOneShots.Remove(key);
                    changed = true;
                }
            }

            foreach (var key in _rejectedButtons.Keys.ToList())
            {
                var rej = _rejectedButtons[key];
                if (rej.RejectedAtUtc.HasValue && (now - rej.RejectedAtUtc.Value) >= RejectionHoldDuration)
                {
                    _rejectedButtons.Remove(key);
                    changed = true;
                }
            }
        }

        foreach (var (btnKey, seq) in newlyCompletedOneShots)
        {
            ScheduleOneShotHoldReset(btnKey, seq);
        }

        foreach (var (btnKey, seq) in newlyRejected)
        {
            ScheduleRejectionReset(btnKey, seq);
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
        bool isLockedRed = false,
        bool isLotoSelectedStyle = false)
    {
        string btnKey = BuildButtonKey(actionBtnTag, targetEntityId);
        var now = DateTimeOffset.UtcNow;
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
                    || (now - completed.OneShotCompletedAtUtc.Value) < OneShotConfirmHoldDuration)
                {
                    return ActionButtonLifecycleState.CONFIRMED_COMPLETE;
                }
            }

            if (_rejectedButtons.TryGetValue(btnKey, out var rejected))
            {
                if (!rejected.RejectedAtUtc.HasValue
                    || (now - rejected.RejectedAtUtc.Value) < RejectionHoldDuration)
                {
                    return ActionButtonLifecycleState.REJECTED;
                }
            }
        }

        if (isLockedRed)
        {
            return ActionButtonLifecycleState.LOCKED_RED;
        }

        if (isConfirmedOnSnapshot)
        {
            return isLotoSelectedStyle
                ? ActionButtonLifecycleState.LOTO_SELECTED
                : ActionButtonLifecycleState.CONFIRMED_SELECTED;
        }

        return ActionButtonLifecycleState.IDLE;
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
    /// Immediately clears all active one-shot confirmation and rejection holds (useful in deterministic tests).
    /// </summary>
    public void ClearCompletedOneShots()
    {
        bool changed;
        lock (_lock)
        {
            changed = _completedOneShots.Count > 0 || _rejectedButtons.Count > 0;
            _completedOneShots.Clear();
            _rejectedButtons.Clear();
            _consumedRejectedTicks.Clear();
            _consumedCompletedOneShotTicks.Clear();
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
            changed = _byMutexGroup.Count > 0 || _completedOneShots.Count > 0 || _rejectedButtons.Count > 0;
            _byMutexGroup.Clear();
            _completedOneShots.Clear();
            _rejectedButtons.Clear();
            _consumedRejectedTicks.Clear();
            _consumedCompletedOneShotTicks.Clear();
        }
        if (changed)
        {
            StatesChanged?.Invoke();
        }
    }

    private void ScheduleOneShotHoldReset(string btnKey, long seq)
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
        }, null, OneShotConfirmHoldDuration, Timeout.InfiniteTimeSpan);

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

    private void ScheduleRejectionReset(string btnKey, long seq)
    {
        Timer? timer = null;
        timer = new Timer(_ =>
        {
            bool changed = false;
            lock (_lock)
            {
                if (_rejectedButtons.TryGetValue(btnKey, out var current) && current.SequenceId == seq)
                {
                    _rejectedButtons.Remove(btnKey);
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
        }, null, RejectionHoldDuration, Timeout.InfiniteTimeSpan);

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

    private static bool IsStaleReceiptForPending(TrackedActionButtonEntry existing, ActiveActuatorRecord rec)
    {
        long receiptTick = rec.CompletedTick ?? rec.StartedTick;
        if (existing.IssuedAtTick > receiptTick)
        {
            return true;
        }
        return !string.Equals(existing.ActionBtnTag, rec.ActionBtnTag, StringComparison.OrdinalIgnoreCase)
            || !ScopeMatches(existing.TargetEntityId, rec.TargetEntityId);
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
