using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-119 Wave 1 (Suite 1 — Guards BL-135 Phase 1):
/// Golden sensor inventory, OEM alert boundary, threshold-crossing, and exhaustive Tier-3 controller
/// COMMS_LOSS / WATCHDOG_FAULT cascade parity tests across onshore, offshore, greenfield, and legacy maps.
/// </summary>
public sealed class GoldenSensorAndCommsLossParityTests
{
    private static async Task<ScadaSnapshot> BuildSteppedSnapshotAsync(
        string mapId,
        bool includePoiDlr = false,
        double initialWindMps = 9.5)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: initialWindMps);

        if (includePoiDlr)
        {
            var upgrades = (world.PlantBessGrid.InstalledPlantUpgrades ?? Array.Empty<string>())
                .Append("INF_TX_LINE_UPRATE")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            world = world with
            {
                PlantBessGrid = world.PlantBessGrid with { InstalledPlantUpgrades = upgrades }
            };
        }

        await using var orch = new SimulationOrchestrator(
            masterSeed: 119001UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(
                    economyProfile: bundle.Map.EconomyProfile,
                    marketProfile: bundle.Map.SafeMarketProfile,
                    mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        await using var session = new SimulationSessionHost($"Golden {mapId}", orch, mapId);
        return await session.StepOnceAsync();
    }

    [Theory]
    [InlineData("nebraska-great-plains", false)]
    [InlineData("nebraska-great-plains", true)]
    [InlineData("virginia-atlantic-offshore", false)]
    [InlineData("nevada-mojave-desert", false)]
    [InlineData("california-coastal-basin", false)]
    public async Task AllSensors_HaveUniqueIds_CompleteFourTierMetadata_FiniteReadings_AndConsistentOemBindings(
        string mapId,
        bool includePoiDlr)
    {
        var snap = await BuildSteppedSnapshotAsync(mapId, includePoiDlr);
        var sensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        Assert.NotEmpty(sensors);

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var archetypes = snap.TurbineFleet.Turbines
            .ToDictionary(static t => t.TurbineId, static t => t.Archetype, StringComparer.OrdinalIgnoreCase);

        foreach (var s in sensors)
        {
            Assert.True(seenIds.Add(s.SensorId), $"[{mapId}] Duplicate SensorId projected: {s.SensorId}");
            Assert.False(string.IsNullOrWhiteSpace(s.Category), $"[{mapId}] {s.SensorId} missing Category");
            Assert.False(string.IsNullOrWhiteSpace(s.SensorName), $"[{mapId}] {s.SensorId} missing SensorName");
            Assert.False(string.IsNullOrWhiteSpace(s.HostEntityId), $"[{mapId}] {s.SensorId} missing HostEntityId");
            Assert.False(string.IsNullOrWhiteSpace(s.ComponentKey), $"[{mapId}] {s.SensorId} missing ComponentKey");
            Assert.False(string.IsNullOrWhiteSpace(s.ComponentDisplay), $"[{mapId}] {s.SensorId} missing ComponentDisplay");
            Assert.False(string.IsNullOrWhiteSpace(s.LocationDisplay), $"[{mapId}] {s.SensorId} missing LocationDisplay");
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerModuleId), $"[{mapId}] {s.SensorId} missing ControllerModuleId");
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerDisplayName), $"[{mapId}] {s.SensorId} missing ControllerDisplayName");
            Assert.False(string.IsNullOrWhiteSpace(s.StatusLabel), $"[{mapId}] {s.SensorId} missing StatusLabel");
            Assert.False(string.IsNullOrWhiteSpace(s.CurrentValueDisplay), $"[{mapId}] {s.SensorId} missing CurrentValueDisplay");

            bool isUnavailable = s.HealthLevel == ScadaSensorHealthLevel.COMMS_LOSS
                || s.HardwareFaultActive
                || s.SoftGlitchActive
                || s.RebootTicksRemaining > 0;
            if (isUnavailable)
            {
                Assert.True(double.IsNaN(s.CurrentNumericValue), $"[{mapId}] {s.SensorId} unavailable sensor should be NaN, got {s.CurrentNumericValue}");
            }
            else
            {
                Assert.True(double.IsFinite(s.CurrentNumericValue), $"[{mapId}] {s.SensorId} non-finite value {s.CurrentNumericValue}");
            }
            Assert.True(double.IsFinite(s.WarningThreshold), $"[{mapId}] {s.SensorId} non-finite WarningThreshold");
            Assert.True(double.IsFinite(s.CriticalThreshold), $"[{mapId}] {s.SensorId} non-finite CriticalThreshold");
            Assert.InRange(s.HealthPct, 0.0, 100.0);

            var arch = archetypes.TryGetValue(s.HostEntityId, out var a) ? a : DrivetrainArchetype.GEARED_DFIG;
            var ctrlDef = ControllerModuleCatalog.ResolveByModuleId(s.ControllerModuleId, arch);
            Assert.NotNull(ctrlDef);

            foreach (var oem in SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId))
            {
                Assert.True(
                    SensorOemAlertCatalog.CanSilence(s.SensorId, oem.AlarmCode),
                    $"[{mapId}] Predefined OEM alert {oem.AlarmCode} on {s.SensorId} must be silenciable.");
                string key = SensorOemAlertCatalog.BuildMonitorKey(s.SensorId, oem.AlarmCode);
                Assert.True(SensorOemAlertCatalog.TryParseMonitorKey(key, out string parsedId, out string parsedCode));
                Assert.Equal(SensorOemAlertCatalog.NormalizeSensorId(s.SensorId), parsedId, ignoreCase: true);
                Assert.Equal(oem.AlarmCode, parsedCode, ignoreCase: true);
            }
        }

        // Dynamic DLR sensor gating check
        bool hasDlr = seenIds.Contains("SUB-001-POI-DLR");
        Assert.Equal(includePoiDlr, hasDlr);

        // Nevada Greenfield must have zero turbine sensors on day 1
        if (mapId == "nevada-mojave-desert")
        {
            Assert.DoesNotContain(sensors, static s => s.HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase));
        }

        // Direct-drive vs Geared turbine sensor structural parity check
        foreach (var unit in snap.TurbineFleet.Turbines)
        {
            var unitSensors = sensors.Where(s => string.Equals(s.HostEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.True(unitSensors.Count >= 25, $"[{mapId}] Expected >= 25 sensors on {unit.TurbineId}, got {unitSensors.Count}.");
            if (unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                var speedSensor = unitSensors.Single(s => s.SensorId == $"{unit.TurbineId}-GEAR-SPD");
                Assert.Contains("Main Shaft", speedSensor.SensorName, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Theory]
    [InlineData("nebraska-great-plains")]
    [InlineData("virginia-atlantic-offshore")]
    public async Task EveryTier3Controller_CommsLossAndWatchdogFault_CascadesToAllChildSensorsWithZeroSiblingLeakage(string mapId)
    {
        var baseSnap = await BuildSteppedSnapshotAsync(mapId);
        var baseSensors = ScadaSensorStatusBuilder.BuildAllSensors(baseSnap);
        Assert.NotEmpty(baseSensors);

        var archetypes = baseSnap.TurbineFleet.Turbines
            .ToDictionary(static t => t.TurbineId, static t => t.Archetype, StringComparer.OrdinalIgnoreCase);

        var byController = baseSensors
            .GroupBy(static s => s.ControllerModuleId, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Verify all major Tier-3 controller families are represented on the plant
        var ctrlKeys = byController.Select(static g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("SUB-001-RTU-XFMR", ctrlKeys);
        Assert.Contains("SUB-001-IED-POI", ctrlKeys);
        Assert.Contains("SUB-001-RTU-AUX", ctrlKeys);
        Assert.Contains("GEN-001-RTU-AUX", ctrlKeys);
        Assert.Contains("BES-001-PLC-BMS", ctrlKeys);
        Assert.Contains("BES-001-PLC-PCS", ctrlKeys);
        Assert.Contains("BES-001-RTU-SAFE", ctrlKeys);
        Assert.Contains("FDR-001-IED", ctrlKeys);
        Assert.Contains("MET-001-RTU", ctrlKeys);
        Assert.Contains("FNC-001-PIDS-PNL", ctrlKeys);
        Assert.Contains("GAT-001-PACS-PNL", ctrlKeys);
        Assert.Contains("ADM-001-PACS-PNL", ctrlKeys);

        // Test COMMS_LOSS on EVERY distinct controller on the map (plus WATCHDOG_FAULT on representative controllers of each kind)
        var testedWatchdogKinds = new HashSet<ControllerModuleKind>();
        foreach (var group in byController)
        {
            string ctrlId = group.Key;
            var firstSensor = group.First();
            var arch = archetypes.TryGetValue(firstSensor.HostEntityId, out var a) ? a : DrivetrainArchetype.GEARED_DFIG;
            var ctrlDef = ControllerModuleCatalog.ResolveByModuleId(ctrlId, arch);
            Assert.NotNull(ctrlDef);

            var faultStatesToTest = new List<SupervisionHealthState> { SupervisionHealthState.COMMS_LOSS };
            if (testedWatchdogKinds.Add(ctrlDef!.Kind))
            {
                faultStatesToTest.Add(SupervisionHealthState.WATCHDOG_FAULT);
            }

            foreach (var faultState in faultStatesToTest)
            {
                var faultedHealth = baseSnap.SystemHealth
                    .Select(h => string.Equals(h.ModuleId, ctrlDef.SupervisionModuleId, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(h.ModuleId, ctrlDef.ControllerModuleId, StringComparison.OrdinalIgnoreCase)
                        ? h with { HealthState = faultState }
                        : h)
                    .ToList();

                // Ensure the fault actually matched a supervised SystemHealth record
                Assert.Contains(faultedHealth, h => h.HealthState == faultState);

                var degradedSnap = baseSnap with { SystemHealth = faultedHealth };
                var degradedSensors = ScadaSensorStatusBuilder.BuildAllSensors(degradedSnap);

                var childIds = group.Select(static s => s.SensorId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var sensor in degradedSensors)
                {
                    if (childIds.Contains(sensor.SensorId))
                    {
                        Assert.Equal(faultState, sensor.ControllerHealthState);
                        if (!sensor.HardwareFaultActive && sensor.RebootTicksRemaining == 0)
                        {
                            Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, sensor.HealthLevel);
                            Assert.Equal("COMMS LOSS", sensor.StatusLabel);
                            Assert.Equal(0, sensor.LatencyMs);
                            Assert.Contains("COMMS LOSS", sensor.CurrentValueDisplay, StringComparison.OrdinalIgnoreCase);
                            Assert.True(double.IsNaN(sensor.CurrentNumericValue), $"[{mapId}] Faulted child sensor '{sensor.SensorId}' must report NaN, got {sensor.CurrentNumericValue}.");
                        }
                    }
                    else
                    {
                        var orig = baseSensors.Single(b => b.SensorId == sensor.SensorId);
                        Assert.True(
                            orig.HealthLevel == sensor.HealthLevel,
                            $"[{mapId}] Faulting '{ctrlId}' ({faultState}) unexpectedly leaked HealthLevel change onto sibling sensor '{sensor.SensorId}' (controller '{sensor.ControllerModuleId}'): expected {orig.HealthLevel}, got {sensor.HealthLevel}.");
                        Assert.True(
                            orig.ControllerHealthState == sensor.ControllerHealthState,
                            $"[{mapId}] Faulting '{ctrlId}' ({faultState}) unexpectedly leaked ControllerHealthState onto sibling sensor '{sensor.SensorId}' (controller '{sensor.ControllerModuleId}'): expected {orig.ControllerHealthState}, got {sensor.ControllerHealthState}.");
                    }
                }
            }
        }
    }

    [Fact]
    public async Task NonSensorOperationalAndSafetyAlarms_AreNeverSilenciableOnAnySensor()
    {
        var snap = await BuildSteppedSnapshotAsync("nebraska-great-plains");
        var sensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);

        string[] forbiddenNonSensorCodes =
        [
            "LOTO-101", "LOTO-201", "LOTO-202", "LOTO-203", "LOTO-401",
            "BRAKE-201", "EMERG-203", "EMERG-401", "WO-200",
            "WX-101", "WX-203", "PLC-402", "SYS-401", "SENS-301",
            "POL-102", "SAR-102", "USCG-102", "OPS-301", "OPS-401", "MAINT-105"
        ];

        foreach (var sensor in sensors)
        {
            foreach (string code in forbiddenNonSensorCodes)
            {
                Assert.False(
                    SensorOemAlertCatalog.CanSilence(sensor.SensorId, code),
                    $"Non-sensor operational alarm '{code}' must NEVER be silenciable on sensor '{sensor.SensorId}'.");
            }
        }
    }

    [Fact]
    public async Task RepresentativeUpperBound_LowerBound_AndFaultedSensors_TransitionCleanlyAcrossHealthLevels()
    {
        var baseSnap = await BuildSteppedSnapshotAsync("nebraska-great-plains");
        var t0 = baseSnap.TurbineFleet.Turbines[0];

        // 1. Upper-bound sensors (Gearbox vibration, Brake temp, Oil debris) -> WARNING then CRITICAL
        var warnTurbine = t0 with
        {
            Telemetry = t0.SafeTelemetry with
            {
                GearboxVibrationMmS = 3.2,
                BrakeDiscTempC = 125.0,
                OilDebrisPpm = 58.0
            }
        };
        var critTurbine = t0 with
        {
            Telemetry = t0.SafeTelemetry with
            {
                GearboxVibrationMmS = 6.5,
                BrakeDiscTempC = 195.0,
                OilDebrisPpm = 120.0
            }
        };

        var warnSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines = baseSnap.TurbineFleet.Turbines.Select((t, i) => i == 0 ? warnTurbine : t).ToList()
            },
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                // Lower-bound sensor: BESS SOC < 20% -> WARNING
                BessSocPct = 15.0
            }
        };
        var critSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines = baseSnap.TurbineFleet.Turbines.Select((t, i) => i == 0 ? critTurbine : t).ToList()
            },
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                // Lower-bound sensor: BESS SOC < 10% -> CRITICAL; Grid Blackout -> POI Hz CRITICAL
                BessSocPct = 5.0,
                UtilityBlackoutActive = true
            }
        };

        Assert.Equal(ScadaSensorHealthLevel.WARNING, ScadaSensorStatusBuilder.FindSensorById(warnSnap, $"{t0.TurbineId}-CMS-VIB")!.HealthLevel);
        Assert.Equal(ScadaSensorHealthLevel.WARNING, ScadaSensorStatusBuilder.FindSensorById(warnSnap, $"{t0.TurbineId}-BRK-TEMP")!.HealthLevel);
        Assert.Equal(ScadaSensorHealthLevel.WARNING, ScadaSensorStatusBuilder.FindSensorById(warnSnap, "BES-001-SYS-SOC")!.HealthLevel);

        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, ScadaSensorStatusBuilder.FindSensorById(critSnap, $"{t0.TurbineId}-CMS-VIB")!.HealthLevel);
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, ScadaSensorStatusBuilder.FindSensorById(critSnap, $"{t0.TurbineId}-BRK-TEMP")!.HealthLevel);
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, ScadaSensorStatusBuilder.FindSensorById(critSnap, "BES-001-SYS-SOC")!.HealthLevel);
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, ScadaSensorStatusBuilder.FindSensorById(critSnap, "SUB-001-POI-HZ")!.HealthLevel);

        // 2. Individual sensor Hardware Fault, Soft Glitch, and Reboot overlay precedence
        var baseUnitSensors = SensorCatalog.EnsureAllTurbineSensors(t0.Sensors, t0.TurbineId, t0.Archetype, 1);
        var mutatedSensors = baseUnitSensors.Select(s => s.SensorId switch
        {
            var id when id == $"{t0.TurbineId}-CMS-VIB" => s with { HardwareFaultActive = true },
            var id when id == $"{t0.TurbineId}-BRK-TEMP" => s with { SoftGlitchActive = true },
            var id when id == $"{t0.TurbineId}-BRK-WEAR" => s with { RebootTicksRemaining = 3 },
            _ => s
        }).ToList();

        var overlaySnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines = baseSnap.TurbineFleet.Turbines
                    .Select((t, i) => i == 0 ? t with { Sensors = mutatedSensors } : t)
                    .ToList()
            }
        };

        var hwFaultItem = ScadaSensorStatusBuilder.FindSensorById(overlaySnap, $"{t0.TurbineId}-CMS-VIB")!;
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, hwFaultItem.HealthLevel);
        Assert.Equal("HW FAULT", hwFaultItem.StatusLabel);
        Assert.Equal(0, hwFaultItem.LatencyMs);

        var glitchItem = ScadaSensorStatusBuilder.FindSensorById(overlaySnap, $"{t0.TurbineId}-BRK-TEMP")!;
        Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, glitchItem.HealthLevel);
        Assert.Equal("TIMEOUT", glitchItem.StatusLabel);

        var rebootItem = ScadaSensorStatusBuilder.FindSensorById(overlaySnap, $"{t0.TurbineId}-BRK-WEAR")!;
        Assert.Equal(ScadaSensorHealthLevel.WARNING, rebootItem.HealthLevel);
        Assert.Equal("REBOOTING", rebootItem.StatusLabel);
    }

    [Fact]
    public async Task DeterministicSensorCatalogDescriptorSignature_RemainsStableAcrossRepeatedBuilds()
    {
        // Structural snapshot parity helper: guarantees deterministic sensor descriptor identity,
        // thresholds, units, 4-tier bindings, and OEM alert specs across identical ticks (BL-135 Phase 1 guardrail).
        var snapA = await BuildSteppedSnapshotAsync("nebraska-great-plains", includePoiDlr: true);
        var snapB = await BuildSteppedSnapshotAsync("nebraska-great-plains", includePoiDlr: true);

        string sigA = ComputeStructuralSignature(snapA);
        string sigB = ComputeStructuralSignature(snapB);
        Assert.Equal(sigA, sigB);

        // Also assert stable baseline counts on key map profiles so Phase 1 migration cannot silently drop sensors.
        var neSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapA);
        var nvSensors = ScadaSensorStatusBuilder.BuildAllSensors(await BuildSteppedSnapshotAsync("nevada-mojave-desert"));
        var vaSensors = ScadaSensorStatusBuilder.BuildAllSensors(await BuildSteppedSnapshotAsync("virginia-atlantic-offshore"));
        var caSensors = ScadaSensorStatusBuilder.BuildAllSensors(await BuildSteppedSnapshotAsync("california-coastal-basin"));

        Assert.True(nvSensors.Count >= 26, $"Nevada Greenfield weather/site sensor baseline unexpectedly dropped: {nvSensors.Count}");
        Assert.True(neSensors.Count >= nvSensors.Count + (6 * 25), $"Nebraska sensor baseline unexpectedly dropped: {neSensors.Count}");
        Assert.True(vaSensors.Count >= nvSensors.Count + (4 * 25), $"Virginia Offshore sensor baseline unexpectedly dropped: {vaSensors.Count}");
        Assert.True(caSensors.Count >= nvSensors.Count + (18 * 25), $"California Legacy sensor baseline unexpectedly dropped: {caSensors.Count}");
    }

    // BL-135 Wave 1D updated Turbine counts/hashes for two intentional bug fixes (all other 53 turbine sensors
    // verified 100% byte-for-byte identical prior to enabling both fixes):
    // 1. {uid}-YAW-ERR now reads canonical Math.Abs(tel.YawErrorDeg) matching TurbineSubsystemsEngine (YAW-405).
    // 2. ScadaSensorStatusBuilder.Turbine now reads unit.Sensors directly (BuildHealthMapFast) instead of calling
    //    EnsureAllTurbineSensors(..., capabilities: null), stopping ghost sensors on Direct-Drive (-2 NE, -4 VA)
    //    and legacy passive-vent California models (-42 CA).
    // 3. BL-135 Wave 3A made PlantBessGridState.SystemAvgTempC a [JsonIgnore] computed rollup over BessRacks[]
    //    (falling back to BessRackTempC when 0 racks are built on greenfield nevada-mojave-desert; all 4-rack maps
    //    remain 100% byte-for-byte identical).
    // 4. BL-120 + BL-133 added 7 single-value UPS/ATS/GEN sensors (UPS-001-OUT-V/SOC/CHG-A/INV-T,
    //    ATS-001-BUS-V/STATE, GEN-001-OUT-V) on established maps (+7: 97->104, 98->105) and filtered
    //    unbuilt greenfield equipment out of Nevada Tier 0 (49->0, zero orphan plant sensors).
    // 5. Expanded BESS thermal loop & live temperature-dependent RTE physics updated established-map plant
    //    sensor values (coolant flow % / rack baseline temp) with identical sensor counts (104/105) and
    //    zero weather/turbine hash drift.
    // 6. Fixed BES-1xx-COOL-FLW false WARNING in STANDBY by lowering thresholds (60/30 -> 45/25) and adding
    //    mode-aware ONLINE status labels (OFF / LOTO / ISOLATED); zero weather, turbine, or count changes.
    // 7. BL-134 Step 1A unified geometric YawErrorDeg (YawAngleDeg - WindDirectionDeg, removing synthetic random
    //    jitter) and rate-limited deadband yaw tracking updated established-map {uid}-YAW-ERR / {uid}-YAW-TWIST
    //    turbine readings with identical sensor counts (310, 212, 0, 876) and zero weather or plant hash drift.
    // 8. BL-111 Step 2A added 2 universal single-value Format-A sensors per turbine under {uid}-PLC-YAWN
    //    ({uid}-YAW-BRK-DEP in mm with YAW-206/406, {uid}-YAW-MOT-TMP in °C with YAW-207/407):
    //    +12 NE (310->322), +8 VA (212->220), +36 CA (876->912), zero weather/plant hash drift.
    // 9. BL-111 Step 2B active yaw motor thermal dynamics updated established-map {uid}-YAW-MOT-TMP readings
    //    on Tick 1 with identical sensor counts (322, 220, 0, 912) and zero weather or plant hash drift.
    // 10. Aligned XFMR-401 (>= 95.0 -> >= 105.0 °C), XFMR-402 (>= 250 -> >= 350 ppm H₂), and {uid}-ICE-DET
    //     thresholds + ICE-201/ICE-401 (>= 25/60 % -> >= 20/45 %) to match engine trigger limits; zero weather
    //     hash or sensor count changes.
    // 11. BL-156 normalized all Tier-4 sensor DisplayName/ResolveDisplayName strings across Turbine, Plant/BESS,
    //     and Weather/Security descriptors to canonical Format A (<Component> <Measured Quantity> <Instrument>)
    //     with zero redundant asset-ID or unit suffixes; identical sensor counts (26, 104/105, 322/220/0/912).
    // 12. BL-170 added 2 single-value Format-A weather sensors under MET-001-RTU (MET-001-SMOKE -> WX-209,
    //     MET-001-DUST -> WX-208: 26->28 across all maps), added WX-204/WX-404/WX-205 to MET-001-TEMP, and
    //     added MOIST-201 to {uid}-MOIST-PRB (turbine/plant sensor counts unchanged).
    // 13. BL-137 & BL-114 added 6 capability-gated Format-A turbine sensors (GBX-CFLW, GBX-CFAN, CONV-PBAR,
    //     CONV-PRUN, CTOP-DT, GBRG-RTD): +28 NE (322->350), +14 VA (220->234), +62 CA (912->974),
    //     0 NV (greenfield); weather and plant hashes unchanged.
    // 14. Added AlertName and standardized comparison-operator Trigger Value ConditionDisplay across all
    //     119 OEM alert definitions (displayed in SensorDetailWindow Monitors & Thresholds tab);
    //     all sensor counts unchanged (28, 104/105, 350/234/0/974).
    // 15. Added 3 fact-based thermal derate WARNING OEM alerts on existing turbine sensors (THERM-202 on
    //     STAT-RTD, CONV-203 on CONV-TMP, THERM-203 on NAC-ENV); all sensor counts unchanged
    //     (28, 104/105, 350/234/0/974); weather and plant hashes unchanged.
    // 16. Track 1 + Track 2 startup alignment & seeded randomization: 06:00 AM diurnal wind direction,
    //     real yaw-error aerodynamics, randomized cable twists, pre-Day-1 inspection windows, and GEN-001
    //     startup neglect stats; all sensor counts unchanged (28, 104/105, 350/234/0/974).
    // 17. BL-108 calibrated per-turbine rotor acoustic dB(A) telemetry formula (TUR-XXX-ROTOR-ACOUST);
    //     all sensor counts, weather hashes, and plant hashes unchanged (28, 104/105, 350/234/0/974).
    // 18. Real-world wind/layout realignment across CA (NNE-SSW ridges), VA (cardinal grid), NE (190 deg
    //     S/SSW prevailing & flat E-W rows), MI (inland NNE-SSW tiers), and NV (NW-SE mesa rows); all
    //     sensor counts unchanged (28, 104/105, 350/234/0/974), updated live numeric hashes for NE/CA.
    // 19. BL-177 switched California starter BESS yard from 4x 3 MWh racks to 6x aged Generac 1 MWh bays
    //     (+24 single-value BES-105/BES-106 rack sensors: CA plant count 104->128; other maps unchanged).
    // 20. BL-182 replaced hardcoded 15.3/11.2 RPMs with per-model OEM rotorPhysics curves & RK2 dynamics;
    //     all sensor counts, weather hashes, and plant hashes unchanged (28, 104/105/128, 350/234/0/974).
    // 21. BL-183 updated IEEE C57.91 load-coupled transformer oil thermal target, BESS PCS IGBT / exterior
    //     camera surface temperature formulas, and turbine exponential thermal inertia; all sensor counts
    //     and weather hashes unchanged (28, 104/105/128, 350/234/0/974).
    // 22. Scaled main XFMR thermal load base from hardcoded 24.0 MW to Math.Max(24.0, TotalFleetRatedMw);
    //     all sensor counts, weather hashes, and turbine hashes unchanged while NE/VA/CA plant hashes
    //     reflect accurate rated transformer load ratios.
    // 23. BL-184 aligned ROTOR-501 OEM sensor alert severity (CRITICAL -> EMERGENCY) to match engine
    //     ALT_TURB_ROTOR_OVERSPEED_EMERGENCY; all sensor counts, weather hashes, and plant hashes unchanged.
    [Theory]
    [InlineData("nebraska-great-plains", false, 28, "72247D66014B240FDA58C8D6ACD5A7C975BB6ADB4C432C4B098B61E7B9A314D1", 104, "55296932DD0CFA5D997BE8B06F15CD81FEA45D5A1332F7531F0F8AD770246A2B", 350, "88C025960DECF155846C34C9F43930394C01A6A79BFD0714F191CE03305D8427")]
    [InlineData("nebraska-great-plains", true, 28, "72247D66014B240FDA58C8D6ACD5A7C975BB6ADB4C432C4B098B61E7B9A314D1", 105, "50B243EE3198711465ECA89620DDB2A4F5D34E81B23F061012EFD98784F9CC59", 350, "88C025960DECF155846C34C9F43930394C01A6A79BFD0714F191CE03305D8427")]
    [InlineData("virginia-atlantic-offshore", false, 28, "055495D25BA955F332A535AE523391668A9FB050DF5B9EA8CE6858326904A55A", 104, "5A7479049DD0E01046C270F5B927472189E8FE044AAFD589706D76F111D0183B", 234, "24F88EC0318F78727A9B88DC4369ED9F6F6F53810283EEC194679C7667A622E6")]
    [InlineData("nevada-mojave-desert", false, 28, "3A9D013288B84F1ADC13429533F0ABEF55F6B9F1F8038FF9D340351B38A9D005", 0, "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", 0, "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855")]
    [InlineData("california-coastal-basin", false, 28, "146C8348CACDC1B2D3617933100B116ED9355FDD1978EA52FF8ABBEA9F7CD765", 128, "9DEBE9A194754C8D543BA0669DAE8ED9A1D97D5DFAC825441DFDCB49F8DB7649", 974, "B57B75B04C3DFE2C2F9271A1554F2AF7B8BE5021941132AFBAEA6104AC2F2886")]
    public async Task GoldenPerFamilySensorParityBaseline_LocksAllEmittedMetadataReadingsAndOemAlerts(
        string mapId,
        bool includePoiDlr,
        int expectedWeatherCount,
        string expectedWeatherHash,
        int expectedPlantCount,
        string expectedPlantHash,
        int expectedTurbineCount,
        string expectedTurbineHash)
    {
        var snap = await BuildSteppedSnapshotAsync(mapId, includePoiDlr);
        var all = ScadaSensorStatusBuilder.BuildAllSensors(snap);

        var weatherSensors = all.Where(static s => s.OwnerEngine == EngineId.WEATHER_SITE).ToList();
        var plantSensors = all.Where(static s => s.OwnerEngine == EngineId.PLANT_BESS_GRID).ToList();
        var turbineSensors = all.Where(static s => s.OwnerEngine == EngineId.TURBINE_SUBSYSTEMS).ToList();

        Assert.Equal(all.Count, weatherSensors.Count + plantSensors.Count + turbineSensors.Count);

        string weatherHash = ComputeFullParitySignature(weatherSensors);
        string plantHash = ComputeFullParitySignature(plantSensors);
        string turbineHash = ComputeFullParitySignature(turbineSensors);

        Assert.Equal(expectedWeatherCount, weatherSensors.Count);
        Assert.True(expectedWeatherHash == weatherHash, $"[{mapId}] Weather hash mismatch. Expected={expectedWeatherHash} Actual={weatherHash}");
        Assert.Equal(expectedPlantCount, plantSensors.Count);
        Assert.True(expectedPlantHash == plantHash, $"[{mapId}] Plant hash mismatch. Expected={expectedPlantHash} Actual={plantHash}");
        Assert.Equal(expectedTurbineCount, turbineSensors.Count);
        Assert.True(expectedTurbineHash == turbineHash, $"[{mapId}] Turbine hash mismatch. Expected={expectedTurbineHash} Actual={turbineHash}");
    }

    private static string ComputeFullParitySignature(IReadOnlyList<ScadaSensorStatusItem> sensors)
    {
        var catalog = WindPark.Adapters.Catalog.MessageCatalog.Default;
        var sb = new StringBuilder();
        foreach (var s in sensors.OrderBy(static x => x.SensorId, StringComparer.OrdinalIgnoreCase))
        {
            var oems = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId)
                .OrderBy(static o => o.AlarmCode, StringComparer.OrdinalIgnoreCase)
                .Select(o =>
                {
                    string alertName = catalog.FormatTitle(o.MessageId) ?? string.Empty;
                    string desc = catalog.FormatDetail(o.MessageId) ?? string.Empty;
                    return $"{o.AlarmCode}:{o.Severity}:{alertName}:{o.ConditionDisplay}:{desc}";
                });
            sb.Append(s.SensorId).Append('|')
              .Append(s.HostEntityId).Append('|')
              .Append(s.ComponentKey).Append('|')
              .Append(s.ComponentDisplay).Append('|')
              .Append(s.LocationDisplay).Append('|')
              .Append(s.ControllerModuleId).Append('|')
              .Append(s.ControllerDisplayName).Append('|')
              .Append(s.OwnerEngine).Append('|')
              .Append(s.Category).Append('|')
              .Append(s.SensorName).Append('|')
              .Append(s.Unit).Append('|')
              .Append(s.WarningThreshold.ToString("G17", CultureInfo.InvariantCulture)).Append('|')
              .Append(s.CriticalThreshold.ToString("G17", CultureInfo.InvariantCulture)).Append('|')
              .Append(s.ThresholdIsLowerBound).Append('|')
              .Append(s.ExpectedLifespanDays).Append('|')
              .Append(s.IsCriticalControlSensor).Append('|')
              .Append(s.HighMechanicalStrain).Append('|')
              .Append(s.StrainDescription).Append('|')
              .Append(s.RecommendedServiceIntervalDays).Append('|')
              .Append(s.HealthLevel).Append('|')
              .Append(s.StatusLabel).Append('|')
              .Append(s.LatencyMs).Append('|')
              .Append(s.LatencyDisplay).Append('|')
              .Append(s.CurrentNumericValue.ToString("G17", CultureInfo.InvariantCulture)).Append('|')
              .Append(s.CurrentValueDisplay).Append('|')
              .AppendLine(string.Join(",", oems));
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    private static string ComputeStructuralSignature(ScadaSnapshot snap)
    {
        var catalog = WindPark.Adapters.Catalog.MessageCatalog.Default;
        var sb = new StringBuilder();
        foreach (var s in ScadaSensorStatusBuilder.BuildAllSensors(snap).OrderBy(static x => x.SensorId, StringComparer.OrdinalIgnoreCase))
        {
            var oems = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId)
                .OrderBy(static o => o.AlarmCode, StringComparer.OrdinalIgnoreCase)
                .Select(o => $"{o.AlarmCode}:{o.Severity}:{catalog.FormatTitle(o.MessageId) ?? string.Empty}:{o.ConditionDisplay}");
            sb.AppendLine($"{s.SensorId}|{s.HostEntityId}|{s.ComponentKey}|{s.ControllerModuleId}|{s.Category}|{s.SensorName}|{s.Unit}|{s.WarningThreshold:G17}|{s.CriticalThreshold:G17}|{s.ThresholdIsLowerBound}|{s.HealthLevel}|{s.StatusLabel}|{s.CurrentValueDisplay}|{string.Join(",", oems)}");
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    [Fact]
    public void AllOemAlerts_AcrossAllDescriptors_HaveAlertNameAndStandardComparisonTriggerValue()
    {
        string[] validPrefixes = [">= ", "<= ", "> ", "< ", "= "];
        var allDescriptors = TurbineSensorDescriptors.All
            .Cast<SensorDescriptorBase>()
            .Concat(PlantAndBessSensorDescriptors.PlantSingletonSensors)
            .Concat(PlantAndBessSensorDescriptors.BessRackSensors)
            .Concat(WeatherAndSecuritySensorDescriptors.All)
            .ToList();

        var catalog = WindPark.Adapters.Catalog.MessageCatalog.Default;
        int alertCount = 0;
        foreach (var desc in allDescriptors)
        {
            foreach (var oem in desc.OemAlerts)
            {
                alertCount++;
                Assert.False(string.IsNullOrWhiteSpace(oem.MessageId), $"[{desc.Key}/{oem.AlarmCode}] Missing MessageId.");
                string? alertName = catalog.FormatTitle(oem.MessageId);
                string? alertDesc = catalog.FormatDetail(oem.MessageId);
                Assert.False(string.IsNullOrWhiteSpace(alertName), $"[{desc.Key}/{oem.AlarmCode}] Missing catalog titleTemplate for {oem.MessageId}.");
                Assert.False(string.IsNullOrWhiteSpace(alertDesc), $"[{desc.Key}/{oem.AlarmCode}] Missing catalog detailTemplate for {oem.MessageId}.");
                Assert.False(
                    alertName!.StartsWith(">=", StringComparison.Ordinal)
                    || alertName.StartsWith("<=", StringComparison.Ordinal)
                    || alertName.StartsWith('>')
                    || alertName.StartsWith('<')
                    || alertName.StartsWith('='),
                    $"[{desc.Key}/{oem.AlarmCode}] AlertName '{alertName}' should not start with a comparison operator.");
                Assert.False(alertName.Contains('—'), $"[{desc.Key}/{oem.AlarmCode}] AlertName must not contain em-dashes.");
                Assert.True(
                    validPrefixes.Any(p => oem.ConditionDisplay.StartsWith(p, StringComparison.Ordinal)),
                    $"[{desc.Key}/{oem.AlarmCode}] ConditionDisplay '{oem.ConditionDisplay}' must start with a standard comparison operator (>=, <=, >, <, =).");
                Assert.True(
                    oem.ConditionDisplay.Any(char.IsDigit),
                    $"[{desc.Key}/{oem.AlarmCode}] ConditionDisplay '{oem.ConditionDisplay}' must include a numeric trigger value.");
            }
        }

        Assert.True(alertCount >= 115, $"Expected all OEM alerts audited, saw {alertCount}.");
    }
}
