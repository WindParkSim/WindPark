using System.IO;
using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class CrewExperienceUiTests
{
    private static SessionCapturePaths CreateCapturePaths()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_UI_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(captureDir))
        {
            Directory.CreateDirectory(captureDir);
        }

        return new SessionCapturePaths(captureDir);
    }

    private readonly record struct SessionCapturePaths(string? CaptureDir)
    {
        public string? Out(string fileName) =>
            string.IsNullOrWhiteSpace(CaptureDir) ? null : Path.Combine(CaptureDir, fileName);
    }

    private static SimulationSessionHost CreateSession(
        string mapId = "california-coastal-basin",
        ulong seed = 110901UL,
        bool withOpenPosting = false,
        bool withTrainingBay = false,
        double? cashOverride = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        if (withOpenPosting)
        {
            world = world with
            {
                WorkEmergency = world.WorkEmergency with
                {
                    OpenPositionPostings =
                    [
                        new OpenPositionPosting(
                            PostingId: "POS-PLT-03-10",
                            TargetTier: CrewExperienceTier.WIND_TECH_2,
                            ReservedUnitCode: "PLT-03",
                            PostedTick: 0,
                            ArrivalTick: 12 * 1440 + 4 * 60,
                            EscrowedOnboardingUsd: CrewExperiencePolicy.ComputeScaledOnboardingUsd(CrewExperienceTier.WIND_TECH_2, bundle.Map.EconomyProfile.CrewHiringCostMultiplier),
                            HourlyPayrollUsd: CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(CrewExperienceTier.WIND_TECH_2, bundle.Map.EconomyProfile.CrewPayrollMultiplier))
                    ]
                }
            };
        }

        if (withTrainingBay)
        {
            world = world with
            {
                PlantBessGrid = world.PlantBessGrid with
                {
                    InstalledPlantUpgrades = world.PlantBessGrid.SafeInstalledPlantUpgrades
                        .Append(CrewExperiencePolicy.TrainingCenterUpgradeId)
                        .ToList()
                }
            };
        }

        if (cashOverride.HasValue)
        {
            world = world with
            {
                PlantBessGrid = world.PlantBessGrid with { CashBalanceUsd = cashOverride.Value }
            };
        }

        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, mapId: bundle.Map.MapId);
    }

    [Fact]
    public async Task CrewResourceStatus_AndDetailViewModel_ProjectTitlesPayrollReadinessAndOpenPostings()
    {
        await using var session = CreateSession("california-coastal-basin", withOpenPosting: true);
        var snap = session.CurrentSnapshot;

        var statusVm = new CrewResourceStatusViewModel(snap, session);
        Assert.Equal(2, statusVm.PlantCrews.Count);
        Assert.Equal("Wind Technician II", statusVm.PlantCrews[1].JobTitleDisplay);
        Assert.Equal("Sr. Wind Technician", statusVm.PlantCrews[0].JobTitleDisplay);
        Assert.Equal("Max Grade", statusVm.PlantCrews[0].ReadinessDisplay);
        Assert.Equal("Early in Grade", statusVm.PlantCrews[1].ReadinessDisplay);
        Assert.DoesNotContain("XP", statusVm.PlantCrews[0].ReadinessDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(statusVm.PlantCrews[0].ReadinessToolTip));
        Assert.DoesNotContain("XP", statusVm.PlantCrews[0].ReadinessToolTip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Sr. Wind Technician", statusVm.PlantCrews[0].ReadinessToolTip, StringComparison.Ordinal);
        Assert.Contains("Wind Technician III", statusVm.PlantCrews[1].ReadinessToolTip, StringComparison.Ordinal);
        Assert.Contains("/hr", statusVm.PlantCrews[0].HourlyPayrollDisplay);
        Assert.Single(statusVm.OpenPositions);
        Assert.Equal("PLT-03", statusVm.OpenPositions[0].ReservedUnitCode);
        Assert.Equal(Visibility.Visible, statusVm.OpenPositionsVisibility);
        Assert.Contains(statusVm.ExternalContractors, static c => c.UnitCode == "EXT-04");
        Assert.Equal("Post Open Position...", statusVm.HireButtonLabel);
        Assert.True(statusVm.CanOpenPostPositionDialog);

        // Optimistic pending posting appears immediately in the Open Positions strip.
        statusVm.MarkPositionPosted(CrewExperienceTier.WIND_TECH_1, 20_000.0, 105.0, "3-5 days", snap);
        Assert.Equal(2, statusVm.OpenPositions.Count);
        Assert.Contains(statusVm.OpenPositions, static p => p.ReservedUnitCode == "PLT-04" && !p.CanCancelPosting);

        var detailVm = new CrewDetailViewModel(session, statusVm.PlantCrews[0].CrewId);
        Assert.Equal("Sr. Wind Technician", detailVm.JobTitleDisplay);
        Assert.Equal("Max Grade", detailVm.ReadinessDisplay);
        Assert.False(string.IsNullOrWhiteSpace(detailVm.ReadinessToolTip));
        Assert.DoesNotContain("XP", detailVm.ReadinessToolTip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<= 10%", detailVm.StaminaRuleDisplay);
        Assert.Contains("/hr", detailVm.HourlyPayrollDisplay);
    }

    [Fact]
    public async Task DispatchOrderViewModel_MovesExt04ToContractorTeam_WithJobMatchingAndLockouts()
    {
        await using var session = CreateSession("california-coastal-basin");
        var vm = new DispatchOrderViewModel(session);
        vm.SelectedLocation = vm.AvailableLocations.Single(static l => l.LocationId == "TUR-001");

        // 1. PLANT_WORKFORCE defaults to Auto Assigned, shows only PLT-XX crews, and NEVER EXT-04.
        vm.SelectResponderGroupCommand.Execute("PLANT_WORKFORCE");
        Assert.NotNull(vm.SelectedCrewAssignee);
        Assert.True(vm.SelectedCrewAssignee!.IsAutoAssigned);
        var plantLabels = vm.AvailableCrewAssignees.Select(static c => c.DisplayLabel).ToList();
        Assert.Contains(plantLabels, static l => l.Contains("PLT-01", StringComparison.Ordinal) && l.Contains("Sr. Tech", StringComparison.Ordinal));
        Assert.Contains(plantLabels, static l => l.Contains("PLT-02", StringComparison.Ordinal) && l.Contains("Tech II", StringComparison.Ordinal));
        Assert.DoesNotContain(vm.AvailableCrewAssignees, static c => CrewExperiencePolicy.IsContractWindTech(c.CrewId));

        // 2. EXTERNAL_CONTRACTOR omits Auto Assigned and auto-selects the best-fit contractor role for the job.
        vm.SelectedTemplate = vm.AvailableTemplates.First(static t => t.TemplateId == "pw-nacelle-inspection");
        vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        Assert.Equal(Visibility.Visible, vm.AssigneePickerVisibility);
        Assert.Equal(Visibility.Collapsed, vm.AssigneeReadOnlyVisibility);
        Assert.DoesNotContain(vm.AvailableCrewAssignees, static c => c.IsAutoAssigned);
        var ext04Choice = Assert.Single(vm.AvailableCrewAssignees, static c => CrewExperiencePolicy.IsContractWindTech(c.CrewId));
        Assert.Contains("EXT-04", ext04Choice.DisplayLabel);
        Assert.Equal(CrewExperiencePolicy.ContractWindTechCrewId, vm.SelectedCrewAssignee?.CrewId);
        Assert.Equal("pw-nacelle-inspection", vm.SelectedTemplate?.TemplateId);

        // Picking an ec-* crane job while in Contractor auto-switches Assignee to EXT-01.
        vm.SelectedTemplate = vm.AvailableTemplates.First(static t => t.TemplateId == "ec-blade-drone-inspect");
        Assert.Equal("contractor-crane-1", vm.SelectedCrewAssignee?.CrewId);

        // Explicit contractor selection filters & locks out non-matching templates.
        vm.SelectedCrewAssignee = ext04Choice;
        Assert.Contains(vm.AvailableTemplates, static t => t.TemplateId == "pw-nacelle-inspection");
        Assert.DoesNotContain(vm.AvailableTemplates, static t => t.TemplateId == "ec-major-drivetrain-overhaul");
        Assert.DoesNotContain(vm.AvailableTemplates, static t => t.TemplateId == "pw-security-sentry");
        Assert.DoesNotContain(vm.AvailableTemplates, static t => t.TemplateId == "pw-emergency-safety-inspection");
        Assert.DoesNotContain(vm.AvailableTemplates, static t => t.TemplateId == "pw-gearbox-bearing-overhaul");
        Assert.DoesNotContain(vm.AvailableTemplates, static t => t.TemplateId == "pw-nws-weather-forecast-briefing");

        vm.SelectedTemplate = vm.AvailableTemplates.First(static t => t.TemplateId == "pw-nacelle-inspection");
        var ext04Cmd = vm.BuildDispatchCommand();
        Assert.NotNull(ext04Cmd);
        Assert.Equal(CrewExperiencePolicy.ContractWindTechCrewId, ext04Cmd!.Payload["requestedCrewId"]);
        Assert.Equal(nameof(DispatchResponderGroup.EXTERNAL_CONTRACTOR), ext04Cmd.Payload["responderGroup"]);
        Assert.Equal(nameof(DispatchResourceType.EXTERNAL_CONTRACTOR), ext04Cmd.Payload["resourceType"]);
        Assert.Contains("EXT-04 Contract Tech", vm.MetricCostSubline, StringComparison.Ordinal);

        Assert.DoesNotContain("ROUTINE", vm.PreviewDescription, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INTERMEDIATE", vm.PreviewDescription, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COMPLEX", vm.PreviewDescription, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mismatch", vm.PreviewCrewAssignmentLine, StringComparison.OrdinalIgnoreCase);

        // 3. Selecting EXT-01 locks out pw-* jobs and HV/Civil ec-* jobs.
        var ext01Choice = vm.AvailableCrewAssignees.FirstOrDefault(static c => c.CrewId == "contractor-crane-1");
        Assert.NotNull(ext01Choice);
        vm.SelectedCrewAssignee = ext01Choice;
        Assert.NotEmpty(vm.AvailableTemplates);
        Assert.All(vm.AvailableTemplates, static t => Assert.Equal(DispatchResourceType.EXTERNAL_CONTRACTOR, t.ResourceType));
        Assert.DoesNotContain(vm.AvailableTemplates, static t => t.TemplateId == "pw-nacelle-inspection");
        Assert.DoesNotContain(vm.AvailableTemplates, static t => t.TemplateId == "ec-hv-electrical-contractor");
        Assert.DoesNotContain(vm.AvailableTemplates, static t => t.TemplateId == "ec-civil-culvert-earthworks");

        // 4. SUB-001 with ec-hv-electrical-contractor auto-selects EXT-02.
        vm.SelectedLocation = vm.AvailableLocations.Single(static l => l.LocationId == "SUB-001");
        vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        vm.SelectedTemplate = vm.AvailableTemplates.First(static t => t.TemplateId == "ec-hv-electrical-contractor");
        Assert.Equal("contractor-hv-1", vm.SelectedCrewAssignee?.CrewId);

        // 5. ROD-001 (LOC scope) with ec-civil-culvert-earthworks auto-selects EXT-03.
        vm.SelectedProjectScope = vm.ProjectScopeChoices.Single(static c => c.ProjectKey == "LOC");
        vm.SelectedLocation = vm.AvailableLocations.Single(static l => l.LocationId == "ROD-001");
        vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        vm.SelectedTemplate = vm.AvailableTemplates.First(static t => t.TemplateId == "ec-civil-culvert-earthworks");
        Assert.Equal("contractor-civil-1", vm.SelectedCrewAssignee?.CrewId);

        // 6. SENSR scope enables Contractor with EXT-04 and EXT-05 (EXT-04 auto-selected as wind tech default).
        vm.SelectedProjectScope = vm.ProjectScopeChoices.Single(static c => c.ProjectKey == "SENSR");
        Assert.True(vm.CanSelectContractor);
        vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        Assert.Contains(vm.AvailableCrewAssignees, static c => c.CrewId == CrewExperiencePolicy.ContractWindTechCrewId);
        Assert.Contains(vm.AvailableCrewAssignees, static c => c.CrewId == "contractor-security-1");
        Assert.Equal(2, vm.AvailableCrewAssignees.Count);
        Assert.Equal(CrewExperiencePolicy.ContractWindTechCrewId, vm.SelectedCrewAssignee?.CrewId);
    }

    [Fact]
    public void PostOpenPositionDialog_EnforcesTier0CapAndEscrow_AndCapturesDualThemeScreenshots()
    {
        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);

            // 1. Nevada Tier 0 blocks posting.
            var nvSession = CreateSession("nevada-mojave-desert");
            try
            {
                var nvVm = new PostOpenPositionViewModel(nvSession);
                Assert.False(nvVm.CanProceed);
                Assert.Contains("Substation Tier 1", nvVm.NoticeText);
            }
            finally { nvSession.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

            // 2. Low cash blocks posting.
            var brokeSession = CreateSession("texas-high-plains", cashOverride: 5_000.0);
            try
            {
                var brokeVm = new PostOpenPositionViewModel(brokeSession);
                Assert.False(brokeVm.CanProceed);
                Assert.Contains("Insufficient funds", brokeVm.NoticeText);
            }
            finally { brokeSession.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

            // 3. Training Bay adjusts lead time -15% (3*0.85=2.55 -> 2.5, 5*0.85=4.25 -> 4.2 under banker's rounding).
            var trnSession = CreateSession("texas-high-plains", withTrainingBay: true);
            try
            {
                var trnVm = new PostOpenPositionViewModel(trnSession);
                Assert.True(trnVm.CanProceed);
                Assert.Equal(Visibility.Visible, trnVm.TrainingBayVisibility);
                Assert.Contains("2.5-4.2", trnVm.TierOptions[0].LeadTimeDisplay);
            }
            finally { trnSession.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

            // 4. Optional dual-theme 96-DPI captures for visual inspection (set WINDPARK_UI_CAPTURE_DIR to emit PNGs).
            var captures = CreateCapturePaths();
            var caSession = CreateSession("california-coastal-basin", withOpenPosting: true, withTrainingBay: true);
            try
            {
                foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.WinCcLight })
                {
                    string suffix = mode == UiThemeMode.GraphiteDark ? "dark" : "light";
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);

                    var postDlg = new PostOpenPositionDialog(caSession);
                    var postRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(postDlg, captures.Out($"post-open-position-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(postRtb, "PostOpenPositionDialog");
                    postDlg.Close();

                    var statusWin = new CrewResourceStatusWindow(caSession);
                    var statusVm = (CrewResourceStatusViewModel)statusWin.DataContext;
                    statusVm.SelectedTabIndex = 0;
                    var statusRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(statusWin, captures.Out($"crew-status-plant-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(statusRtb, "CrewResourceStatusWindow");
                    statusWin.Close();

                    var statusContractors = new CrewResourceStatusWindow(caSession);
                    ((CrewResourceStatusViewModel)statusContractors.DataContext).SelectedTabIndex = 1;
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(statusContractors, captures.Out($"crew-status-contractors-{suffix}.png"));
                    statusContractors.Close();

                    var statusEmergency = new CrewResourceStatusWindow(caSession);
                    ((CrewResourceStatusViewModel)statusEmergency.DataContext).SelectedTabIndex = 2;
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(statusEmergency, captures.Out($"crew-status-emergency-{suffix}.png"));
                    statusEmergency.Close();

                    var detailWin = new CrewDetailWindow(caSession, "plant-crew-alpha");
                    var detailRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(detailWin, captures.Out($"crew-detail-plt01-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(detailRtb, "CrewDetailWindow");
                    detailWin.Close();

                    var detailWin2 = new CrewDetailWindow(caSession, "plant-crew-2");
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(detailWin2, captures.Out($"crew-detail-plt02-{suffix}.png"));
                    detailWin2.Close();

                    var dispatchWin = new DispatchOrderWindow(caSession);
                    var dispVm = (DispatchOrderViewModel)dispatchWin.DataContext;
                    dispVm.SelectedLocation = dispVm.AvailableLocations.Single(static l => l.LocationId == "TUR-001");
                    dispVm.SelectedTemplate = dispVm.AvailableTemplates.First(static t => t.TemplateId == "pw-nacelle-inspection");
                    dispVm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
                    var dispRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(dispatchWin, captures.Out($"dispatch-order-ext04-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(dispRtb, "DispatchOrderWindow");
                    dispatchWin.Close();
                }
            }
            finally { caSession.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
        });
    }
}
