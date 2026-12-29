using System.IO;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class OtControllerUiTests
{
    private static SimulationSessionHost CreateSession(string mapId = "texas-high-plains", ulong seed = 88001UL)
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
    public void OtControllerDetailWindow_SupportsAllSixDeviceClasses_AndExactTier3Dispatch()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_OTC_CAPTURE_DIR");

        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            var session = CreateSession();
            try
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);

                (string Id, ControllerModuleKind Kind, string ExpectedTemplate, bool ExpectedLotoCritical)[] cases =
                [
                    ("TUR-001-PLC-PTCH", ControllerModuleKind.PLC, "pw-ot-controller-service", true),
                    ("MET-001-RTU", ControllerModuleKind.RTU, "pw-ot-controller-service", false),
                    ("SUB-001-IED-POI", ControllerModuleKind.IED, "ec-hv-ied-relay-service", true),
                    ("TUR-001-IO-DRVT", ControllerModuleKind.IO_MODULE, "pw-ot-controller-service", false),
                    ("FNC-001-PIDS-PNL", ControllerModuleKind.PIDS_PACS_PANEL, "pw-ot-controller-service", false),
                    ("GAT-001-PACS-PNL", ControllerModuleKind.PIDS_PACS_PANEL, "pw-ot-controller-service", false),
                    ("SUB-001-IDS-GW", ControllerModuleKind.OT_SECURITY_GATEWAY, "pw-ot-controller-service", false)
                ];

                foreach (var (id, kind, expectedTemplate, expectedCritical) in cases)
                {
                    var win = new OtControllerDetailWindow(session, id);
                    try
                    {
                        var vm = Assert.IsType<OtControllerDetailViewModel>(win.DataContext);
                        Assert.Equal(id, vm.ControllerModuleId);
                        Assert.Equal(kind, vm.Kind);
                        Assert.Equal(expectedCritical, vm.IsControlCritical);

                        var dispatch = vm.BuildDispatchRequest();
                        Assert.Equal(DispatchTargetTier.CONTROLLER_SUBSYSTEM, dispatch.TargetTier);
                        Assert.Equal(id, dispatch.TargetControllerModuleId);
                        Assert.Equal(expectedTemplate, dispatch.TemplateId);

                        var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(
                            win,
                            string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, $"otcdet-{id}-dark.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, $"BL-153 OtControllerDetail Dark ({id})");

                        if (!string.IsNullOrWhiteSpace(captureDir) && id is "SUB-001-IED-POI" or "TUR-001-PLC-PTCH")
                        {
                            win.SelectTab(1);
                            WpfVisualCaptureHelper.CaptureRenderedWindow(win, Path.Combine(captureDir, $"otcdet-{id}-sensors-dark.png"));
                            ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                            win.SelectTab(0);
                            WpfVisualCaptureHelper.CaptureRenderedWindow(win, Path.Combine(captureDir, $"otcdet-{id}-light.png"));
                            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                        }
                    }
                    finally
                    {
                        win.Close();
                    }
                }
            }
            finally
            {
                DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void OtControllerDetailViewModel_SubmitsCanonicalActionBtnCommands()
    {
        WpfTestStaRunner.Run(() =>
        {
            var session = CreateSession();
            try
            {
                var rtuVm = new OtControllerDetailViewModel(session, "MET-001-RTU");
                Assert.Equal("pw-ot-controller-inspect", rtuVm.BuildInspectDispatchRequest().TemplateId);
                Assert.Equal("pw-ot-controller-test", rtuVm.BuildTestDispatchRequest().TemplateId);
                Assert.Equal("pw-ot-controller-service", rtuVm.BuildServiceDispatchRequest().TemplateId);

                rtuVm.SubmitForcePoll();
                Assert.Contains("Force poll", rtuVm.StatusMessage, StringComparison.OrdinalIgnoreCase);
                Assert.True(rtuVm.ForcePollButtonState is ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED);

                rtuVm.SubmitReboot();
                Assert.True(rtuVm.RebootButtonState is ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED);

                var plcVm = new OtControllerDetailViewModel(session, "TUR-001-PLC-PTCH");
                plcVm.SubmitSelfTest();
                Assert.Contains("self-test", plcVm.StatusMessage, StringComparison.OrdinalIgnoreCase);
                Assert.True(plcVm.SelfTestButtonState is ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED);

                var pidsVm = new OtControllerDetailViewModel(session, "FNC-001-PIDS-PNL");
                pidsVm.SubmitPidsBypass(true);
                Assert.Contains("bypass", pidsVm.StatusMessage, StringComparison.OrdinalIgnoreCase);

                var idsVm = new OtControllerDetailViewModel(session, "SUB-001-IDS-GW");
                idsVm.SubmitOtIdsIsolation(true);
                Assert.Contains("isolation", idsVm.StatusMessage, StringComparison.OrdinalIgnoreCase);

                // Verify OtControllersWindow overview renders cleanly in both themes without status clutter.
                string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_OTC_CAPTURE_DIR");
                if (!string.IsNullOrWhiteSpace(captureDir))
                {
                    bool prevSuspended = DialogSizeMemory.IsSuspended;
                    DialogSizeMemory.IsSuspended = true;
                    try
                    {
                        ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                        var ovWin = new OtControllersWindow(session);
                        try
                        {
                            var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(ovWin, Path.Combine(captureDir, "otctrl-overview-dark.png"));
                            WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, "BL-153 OtControllers Overview Dark");
                            ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                            WpfVisualCaptureHelper.CaptureRenderedWindow(ovWin, Path.Combine(captureDir, "otctrl-overview-light.png"));
                        }
                        finally
                        {
                            ovWin.Close();
                        }
                    }
                    finally
                    {
                        DialogSizeMemory.IsSuspended = prevSuspended;
                    }
                }

                // Verify OtControllersViewModel also emits exact Tier-3 dispatch requests.
                using var dirVm = new OtControllersViewModel(session);
                var iedRow = dirVm.Controllers.First(c => c.ControllerModuleId == "SUB-001-IED-POI");
                var iedDispatch = dirVm.BuildDispatchRequest(iedRow);
                Assert.Equal(DispatchTargetTier.CONTROLLER_SUBSYSTEM, iedDispatch.TargetTier);
                Assert.Equal("SUB-001-IED-POI", iedDispatch.TargetControllerModuleId);
                Assert.Equal("ec-hv-ied-relay-service", iedDispatch.TemplateId);
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void OtControllerDetailViewModel_DisablesSiblingControlsDuringReboot_AndClearsFlashes()
    {
        WpfTestStaRunner.Run(() =>
        {
            var session = CreateSession();
            try
            {
                var plcVm = new OtControllerDetailViewModel(session, "TUR-001-PLC-PTCH");
                Assert.True(plcVm.CanIssueLiveCommand);
                Assert.Null(plcVm.LiveCommandDisabledToolTip);

                // 1. Trigger self-test and advance one tick so it enters the 2.35s CONFIRMED_COMPLETE outline flash.
                plcVm.SubmitSelfTest();
                Assert.True(plcVm.SelfTestButtonState is ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED);
                var snapAfterDiag = session.StepOnceAsync().GetAwaiter().GetResult();
                plcVm.RefreshFromSnapshot(snapAfterDiag);
                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_COMPLETE, plcVm.SelfTestButtonState);

                // 2. Start watchdog reboot while self-test is still flashing.
                plcVm.SubmitReboot();
                Assert.True(plcVm.RebootButtonState is ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED);
                Assert.True(plcVm.IsRebootPendingOrActive);
                Assert.False(plcVm.CanIssueLiveCommand);
                Assert.False(string.IsNullOrWhiteSpace(plcVm.LiveCommandDisabledToolTip));
                Assert.Equal(ActionButtonLifecycleState.IDLE, plcVm.SelfTestButtonState);

                // 3. Programmatic Self-Test calls while rebooting must be ignored.
                string statusBefore = plcVm.StatusMessage;
                plcVm.SubmitSelfTest();
                Assert.Equal(statusBefore, plcVm.StatusMessage);
                Assert.Equal(ActionButtonLifecycleState.IDLE, plcVm.SelfTestButtonState);
                Assert.DoesNotContain(
                    session.ActionButtons.GetActiveEntries(),
                    e => e.CommandType == CommandType.RUN_CONTROLLER_DIAGNOSTIC);

                // 4. Advance past reboot completion; controls re-enable cleanly and Self-Test stays IDLE.
                session.ActionButtons.ClearCompletedOneShots();
                var snapAfterReboot = session.StepOnceAsync().GetAwaiter().GetResult();
                session.ActionButtons.ClearCompletedOneShots();
                plcVm.RefreshFromSnapshot(snapAfterReboot);
                Assert.False(plcVm.IsRebootPendingOrActive);
                Assert.True(plcVm.CanIssueLiveCommand);
                Assert.Null(plcVm.LiveCommandDisabledToolTip);
                Assert.Equal(ActionButtonLifecycleState.IDLE, plcVm.SelfTestButtonState);
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void DebugControlsViewModel_PopulatesControllerOptions_AndSubmitsDebugControllerCommand()
    {
        WpfTestStaRunner.Run(() =>
        {
            var session = CreateSession();
            try
            {
                using var mainVm = new ScadaMainViewModel(session);
                using var dbgVm = new DebugControlsViewModel(session, mainVm);
                Assert.NotEmpty(dbgVm.ControllerOptions);
                Assert.Contains(dbgVm.ControllerOptions, c => c.ControllerModuleId == "MET-001-RTU");
                Assert.Contains(dbgVm.ControllerOptions, c => c.ControllerModuleId == "SUB-001-IED-POI");
                Assert.Contains(dbgVm.ControllerOptions, c => c.ControllerModuleId == "TUR-001-IO-DRVT");

                dbgVm.SelectedController = dbgVm.ControllerOptions.First(c => c.ControllerModuleId == "MET-001-RTU");
                dbgVm.InjectControllerActionCommand.Execute("BUFFER_STALL");
                Assert.Contains("MET-001-RTU", dbgVm.StatusMessage, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("BUFFER_STALL", dbgVm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
