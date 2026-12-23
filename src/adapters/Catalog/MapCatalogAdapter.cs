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
public static class MapCatalogAdapter
{
    private static readonly ConcurrentDictionary<string, IReadOnlyList<MapPreset>> DiscoveredMapsCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, LoadedMapBundle> MapBundleCache =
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
        return MapBundleCache.GetOrAdd(key, static (_, state) => MapPresetLoader.LoadMap(state.Dir, state.MapId), (Dir: dir, MapId: mapId));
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
