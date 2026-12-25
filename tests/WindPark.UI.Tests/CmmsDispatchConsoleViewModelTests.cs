using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-051 headless UI tests verifying the 4-Tier Hierarchy-First CMMS Dispatch Console:
/// Tier 1 (Plant-Wide Master+Child) -> Tier 2 (Asset/Location) -> Tier 3 (OT Controller) -> Tier 4 (Sensor),
/// dynamic Responder Team filtering, standardized Job Action filtering, and contextual prepopulation.
/// </summary>
public sealed class CmmsDispatchConsoleViewModelTests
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
    public async Task DispatchOrderViewModel_CascadesFourTiers_FiltersRespondersAndJobActions_AndBuildsTaggedCommands()
    {
        await using var session = CreateSession("nebraska-great-plains", 950511UL);
        var vm = new DispatchOrderViewModel(session);

        // 1. Tier 1 (Plant-Wide): exposes Plant-Wide Master templates across Plant Crew & Contractor (911 disabled)
        vm.SelectTargetTierCommand.Execute("PLANT_WIDE");
        Assert.Equal(DispatchTargetTier.PLANT_WIDE, vm.SelectedTargetTier);
        Assert.True(vm.CanSelectPlantCrew);
        Assert.True(vm.CanSelectContractor);
        Assert.False(vm.CanSelectEmergency);

        vm.SelectResponderGroupCommand.Execute("PLANT_WORKFORCE");
        Assert.Contains("Inspect", vm.AvailableJobActionFilters);

        // Filtering Plant-Wide + Plant Crew by Inspect surfaces compliance, FAA beacon, grounds survey, emergency recovery & NWS briefing
        vm.SelectedJobActionFilter = "Inspect";
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-fleet-compliance-sweep");
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-fleet-faa-beacon-audit");
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-site-grounds-wildlife-survey");
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-nws-weather-forecast-briefing");
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-plant-emergency-safety-inspection");

        vm.SelectedTemplate = vm.AvailableTemplates.First(t => t.TemplateId == "pw-fleet-compliance-sweep");
        var pwCmd = vm.BuildDispatchCommand();
        Assert.NotNull(pwCmd);
        Assert.Equal("SITE-WIDE", pwCmd!.TargetEntityId);
        Assert.Equal("PLANT_WIDE", pwCmd.Payload["targetTier"]);
        Assert.Equal("PLANT_WORKFORCE", pwCmd.Payload["responderGroup"]);
        Assert.Equal("INSP", pwCmd.Payload["jobActionType"]);

        // Selecting Contractor at Tier 1 surfaces Fleet-Wide UAV Drone Survey under Inspect
        vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        Assert.Contains("Inspect", vm.AvailableJobActionFilters);
        vm.SelectedJobActionFilter = "Inspect";
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "ec-fleet-drone-blade-survey");

        // 1b. Tier 2 (UNIT -> Turbine): Plant Crew exposes consolidated Inspect (compliance + nacelle); Contractor exposes UAV Drone under Inspect
        vm.SelectTargetTierCommand.Execute("ASSET_LOCATION");
        vm.SelectedLocation = vm.AvailableLocations.First(l => l.LocationId == "TUR-001");
        vm.SelectResponderGroupCommand.Execute("PLANT_WORKFORCE");
        Assert.Contains("Inspect", vm.AvailableJobActionFilters);
        vm.SelectedJobActionFilter = "Inspect";
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-nacelle-inspection");
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-routine-compliance");
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-emergency-safety-inspection");

        vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        Assert.Contains("Inspect", vm.AvailableJobActionFilters);
        vm.SelectedJobActionFilter = "Inspect";
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "ec-blade-drone-inspect");

        // 2. Tier 3 (Controller / Subsystem): selecting TUR-001 -> Hub Pitch PLC filters directly to Pitch Hydraulics service!
        vm.SelectTargetTierCommand.Execute("CONTROLLER_SUBSYSTEM");
        vm.SelectedLocation = vm.AvailableLocations.First(l => l.LocationId == "TUR-001");
        var pitchCtrl = vm.AvailableControllers.First(c => c.ComponentKey == "rotor");
        vm.SelectedController = pitchCtrl;
        vm.SelectResponderGroupCommand.Execute("PLANT_WORKFORCE");
        Assert.Contains(vm.AvailableTemplates, t => t.TemplateId == "pw-rotor-blade-service");
        Assert.DoesNotContain(vm.AvailableTemplates, t => t.TemplateId == "pw-gearbox-oil-service");

        var ctrlCmd = vm.BuildDispatchCommand();
        Assert.NotNull(ctrlCmd);
        Assert.Equal("TUR-001", ctrlCmd!.TargetEntityId);
        Assert.Equal("CONTROLLER_SUBSYSTEM", ctrlCmd.Payload["targetTier"]);
        Assert.Equal(pitchCtrl.ControllerModuleId, ctrlCmd.Payload["targetControllerModuleId"]);

        // 3. Tier 4 (Sensor): prepopulating from a specific sensor selects Tier 4, host unit & exact sensor automatically!
        string beaconSensorId = ScadaSensorStatusBuilder.BuildAllSensors(session.CurrentSnapshot)
            .First(s => s.SensorId.EndsWith("-AVIA-LGT", StringComparison.OrdinalIgnoreCase))
            .SensorId;
        var sensorVm = new DispatchOrderViewModel(session, new DispatchPrepopulateRequest(
            TemplateId: "pw-sensor-service",
            TargetSensorId: beaconSensorId));

        Assert.Equal(DispatchTargetTier.SENSOR, sensorVm.SelectedTargetTier);
        Assert.NotNull(sensorVm.SelectedSensor);
        Assert.Equal(beaconSensorId, sensorVm.SelectedSensor!.SensorId);

        var sensCmd = sensorVm.BuildDispatchCommand();
        Assert.NotNull(sensCmd);
        Assert.Equal("SENSOR", sensCmd!.Payload["targetTier"]);
        Assert.Equal(beaconSensorId, sensCmd.Payload["targetSensorId"]);
        Assert.False(string.IsNullOrWhiteSpace(sensCmd.Payload["targetControllerModuleId"]));

        // 4. Emergency 911 shortcut selects Tier 2 + Emergency Services locked to EMERGENCY priority
        var emgVm = new DispatchOrderViewModel(session, new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.EMERGENCY_SERVICES,
            LocationId: "SUB-001"));
        Assert.Equal(DispatchTargetTier.ASSET_LOCATION, emgVm.SelectedTargetTier);
        Assert.Equal(DispatchResponderGroup.EMERGENCY_SERVICES, emgVm.SelectedResponderGroup);
        Assert.Equal(DispatchPriority.EMERGENCY, emgVm.SelectedPriority);
        Assert.False(emgVm.CanSelectNonEmergencyPriority);
        Assert.Contains("5 min", emgVm.PreviewEtaLine);
    }

    [Fact]
    public async Task RebalancedDispatchTimings_ScheduledBounds_AndRegionalMutualAidCrewWindowCard()
    {
        await using var session = CreateSession("texas-high-plains", 970101UL);

        // 1. DispatchOrderViewModel enforces 2-7 day schedule bounds & displays 2-stage mobilization previews
        var vm = new DispatchOrderViewModel(session, new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            LocationId: "TUR-001",
            Priority: DispatchPriority.SCHEDULE));

        Assert.Equal(2, vm.ScheduledLeadDays);
        Assert.False(vm.CanDecrementLeadDays);
        Assert.True(vm.CanIncrementLeadDays);
        Assert.Contains("Range 2", vm.ScheduledLeadDaysDisplay);

        vm.ScheduledLeadDays = 10;
        Assert.Equal(7, vm.ScheduledLeadDays);
        Assert.False(vm.CanIncrementLeadDays);
        Assert.Contains("-10.0% Lead Discount", vm.ScheduledLeadDiscountDisplay);

        vm.SelectPriorityCommand.Execute("EMERGENCY");
        Assert.Contains("Stage <=15 min", vm.PreviewEtaLine);
        Assert.Contains("On-Site <=45 min", vm.PreviewEtaLine);

        vm.SelectPriorityCommand.Execute("NORMAL");
        Assert.Contains("Stage <=", vm.PreviewEtaLine);
        Assert.Contains("On-Site <=", vm.PreviewEtaLine);

        // 2. CrewResourceStatusViewModel shows shortened "Remote Emergency Services" card title,
        //    20 min initial Next Unit ETA (+10m per active unit), and collapses the removed escalating ETA note!
        var crewVm = new CrewResourceStatusViewModel(session.CurrentSnapshot);
        var remoteCard = Assert.Single(crewVm.RemoteMutualAidUnits);
        Assert.Equal("Remote Emergency Services", remoteCard.DisplayName);
        Assert.Contains("Next Unit ETA: ~20 min", remoteCard.StationAndEtaDisplay);
        Assert.Equal(string.Empty, remoteCard.FatigueAndCooldownDisplay);
        Assert.Equal(System.Windows.Visibility.Collapsed, remoteCard.FatigueAndCooldownVisibility);

        Assert.Equal(20, DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(0));
        Assert.Equal(30, DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(1));
        Assert.Equal(40, DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(2));
    }

    [Fact]
    public async Task DispatchOrderViewModel_ExposesFourDieselTemplates_WithMapDynamicBulkFuelPricing_AndBlackoutLocksSupervisoryControls()
    {
        await using var caSession = CreateSession("california-coastal-basin", 970201UL);
        var caVm = new DispatchOrderViewModel(caSession, new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            LocationId: "GEN-001"));

        Assert.Contains(caVm.AvailableTemplates, t => t.TemplateId == "pw-diesel-gen-inspect" && t.EffectiveJobActionType == DispatchJobActionType.INSP);
        Assert.Contains(caVm.AvailableTemplates, t => t.TemplateId == "pw-diesel-gen-service" && t.EffectiveJobActionType == DispatchJobActionType.SERV);
        Assert.Contains(caVm.AvailableTemplates, t => t.TemplateId == "pw-diesel-gen-test" && t.EffectiveJobActionType == DispatchJobActionType.TEST);

        caVm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        var fuelTpl = Assert.Single(caVm.AvailableTemplates, t => t.TemplateId == "ec-diesel-fuel-delivery");
        caVm.SelectedTemplate = fuelTpl;
        Assert.Contains("7,500 gal", caVm.PreviewCostLine);

        await using var txSession = CreateSession("texas-high-plains", 970202UL);
        var txVm = new DispatchOrderViewModel(txSession, new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            TemplateId: "ec-diesel-fuel-delivery",
            LocationId: "GEN-001"));
        Assert.Contains("1,800 gal", txVm.PreviewCostLine);

        // DE_ENERGIZED station blackout locks out remote turbine supervisory commands while Dispatch remains open
        var unit = txSession.CurrentSnapshot.TurbineFleet.Turbines[0];
        var eval = WindPark.UI.Helpers.TurbineSupervisoryEligibility.Evaluate(unit, stationAuxDeEnergized: true);
        Assert.False(eval.CanPark);
        Assert.False(eval.CanRestart);
        Assert.False(eval.CanDerate70);
        Assert.False(eval.CanEngageLoto);
        Assert.False(eval.CanRebootPlc);
        Assert.Contains("Station Blackout", eval.ParkDisabledReason);
    }

    [Fact]
    public async Task DispatchJobActionComboBox_KeepsAllJobActionsSelectedAcrossResponderSwitches_AndWindowUsesEnlargedClampedGeometry()
    {
        await using var session = CreateSession("nebraska-great-plains", 970301UL);

        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                var vm = new DispatchOrderViewModel(session);
                int resetCount = 0;
                vm.AvailableJobActionFilters.CollectionChanged += (_, args) =>
                {
                    if (args.Action == NotifyCollectionChangedAction.Reset)
                    {
                        resetCount++;
                    }
                };

                var actionCombo = new ComboBox { DataContext = vm };
                actionCombo.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(DispatchOrderViewModel.AvailableJobActionFilters)));
                actionCombo.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding(nameof(DispatchOrderViewModel.SelectedJobActionFilter))
                {
                    Mode = BindingMode.TwoWay
                });

                var templateCombo = new ComboBox { DataContext = vm };
                templateCombo.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(DispatchOrderViewModel.AvailableTemplates)));
                templateCombo.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding(nameof(DispatchOrderViewModel.SelectedTemplate))
                {
                    Mode = BindingMode.TwoWay
                });

                // Initial load: "All Actions" selected at index 0
                Assert.Equal("All Actions", vm.SelectedJobActionFilter);
                Assert.Equal("All Actions", actionCombo.SelectedItem);
                Assert.Equal(0, actionCombo.SelectedIndex);
                Assert.NotNull(templateCombo.SelectedItem);

                // Changing location while on "All Actions" MUST keep "All Actions" selected
                vm.SelectedLocation = vm.AvailableLocations.First(l => l.LocationId == "TUR-001");
                Assert.Equal(0, resetCount);
                Assert.Equal(DispatchResponderGroup.PLANT_WORKFORCE, vm.SelectedResponderGroup);
                Assert.Equal("All Actions", vm.SelectedJobActionFilter);
                Assert.Equal("All Actions", actionCombo.SelectedItem);
                Assert.Equal(0, actionCombo.SelectedIndex);
                Assert.NotNull(templateCombo.SelectedItem);

                // Switch Plant Crew -> Contractor: "All Actions" MUST stay visibly selected (never blank/null)
                vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
                Assert.Equal(DispatchResponderGroup.EXTERNAL_CONTRACTOR, vm.SelectedResponderGroup);
                Assert.Equal(0, resetCount);
                Assert.Equal("All Actions", vm.SelectedJobActionFilter);
                Assert.Equal("All Actions", actionCombo.SelectedItem);
                Assert.Equal(0, actionCombo.SelectedIndex);
                Assert.NotNull(templateCombo.SelectedItem);

                // Switch Contractor -> 911 / USCG ("All Agencies") -> Plant Crew ("All Actions")
                vm.SelectResponderGroupCommand.Execute("EMERGENCY_SERVICES");
                Assert.Equal(DispatchResponderGroup.EMERGENCY_SERVICES, vm.SelectedResponderGroup);
                Assert.Equal("All Agencies", actionCombo.SelectedItem);
                Assert.Equal(0, actionCombo.SelectedIndex);
                Assert.NotNull(templateCombo.SelectedItem);

                vm.SelectResponderGroupCommand.Execute("PLANT_WORKFORCE");
                Assert.Equal(DispatchResponderGroup.PLANT_WORKFORCE, vm.SelectedResponderGroup);
                Assert.Equal("All Actions", actionCombo.SelectedItem);
                Assert.Equal(0, actionCombo.SelectedIndex);
                Assert.NotNull(templateCombo.SelectedItem);

                // Pick a specific action on Plant Crew, then switch to Contractor -> cleanly resets to "All Actions"
                string specificAction = vm.AvailableJobActionFilters.First(a => !string.Equals(a, "All Actions", StringComparison.Ordinal));
                actionCombo.SelectedItem = specificAction;
                Assert.Equal(specificAction, vm.SelectedJobActionFilter);

                vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
                Assert.Equal(DispatchResponderGroup.EXTERNAL_CONTRACTOR, vm.SelectedResponderGroup);
                Assert.Equal(0, resetCount);
                Assert.Equal("All Actions", vm.SelectedJobActionFilter);
                Assert.Equal("All Actions", actionCombo.SelectedItem);
                Assert.Equal(0, actionCombo.SelectedIndex);
                Assert.NotNull(templateCombo.SelectedItem);

                // Switching target tiers also preserves "All Actions" cleanly
                vm.SelectTargetTierCommand.Execute("PLANT_WIDE");
                Assert.Equal("All Actions", actionCombo.SelectedItem);
                Assert.Equal(0, actionCombo.SelectedIndex);
                Assert.NotNull(templateCombo.SelectedItem);

                vm.SelectTargetTierCommand.Execute("CONTROLLER_SUBSYSTEM");
                Assert.Equal("All Actions", actionCombo.SelectedItem);
                Assert.Equal(0, actionCombo.SelectedIndex);
                Assert.NotNull(templateCombo.SelectedItem);

                // Verify defensive re-assertion if null is pushed into SelectedJobActionFilter
                int filterNotifyCount = 0;
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(DispatchOrderViewModel.SelectedJobActionFilter))
                    {
                        filterNotifyCount++;
                    }
                };
                vm.SelectedJobActionFilter = null!;
                Assert.Equal("All Actions", vm.SelectedJobActionFilter);
                Assert.True(filterNotifyCount >= 1);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (staException is not null)
        {
            throw staException;
        }

        // Verify enlarged DispatchOrderWindow default dimensions & WorkArea clamping across 1080p, 720p, and multi-monitor
        var desktopWorkArea = new Rect(0, 0, 1920, 1040);
        var desktopBounds = DispatchOrderWindow.ComputeInitialBounds(
            DispatchOrderWindow.DefaultWidth,
            DispatchOrderWindow.DefaultHeight,
            DispatchOrderWindow.DefaultMinWidth,
            DispatchOrderWindow.DefaultMinHeight,
            desktopWorkArea,
            ownerBounds: new Rect(100, 60, 1540, 880));
        Assert.Equal(1100.0, desktopBounds.Width);
        Assert.Equal(820.0, desktopBounds.Height);
        Assert.True(desktopBounds.Left >= 20.0 && desktopBounds.Right <= desktopWorkArea.Right - 20.0);
        Assert.True(desktopBounds.Top >= 20.0 && desktopBounds.Bottom <= desktopWorkArea.Bottom - 20.0);

        var laptopWorkArea = new Rect(0, 0, 1280, 680);
        var laptopBounds = DispatchOrderWindow.ComputeInitialBounds(
            DispatchOrderWindow.DefaultWidth,
            DispatchOrderWindow.DefaultHeight,
            DispatchOrderWindow.DefaultMinWidth,
            DispatchOrderWindow.DefaultMinHeight,
            laptopWorkArea,
            ownerBounds: new Rect(0, 0, 1280, 680));
        Assert.Equal(1100.0, laptopBounds.Width);
        Assert.Equal(640.0, laptopBounds.Height);
        Assert.True(laptopBounds.Top >= 20.0 && laptopBounds.Bottom <= laptopWorkArea.Bottom - 20.0);

        var secondaryMonitorOwner = new Rect(1920, 40, 1600, 900);
        var secondaryBounds = DispatchOrderWindow.ComputeInitialBounds(
            DispatchOrderWindow.DefaultWidth,
            DispatchOrderWindow.DefaultHeight,
            DispatchOrderWindow.DefaultMinWidth,
            DispatchOrderWindow.DefaultMinHeight,
            desktopWorkArea,
            ownerBounds: secondaryMonitorOwner);
        Assert.True(secondaryBounds.Left >= 1920.0);
    }

    [Fact]
    public async Task DispatchOrderViewModel_GreenfieldNevadaWithOnlyDiesel_FiltersUnbuiltAssetsAndUnrelatedTemplates()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);
        var dieselOnlyWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                SubstationTier = 0,
                BessCapacityMwh = 0.0,
                IsDieselBuilt = true,
                IsUpsBuilt = false,
                IsAtsBuilt = false,
                ElectricalAssets = []
            }
        };
        var orch = new SimulationOrchestrator(950599UL, 1, dieselOnlyWorld, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        var vm = new DispatchOrderViewModel(session);

        vm.SelectTargetTierCommand.Execute("ASSET_LOCATION");
        var locIds = vm.AvailableLocations.Select(l => l.LocationId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Only commissioned GEN-001 is listed among electrical assets; unbuilt BESS, SUB, UPS, ATS, and feeders are excluded.
        Assert.Contains("GEN-001", locIds);
        Assert.DoesNotContain("BES-001", locIds);
        Assert.DoesNotContain("SUB-001", locIds);
        Assert.DoesNotContain("UPS-001", locIds);
        Assert.DoesNotContain("ATS-001", locIds);
        Assert.DoesNotContain("FDR-001", locIds);
        Assert.DoesNotContain("FDR-002", locIds);

        // Selecting GEN-001 exposes diesel templates only (not BESS, Substation, or UPS templates).
        vm.SelectedLocation = vm.AvailableLocations.First(l => l.LocationId == "GEN-001");
        vm.SelectResponderGroupCommand.Execute("EXTERNAL_CONTRACTOR");
        vm.SelectedJobActionFilter = "All Actions";
        var contractorIds = vm.AvailableTemplates.Select(t => t.TemplateId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("ec-diesel-fuel-delivery", contractorIds);
        Assert.Contains("ec-diesel-gen-service", contractorIds);
        Assert.DoesNotContain("ec-bess-oem-service", contractorIds);
        Assert.DoesNotContain("ec-bess-rack-cell-refresh", contractorIds);
        Assert.DoesNotContain("ec-hv-electrical-contractor", contractorIds);
        Assert.DoesNotContain("ec-ups-overhaul", contractorIds);

        vm.SelectResponderGroupCommand.Execute("PLANT_WORKFORCE");
        vm.SelectedJobActionFilter = "All Actions";
        var crewIds = vm.AvailableTemplates.Select(t => t.TemplateId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("pw-diesel-gen-inspect", crewIds);
        Assert.Contains("pw-diesel-gen-service", crewIds);
        Assert.DoesNotContain("pw-substation-cooling", crewIds);
        Assert.DoesNotContain("pw-ups-battery-service", crewIds);
        Assert.DoesNotContain("pw-electrical-yard-inspection", crewIds);
        Assert.DoesNotContain("pw-electrical-preventive-service", crewIds);

        // Tier-3 controller list also excludes unbuilt electrical hosts.
        vm.SelectTargetTierCommand.Execute("CONTROLLER_SUBSYSTEM");
        var ctrlIds = vm.AvailableControllers.Select(c => c.ControllerModuleId).ToList();
        Assert.DoesNotContain(ctrlIds, id => id.StartsWith("BES-", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(ctrlIds, id => id.StartsWith("SUB-", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(ctrlIds, id => id.StartsWith("UPS-", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(ctrlIds, id => id.StartsWith("ATS-", StringComparison.OrdinalIgnoreCase));
    }
}
