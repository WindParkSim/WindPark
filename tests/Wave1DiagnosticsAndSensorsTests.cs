using System.Text.Json;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class Wave1DiagnosticsAndSensorsTests
{
    private static SimulationOrchestrator CreateOrchestrator(ulong seed, SimulationWorldState? customWorld = null)
    {
        var world = customWorld ?? TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        return new SimulationOrchestrator(seed, 1, world, engines, enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task DebugDiagnostics_AreStrictlyBlocked_WhenDebugUiIsDisabled()
    {
        await using var orch = CreateOrchestrator(61001UL);
        await using var session = new SimulationSessionHost(
            "Production Mode",
            orch,
            debugUiEnabled: false);

        Assert.False(session.DebugUiEnabled);
        Assert.Null(session.GetDebugHiddenDiagnostics());
        Assert.Null(session.ExportDebugDiagnosticDump(Path.GetTempPath()));

        long tickBefore = session.CurrentSnapshot.Tick;
        var afterJump = await session.DebugJumpTicksAsync(60);
        Assert.Equal(tickBefore, afterJump.Tick);
    }

    [Fact]
    public async Task DebugToolbox_TimeJumpSensorInjectionOverridesInspectorAndDump_WorkCleanlyWithDebugUi()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"windpark-diag-test-{Guid.NewGuid():N}");
        try
        {
            await using var orch = CreateOrchestrator(61002UL);
            await using var session = new SimulationSessionHost(
                "Debug Toolbox Session",
                orch,
                debugUiEnabled: true);

            // 1. Deterministic Time Jump (+60 ticks = +1 game hour)
            var jumped = await session.DebugJumpTicksAsync(60);
            Assert.Equal(60, jumped.Tick);

            // 2. Sensor Fault & Heal Injection across Turbine & Plant engines
            var glitchRes = session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-sens-1",
                IssuedAtTick: jumped.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                CommandType: CommandType.DEBUG_SET_SENSOR_STATE,
                Payload: new Dictionary<string, string>
                {
                    ["sensorId"] = "TUR-001-NAC-ANEM",
                    ["action"] = "FAIL"
                }));
            Assert.True(glitchRes.IsValid);

            var econRes = session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-econ-1",
                IssuedAtTick: jumped.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: null,
                CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
                Payload: new Dictionary<string, string>
                {
                    ["action"] = "ADD_CASH",
                    ["value"] = "500000"
                }));
            Assert.True(econRes.IsValid);

            var socRes = session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-soc-1",
                IssuedAtTick: jumped.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: null,
                CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
                Payload: new Dictionary<string, string>
                {
                    ["action"] = "SET_BESS_SOC",
                    ["value"] = "91"
                }));
            Assert.True(socRes.IsValid);

            double cashBefore = session.CurrentSnapshot.PlantBessGrid.CashBalanceUsd;
            var stepped = await session.StepOnceAsync();

            var anemSensor = ScadaSensorStatusBuilder.FindSensorById(stepped, "TUR-001-NAC-ANEM");
            Assert.NotNull(anemSensor);
            Assert.True(anemSensor!.HardwareFaultActive);
            Assert.Equal(0.0, anemSensor.HealthPct);
            Assert.True(stepped.PlantBessGrid.CashBalanceUsd > cashBefore + 490_000.0);
            Assert.Equal(91.0, stepped.PlantBessGrid.BessSocPct, 1);

            // 3. Heal sensor + verify Hidden Inspector & Export Dump
            session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-sens-heal",
                IssuedAtTick: stepped.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                CommandType: CommandType.DEBUG_SET_SENSOR_STATE,
                Payload: new Dictionary<string, string>
                {
                    ["sensorId"] = "TUR-001-NAC-ANEM",
                    ["action"] = "HEAL"
                }));
            var healedSnap = await session.StepOnceAsync();
            var healedAnem = ScadaSensorStatusBuilder.FindSensorById(healedSnap, "TUR-001-NAC-ANEM");
            Assert.NotNull(healedAnem);
            Assert.False(healedAnem!.HardwareFaultActive);
            Assert.Equal(100.0, healedAnem.HealthPct, 1);

            // 3b. Non-responding sensor reports TIMEOUT (never GLITCH) and non-hand-holding SENS-201 alert text
            session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-sens-timeout",
                IssuedAtTick: healedSnap.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                CommandType: CommandType.DEBUG_SET_SENSOR_STATE,
                Payload: new Dictionary<string, string>
                {
                    ["sensorId"] = "TUR-001-NAC-ANEM",
                    ["action"] = "GLITCH"
                }));
            var timeoutSnap = await session.StepOnceAsync();
            var timeoutAnem = ScadaSensorStatusBuilder.FindSensorById(timeoutSnap, "TUR-001-NAC-ANEM");
            Assert.NotNull(timeoutAnem);
            Assert.Equal("TIMEOUT", timeoutAnem!.StatusLabel);
            Assert.Equal("COMMS TIMEOUT", timeoutAnem.CurrentValueDisplay);
            Assert.DoesNotContain("GLITCH", timeoutAnem.StatusLabel, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Try", timeoutAnem.CurrentValueDisplay, StringComparison.OrdinalIgnoreCase);

            var sens201 = timeoutSnap.ActiveAlarms.FirstOrDefault(a => a.AlarmCode == "SENS-201");
            Assert.NotNull(sens201);
            string sens201Summary = MessageCatalog.Default.FormatSummary(sens201!);
            Assert.NotEqual(sens201!.MessageId, sens201Summary);
            Assert.DoesNotContain("glitch", sens201Summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Try remote", sens201Summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("dispatch inspection", sens201Summary, StringComparison.OrdinalIgnoreCase);

            // 4. Hidden Diagnostics Inspector returns internal Chaos & hidden properties ONLY in debug mode
            var diag = session.GetDebugHiddenDiagnostics();
            Assert.NotNull(diag);
            Assert.Equal(timeoutSnap.Tick, diag!.Tick);
            Assert.NotEmpty(diag.HiddenProperties);
            Assert.NotEmpty(diag.HiddenSensors);

            // Verify ScadaSnapshot itself still contains ZERO Chaos Firewall tokens!
            string scadaJson = JsonSerializer.Serialize(timeoutSnap);
            Assert.DoesNotContain("ChaosInternal", scadaJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HiddenProperties", scadaJson, StringComparison.OrdinalIgnoreCase);

            // 5. Export Diagnostic Dump writes valid JSON file
            string? dumpPath = session.ExportDebugDiagnosticDump(tempDir);
            Assert.False(string.IsNullOrWhiteSpace(dumpPath));
            Assert.True(File.Exists(dumpPath));
            using var parsed = JsonDocument.Parse(File.ReadAllText(dumpPath!));
            Assert.True(parsed.RootElement.TryGetProperty("hiddenDiagnostics", out _));
            Assert.True(parsed.RootElement.TryGetProperty("worldState", out _));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DebugWorkforceOverride_CompletesActiveWorkOrdersAndClearsCrewFatigue()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var fatiguedRoster = DispatchCatalog.CreateInitialCrewRoster(DispatchCatalog.LoadDefault())
            .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? c with { FatiguePct = 12.0, Status = CrewOperationalStatus.CREW_REST, CooldownTicksRemaining = 240 }
                : c)
            .ToList();
        var customWorld = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with
            {
                CrewFatiguePct = 12.0,
                CrewRoster = fatiguedRoster
            }
        };

        await using var orch = CreateOrchestrator(61003UL, customWorld);
        await using var session = new SimulationSessionHost("Workforce Debug", orch, debugUiEnabled: true);

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-wf-clear",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_WORKFORCE_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "CLEAR_FATIGUE_AND_COOLDOWNS" }));

        var snap = await session.StepOnceAsync();
        Assert.Equal(100.0, snap.WorkEmergency.CrewFatiguePct, 1);
        var alpha = snap.WorkEmergency.CrewRoster!.First(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        Assert.Equal(CrewOperationalStatus.NOMINAL, alpha.Status);
        Assert.Equal(0, alpha.CooldownTicksRemaining);
    }

    [Fact]
    public async Task Bl040Phase1_ExpandedBess4RackAndSubstationSensors_ProjectBackfillAndTrackLiveTelemetry()
    {
        // Simulate an older save containing ONLY the 2 legacy plant sensors with custom aged health!
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var legacyPlantSensors = new List<SensorHealthRecord>
        {
            SensorCatalog.CreateDefaultPlantSensors(1).First(s => s.SensorId == "SUB-001-POI-MW") with { HealthPct = 77.5, LastServicedDay = 12 },
            SensorCatalog.CreateDefaultPlantSensors(1).First(s => s.SensorId == "BES-001-SYS-SOC") with { HealthPct = 81.0, LastServicedDay = 9 }
        };
        var initial = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.DISCHARGE_FIRM,
                SensorHealth = legacyPlantSensors
            }
        };

        await using var orch = CreateOrchestrator(61004UL, initial);
        await using var session = new SimulationSessionHost("BL-040 Phase 1 Test", orch, debugUiEnabled: true);

        var snap = await session.StepOnceAsync();

        // Legacy sensors preserved; all single-value plant/substation/BESS system sensors + 12 sensors × 4 racks automatically backfilled!
        int expectedPlantCount = SensorCatalog.CreateDefaultPlantSensors(1).Count + (4 * 12);
        Assert.Equal(expectedPlantCount, snap.PlantBessGrid.SensorHealth!.Count);
        var legacyPoi = snap.PlantBessGrid.SensorHealth.First(s => s.SensorId == "SUB-001-POI-MW");
        Assert.Equal(12, legacyPoi.LastServicedDay);
        Assert.True(legacyPoi.HealthPct is > 75.0 and <= 77.5);

        // Verify key single-value BESS System, 4-Rack & Substation sensors are projected with proper locations & live history.
        string[] expectedIds =
        [
            "BES-001-SYS-CAP",
            "BES-001-SYS-STORED",
            "BES-001-SYS-SOC",
            "BES-001-SYS-CHG-A",
            "BES-001-SYS-DIS-A",
            "BES-001-SYS-TEMP",
            "BES-001-SYS-VOLT",
            "BES-101-VOLT",
            "BES-101-TEMP",
            "BES-101-STORED",
            "BES-101-CAP",
            "BES-101-CHG-A",
            "BES-101-DIS-A",
            "BES-101-INV-TMP",
            "BES-101-CHGR-TMP",
            "BES-101-CELL-HLTH",
            "BES-101-CELL-DV",
            "BES-101-CYCLES",
            "BES-101-COOL-FLW",
            "BES-102-CELL-DV",
            "BES-103-CELL-DV",
            "BES-104-CELL-DV",
            "BES-001-PCS-PF",
            "BES-001-OFFGAS-H2",
            "BES-001-OFFGAS-CO",
            "BES-001-HVAC-TMP",
            "BES-001-DC-IMD",
            "SUB-001-XFMR-OIL",
            "SUB-001-XFMR-DGA",
            "SUB-001-BRK-SF6",
            "SUB-001-POI-SYNC",
            "FDR-001-PWR",
            "FDR-001-CURR",
            "FDR-002-PWR",
            "FDR-002-CURR",
            "SUB-001-DC-125V",
            "GEN-001-AUX-DSL",
            "SUB-001-PTP-CLK"
        ];

        foreach (string id in expectedIds)
        {
            var found = ScadaSensorStatusBuilder.FindSensorById(snap, id);
            Assert.NotNull(found);
            Assert.True(found!.LatencyMs > 0, $"Expected realistic polling latency for {id}");
            Assert.NotEmpty(session.GetSensorHistory(id));
        }

        var rack2 = ScadaSensorStatusBuilder.FindSensorById(snap, "BES-102-CELL-DV");
        Assert.Equal("BES-102 BESS Rack #2", rack2!.LocationDisplay);
        Assert.True(snap.PlantBessGrid.SafeSubstationTelemetry.BessBankDcCurrentA > 100.0, "Discharging BESS should draw positive DC current");

        // Force blackout onto Backup Diesel and verify diesel fuel gauge drops deterministically.
        double fuelBefore = snap.PlantBessGrid.DieselFuelReservePct;
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-blackout-diesel",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
        var afterBlackout = await session.DebugJumpTicksAsync(20);
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, afterBlackout.PlantBessGrid.AuxBusSource);
        Assert.True(afterBlackout.PlantBessGrid.DieselFuelReservePct < fuelBefore);
    }

    [Fact]
    public async Task TurbineDetailsComponentSensors_All8ItemsHaveMatchingSensors_LegacySavesBackfill_AndPlantSensorsHaveComponentKeys()
    {
        // 1. Verify legacy turbine save (only 2 old sensors with blank ComponentKey) preserves aged health & backfills all 16 canonical turbine sensors.
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var legacyT1Sensors = new List<SensorHealthRecord>
        {
            SensorCatalog.CreateDefaultTurbineSensors("TUR-001", DrivetrainArchetype.GEARED_DFIG, 1)
                .First(s => s.SensorId == "TUR-001-OIL-LVL") with { HealthPct = 74.0, LastServicedDay = 7, ComponentKey = "" },
            SensorCatalog.CreateDefaultTurbineSensors("TUR-001", DrivetrainArchetype.GEARED_DFIG, 1)
                .First(s => s.SensorId == "TUR-001-MOIST-PRB") with { HealthPct = 82.0, LastServicedDay = 5, ComponentKey = "" }
        };

        var updatedTurbines = baseWorld.TurbineFleet.Turbines
            .Select((t, idx) => idx == 0
                ? t with
                {
                    Sensors = legacyT1Sensors,
                    Telemetry = t.SafeTelemetry with { LpsIntact = false, CableTwistTurns = 2.5 }
                }
                : (idx == 1
                    ? t with { Archetype = DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS, Sensors = null }
                    : t))
            .ToList();

        var customWorld = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = updatedTurbines }
        };

        await using var orch = CreateOrchestrator(61005UL, customWorld);
        await using var session = new SimulationSessionHost("Component Sensor Coverage Test", orch, debugUiEnabled: true);
        var snap = await session.StepOnceAsync();

        var t1 = snap.TurbineFleet.Turbines.First(t => t.TurbineId == "TUR-001");
        Assert.Equal(SensorCatalog.CreateDefaultTurbineSensors("TUR-001", DrivetrainArchetype.GEARED_DFIG, 1).Count, t1.Sensors!.Count);
        var legacyOil = t1.Sensors.Single(s => s.SensorId == "TUR-001-OIL-LVL");
        Assert.Equal(7, legacyOil.LastServicedDay);
        Assert.True(legacyOil.HealthPct is > 70.0 and <= 74.0);
        Assert.Equal("drivetrain", legacyOil.ComponentKey);
        Assert.Equal("TUR-001-IO-DRVT", legacyOil.ControllerModuleId);

        // 2. Verify EVERY one of the 8 TurbineDetailWindow component items has >= 1 corresponding sensor for BOTH geared & direct-drive units,
        //    and that filtering by (LocationDisplay, ComponentDisplay) isolates strictly that unit & component.
        string[] turbineComponentKeys = ["drivetrain", "rotor", "generator", "braking", "yaw", "seal", "converter", "cms"];
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);

        foreach (string uid in new[] { "TUR-001", "TUR-002" })
        {
            string expectedLoc = ScadaSensorStatusBuilder.ResolveLocationDisplay(uid);
            foreach (string key in turbineComponentKeys)
            {
                string expectedComp = SensorCatalog.ResolveComponentDisplay(key);
                Assert.NotEqual("General", expectedComp);

                var filtered = allSensors
                    .Where(s => string.Equals(s.LocationDisplay, expectedLoc, StringComparison.OrdinalIgnoreCase)
                             && string.Equals(s.ComponentDisplay, expectedComp, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                Assert.NotEmpty(filtered);
                Assert.All(filtered, s =>
                {
                    Assert.Equal(uid, s.HostEntityId);
                    Assert.Equal(key, s.ComponentKey);
                    Assert.True(s.LatencyMs > 0);
                });
            }
        }

        // 3. Verify live status projection for newly added sensors (LPS fault & yaw twist warning).
        var lpsSensor = allSensors.Single(s => s.SensorId == "TUR-001-LPS-MON");
        Assert.Equal("cms", lpsSensor.ComponentKey);
        Assert.Equal("LPS FAULT", lpsSensor.StatusLabel);
        Assert.Equal(ScadaSensorHealthLevel.WARNING, lpsSensor.HealthLevel);

        var yawSensor = allSensors.Single(s => s.SensorId == "TUR-001-YAW-TWIST");
        Assert.Equal("yaw", yawSensor.ComponentKey);
        Assert.Equal("TWIST WARN", yawSensor.StatusLabel);
        Assert.Equal(ScadaSensorHealthLevel.WARNING, yawSensor.HealthLevel);

        Assert.Contains(allSensors, s => s.SensorId == "TUR-001-ROTOR-ACOUST" && s.ComponentKey == "rotor");
        Assert.Contains(allSensors, s => s.SensorId == "TUR-001-GEN-COOL" && s.ComponentKey == "generator");

        // 4. Verify ALL plant, BESS, substation, feeder, and weather sensors also carry non-empty ComponentKey & ComponentDisplay
        //    for future equipment detail dialogs.
        Assert.All(allSensors, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.ComponentKey), $"Sensor {s.SensorId} missing ComponentKey");
            Assert.False(string.IsNullOrWhiteSpace(s.ComponentDisplay), $"Sensor {s.SensorId} missing ComponentDisplay");
            Assert.NotEqual("General", s.ComponentDisplay);
        });
    }

    [Fact]
    public async Task OemSensorAlertSilencing_SuppressesOnlySilencedSensorAlarm_PersistsAcrossSaves_AndNeverSilencesCoreOrCrewAlarms()
    {
        // 1. Verify OEM monitor catalog distinguishes sensors WITH predefined OEM alerts from sensors WITHOUT OEM monitors.
        var oilOem = SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-OIL-LVL");
        Assert.Contains(oilOem, a => a.AlarmCode == "GEAR-201");
        Assert.Contains(oilOem, a => a.AlarmCode == "GEAR-401");
        Assert.DoesNotContain(oilOem, a => a.AlarmCode == "GEAR-501");

        var vibOem = SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-CMS-VIB");
        Assert.Contains(vibOem, a => a.AlarmCode == "VIB-201");
        Assert.Contains(vibOem, a => a.AlarmCode == "GEAR-501");

        var rainOem = SensorOemAlertCatalog.GetPredefinedAlertsForSensor("MET-001-RAIN");
        Assert.Contains(rainOem, a => a.AlarmCode == "WX-102");
        Assert.Contains(rainOem, a => a.AlarmCode == "WX-201");
        Assert.Contains(rainOem, a => a.AlarmCode == "WX-402");

        var statOem = SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-STAT-RTD");
        Assert.Contains(statOem, a => a.AlarmCode == "THERM-201");
        Assert.Contains(statOem, a => a.AlarmCode == "THERM-401");

        Assert.Empty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-GEN-COOL"));
        Assert.Empty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-NAC-ANEM"));
        Assert.Empty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("BES-101-CELL-DV"));

        // 2. Verify core / crew / LOTO / RTU health alarms can NEVER be silenced.
        Assert.False(SensorOemAlertCatalog.CanSilence("TUR-001-BRK-AUX", "LOTO-202"));
        Assert.False(SensorOemAlertCatalog.CanSilence("TUR-001-OIL-LVL", "SENS-201"));
        Assert.False(SensorOemAlertCatalog.CanSilence("TUR-001-OIL-LVL", "SENS-401"));
        Assert.False(SensorOemAlertCatalog.CanSilence("TUR-001-OIL-LVL", "MAINT-104"));
        Assert.False(SensorOemAlertCatalog.CanSilence("TUR-001-OIL-LVL", "WORK-101"));

        string tempDir = Path.Combine(Path.GetTempPath(), $"windpark-silence-test-{Guid.NewGuid():N}");
        try
        {
            var repo = new WindPark.Persistence.SaveSlotRepository(tempDir);
            await using var orch = CreateOrchestrator(61006UL);
            await using var session = new SimulationSessionHost(
                "OEM Silence Test",
                orch,
                mapId: "nebraska-great-plains",
                saveRepository: repo,
                activeSaveSlotId: "slot-1",
                debugUiEnabled: true);

            Assert.False(session.SetOemSensorAlertSilenced("TUR-001-BRK-AUX", "LOTO-202", true));
            Assert.False(session.SetOemSensorAlertSilenced("TUR-001-OIL-LVL", "SENS-201", true));
            Assert.True(session.SetOemSensorAlertSilenced("TUR-001-OIL-LVL", "GEAR-201", true));
            Assert.True(session.IsOemSensorAlertSilenced("TUR-001-OIL-LVL", "GEAR-201"));
            Assert.False(session.IsOemSensorAlertSilenced("TUR-002-OIL-LVL", "GEAR-201"));

            // 3. Trigger GEAR-201 on TUR-001 (SILENCED -> must NOT appear or slow speed) AND on TUR-002 (NOT silenced -> MUST appear!).
            session.SetSpeedMultiplier(10);
            session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-oil-t1",
                IssuedAtTick: session.CurrentSnapshot.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
                Payload: new Dictionary<string, string> { ["faultType"] = "DRAIN_OIL_LOW" }));

            var afterT1 = await session.StepOnceAsync();
            Assert.DoesNotContain(afterT1.ActiveAlarms, a => a.TargetEntityId == "TUR-001" && a.AlarmCode == "GEAR-201");
            Assert.Equal(10, session.SpeedMultiplier);

            // GEAR-401 on TUR-001 is NOT silenced -> MUST still fire!
            session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-oil-t1-crit",
                IssuedAtTick: afterT1.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
                Payload: new Dictionary<string, string> { ["faultType"] = "DRAIN_OIL_CRITICAL" }));

            // GEAR-201 on TUR-002 is NOT silenced -> MUST still fire!
            session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-oil-t2",
                IssuedAtTick: afterT1.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-002",
                CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
                Payload: new Dictionary<string, string> { ["faultType"] = "DRAIN_OIL_LOW" }));

            var afterT2 = await session.StepOnceAsync();
            Assert.Contains(afterT2.ActiveAlarms, a => a.TargetEntityId == "TUR-001" && a.AlarmCode == "GEAR-401");
            Assert.Contains(afterT2.ActiveAlarms, a => a.TargetEntityId == "TUR-002" && a.AlarmCode == "GEAR-201");
            Assert.Equal(1, session.SpeedMultiplier);

            // 4. Verify silencing persists cleanly across Save / Load, AND invalid/non-silenciable keys in save buffers are rejected.
            Assert.True(session.SaveNow("slot-1"));
            var loaded = repo.LoadSlot("slot-1");
            Assert.NotNull(loaded);
            Assert.NotNull(loaded!.SessionBuffers?.SilencedSensorAlerts);
            Assert.Contains("TUR-001-OIL-LVL::GEAR-201", loaded.SessionBuffers!.SilencedSensorAlerts!, StringComparer.OrdinalIgnoreCase);

            var tamperedBuffers = loaded.SessionBuffers with
            {
                SilencedSensorAlerts = [.. loaded.SessionBuffers.SilencedSensorAlerts!, "TUR-001-BRK-AUX::LOTO-202", "work::CREW-101"]
            };

            await using var orch2 = CreateOrchestrator(loaded.MasterSeed, loaded.State);
            await using var resumed = new SimulationSessionHost(
                "OEM Silence Resumed",
                orch2,
                restoredBuffers: tamperedBuffers,
                debugUiEnabled: true);

            Assert.True(resumed.IsOemSensorAlertSilenced("TUR-001-OIL-LVL", "GEAR-201"));
            Assert.False(resumed.IsOemSensorAlertSilenced("TUR-001-BRK-AUX", "LOTO-202"));
            Assert.Single(resumed.GetSilencedOemSensorAlertKeys());

            // 5. Re-enabling restores normal GEAR-201 alerting on TUR-001.
            Assert.True(resumed.SetOemSensorAlertSilenced("TUR-001-OIL-LVL", "GEAR-201", false));
            Assert.False(resumed.IsOemSensorAlertSilenced("TUR-001-OIL-LVL", "GEAR-201"));

            resumed.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-oil-t1-restored",
                IssuedAtTick: resumed.CurrentSnapshot.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
                Payload: new Dictionary<string, string> { ["faultType"] = "DRAIN_OIL_LOW" }));
            var afterReenable = await resumed.StepOnceAsync();
            Assert.Contains(afterReenable.ActiveAlarms, a => a.TargetEntityId == "TUR-001" && a.AlarmCode == "GEAR-201");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Audit_AllSensorsLinkToTrackedControllers_AndAllOemMonitorsAreStrictlyOneToOne()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var updatedTurbines = baseWorld.TurbineFleet.Turbines
            .Select((t, idx) => idx == 1
                ? t with { Archetype = DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS, Sensors = null }
                : t)
            .ToList();
        var world = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = updatedTurbines } };

        await using var orch = CreateOrchestrator(61007UL, world);
        await using var session = new SimulationSessionHost("Controller & OEM Audit Test", orch, debugUiEnabled: true);
        var snap = await session.StepOnceAsync();

        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        var supervisedIds = snap.SystemHealth
            .Select(static h => h.ModuleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 1. EVERY sensor across turbines (geared & direct-drive), BESS, substation, feeders, and weather MUST link to a
        //    canonical tracked PLC/RTU/IED/I/O Module actively supervised in ScadaSnapshot.SystemHealth!
        Assert.All(allSensors, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerModuleId), $"Sensor {s.SensorId} missing ControllerModuleId");
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerDisplayName), $"Sensor {s.SensorId} missing ControllerDisplayName");
            var def = ControllerModuleCatalog.ResolveByModuleId(
                s.ControllerModuleId,
                s.HostEntityId == "TUR-002" ? DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS : DrivetrainArchetype.GEARED_DFIG);
            Assert.NotNull(def);
            bool tracked = supervisedIds.Contains(def!.SupervisionModuleId) || supervisedIds.Contains(def.ControllerModuleId);
            Assert.True(tracked, $"Controller '{def.ControllerModuleId}' (supervision '{def.SupervisionModuleId}') for sensor '{s.SensorId}' is not tracked in SystemHealth.");
        });

        // 2. Verify strict 1:1 physical sensor alignment for all audited OEM alerts (ZERO duplicated OEM alarm codes per scope!).
        var seenAlarmPerScope = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in allSensors)
        {
            string scope = s.HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
                || s.HostEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)
                ? s.HostEntityId
                : "PLANT";
            foreach (var oem in SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId))
            {
                string key = $"{scope}::{oem.AlarmCode}";
                Assert.False(
                    seenAlarmPerScope.ContainsKey(key),
                    $"Duplicate OEM alert {oem.AlarmCode} in scope '{scope}': linked to both '{seenAlarmPerScope.GetValueOrDefault(key)}' and '{s.SensorId}'!");
                seenAlarmPerScope[key] = s.SensorId;
            }
        }

        // 3. Verify specific audited realignments:
        //    - YAW-201 (thermal) -> TUR-001-NAC-ENV (NOT TUR-001-YAW-TWIST!)
        //    - YAW-202 & YAW-401 (cable twist) -> TUR-001-YAW-TWIST
        //    - BRAKE-202 (pad wear) -> TUR-001-BRK-WEAR; E-Stop BRAKE-201 is non-silenciable!
        //    - WX-401 -> MET-002-LIDAR ONLY; WX-202 -> MET-001-ANEM-90 ONLY
        //    - XFMR-201 -> SUB-001-XFMR-OIL ONLY; XFMR-202 -> SUB-001-XFMR-DGA ONLY; GRID-401 -> SUB-001-POI-SYNC ONLY
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-NAC-ENV"), a => a.AlarmCode == "YAW-201");
        Assert.DoesNotContain(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-YAW-TWIST"), a => a.AlarmCode == "YAW-201");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-YAW-TWIST"), a => a.AlarmCode == "YAW-202");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-YAW-TWIST"), a => a.AlarmCode == "YAW-401");

        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-BRK-WEAR"), a => a.AlarmCode == "BRAKE-202");
        Assert.False(SensorOemAlertCatalog.CanSilence("TUR-001-BRK-WEAR", "BRAKE-201"));

        Assert.Single(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("MET-001-ANEM-90"), a => a.AlarmCode == "WX-202");
        Assert.Single(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("MET-002-LIDAR"), a => a.AlarmCode == "WX-401");
        Assert.Single(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("SUB-001-XFMR-OIL"), a => a.AlarmCode == "XFMR-201");
        Assert.Single(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("SUB-001-XFMR-DGA"), a => a.AlarmCode == "XFMR-202");
        Assert.Single(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("SUB-001-POI-SYNC"), a => a.AlarmCode == "GRID-401");
        Assert.Empty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("SUB-001-POI-MW"));

        // 4. Verify live threshold-crossing emission of YAW-202 on TUR-001-YAW-TWIST when wind shifts push cable twist across 2.2 turns!
        var twistedWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { WindDirectionDeg = 270.0 },
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select((t, idx) => idx == 0
                        ? t with { Telemetry = t.SafeTelemetry with { YawAngleDeg = 180.0, CableTwistTurns = 2.05 } }
                        : t)
                    .ToList()
            }
        };
        await using var orchTwist = CreateOrchestrator(61008UL, twistedWorld);
        await using var twistSession = new SimulationSessionHost("Yaw Twist OEM Test", orchTwist, debugUiEnabled: true);
        var twistSnap = twistSession.CurrentSnapshot;
        for (int step = 0; step < 3; step++)
        {
            twistSnap = await twistSession.StepOnceAsync();
        }
        Assert.Contains(twistSnap.ActiveAlarms, a => a.TargetEntityId == "TUR-001" && a.AlarmCode == "YAW-202");
        Assert.True(twistSession.GetSensorAlertHistory("TUR-001-YAW-TWIST").TotalAlertCount >= 1);
    }
}
