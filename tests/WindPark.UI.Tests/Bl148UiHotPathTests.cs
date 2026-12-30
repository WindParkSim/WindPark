using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Rendering;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Bl148UiHotPathTests
{
    [Fact]
    public async Task PlantGridMimicModelBuilder_SinglePassFaultLookup_DetectsAllAssetCommsFaults()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        var orch = new SimulationOrchestrator(148101UL, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        var snap = session.CurrentSnapshot;

        // 1. Healthy baseline: zero comms-loss / timeout flags.
        var healthy = PlantGridMimicModelBuilder.Build(snap, bundle.Map, bundle.Map.DisplayName);
        Assert.False(healthy.Substation.CommsLoss);
        Assert.False(healthy.Bess.CommsLoss);
        Assert.All(healthy.VisibleFeeders, f => Assert.Equal(0, f.TimeoutTurbineCount));
        Assert.All(healthy.Bess.Racks, r => Assert.NotEqual(MimicBessRackVisualState.COMMS_TIMEOUT, r.VisualState));

        // 2. Inject COMMS_LOSS / WATCHDOG_FAULT across turbine, substation, BESS master, and BESS rack.
        string faultedTurId = snap.TurbineFleet.Turbines[0].TurbineId;
        string faultedRackId = snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks[0].RackId;
        var health = new List<PlayerSystemHealthRecord>
        {
            new($"{faultedTurId}-PLC-CONV", EngineId.TURBINE_SUBSYSTEMS, SupervisionHealthState.COMMS_LOSS, 0, snap.Tick, 1, "Timeout"),
            new("SUB-001-IED-POI", EngineId.PLANT_BESS_GRID, SupervisionHealthState.WATCHDOG_FAULT, 0, snap.Tick, 1, "Fault"),
            new("BES-001-PLC-BMS", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, snap.Tick, 1, "Timeout"),
            new($"{faultedRackId}-IO-CELL", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, snap.Tick, 1, "Timeout")
        };

        var faulted = PlantGridMimicModelBuilder.Build(snap with { SystemHealth = health }, bundle.Map, bundle.Map.DisplayName);
        Assert.True(faulted.Substation.CommsLoss);
        Assert.True(faulted.Bess.CommsLoss);
        Assert.Contains(faulted.VisibleFeeders.SelectMany(f => f.Slots), s => s.TurbineId == faultedTurId && s.VisualState == MimicTurbineVisualState.COMMS_TIMEOUT);
        Assert.Contains(faulted.Bess.Racks, r => r.RackId == faultedRackId && r.VisualState == MimicBessRackVisualState.COMMS_TIMEOUT);
    }

    [Fact]
    public void PlantOverviewVisualRenderer_RenderSplitPriceChart_BatchesSegmentsIntoAtMostFourPaths()
    {
        WpfTestStaRunner.Run(() =>
        {
            var canvas = new Canvas { Width = 360, Height = 64 };
            canvas.Arrange(new Rect(0, 0, 360, 64));

            var prices = Enumerable.Range(0, 120)
                .Select(i => Math.Sin(i * 0.25) * 45.0)
                .ToList();

            PlantOverviewVisualRenderer.RenderSplitPriceChart(
                canvas,
                prices,
                Color.FromRgb(45, 212, 191),
                referencePrice: 25.0,
                referenceLabel: "PPA",
                compactMode: true);

            var paths = canvas.Children.OfType<System.Windows.Shapes.Path>().ToList();
            var polygons = canvas.Children.OfType<Polygon>().ToList();

            Assert.InRange(paths.Count, 2, 4);
            Assert.Empty(polygons);
            Assert.All(paths, p => Assert.True(p.Data.IsFrozen));
        });
    }

    [Fact]
    public async Task FarmExpansionViewModel_DirtyFingerprint_SkipsSteadyStateRebuildsAndRebuildsOnChange()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        var orch = new SimulationOrchestrator(148102UL, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        var vm = new FarmExpansionViewModel(session);

        // 1. Turbines Matrix: unchanged snapshot skips rebuild (zero Clear/PropertyChanged),
        // and fingerprint change updates surviving row in place without tearing down item containers.
        vm.SelectTabCommand.Execute("TURBINES");
        Assert.NotEmpty(vm.TurbineMatrixRows);
        var firstRow = vm.TurbineMatrixRows[0];
        int rowPropChanges = 0;
        firstRow.PropertyChanged += (_, _) => rowPropChanges++;
        var nextTickSnap = session.CurrentSnapshot with { Tick = session.CurrentSnapshot.Tick + 1 };
        vm.RefreshFromSnapshot(nextTickSnap);
        Assert.Same(firstRow, vm.TurbineMatrixRows[0]);
        Assert.Equal(0, rowPropChanges);

        // Structural change (highlighted turbine) invalidates fingerprint and updates row in place.
        vm.HighlightedTurbineId = firstRow.TurbineId;
        Assert.Same(firstRow, vm.TurbineMatrixRows[0]);
        Assert.True(rowPropChanges > 0);
        Assert.True(vm.TurbineMatrixRows[0].IsHighlighted);

        // 2. BESS Rack Ribbon: unchanged snapshot preserves chip count & no rebuild; tier change rebuilds.
        vm.SelectTabCommand.Execute("BESS");
        int chipChanges = 0;
        vm.BessRackChips.CollectionChanged += (_, _) => chipChanges++;
        vm.RefreshFromSnapshot(nextTickSnap with { Tick = nextTickSnap.Tick + 1 });
        Assert.Equal(0, chipChanges);

        var upgradedSnap = nextTickSnap with
        {
            PlantBessGrid = nextTickSnap.PlantBessGrid with
            {
                SubstationTier = Math.Min(4, nextTickSnap.PlantBessGrid.SubstationTier + 1)
            }
        };
        vm.RefreshFromSnapshot(upgradedSnap);
        Assert.True(chipChanges > 0);
    }
}
