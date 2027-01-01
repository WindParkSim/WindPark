using System.Collections.Concurrent;
using System.IO;
using WindPark.Contracts.Presets;
using WindPark.Core.Presets;

namespace WindPark.Adapters.Catalog;

/// <summary>
/// Presentation-layer seam exposing discovered US-state MapPresets and TurbineModelPresets
/// to WindPark.UI without allowing UI projects to depend on WindPark.Core directly (BL-008 / BL-041).
/// Caches immutable preset bundles per canonical data directory so UI dialogs never re-read JSON
/// or re-scan event/wrench catalogs from disk on open (BL-122).
/// </summary>
public sealed record MapEligibleChaosCatalog(
    MapPreset Map,
    IReadOnlyList<EventDefinition> EligibleEvents,
    IReadOnlyList<WrenchDefinition> EligibleWrenches);

public static class MapCatalogAdapter
{
    private sealed record SharedCatalogs(
        IReadOnlyDictionary<string, TurbineModelPreset> Turbines,
        IReadOnlyDictionary<string, EventDefinition> Events,
        IReadOnlyDictionary<string, WrenchDefinition> Wrenches,
        IReadOnlyDictionary<string, BessModelPreset> BessModels);

    private static readonly ConcurrentDictionary<string, IReadOnlyList<MapPreset>> DiscoveredMapsCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, SharedCatalogs> SharedCatalogsCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, LoadedMapBundle> MapBundleCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, Task> PrewarmTasks =
        new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<MapPreset> DiscoverAvailableMaps(string? dataRootPath = null)
    {
        string dir = ResolveCanonicalDirectory(dataRootPath);
        return DiscoveredMapsCache.GetOrAdd(dir, static d => MapPresetLoader.DiscoverAllMaps(d));
    }

    public static LoadedMapBundle LoadMapBundle(string mapId, string? dataRootPath = null)
    {
        string dir = ResolveCanonicalDirectory(dataRootPath);
        string key = $"{dir}|{mapId.Trim()}";
        return MapBundleCache.GetOrAdd(key, (_, state) =>
        {
            var shared = GetOrLoadSharedCatalogs(state.Dir);
            var map = DiscoverAvailableMaps(state.Dir)
                .FirstOrDefault(m => string.Equals(m.MapId, state.MapId, StringComparison.OrdinalIgnoreCase));
            return map is not null
                ? MapPresetLoader.CreateBundleWithSharedCatalogs(map, shared.Turbines, shared.Events, shared.Wrenches, shared.BessModels)
                : MapPresetLoader.LoadMap(state.Dir, state.MapId);
        }, (Dir: dir, MapId: mapId.Trim()));
    }

    /// <summary>
    /// Idempotently pre-warms discovered maps, shared turbine/event/wrench catalogs, UpgradeCatalog,
    /// and all map bundles on a background thread so Save Slot -> Map Selector / Map Load feels instant.
    /// </summary>
    public static Task PrewarmCatalogAsync(string? dataRootPath = null)
    {
        string dir = ResolveCanonicalDirectory(dataRootPath);
        return PrewarmTasks.GetOrAdd(dir, static d => Task.Run(() =>
        {
            try
            {
                var maps = DiscoverAvailableMaps(d);
                var shared = GetOrLoadSharedCatalogs(d);
                _ = UpgradeCatalog.LoadDefault();
                foreach (var map in maps)
                {
                    string key = $"{d}|{map.MapId.Trim()}";
                    MapBundleCache.GetOrAdd(key, static (_, state) =>
                        MapPresetLoader.CreateBundleWithSharedCatalogs(
                            state.Map,
                            state.Shared.Turbines,
                            state.Shared.Events,
                            state.Shared.Wrenches,
                            state.Shared.BessModels),
                        (Map: map, Shared: shared));
                }
            }
            catch (Exception ex)
            {
                WindPark.Persistence.DiagnosticLogger.Default.LogWarning("CATALOG", $"Background catalog prewarm failed for '{d}': {ex.Message}");
            }
        }));
    }

    private static SharedCatalogs GetOrLoadSharedCatalogs(string canonicalDir) =>
        SharedCatalogsCache.GetOrAdd(canonicalDir, static d =>
        {
            var (turbines, events, wrenches) = MapPresetLoader.LoadSharedCatalogs(d);
            var bessModels = MapPresetLoader.LoadBessModelsMap(d);
            return new SharedCatalogs(turbines, events, wrenches, bessModels);
        });

    public static MapEconomyProfile ResolveEconomyProfileSafe(string? mapId, string? dataRootPath = null)
    {
        if (string.IsNullOrWhiteSpace(mapId) || string.Equals(mapId, "standby", StringComparison.OrdinalIgnoreCase))
        {
            return MapEconomyProfile.Default;
        }

        try
        {
            return LoadMapBundle(mapId, dataRootPath).Map.EconomyProfile;
        }
        catch (Exception ex)
        {
            WindPark.Persistence.DiagnosticLogger.Default.LogWarning("CATALOG", $"Failed to resolve MapEconomyProfile for '{mapId}': {ex.Message}");
            return MapEconomyProfile.Default;
        }
    }

    public static IReadOnlyDictionary<string, TurbineModelPreset> LoadTurbineModelsSafe(string? mapId, string? dataRootPath = null)
    {
        if (string.IsNullOrWhiteSpace(mapId) || string.Equals(mapId, "standby", StringComparison.OrdinalIgnoreCase))
        {
            return EmptyTurbineModels;
        }

        try
        {
            return LoadMapBundle(mapId, dataRootPath).TurbineModels;
        }
        catch (Exception ex)
        {
            WindPark.Persistence.DiagnosticLogger.Default.LogWarning("CATALOG", $"Failed to load TurbineModels for '{mapId}': {ex.Message}");
            return EmptyTurbineModels;
        }
    }

    public static MapPreset? TryGetMapPreset(string? mapId, string? dataRootPath = null)
    {
        if (string.IsNullOrWhiteSpace(mapId) || string.Equals(mapId, "standby", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return LoadMapBundle(mapId, dataRootPath).Map;
        }
        catch (Exception ex)
        {
            WindPark.Persistence.DiagnosticLogger.Default.LogWarning("CATALOG", $"Failed to load MapPreset for '{mapId}': {ex.Message}");
            return null;
        }
    }

    private static readonly IReadOnlyDictionary<string, TurbineModelPreset> EmptyTurbineModels =
        new Dictionary<string, TurbineModelPreset>(0, StringComparer.OrdinalIgnoreCase);

    public static MapEligibleChaosCatalog? TryGetEligibleChaosCatalog(
        string mapId,
        string? dataRootPath = null,
        bool includePlannedGate = false)
    {
        if (string.IsNullOrWhiteSpace(mapId) || string.Equals(mapId, "standby", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var bundle = LoadMapBundle(mapId, dataRootPath);
        var eligibleEvents = bundle.Events.Values
            .Where(e => ChaosCatalogEligibility.IsEventEligible(e, bundle.Map, includePlannedGate))
            .OrderBy(static e => e.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var eligibleWrenches = bundle.Wrenches.Values
            .Where(w => ChaosCatalogEligibility.IsWrenchEligible(w, bundle.Map, includePlannedGate))
            .OrderBy(static w => w.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static w => w.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new MapEligibleChaosCatalog(bundle.Map, eligibleEvents, eligibleWrenches);
    }

    private static string ResolveCanonicalDirectory(string? dataRootPath)
    {
        string dir = string.IsNullOrWhiteSpace(dataRootPath)
            ? MapPresetLoader.LocateDataDirectory()
            : dataRootPath;
        try
        {
            return Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return dir;
        }
    }
}
