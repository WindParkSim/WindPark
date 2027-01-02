using System.IO;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class ScadaStatusBarTests
{
    [Fact]
    public void ScadaStatusBar_EnforcesFixedHeights_AllSeverities_AndZeroPulsing()
    {
        WpfTestStaRunner.Run(() =>
        {
            var compact = new ScadaStatusBar
            {
                Variant = ScadaStatusBarVariant.CompactInline,
                Severity = ScadaStatusSeverity.Nominal,
                MessageText = "All systems nominal."
            };
            Assert.Equal(ScadaStatusBar.CompactInlineHeight, compact.Height, 1);
            Assert.Equal(Visibility.Collapsed, compact.BadgeVisibility);
            Assert.Equal(TextWrapping.NoWrap, compact.EffectiveMessageWrapping);

            compact.BadgeText = "ONLINE";
            compact.AccentText = "PLEASE WAIT...";
            Assert.Equal(Visibility.Visible, compact.BadgeVisibility);
            Assert.Equal(" PLEASE WAIT...", compact.FormattedAccentText);

            var twoLine = new ScadaStatusBar
            {
                Variant = ScadaStatusBarVariant.TwoLineBanner,
                Severity = ScadaStatusSeverity.Warning,
                BadgeText = "DERATED",
                MessageText = "Turbine operating at 70% power cap."
            };
            Assert.Equal(ScadaStatusBar.TwoLineBannerHeight, twoLine.Height, 1);
            Assert.Equal(TextWrapping.Wrap, twoLine.EffectiveMessageWrapping);

            // Verify every severity resolves a distinct non-null palette with quiet neutral nominal outer border.
            var nominalPalette = ScadaStatusBar.ResolvePalette(ScadaStatusSeverity.Nominal);
            Assert.Equal(WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.BorderMajor.Color, ((SolidColorBrush)nominalPalette.Border).Color);

            foreach (ScadaStatusSeverity sev in Enum.GetValues<ScadaStatusSeverity>())
            {
                compact.Severity = sev;
                Assert.NotNull(compact.EffectiveBackground);
                Assert.NotNull(compact.EffectiveBorderBrush);
                Assert.NotNull(compact.EffectiveBadgeForeground);
                Assert.NotNull(compact.EffectiveMessageForeground);
                Assert.False(compact.HasAnimatedProperties);
            }
        });
    }

    [Fact]
    public void ScadaStatusBar_XamlContainsZeroStoryboards_AndMigratedConsolesUseUnifiedControl()
    {
        string repoRoot = LocateRepoRoot();
        string controlXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "Controls", "ScadaStatusBar.xaml"));
        Assert.DoesNotContain("Storyboard", controlXaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DoubleAnimation", controlXaml, StringComparison.OrdinalIgnoreCase);

        string[] migratedWindows =
        [
            "MainWindow.xaml",
            "TurbineDetailWindow.xaml",
            "BessGridControlWindow.xaml",
            "CrewDetailWindow.xaml",
            "CrewResourceStatusWindow.xaml",
            "PlantPoliciesWindow.xaml",
            "AlertsManagementWindow.xaml",
            "DebugControlsWindow.xaml"
        ];

        foreach (string file in migratedWindows)
        {
            string xaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", file));
            Assert.Contains("<controls:ScadaStatusBar", xaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TopBarRedesign_RetiresPoiAndCollapsibleBanners_AndMaintainsZeroHeightJitter()
    {
        string repoRoot = LocateRepoRoot();
        string mainXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "MainWindow.xaml"));

        // BL-097: Retired POI pill and collapsible startup/emergency banner stack
        Assert.DoesNotContain("WP_TOP_KPI_POI", mainXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("WP_EMERGENCY_BANNER", mainXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("WP_STANDBY_STATUS_BANNER", mainXaml, StringComparison.Ordinal);
        Assert.Contains("WP_TOP_PLANT_STATUS_BAR", mainXaml, StringComparison.Ordinal);

        WpfTestStaRunner.Run(() =>
        {
            var standbySession = new WindPark.Adapters.Session.StandbySimulationSessionHost(debugUiEnabled: false);
            using var silentAudio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var win = new MainWindow(standbySession, false, audioService: silentAudio)
            {
                Width = 1260,
                Height = 720,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            win.Show();
            win.UpdateLayout();

            try
            {
                var vm = Assert.IsType<WindPark.UI.ViewModels.ScadaMainViewModel>(win.DataContext);
                var topBar = Assert.IsType<System.Windows.Controls.Border>(win.FindName("WP_TOP_BAR"));
                var plantStatusBar = Assert.IsType<ScadaStatusBar>(win.FindName("WP_TOP_PLANT_STATUS_BAR"));

                // Standby state
                Assert.Equal(ScadaStatusSeverity.Offline, vm.TopPlantStatusSeverity);
                Assert.Equal("OFFLINE STANDBY", vm.TopPlantStatusBadgeText);
                double standbyTopBarHeight = topBar.ActualHeight;
                Assert.Equal(ScadaStatusBar.CompactInlineHeight, plantStatusBar.ActualHeight, 1);

                // Loading state
                vm.SetLoadingBannerState(true, isResuming: false);
                win.UpdateLayout();
                Assert.Equal(ScadaStatusSeverity.Offline, vm.TopPlantStatusSeverity);
                Assert.Equal("LOADING", vm.TopPlantStatusBadgeText);
                Assert.Equal("PLEASE WAIT...", vm.TopPlantStatusAccentText);
                Assert.Equal(standbyTopBarHeight, topBar.ActualHeight, 1);

                // Boot hydration link-up state
                vm.SetBootHydrationBannerState(true, "Synchronizing 138 kV switchyard");
                win.UpdateLayout();
                Assert.Equal(ScadaStatusSeverity.Info, vm.TopPlantStatusSeverity);
                Assert.Equal("LINKING ONLINE", vm.TopPlantStatusBadgeText);
                Assert.Equal(standbyTopBarHeight, topBar.ActualHeight, 1);

                // Complete hydration back to standby / zero height delta
                vm.SetBootHydrationBannerState(false);
                win.UpdateLayout();
                Assert.Equal(standbyTopBarHeight, topBar.ActualHeight, 1);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task TopPlantStatusBar_FollowsPriorityHierarchy_PlantEmergency_Over_UnitEmergency_Over_Fire_Over_Blackout()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(81001UL, 1, baseWorld, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        using var vm = new ScadaMainViewModel(session);

        static ElectricalAssetState[] WithBessFire(IReadOnlyList<ElectricalAssetState>? existing) =>
            (existing ?? Array.Empty<ElectricalAssetState>())
                .Select(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                    ? a with { FireActive = true }
                    : a)
                .ToArray();

        // 1. Active Fire preempts Plant Blackout (AUX-403), Utility Blackout, and BESS Thermal Lockout.
        var fireWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                AuxBusSource = AuxBusSource.DE_ENERGIZED,
                UtilityBlackoutActive = true,
                BessThermalLockoutActive = true,
                ElectricalAssets = WithBessFire(baseWorld.PlantBessGrid.ElectricalAssets)
            }
        };
        var fireSnap = ScadaSnapshotProjector.Project(fireWorld, Array.Empty<EventEnvelope>(), Array.Empty<WindPark.Contracts.Supervision.SubsystemSupervisionRecord>());
        vm.ApplySnapshot(fireSnap);
        Assert.Equal(ScadaStatusSeverity.Critical, vm.TopPlantStatusSeverity);
        Assert.Equal("FIRE ACTIVE", vm.TopPlantStatusBadgeText);
        Assert.Contains("BES-001", vm.TopPlantStatusMessageText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CALL 911", vm.TopPlantStatusMessageText, StringComparison.OrdinalIgnoreCase);

        var fireStrip = PlantOverviewMetricsCalculator.ComputeStatusStrip(fireSnap);
        Assert.Equal(OverviewStatusSeverity.CRITICAL, fireStrip.Severity);
        Assert.StartsWith("FIRE ACTIVE (BES-001)", fireStrip.SummaryText, StringComparison.Ordinal);

        // 2. Unit Emergency preempts Active Fire (still mentions active fire in message).
        var turbines = baseWorld.TurbineFleet.Turbines.ToList();
        string tur0 = turbines[0].TurbineId;
        turbines[0] = turbines[0] with { EmergencyStopLockout = true };
        var unitEmergWorld = fireWorld with
        {
            TurbineFleet = fireWorld.TurbineFleet with { Turbines = turbines }
        };
        var unitEmergSnap = ScadaSnapshotProjector.Project(unitEmergWorld, Array.Empty<EventEnvelope>(), Array.Empty<WindPark.Contracts.Supervision.SubsystemSupervisionRecord>());
        vm.ApplySnapshot(unitEmergSnap);
        Assert.Equal(ScadaStatusSeverity.Critical, vm.TopPlantStatusSeverity);
        Assert.Equal("UNIT EMERGENCY", vm.TopPlantStatusBadgeText);
        Assert.Contains(tur0, vm.TopPlantStatusMessageText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("BES-001", vm.TopPlantStatusMessageText, StringComparison.OrdinalIgnoreCase);

        var unitStrip = PlantOverviewMetricsCalculator.ComputeStatusStrip(unitEmergSnap);
        Assert.StartsWith($"UNIT EMERGENCY ({tur0})", unitStrip.SummaryText, StringComparison.Ordinal);
        Assert.Contains("FIRE ACTIVE (BES-001)", unitStrip.SummaryText, StringComparison.Ordinal);

        // 3. Plant Emergency preempts both Unit Emergency and Active Fire.
        var plantEmergWorld = unitEmergWorld with
        {
            PlantBessGrid = unitEmergWorld.PlantBessGrid with { PlantEmergencyActive = true }
        };
        var plantEmergSnap = ScadaSnapshotProjector.Project(plantEmergWorld, Array.Empty<EventEnvelope>(), Array.Empty<WindPark.Contracts.Supervision.SubsystemSupervisionRecord>());
        vm.ApplySnapshot(plantEmergSnap);
        Assert.Equal(ScadaStatusSeverity.Critical, vm.TopPlantStatusSeverity);
        Assert.Equal("GENERAL ALARM", vm.TopPlantStatusBadgeText);

        var plantStrip = PlantOverviewMetricsCalculator.ComputeStatusStrip(plantEmergSnap);
        Assert.StartsWith("PLANT EMERGENCY", plantStrip.SummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public void TurbineStatusFormatter_FollowsPriorityHierarchy_PlantEmergency_Over_UnitEmergency_Over_Fire()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseUnit = MapPresetLoader.CreateInitialWorld(bundle).TurbineFleet.Turbines[0];

        var fireOnly = TurbineStatusFormatter.Evaluate(baseUnit with { NacelleFireActive = true }, 9.0);
        Assert.Equal("FIRE ACTIVE", fireOnly.BadgeText);
        Assert.Contains("911", fireOnly.StatusText, StringComparison.OrdinalIgnoreCase);

        var emergSpinWithFire = TurbineStatusFormatter.Evaluate(
            baseUnit with
            {
                NacelleFireActive = true,
                TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                SpinDownEmergencyBraking = true,
                TransitionTicksRemaining = 3
            },
            9.0);
        Assert.Equal("EMERG SPIN-DOWN", emergSpinWithFire.BadgeText);
        Assert.Contains("NACELLE FIRE ACTIVE", emergSpinWithFire.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.AccentCrit, emergSpinWithFire.AccentBrush);

        var eStopWithFire = TurbineStatusFormatter.Evaluate(
            baseUnit with { NacelleFireActive = true, EmergencyStopLockout = true },
            9.0);
        Assert.Equal("E-STOP LOCKOUT", eStopWithFire.BadgeText);
        Assert.Contains("NACELLE FIRE ACTIVE", eStopWithFire.StatusText, StringComparison.OrdinalIgnoreCase);

        var plantEmerg = TurbineStatusFormatter.Evaluate(
            baseUnit with { NacelleFireActive = true, EmergencyStopLockout = true },
            9.0,
            plantEmergencyActive: true);
        Assert.Equal("PLANT EMERGENCY", plantEmerg.BadgeText);
        Assert.Contains("NACELLE FIRE ACTIVE", plantEmerg.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BessControlsBanner_FireActivePreemptsLotoAndLockout_AndPlantEmergencyPreemptsFire()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);
        var assets = (baseWorld.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
            .Select(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                ? a with { FireActive = true, LotoLocked = true, BreakerClosed = false }
                : a)
            .ToArray();

        var fireWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                BessThermalLockoutActive = true,
                BessOffGasDetected = true,
                ElectricalAssets = assets
            }
        };

        var orch = new SimulationOrchestrator(81002UL, 1, fireWorld, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        var vm = new BessGridControlViewModel(session);

        var fireSnap = ScadaSnapshotProjector.Project(fireWorld, Array.Empty<EventEnvelope>(), Array.Empty<WindPark.Contracts.Supervision.SubsystemSupervisionRecord>());
        vm.RefreshFromSnapshot(fireSnap);
        Assert.Equal("FIRE ACTIVE", vm.BessHeaderStatusPillText);
        Assert.Equal("BESS: FIRE ACTIVE", vm.HeaderBessPillText);
        Assert.Contains("FIRE ACTIVE", vm.BessIsolationBannerText, StringComparison.OrdinalIgnoreCase);

        var plantEmergWorld = fireWorld with
        {
            PlantBessGrid = fireWorld.PlantBessGrid with { PlantEmergencyActive = true }
        };
        var plantEmergSnap = ScadaSnapshotProjector.Project(plantEmergWorld, Array.Empty<EventEnvelope>(), Array.Empty<WindPark.Contracts.Supervision.SubsystemSupervisionRecord>());
        vm.RefreshFromSnapshot(plantEmergSnap);
        Assert.Equal("PLANT EMERGENCY", vm.BessHeaderStatusPillText);
        Assert.Equal("BESS: PLANT EMERG", vm.HeaderBessPillText);
        Assert.Contains("PLANT EMERGENCY", vm.BessIsolationBannerText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OnlinePlantStatusBar_NeverReportsAllNominal_DuringFaultTripActiveAlarmsHeatOrSmoke()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var orch = new SimulationOrchestrator(170101UL, 1, baseWorld, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        using var vm = new ScadaMainViewModel(session);

        var baseSnap = ScadaSnapshotProjector.Project(baseWorld, [], []);

        // 1. Fault-tripped turbine must never show ALL PLANT SYSTEMS NOMINAL.
        var faultSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines = baseSnap.TurbineFleet.Turbines
                    .Select((t, i) => i == 0 ? t with { OperationalState = TurbineOperationalState.FAULT_TRIP } : t)
                    .ToList()
            }
        };
        vm.ApplySnapshot(faultSnap);
        Assert.DoesNotContain("ALL PLANT SYSTEMS NOMINAL", vm.TopPlantStatusMessageText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ScadaStatusSeverity.Critical, vm.TopPlantStatusSeverity);

        // 2. Active warning alarm must never show ALL PLANT SYSTEMS NOMINAL.
        var warnAlarmSnap = baseSnap with
        {
            ActiveAlerts =
            [
                TestEventFactory.Create("w1", 1, EngineId.WEATHER_SITE, "MET-001", "TEST_WARN", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "WX-204", "Heat warning")
            ]
        };
        vm.ApplySnapshot(warnAlarmSnap);
        Assert.DoesNotContain("ALL PLANT SYSTEMS NOMINAL", vm.TopPlantStatusMessageText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ScadaStatusSeverity.Warning, vm.TopPlantStatusSeverity);

        // 3. Severe ambient heat (>= 35 C) and smoke (>= 35%) must trigger SEVERE WEATHER.
        var heatSmokeSnap = baseSnap with
        {
            WeatherSite = baseSnap.WeatherSite with { AmbientTempC = 38.0, SmokePlumeDensityRatio = 0.65 }
        };
        vm.ApplySnapshot(heatSmokeSnap);
        Assert.Equal("SEVERE WEATHER", vm.TopPlantStatusBadgeText);
        Assert.Contains("TEMP", vm.TopPlantStatusMessageText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SMOKE", vm.TopPlantStatusMessageText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TurbineStatusFormatter_DistinguishesManualAndCurtailedGreen_FromThermalAlertAmber()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseUnit = MapPresetLoader.CreateInitialWorld(bundle).TurbineFleet.Turbines[0];
        var pal = WindPark.UI.Theme.ScadaThemeManager.CurrentPalette;

        // Manual / scheduled / operator DERATED -> Steel Blue (Tier 3 Constrained) with badge "DERATED"
        var manualDerate = TurbineStatusFormatter.Evaluate(
            baseUnit with
            {
                OperationalState = TurbineOperationalState.DERATED,
                DerateCapPct = 70.0,
                ThermalDerateActive = false,
                BreakerClosed = true,
                ParkedByOperator = false,
                ActivePowerMw = baseUnit.RatedPowerMw * 0.70
            },
            11.0);
        Assert.Equal("DERATED", manualDerate.BadgeText);
        Assert.Equal(pal.AccentInfo, manualDerate.AccentBrush);
        Assert.Contains("70%", manualDerate.StatusText, StringComparison.Ordinal);

        // Grid CURTAILMENT -> Steel Blue (Tier 3 Constrained) with badge "CURTAILED"
        var curtailed = TurbineStatusFormatter.Evaluate(
            baseUnit with
            {
                OperationalState = TurbineOperationalState.CURTAILMENT,
                ThermalDerateActive = false,
                BreakerClosed = true,
                ParkedByOperator = false,
                ActivePowerMw = baseUnit.RatedPowerMw * 0.50
            },
            11.0);
        Assert.Equal("CURTAILED", curtailed.BadgeText);
        Assert.Equal(pal.AccentInfo, curtailed.AccentBrush);

        // Stator thermal derate -> Amber "THERMAL ALERT" citing THERM-202 (never amber "DERATED")
        var statorAlert = TurbineStatusFormatter.Evaluate(
            baseUnit with
            {
                OperationalState = TurbineOperationalState.DERATED,
                ThermalDerateActive = true,
                BreakerClosed = true,
                ParkedByOperator = false,
                Telemetry = baseUnit.SafeTelemetry with { StatorWindingTempC = TurbineSensorDescriptors.StatorTempDerateC + 1.5, ConverterTempC = 65.0 }
            },
            11.0);
        Assert.Equal("THERMAL ALERT", statorAlert.BadgeText);
        Assert.Equal(pal.AccentWarn, statorAlert.AccentBrush);
        Assert.Contains("THERM-202", statorAlert.StatusText, StringComparison.Ordinal);

        // Converter thermal derate takes precedence even during CURTAILMENT
        var convAlert = TurbineStatusFormatter.Evaluate(
            baseUnit with
            {
                OperationalState = TurbineOperationalState.CURTAILMENT,
                ThermalDerateActive = true,
                BreakerClosed = true,
                ParkedByOperator = false,
                Telemetry = baseUnit.SafeTelemetry with { StatorWindingTempC = 80.0, ConverterTempC = TurbineSensorDescriptors.ConverterTempDerateC + 2.0 }
            },
            11.0);
        Assert.Equal("THERMAL ALERT", convAlert.BadgeText);
        Assert.Equal(pal.AccentWarn, convAlert.AccentBrush);
        Assert.Contains("CONV-203", convAlert.StatusText, StringComparison.Ordinal);

        // Ambient thermal derate -> Amber "THERMAL ALERT" citing THERM-203
        var ambAlert = TurbineStatusFormatter.Evaluate(
            baseUnit with
            {
                OperationalState = TurbineOperationalState.DERATED,
                ThermalDerateActive = true,
                AmbientThermalDeratePct = 18.0,
                BreakerClosed = true,
                ParkedByOperator = false,
                Telemetry = baseUnit.SafeTelemetry with { StatorWindingTempC = 75.0, ConverterTempC = 65.0 }
            },
            11.0);
        Assert.Equal("THERMAL ALERT", ambAlert.BadgeText);
        Assert.Equal(pal.AccentWarn, ambAlert.AccentBrush);
        Assert.Contains("THERM-203", ambAlert.StatusText, StringComparison.Ordinal);

        // Overview status strip stays NOMINAL on manual DERATED and CURTAILMENT, escalates to WARNING on ThermalDerateActive
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var snapBase = WindPark.Adapters.SnapshotProjector.ScadaSnapshotProjector.Project(world, [], []);
        var manualSnap = snapBase with
        {
            TurbineFleet = snapBase.TurbineFleet with
            {
                Turbines = [baseUnit with { OperationalState = TurbineOperationalState.DERATED, DerateCapPct = 70.0, ThermalDerateActive = false }]
            }
        };
        Assert.Equal(OverviewStatusSeverity.NOMINAL, PlantOverviewMetricsCalculator.ComputeStatusStrip(manualSnap).FleetBadgeSeverity);

        var curtSnap = snapBase with
        {
            TurbineFleet = snapBase.TurbineFleet with
            {
                Turbines = [baseUnit with { OperationalState = TurbineOperationalState.CURTAILMENT, ThermalDerateActive = false }]
            }
        };
        Assert.Equal(OverviewStatusSeverity.NOMINAL, PlantOverviewMetricsCalculator.ComputeStatusStrip(curtSnap).FleetBadgeSeverity);

        var thermSnap = snapBase with
        {
            TurbineFleet = snapBase.TurbineFleet with
            {
                Turbines = [baseUnit with { OperationalState = TurbineOperationalState.DERATED, ThermalDerateActive = true }]
            }
        };
        Assert.Equal(OverviewStatusSeverity.WARNING, PlantOverviewMetricsCalculator.ComputeStatusStrip(thermSnap).FleetBadgeSeverity);
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Unable to locate WindPark repository root.");
    }
}
