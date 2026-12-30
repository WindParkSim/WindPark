using System.IO;
using System.Windows;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class CrewStatusRedesignTests
{
    private static SimulationSessionHost CreateSession(string mapId = "texas-high-plains", ulong seed = 87901UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var initial = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, initial, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, mapId: bundle.Map.MapId);
    }

    [Fact]
    public async Task CrewResourceStatusViewModel_VariantAKpis_AvailableOnlyFilter_ClickableWoTag_AndNoUnlimitedCapacity()
    {
        await using var session = CreateSession();
        var baseSnap = session.CurrentSnapshot;

        var customRoster = DispatchCatalog.CreateInitialCrewRoster().ToList();
        customRoster[0] = customRoster[0] with
        {
            Status = CrewOperationalStatus.WORKING,
            AssignedWorkOrderId = "MNT-GEAR-TUR-001-001",
            CurrentTaskSummary = "MNT-GEAR-TUR-001-001 • Gearbox Oil Service"
        };
        customRoster.Insert(1, new CrewUnitState(
            CrewId: "plant-crew-2",
            DisplayName: "Plant Field Crew Bravo",
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            EmergencyAgency: EmergencyAgencyType.NONE,
            EmergencyRole: EmergencyUnitRole.NONE,
            HomeStation: "On-Site Maintenance Bay (Admin HQ)",
            BaseEtaMin: 10,
            IsRemoteMutualAid: false,
            WeatherWindLimitMps: 24.0,
            Status: CrewOperationalStatus.NOMINAL,
            FatiguePct: 42.0,
            UnitCode: "PLT-02",
            CustomName: "Torque Wizards"));

        var activeWo = new WorkOrderRecord(
            WorkOrderId: "MNT-GEAR-TUR-001-001",
            TargetEntityId: "TUR-001",
            TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.IN_PROGRESS,
            RequiresLoto: true,
            RemainingWorkTicks: 60,
            EstimatedCostUsd: 1850.0,
            AssignedCrewId: "plant-crew-alpha",
            DisplayTitle: "Gearbox Oil Service");

        var snap = baseSnap with
        {
            WorkEmergency = baseSnap.WorkEmergency with
            {
                CrewRoster = customRoster,
                WorkOrders = [activeWo]
            }
        };

        var vm = new CrewResourceStatusViewModel(snap, session);

        // Variant A KPIs & locked ID prefixes
        Assert.Equal("1 / 2 READY", vm.PlantReadyHeroDisplay);
        Assert.Equal("$0", vm.FinesTotalDisplay);
        Assert.Equal(2, vm.FilteredPlantCrews.Count);
        Assert.Equal("PLT-01", vm.FilteredPlantCrews[0].UnitCode);
        Assert.Equal("PLT-02", vm.FilteredPlantCrews[1].UnitCode);
        Assert.Equal("Torque Wizards", vm.FilteredPlantCrews[1].DisplayName);

        // Single-click WO tag visibility & clean stripped text
        Assert.Equal("MNT-GEAR-TUR-001-001", vm.FilteredPlantCrews[0].ActiveWorkOrderId);
        Assert.Equal(Visibility.Visible, vm.FilteredPlantCrews[0].ActiveWorkOrderVisibility);
        Assert.Equal(Visibility.Collapsed, vm.FilteredPlantCrews[1].ActiveWorkOrderVisibility);

        // Available Only filter hides WORKING crew
        vm.PlantAvailableOnly = true;
        var available = Assert.Single(vm.FilteredPlantCrews);
        Assert.Equal("PLT-02", available.UnitCode);
        Assert.Equal("Showing 1 / 2", vm.PlantShowingText);

        // Regional Mutual Aid omits "Capacity: UNLIMITED"
        var ma = Assert.Single(vm.RemoteMutualAidUnits);
        Assert.Equal("MA-01", ma.UnitCode);
        Assert.DoesNotContain("UNLIMITED", ma.StationAndEtaDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UNLIMITED", vm.MutualAidMetrics, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CrewDetailViewModel_PlantCrewRename_ActiveWoJump_FinancialSpend_AndNonPlantRenameLock()
    {
        await using var session = CreateSession();

        // 1. Plant crew supports rename with locked PLT-01 prefix
        var plantVm = new CrewDetailViewModel(session, "plant-crew-alpha");
        Assert.Equal("CREW PLT-01 // ", plantVm.HeaderPrefix);
        Assert.Equal(Visibility.Visible, plantVm.RenameButtonVisibility);
        Assert.Equal(Visibility.Visible, plantVm.OrderRestButtonVisibility);

        plantVm.BeginRename();
        Assert.True(plantVm.IsEditingCustomName);
        plantVm.CustomNameDraft = "Night Shift Owls";
        Assert.True(plantVm.SaveRename());
        Assert.False(plantVm.IsEditingCustomName);
        Assert.Equal("Night Shift Owls", plantVm.CustomNameDisplay);
        Assert.Equal("CREW PLT-01 // ", plantVm.HeaderPrefix);
        Assert.Contains("Shift Payroll ($145/hr)", plantVm.SpendBreakdownDisplay);

        // Confirm pending rename displays immediately and reconciles on confirming snapshot
        var renamedRoster = DispatchCatalog.CreateInitialCrewRoster()
            .Select(c => c.CrewId == "plant-crew-alpha" ? c with { CustomName = "Night Shift Owls" } : c)
            .ToList();
        plantVm.ApplySnapshot(session.CurrentSnapshot with
        {
            Tick = session.CurrentSnapshot.Tick + 1,
            WorkEmergency = session.CurrentSnapshot.WorkEmergency with { CrewRoster = renamedRoster }
        });
        Assert.Equal("Night Shift Owls", plantVm.CustomNameDisplay);

        // 2. External contractor & 911 unit hide Rename and Rest buttons and keep locked prefixes
        var contractorVm = new CrewDetailViewModel(session, "contractor-crane-1");
        Assert.Equal("CONTRACTOR EXT-01 // ", contractorVm.HeaderPrefix);
        Assert.Equal(Visibility.Collapsed, contractorVm.RenameButtonVisibility);
        Assert.Equal(Visibility.Collapsed, contractorVm.OrderRestButtonVisibility);

        var policeVm = new CrewDetailViewModel(session, "pol-squad-1");
        Assert.Equal("EMERGENCY PD-01 // ", policeVm.HeaderPrefix);
        Assert.Equal(Visibility.Collapsed, policeVm.RenameButtonVisibility);
        Assert.Equal(Visibility.Collapsed, policeVm.StaminaBlockVisibility);

        var maVm = new CrewDetailViewModel(session, "remote-ems-pool");
        Assert.Equal("MUTUAL AID MA-01 // ", maVm.HeaderPrefix);
        Assert.Equal(Visibility.Collapsed, maVm.RenameButtonVisibility);
        Assert.DoesNotContain("UNLIMITED", maVm.HeaderSubtitle, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CrewStatusHelpGuide_AndWalkthroughCatalog_FollowCopyAndTargetInvariants()
    {
        string repoRoot = FindRepoRoot();
        string guidePath = Path.Combine(repoRoot, "docs", "help", "crew-status-report-guide.html");
        Assert.True(File.Exists(guidePath), $"Expected offline guide at {guidePath}");

        string html = File.ReadAllText(guidePath);
        Assert.DoesNotContain("\u2014", html); // Zero em-dashes
        Assert.DoesNotContain("Chaos Engine", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Capacity: UNLIMITED", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Available Only", html);
        Assert.Contains("Fines Total", html);
        Assert.Contains("PLT-01", html);

        var crewTour = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.CrewStatusSurfaceId);
        Assert.NotNull(crewTour);
        Assert.Contains(crewTour!.Steps, s => s.TargetElementName == "WP_CREW_HEADER_CARD");
        Assert.Contains(crewTour.Steps, s => s.TargetElementName == "WP_CREW_HIRE_BTN");
        Assert.All(crewTour.Steps, s => Assert.DoesNotContain("\u2014", s.Body));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate WindPark.sln.");
    }
}
