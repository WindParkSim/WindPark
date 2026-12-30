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
        Assert.Equal("Mastered", statusVm.PlantCrews[0].ReadinessDisplay);
        Assert.Equal("Developing", statusVm.PlantCrews[1].ReadinessDisplay);
        Assert.DoesNotContain("XP", statusVm.PlantCrews[0].ReadinessDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/hr", statusVm.PlantCrews[0].HourlyPayrollDisplay);
        Assert.Single(statusVm.OpenPositions);
        Assert.Equal("PLT-03", statusVm.OpenPositions[0].ReservedUnitCode);
        Assert.Equal(Visibility.Visible, statusVm.OpenPositionsVisibility);
        Assert.Contains(statusVm.ExternalContractors, static c => c.UnitCode == "EXT-04");
        Assert.Equal("Post Open Position...", statusVm.HireButtonLabel);
        Assert.True(statusVm.CanOpenPostPositionDialog);

        var detailVm = new CrewDetailViewModel(session, statusVm.PlantCrews[0].CrewId);
        Assert.Equal("Sr. Wind Technician", detailVm.JobTitleDisplay);
        Assert.Equal("Mastered", detailVm.ReadinessDisplay);
        Assert.Contains("<= 10%", detailVm.StaminaRuleDisplay);
        Assert.Contains("/hr", detailVm.HourlyPayrollDisplay);
    }

    [Fact]
    public async Task DispatchOrderViewModel_ShowsJobTitlesAndExt04_WithZeroComplexityHints()
    {
        await using var session = CreateSession("california-coastal-basin");
        var vm = new DispatchOrderViewModel(session);

        var assigneeLabels = vm.AvailableCrewAssignees.Select(static c => c.DisplayLabel).ToList();
        Assert.Contains(assigneeLabels, static l => l.Contains("PLT-01", StringComparison.Ordinal) && l.Contains("Sr. Tech", StringComparison.Ordinal));
        Assert.Contains(assigneeLabels, static l => l.Contains("PLT-02", StringComparison.Ordinal) && l.Contains("Tech II", StringComparison.Ordinal));
        var ext04Choice = Assert.Single(vm.AvailableCrewAssignees, static c => CrewExperiencePolicy.IsContractWindTech(c.CrewId));
        Assert.Contains("EXT-04", ext04Choice.DisplayLabel);

        // Selecting EXT-04 updates preview cost to contractor rate (2.25x, $1,250 min * contractorDispatchMultiplier).
        vm.SelectedCrewAssignee = ext04Choice;
        Assert.NotNull(vm.SelectedTemplate);
        Assert.DoesNotContain("ROUTINE", vm.PreviewDescription, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INTERMEDIATE", vm.PreviewDescription, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COMPLEX", vm.PreviewDescription, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mismatch", vm.PreviewCrewAssignmentLine, StringComparison.OrdinalIgnoreCase);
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
                    var statusRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(statusWin, captures.Out($"crew-status-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(statusRtb, "CrewResourceStatusWindow");
                    statusWin.Close();

                    var detailWin = new CrewDetailWindow(caSession, "plant-crew-alpha");
                    var detailRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(detailWin, captures.Out($"crew-detail-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(detailRtb, "CrewDetailWindow");
                    detailWin.Close();

                    var dispatchWin = new DispatchOrderWindow(caSession);
                    var dispRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(dispatchWin, captures.Out($"dispatch-order-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(dispRtb, "DispatchOrderWindow");
                    dispatchWin.Close();
                }
            }
            finally { caSession.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
        });
    }
}
