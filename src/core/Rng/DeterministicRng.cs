using System.Text;
using WindPark.Contracts.Supervision;

namespace WindPark.Core.Rng;

/// <summary>
/// Deterministic SplitMix64 PRNG seeded strictly from (masterSeed, moduleId, tick)
/// so independent threads/subsystems never share mutable RNG state or race on draw order.
/// </summary>
public sealed class DeterministicRng : ISeededRng
{
    private readonly ulong _masterSeed;
    private readonly string _moduleId;
    private readonly long _tick;
    private ulong _state;

    public DeterministicRng(ulong masterSeed, string moduleId, long tick)
    {
        _masterSeed = masterSeed;
        _moduleId = moduleId;
        _tick = tick;

        ulong hash = 14695981039346656037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(moduleId))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }

        _state = masterSeed ^ hash ^ (unchecked((ulong)tick) * 0x9E3779B97F4A7C15UL);
        // Warm up one mix round.
        _ = NextUInt64();
    }

    public ISeededRng DeriveSubstream(string childScope)
    {
        return new DeterministicRng(_masterSeed, $"{_moduleId}/{childScope}", _tick);
    }

    public ulong NextUInt64()
    {
        ulong z = (_state += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public double NextUnitDouble()
    {
        return (NextUInt64() >> 11) * (1.0 / (1UL << 53));
    }

    public double NextRange(double minInclusive, double maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            return minInclusive;
        }

        return minInclusive + (NextUnitDouble() * (maxExclusive - minInclusive));
    }
}
