using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Headless UI ViewModel verification of BL-066: 6-Tab Turbine Detail Console overhaul,
/// custom unit naming with locked TUR-XXX prefix, Prev/Next fleet navigation,
/// live OEM Power Curve metrics, and dedicated per-turbine Sensors tab with Watched shortcut.
/// </summary>
public sealed class TurbineDetailConsoleOverhaulTests
{
    private static SimulationSessionHost CreateSession(string mapId = "texas-high-plains", ulong seed = 66001UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orch,
            mapId: bundle.Map.MapId);
    }

    [Fact]
    public async Task PrevNextNavigation_CyclesFleetAndResetsPendingState()
    {
        await using var session = CreateSession();
        var turbines = session.CurrentSnapshot.TurbineFleet.Turbines;
        Assert.True(turbines.Count >= 3);

        var vm = new TurbineDetailViewModel(session, turbines[0].TurbineId);
        string? lastNavigatedId = null;
        vm.ActiveTurbineChanged = id => lastNavigatedId = id;

        Assert.True(vm.CanNavigateFleet);
        Assert.Equal($"1 / {turbines.Count}", vm.FleetPositionDisplay);
        Assert.StartsWith($"TURBINE {turbines[0].TurbineId.ToUpperInvariant()} // ", vm.HeaderPrefix);
        Assert.NotNull(vm.ActiveModelPreset);

        // Next steps to index 1
        vm.NextTurbineCommand.Execute(null);
        Assert.Equal(turbines[1].TurbineId, vm.TurbineId);
        Assert.Equal(turbines[1].TurbineId, lastNavigatedId);
        Assert.Equal($"2 / {turbines.Count}", vm.FleetPositionDisplay);

        // Prev wraps back to index 0, then wraps around to last turbine
        vm.PreviousTurbineCommand.Execute(null);
        Assert.Equal(turbines[0].TurbineId, vm.TurbineId);
        vm.PreviousTurbineCommand.Execute(null);
        Assert.Equal(turbines[^1].TurbineId, vm.TurbineId);
        Assert.Equal($"{turbines.Count} / {turbines.Count}", vm.FleetPositionDisplay);

        vm.Cleanup();
    }

    [Fact]
    public async Task CustomName_LocksCanonicalPrefix_AndPreservesOemIdentity()
    {
        await using var session = CreateSession();
        string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var vm = new TurbineDetailViewModel(session, tid);

        vm.BeginRenameCommand.Execute(null);
        Assert.True(vm.IsEditingCustomName);
        Assert.Equal(Visibility.Visible, vm.RenameEditVisibility);

        vm.CustomNameDraft = "  North Ridge Lead #1  ";
        vm.SaveRenameCommand.Execute(null);

        Assert.False(vm.IsEditingCustomName);
        Assert.Equal($"TURBINE {tid.ToUpperInvariant()} // ", vm.HeaderPrefix);
        Assert.Equal("North Ridge Lead #1", vm.CustomNameDisplay);
        Assert.Contains(vm.ActiveModelPreset!.DisplayName, vm.HeaderSubtitle);

        // Clearing custom name reverts cleanly to OEM display name
        vm.BeginRenameCommand.Execute(null);
        vm.CustomNameDraft = "   ";
        vm.SaveRenameCommand.Execute(null);
        Assert.Equal(vm.ActiveModelPreset!.DisplayName, vm.CustomNameDisplay);

        vm.Cleanup();
    }

    [Fact]
    public async Task DedicatedSensorsTab_FiltersStrictlyToInspectedTurbine_AndTogglesWatchedShortcut()
    {
        await using var session = CreateSession();
        string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var vm = new TurbineDetailViewModel(session, tid);

        Assert.NotEmpty(vm.TurbineSensors);
        Assert.All(vm.TurbineSensors, s => Assert.StartsWith($"{tid}-", s.SensorId, StringComparison.OrdinalIgnoreCase));

        var firstSensor = vm.TurbineSensors[0];
        Assert.False(firstSensor.IsWatched);
        Assert.Equal("☆ No", firstSensor.WatchedLabel);

        firstSensor.ToggleWatchCommand.Execute(null);
        Assert.True(session.IsSensorWatched(firstSensor.SensorId));
        Assert.True(vm.TurbineSensors[0].IsWatched);
        Assert.Equal("★ Yes", vm.TurbineSensors[0].WatchedLabel);

        vm.TurbineSensors[0].ToggleWatchCommand.Execute(null);
        Assert.False(session.IsSensorWatched(firstSensor.SensorId));
        Assert.False(vm.TurbineSensors[0].IsWatched);

        Assert.True(vm.CurveRatedPowerMw > 0.0);
        Assert.Contains("OEM Curve", vm.CurveExpectedPowerDisplay);
        Assert.NotEmpty(vm.UnitMaintenanceLedger);

        vm.Cleanup();
    }
}
