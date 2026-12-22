using System.IO;
using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-100 WPF UI and ViewModel verification tests validating the unified 7-tab Plant Construction Hub,
/// Compact B 3-step New Project Walkthrough (embedding unmodified WorkTicketView), dedicated 52-item
/// Catalog Browser, and TurbineDetailWindow Tab 6 read-only consolidation.
/// </summary>
public sealed class Bl100ConstructionUiTests
{
    private static SimulationSessionHost CreateSession(
        string mapId = "texas-high-plains",
        ulong seed = 910100UL,
        int subTier = 2,
        double cashUsd = 20_000_000.0,
        IReadOnlyList<string>? installedPlantUpgrades = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                SubstationTier = subTier,
                CashBalanceUsd = cashUsd,
                InstalledPlantUpgrades = installedPlantUpgrades ?? Array.Empty<string>()
            }
        };
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orch,
            mapId: bundle.Map.MapId);
    }

    [Fact]
    public async Task FarmExpansionViewModel_Projects7Tabs_TerseHeroMetrics_TurbinesMatrix_AndHqCards()
    {
        await using var session = CreateSession();
        var vm = new FarmExpansionViewModel(session);

        // Terse non-redundant hero metrics & 7-tab architecture
        Assert.EndsWith(" MW", vm.HeroNameplateDisplay);
        Assert.EndsWith("%", vm.HeroRetrofitCoverageDisplay);
        Assert.Contains("/", vm.HeroCrewsDisplay);
        Assert.Equal("TURBINES", vm.ActiveTabKey);

        // Turbines matrix projects all 13 retrofit columns and every commissioned turbine row
        Assert.Equal(13, vm.RetrofitColumns.Count);
        Assert.Equal(session.CurrentSnapshot.TurbineFleet.Turbines.Count, vm.TurbineMatrixRows.Count);
        Assert.All(vm.TurbineMatrixRows, row => Assert.Equal(13, row.Pins.Count));

        // Switch across BESS, Substation, Workforce, Plant & Access, Admin HQ, Active Projects
        vm.SelectTabCommand.Execute("BESS");
        Assert.NotEmpty(vm.BessRackChips);
        Assert.NotEmpty(vm.CurrentSystemCards);

        vm.SelectTabCommand.Execute("HQ");
        Assert.Equal(6, vm.CurrentSystemCards.Count);
        Assert.Contains(vm.CurrentSystemCards, c => c.UpgradeId == "HQ_CMO_OFFICE");
        Assert.Contains(vm.CurrentSystemCards, c => c.UpgradeId == "HQ_VISITORS_CENTER");

        vm.SelectTabCommand.Execute("ACTIVE");
        Assert.Equal("ACTIVE", vm.ActiveTabKey);
    }

    [Fact]
    public async Task NewProjectWalkthroughViewModel_CompactB_InspectsInstalledItems_AndSubmitsPlantAndBatchRetrofit()
    {
        await using var session = CreateSession(installedPlantUpgrades: ["HQ_CFO_OFFICE"]);

        var vm = new NewProjectWalkthroughViewModel(session);
        Assert.Equal(1, vm.Step);
        Assert.Equal(52, vm.Step1Rows.Count);

        // Compact B requirement: installed items remain selectable/inspectable, while Next Step is disabled!
        var installedRow = vm.Step1Rows.Single(r => r.Item.Id == "HQ_CFO_OFFICE");
        vm.SelectedRow = installedRow;
        Assert.Equal("Installed", vm.SelectedItemStatusLabel);
        Assert.False(vm.CanAdvance);

        // Select an orderable Plant Upgrade (HQ_CMO_OFFICE), walk Steps 1 -> 2 -> 3, verify Planned Window lock, and submit!
        var cmoRow = vm.Step1Rows.Single(r => r.Item.Id == "HQ_CMO_OFFICE");
        vm.SelectedRow = cmoRow;
        Assert.True(vm.CanAdvance);

        vm.NextCommand.Execute(null);
        Assert.Equal(2, vm.Step);
        Assert.True(vm.CanAdvance);

        vm.NextCommand.Execute(null);
        Assert.Equal(3, vm.Step);
        Assert.Equal("PLANNED WINDOW", vm.TicketContext.PriorityReadOnlyBadge);
        Assert.False(vm.TicketContext.CanSelectPlantCrew);
        Assert.True(vm.TrySubmitProject());

        // Also test batch retrofit walkthrough pre-opened to AERO_VORTEX_GEN selecting all eligible units.
        var rtrVm = new NewProjectWalkthroughViewModel(session, initialUpgradeId: "AERO_VORTEX_GEN", selectAllEligibleForRetrofit: true);
        Assert.Equal(2, rtrVm.Step);
        Assert.True(rtrVm.RetrofitUnits.Count(u => u.IsSelected) >= 2);
        rtrVm.NextCommand.Execute(null);
        Assert.Equal(3, rtrVm.Step);
        Assert.True(rtrVm.TicketContext.ChildLinkedTickets.Count >= 2); // Master links >=2 per-unit child tickets
        Assert.Equal(Visibility.Visible, rtrVm.TicketContext.ChildLinksGroupVisibility);
        Assert.True(rtrVm.TrySubmitProject());
    }

    [Fact]
    public async Task Bl100Windows_InstantiateCleanlyOnStaThread_WithLockedDimensionsAndCleanFooter()
    {
        await using var session = CreateSession();

        // Verify FarmExpansionWindow.xaml has zero ScadaStatusBar (clean CLOSE-only footer per locked mockup).
        string repoRoot = LocateRepoRoot();
        string farmXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "FarmExpansionWindow.xaml"));
        Assert.DoesNotContain("ScadaStatusBar", farmXaml, StringComparison.Ordinal);
        Assert.Contains("FrozenColumnCount=\"3\"", farmXaml, StringComparison.Ordinal);

        // Verify WorkTicketView is embedded verbatim in NewProjectWalkthroughWindow.
        string walkthroughXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "NewProjectWalkthroughWindow.xaml"));
        Assert.Contains("<controls:WorkTicketView", walkthroughXaml, StringComparison.Ordinal);

        WpfTestStaRunner.Run(() =>
        {
            var hub = new FarmExpansionWindow(session, initialTurbineId: "TUR-001");
            Assert.Equal(1240, hub.Width);
            Assert.Equal(780, hub.Height);
            hub.Close();

            var walkthrough = new NewProjectWalkthroughWindow(session);
            Assert.Equal(1060, walkthrough.Width);
            Assert.Equal(720, walkthrough.Height);
            Assert.Equal(ResizeMode.NoResize, walkthrough.ResizeMode);
            walkthrough.Close();

            var browser = new ProjectCatalogBrowserWindow(session);
            Assert.Equal(1140, browser.Width);
            Assert.Equal(740, browser.Height);
            browser.Close();

            var tdet = new TurbineDetailWindow(session, "TUR-001");
            var vm = Assert.IsType<TurbineDetailViewModel>(tdet.DataContext);
            Assert.StartsWith("$", vm.EstimatedRepowerSalvageDisplay);
            tdet.Close();
        });
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Unable to locate WindPark.sln.");
    }
}
