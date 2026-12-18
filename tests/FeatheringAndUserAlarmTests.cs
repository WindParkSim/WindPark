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

public sealed class FeatheringAndUserAlarmTests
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
    public async Task NoiseSuppressionTipTurbulence_ReducesGeneratingCapacityBy3Pct_AndAcousticNoiseBy15Db()
    {
        // 1. Catalog metadata & direct acoustic physics assertion (-15.0 dBA delta)
        var spec = PitchAlgorithmCatalog.Get(PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE);
        Assert.Equal("Noise Suppression / Reduce Tip Turbulence", spec.DisplayName);

        double nominalDba = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(
            rotorRpm: 12.0,
            localWindMps: 9.5,
            leadingEdgeErosionPct: 6.0,
            gearboxVibrationMmS: 1.4,
            pitchAlgorithm: PitchFeatherAlgorithm.BALANCED_NOMINAL,
            isDirectDrive: false);
        double quietDba = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(
            rotorRpm: 12.0,
            localWindMps: 9.5,
            leadingEdgeErosionPct: 6.0,
            gearboxVibrationMmS: 1.4,
            pitchAlgorithm: PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE,
            isDirectDrive: false);
        Assert.Equal(15.0, Math.Round(nominalDba - quietDba, 1));

        // 2. End-to-end deterministic comparison at identical sub-rated wind speed (9.5 m/s)
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var nominalOrch = CreateOrchestrator(73001UL, baseWorld);
        await using var quietOrch = CreateOrchestrator(73001UL, baseWorld);
        await using var nominalSession = new SimulationSessionHost("Nominal Ref", nominalOrch);
        await using var quietSession = new SimulationSessionHost("Quiet Test", quietOrch);

        quietSession.SubmitCommand(new CommandEnvelope(
            CommandId: "set-quiet-t1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            CommandType: CommandType.SET_TURBINE_PITCH_ALGORITHM,
            Payload: new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE) }));

        ScadaSnapshot nomSnap = nominalSession.CurrentSnapshot;
        ScadaSnapshot quietSnap = quietSession.CurrentSnapshot;
        for (int t = 0; t < 8; t++)
        {
            nomSnap = await nominalSession.StepOnceAsync();
            quietSnap = await quietSession.StepOnceAsync();
        }

        var tNom = nomSnap.TurbineFleet.Turbines.First(t => t.TurbineId == "TUR-001");
        var tQuiet = quietSnap.TurbineFleet.Turbines.First(t => t.TurbineId == "TUR-001");

        Assert.Equal(PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE, tQuiet.PitchAlgorithm);
        Assert.True(tNom.ActivePowerMw > 0.5);
        double powerRatio = tQuiet.ActivePowerMw / tNom.ActivePowerMw;
        Assert.InRange(powerRatio, 0.96, 0.98); // Exact 3% generating capacity reduction (0.97x)

        double noiseDropDb = tNom.SafeTelemetry.AcousticNoiseDba - tQuiet.SafeTelemetry.AcousticNoiseDba;
        Assert.InRange(noiseDropDb, 14.5, 16.0); // ~15 dB acoustic noise reduction!
    }

    [Fact]
    public async Task UserCustomScadaAlerts_GreaterOrEqual_And_LessOrEqual_PreserveOperator_EvaluateCorrectly_AndPersist()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        string tempDir = Path.Combine(Path.GetTempPath(), $"windpark-usralm-{Guid.NewGuid():N}");
        try
        {
            var repo = new SaveSlotRepository(tempDir);
            await using var orch = CreateOrchestrator(73002UL, initial);
            await using var session = new SimulationSessionHost(
                "User Alarm Op Test",
                orch,
                mapId: "nebraska-great-plains",
                saveRepository: repo,
                activeSaveSlotId: "slot-1",
                debugUiEnabled: true);

            var snap = await session.StepOnceAsync();

            // 1. Create GREATER_OR_EQUAL rule on a LOWER-BOUND sensor (TUR-001-OIL-LVL, currently ~92% oil)
            //    Must strictly preserve GREATER_OR_EQUAL and trigger when oil >= 80%
            var geRule = session.AddUserAlarmRule("TUR-001-OIL-LVL", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 80.0, AlarmSeverity.WARNING, "High oil test");
            Assert.Equal(SensorAlarmComparisonOp.GREATER_OR_EQUAL, geRule.ComparisonOp);

            // 2. Create LESS_OR_EQUAL rule on same sensor below current reading (<= 40%) -> must NOT trigger at ~92%
            var leRuleNotMet = session.AddUserAlarmRule("TUR-001-OIL-LVL", SensorAlarmComparisonOp.LESS_OR_EQUAL, 40.0, AlarmSeverity.CRITICAL, "Low oil test");
            Assert.Equal(SensorAlarmComparisonOp.LESS_OR_EQUAL, leRuleNotMet.ComparisonOp);

            // 3. Create GREATER_OR_EQUAL rule above current reading on converter temp (>= 120 C) -> must NOT trigger
            var geRuleNotMet = session.AddUserAlarmRule("TUR-001-CONV-TMP", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 120.0, AlarmSeverity.CRITICAL, "Very high conv temp");
            Assert.Equal(SensorAlarmComparisonOp.GREATER_OR_EQUAL, geRuleNotMet.ComparisonOp);

            var afterEval = await session.StepOnceAsync();
            Assert.Contains(afterEval.ActiveAlarms, a => a.AlarmCode == geRule.AlarmCode && a.Summary.Contains(">="));
            Assert.DoesNotContain(afterEval.ActiveAlarms, a => a.AlarmCode == leRuleNotMet.AlarmCode);
            Assert.DoesNotContain(afterEval.ActiveAlarms, a => a.AlarmCode == geRuleNotMet.AlarmCode);

            // 4. Updating LESS_OR_EQUAL -> GREATER_OR_EQUAL must persist GREATER_OR_EQUAL cleanly and evaluate immediately!
            Assert.True(session.UpdateUserAlarmRule(leRuleNotMet.RuleId, SensorAlarmComparisonOp.GREATER_OR_EQUAL, 50.0, AlarmSeverity.WARNING, "Flipped to GE", enabled: true));
            var updated = session.GetUserAlarmRules("TUR-001-OIL-LVL").Single(r => r.RuleId == leRuleNotMet.RuleId);
            Assert.Equal(SensorAlarmComparisonOp.GREATER_OR_EQUAL, updated.ComparisonOp);

            var afterFlip = await session.StepOnceAsync();
            Assert.Contains(afterFlip.ActiveAlarms, a => a.AlarmCode == leRuleNotMet.AlarmCode && a.Summary.Contains(">="));

            // 5. Save/Load round-trip strictly preserves GREATER_OR_EQUAL vs LESS_OR_EQUAL
            var leRuleActive = session.AddUserAlarmRule("TUR-001-CONV-TMP", SensorAlarmComparisonOp.LESS_OR_EQUAL, 80.0, AlarmSeverity.INFO, "Cool conv");
            Assert.Equal(SensorAlarmComparisonOp.LESS_OR_EQUAL, leRuleActive.ComparisonOp);

            Assert.True(session.SaveNow("slot-1"));
            var loaded = repo.LoadSlot("slot-1");
            Assert.NotNull(loaded);
            var restoredRules = loaded!.SessionBuffers!.UserAlarmRules;
            Assert.Equal(SensorAlarmComparisonOp.GREATER_OR_EQUAL, restoredRules.Single(r => r.RuleId == geRule.RuleId).ComparisonOp);
            Assert.Equal(SensorAlarmComparisonOp.GREATER_OR_EQUAL, restoredRules.Single(r => r.RuleId == leRuleNotMet.RuleId).ComparisonOp);
            Assert.Equal(SensorAlarmComparisonOp.LESS_OR_EQUAL, restoredRules.Single(r => r.RuleId == leRuleActive.RuleId).ComparisonOp);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CopyUserAlarmRuleToSimilarSensors_CopiesAcrossFleetAndPairedSiteSensors_Idempotently()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orch = CreateOrchestrator(73003UL, initial);
        await using var session = new SimulationSessionHost("Copy To All Test", orch, debugUiEnabled: true);
        await session.StepOnceAsync();

        // 1. Copy turbine oil-sump rule from TUR-001 to all other turbines (TUR-002..TUR-006)
        var t1Rule = session.AddUserAlarmRule("TUR-001-OIL-LVL", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 85.0, AlarmSeverity.WARNING, "Fleet oil watch");
        int expectedOtherTurbines = session.CurrentSnapshot.TurbineFleet.Turbines.Count - 1;
        var res1 = session.CopyUserAlarmRuleToSimilarSensors(t1Rule.RuleId);
        Assert.Equal(expectedOtherTurbines, res1.TotalSimilarSensors);
        Assert.Equal(expectedOtherTurbines, res1.CopiedCount);
        Assert.Equal(0, res1.SkippedExistingCount);

        foreach (var turbine in session.CurrentSnapshot.TurbineFleet.Turbines)
        {
            var rules = session.GetUserAlarmRules($"{turbine.TurbineId}-OIL-LVL");
            Assert.Single(rules);
            Assert.Equal(SensorAlarmComparisonOp.GREATER_OR_EQUAL, rules[0].ComparisonOp);
            Assert.Equal(85.0, rules[0].ThresholdValue);
            Assert.Equal(AlarmSeverity.WARNING, rules[0].Severity);
            Assert.Equal("Fleet oil watch", rules[0].CustomLabel);
        }

        // Calling COPY TO ALL a second time must skip all existing identical rules (zero duplicates!)
        var res1Again = session.CopyUserAlarmRuleToSimilarSensors(t1Rule.RuleId);
        Assert.Equal(0, res1Again.CopiedCount);
        Assert.Equal(expectedOtherTurbines, res1Again.SkippedExistingCount);

        // 2. Copy BESS rack cell spread rule from BES-101-CELL-DV to racks 2, 3, 4
        var rackRule = session.AddUserAlarmRule("BES-101-CELL-DV", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 35.0, AlarmSeverity.CRITICAL, "Rack Delta");
        var rackCopy = session.CopyUserAlarmRuleToSimilarSensors(rackRule.RuleId);
        Assert.Equal(3, rackCopy.CopiedCount);
        Assert.Single(session.GetUserAlarmRules("BES-102-CELL-DV"));
        Assert.Single(session.GetUserAlarmRules("BES-103-CELL-DV"));
        Assert.Single(session.GetUserAlarmRules("BES-104-CELL-DV"));

        // 3. Copy perimeter fence PIDS rule from FNC-001-PIDS to FNC-002-PIDS
        var fenceRule = session.AddUserAlarmRule("FNC-001-PIDS", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 1.0, AlarmSeverity.WARNING, "Perimeter watch");
        var fenceCopy = session.CopyUserAlarmRuleToSimilarSensors(fenceRule.RuleId);
        Assert.Equal(1, fenceCopy.CopiedCount);
        Assert.Single(session.GetUserAlarmRules("FNC-002-PIDS"));

        // 4. Copy dual-purpose thermal camera rule from SUB-001-THRM-CAM to BES-001-THRM-CAM
        var camRule = session.AddUserAlarmRule("SUB-001-THRM-CAM", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 70.0, AlarmSeverity.WARNING, "Thermal cam watch");
        var camCopy = session.CopyUserAlarmRuleToSimilarSensors(camRule.RuleId);
        Assert.Equal(1, camCopy.CopiedCount);
        Assert.Single(session.GetUserAlarmRules("BES-001-THRM-CAM"));

        // 5. Copy lateral OT-IDS rule from ADM-001-OT-IDS to substation & BESS OT-IDS TAPs
        var idsRule = session.AddUserAlarmRule("ADM-001-OT-IDS", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 1.0, AlarmSeverity.CRITICAL, "OT cyber alert");
        var idsCopy = session.CopyUserAlarmRuleToSimilarSensors(idsRule.RuleId);
        Assert.Equal(2, idsCopy.CopiedCount);
        Assert.Single(session.GetUserAlarmRules("SUB-001-OT-IDS"));
        Assert.Single(session.GetUserAlarmRules("BES-001-OT-IDS"));
    }
}
