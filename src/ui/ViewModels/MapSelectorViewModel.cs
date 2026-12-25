using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Contracts.Presets;

using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record MapCardItem(
    string MapId,
    string DisplayName,
    string UsState,
    string BiomeBadge,
    string AccessModeBadge,
    string DifficultyBadge,
    string ArchetypeBadge,
    string GeometrySummary,
    string StartingFleetSummary,
    string EconomySummary,
    string Description,
    Brush AccentBrush,
    Brush BadgeBgBrush,
    MapPreset Preset);

/// <summary>
/// Headless-testable ViewModel for MapSelectorDialog (BL-008 / BL-046).
/// Presents all discovered US-state Maps from data/maps/ with biome, geometry,
/// ONSHORE/OFFSHORE mode, starting fleet archetype, economy multipliers, and cash.
/// </summary>
public sealed class MapSelectorViewModel : ObservableBase
{
    private static Brush BeginnerBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush BeginnerBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush StandardBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush StandardBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush ChallengeBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush ChallengeBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush ExtremeBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush ExtremeBg => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush OffshoreBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush OffshoreBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;

    private MapCardItem? _selectedMap;

    public MapSelectorViewModel(IEnumerable<MapPreset>? maps = null)
    {
        var discovered = (maps ?? MapCatalogAdapter.DiscoverAvailableMaps()).ToList();
        foreach (var m in discovered)
        {
            var (accent, bg) = ResolveAccent(m);
            string archetypeLabel = m.StartingArchetype switch
            {
                "FROM_SCRATCH" => "0 UNITS • FROM SCRATCH",
                "AGED_LEGACY_FARM" => $"{m.StartingTurbineCount} UNITS • AGED LEGACY PLANT",
                _ => $"{m.StartingTurbineCount} STARTER UNITS"
            };
            string geomLabel = m.GeometryType.Replace('_', ' ');
            string biomeLabel = m.Biome.Replace('_', ' ');
            string difficultyLabel = FormatDifficultyBadge(m.Difficulty);

            Maps.Add(new MapCardItem(
                MapId: m.MapId,
                DisplayName: m.DisplayName,
                UsState: m.UsState.ToUpperInvariant(),
                BiomeBadge: biomeLabel,
                AccessModeBadge: m.SiteAccessMode,
                DifficultyBadge: difficultyLabel,
                ArchetypeBadge: archetypeLabel,
                GeometrySummary: $"Layout: {geomLabel}  •  Max Capacity: {m.MaxPads} Pads / {m.MaxFeeders} Feeders  •  Elev: {m.EnvironmentProfile.ElevationM:F0} m",
                StartingFleetSummary: $"Starting Cash: ${m.StartingCashUsd:N0}  •  BESS: {m.StartingBessConfig.RatedPowerMw:F0} MW / {m.StartingBessConfig.CapacityMwh:F0} MWh ({m.StartingBessConfig.InitialSohPct:F1}% SoH)",
                EconomySummary: $"Build CapEx: {m.EconomyProfile.TurbineBuildCapexMultiplier:F2}x  •  Labor: {m.EconomyProfile.CrewPayrollMultiplier:F2}x  •  Base LMP: ${m.EconomyProfile.BaseWholesalePriceUsdPerMwh:F0}/MWh ({m.EconomyProfile.PeakEveningPriceMultiplier:F2}x peak)",
                Description: m.Description,
                AccentBrush: accent,
                BadgeBgBrush: bg,
                Preset: m));
        }

        // BL-078: Start with no map pre-selected so PROCEED stays disabled until the player explicitly selects a region.
        SelectedMap = null;
    }

    public ObservableCollection<MapCardItem> Maps { get; } = new();

    public MapCardItem? SelectedMap
    {
        get => _selectedMap;
        set
        {
            if (SetProperty(ref _selectedMap, value))
            {
                OnPropertyChanged(nameof(CanStartCareer));
                OnPropertyChanged(nameof(SelectedFooterSummary));
                OnPropertyChanged(nameof(ProceedButtonToolTip));
            }
        }
    }

    public bool CanStartCareer => SelectedMap is not null;

    public string HeaderTitle =>
        $"SELECT WINDPARK MAP // {Maps.Count} US-STATE OPERATING REGIONS";

    public string HeaderSubtitle =>
        $"Choose one of {Maps.Count} US-state WindPark maps. Each location brings distinct terrain, build-out geometry, regional pricing, and operational challenges.";

    public string SelectedFooterSummary => SelectedMap is null
        ? "Select a US-state wind power plant location above, then click PROCEED."
        : $"Selected: {SelectedMap.DisplayName}  •  {SelectedMap.ArchetypeBadge}  •  Fresh random world seed generated on launch.";

    public string ProceedButtonToolTip => SelectedMap is null
        ? "Select a US-state wind power plant location to proceed."
        : $"Launch a new WindPark career on {SelectedMap.DisplayName}.";

    public ulong GenerateFreshWorldSeed()
    {
        // Deterministic-safe non-zero random career seed for new games (BL-008).
        return (ulong)Random.Shared.Next(10_000, 999_999);
    }

    public static string FormatDifficultyBadge(string? difficulty) =>
        (difficulty ?? string.Empty).ToUpperInvariant() switch
        {
            "TUTORIAL" => "BEGINNER",
            "STANDARD" => "INTERMEDIATE",
            "CHALLENGE" => "CHALLENGE",
            "EXTREME" => "EXTREME",
            _ => (difficulty ?? "STANDARD").ToUpperInvariant()
        };

    private static (Brush Accent, Brush Bg) ResolveAccent(MapPreset m)
    {
        if (string.Equals(m.SiteAccessMode, "OFFSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return (OffshoreBrush, OffshoreBg);
        }

        return m.Difficulty.ToUpperInvariant() switch
        {
            "TUTORIAL" => (BeginnerBrush, BeginnerBg),
            "EXTREME" => (ExtremeBrush, ExtremeBg),
            "CHALLENGE" => (ChallengeBrush, ChallengeBg),
            _ => (StandardBrush, StandardBg)
        };
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
