using System.Windows.Media;

namespace WindPark.UI.Helpers;

public sealed record UsStateIconInfo(
    string PostalCode,
    Geometry OutlineGeometry,
    bool IsStateOutline);

/// <summary>
/// Provides crisp, frozen vector state-outline icons for all 8 US-state WindPark maps
/// plus a 2.5D wind turbine and pad emblem for empty save slots (BL-152).
/// </summary>
public static class UsStateOutlineCatalog
{
    public static readonly Geometry NewPlantEmblemGeometry = ParseFrozen(
        "M 18,4 L 18,14 M 18,14 L 9.5,19.5 M 18,14 L 26.5,19.5 M 18,14 L 18,28 M 14.5,28 L 21.5,28 M 6,29 L 18,24 L 30,29 L 18,33 Z");

    private static readonly UsStateIconInfo FallbackIcon = new("WP", NewPlantEmblemGeometry, false);

    private static readonly Dictionary<string, UsStateIconInfo> ByMapId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["texas-high-plains"] = new("TX", ParseFrozen(
            "M 11,3 L 19,3 L 19,11 L 25,11.5 L 30,13.5 L 31,18.5 L 26.5,22 L 22.5,26.5 L 21,31.5 L 16.5,31 L 13,24.5 L 9.5,22.5 L 5,19.5 L 3,15.5 L 9.5,15.5 L 11,11 Z"), true),

        ["nebraska-great-plains"] = new("NE", ParseFrozen(
            "M 3,9 L 25,9 L 29.5,12.5 L 32.5,19 L 33,24 L 10,24 L 10,20 L 3,20 Z"), true),

        ["nevada-mojave-desert"] = new("NV", ParseFrozen(
            "M 8,3 L 26,3 L 26,27 L 22.5,31.5 L 8,17.5 Z"), true),

        ["colorado-front-range"] = new("CO", ParseFrozen(
            "M 4,8 L 32,8 L 32,26 L 4,26 Z"), true),

        ["michigan-upper-peninsula"] = new("MI", ParseFrozen(
            "M 4,11 L 10,8 L 15,9 L 20,7.5 L 23,10 L 18,12 L 13,12 L 10,14 L 5,14 Z M 19,14 L 22,13.5 L 24.5,16 L 26,20.5 L 28.5,20.5 L 29.5,24.5 L 27.5,27.5 L 28,31.5 L 18,31.5 L 17,27.5 L 17.8,22.5 L 17.2,17.5 Z"), true),

        ["utah-redrock-canyon"] = new("UT", ParseFrozen(
            "M 9,3 L 21.5,3 L 21.5,10 L 27,10 L 27,31 L 9,31 Z"), true),

        ["california-coastal-basin"] = new("CA", ParseFrozen(
            "M 8,3 L 18,3 L 18,13 L 29,25.5 L 27.5,31 L 19.5,31 L 16.5,26.5 L 13,22 L 10.5,18 L 9.5,12 L 7,7 Z"), true),

        ["virginia-atlantic-offshore"] = new("VA", ParseFrozen(
            "M 3,25 L 7.5,21.5 L 13,18 L 17,13.5 L 21.5,9.5 L 25,11 L 28,15.5 L 29.5,18.5 L 27,20.5 L 31,20.5 L 31.5,25 Z M 31.5,13 L 33,13.5 L 32.5,18 L 31,18 Z"), true)
    };

    private static readonly Dictionary<string, UsStateIconInfo> ByStateName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Texas"] = ByMapId["texas-high-plains"],
        ["Nebraska"] = ByMapId["nebraska-great-plains"],
        ["Nevada"] = ByMapId["nevada-mojave-desert"],
        ["Colorado"] = ByMapId["colorado-front-range"],
        ["Michigan"] = ByMapId["michigan-upper-peninsula"],
        ["Utah"] = ByMapId["utah-redrock-canyon"],
        ["California"] = ByMapId["california-coastal-basin"],
        ["Virginia"] = ByMapId["virginia-atlantic-offshore"]
    };

    public static UsStateIconInfo Resolve(string? mapId, string? usState = null)
    {
        if (!string.IsNullOrWhiteSpace(mapId) && ByMapId.TryGetValue(mapId.Trim(), out var byId))
        {
            return byId;
        }
        if (!string.IsNullOrWhiteSpace(usState) && ByStateName.TryGetValue(usState.Trim(), out var byState))
        {
            return byState;
        }
        return FallbackIcon;
    }

    public static IReadOnlyCollection<string> KnownMapIds => ByMapId.Keys;

    private static Geometry ParseFrozen(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
}
