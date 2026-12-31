using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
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
    MapPreset Preset,
    string PostalCode = "",
    Geometry? StateGeometry = null,
    string CompactCardMeta = "",
    string CapitalStat = "",
    string FleetStat = "",
    string BessStat = "",
    string AccessTerrainStat = "",
    string LmpStat = "",
    string CostMultStat = "");

/// <summary>
/// Headless-testable ViewModel for MapSelectorDialog (BL-008 / BL-046 / BL-152).
/// Presents all discovered US-state Maps with searchable/filterable list, state outline icons,
/// structured briefing stats, and full-buildout field preview metadata.
/// </summary>
public sealed class MapSelectorViewModel : ObservableBase, IDisposable
{
    private static readonly SolidColorBrush DarkGreenAccent = ScadaThemePalette.Freeze(0x4E, 0xAD, 0x73);
    private static readonly SolidColorBrush DarkGreenBg = ScadaThemePalette.Freeze(0x16, 0x2D, 0x20);
    private static readonly SolidColorBrush WarmGreenAccent = ScadaThemePalette.Freeze(0x2F, 0x6B, 0x46);
    private static readonly SolidColorBrush WarmGreenBg = ScadaThemePalette.Freeze(0xD8, 0xE3, 0xDB);
    private static readonly SolidColorBrush LightGreenAccent = ScadaThemePalette.Freeze(0x1E, 0x6B, 0x3E);
    private static readonly SolidColorBrush LightGreenBg = ScadaThemePalette.Freeze(0xDF, 0xEE, 0xE5);

    private static Brush MapEasyGreenAccent => ScadaThemeManager.CurrentMode switch
    {
        UiThemeMode.Warm => WarmGreenAccent,
        UiThemeMode.WinCcLight => LightGreenAccent,
        _ => DarkGreenAccent
    };

    private static Brush MapEasyGreenBg => ScadaThemeManager.CurrentMode switch
    {
        UiThemeMode.Warm => WarmGreenBg,
        UiThemeMode.WinCcLight => LightGreenBg,
        _ => DarkGreenBg
    };

    private static Brush BeginnerBrush => MapEasyGreenAccent;
    private static Brush BeginnerBg => MapEasyGreenBg;
    private static Brush StandardBrush => MapEasyGreenAccent;
    private static Brush StandardBg => MapEasyGreenBg;
    private static Brush ChallengeBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush ChallengeBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush ExtremeBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush ExtremeBg => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush OffshoreBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush OffshoreBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;

    private readonly IReadOnlyList<MapPreset> _discoveredMaps;
    private readonly object _collectionSync = new();
    private System.Windows.Threading.Dispatcher? _ownerDispatcher;
    private volatile bool _disposed;
    private MapCardItem? _selectedMap;
    private string _searchText = string.Empty;
    private string _accessFilter = "ALL";

    public MapSelectorViewModel(IEnumerable<MapPreset>? maps = null)
    {
        _discoveredMaps = (maps ?? MapCatalogAdapter.DiscoverAvailableMaps()).ToList();
        MapsView = UiDispatcher.CreateSynchronizedView(Maps, _collectionSync, MatchesActiveFilter);
        _ownerDispatcher = UiDispatcher.CaptureOwner(MapsView);

        SetAccessFilterCommand = new RelayCommand(p =>
        {
            if (p is string mode && !string.IsNullOrWhiteSpace(mode))
            {
                AccessFilter = mode.Trim().ToUpperInvariant();
            }
        });
        ClearSearchCommand = new RelayCommand(_ => SearchText = string.Empty);

        PopulateMapCards();

        // BL-078: Start with no map pre-selected so PROCEED stays disabled until the player explicitly selects a region.
        SelectedMap = null;
    }

    public ObservableCollection<MapCardItem> Maps { get; } = new();

    public ICollectionView MapsView { get; }

    public RelayCommand SetAccessFilterCommand { get; }
    public RelayCommand ClearSearchCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _searchText, normalized))
            {
                RefreshMapsView();
                OnPropertyChanged(nameof(HasSearchTextVisibility));
            }
        }
    }

    public Visibility HasSearchTextVisibility => string.IsNullOrEmpty(_searchText) ? Visibility.Collapsed : Visibility.Visible;

    public string AccessFilter
    {
        get => _accessFilter;
        set
        {
            string normalized = (value ?? "ALL").Trim().ToUpperInvariant();
            if (normalized is not ("ALL" or "ONSHORE" or "OFFSHORE"))
            {
                normalized = "ALL";
            }

            if (SetProperty(ref _accessFilter, normalized))
            {
                RefreshMapsView();
                OnPropertyChanged(nameof(IsFilterAllActive));
                OnPropertyChanged(nameof(IsFilterOnshoreActive));
                OnPropertyChanged(nameof(IsFilterOffshoreActive));
                OnPropertyChanged(nameof(FilterAllActionState));
                OnPropertyChanged(nameof(FilterOnshoreActionState));
                OnPropertyChanged(nameof(FilterOffshoreActionState));
            }
        }
    }

    public bool IsFilterAllActive => _accessFilter == "ALL";
    public bool IsFilterOnshoreActive => _accessFilter == "ONSHORE";
    public bool IsFilterOffshoreActive => _accessFilter == "OFFSHORE";

    public ActionButtonLifecycleState FilterAllActionState => ActionButtonDispatch.ResolveInstantToggle(IsFilterAllActive);
    public ActionButtonLifecycleState FilterOnshoreActionState => ActionButtonDispatch.ResolveInstantToggle(IsFilterOnshoreActive);
    public ActionButtonLifecycleState FilterOffshoreActionState => ActionButtonDispatch.ResolveInstantToggle(IsFilterOffshoreActive);

    public string VisibleMapCountText
    {
        get
        {
            lock (_collectionSync)
            {
                int count = MapsView.Cast<object>().Count();
                return $"{count} / {Maps.Count} REGIONS";
            }
        }
    }

    public MapCardItem? SelectedMap
    {
        get => _selectedMap;
        set
        {
            if (SetProperty(ref _selectedMap, value))
            {
                OnPropertyChanged(nameof(CanStartCareer));
                OnPropertyChanged(nameof(HasSelectedMapVisibility));
                OnPropertyChanged(nameof(EmptySelectionPromptVisibility));
                OnPropertyChanged(nameof(SelectedFooterSummary));
                OnPropertyChanged(nameof(ProceedButtonToolTip));
            }
        }
    }

    public bool CanStartCareer => SelectedMap is not null;
    public Visibility HasSelectedMapVisibility => SelectedMap is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptySelectionPromptVisibility => SelectedMap is null ? Visibility.Visible : Visibility.Collapsed;

    public string HeaderTitle =>
        $"SELECT WINDPARK MAP // {Maps.Count} US-STATE OPERATING REGIONS";

    public string HeaderSubtitle =>
        $"Filter and inspect {Maps.Count} US-state WindPark maps. Each location brings distinct terrain, build-out geometry, regional pricing, and operational challenges.";

    public string SelectedFooterSummary => SelectedMap is null
        ? "Select a US-state wind power plant location above, then click PROCEED."
        : $"Selected: {SelectedMap.DisplayName}  •  {SelectedMap.ArchetypeBadge}  •  Fresh random world seed generated on launch.";

    public string ProceedButtonToolTip => SelectedMap is null
        ? "Select a US-state wind power plant location to proceed."
        : $"Launch a new WindPark career on {SelectedMap.DisplayName}.";

    public void RefreshTheme()
    {
        if (_disposed) return;
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            lock (_collectionSync)
            {
                string? prevMapId = _selectedMap?.MapId;
                PopulateMapCards();
                MapsView.Refresh();
                SelectedMap = !string.IsNullOrWhiteSpace(prevMapId)
                    ? Maps.FirstOrDefault(m => string.Equals(m.MapId, prevMapId, StringComparison.OrdinalIgnoreCase))
                    : null;
            }
            OnPropertyChanged(nameof(VisibleMapCountText));
        }, () => _disposed);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UiDispatcher.DisableSynchronization(Maps);
    }

    private void RefreshMapsView()
    {
        if (_disposed) return;
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            lock (_collectionSync)
            {
                MapsView.Refresh();
            }
            OnPropertyChanged(nameof(VisibleMapCountText));
        }, () => _disposed);
    }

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

    private void PopulateMapCards()
    {
        lock (_collectionSync)
        {
            Maps.Clear();
        foreach (var m in _discoveredMaps)
        {
            var (accent, bg) = ResolveAccent(m);
            var stateIcon = UsStateOutlineCatalog.Resolve(m.MapId, m.UsState);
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
                Preset: m,
                PostalCode: stateIcon.PostalCode,
                StateGeometry: stateIcon.OutlineGeometry,
                CompactCardMeta: $"{m.StartingTurbineCount}/{m.MaxPads} Units  •  ${m.StartingCashUsd / 1_000_000.0:F2}M  •  {m.SiteAccessMode}",
                CapitalStat: $"${m.StartingCashUsd:N0}",
                FleetStat: $"{m.StartingTurbineCount} Starter / {m.MaxPads} Max",
                BessStat: $"{m.StartingBessConfig.RatedPowerMw:F0} MW / {m.StartingBessConfig.CapacityMwh:F0} MWh",
                AccessTerrainStat: $"{m.SiteAccessMode} • {geomLabel}",
                LmpStat: $"${m.EconomyProfile.BaseWholesalePriceUsdPerMwh:F0}/MWh ({m.EconomyProfile.PeakEveningPriceMultiplier:F2}x pk)",
                CostMultStat: $"CapEx {m.EconomyProfile.TurbineBuildCapexMultiplier:F2}x • Labor {m.EconomyProfile.CrewPayrollMultiplier:F2}x"));
        }
        }
    }

    private bool MatchesActiveFilter(object obj)
    {
        if (obj is not MapCardItem card) return true;

        if (_accessFilter == "ONSHORE" && !string.Equals(card.AccessModeBadge, "ONSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (_accessFilter == "OFFSHORE" && !string.Equals(card.AccessModeBadge, "OFFSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_searchText))
        {
            return true;
        }

        string needle = _searchText.Trim();
        return card.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || card.UsState.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || card.PostalCode.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || card.BiomeBadge.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || card.DifficultyBadge.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || card.ArchetypeBadge.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || card.Description.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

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
}
