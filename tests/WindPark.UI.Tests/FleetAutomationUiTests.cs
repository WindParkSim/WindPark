using System.IO;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class FleetAutomationUiTests
{
    private static string? ResolveCapturePath(string fileName)
    {
        string? dir = Environment.GetEnvironmentVariable("WP_BL161_CAPTURE_DIR");
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, fileName);
    }

    private sealed class StubFleetAutomationEngine : ISimulationEngine
    {
        public string ModuleId => "stub-fleet-automation";
        public EngineId EngineId => EngineId.TURBINE_SUBSYSTEMS;
        public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
        public int SimulatedLatencyTicks => 0;
        public TimeSpan WatchdogTimeout => TimeSpan.FromSeconds(5);

        public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
        {
            var cmds = input.Commands.ToList();
            return Task.FromResult(new EngineTickOutput(
                ModuleId: ModuleId,
                OwnerEngine: EngineId,
                ProducedAtTick: input.Tick,
                DeliverAtTick: input.Tick,
                StatePatch: cmds.Count == 0 ? null : world =>
                {
                    var auto = world.TurbineFleet.SafeFleetAutomation;
                    var turbines = world.TurbineFleet.Turbines.ToList();
                    foreach (var cmd in cmds)
                    {
                        if (cmd.CommandType == CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS
                            && cmd.Payload.TryGetValue("program", out var prog)
                            && string.Equals(prog, "SCHEDULE", StringComparison.OrdinalIgnoreCase))
                        {
                            var s = auto.Schedule;
                            if (cmd.Payload.TryGetValue("startMinuteOfDay", out var sm) && int.TryParse(sm, out int sMin))
                                s = s with { StartMinuteOfDay = sMin };
                            if (cmd.Payload.TryGetValue("endMinuteOfDay", out var em) && int.TryParse(em, out int eMin))
                                s = s with { EndMinuteOfDay = eMin };
                            auto = auto with { Schedule = s };
                        }
                        else if (cmd.CommandType == CommandType.SET_TURBINE_REMOTE_CONTROL)
                        {
                            if (cmd.Payload.TryGetValue("returnAllEligible", out var retAll)
                                && bool.TryParse(retAll, out bool isRet) && isRet)
                            {
                                for (int i = 0; i < turbines.Count; i++)
                                {
                                    if (!turbines[i].RemoteFleetControl && turbines[i].PlcHeartbeatOk && !turbines[i].LotoLocked && !turbines[i].EmergencyStopLockout)
                                    {
                                        turbines[i] = turbines[i] with { RemoteFleetControl = true };
                                    }
                                }
                            }
                            else if (!string.IsNullOrWhiteSpace(cmd.TargetEntityId)
                                && cmd.Payload.TryGetValue("enabled", out var en)
                                && bool.TryParse(en, out bool enabled))
                            {
                                int idx = turbines.FindIndex(t => string.Equals(t.TurbineId, cmd.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                                if (idx >= 0) turbines[idx] = turbines[idx] with { RemoteFleetControl = enabled };
                            }
                        }
                    }
                    return world with { TurbineFleet = world.TurbineFleet with { Turbines = turbines, FleetAutomation = auto } };
                },
                EmittedEvents: []));
        }
    }

    private static SimulationSessionHost CreateTexasSession(
        out SimulationOrchestrator orchestrator,
        Func<SimulationWorldState, SimulationWorldState>? mutator = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        if (mutator is not null)
        {
            world = mutator(world);
        }

        orchestrator = new SimulationOrchestrator(
            masterSeed: 161250UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: new ISimulationEngine[] { new StubFleetAutomationEngine() },
            enforceWallClockWatchdog: false);

        return new SimulationSessionHost(bundle.Map.DisplayName, orchestrator, bundle.Map.MapId);
    }

    [Fact]
    public async Task FleetAutomationViewModel_ExposesTexasBaseline_Filters_AndDispatchesCommands()
    {
        await using var session = CreateTexasSession(out var orch, world =>
        {
            var turbines = world.TurbineFleet.Turbines.ToList();
            turbines[2] = turbines[2] with { RemoteFleetControl = false };
            turbines[3] = turbines[3] with { RemoteFleetControl = false, PlcHeartbeatOk = false };
            return world with { TurbineFleet = world.TurbineFleet with { Turbines = turbines } };
        });
        await using var _ = orch;
        session.SetPaused(true);

        WpfTestStaRunner.Run(() =>
        {
            var vm = new FleetAutomationViewModel(session);
            Assert.Equal("DEFAULT", vm.StatusBadgeText);
            Assert.Equal(6, vm.FilteredStatusRows.Count);
            Assert.NotEmpty(vm.FilteredHistoryRows);

            vm.SetStatusFilterCommand.Execute("EXCEPTIONS");
            Assert.Contains(vm.FilteredStatusRows, r => r.TurbineId == "TUR-004");
            Assert.DoesNotContain(vm.FilteredStatusRows, r => r.TurbineId == "TUR-001");

            vm.SetStatusFilterCommand.Execute("LOCAL");
            Assert.Equal(2, vm.FilteredStatusRows.Count);

            vm.SetHistoryFilterCommand.Execute("EDITS");
            Assert.All(vm.FilteredHistoryRows, h => Assert.Equal(FleetAutomationHistoryCategory.EDITS, h.Category));

            // Commit schedule window and toggle return eligible
            vm.CommitScheduleWindow(21 * 60, 5 * 60);
            Assert.True(vm.CanReturnAllEligible);
            vm.ReturnEligibleToRemoteCommand.Execute(null);
        });

        session.SetPaused(false);
        var after = await session.StepOnceAsync();
        Assert.True(after.TurbineFleet.Turbines[2].RemoteFleetControl);
        Assert.False(after.TurbineFleet.Turbines[3].RemoteFleetControl);
        Assert.Equal(21 * 60, after.TurbineFleet.SafeFleetAutomation.Schedule.StartMinuteOfDay);
        Assert.Equal(5 * 60, after.TurbineFleet.SafeFleetAutomation.Schedule.EndMinuteOfDay);
    }

    [Fact]
    public async Task TurbineDetailViewModel_RemoteModeShowsZebraScrim_LocksProgramControls_KeepsNonProgramOperable_AndJumpsToSettings()
    {
        await using var session = CreateTexasSession(out var orch, world =>
        {
            var turbines = world.TurbineFleet.Turbines.ToList();
            turbines[0] = turbines[0] with
            {
                EnvironmentalOverrides = new TurbineEnvironmentalOverrides(InheritFleet: false, NightLowNoiseEnabled: false)
            };
            return world with { TurbineFleet = world.TurbineFleet with { Turbines = turbines } };
        });
        await using var _ = orch;
        session.SetPaused(true);

        bool jumped = false;
        WpfTestStaRunner.Run(() =>
        {
            var vm = new TurbineDetailViewModel(session, "TUR-001");
            try
            {
                vm.OpenFleetAutomationRequested = () => jumped = true;

                Assert.True(vm.IsRemoteFleetControlled);
                Assert.True(vm.ShowRemoteLockoutScrim);
                Assert.Equal("Running Program: Default", vm.RunningProgramButtonText);

                // Program-controlled commands are locked in Remote / Fleet
                Assert.False(vm.CanDerate70);
                Assert.False(vm.CanPark);
                Assert.False(vm.CanSetHighWindStd);
                Assert.False(vm.CanChangePitchProfile);
                Assert.False(vm.CanToggleManualFeather);
                Assert.False(vm.CanChangeEnvOverrides);

                // Non-program controls remain operable!
                Assert.True(vm.CanChangeShadowOverrides);
                Assert.True(vm.CanSetReactiveUnity);

                // Clickable Running Program jump link fires callback
                vm.OpenFleetAutomationCommand.Execute(null);
                Assert.True(jumped);

                // Switch to Local -> clears scrim and unlocks program controls (bumpless)
                vm.SetRemoteControlCommand.Execute("false");
                session.SetPaused(false);
                var snap = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(snap);

                Assert.False(vm.IsRemoteFleetControlled);
                Assert.False(vm.ShowRemoteLockoutScrim);
                Assert.True(vm.CanDerate70);
                Assert.True(vm.CanPark);
                Assert.True(vm.CanChangePitchProfile);
                Assert.True(vm.CanToggleManualFeather);
                Assert.True(vm.CanChangeEnvOverrides);
            }
            finally
            {
                vm.Cleanup();
            }
        });
    }

    [Fact]
    public async Task VisualCapture_FleetAutomationAndRemoteScrims_DualTheme()
    {
        await using var session = CreateTexasSession(out var orch, world =>
        {
            var turbines = world.TurbineFleet.Turbines.ToList();
            turbines[2] = turbines[2] with { RemoteFleetControl = false };
            turbines[3] = turbines[3] with { RemoteFleetControl = false, PlcHeartbeatOk = false };
            return world with { TurbineFleet = world.TurbineFleet with { Turbines = turbines } };
        });
        await using var _ = orch;
        session.SetPaused(true);

        WpfTestStaRunner.Run(() =>
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            try
            {
                // 1. FleetAutomationWindow (Dark + Light)
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);
                var fWin = new FleetAutomationWindow(session) { Width = 1160, Height = 720 };
                try
                {
                    fWin.SelectTab(0);
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(fWin, ResolveCapturePath("bl161_fleet_auto_programs_dark.png"));
                    fWin.SelectTab(1);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(fWin, ResolveCapturePath("bl161_fleet_auto_status_dark.png"));
                    fWin.SelectTab(2);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(fWin, ResolveCapturePath("bl161_fleet_auto_history_dark.png"));

                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight);
                    fWin.SelectTab(0);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(fWin, ResolveCapturePath("bl161_fleet_auto_programs_light.png"));
                    fWin.SelectTab(1);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(fWin, ResolveCapturePath("bl161_fleet_auto_status_light.png"));
                    fWin.SelectTab(2);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(fWin, ResolveCapturePath("bl161_fleet_auto_history_light.png"));
                }
                finally
                {
                    fWin.Close();
                }

                // 2. TurbineDetailWindow showing zebra blue REMOTE scrims (Dark + Light)
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);
                var tWin = new TurbineDetailWindow(session, "TUR-001") { Width = 1400, Height = 860 };
                try
                {
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(tWin);
                    tWin.SelectTab(2); // Dynamics: Power Rating + HWRT zebra scrims
                    WpfVisualCaptureHelper.CaptureRenderedWindow(tWin, ResolveCapturePath("bl161_tdet_dynamics_remote_dark.png"));

                    tWin.SelectTab(3); // Position: Pitch Profile + Auto/Manual Feather covered, Exercise uncovered
                    WpfVisualCaptureHelper.CaptureRenderedWindow(tWin, ResolveCapturePath("bl161_tdet_position_remote_dark.png"));

                    tWin.SelectTab(4); // ECS: Inherit/Night/Bat covered, Shadow/Heaters/HVAC/Cooling uncovered
                    WpfVisualCaptureHelper.CaptureRenderedWindow(tWin, ResolveCapturePath("bl161_tdet_ecs_remote_dark.png"));

                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight);
                    tWin.SelectTab(2);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(tWin, ResolveCapturePath("bl161_tdet_dynamics_remote_light.png"));
                }
                finally
                {
                    tWin.Close();
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(prevTheme);
            }
        });
    }
}
