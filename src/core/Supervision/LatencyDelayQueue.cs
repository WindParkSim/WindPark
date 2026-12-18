namespace WindPark.Core.Supervision;

/// <summary>
/// Deterministic virtual-clock delay queue that holds module outputs until their
/// DeliverAtTick arrives. Scales seamlessly across 1x..30x fast-forward without Thread.Sleep.
/// </summary>
public sealed class LatencyDelayQueue<T>
{
    private readonly List<(long DeliverAtTick, string SortKey, long Sequence, T Payload)> _pending = new();
    private long _nextSequence;

    public void Enqueue(long deliverAtTick, string sortKey, T payload)
    {
        _pending.Add((deliverAtTick, sortKey, _nextSequence++, payload));
    }

    public IReadOnlyList<T> DrainReady(long currentTick)
    {
        if (_pending.Count == 0)
        {
            return Array.Empty<T>();
        }

        var ready = new List<(long DeliverAtTick, string SortKey, long Sequence, T Payload)>();
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].DeliverAtTick <= currentTick)
            {
                ready.Add(_pending[i]);
                _pending.RemoveAt(i);
            }
        }

        ready.Sort(static (a, b) =>
        {
            int tickCmp = a.DeliverAtTick.CompareTo(b.DeliverAtTick);
            if (tickCmp != 0) return tickCmp;
            int keyCmp = string.CompareOrdinal(a.SortKey, b.SortKey);
            if (keyCmp != 0) return keyCmp;
            return a.Sequence.CompareTo(b.Sequence);
        });

        var result = new List<T>(ready.Count);
        foreach (var item in ready)
        {
            result.Add(item.Payload);
        }

        return result;
    }

    public int PendingCount => _pending.Count;
}
