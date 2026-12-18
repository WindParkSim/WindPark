using WindPark.Contracts.Domains;

namespace WindPark.Core.Store;

/// <summary>
/// Tier-0 Canonical State Store holding immutable world state snapshots.
/// Engines never mutate state in place; patches are applied atomically at stage commit barriers.
/// </summary>
public sealed class CanonicalStateStore
{
    private SimulationWorldState _current;

    public CanonicalStateStore(SimulationWorldState initialState)
    {
        _current = initialState ?? throw new ArgumentNullException(nameof(initialState));
    }

    public SimulationWorldState Snapshot => _current;

    public void Commit(Func<SimulationWorldState, SimulationWorldState> patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        _current = patch(_current);
    }
}
