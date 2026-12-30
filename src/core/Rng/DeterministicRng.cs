using System.Text;
using WindPark.Contracts.Supervision;

namespace WindPark.Core.Rng;

/// <summary>
/// Deterministic SplitMix64 PRNG seeded strictly from (masterSeed, moduleId, tick)
/// so independent threads/subsystems never share mutable RNG state or race on draw order.
/// Uses incremental stack-buffered UTF-8 FNV-1a hashing so constructor and DeriveSubstream
/// allocate zero byte[] or concatenated path strings while staying 100% bit-identical to Encoding.UTF8.GetBytes.
/// </summary>
public sealed class DeterministicRng : ISeededRng
{
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    private readonly ulong _masterSeed;
    private readonly ulong _moduleHash;
    private readonly long _tick;
    private ulong _state;

    public DeterministicRng(ulong masterSeed, string moduleId, long tick)
        : this(masterSeed, HashUtf8(FnvOffsetBasis, (moduleId ?? string.Empty).AsSpan()), tick)
    {
    }

    private DeterministicRng(ulong masterSeed, ulong precomputedModuleHash, long tick)
    {
        _masterSeed = masterSeed;
        _moduleHash = precomputedModuleHash;
        _tick = tick;

        _state = masterSeed ^ precomputedModuleHash ^ (unchecked((ulong)tick) * 0x9E3779B97F4A7C15UL);
        // Warm up one mix round.
        _ = NextUInt64();
    }

    public ISeededRng DeriveSubstream(string childScope)
    {
        ulong slashHash = (_moduleHash ^ (byte)'/') * FnvPrime;
        ulong childHash = HashUtf8(slashHash, (childScope ?? string.Empty).AsSpan());
        return new DeterministicRng(_masterSeed, childHash, _tick);
    }

    private static ulong HashUtf8(ulong hash, ReadOnlySpan<char> chars)
    {
        if (chars.IsEmpty)
        {
            return hash;
        }

        // Fast ASCII path (covers 100% of module & sensor IDs in 1 pass with zero Encoder state).
        int idx = 0;
        while (idx < chars.Length && chars[idx] <= 0x7F)
        {
            hash ^= (byte)chars[idx];
            hash *= FnvPrime;
            idx++;
        }

        if (idx == chars.Length)
        {
            return hash;
        }

        // Full UTF-8 streaming fallback for any non-ASCII tail (surrogate-safe, zero heap byte[] allocation).
        Span<byte> utf8Buf = stackalloc byte[256];
        ReadOnlySpan<char> remaining = chars[idx..];
        Encoder encoder = Encoding.UTF8.GetEncoder();
        bool completed = false;
        while (!completed)
        {
            encoder.Convert(remaining, utf8Buf, flush: true, out int charsUsed, out int bytesUsed, out completed);
            for (int b = 0; b < bytesUsed; b++)
            {
                hash ^= utf8Buf[b];
                hash *= FnvPrime;
            }
            remaining = remaining[charsUsed..];
        }

        return hash;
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
