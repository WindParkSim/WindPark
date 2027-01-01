using System.Collections.Specialized;
using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Headless UI ViewModel verification of BL-066: 6-Tab Turbine Detail Console overhaul,
/// custom unit naming with locked TUR-XXX prefix, Prev/Next fleet navigation,
/// live OEM Power Curve metrics, and dedicated per-turbine Sensors tab with Watched shortcut.
/// </summary>
[Collection("WpfUi")]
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
    public async Task DedicatedSensorsAndWatchShortcut_ScopesStrictlyToInspectedTurbine_AndTogglesWatchedShortcut()
    {
        await using var session = CreateSession();
        string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var vm = new TurbineDetailViewModel(session, tid);

        string sensorId = TurbineSensorIds.For(tid).NacAnem;
        Assert.StartsWith($"{tid}-", sensorId, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Sensors", vm.TurbineSensorsCountDisplay);
        Assert.False(session.IsSensorWatched(sensorId));

        vm.ToggleWatchSensorCommand.Execute(sensorId);
        Assert.True(session.IsSensorWatched(sensorId));

        vm.ToggleWatchSensorCommand.Execute(sensorId);
        Assert.False(session.IsSensorWatched(sensorId));

        Assert.True(vm.CurveRatedPowerMw > 0.0);
        Assert.Contains("OEM Curve", vm.CurveExpectedPowerDisplay);
        Assert.NotEmpty(vm.UnitInspections);

        var cmsCard = vm.SubsystemControllers.Single(c => c.Code == "CMS / AUX");
        Assert.DoesNotContain(cmsCard.Lines, l => l.Text.Contains("Overall Health", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(cmsCard.Lines, l => l.Text.Contains("Longevity Boost", StringComparison.OrdinalIgnoreCase));

        vm.Cleanup();
    }

    [Fact]
    public async Task SubsystemControllersJump_PreservesRowIdentityAcrossTicks_AndFiltersMainSensorsTab()
    {
        await using var session = CreateSession();
        string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var detailVm = new TurbineDetailViewModel(session, tid);
        using var mainVm = new ScadaMainViewModel(session, false);

        Assert.Equal(6, detailVm.SubsystemControllers.Count);
        var originalRow = detailVm.SubsystemControllers.Single(c => c.ComponentKey == "drivetrain");
        int drvtIndex = detailVm.SubsystemControllers.IndexOf(originalRow);
        var originalCommand = originalRow.ViewSensorsCommand;
        int replaceEvents = 0;
        detailVm.SubsystemControllers.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Replace)
            {
                replaceEvents++;
            }
        };

        // Repeated snapshot refreshes must update controller rows in place so WPF never tears down
        // the Sensors buttons mid-click while the simulation is running.
        for (int i = 0; i < 5; i++)
        {
            detailVm.ApplySnapshot(session.CurrentSnapshot);
        }

        Assert.Equal(0, replaceEvents);
        Assert.Same(originalRow, detailVm.SubsystemControllers[drvtIndex]);
        Assert.Same(originalCommand, detailVm.SubsystemControllers[drvtIndex].ViewSensorsCommand);

        SensorFilterNavigationRequest? capturedRequest = null;
        detailVm.OpenFilteredSensorsRequested = req =>
        {
            capturedRequest = req;
            mainVm.ApplyEquipmentSensorFilter(req);
        };

        originalRow.ViewSensorsCommand.Execute(null);

        Assert.NotNull(capturedRequest);
        Assert.Equal(tid, capturedRequest!.HostEntityId);
        Assert.Equal("drivetrain", capturedRequest.ComponentKey);
        Assert.Equal(tid, mainVm.SelectedSensorLocation);
        Assert.Equal("Drivetrain & Lubrication", mainVm.SelectedSensorComponent);

        var filtered = mainVm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.NotEmpty(filtered);
        Assert.All(filtered, row =>
        {
            Assert.Equal(tid, row.HostEntityId);
            Assert.Equal("drivetrain", row.ComponentKey);
        });

        // Subsequent sensor refreshes must preserve the applied equipment/component filter.
        mainVm.RefreshScadaSensors(session.CurrentSnapshot);
        Assert.Equal(tid, mainVm.SelectedSensorLocation);
        Assert.Equal("Drivetrain & Lubrication", mainVm.SelectedSensorComponent);

        detailVm.Cleanup();
    }

    [Fact]
    public async Task ConcurrentApplySnapshotAndRename_NeverThrowsCollectionModifiedException()
    {
        await using var session = CreateSession();
        string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var vm = new TurbineDetailViewModel(session, tid);
        string sensorId = TurbineSensorIds.For(tid).NacAnem;

        using var cts = new CancellationTokenSource();
        var exceptions = new System.Collections.Concurrent.ConcurrentQueue<Exception>();

        var tApply = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 40; i++)
                {
                    vm.ApplySnapshot(session.CurrentSnapshot);
                }
            }
            catch (Exception ex) { exceptions.Enqueue(ex); }
        });

        var tRename = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    vm.CustomNameDraft = $"Unit-{i}";
                    vm.SaveRenameCommand.Execute(null);
                    vm.CustomNameDraft = string.Empty;
                    vm.SaveRenameCommand.Execute(null);
                }
            }
            catch (Exception ex) { exceptions.Enqueue(ex); }
        });

        var tWatch = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 30; i++)
                {
                    vm.ToggleWatchSensorCommand.Execute(sensorId);
                }
            }
            catch (Exception ex) { exceptions.Enqueue(ex); }
        });

        await Task.WhenAll(tApply, tRename, tWatch);
        vm.Cleanup();

        Assert.Empty(exceptions);
    }

    [Fact]
    public void CrossThreadRenameAndApplySnapshot_NeverThrowsCollectionViewDispatcherException()
    {
        Exception? failure = null;
        var owner = new Thread(() =>
        {
            SimulationSessionHost? session = null;
            TurbineDetailViewModel? vm = null;
            try
            {
                session = CreateSession();
                string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
                vm = new TurbineDetailViewModel(session, tid);

                // InitializeTabViews calls CollectionViewSource.GetDefaultView, which binds a Dispatcher to this thread.
                Assert.NotNull(System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread));

                Task.Run(() =>
                {
                    for (int i = 0; i < 10; i++)
                    {
                        vm.CustomNameDraft = $"Unit-{i}";
                        vm.SaveRenameCommand.Execute(null);
                        vm.ApplySnapshot(session.CurrentSnapshot);
                        vm.CustomNameDraft = string.Empty;
                        vm.SaveRenameCommand.Execute(null);
                    }
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                vm?.Cleanup();
                if (session is not null)
                {
                    session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
            }
        });
        owner.Start();
        owner.Join();

        Assert.Null(failure);
    }
}
