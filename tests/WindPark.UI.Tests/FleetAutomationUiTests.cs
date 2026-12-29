using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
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
            var emitted = new List<EventEnvelope>();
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
                            && cmd.Payload.TryGetValue("program", out var prog))
                        {
                            if (string.Equals(prog, "SCHEDULE", StringComparison.OrdinalIgnoreCase))
                            {
                                var s = auto.Schedule;
                                if (cmd.Payload.TryGetValue("startMinuteOfDay", out var sm) && int.TryParse(sm, out int sMin))
                                    s = s with { StartMinuteOfDay = sMin };
                                if (cmd.Payload.TryGetValue("endMinuteOfDay", out var em) && int.TryParse(em, out int eMin))
                                    s = s with { EndMinuteOfDay = eMin };
                                if (cmd.Payload.TryGetValue("acousticMode", out var sam) && Enum.TryParse<FleetAcousticMode>(sam, true, out var sAc))
                                    s = s with { AcousticMode = sAc };
                                auto = auto with { Schedule = s, BumplessSuppressScheduleUntilClear = false };
                            }
                            else if (string.Equals(prog, "DEFAULT", StringComparison.OrdinalIgnoreCase))
                            {
                                if (cmd.Payload.TryGetValue("action", out var act) && string.Equals(act, "RUN_PROGRAM", StringComparison.OrdinalIgnoreCase))
                                {
                                    auto = auto with
                                    {
                                        ManualOverrideHold = false,
                                        ActiveProgram = FleetAutomationProgramId.DEFAULT
                                    };
                                }
                                else
                                {
                                    var d = auto.DefaultProgram;
                                    var orig = d;
                                    if (cmd.Payload.TryGetValue("runPosture", out var rp)
                                        && Enum.TryParse<FleetDefaultRunPosture>(rp, true, out var posture))
                                    {
                                        d = d with { RunPosture = posture };
                                    }
                                    if (cmd.Payload.TryGetValue("powerLimitPct", out var pp) && int.TryParse(pp, out int pPct))
                                    {
                                        d = d with { PowerLimitPct = pPct };
                                        for (int i = 0; i < turbines.Count; i++)
                                        {
                                            if (turbines[i].RemoteFleetControl)
                                            {
                                                turbines[i] = turbines[i] with { DerateCapPct = pPct };
                                            }
                                        }
                                    }
                                    if (cmd.Payload.TryGetValue("acousticMode", out var am)
                                        && Enum.TryParse<FleetAcousticMode>(am, true, out var acMode))
                                    {
                                        d = d with { AcousticMode = acMode };
                                        bool quiet = acMode == FleetAcousticMode.LOW_NOISE;
                                        for (int i = 0; i < turbines.Count; i++)
                                        {
                                            if (turbines[i].RemoteFleetControl)
                                            {
                                                turbines[i] = turbines[i] with
                                                {
                                                    EnvironmentalOverrides = turbines[i].SafeEnvironmentalOverrides with
                                                    {
                                                        InheritFleet = false,
                                                        NightLowNoiseEnabled = quiet
                                                    }
                                                };
                                            }
                                        }
                                    }
                                    bool hold = (d.RunPosture == FleetDefaultRunPosture.PARKED && orig.RunPosture != FleetDefaultRunPosture.PARKED)
                                        || auto.ActiveProgram != FleetAutomationProgramId.DEFAULT;
                                    auto = auto with
                                    {
                                        ManualOverrideHold = hold || auto.ManualOverrideHold,
                                        ActiveProgram = hold ? FleetAutomationProgramId.DEFAULT : auto.ActiveProgram,
                                        DefaultProgram = d
                                    };
                                }
                            }
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED));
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
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED));
                        }
                    }
                    return world with { TurbineFleet = world.TurbineFleet with { Turbines = turbines, FleetAutomation = auto } };
                },
                EmittedEvents: emitted));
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
    public async Task FleetAutomationViewModel_RequiresConfirmationForImmediateFleetChanges_DrivesActionButtonStates_AndHandlesOverrideHold()
    {
        await using var session = CreateTexasSession(out var orch);
        await using var _ = orch;
        session.SetPaused(true);

        int confirmPrompts = 0;
        bool allowConfirm = false;

        WpfTestStaRunner.Run(() =>
        {
            var vm = new FleetAutomationViewModel(session)
            {
                ConfirmFleetAction = _ =>
                {
                    confirmPrompts++;
                    return allowConfirm;
                }
            };
            var detailVm = new TurbineDetailViewModel(session, "TUR-001");
            try
            {
                Assert.Equal("ACTIVE", vm.DefaultStatusText);
                Assert.Equal(System.Windows.Visibility.Collapsed, vm.RunProgramButtonVisibility);
                Assert.Equal(System.Windows.Visibility.Visible, vm.DefaultAccentVisibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, vm.WindAccentVisibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, vm.ScheduleAccentVisibility);
                Assert.True(vm.CanCommandDefaultPosture);
                Assert.True(vm.CanCommandDefaultPower);

                // Cancel Spin-Down / Park -> blocked, zero tracker pending, controls stay unlocked!
                vm.SetDefaultPostureCommand.Execute("PARKED");
                Assert.Equal(1, confirmPrompts);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultParkState);
                Assert.True(vm.CanCommandDefaultPosture);

                // Approve Spin-Down / Park -> immediate t = 0 ms QUEUED_PAUSED on clicked button AND full transition lockout!
                allowConfirm = true;
                vm.SetDefaultPostureCommand.Execute("PARKED");
                Assert.Equal(2, confirmPrompts);
                Assert.Equal(ActionButtonLifecycleState.QUEUED_PAUSED, vm.DefaultParkState);
                Assert.False(vm.CanCommandDefaultPosture);
                Assert.False(vm.CanCommandDefaultPower);
                Assert.False(vm.CanCommandDefaultPitch);
                Assert.False(vm.CanToggleWindEnabled);
                Assert.False(vm.CanToggleScheduleEnabled);
                Assert.False(vm.CanRunProgram);
                Assert.False(vm.CanReturnAllEligible);

                // Advance 1 tick -> engine applies OVERRIDE / HOLD (steady-state parked); posture, RUN PROGRAM, and parked Power pre-staging unlock!
                session.SetPaused(false);
                var heldSnap = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(heldSnap);
                detailVm.ApplySnapshot(heldSnap);

                Assert.True(vm.ManualOverrideHold);
                Assert.Equal("OVERRIDE / HOLD", vm.DefaultStatusText);
                Assert.Equal("OVERRIDE / HOLD", vm.StatusBadgeText);
                Assert.Equal(System.Windows.Visibility.Visible, vm.RunProgramButtonVisibility);
                Assert.Equal(System.Windows.Visibility.Visible, vm.DefaultAccentVisibility);
                Assert.Equal(ScadaThemeManager.CurrentPalette.AccentWarnBar, vm.DefaultAccentBrush);
                Assert.Equal("Running Program: Override / Hold", detailVm.RunningProgramButtonText);
                Assert.True(vm.CanCommandDefaultPosture);
                Assert.True(vm.CanRunProgram);
                Assert.True(vm.CanCommandDefaultPower);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultPwr100State);

                // Confirm RUN PROGRAM while paused -> locks all fleet controls immediately!
                session.SetPaused(true);
                vm.RunProgramCommand.Execute(null);
                Assert.Equal(3, confirmPrompts);
                Assert.Equal(ActionButtonLifecycleState.QUEUED_PAUSED, vm.RunProgramActionState);
                Assert.False(vm.CanCommandDefaultPosture);
                Assert.False(vm.CanCommandDefaultPower);
                Assert.False(vm.CanToggleWindEnabled);
                Assert.False(vm.CanToggleScheduleEnabled);
                Assert.False(vm.CanRunProgram);
                Assert.False(vm.CanReturnAllEligible);

                session.SetPaused(false);
                var resumedSnap = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(resumedSnap);
                Assert.False(vm.ManualOverrideHold);
                Assert.Equal("ACTIVE", vm.DefaultStatusText);
                Assert.Equal(System.Windows.Visibility.Collapsed, vm.RunProgramButtonVisibility);
                Assert.True(vm.CanCommandDefaultPosture);
                Assert.True(vm.CanCommandDefaultPower);

                // Verify Wind / Schedule active left accent strip visibility
                vm.ApplySnapshot(resumedSnap with
                {
                    TurbineFleet = resumedSnap.TurbineFleet with
                    {
                        FleetAutomation = resumedSnap.TurbineFleet.SafeFleetAutomation with { ActiveProgram = FleetAutomationProgramId.WIND }
                    }
                });
                Assert.Equal(System.Windows.Visibility.Visible, vm.WindAccentVisibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, vm.ScheduleAccentVisibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, vm.DefaultAccentVisibility);

                vm.ApplySnapshot(resumedSnap with
                {
                    TurbineFleet = resumedSnap.TurbineFleet with
                    {
                        FleetAutomation = resumedSnap.TurbineFleet.SafeFleetAutomation with { ActiveProgram = FleetAutomationProgramId.SCHEDULE }
                    }
                });
                Assert.Equal(System.Windows.Visibility.Collapsed, vm.WindAccentVisibility);
                Assert.Equal(System.Windows.Visibility.Visible, vm.ScheduleAccentVisibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, vm.DefaultAccentVisibility);
            }
            finally
            {
                vm.Cleanup();
                detailVm.Cleanup();
            }
        });
    }

    private static Button? FindButtonByActionTag(DependencyObject root, string actionTag)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button btn && string.Equals(ActionButton.GetTag(btn), actionTag, StringComparison.OrdinalIgnoreCase))
            {
                return btn;
            }
            var nested = FindButtonByActionTag(child, actionTag);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static void ClickButton(Button btn)
    {
        var peer = new ButtonAutomationPeer(btn);
        var invoker = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!;
        invoker.Invoke();
        // IInvokeProvider.Invoke() dispatches the click asynchronously at DispatcherPriority.Input.
        var frame = new System.Windows.Threading.DispatcherFrame();
        btn.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    [Fact]
    public async Task FleetAutomationWindow_WpfButtons_ImmediateLockouts_BidirectionalAcoustic_ParkedPreStaging_AndBumplessRunProgram()
    {
        await using var session = CreateTexasSession(out var orch);
        await using var _ = orch;
        session.SetPaused(true);

        int confirms = 0;
        WpfTestStaRunner.Run(() =>
        {
            var win = new FleetAutomationWindow(session) { Width = 1160, Height = 720 };
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(win);
                var vmField = typeof(FleetAutomationWindow).GetField("_viewModel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var vm = (FleetAutomationViewModel)vmField!.GetValue(win)!;
                vm.ConfirmFleetAction = _ =>
                {
                    confirms++;
                    return true;
                };

                var acStdBtn = FindButtonByActionTag(win, "ACTION_BTN:FLEET:AUTO_DEF_AC_STD");
                var acLowBtn = FindButtonByActionTag(win, "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW");
                var defPwr70Btn = FindButtonByActionTag(win, "ACTION_BTN:FLEET:AUTO_DEF_70");
                Assert.NotNull(acStdBtn);
                Assert.NotNull(acLowBtn);
                Assert.NotNull(defPwr70Btn);

                // Initial Default Acoustic is STANDARD
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultAcStdState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultAcLowState);

                // 1. Click Default Acoustic: STANDARD -> LOW_NOISE (real WPF Button click)
                ClickButton(acLowBtn!);
                Assert.Equal(1, confirms);
                // Immediate t = 0 ms feedback: clicked button pulses, sibling drops to IDLE, ALL fleet controls locked!
                Assert.Equal(ActionButtonLifecycleState.QUEUED_PAUSED, vm.DefaultAcLowState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultAcStdState);
                Assert.False(vm.CanCommandDefaultAcoustic);
                Assert.False(vm.CanCommandDefaultPower);
                Assert.False(vm.CanCommandDefaultPosture);
                Assert.False(vm.CanToggleWindEnabled);
                Assert.False(vm.CanToggleScheduleEnabled);

                session.SetPaused(false);
                var snapLow = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(snapLow);
                Assert.Equal(FleetAcousticMode.LOW_NOISE, snapLow.TurbineFleet.SafeFleetAutomation.DefaultProgram.AcousticMode);
                Assert.All(snapLow.TurbineFleet.Turbines, t => Assert.True(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultAcLowState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultAcStdState);
                Assert.True(vm.CanCommandDefaultAcoustic);

                // 2. Click Default Acoustic back: LOW_NOISE -> STANDARD (real WPF Button click)
                session.SetPaused(true);
                ClickButton(acStdBtn!);
                Assert.Equal(2, confirms);
                Assert.Equal(ActionButtonLifecycleState.QUEUED_PAUSED, vm.DefaultAcStdState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultAcLowState);
                Assert.False(vm.CanCommandDefaultAcoustic);
                Assert.False(vm.CanCommandDefaultPower);

                session.SetPaused(false);
                var snapStd = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(snapStd);
                Assert.Equal(FleetAcousticMode.STANDARD, snapStd.TurbineFleet.SafeFleetAutomation.DefaultProgram.AcousticMode);
                Assert.All(snapStd.TurbineFleet.Turbines, t => Assert.False(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultAcStdState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultAcLowState);
                Assert.True(vm.CanCommandDefaultAcoustic);

                // 3. Active SPINNING_DOWN_PITCH transition locks out Default Power; steady-state PARKED allows pre-staging!
                var spinningSnap = snapStd with
                {
                    TurbineFleet = snapStd.TurbineFleet with
                    {
                        FleetAutomation = snapStd.TurbineFleet.SafeFleetAutomation with
                        {
                            ManualOverrideHold = true,
                            DefaultProgram = snapStd.TurbineFleet.SafeFleetAutomation.DefaultProgram with { RunPosture = FleetDefaultRunPosture.PARKED }
                        },
                        Turbines = snapStd.TurbineFleet.Turbines
                            .Select(t => t with { TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH, TransitionTicksRemaining = 3, TransitionTotalTicks = 3 })
                            .ToList()
                    }
                };
                vm.ApplySnapshot(spinningSnap);
                Assert.False(vm.CanCommandDefaultPower);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.DefaultParkState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultRunState);

                // Commit PARKED posture in the session engine, then apply steady-state PARKED snapshot
                vm.ApplySnapshot(snapStd);
                session.SetPaused(true);
                vm.SetDefaultPostureCommand.Execute("PARKED");
                session.SetPaused(false);
                var engineParkedSnap = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
                var parkedSnap = engineParkedSnap with
                {
                    TurbineFleet = engineParkedSnap.TurbineFleet with
                    {
                        Turbines = engineParkedSnap.TurbineFleet.Turbines
                            .Select(t => t with { ParkedByOperator = true, BreakerClosed = false, TransitionPhase = TurbineTransitionPhase.NONE, TransitionTicksRemaining = 0, TransitionTotalTicks = 0 })
                            .ToList()
                    }
                };
                vm.ApplySnapshot(parkedSnap);
                Assert.True(vm.CanCommandDefaultPower);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultParkState);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultPwr100State);

                // 4. Pre-stage 70% while steady-state PARKED via real button click -> does NOT spin up!
                session.SetPaused(true);
                ClickButton(defPwr70Btn!);
                Assert.Equal(ActionButtonLifecycleState.QUEUED_PAUSED, vm.DefaultPwr70State);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultPwr100State);
                Assert.False(vm.CanCommandDefaultPosture);

                session.SetPaused(false);
                var stagedSnap = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(stagedSnap);
                Assert.Equal(FleetDefaultRunPosture.PARKED, stagedSnap.TurbineFleet.SafeFleetAutomation.DefaultProgram.RunPosture);
                Assert.Equal(70, stagedSnap.TurbineFleet.SafeFleetAutomation.DefaultProgram.PowerLimitPct);
                Assert.All(stagedSnap.TurbineFleet.Turbines, t => Assert.Equal(70.0, t.DerateCapPct));
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultParkState);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultPwr70State);

                // 5. Bumpless RUN PROGRAM while Parked -> clears OVERRIDE / HOLD, keeps PARKED!
                session.SetPaused(true);
                vm.RunProgramCommand.Execute(null);
                Assert.Equal(ActionButtonLifecycleState.QUEUED_PAUSED, vm.RunProgramActionState);
                Assert.False(vm.CanCommandDefaultPosture);

                session.SetPaused(false);
                var resumedSnap = Task.Run(() => session.StepOnceAsync()).GetAwaiter().GetResult();
                vm.ApplySnapshot(resumedSnap);
                Assert.False(resumedSnap.TurbineFleet.SafeFleetAutomation.ManualOverrideHold);
                Assert.Equal(FleetDefaultRunPosture.PARKED, resumedSnap.TurbineFleet.SafeFleetAutomation.DefaultProgram.RunPosture);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultParkState);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultPwr70State);

                // 6. Multi-tick physical power ramp keeps target button EXECUTING & locks posture/power until TargetDerateCapPct clears!
                var rampingSnap = resumedSnap with
                {
                    TurbineFleet = resumedSnap.TurbineFleet with
                    {
                        FleetAutomation = resumedSnap.TurbineFleet.SafeFleetAutomation with
                        {
                            ActiveProgram = FleetAutomationProgramId.DEFAULT,
                            DefaultProgram = resumedSnap.TurbineFleet.SafeFleetAutomation.DefaultProgram with { PowerLimitPct = 50 }
                        },
                        Turbines = resumedSnap.TurbineFleet.Turbines
                            .Select(t => t.RemoteFleetControl ? t with { DerateCapPct = 85.0, TargetDerateCapPct = 50.0 } : t)
                            .ToList()
                    }
                };
                vm.ApplySnapshot(rampingSnap);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.DefaultPwr50State);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultPwr100State);
                Assert.False(vm.CanCommandDefaultPower);
                Assert.False(vm.CanCommandDefaultPosture);

                var rampDoneSnap = rampingSnap with
                {
                    TurbineFleet = rampingSnap.TurbineFleet with
                    {
                        Turbines = rampingSnap.TurbineFleet.Turbines
                            .Select(t => t.RemoteFleetControl ? t with { DerateCapPct = 50.0, TargetDerateCapPct = null } : t)
                            .ToList()
                    }
                };
                vm.ApplySnapshot(rampDoneSnap);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultPwr50State);
                Assert.True(vm.CanCommandDefaultPower);
                Assert.True(vm.CanCommandDefaultPosture);

                // 7. Multi-tick Default & Schedule acoustic transition keeps target button EXECUTING & locks controls until cleared!
                var defAcMidSnap = rampDoneSnap with
                {
                    TurbineFleet = rampDoneSnap.TurbineFleet with
                    {
                        FleetAutomation = rampDoneSnap.TurbineFleet.SafeFleetAutomation with
                        {
                            TargetDefaultAcousticMode = FleetAcousticMode.LOW_NOISE,
                            DefaultAcousticTransitionTicks = 1
                        }
                    }
                };
                vm.ApplySnapshot(defAcMidSnap);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.DefaultAcLowState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultAcStdState);
                Assert.False(vm.CanCommandDefaultAcoustic);
                Assert.False(vm.CanCommandDefaultPosture);
                Assert.Equal("Locked: fleet acoustic mode transition in progress.", vm.FleetLockoutReasonToolTip);

                var defAcDoneSnap = defAcMidSnap with
                {
                    TurbineFleet = defAcMidSnap.TurbineFleet with
                    {
                        FleetAutomation = defAcMidSnap.TurbineFleet.SafeFleetAutomation with
                        {
                            DefaultProgram = defAcMidSnap.TurbineFleet.SafeFleetAutomation.DefaultProgram with { AcousticMode = FleetAcousticMode.LOW_NOISE },
                            TargetDefaultAcousticMode = null,
                            DefaultAcousticTransitionTicks = 0
                        }
                    }
                };
                vm.ApplySnapshot(defAcDoneSnap);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.DefaultAcLowState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.DefaultAcStdState);
                Assert.True(vm.CanCommandDefaultAcoustic);
                Assert.True(vm.CanCommandDefaultPosture);

                var schedAcMidSnap = defAcDoneSnap with
                {
                    TurbineFleet = defAcDoneSnap.TurbineFleet with
                    {
                        FleetAutomation = defAcDoneSnap.TurbineFleet.SafeFleetAutomation with
                        {
                            ActiveProgram = FleetAutomationProgramId.SCHEDULE,
                            Schedule = defAcDoneSnap.TurbineFleet.SafeFleetAutomation.Schedule with { Enabled = true, AcousticMode = FleetAcousticMode.LOW_NOISE },
                            TargetScheduleAcousticMode = FleetAcousticMode.STANDARD,
                            ScheduleAcousticTransitionTicks = 1
                        }
                    }
                };
                vm.ApplySnapshot(schedAcMidSnap);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.ScheduleStandardState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.ScheduleLowNoiseState);
                Assert.False(vm.CanEditScheduleAcoustic);
                Assert.False(vm.CanCommandDefaultPosture);

                var schedAcDoneSnap = schedAcMidSnap with
                {
                    TurbineFleet = schedAcMidSnap.TurbineFleet with
                    {
                        FleetAutomation = schedAcMidSnap.TurbineFleet.SafeFleetAutomation with
                        {
                            Schedule = schedAcMidSnap.TurbineFleet.SafeFleetAutomation.Schedule with { AcousticMode = FleetAcousticMode.STANDARD },
                            TargetScheduleAcousticMode = null,
                            ScheduleAcousticTransitionTicks = 0
                        }
                    }
                };
                vm.ApplySnapshot(schedAcDoneSnap);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.ScheduleStandardState);
                Assert.Equal(ActionButtonLifecycleState.IDLE, vm.ScheduleLowNoiseState);
                Assert.True(vm.CanEditScheduleAcoustic);
                Assert.True(vm.CanCommandDefaultPosture);
            }
            finally
            {
                win.Close();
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

                    // Capture OVERRIDE / HOLD + RUN PROGRAM state in both themes
                    var holdSnap = session.CurrentSnapshot with
                    {
                        TurbineFleet = session.CurrentSnapshot.TurbineFleet with
                        {
                            FleetAutomation = session.CurrentSnapshot.TurbineFleet.SafeFleetAutomation with
                            {
                                ManualOverrideHold = true,
                                ActiveProgram = FleetAutomationProgramId.DEFAULT,
                                DefaultProgram = session.CurrentSnapshot.TurbineFleet.SafeFleetAutomation.DefaultProgram with
                                {
                                    RunPosture = FleetDefaultRunPosture.PARKED
                                }
                            }
                        }
                    };
                    var vmField = typeof(FleetAutomationWindow).GetField("_viewModel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var fvm = (FleetAutomationViewModel)vmField!.GetValue(fWin)!;
                    fvm.ApplySnapshot(holdSnap);
                    fWin.SelectTab(0);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(fWin, ResolveCapturePath("bl161_fleet_auto_override_hold_light.png"));
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(fWin, ResolveCapturePath("bl161_fleet_auto_override_hold_dark.png"));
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
