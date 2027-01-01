using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-160 WPF UI &amp; visual parity tests covering:
/// - PlantPoliciesWindow (Grid &amp; Export + Site &amp; Wildlife tabs, ACTION_BTN lifecycle, offshore N/A)
/// - FleetAutomationWindow (4-tab Aux Systems + ScheduleWindowBarControl shaded shadow flicker bands)
/// - TurbineDetailWindow (simplified ACOUSTIC COMPLIANCE card, REMOTE scrims on Heaters/HVAC, 24-lamp Unit Annunciator)
/// </summary>
[Collection("WpfUi")]
public sealed class PlantPoliciesUiTests
{
    private sealed class StubPolicyEngine(EngineId engineId) : ISimulationEngine
    {
        public string ModuleId => $"stub-bl160-{engineId}";
        public EngineId EngineId => engineId;
        public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
        public int SimulatedLatencyTicks => 0;
        public TimeSpan WatchdogTimeout => TimeSpan.FromSeconds(5);

        public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
        {
            var cmds = input.Commands.ToList();
            var emitted = new List<EventEnvelope>();
            return Task.FromResult(new EngineTickOutput(
                ModuleId: ModuleId,
                OwnerEngine: EngineId,
                ProducedAtTick: input.Tick,
                DeliverAtTick: input.Tick,
                StatePatch: world =>
                {
                    var wx = world.WeatherSite;
                    var auto = world.TurbineFleet.SafeFleetAutomation;
                    foreach (var cmd in cmds)
                    {
                        if (EngineId == EngineId.WEATHER_SITE && cmd.CommandType == CommandType.SET_CURTAILMENT_MODE)
                        {
                            if (cmd.Payload.TryGetValue("avianCurtailmentEnabled", out var av) && bool.TryParse(av, out bool avEn))
                                wx = wx with { AvianCurtailmentEnabled = avEn };
                            if (cmd.Payload.TryGetValue("batCurtailmentEnabled", out var bt) && bool.TryParse(bt, out bool btEn))
                                wx = wx with { BatCurtailmentEnabled = btEn };
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId, cmd, ActuatorProgressState.COMPLETED, "Updated."));
                        }
                        else if (EngineId == EngineId.WEATHER_SITE && cmd.CommandType == CommandType.ENFORCE_EXCLUSION_LOCKOUT)
                        {
                            if (cmd.Payload.TryGetValue("active", out var act) && bool.TryParse(act, out bool parsed))
                                wx = wx with { IceThrowExclusionActive = parsed };
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId, cmd, ActuatorProgressState.COMPLETED, "Updated."));
                        }
                        else if (EngineId == EngineId.TURBINE_SUBSYSTEMS
                            && cmd.CommandType == CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS
                            && cmd.Payload.TryGetValue("program", out var pr)
                            && string.Equals(pr, "AUX_SYSTEMS", StringComparison.OrdinalIgnoreCase))
                        {
                            var aux = auto.SafeAuxSystems;
                            if (cmd.Payload.TryGetValue("bladeHeaterMode", out var bh) && Enum.TryParse<BladeHeaterMode>(bh, true, out var bhMode))
                                aux = aux with { BladeHeaterMode = bhMode };
                            if (cmd.Payload.TryGetValue("hvacIntakeMode", out var hi) && Enum.TryParse<HvacRecirculationMode>(hi, true, out var hiMode))
                                aux = aux with { HvacIntakeMode = hiMode };
                            if (cmd.Payload.TryGetValue("hvacCoolingMode", out var hc) && Enum.TryParse<HvacCoolingMode>(hc, true, out var hcMode))
                                aux = aux with { HvacCoolingMode = hcMode };
                            auto = auto with { AuxSystems = aux };
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId, cmd, ActuatorProgressState.COMPLETED, "Aux updated."));
                        }
                    }

                    return world with
                    {
                        WeatherSite = wx with { Tick = input.Tick },
                        TurbineFleet = world.TurbineFleet with { Tick = input.Tick, FleetAutomation = auto }
                    };
                },
                EmittedEvents: emitted));
        }
    }

    private static SimulationSessionHost CreateSession(
        string mapId,
        ulong seed,
        out SimulationOrchestrator orchestrator,
        Func<SimulationWorldState, SimulationWorldState>? mutateWorld = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0, initialPrecipitationMmph: 0.0);
        if (mutateWorld is not null)
        {
            world = mutateWorld(world);
        }

        orchestrator = new SimulationOrchestrator(
            seed,
            1,
            world,
            [
                new StubPolicyEngine(EngineId.WEATHER_SITE),
                new StubPolicyEngine(EngineId.TURBINE_SUBSYSTEMS)
            ],
            enforceWallClockWatchdog: false);

        return new SimulationSessionHost(bundle.Map.DisplayName, orchestrator, mapId: mapId);
    }

    [Fact]
    public async Task PlantPoliciesWindow_DualTabLifecycle_AndOffshoreReadOnlyShadowCard()
    {
        await using var onSession = CreateSession("texas-high-plains", 160101UL, out var onOrch);
        await using var _1 = onOrch;
        onSession.SetPaused(true);

        WpfTestStaRunner.Run(() =>
        {
            var win = new PlantPoliciesWindow(onSession);
            try
            {
                var tabs = Assert.IsType<TabControl>(win.FindName("WP_PPOL_TABS"));
                Assert.Equal(2, tabs.Items.Count);

                var vm = Assert.IsType<PlantPoliciesViewModel>(win.DataContext);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.EconDisableActionState);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.IceDisableActionState);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.AvianDisableActionState);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.BatDisableActionState);

                vm.SetAvianCurtailmentCommand.Execute("true");
                Assert.Equal(ActionButtonLifecycleState.QUEUED_PAUSED, vm.AvianEnableActionState);
                vm.SetBatCurtailmentCommand.Execute("true");
                Assert.Equal(ActionButtonLifecycleState.QUEUED_PAUSED, vm.BatEnableActionState);

                onSession.SetPaused(false);
                var snap = Task.Run(() => onSession.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(snap);
                Assert.True(snap.WeatherSite.AvianCurtailmentEnabled);
                Assert.True(snap.WeatherSite.BatCurtailmentEnabled);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.AvianEnableActionState);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.BatEnableActionState);
                Assert.Contains("06:15-06:45", vm.ShadowWindowsDisplay, StringComparison.Ordinal);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task FleetAutomationWindow_Has4TabsWithAuxSystems_AndOnshoreShadowFlickerBands()
    {
        await using var txSession = CreateSession("texas-high-plains", 160102UL, out var txOrch);
        await using var _1 = txOrch;
        await using var offSession = CreateSession("virginia-atlantic-offshore", 160103UL, out var offOrch);
        await using var _2 = offOrch;

        WpfTestStaRunner.Run(() =>
        {
            var win = new FleetAutomationWindow(txSession);
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(win);
                var tabs = Assert.IsType<TabControl>(win.FindName("WP_FAUTO_TABS"));
                Assert.Equal(4, tabs.Items.Count);
                var bar = Assert.IsType<ScheduleWindowBarControl>(win.FindName("WP_FAUTO_SCHED_BAR"));
                Assert.True(bar.ShowShadowFlickerBands);

                var vm = Assert.IsType<FleetAutomationViewModel>(win.DataContext);
                int confirms = 0;
                vm.ConfirmFleetAction = _ => { confirms++; return false; };
                vm.SetAuxBladeHeaterCommand.Execute("MANUAL_ON");
                Assert.Equal(1, confirms);

                vm.ConfirmFleetAction = _ => { confirms++; return true; };
                vm.SetAuxHvacIntakeCommand.Execute("SMOKE_RECIRC");
                Assert.Equal(2, confirms);
                var snap = Task.Run(() => txSession.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(snap);
                Assert.Equal(HvacRecirculationMode.SMOKE_RECIRC, snap.TurbineFleet.SafeFleetAutomation.SafeAuxSystems.HvacIntakeMode);
            }
            finally
            {
                win.Close();
            }

            var offWin = new FleetAutomationWindow(offSession);
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(offWin);
                var offBar = Assert.IsType<ScheduleWindowBarControl>(offWin.FindName("WP_FAUTO_SCHED_BAR"));
                Assert.False(offBar.ShowShadowFlickerBands);
            }
            finally
            {
                offWin.Close();
            }
        });
    }

    [Fact]
    public async Task TurbineDetailWindow_Has24LampAnnunciatorWithWildlifeAndShadowLamps_AndAcousticOnlyCard()
    {
        await using var session = CreateSession("texas-high-plains", 160104UL, out var orch, world =>
        {
            var units = world.TurbineFleet.Turbines.ToList();
            units[0] = units[0] with { InstalledRetrofits = ["ULTRASONIC_BAT"] };
            return world with
            {
                WeatherSite = world.WeatherSite with
                {
                    AvianCurtailmentEnabled = true,
                    AvianCurtailmentActive = false,
                    BatCurtailmentEnabled = true,
                    BatCurtailmentActive = true,
                    ShadowFlickerWindowActive = true,
                    ShadowFlickerAffectedTurbineIds = [units[0].TurbineId]
                },
                TurbineFleet = world.TurbineFleet with { Turbines = units }
            };
        });
        await using var _ = orch;

        WpfTestStaRunner.Run(() =>
        {
            var win = new TurbineDetailWindow(session, "TUR-001");
            try
            {
                // Removed legacy unit-level inherit/bat/shadow buttons
                Assert.Null(win.FindName("WP_TDET_ENV_INHERIT_BTN"));
                Assert.Null(win.FindName("WP_TDET_BAT_ON_BTN"));
                Assert.Null(win.FindName("WP_TDET_SHAD_ON_BTN"));
                Assert.NotNull(win.FindName("WP_TDET_NOISE_OFF_BTN"));
                Assert.NotNull(win.FindName("WP_TDET_NOISE_ON_BTN"));

                var vm = Assert.IsType<TurbineDetailViewModel>(win.DataContext);
                Assert.Equal(12, vm.UnitAnnunciatorRows.Count); // 12 rows x 2 = 24 lamps
                var row12 = vm.UnitAnnunciatorRows[11];
                Assert.Equal("Wildlife Curt", row12.LeftLabel);
                Assert.Contains("BYPASSED", row12.LeftToolTip, StringComparison.OrdinalIgnoreCase);
                Assert.Equal("Shadow Curt", row12.RightLabel);
                Assert.Contains("ACTIVE", row12.RightToolTip, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task VisualCapture_Bl160DualThemeParity_RendersCleanly()
    {
        string? captureDir = WpfVisualCaptureHelper.ResolveOptionalCaptureDir();

        await using var session = CreateSession("texas-high-plains", 160105UL, out var orch, world =>
            world with
            {
                WeatherSite = world.WeatherSite with
                {
                    MinuteOfDay = 385,
                    PrecipitationMmph = 0.0,
                    ShadowFlickerWindowActive = true,
                    ShadowFlickerAffectedTurbineIds = ["TUR-001"]
                }
            });
        await using var _ = orch;
        session.SetPaused(true);

        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = Helpers.DialogSizeMemory.IsSuspended;
            Helpers.DialogSizeMemory.IsSuspended = true;
            try
            {
                foreach (var (theme, suffix) in new[] { (UiThemeMode.GraphiteDark, "dark"), (UiThemeMode.WinCcLight, "light") })
                {
                    ScadaThemeManager.ApplyTheme(theme, forceBroadcast: true);

                    var pp = new PlantPoliciesWindow(session);
                    try
                    {
                        var r0 = WpfVisualCaptureHelper.ShowAndCaptureWindow(pp, WpfVisualCaptureHelper.OptionalOutputPath(captureDir, $"ppol-tab0-{suffix}.png"));
                        if (theme == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(r0, "PlantPolicies Tab 0 Dark");
                        pp.SelectTab(1);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(pp, WpfVisualCaptureHelper.OptionalOutputPath(captureDir, $"ppol-tab1-{suffix}.png"));
                    }
                    finally { pp.Close(); }

                    var fa = new FleetAutomationWindow(session);
                    try
                    {
                        var f0 = WpfVisualCaptureHelper.ShowAndCaptureWindow(fa, WpfVisualCaptureHelper.OptionalOutputPath(captureDir, $"fauto-tab0-{suffix}.png"));
                        if (theme == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(f0, "FleetAuto Tab 0 Dark");
                        fa.SelectTab(1);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(fa, WpfVisualCaptureHelper.OptionalOutputPath(captureDir, $"fauto-tab1-{suffix}.png"));
                    }
                    finally { fa.Close(); }

                    var td = new TurbineDetailWindow(session, "TUR-001");
                    try
                    {
                        var t0 = WpfVisualCaptureHelper.ShowAndCaptureWindow(td, WpfVisualCaptureHelper.OptionalOutputPath(captureDir, $"tdet-overview-24lamp-{suffix}.png"));
                        if (theme == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(t0, "TurbineDetail 24-Lamp Dark");
                        td.SelectTab(4); // ECS tab
                        WpfVisualCaptureHelper.CaptureRenderedWindow(td, WpfVisualCaptureHelper.OptionalOutputPath(captureDir, $"tdet-ecs-{suffix}.png"));
                    }
                    finally { td.Close(); }
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: false);
                Helpers.DialogSizeMemory.IsSuspended = prevSuspended;
            }
        });
    }

    [Fact]
    public async Task Bl181_PlantPoliciesViewModel_RendersNaStatesAndRegionalBatSeasons()
    {
        await using var nvSession = CreateSession("nevada-mojave-desert", 181001UL, out var nvOrch);
        await using var _1 = nvOrch;
        await using var vaSession = CreateSession("virginia-atlantic-offshore", 181002UL, out var vaOrch);
        await using var _2 = vaOrch;

        WpfTestStaRunner.Run(() =>
        {
            var nvVm = new PlantPoliciesViewModel(nvSession);
            try
            {
                Assert.Equal("N/A (EXEMPT)", nvVm.ShadowStatusBadgeText);
                Assert.True(nvVm.BatSiteApplicable);
                Assert.Contains("Season: Mar 1 to Nov 15", nvVm.BatSeasonSummaryDisplay, StringComparison.Ordinal);
                Assert.DoesNotContain("\u2014", nvVm.BatSeasonSummaryDisplay, StringComparison.Ordinal);
            }
            finally { nvVm.Dispose(); }

            var vaVm = new PlantPoliciesViewModel(vaSession);
            try
            {
                Assert.Equal("N/A (OFFSHORE)", vaVm.ShadowStatusBadgeText);
                Assert.False(vaVm.BatSiteApplicable);
                Assert.Equal("N/A", vaVm.BatStatusBadgeText);
                Assert.Contains("offshore", vaVm.BatSeasonSummaryDisplay, StringComparison.OrdinalIgnoreCase);
            }
            finally { vaVm.Dispose(); }
        });
    }
}
