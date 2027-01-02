using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class SecuritySensorsAndPoliceDispatchTests
{
    private static SimulationOrchestrator CreateOrchestrator(ulong seed, SimulationWorldState world)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task Bl024_AllSecuritySensors_Obey4TierOtHierarchy_ControllerCommsCascade_AndStrictNonSilenciableGuard()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(72001UL, initial);
        await using var session = new SimulationSessionHost("BL-024 4-Tier Audit", orch, debugUiEnabled: true);

        var snap = await session.StepOnceAsync();
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        var secSensors = allSensors.Where(static s => string.Equals(s.Category, "Security", StringComparison.OrdinalIgnoreCase)).ToList();

        // 12 site/perimeter/admin/OT-IDS + 6 substation/BESS/motion-cam/OT-IDS + 4 single-contact security sensors per turbine
        int expectedSecCount = 12 + 6 + (snap.TurbineFleet.Turbines.Count * 4);
        Assert.Equal(expectedSecCount, secSensors.Count);

        var supervisedIds = snap.SystemHealth.Select(static h => h.ModuleId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string ctrl in new[] { "FNC-001-PIDS-PNL", "FNC-002-PIDS-PNL", "GAT-001-PACS-PNL", "ADM-001-PACS-PNL", "ADM-001-IDS-GW", "SUB-001-IDS-GW", "SUB-001-RTU-AUX", "BES-001-RTU-SAFE" })
        {
            Assert.Contains(ctrl, supervisedIds);
        }

        // Every security sensor must have a tracked controller supervised in SystemHealth, a valid 1:1 OEM monitor, and non-zero polling latency.
        foreach (var s in secSensors)
        {
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerModuleId), $"Missing ControllerModuleId on {s.SensorId}");
            var def = ControllerModuleCatalog.ResolveByModuleId(s.ControllerModuleId);
            Assert.NotNull(def);
            Assert.Contains(def!.SupervisionModuleId, supervisedIds);
            Assert.NotEmpty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId));
            Assert.True(s.LatencyMs > 0);
        }

        // Non-Sensor Operational Events MUST NEVER be silenciable!
        string[] nonSilenciableCodes = ["SEC-101", "SEC-102", "SEC-210", "SEC-901", "SEC-902", "POL-100", "POL-101", "POL-102", "POL-201"];
        foreach (string code in nonSilenciableCodes)
        {
            foreach (var s in secSensors)
            {
                Assert.False(SensorOemAlertCatalog.CanSilence(s.SensorId, code), $"Non-sensor operational code {code} must never be silenciable on {s.SensorId}");
            }
        }

        // Verify Tier-3 controller-down COMMS_LOSS cascades to child sensors!
        var simulatedDownHealth = snap.SystemHealth
            .Select(h => string.Equals(h.ModuleId, "FNC-001-PIDS-PNL", StringComparison.OrdinalIgnoreCase)
                ? h with { HealthState = SupervisionHealthState.COMMS_LOSS }
                : h)
            .ToList();
        var degradedSnap = snap with { SystemHealth = simulatedDownHealth };
        foreach (string childId in new[] { "FNC-001-PIDS", "FNC-001-RADAR", "FNC-001-SEISMIC" })
        {
            var child = ScadaSensorStatusBuilder.FindSensorById(degradedSnap, childId);
            Assert.NotNull(child);
            Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, child!.HealthLevel);
            Assert.Equal("COMMS LOSS", child.StatusLabel);
            Assert.Equal(0, child.LatencyMs);
        }
    }

    [Fact]
    public async Task Bl024_BenignFenceNuisance_EmitsWarning_Triggers1xSlowdown_CanBeSilenced_AndCallingPoliceIncursFalseDispatchWarning()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(72002UL, initial);
        await using var session = new SimulationSessionHost("BL-024 Nuisance Test", orch, debugUiEnabled: true);

        await session.StepOnceAsync();
        session.SetSpeedMultiplier(10);

        // Inject a benign wind/wildlife fence nuisance on West Fence
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-nuis-1",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "INJECT_NUISANCE", ["zoneId"] = "FNC-001" }));

        var snap = await session.StepOnceAsync();
        Assert.Contains(snap.ActiveAlerts, static e => e.AlarmCode == "SEC-201" && e.Severity == AlarmSeverity.WARNING);
        Assert.Equal(1, session.SpeedMultiplier); // Benign nuisance WARNING triggers normal 1X auto-slowdown!

        var westPids = ScadaSensorStatusBuilder.FindSensorById(snap, "FNC-001-PIDS");
        Assert.Equal("MOTION ALERT", westPids!.StatusLabel);
        Assert.Equal(ScadaSensorHealthLevel.WARNING, westPids.HealthLevel);

        // Calling Police Squad on a benign nuisance (NO real intrusion) triggers AUTH-201 false-dispatch warning!
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "pol-false-call",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.DISPATCH_EMERGENCY_SERVICE,
            Payload: new Dictionary<string, string> { ["templateId"] = "es-police-squad" }));

        for (int t = 0; t < 25; t++)
        {
            await session.StepOnceAsync();
        }
        Assert.Contains(session.CurrentSnapshot.ActiveAlerts, static e => e.AlarmCode == "AUTH-201" && e.EventType == "AUTHORITY_FALSE_DISPATCH_WARNING");

        // Operator can silence SEC-201 on FNC-001-PIDS cleanly, preventing further 1X slowdowns on that nuisance!
        Assert.True(session.SetOemSensorAlertSilenced("FNC-001-PIDS", "SEC-201", true));
        Assert.True(session.IsOemSensorAlertSilenced("FNC-001-PIDS", "SEC-201"));

        session.SetSpeedMultiplier(10);
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-nuis-2",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "INJECT_NUISANCE", ["zoneId"] = "FNC-001" }));
        await session.StepOnceAsync();
        Assert.Equal(10, session.SpeedMultiplier);
    }

    [Fact]
    public async Task Bl024_VandalismEscalation_TripsTurbine_AndPoliceInvestigativeRecoversHalfLossWithForensics()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(72003UL, initial);
        await using var session = new SimulationSessionHost("BL-024 Vandalism & Forensics", orch, debugUiEnabled: true);

        await session.StepOnceAsync();
        double cashBefore = session.CurrentSnapshot.PlantBessGrid.CashBalanceUsd;

        // Trigger a real intrusion forced to VANDALISM outcome targeting TUR-001
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-vand-1",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string>
            {
                ["action"] = "TRIGGER_INTRUSION",
                ["zoneId"] = "FNC-001",
                ["targetEntityId"] = "TUR-001",
                ["forcedOutcome"] = "VANDALISM"
            }));

        for (int t = 0; t < 28; t++)
        {
            await session.StepOnceAsync();
        }

        // Verify vandalism tripped TUR-001, triggered SEC-408 on TUR-001-BASE-DOOR, deducted financial loss, and flagged pending forensics
        var afterVand = session.CurrentSnapshot;
        var t1 = afterVand.TurbineFleet.Turbines.First(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, t1.OperationalState);
        Assert.Equal(SecuritySensorStatus.DOOR_FORCED, t1.SafeSecurityPacs.SecurityStatus);
        Assert.Contains(afterVand.ActiveAlerts, static e => e.AlarmCode == "SEC-408");
        Assert.Contains(afterVand.ActiveAlerts, static e => e.EventType == "SECURITY_VANDALISM_DAMAGE");
        Assert.Contains(afterVand.WeatherSite.SafeSiteSecurity.ActiveIncidents, static i => i.ForensicEvidencePending && i.EstimatedLossUsd >= 12_000.0);

        double cashAfterVandalism = afterVand.PlantBessGrid.CashBalanceUsd;
        Assert.True(cashAfterVandalism < cashBefore - 10_000.0);

        // Dispatch Police Investigative Unit: qualifies legitimately (zero AUTH-201), emits POL-201, and credits ~50% recovery!
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "pol-inv-1",
            IssuedAtTick: afterVand.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            CommandType: CommandType.DISPATCH_EMERGENCY_SERVICE,
            Payload: new Dictionary<string, string> { ["templateId"] = "es-police-investigative" }));

        for (int t = 0; t < 45; t++)
        {
            await session.StepOnceAsync();
        }

        var postInv = session.CurrentSnapshot;
        Assert.DoesNotContain(postInv.ActiveAlerts, static e => e.AlarmCode == "AUTH-201" || e.AlarmCode == "AUTH-401");
        Assert.Contains(postInv.ActiveMessages, static e => e.AlarmCode == "POL-201" && e.EventType == "POLICE_FORENSIC_REPORT");
        Assert.True(postInv.WeatherSite.SafeSiteSecurity.TotalForensicRecoveries >= 1);
        Assert.True(postInv.PlantBessGrid.CashBalanceUsd > cashAfterVandalism + 5_000.0);
    }

    [Fact]
    public async Task Bl024_Tunneling_BiometricHardening_LateralCyberIds_AndArmedAssaultShelterInPlace()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(72004UL, initial);
        await using var session = new SimulationSessionHost("BL-024 Multi-Layer Security", orch, debugUiEnabled: true);

        await session.StepOnceAsync();

        // 1. Tunneling beneath terrain-obscured West Fence triggers buried seismic SEC-215
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-tunnel",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "TRIGGER_TUNNELING", ["zoneId"] = "FNC-001" }));

        var snap = await session.StepOnceAsync();
        Assert.Contains(snap.ActiveAlerts, static e => e.AlarmCode == "SEC-215");
        Assert.Equal("MOTION ALERT", ScadaSensorStatusBuilder.FindSensorById(snap, "FNC-001-SEISMIC")!.StatusLabel);

        // 2. Lateral OT-IDS cybersecurity probe triggers CYB-201 (Admin), CYB-202 (Substation), CYB-203 (BESS)
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-cyber",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "TRIGGER_CYBER_LATERAL" }));

        await session.StepOnceAsync();
        var afterCyber = await session.StepOnceAsync();
        Assert.Contains(afterCyber.ActiveAlerts, static e => e.AlarmCode == "CYB-201");
        Assert.Contains(afterCyber.ActiveAlerts, static e => e.AlarmCode == "CYB-202");
        Assert.Contains(afterCyber.ActiveAlerts, static e => e.AlarmCode == "CYB-203");

        // 3. Biometric reader taken offline makes Admin HQ door breachable immediately (SEC-405)
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-bio-fail",
            IssuedAtTick: afterCyber.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "ADM-001",
            CommandType: CommandType.DEBUG_SET_SENSOR_STATE,
            Payload: new Dictionary<string, string> { ["sensorId"] = "ADM-001-BIOM", ["action"] = "FAIL" }));
        await session.StepOnceAsync();

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-admin-breach",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "TRIGGER_ADMIN_BREACH" }));
        var afterAdmin = await session.StepOnceAsync();
        Assert.Contains(afterAdmin.ActiveAlerts, static e => e.AlarmCode == "SEC-405");

        // 4. Armed assault activates ShelterInPlaceActive (SEC-902) and Police Squad lifts lockdown cleanly (POL-101)
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-assault",
            IssuedAtTick: afterAdmin.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "TRIGGER_ARMED_ASSAULT", ["zoneId"] = "GAT-001" }));

        var assaultSnap = await session.StepOnceAsync();
        Assert.True(assaultSnap.WeatherSite.SafeSiteSecurity.ShelterInPlaceActive);
        Assert.Contains(assaultSnap.ActiveAlerts, static e => e.AlarmCode == "SEC-902" && e.Severity == AlarmSeverity.EMERGENCY);

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "pol-squad-clear",
            IssuedAtTick: assaultSnap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "GAT-001",
            CommandType: CommandType.DISPATCH_EMERGENCY_SERVICE,
            Payload: new Dictionary<string, string> { ["templateId"] = "es-police-squad" }));

        for (int t = 0; t < 25; t++)
        {
            await session.StepOnceAsync();
        }
        Assert.False(session.CurrentSnapshot.WeatherSite.SafeSiteSecurity.ShelterInPlaceActive);
    }

    [Fact]
    public async Task Bl024_DualPurposeThermalCameras_PublicSentimentDrop_OffshoreGating_AndSaveRoundTrip()
    {
        // 1. Verify Offshore Mode bypasses onshore perimeter fence/gate PIDS/PACS cleanly
        var offshoreWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        offshoreWorld = offshoreWorld with
        {
            WeatherSite = offshoreWorld.WeatherSite with { SiteAccessMode = SiteAccessMode.OFFSHORE }
        };
        await using (var offOrch = CreateOrchestrator(72005UL, offshoreWorld))
        await using (var offSession = new SimulationSessionHost("BL-024 Offshore", offOrch, debugUiEnabled: true))
        {
            var offSnap = await offSession.StepOnceAsync();
            Assert.Equal("BYPASSED", ScadaSensorStatusBuilder.FindSensorById(offSnap, "FNC-001-PIDS")!.StatusLabel);
            Assert.Equal("BYPASSED", ScadaSensorStatusBuilder.FindSensorById(offSnap, "GAT-001-PACS")!.StatusLabel);
            Assert.Equal("ARMED", ScadaSensorStatusBuilder.FindSensorById(offSnap, "TUR-001-BASE-DOOR")!.StatusLabel);
        }

        // 2. Verify dual-purpose BESS Thermal Camera fires independent THRM-402 on BESS fire hot-spot AND Public Sentiment Leak drops hidden Chaos PublicSentimentScore
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        var bessFireAssets = DispatchPricingPolicy.CreateDefaultElectricalAssets()
            .Select(a => a.AssetId == "BES-001" ? a with { FireActive = true } : a)
            .ToList();
        initial = initial with
        {
            PlantBessGrid = initial.PlantBessGrid with { ElectricalAssets = bessFireAssets }
        };

        string tempDir = Path.Combine(Path.GetTempPath(), $"windpark-sec-save-{Guid.NewGuid():N}");
        try
        {
            var repo = new SaveSlotRepository(tempDir);
            await using var orch = CreateOrchestrator(72006UL, initial);
            await using var session = new SimulationSessionHost(
                "BL-024 Thermal & Sentiment",
                orch,
                mapId: "nebraska-great-plains",
                saveRepository: repo,
                activeSaveSlotId: "slot-1",
                debugUiEnabled: true);

            var firstSnap = await session.StepOnceAsync();
            Assert.Contains(firstSnap.ActiveAlerts, static e => e.AlarmCode == "THRM-402");
            Assert.True(firstSnap.PlantBessGrid.SafeSubstationTelemetry.BessThermalCamMaxTempC >= 68.0);

            double initialSentiment = session.GetDebugHiddenDiagnostics()!.PublicSentimentScore;
            session.SubmitCommand(new CommandEnvelope(
                CommandId: "dbg-sent-leak",
                IssuedAtTick: firstSnap.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.WEATHER_SITE,
                TargetEntityId: null,
                CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
                Payload: new Dictionary<string, string>
                {
                    ["action"] = "TRIGGER_INTRUSION",
                    ["zoneId"] = "FNC-002",
                    ["forcedOutcome"] = "PUBLIC_SENTIMENT_LEAK"
                }));

            for (int t = 0; t < 28; t++)
            {
                await session.StepOnceAsync();
            }

            double postLeakSentiment = session.GetDebugHiddenDiagnostics()!.PublicSentimentScore;
            Assert.True(postLeakSentiment <= initialSentiment - 20.0, $"Expected hidden PublicSentimentScore drop >= 20 pts, got {initialSentiment} -> {postLeakSentiment}");

            // 3. Save/load round-trip preserves SiteSecurity & silenced security alerts cleanly
            Assert.True(session.SetOemSensorAlertSilenced("FNC-001-PIDS", "SEC-201", true));
            Assert.True(session.SaveNow("slot-1"));
            var loaded = repo.LoadSlot("slot-1");
            Assert.NotNull(loaded);
            Assert.NotEmpty(loaded!.State.WeatherSite.SafeSiteSecurity.ActiveIncidents);
            Assert.Contains("FNC-001-PIDS::SEC-201", loaded.SessionBuffers!.SilencedSensorAlerts!, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Bl024_WorkerSecurityDispatch_Patrol_NonRecallableSentryDeterrence_LiveSensorTest_AndArmedLockdown()
    {
        // 1. Verify catalog grouping ("Security & Patrol"), LOTO rules, and non-recallable flag
        var catalog = DispatchCatalog.LoadDefault();
        var patrolTpl = DispatchCatalog.FindTemplate("pw-security-patrol", catalog);
        var sentryTpl = DispatchCatalog.FindTemplate("pw-security-sentry", catalog);
        var testTpl = DispatchCatalog.FindTemplate("pw-security-test-inspection", catalog);

        Assert.NotNull(patrolTpl);
        Assert.NotNull(sentryTpl);
        Assert.NotNull(testTpl);
        Assert.Equal("Security & Patrol", patrolTpl!.EffectiveWorkOrderGroup);
        Assert.Equal("Security & Patrol", sentryTpl!.EffectiveWorkOrderGroup);
        Assert.Equal("Security & Patrol", testTpl!.EffectiveWorkOrderGroup);
        Assert.False(patrolTpl.RequiresLoto);
        Assert.False(sentryTpl.RequiresLoto);
        Assert.True(sentryTpl.NonRecallable);
        Assert.Equal(180, sentryTpl.WorkDurationTicks);
        Assert.True(testTpl.RequiresLoto); // Inherits LOTO on TURBINE & ELECTRICAL_SYSTEM only
        Assert.Equal(6, patrolTpl.AllowedLocationCategories.Count);
        Assert.Equal(6, sentryTpl.AllowedLocationCategories.Count);
        Assert.Equal(6, testTpl.AllowedLocationCategories.Count);

        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(72010UL, initial);
        await using var session = new SimulationSessionHost("BL-024 Worker Security Dispatch", orch, debugUiEnabled: true);
        await session.StepOnceAsync();

        // 2. Verify Patrol on TUR-001 requires NO LOTO and reports All Clear (SEC-104) at $0 cost
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "sec-patrol-t1",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["dispatchPriority"] = "EMERGENCY"
            }));
        await session.StepOnceAsync();
        var patrolOrder = session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(o => o.TemplateId == "pw-security-patrol");
        Assert.False(patrolOrder.RequiresLoto);
        Assert.Equal(0.0, patrolOrder.EstimatedCostUsd);

        // Wait for Emergency Patrol (<=45m mob + 45m on-site + return transit to bay)
        for (int t = 0; t < 130; t++)
        {
            await session.StepOnceAsync();
            if (session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(o => o.WorkOrderId == patrolOrder.WorkOrderId).Status == WorkOrderStatus.COMPLETED)
            {
                break;
            }
        }
        Assert.Contains(session.CurrentSnapshot.ActiveMessages, static a => a.AlarmCode == "SEC-104" && a.EventType == "SECURITY_PATROL_ALL_CLEAR");

        // 3. Security Sensor Test & Physical Inspection on FNC-001 with FNC-001-RADAR FAILED:
        //    Must fire live [TEST] alarms for healthy FNC-001-PIDS (SEC-201) & FNC-001-SEISMIC (SEC-215),
        //    flag FNC-001-RADAR as FAILED in SEC-210 report, and NOT auto-repair FNC-001-RADAR!
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-fail-radar",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.DEBUG_SET_SENSOR_STATE,
            Payload: new Dictionary<string, string> { ["sensorId"] = "FNC-001-RADAR", ["action"] = "FAIL" }));
        await session.StepOnceAsync();

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "sec-test-fw",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-test-inspection",
                ["dispatchPriority"] = "EMERGENCY"
            }));
        await session.StepOnceAsync();
        var testFenceOrder = session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(o => o.TemplateId == "pw-security-test-inspection" && o.TargetEntityId == "FNC-001");
        Assert.False(testFenceOrder.RequiresLoto); // Perimeter location = No LOTO

        // Wait for Emergency Security Sensor Test (<=45m mob + 56m work + demob + return transit)
        for (int t = 0; t < 160; t++)
        {
            await session.StepOnceAsync();
            if (session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(o => o.WorkOrderId == testFenceOrder.WorkOrderId).Status == WorkOrderStatus.COMPLETED)
            {
                break;
            }
        }
        var afterTest = session.CurrentSnapshot;
        Assert.Contains(afterTest.ActiveAlerts, static a => a.EventType == "SECURITY_SENSOR_LIVE_TEST_TRIGGERED" && a.AlarmCode == "SEC-201" && MessageCatalog.Default.FormatSummary(a).Contains("[TEST]"));
        Assert.Contains(afterTest.ActiveAlerts, static a => a.EventType == "SECURITY_SENSOR_LIVE_TEST_TRIGGERED" && a.AlarmCode == "SEC-215" && MessageCatalog.Default.FormatSummary(a).Contains("[TEST]"));
        Assert.DoesNotContain(afterTest.ActiveAlerts, static a => a.EventType == "SECURITY_SENSOR_LIVE_TEST_TRIGGERED" && a.AlarmCode == "SEC-213");
        Assert.Contains(afterTest.ActiveAlerts, static a => a.EventType == "SECURITY_TEST_INSPECTION_REPORT" && a.AlarmCode == "SEC-210" && MessageCatalog.Default.FormatSummary(a).Contains("FNC-001-RADAR"));
        var radarAfterTest = afterTest.WeatherSite.SensorHealth!.First(s => s.SensorId == "FNC-001-RADAR");
        Assert.True(radarAfterTest.HardwareFaultActive, "Security Test & Inspection must NOT auto-repair failed sensors — separate repair WO required!");

        // Verify Security Test & Inspection on TUR-001 DOES require Turbine LOTO, and on sensorless CLV-001 requires NO LOTO
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "sec-test-t1",
            IssuedAtTick: afterTest.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-test-inspection",
                ["dispatchPriority"] = "SCHEDULE"
            }));
        await session.StepOnceAsync();
        var testTurbineOrder = session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(o => o.TemplateId == "pw-security-test-inspection" && o.TargetEntityId == "TUR-001");
        Assert.True(testTurbineOrder.RequiresLoto);
        Assert.Equal(LotoScope.TURBINE, testTurbineOrder.LotoScope);

        // 4. Maintain Location Sentry (3 hours / 180 ticks): non-recallable, deters intruders, slight fatigue + 90m recovery!
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "sec-sentry-fw",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-sentry",
                ["dispatchPriority"] = "EMERGENCY"
            }));
        await session.StepOnceAsync();
        var sentryOrder = session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(o => o.TemplateId == "pw-security-sentry");
        Assert.Equal(180, sentryOrder.RemainingWorkTicks);

        // Attempting to recall/cancel active Sentry MUST be rejected (WO-202)!
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "cancel-sentry-attempt",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: sentryOrder.WorkOrderId,
            CommandType: CommandType.CANCEL_WORK_ORDER,
            Payload: new Dictionary<string, string> { ["workOrderId"] = sentryOrder.WorkOrderId }));
        var afterCancelAttempt = await session.StepOnceAsync();
        Assert.Contains(afterCancelAttempt.ActiveAlerts, static a => a.EventType == "WORK_ORDER_CANCEL_REJECTED" && a.AlarmCode == "WO-202");
        Assert.NotEqual(WorkOrderStatus.CANCELLED, afterCancelAttempt.WorkEmergency.WorkOrders!.First(o => o.WorkOrderId == sentryOrder.WorkOrderId).Status);

        // Advance until Sentry is IN_PROGRESS (up to 45m emergency mobilization + 2 ticks), then inject an intrusion on FNC-001!
        for (int t = 0; t < 50; t++)
        {
            await session.StepOnceAsync();
            if (session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(o => o.WorkOrderId == sentryOrder.WorkOrderId).Status == WorkOrderStatus.IN_PROGRESS)
            {
                break;
            }
        }
        Assert.Equal(WorkOrderStatus.IN_PROGRESS, session.CurrentSnapshot.WorkEmergency.WorkOrders!.First(o => o.WorkOrderId == sentryOrder.WorkOrderId).Status);

        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-intrude-sentry",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string>
            {
                ["action"] = "TRIGGER_INTRUSION",
                ["zoneId"] = "FNC-001",
                ["targetEntityId"] = "TUR-001",
                ["forcedOutcome"] = "VANDALISM"
            }));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Contains(session.CurrentSnapshot.ActiveAlerts, static a => a.EventType == "SENTRY_INTRUDER_DETERRED");
        Assert.DoesNotContain(session.CurrentSnapshot.WeatherSite.SafeSiteSecurity.ActiveIncidents, static i => i.Unresolved);

        // Complete the full 3-hour (180-tick) sentry shift + return transit to bay and verify crew enters longer post-sentry recovery cooldown!
        await session.DebugJumpTicksAsync(230);
        var postSentry = session.CurrentSnapshot;
        var completedSentry = postSentry.WorkEmergency.WorkOrders!.First(o => o.WorkOrderId == sentryOrder.WorkOrderId);
        Assert.Equal(WorkOrderStatus.COMPLETED, completedSentry.Status);
        var sentryCrew = postSentry.WorkEmergency.CrewRoster!.First(c => c.CrewId == completedSentry.AssignedCrewId);
        Assert.True(sentryCrew.CooldownTicksRemaining > 30, $"Expected longer post-sentry recovery cooldown, got {sentryCrew.CooldownTicksRemaining} min");
        Assert.True(sentryCrew.Status is CrewOperationalStatus.UNAVAILABLE or CrewOperationalStatus.FATIGUED);
    }

    [Fact]
    public async Task Bl024_PerimeterPidsNuisanceAlarms_NeverLeakRootCause()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(72099UL, initial);
        await using var session = new SimulationSessionHost("BL-024 PIDS Copy Audit", orch, debugUiEnabled: true);

        await session.StepOnceAsync();
        session.SubmitCommand(new CommandEnvelope(
            CommandId: "dbg-nuis-copy-1",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: null,
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "INJECT_NUISANCE", ["zoneId"] = "FNC-001" }));

        var snap = await session.StepOnceAsync();
        var pidsAlarms = snap.ActiveAlerts
            .Where(static a => a.AlarmCode is "SEC-201" or "SEC-202")
            .ToList();
        Assert.NotEmpty(pidsAlarms);

        string[] spoilerWords = ["wind", "gust", "rattling", "wildlife", "deer", "nuisance"];
        foreach (var alarm in pidsAlarms)
        {
            foreach (string word in spoilerWords)
            {
                Assert.DoesNotContain(word, alarm.Summary, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
