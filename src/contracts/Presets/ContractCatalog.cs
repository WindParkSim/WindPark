using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Contracts.Domains;

namespace WindPark.Contracts.Presets;

public sealed record ContractTierSpec(
    int Tier,
    string Label,
    double TargetValue,
    double PayoutUsd);

public sealed record ContractCatalogItem(
    string ContractId,
    ContractTrack Track,
    string Title,
    string IssuingAuthority,
    string Description,
    string Access,
    ContractRepeatMode RepeatMode,
    int CooldownDays,
    int MinCommissionedTurbines,
    double PayoutUsd,
    ContractEvaluatorType EvaluatorType,
    bool RepeatableAfterMaxTier = false,
    IReadOnlyList<ContractTierSpec>? Tiers = null,
    IReadOnlyDictionary<string, JsonElement>? Parameters = null,
    bool RequiresResidentialNoisePermit = false,
    bool RequiresBatActivity = false)
{
    public bool IsApplicableToMap(SiteAccessMode accessMode)
    {
        if (string.Equals(Access, "ONSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return accessMode == SiteAccessMode.ONSHORE;
        }
        if (string.Equals(Access, "OFFSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return accessMode == SiteAccessMode.OFFSHORE;
        }
        return true;
    }

    public bool IsApplicableToSite(
        SiteAccessMode accessMode,
        bool residentialNoisePermitEnabled,
        bool batActivityEnabled)
    {
        if (!IsApplicableToMap(accessMode))
        {
            return false;
        }
        if (RequiresResidentialNoisePermit && !residentialNoisePermitEnabled)
        {
            return false;
        }
        if (RequiresBatActivity && !batActivityEnabled)
        {
            return false;
        }
        return true;
    }

    public ContractTierSpec? ResolveTier(int tier)
    {
        if (Tiers is not { Count: > 0 })
        {
            return null;
        }

        return Tiers.FirstOrDefault(t => t.Tier == tier)
            ?? Tiers[^1];
    }

    public double ResolveBasePayoutUsd(int tier) =>
        ResolveTier(tier)?.PayoutUsd ?? PayoutUsd;

    public double GetParamDouble(string key, double fallback)
    {
        if (Parameters is not null && Parameters.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number)
        {
            return el.GetDouble();
        }
        return fallback;
    }

    public int GetParamInt(string key, int fallback)
    {
        if (Parameters is not null && Parameters.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number)
        {
            return el.GetInt32();
        }
        return fallback;
    }

    public bool GetParamBool(string key, bool fallback = false)
    {
        if (Parameters is not null && Parameters.TryGetValue(key, out var el))
        {
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
        }
        return fallback;
    }

    public string? GetParamString(string key)
    {
        if (Parameters is not null && Parameters.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.String)
        {
            return el.GetString();
        }
        return null;
    }

    public IReadOnlyList<string> GetParamStringArray(string key)
    {
        if (Parameters is not null && Parameters.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>(el.GetArrayLength());
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string? s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        list.Add(s);
                    }
                }
            }
            return list;
        }
        return Array.Empty<string>();
    }
}

public sealed record ContractCatalogPreset(
    string SchemaVersion,
    string CatalogId,
    IReadOnlyList<ContractCatalogItem> Items);

/// <summary>
/// Loads and caches the declarative 21-contract progression catalog from
/// data/contracts/contract-catalog.json (BL-108).
/// </summary>
public static class ContractCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly object CacheLock = new();
    private static ContractCatalogPreset? _cached;
    private static Dictionary<string, ContractCatalogItem>? _cachedById;

    public static ContractCatalogPreset LoadDefault(string? startDirectory = null)
    {
        if (startDirectory is null)
        {
            var existing = Volatile.Read(ref _cached);
            if (existing is not null)
            {
                return existing;
            }
        }

        string? path = TryLocateCatalogFile(startDirectory);
        ContractCatalogPreset result;
        if (path is not null)
        {
            string json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<ContractCatalogPreset>(json, JsonOptions);
            result = loaded is not null && loaded.Items.Count > 0
                ? loaded
                : new ContractCatalogPreset("0.1.0", "fallback-contract-catalog", Array.Empty<ContractCatalogItem>());
        }
        else
        {
            result = new ContractCatalogPreset("0.1.0", "fallback-contract-catalog", Array.Empty<ContractCatalogItem>());
        }

        if (startDirectory is null)
        {
            lock (CacheLock)
            {
                if (_cached is null)
                {
                    var index = new Dictionary<string, ContractCatalogItem>(result.Items.Count, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < result.Items.Count; i++)
                    {
                        index[result.Items[i].ContractId] = result.Items[i];
                    }
                    _cachedById = index;
                    Volatile.Write(ref _cached, result);
                }
                return _cached;
            }
        }

        return result;
    }

    public static IReadOnlyList<ContractCatalogItem> All => LoadDefault().Items;

    public static ContractCatalogItem? Find(string? contractId, ContractCatalogPreset? catalog = null)
    {
        if (string.IsNullOrWhiteSpace(contractId)) return null;
        string key = contractId.Trim();
        if (catalog is null)
        {
            LoadDefault();
            var byId = _cachedById;
            if (byId is not null)
            {
                return byId.TryGetValue(key, out var hit) ? hit : null;
            }
        }

        var items = (catalog ?? LoadDefault()).Items;
        return items.FirstOrDefault(i => string.Equals(i.ContractId, key, StringComparison.OrdinalIgnoreCase));
    }

    private static string? TryLocateCatalogFile(string? startDirectory)
    {
        foreach (var root in new[] { startDirectory, AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var dir = new DirectoryInfo(root);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "data", "contracts", "contract-catalog.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
                dir = dir.Parent;
            }
        }
        return null;
    }
}
