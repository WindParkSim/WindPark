using WindPark.Contracts.Domains;

namespace WindPark.UI.Rendering;

/// <summary>
/// Nine photo-traced shared OEM nacelle hull families covering all 14 WindPark turbine models.
/// </summary>
public enum TurbineHullFamily
{
    Vestas4Mw,
    GeCypress,
    GeHaliadeX,
    GeOnshoreGeared,
    SgOffshoreDirectDrive,
    SgOnshore4x,
    VestasEnventus,
    VestasV52,
    VestasV164
}

/// <summary>
/// Static visual metadata linking a turbine model preset ID to its shared orthographic hull family
/// and nominal electrical voltage ratio.
/// </summary>
public sealed record TurbineModelVisualSpec(
    string ModelId,
    TurbineHullFamily HullFamily,
    string VoltageRatioLabel,
    bool DefaultOffshore);

/// <summary>
/// Canonical catalog mapping all 14 WindPark turbine model IDs to their photo-traced
/// 2D orthographic CAD cutaway hull family.
/// </summary>
public static class TurbineModelVisualCatalog
{
    private const string OnshoreKv = "0.69/34.5 kV";
    private const string OffshoreKv = "0.69/66 kV";

    public static IReadOnlyList<TurbineModelVisualSpec> All { get; } =
    [
        new("starter-low-wind-2p2mw", TurbineHullFamily.Vestas4Mw, OnshoreKv, false),
        new("cold-climate-dfig-3p6mw", TurbineHullFamily.Vestas4Mw, OnshoreKv, false),
        new("high-wind-class1-4p2mw", TurbineHullFamily.Vestas4Mw, OnshoreKv, false),
        new("direct-drive-6mw", TurbineHullFamily.GeCypress, OnshoreKv, false),
        new("mega-onshore-9mw", TurbineHullFamily.GeCypress, OnshoreKv, false),
        new("offshore-mega-15mw", TurbineHullFamily.GeHaliadeX, OffshoreKv, true),
        new("legacy-geared-1p5mw", TurbineHullFamily.GeOnshoreGeared, OnshoreKv, false),
        new("geared-dfig-3mw", TurbineHullFamily.GeOnshoreGeared, OnshoreKv, false),
        new("offshore-starter-6mw", TurbineHullFamily.SgOffshoreDirectDrive, OffshoreKv, true),
        new("offshore-mega-18mw", TurbineHullFamily.SgOffshoreDirectDrive, OffshoreKv, true),
        new("desert-high-temp-4mw", TurbineHullFamily.SgOnshore4x, OnshoreKv, false),
        new("mega-onshore-7p5mw", TurbineHullFamily.VestasEnventus, OnshoreKv, false),
        new("compact-starter-0p85mw", TurbineHullFamily.VestasV52, OnshoreKv, false),
        new("offshore-direct-drive-10mw", TurbineHullFamily.VestasV164, OffshoreKv, true)
    ];

    private static readonly Dictionary<string, TurbineModelVisualSpec> ByModelId =
        All.ToDictionary(static s => s.ModelId, StringComparer.OrdinalIgnoreCase);

    public static bool TryGet(string? modelId, out TurbineModelVisualSpec spec)
    {
        if (!string.IsNullOrWhiteSpace(modelId) && ByModelId.TryGetValue(modelId.Trim(), out var found))
        {
            spec = found;
            return true;
        }

        spec = null!;
        return false;
    }

    public static TurbineModelVisualSpec Resolve(string? modelId, DrivetrainArchetype archetype, bool isOffshore)
    {
        if (TryGet(modelId, out var spec))
        {
            return spec;
        }

        var fallbackFamily = archetype switch
        {
            DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS => isOffshore ? TurbineHullFamily.SgOffshoreDirectDrive : TurbineHullFamily.GeCypress,
            DrivetrainArchetype.GEARED_FULL_CONVERTER => TurbineHullFamily.Vestas4Mw,
            _ => TurbineHullFamily.GeOnshoreGeared
        };
        return new TurbineModelVisualSpec(
            modelId ?? string.Empty,
            fallbackFamily,
            isOffshore ? OffshoreKv : OnshoreKv,
            isOffshore);
    }
}
