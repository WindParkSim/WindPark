using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;

namespace WindPark.Adapters.Demo;

/// <summary>
/// Canonical peak-scale deterministic stress-test scenario builder (BL-057).
/// Reuses ScenarioBuildoutHelper (FULL_48_SCALE on nebraska-great-plains: 48 turbines, 8 MV feeders,
/// Tier-4 substation, full BESS buildout, 16 plant crews, $1T cash) and enqueues concurrent non-LOTO
/// work orders, a non-disruptive perimeter responder dispatch, dynamic storm weather, and 25+ custom
/// USR-* alerts &amp; watchlist entries without halting fleet generation or touching player save slots.
/// </summary>
public static class StressTestScenarioBuilder
{
    public const string DefaultStressMapId = "nebraska-great-plains";
    public const ulong DefaultStressSeed = 57_048UL;
    public const double StressBudgetUsd = 1_000_000_000_000.0; // $1T stress budget

    public static (LoadedMapBundle Bundle, SimulationWorldState World) BuildPeakScaleWorld(string dataDir)
    {
        var bundle = MapPresetLoader.LoadMap(dataDir, DefaultStressMapId);
        var world = ScenarioBuildoutHelper.CreateScaledWorld(
            bundle,
            new ScenarioBuildoutOptions(
                Preset: ScenarioBuildoutPreset.FULL_48_SCALE,
                TargetTurbineCount: 48,
                TargetPlantCrewCount: 16,
                CashOverrideUsd: StressBudgetUsd));

        return (bundle, world);
    }

    /// <summary>
    /// Enqueues realistic concurrent non-LOTO operational stressors (keeping all 48 turbines spinning
    /// while crews, responders, BESS auto-balancing, and convective weather execute in parallel).
    /// </summary>
    public static void EnqueuePeakLoadStressors(SimulationOrchestrator orchestrator, long baseTick = 0)
    {
        // 1. Dynamic convective weather/rain front + wake overlap.
        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "stress-wx-1",
            IssuedAtTick: baseTick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.DEBUG_SET_WEATHER,
            Payload: new Dictionary<string, string> { ["preset"] = "LIGHT_RAIN_FORECAST" }));

        // 2. BESS AUTO_PLANT_BALANCE cycling across volatile market & curtailment windows.
        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "stress-bess-1",
            IssuedAtTick: baseTick,
            Issuer: CommandIssuer.SCENARIO_SCRIPT,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.SET_BESS_PCS_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));

        // 3. Six concurrent non-LOTO work orders using verified catalog templates (zero LOTO lockout so fleet stays generating!).
        (string Target, string TemplateId, string Subsystem)[] nonLotoOrders =
        [
            ("FNC-001", "pw-site-security-sweep", nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD)),
            ("ADM-001", "pw-grounds-facility-check", nameof(WorkOrderSubsystem.CMS_ANCILLARY)),
            ("TUR-001", "pw-blade-heater-test", nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH)),
            ("TUR-012", "pw-blade-heater-test", nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH)),
            ("TUR-024", "pw-cms-sensor-calibration", nameof(WorkOrderSubsystem.CMS_ANCILLARY)),
            ("TUR-036", "pw-cms-sensor-calibration", nameof(WorkOrderSubsystem.CMS_ANCILLARY))
        ];

        for (int i = 0; i < nonLotoOrders.Length; i++)
        {
            var order = nonLotoOrders[i];
            orchestrator.EnqueueCommand(new CommandEnvelope(
                CommandId: $"stress-wo-{i + 1}",
                IssuedAtTick: baseTick,
                Issuer: CommandIssuer.SCENARIO_SCRIPT,
                TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: order.Target,
                CommandType: CommandType.CREATE_WORK_ORDER,
                Payload: new Dictionary<string, string>
                {
                    ["templateId"] = order.TemplateId,
                    ["targetSubsystem"] = order.Subsystem,
                    ["workType"] = nameof(WorkOrderType.ROUTINE_COMPLIANCE),
                    ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                    ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
                }));
        }

        // 4. Non-disruptive perimeter trespass incident + police responder dispatch (does not halt generation!).
        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "stress-sec-1",
            IssuedAtTick: baseTick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string>
            {
                ["action"] = "TRIGGER_TRESPASS",
                ["zoneId"] = "FNC-001"
            }));

        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "stress-pd-1",
            IssuedAtTick: baseTick,
            Issuer: CommandIssuer.SCENARIO_SCRIPT,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.DISPATCH_EMERGENCY_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "es-police-squad",
                ["resourceType"] = nameof(DispatchResourceType.EMERGENCY_SERVICES),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["emergencyAgency"] = nameof(EmergencyAgencyType.POLICE),
                ["emergencyRole"] = nameof(EmergencyUnitRole.POLICE_SQUAD)
            }));
    }

    /// <summary>
    /// Seeds 25 custom USR-* sensor alert rules and 25 Watchlist entries on an active session host
    /// so custom rule evaluation and Watchlist rendering run at peak load during --stress-test.
    /// </summary>
    public static int SeedCustomAlertsAndWatchlist(ISimulationSessionHost session)
    {
        var turbines = session.CurrentSnapshot.TurbineFleet.Turbines;
        int seeded = 0;

        for (int i = 0; i < Math.Min(25, turbines.Count); i++)
        {
            string uid = turbines[i].TurbineId;
            var tSensors = TurbineSensorIds.For(uid);
            string sensorId = (i % 3) switch
            {
                0 => tSensors.CmsVib,
                1 => tSensors.StatRtd,
                _ => tSensors.NacAnem
            };
            double threshold = (i % 3) switch
            {
                0 => 2.5,
                1 => 85.0,
                _ => 18.0
            };

            session.AddUserAlarmRule(
                sensorId: sensorId,
                comparisonOp: SensorAlarmComparisonOp.GREATER_OR_EQUAL,
                thresholdValue: threshold,
                severity: AlarmSeverity.ADVISORY,
                customLabel: $"Stress Monitor #{i + 1}");
            session.SetSensorWatched(sensorId, true);
            seeded++;
        }

        return seeded;
    }

    /// <summary>
    /// Seeds ALL active sensors (~2,600+ on 48-turbine Nebraska) onto the Watchlist in a single batch
    /// and registers 72 deterministic custom USR-* alert rules calibrated near live telemetry so alerts
    /// actively trigger, escalate, and clear under phased stress load.
    /// </summary>
    public static (int WatchedSensorCount, int UserRuleCount) SeedUltraHardAlertsAndWatchlist(
        ISimulationSessionHost session,
        ulong seed = DefaultStressSeed)
    {
        ArgumentNullException.ThrowIfNull(session);

        var snapshot = session.CurrentSnapshot;
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        int watchedCount = session.SetSensorsWatchedBatch(
            allSensors.Select(static s => s.SensorId),
            watched: true);

        var sensorMap = new Dictionary<string, ScadaSensorStatusItem>(allSensors.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var s in allSensors)
        {
            sensorMap.TryAdd(s.SensorId, s);
        }

        var rng = new DeterministicRng(seed, "stress-usr-rules", 0);
        int rulesSeeded = 0;

        AlarmSeverity PickSeverity(int index) => (index % 3) switch
        {
            0 => AlarmSeverity.INFO,
            1 => AlarmSeverity.WARNING,
            _ => AlarmSeverity.CRITICAL
        };

        void TryAddCalibratedRule(
            string sensorId,
            SensorAlarmComparisonOp op,
            double delta,
            AlarmSeverity severity,
            string label)
        {
            if (!sensorMap.TryGetValue(sensorId, out var sensor))
            {
                return;
            }

            double val = sensor.CurrentNumericValue;
            double threshold = op == SensorAlarmComparisonOp.GREATER_OR_EQUAL
                ? val + delta
                : val - delta;

            session.AddUserAlarmRule(
                sensorId: sensor.SensorId,
                comparisonOp: op,
                thresholdValue: Math.Round(threshold, 2),
                severity: severity,
                customLabel: label);
            rulesSeeded++;
        }

        // 1. 48 turbine rules (1 per turbine cycling across key canonical dynamic channels).
        string[] turbineSuffixes = ["-NAC-ANEM", "-CMS-VIB", "-STAT-RTD", "-OIL-TEMP", "-GEAR-SPD", "-CONV-TMP"];
        var turbines = snapshot.TurbineFleet.Turbines;
        for (int i = 0; i < turbines.Count && rulesSeeded < 48; i++)
        {
            string suffix = turbineSuffixes[i % turbineSuffixes.Length];
            string sensorId = $"{turbines[i].TurbineId}{suffix}";
            var op = (i % 2 == 0)
                ? SensorAlarmComparisonOp.GREATER_OR_EQUAL
                : SensorAlarmComparisonOp.LESS_OR_EQUAL;
            double jitter = rng.NextRange(-0.2, 0.4);
            double baseDelta = suffix switch
            {
                "-NAC-ANEM" => 0.3 + jitter,
                "-CMS-VIB" => 0.1 + (jitter * 0.2),
                "-GEAR-SPD" => 0.4 + jitter,
                _ => 0.5 + jitter
            };

            TryAddCalibratedRule(
                sensorId,
                op,
                baseDelta,
                PickSeverity(i),
                $"Ultra Stress T-Rule #{i + 1}");
        }

        // 2. 12 plant / BESS / substation / weather rules calibrated near live telemetry.
        var plantCandidates = allSensors
            .Where(static s => !s.HostEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static s => s.SensorId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int plantAdded = 0;
        if (plantCandidates.Count > 0)
        {
            int stride = Math.Max(1, plantCandidates.Count / 12);
            for (int i = 0; i < plantCandidates.Count && plantAdded < 12; i += stride)
            {
                var sensor = plantCandidates[i];
                var op = (plantAdded % 2 == 0)
                    ? SensorAlarmComparisonOp.GREATER_OR_EQUAL
                    : SensorAlarmComparisonOp.LESS_OR_EQUAL;
                double delta = Math.Max(0.05, Math.Abs(sensor.CurrentNumericValue) * 0.02) + rng.NextRange(0.0, 0.25);
                session.AddUserAlarmRule(
                    sensorId: sensor.SensorId,
                    comparisonOp: op,
                    thresholdValue: Math.Round(op == SensorAlarmComparisonOp.GREATER_OR_EQUAL
                        ? sensor.CurrentNumericValue + delta
                        : sensor.CurrentNumericValue - delta, 2),
                    severity: PickSeverity(plantAdded + 1),
                    customLabel: $"Ultra Stress Plant-Rule #{plantAdded + 1}");
                plantAdded++;
                rulesSeeded++;
            }
        }

        // 3. 12 tight high-sensitivity rules calibrated right at/below live readings so alerts trigger immediately and flap.
        int tightAdded = 0;
        for (int i = 0; i < turbines.Count && tightAdded < 12; i++)
        {
            string suffix = (tightAdded % 3) switch
            {
                0 => "-NAC-ANEM",
                1 => "-CMS-VIB",
                _ => "-STAT-RTD"
            };
            string sensorId = $"{turbines[i].TurbineId}{suffix}";
            if (!sensorMap.TryGetValue(sensorId, out var sensor))
            {
                continue;
            }

            var op = (tightAdded % 2 == 0)
                ? SensorAlarmComparisonOp.GREATER_OR_EQUAL
                : SensorAlarmComparisonOp.LESS_OR_EQUAL;
            double offset = op == SensorAlarmComparisonOp.GREATER_OR_EQUAL ? -0.15 : 0.15;
            session.AddUserAlarmRule(
                sensorId: sensor.SensorId,
                comparisonOp: op,
                thresholdValue: Math.Round(sensor.CurrentNumericValue + offset, 2),
                severity: PickSeverity(tightAdded + 2),
                customLabel: $"Ultra Stress Flap-Rule #{tightAdded + 1}");
            tightAdded++;
            rulesSeeded++;
        }

        return (watchedCount, rulesSeeded);
    }
}
