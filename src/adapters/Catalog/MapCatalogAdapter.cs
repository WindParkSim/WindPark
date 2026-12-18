using WindPark.Contracts.Presets;
using WindPark.Core.Presets;

namespace WindPark.Adapters.Catalog;

/// <summary>
/// Presentation-layer seam exposing discovered US-state MapPresets and TurbineModelPresets
/// to WindPark.UI without allowing UI projects to depend on WindPark.Core directly (BL-008 / BL-041).
/// </summary>
public static class MapCatalogAdapter
{
    public static IReadOnlyList<MapPreset> DiscoverAvailableMaps(string? dataRootPath = null)
    {
        string dir = string.IsNullOrWhiteSpace(dataRootPath)
            ? MapPresetLoader.LocateDataDirectory()
            : dataRootPath;
        return MapPresetLoader.DiscoverAllMaps(dir);
    }

    public static LoadedMapBundle LoadMapBundle(string mapId, string? dataRootPath = null)
    {
        string dir = string.IsNullOrWhiteSpace(dataRootPath)
            ? MapPresetLoader.LocateDataDirectory()
            : dataRootPath;
        return MapPresetLoader.LoadMap(dir, mapId);
    }
}
