using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Contracts.Domains;

namespace WindPark.Contracts.Presets;

public enum UpgradeCategory
{
    INFRASTRUCTURE,
    TURBINE_RETROFIT,
    BESS_SUB,
    WORKFORCE_BAY,
    PLANT_ACCESS,
    ADMIN_HQ
}

public enum UpgradeSysTab
{
    TURBINES,
    SUBSTATION,
    BESS,
    WORKFORCE,
    PLANT,
    HQ
}

public enum UpgradeScopeKind
{
    SUB_TIER,
    BESS_RACK,
    BESS_REPOWER,
    NEW_PAD,
    REPOWER,
    BEARING_REPLACEMENT,
    HIRE_CREW,
    TURBINE_RETROFIT,
    PLANT_UPGRADE
}

public enum UpgradeLotoGateKind
{
    NONE,
    TURBINE_LOTO,
    SUB_LOTO,
    BESS_LOTO,
    BESS_SOC_AND_LOTO,
    GEN_LOTO,
    UPS_LOTO,
    ATS_LOTO,
    CORRIDOR
}

public sealed record UpgradeCatalogItem(
    string Id,
    string Code,
    string ShortCode,
    UpgradeCategory Category,
    UpgradeSysTab SysTab,
    string SubGroup,
    string Name,
    string? OffshoreName,
    string Scope,
    UpgradeScopeKind ScopeKind,
    string Access,
    double CapexUsd,
    bool CapexDynamic,
    int DurationTicks,
    string DurationLabel,
    string Team,
    UpgradeLotoGateKind LotoGateKind,
    string LotoSummary,
    int MinSubstationTier,
    bool RequiresBess,
    bool GearedOnly,
    bool RequiresNoBladeHeaters,
    bool RequiresNoHwrt,
    bool RequiresNoStatcom,
    string? OtSensorNote,
    double HourlyOverheadUsd,
    double DailyRevenueUsd,
    IReadOnlyList<string> Phases,
    string Effect,
    IReadOnlyList<string> Perks,
    bool RequiresUps = false,
    bool RequiresAts = false,
    bool RequiresDiesel = false)
{
    public string GetDisplayName(SiteAccessMode accessMode) =>
        accessMode == SiteAccessMode.OFFSHORE && !string.IsNullOrWhiteSpace(OffshoreName)
            ? OffshoreName!
            : Name;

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
}

public sealed record UpgradeCatalogPreset(
    string SchemaVersion,
    string CatalogId,
    IReadOnlyList<UpgradeCatalogItem> Items);

/// <summary>
/// Loads and caches the 52-item data-driven construction, infrastructure, retrofit, and Admin HQ catalog
/// from data/upgrades/upgrade-catalog.json (BL-100).
/// </summary>
public static class UpgradeCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly object CacheLock = new();
    private static UpgradeCatalogPreset? _cached;
    private static Dictionary<string, UpgradeCatalogItem>? _cachedById;

    public static UpgradeCatalogPreset LoadDefault(string? startDirectory = null)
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
        UpgradeCatalogPreset result;
        if (path is not null)
        {
            string json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<UpgradeCatalogPreset>(json, JsonOptions);
            result = loaded is not null && loaded.Items.Count > 0
                ? loaded
                : new UpgradeCatalogPreset("0.4.0", "fallback-upgrade-catalog", Array.Empty<UpgradeCatalogItem>());
        }
        else
        {
            result = new UpgradeCatalogPreset("0.4.0", "fallback-upgrade-catalog", Array.Empty<UpgradeCatalogItem>());
        }

        if (startDirectory is null)
        {
            lock (CacheLock)
            {
                if (_cached is null)
                {
                    var index = new Dictionary<string, UpgradeCatalogItem>(result.Items.Count, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < result.Items.Count; i++)
                    {
                        index[result.Items[i].Id] = result.Items[i];
                    }
                    _cachedById = index;
                    Volatile.Write(ref _cached, result);
                }
                return _cached;
            }
        }

        return result;
    }

    public static IReadOnlyList<UpgradeCatalogItem> All => LoadDefault().Items;

    public static UpgradeCatalogItem? Find(string? upgradeId, UpgradeCatalogPreset? catalog = null)
    {
        if (string.IsNullOrWhiteSpace(upgradeId)) return null;
        string key = upgradeId.Trim();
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
        return items.FirstOrDefault(i => string.Equals(i.Id, key, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsFactoryEquippedOnUnit(
        TurbineUnitState turbine,
        TurbineModelPreset? model,
        UpgradeCatalogItem item)
    {
        var caps = model?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(turbine.Archetype);
        if (string.Equals(item.Id, "BLADE_ANTI_ICE_RETROFIT", StringComparison.OrdinalIgnoreCase) && caps.HasBladeHeaterSystem)
        {
            return true;
        }
        if (string.Equals(item.Id, "HWRT_CONTROL_PACK", StringComparison.OrdinalIgnoreCase) && caps.HighWindRideThroughSupported)
        {
            return true;
        }
        if (string.Equals(item.Id, "STATCOM_REACTIVE_KIT", StringComparison.OrdinalIgnoreCase)
            && caps.ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM)
        {
            return true;
        }
        if (string.Equals(item.Id, "YAW_BACKUP_BATTERY", StringComparison.OrdinalIgnoreCase) && caps.HasYawBackupBattery)
        {
            return true;
        }
        if (string.Equals(item.Id, "OIL_DEBRIS_CMS", StringComparison.OrdinalIgnoreCase)
            && turbine.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
            && caps.HasOilDebrisMonitor)
        {
            return true;
        }
        if (string.Equals(item.Id, "SPINNER_LIDAR_PACK", StringComparison.OrdinalIgnoreCase) && caps.HasSpinnerLidarPack)
        {
            return true;
        }
        if (string.Equals(item.Id, "HEATED_SONIC_ANEMOMETER", StringComparison.OrdinalIgnoreCase) && caps.HasHeatedSonicAnemometer)
        {
            return true;
        }
        return false;
    }

    public static bool IsRetrofitNotApplicableToUnit(
        TurbineUnitState turbine,
        UpgradeCatalogItem item,
        SiteAccessMode accessMode)
    {
        if (!item.IsApplicableToMap(accessMode)) return true;
        if (item.GearedOnly && turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS) return true;
        return false;
    }

    public static double ComputeTotalHqHourlyOverheadUsd(IReadOnlyList<string>? installedUpgrades)
    {
        if (installedUpgrades is null || installedUpgrades.Count == 0) return 0.0;
        double sum = 0.0;
        foreach (string id in installedUpgrades)
        {
            var spec = Find(id);
            if (spec is not null && spec.HourlyOverheadUsd > 0.0)
            {
                sum += spec.HourlyOverheadUsd;
            }
        }
        return sum;
    }

    public static double ComputeTotalDailyTourRevenueUsd(IReadOnlyList<string>? installedUpgrades)
    {
        if (installedUpgrades is null || installedUpgrades.Count == 0) return 0.0;
        double sum = 0.0;
        foreach (string id in installedUpgrades)
        {
            var spec = Find(id);
            if (spec is not null && spec.DailyRevenueUsd > 0.0)
            {
                sum += spec.DailyRevenueUsd;
            }
        }
        return sum;
    }

    private static string? TryLocateCatalogFile(string? startDirectory)
    {
        foreach (var root in new[] { startDirectory, AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var dir = new DirectoryInfo(root);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "data", "upgrades", "upgrade-catalog.json");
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
