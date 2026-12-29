using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Verifies key ui-style-guide invariants across WindPark's ViewModels:
/// 1) Uniform Teal selection for all choices (including Pause), Red solely for 911 / USCG,
/// 2) Command-to-confirmation Executing -> Selected visual-state lifecycle,
/// 3) Two-button ENABLE/DISABLE controls for delayed operational toggles,
/// 4) Exception-only outer card borders (neutral dark slate when nominal).
/// </summary>
[Collection("WpfUi")]
public sealed class UiStyleGuideVisualStateTests
{
    private static SimulationSessionHost CreateSession(string mapId, ulong seed)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
    }

    [Fact]
    public async Task SpeedPause_AndBessModes_FollowUnifiedTealSelectionAndExecutionLifecycle()
    {
        await using var session = CreateSession("nebraska-great-plains", 960101UL);
        using var vm = new ScadaMainViewModel(session);

        // Initial 1X speed selected; Pause uses the exact same CONFIRMED_SELECTED visual state & Steel Blue border when active
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.Speed1xActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.SpeedPauseActionState);

        vm.SetSpeedCommand.Execute("0");
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.SpeedPauseActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.Speed1xActionState);
        Assert.Equal(ScadaThemeManager.CurrentPalette.AccentSteel.Color, ((SolidColorBrush)vm.SpeedPauseBorderBrush).Color);

        // BESS mode switches from CONFIRMED_SELECTED -> EXECUTING immediately on click
        vm.SetBessModeCommand.Execute("CHARGE_ARBITRAGE");
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.BessChargeActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.BessIdleActionState);
    }

    [Fact]
    public async Task DispatchConsole_UsesTealForAllChoicesExceptRedForEmergencyServices_AndExceptionOnlyPreviewBorder()
    {
        await using var session = CreateSession("nebraska-great-plains", 960102UL);
        var vm = new DispatchOrderViewModel(session);

        // Routine dispatch: Tier 3 Controller + Plant Crew + Normal Priority all use Teal Selected, Preview border stays neutral
        vm.SelectTargetTierCommand.Execute("CONTROLLER_SUBSYSTEM");
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.TierControllerActionState);
        Assert.Equal(ScadaThemeManager.CurrentPalette.AccentSteel.Color, ((SolidColorBrush)vm.TierControllerBorder).Color);

        vm.SelectTargetTierCommand.Execute("ASSET_LOCATION");
        vm.SelectedLocation = vm.AvailableLocations.First(l => l.LocationId == "TUR-001");
        vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.ContractorResourceActionState);
        Assert.Equal(ScadaThemeManager.CurrentPalette.AccentSteel.Color, ((SolidColorBrush)vm.ContractorResourceBorder).Color);

        vm.SelectPriorityCommand.Execute("NORMAL");
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.NormalPriorityActionState);
        Assert.Equal(ScadaThemeManager.CurrentPalette.BorderMinor.Color, ((SolidColorBrush)vm.PreviewCardBorderBrush).Color);

        // Emergency Services (911 / USCG) is the sole Red choice exception & elevates Preview border
        var emgVm = new DispatchOrderViewModel(session, new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.EMERGENCY_SERVICES,
            LocationId: "SUB-001"));
        Assert.Equal(ActionButtonLifecycleState.EMERGENCY_SELECTED, emgVm.EmergencyResourceActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, emgVm.EmergencyPriorityActionState);
        Assert.Equal(ScadaThemeManager.CurrentPalette.AccentCrit.Color, ((SolidColorBrush)emgVm.PreviewCardBorderBrush).Color);
    }

    [Fact]
    public async Task BessConsole_TwoButtonToggles_AndExceptionOnlySwitchyardRowBorders()
    {
        await using var session = CreateSession("nebraska-great-plains", 960103UL);
        var vm = new BessGridControlViewModel(session);

        // Nominal ENERGIZED feeder row uses quiet neutral outer border (#263445)
        var sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal("CLOSED\nONLINE", sub.StatusBadge);
        Assert.Equal(ScadaThemeManager.CurrentPalette.BorderMinor.Color, ((SolidColorBrush)sub.RowBorderBrush).Color);
        Assert.Equal(ActionButtonLifecycleState.IDLE, sub.BreakerActionState);

        // Two-button ENABLE / DISABLE controls enter EXECUTING immediately on click
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.AutoArbitrageDisableActionState);
        vm.SetAutoArbitrageEnabledCommand.Execute("true");
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.AutoArbitrageEnableActionState);

        var tempStorePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"wp-style-{Guid.NewGuid():N}.json");
        try
        {
            var gfVm = new GlobalFeatheringViewModel(session, new WindPark.Adapters.Presets.FeatheringProfileStore(tempStorePath));
            Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, gfVm.EconCurtailDisableActionState);
            gfVm.SetEconomicCurtailmentEnabledCommand.Execute("true");
            Assert.Equal(ActionButtonLifecycleState.EXECUTING, gfVm.EconCurtailEnableActionState);
        }
        finally
        {
            if (System.IO.File.Exists(tempStorePath)) System.IO.File.Delete(tempStorePath);
        }

        // Aux Bus 3-way selector transitions from CONFIRMED_SELECTED -> EXECUTING on transfer
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.AuxGridActionState);
        vm.SetAuxBusSourceCommand.Execute("BACKUP_DIESEL_GENERATOR");
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.AuxDieselActionState);
    }
}
