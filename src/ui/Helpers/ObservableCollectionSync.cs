using System.Collections.ObjectModel;

namespace WindPark.UI.Helpers;

/// <summary>
/// Shared in-place WPF <see cref="ObservableCollection{T}"/> synchronizers that preserve item containers,
/// focus, scroll offset, open ComboBox popups, and DataGrid row selection across high-frequency (10x-100x)
/// SCADA snapshot ticks without firing destructive <c>NotifyCollectionChangedAction.Reset</c> (<c>.Clear()</c>).
/// </summary>
public static class ObservableCollectionSync
{
    public static bool SyncInPlace<T>(
        ObservableCollection<T> target,
        IReadOnlyList<T> desired,
        IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);

        if (desired.Count == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
                return true;
            }
            return false;
        }

        bool changed = false;
        var eq = comparer ?? EqualityComparer<T>.Default;
        int common = Math.Min(target.Count, desired.Count);
        for (int i = 0; i < common; i++)
        {
            if (!eq.Equals(target[i], desired[i]))
            {
                target[i] = desired[i];
                changed = true;
            }
        }

        for (int i = common; i < desired.Count; i++)
        {
            target.Add(desired[i]);
            changed = true;
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Keyed in-place synchronizer for mutable row ViewModels: updates existing instances via <paramref name="updateRow"/>,
    /// moves reordered rows via <see cref="ObservableCollection{T}.Move"/>, inserts newly added keys, and removes
    /// stale keys without ever tearing down surviving WPF item containers.
    /// </summary>
    public static void SyncByKey<TSource, TRow, TKey>(
        ObservableCollection<TRow> target,
        IReadOnlyList<TSource> desired,
        Func<TSource, TKey> sourceKey,
        Func<TRow, TKey> rowKey,
        Func<TSource, TRow> createRow,
        Action<TRow, TSource>? updateRow = null,
        IEqualityComparer<TKey>? keyComparer = null)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(sourceKey);
        ArgumentNullException.ThrowIfNull(rowKey);
        ArgumentNullException.ThrowIfNull(createRow);

        if (desired.Count == 0)
        {
            if (target.Count > 0)
            {
                target.Clear();
            }
            return;
        }

        var cmp = keyComparer ?? EqualityComparer<TKey>.Default;
        var desiredKeys = new HashSet<TKey>(desired.Count, cmp);
        for (int i = 0; i < desired.Count; i++)
        {
            desiredKeys.Add(sourceKey(desired[i]));
        }

        // 1. Remove rows whose key is no longer present (reverse order minimizes index shifting).
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredKeys.Contains(rowKey(target[i])))
            {
                target.RemoveAt(i);
            }
        }

        // 2. Align order, insert new rows, and update existing rows in place.
        for (int i = 0; i < desired.Count; i++)
        {
            var src = desired[i];
            TKey key = sourceKey(src);

            if (i < target.Count && cmp.Equals(rowKey(target[i]), key))
            {
                updateRow?.Invoke(target[i], src);
                continue;
            }

            int existingIdx = -1;
            for (int j = i + 1; j < target.Count; j++)
            {
                if (cmp.Equals(rowKey(target[j]), key))
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                var row = target[existingIdx];
                target.Move(existingIdx, i);
                updateRow?.Invoke(row, src);
            }
            else
            {
                target.Insert(i, createRow(src));
            }
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }
}
