using System.Diagnostics;
using System.Text;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;

namespace WindPark.Headless.Playtester;

public static class PlaytestProcedureRunner
{
    public static async Task<PlaytestProcedureResult> RunAsync(
        PlaytestProcedure procedure,
        string dataDir,
        string? repoRoot = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var failures = new List<string>();
        var alarmsSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool firewallOk = true;
        bool finiteOk = true;
        int cmdSeq = 0;

        string mapId = procedure.Setup.MapId;
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        SimulationWorldState initialWorld;
        ulong seed = procedure.Setup.Seed;
        int minutesPerTick = procedure.Setup.MinutesPerTick ?? bundle.Map.SimulatedMinutesPerTick;

        if (!string.IsNullOrWhiteSpace(procedure.Setup.SaveFixture))
        {
            string baseDir = repoRoot ?? Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
            string fixturePath = Path.IsPathRooted(procedure.Setup.SaveFixture)
                ? procedure.Setup.SaveFixture
                : Path.Combine(baseDir, procedure.Setup.SaveFixture);
            string json = await File.ReadAllTextAsync(fixturePath, cancellationToken).ConfigureAwait(false);
            var doc = SaveGameSerializer.Deserialize(json);
            initialWorld = doc.State;
            seed = doc.MasterSeed;
        }
        else
        {
            initialWorld = MapPresetLoader.CreateInitialWorld(
                bundle,
                initialWindSpeedMps: procedure.Setup.InitialWindMps ?? 9.5);
        }

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map,
                bypassHoldPeriods: true),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads,
                turbineModels: bundle.TurbineModels,
                siteAccessMode: Enum.TryParse<SiteAccessMode>(bundle.Map.SiteAccessMode, true, out var accMode) ? accMode : SiteAccessMode.ONSHORE)
        ];

        await using var orchestrator = new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: minutesPerTick,
            initialState: initialWorld,
            engines: engines,
            enforceWallClockWatchdog: false);

        ScadaSnapshot snapshot = ScadaSnapshotProjector.Project(orchestrator.CurrentState, [], []);
        void ObserveSnapshot(ScadaSnapshot snap, IReadOnlyList<EventEnvelope> emitted)
        {
            foreach (var alarm in snap.SafeActiveAlerts.Concat(snap.SafeActiveMessages))
            {
                if (!string.IsNullOrWhiteSpace(alarm.AlarmCode))
                {
                    alarmsSeen.Add(alarm.AlarmCode);
                }
            }
            foreach (var ev in emitted)
            {
                if (ev.Visibility == EventVisibility.PLAYER_SCADA && !string.IsNullOrWhiteSpace(ev.AlarmCode))
                {
                    alarmsSeen.Add(ev.AlarmCode);
                }
            }

            if (firewallOk && !PlaytestStateEvaluator.CheckChaosFirewall(snap, out string fwErr))
            {
                firewallOk = false;
                failures.Add(fwErr);
            }
            if (finiteOk && !PlaytestStateEvaluator.CheckNoNaNOrInfinity(snap, out string nanErr))
            {
                finiteOk = false;
                failures.Add(nanErr);
            }
        }

        async Task StepOneAsync()
        {
            var report = await orchestrator.StepTickAsync(cancellationToken).ConfigureAwait(false);
            snapshot = ScadaSnapshotProjector.Project(report.WorldState, report.EmittedEvents, report.SupervisionRecords);
            ObserveSnapshot(snapshot, report.EmittedEvents);
        }

        ObserveSnapshot(snapshot, []);

        for (int stepIdx = 0; stepIdx < procedure.Steps.Count; stepIdx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = procedure.Steps[stepIdx];
            string kind = step.Kind.Trim().ToUpperInvariant();

            switch (kind)
            {
                case "TRIGGER_SELF":
                {
                    bool isEvent = string.Equals(procedure.SpecType, "EVENT", StringComparison.OrdinalIgnoreCase);
                    var cmdType = isEvent ? CommandType.DEBUG_TRIGGER_EVENT : CommandType.DEBUG_TRIGGER_WRENCH;
                    string payloadKey = isEvent ? "eventId" : "wrenchId";
                    var payload = new Dictionary<string, string>
                    {
                        [payloadKey] = procedure.SpecId,
                        ["immediate"] = (step.Immediate ?? true) ? "true" : "false"
                    };

                    orchestrator.EnqueueCommand(new CommandEnvelope(
                        CommandId: $"pt-{++cmdSeq}-trigger",
                        IssuedAtTick: snapshot.Tick,
                        Issuer: CommandIssuer.DEBUG_TOOLS,
                        TargetEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: step.TargetEntityId,
                        CommandType: cmdType,
                        Payload: payload));

                    await StepOneAsync().ConfigureAwait(false);
                    break;
                }
                case "RUN_TICKS":
                {
                    int ticks = Math.Max(1, step.Ticks ?? 1);
                    for (int t = 0; t < ticks; t++)
                    {
                        await StepOneAsync().ConfigureAwait(false);
                    }
                    break;
                }
                case "RUN_UNTIL":
                {
                    int maxTicks = Math.Max(1, step.MaxTicks ?? 60);
                    bool satisfied = false;
                    int initialCompleted = snapshot.WorkEmergency.WorkOrders?.Count(w => w.Status == WorkOrderStatus.COMPLETED) ?? 0;

                    for (int t = 0; t < maxTicks; t++)
                    {
                        await StepOneAsync().ConfigureAwait(false);
                        if (step.WorkOrderCompleted == true)
                        {
                            int curCompleted = snapshot.WorkEmergency.WorkOrders?.Count(w => w.Status == WorkOrderStatus.COMPLETED) ?? 0;
                            if (curCompleted > initialCompleted)
                            {
                                satisfied = true;
                                break;
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(step.AlarmCode))
                        {
                            bool match = (step.AlarmEverSeen == true)
                                ? alarmsSeen.Contains(step.AlarmCode)
                                : snapshot.SafeActiveAlerts.Concat(snapshot.SafeActiveMessages).Any(a => string.Equals(a.AlarmCode, step.AlarmCode, StringComparison.OrdinalIgnoreCase));
                            if (match)
                            {
                                satisfied = true;
                                break;
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(step.Path) && !string.IsNullOrWhiteSpace(step.Op))
                        {
                            if (PlaytestStateEvaluator.EvaluateAssertion(snapshot, alarmsSeen, step).Passed)
                            {
                                satisfied = true;
                                break;
                            }
                        }
                    }

                    if (!satisfied)
                    {
                        string target = step.WorkOrderCompleted == true
                            ? "workOrderCompleted"
                            : !string.IsNullOrWhiteSpace(step.AlarmCode)
                                ? $"alarm '{step.AlarmCode}'"
                                : $"{step.Path} {step.Op} {step.Value}";
                        failures.Add($"Step {stepIdx + 1} (RUN_UNTIL): condition '{target}' not met within {maxTicks} ticks (tick {snapshot.Tick}).");
                    }
                    break;
                }
                case "COMMAND":
                {
                    if (!Enum.TryParse<CommandType>(step.CommandType, ignoreCase: true, out var cmdType))
                    {
                        failures.Add($"Step {stepIdx + 1} (COMMAND): unknown CommandType '{step.CommandType}'.");
                        break;
                    }
                    if (!Enum.TryParse<EngineId>(step.TargetEngine, ignoreCase: true, out var targetEngine))
                    {
                        failures.Add($"Step {stepIdx + 1} (COMMAND): unknown TargetEngine '{step.TargetEngine}'.");
                        break;
                    }
                    var issuer = string.Equals(step.Issuer, "DEBUG_TOOLS", StringComparison.OrdinalIgnoreCase)
                        ? CommandIssuer.DEBUG_TOOLS
                        : CommandIssuer.PLAYER_OPERATOR;

                    orchestrator.EnqueueCommand(new CommandEnvelope(
                        CommandId: $"pt-{++cmdSeq}-cmd",
                        IssuedAtTick: snapshot.Tick,
                        Issuer: issuer,
                        TargetEngine: targetEngine,
                        TargetEntityId: step.TargetEntityId,
                        CommandType: cmdType,
                        Payload: step.Payload ?? new Dictionary<string, string>()));
                    break;
                }
                case "ASSERT":
                {
                    var result = PlaytestStateEvaluator.EvaluateAssertion(snapshot, alarmsSeen, step);
                    if (!result.Passed)
                    {
                        failures.Add($"Step {stepIdx + 1} (ASSERT): {result.Description} — expected {result.Expected}, got {result.Actual} (tick {snapshot.Tick}).");
                    }
                    break;
                }
                default:
                    failures.Add($"Step {stepIdx + 1}: unknown step kind '{step.Kind}'.");
                    break;
            }
        }

        sw.Stop();
        int completedCount = snapshot.WorkEmergency.WorkOrders?.Count(w => w.Status == WorkOrderStatus.COMPLETED) ?? 0;

        return new PlaytestProcedureResult(
            ProcedureId: procedure.ProcedureId,
            SpecType: procedure.SpecType,
            SpecId: procedure.SpecId,
            MapId: mapId,
            Seed: seed,
            FinalTick: snapshot.Tick,
            Passed: failures.Count == 0,
            Failures: failures,
            AlarmsSeen: alarmsSeen.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList(),
            ActiveAlarmCount: snapshot.SafeActiveAlerts.Count,
            CompletedWorkOrders: completedCount,
            ChaosFirewallIntact: firewallOk,
            NoNaNOrInfinity: finiteOk,
            ElapsedMs: sw.Elapsed.TotalMilliseconds);
    }

    public static string FormatSummaryReport(IReadOnlyList<PlaytestProcedureResult> results)
    {
        var sb = new StringBuilder();
        int passed = results.Count(r => r.Passed);
        int failed = results.Count - passed;
        sb.AppendLine($"=== WindPark Automated Playtest Report: {passed}/{results.Count} PASSED ({failed} failed) ===");
        foreach (var r in results)
        {
            string status = r.Passed ? "PASS" : "FAIL";
            sb.AppendLine(
                $"  [{status}] {r.ProcedureId,-38} | {r.SpecType,-6} {r.SpecId,-30} | Map={r.MapId} | " +
                $"T+{r.FinalTick,3} | FW={(r.ChaosFirewallIntact ? "OK" : "LEAK")} | " +
                $"Alarms=[{string.Join(",", r.AlarmsSeen)}] | {r.ElapsedMs:F0} ms");
            foreach (string f in r.Failures)
            {
                sb.AppendLine($"         -> {f}");
            }
        }
        return sb.ToString();
    }
}
