using System.IO;
using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class ContractsAndFinancialUiTests
{
    private static SimulationSessionHost CreateSession(
        string mapId = "texas-high-plains",
        bool withGrantsManager = false,
        bool withActiveContracts = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        if (withGrantsManager)
        {
            world = world with
            {
                PlantBessGrid = world.PlantBessGrid with
                {
                    InstalledPlantUpgrades = world.PlantBessGrid.SafeInstalledPlantUpgrades
                        .Concat(["HQ_GRANTS_MANAGER"])
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList()
                }
            };
        }

        if (withActiveContracts)
        {
            world = world with
            {
                PlantBessGrid = world.PlantBessGrid with
                {
                    ContractsState = new ContractsState(
                        ActiveSlots:
                        [
                            new ActiveContractSlotState(
                                ContractId: "GOV_OSHA_SAFETY_30D",
                                TargetTier: 1,
                                EnrolledDay: 1,
                                ProgressValue: 12,
                                TargetValue: 30,
                                StreakDaysCompleted: 12,
                                StatusDetail: "12/30 clean days"),
                            new ActiveContractSlotState(
                                ContractId: "GOV_EPA_ACOUSTIC_30D",
                                TargetTier: 1,
                                EnrolledDay: 1,
                                ProgressValue: 9,
                                TargetValue: 30,
                                StreakDaysCompleted: 9,
                                StatusDetail: "9/30d | Peak 92.4 dB(A) (TUR-002)"),
                            new ActiveContractSlotState(
                                ContractId: "MUN_CLEAN_ENERGY_DELIVERY",
                                TargetTier: 1,
                                EnrolledDay: 1,
                                ProgressValue: 412,
                                TargetValue: 1000,
                                CumulativeExportedMwh: 412,
                                StatusDetail: "412.0 / 1,000 MWh")
                        ],
                        FleetPeakAcousticDba: 92.4,
                        FleetPeakAcousticUnitId: "TUR-002")
                }
            };
        }

        var orch = new SimulationOrchestrator(10801UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, mapId: bundle.Map.MapId);
    }

    [Fact]
    public void ContractsViewModel_HidesGrantsManagerHintsBeforeBuild_AndShows10PctBonusAfter()
    {
        WpfTestStaRunner.Run(() =>
        {
            var sessionWithout = CreateSession(withGrantsManager: false, withActiveContracts: true);
            try
            {
                var vmWithout = new ContractsViewModel(sessionWithout);
                Assert.Equal("3/3 Active Slots", vmWithout.SlotCountSummary);
                Assert.DoesNotContain(vmWithout.GovernmentRows, r => r.PayoutDisplay.Contains("+10%"));
                Assert.DoesNotContain(vmWithout.ActiveSlots, r => r.PayoutDisplay.Contains("+10%"));
                Assert.DoesNotContain("Grants Manager", vmWithout.HeaderSubline, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Grants Manager", vmWithout.StatusText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Grants Manager", vmWithout.SelectedDescription, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Grants Manager", vmWithout.SelectedAvailabilityNote, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                sessionWithout.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            var sessionWith = CreateSession(withGrantsManager: true, withActiveContracts: true);
            try
            {
                var vmWith = new ContractsViewModel(sessionWith);
                Assert.All(vmWith.GovernmentRows, r => Assert.Contains("+10%", r.PayoutDisplay));
                Assert.All(vmWith.MunicipalRows, r => Assert.DoesNotContain("+10%", r.PayoutDisplay));
                Assert.All(vmWith.FinancialRows, r => Assert.DoesNotContain("+10%", r.PayoutDisplay));
            }
            finally
            {
                sessionWith.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void ContractsAndFinancialReportWindows_RenderCleanlyInDarkAndLightThemes()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_UI_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(captureDir))
        {
            Directory.CreateDirectory(captureDir);
        }

        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            var session = CreateSession("texas-high-plains", withGrantsManager: false, withActiveContracts: true);
            try
            {
                foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.WinCcLight })
                {
                    string suffix = mode == UiThemeMode.GraphiteDark ? "dark" : "light";
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);

                    var contWin = new ContractsWindow(session);
                    var contRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(contWin, Out($"contracts-window-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(contRtb, "ContractsWindow");
                    contWin.Close();

                    var finWin = new FinancialReportWindow(session, openFinancialDashboard: static () => { }, openContracts: static () => { });
                    var finRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(finWin, Out($"financial-report-{suffix}.png"));
                    if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(finRtb, "FinancialReportWindow");
                    finWin.Close();
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
