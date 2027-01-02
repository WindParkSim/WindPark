using System.Diagnostics;
using System.Globalization;
using System.Text;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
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

public sealed record NevadaBuildoutOptions(
    ulong Seed = 58411UL,
    int TargetTurbineCount = 4,
    bool EnableLiveChaos = false,
    bool BypassChaosHoldPeriods = false,
    bool IncludeMidBuildoutSaveReload = true,
    int PostBuildoutRunTicks = 1440,
    int MaxTotalTicks = 25000,
    string MapId = "nevada-mojave-desert");

public sealed record BuildoutMilestone(
    string Name,
    long Tick,
    double SimHours,
    int SubstationTier,
    int TurbineCount,
    int BessRackCount,
    int PlantCrewCount,
    int OpenPostings,
    double PoiOutputMw,
    double CashBalanceUsd,
    AuxBusSource AuxBusSource,
    string Note);

public sealed record BuildoutFinding(
    string Severity,
    string Category,
    long Tick,
    string Summary,
    string Details);

public sealed record BuildoutAlarmSummary(
    string AlarmCode,
    AlarmSeverity MaxSeverity,
    int Count,
    long FirstTick,
    long LastTick,
    string SampleEntity,
    string SampleSummary);

public sealed record BuildoutCommandRecord(
    long Tick,
    CommandType CommandType,
    EngineId TargetEngine,
    string? TargetEntityId,
    bool AcceptedByRouter,
    string? RejectionReason);

public sealed record NevadaBuildoutAuditResult(
    NevadaBuildoutOptions Options,
    bool CompletedAllPhases,
    string FinalPhase,
    long FinalTick,
    double ElapsedMs,
    bool ChaosFirewallIntact,
    bool NoNaNOrInfinity,
    bool SaveReloadRoundTripPassed,
    bool SaveReloadAttempted,
    int TotalCommandsSubmitted,
    int RouterRejectedCommands,
    int EngineRejectedReceipts,
    double StartingCashUsd,
    double EndingCashUsd,
    double TotalCraneStandbyUsd,
    double PeakPoiOutputMw,
    double AveragePostBuildoutPoiMw,
    IReadOnlyList<BuildoutMilestone> Milestones,
    IReadOnlyList<BuildoutFinding> Findings,
    IReadOnlyList<BuildoutAlarmSummary> AlarmSummaries,
    IReadOnlyList<BuildoutCommandRecord> RejectedCommands,
    IReadOnlyList<string> CompletedProjectIds,
    IReadOnlyList<string> OrphanedWorkOrders,
    IReadOnlyDictionary<string, ScadaSnapshot> MilestoneSnapshots);

/// <summary>
/// Deterministic, zero-token scripted operator harness that runs a full greenfield
/// Tier 0 -> Tier 1 -> Aux Power -> BESS -> Crew -> 4-Turbine buildout on Nevada
/// through SimulationSessionHost, CommandRouter, all 5 engines, and SaveGameSerializer.
/// Reads strictly from player-safe ScadaSnapshot state.
/// </summary>
public static class NevadaBuildoutPlaytestRunner
{
    private const int StallThresholdTicks = 240;
    private static readonly string[] DefaultTurbineModels =
    [
        "geared-dfig-3mw",
        "geared-dfig-3mw",
        "desert-high-temp-4mw",
        "desert-high-temp-4mw"
    ];

    public static async Task<NevadaBuildoutAuditResult> RunAsync(
        NevadaBuildoutOptions options,
        string dataDir,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var bundle = MapPresetLoader.LoadMap(dataDir, options.MapId);
        var initialWorld = MapPresetLoader.CreateInitialWorld(bundle);

        var milestones = new List<BuildoutMilestone>();
        var milestoneSnapshots = new Dictionary<string, ScadaSnapshot>(StringComparer.OrdinalIgnoreCase);
        var findings = new List<BuildoutFinding>();
        var alarmStats = new Dictionary<string, (AlarmSeverity MaxSev, int Count, long FirstTick, long LastTick, string Entity, string Summary)>(StringComparer.OrdinalIgnoreCase);
        var seenAlarmIds = new HashSet<string>(StringComparer.Ordinal);
        var seenOpLogIds = new HashSet<string>(StringComparer.Ordinal);
        var rejectedCommands = new List<BuildoutCommandRecord>();
        var completedProjects = new List<string>();
        var orphanedWorkOrders = new List<string>();
        var seenActuatorRejects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int cmdSeq = 0;
        int totalCommands = 0;
        int routerRejected = 0;
        int engineRejected = 0;
        bool firewallOk = true;
        bool finiteOk = true;
        bool saveReloadPassed = !options.IncludeMidBuildoutSaveReload;
        bool saveReloadAttempted = false;
        double startingCash = initialWorld.PlantBessGrid.CashBalanceUsd;
        double peakPoiMw = 0.0;
        double postBuildoutMwSum = 0.0;
        int postBuildoutTicksCounted = 0;

        string phase = "PHASE_0_GREENFIELD";
        bool completedAllPhases = false;

        // Track one-shot ordering flags so we don't spam identical capital orders.
        bool orderedSubT1 = false;
        bool orderedUps = false;
        bool orderedAts = false;
        bool orderedGen = false;
        bool upsCommissioned = false;
        bool atsCommissioned = false;
        bool subCommissioned = false;
        bool genStandbyAttempted = false;
        bool genCloseAttempted = false;
        int crewPositionsPosted = 0;
        bool hiredFallbackCrew = false;
        bool orderedBess1 = false;
        bool bessOnline = false;
        int turbinesOrdered = 0;
        int postBuildoutStartTick = -1;

        // Track progress signatures for stall detection.
        string? lastSubSig = null;
        long lastSubProgressTick = 0;
        bool subStallLogged = false;

        string? lastBessSig = null;
        long lastBessProgressTick = 0;
        bool bessStallLogged = false;

        string? lastTurbSig = null;
        long lastTurbProgressTick = 0;
        bool turbStallLogged = false;

        var lastUpgradeSigs = new Dictionary<string, (string Sig, long Tick, bool Logged)>(StringComparer.OrdinalIgnoreCase);
        var activeProjectTracker = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var sessionHolder = CreateSession(bundle, initialWorld, options.Seed, options, restoredBuffers: null);
        SimulationOrchestrator orchestrator = sessionHolder.Orchestrator;
        SimulationSessionHost session = sessionHolder.Session;

        void RecordMilestone(string name, ScadaSnapshot snap, string note)
        {
            if (milestoneSnapshots.ContainsKey(name)) return;
            milestoneSnapshots[name] = snap;
            int crewCount = snap.WorkEmergency.CrewRoster?.Count(static c =>
                c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid) ?? 0;
            milestones.Add(new BuildoutMilestone(
                Name: name,
                Tick: snap.Tick,
                SimHours: Math.Round(snap.Tick * Math.Max(1, orchestrator.SimulatedMinutesPerTick) / 60.0, 2),
                SubstationTier: snap.PlantBessGrid.SubstationTier,
                TurbineCount: snap.TurbineFleet.Turbines.Count,
                BessRackCount: snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Count,
                PlantCrewCount: crewCount,
                OpenPostings: snap.WorkEmergency.SafeOpenPositionPostings.Count,
                PoiOutputMw: Math.Round(snap.PlantKpis.TotalOutputMw, 2),
                CashBalanceUsd: Math.Round(snap.PlantBessGrid.CashBalanceUsd, 2),
                AuxBusSource: snap.PlantBessGrid.AuxBusSource,
                Note: note));
        }

        void AddFinding(string severity, string category, long tick, string summary, string details)
        {
            findings.Add(new BuildoutFinding(severity, category, tick, summary, details));
        }

        bool Send(
            CommandType commandType,
            EngineId targetEngine,
            string? targetEntityId,
            Dictionary<string, string>? payload = null,
            bool expectPossibleRejection = false)
        {
            var snap = session.CurrentSnapshot;
            var cmd = new CommandEnvelope(
                CommandId: $"nv-pt-{++cmdSeq}",
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: targetEngine,
                TargetEntityId: targetEntityId,
                CommandType: commandType,
                Payload: payload ?? new Dictionary<string, string>());

            totalCommands++;
            var res = session.SubmitCommand(cmd);
            if (!res.IsValid)
            {
                routerRejected++;
                var rec = new BuildoutCommandRecord(snap.Tick, commandType, targetEngine, targetEntityId, false, res.RejectionReason);
                rejectedCommands.Add(rec);
                if (!expectPossibleRejection)
                {
                    AddFinding("ERROR", "COMMAND_ROUTER_REJECT", snap.Tick,
                        $"{commandType} -> {targetEntityId ?? "SITE"} rejected by CommandRouter",
                        res.RejectionReason ?? "No reason provided.");
                }
            }
            return res.IsValid;
        }

        void AuditSnapshot(ScadaSnapshot snap, bool forceDeepChecks)
        {
            if (double.IsFinite(snap.PlantKpis.TotalOutputMw) && snap.PlantKpis.TotalOutputMw > peakPoiMw)
            {
                peakPoiMw = snap.PlantKpis.TotalOutputMw;
            }

            bool sawNewAlarm = false;
            foreach (var alarm in snap.SafeActiveAlerts.Concat(snap.SafeActiveMessages))
            {
                if (!seenAlarmIds.Add(alarm.EventId)) continue;
                sawNewAlarm = true;
                string code = string.IsNullOrWhiteSpace(alarm.AlarmCode) ? alarm.EventType : alarm.AlarmCode!;
                string renderedSummary = MessageCatalog.Default.FormatSummary(alarm);
                if (alarmStats.TryGetValue(code, out var existing))
                {
                    bool upgradeSample = alarm.Severity > existing.MaxSev;
                    var maxSev = upgradeSample ? alarm.Severity : existing.MaxSev;
                    alarmStats[code] = (
                        maxSev,
                        existing.Count + 1,
                        existing.FirstTick,
                        snap.Tick,
                        upgradeSample ? (alarm.TargetEntityId ?? "SITE") : existing.Entity,
                        upgradeSample ? renderedSummary : existing.Summary);
                }
                else
                {
                    alarmStats[code] = (alarm.Severity, 1, snap.Tick, snap.Tick, alarm.TargetEntityId ?? "SITE", renderedSummary);
                }

                if (code is "EXP-201" or "EXP-202" or "EXP-203" or "EXP-204" or "EXP-205"
                    or "EXP-210" or "EXP-211" or "EXP-212" or "EXP-213"
                    or "LOTO-202" or "LOTO-401" or "ELEC-202" or "GRID-211")
                {
                    AddFinding(
                        alarm.Severity >= AlarmSeverity.CRITICAL ? "CRITICAL" : "WARN",
                        "WORKFLOW_ALARM",
                        snap.Tick,
                        $"{code} on {alarm.TargetEntityId ?? "SITE"}",
                        renderedSummary);
                }
            }

            foreach (var ev in snap.SafeMasterHistory)
            {
                if (ev.Channel != EventChannel.NOTICE || ev.Notice?.NoticeTag != NoticeTag.COMMAND) continue;
                if (!seenOpLogIds.Add(ev.EventId)) continue;
                string summary = MessageCatalog.Default.FormatSummary(ev);
                if (summary.Contains("rejected", StringComparison.OrdinalIgnoreCase))
                {
                    engineRejected++;
                }
            }

            // Detect ActionButton rejected holds
            foreach (var entry in session.ActionButtons.GetActiveEntries())
            {
                if (entry.State == ActionButtonLifecycleState.REJECTED)
                {
                    string key = $"{entry.SequenceId}:{entry.ActionBtnTag}";
                    if (seenActuatorRejects.Add(key))
                    {
                        engineRejected++;
                        rejectedCommands.Add(new BuildoutCommandRecord(
                            snap.Tick, entry.CommandType, EngineId.PLANT_BESS_GRID, entry.TargetEntityId, true,
                            $"ACTION_BTN REJECTED: {entry.StatusMessage ?? entry.ActionBtnTag}"));
                        AddFinding("WARN", "ACTION_BTN_REJECTED", snap.Tick,
                            $"{entry.CommandType} ({entry.TargetEntityId ?? "SITE"}) rejected by engine",
                            entry.StatusMessage ?? "No receipt message.");
                    }
                }
            }

            // Acknowledge alarms in batches so active alert inbox never saturates during 4-week soak.
            if (snap.SafeActiveAlerts.Count >= 12)
            {
                Send(CommandType.ACKNOWLEDGE_ALARM, EngineId.PLANT_BESS_GRID, "SCADA-ALARMS");
            }

            if (forceDeepChecks || sawNewAlarm || snap.Tick % 60 == 0)
            {
                if (firewallOk && !PlaytestStateEvaluator.CheckChaosFirewall(snap, out string fwErr))
                {
                    firewallOk = false;
                    AddFinding("CRITICAL", "CHAOS_FIREWALL", snap.Tick, "Chaos visibility firewall breach", fwErr);
                }
                if (finiteOk && !PlaytestStateEvaluator.CheckNoNaNOrInfinity(snap, out string nanErr))
                {
                    finiteOk = false;
                    AddFinding("CRITICAL", "NON_FINITE_TELEMETRY", snap.Tick, "NaN/Infinity detected", nanErr);
                }
            }

            // Track completed capital projects and check for orphaned child work orders.
            CheckProjectCompletionAndOrphans(snap, activeProjectTracker, completedProjects, orphanedWorkOrders, AddFinding);

            // Track stalls on active projects.
            var we = snap.WorkEmergency;
            CheckStall(we.ActiveSubstationUpgrade is null ? null : $"{we.ActiveSubstationUpgrade.TargetTier}:{we.ActiveSubstationUpgrade.IsDemobilizing}:{we.ActiveSubstationUpgrade.TicksRemaining}",
                we.ActiveSubstationUpgrade?.GateBlockedReason,
                $"Substation {we.ActiveSubstationUpgrade?.UpgradeId}",
                snap.Tick, ref lastSubSig, ref lastSubProgressTick, ref subStallLogged, false, snap, AddFinding);

            CheckStall(we.ActiveBessConstructionProject is null ? null : $"{we.ActiveBessConstructionProject.ProjectId}:{we.ActiveBessConstructionProject.IsDemobilizing}:{we.ActiveBessConstructionProject.TicksRemaining}",
                we.ActiveBessConstructionProject?.GateBlockedReason,
                $"BESS {we.ActiveBessConstructionProject?.ProjectId}",
                snap.Tick, ref lastBessSig, ref lastBessProgressTick, ref bessStallLogged, false, snap, AddFinding);

            bool craneWaitingOrMob = false;
            if (we.ActiveConstructionProject is { } cp)
            {
                var crane = we.SafeCraneBookings.FirstOrDefault(c => string.Equals(c.WorkOrderId, cp.ProjectId, StringComparison.OrdinalIgnoreCase));
                craneWaitingOrMob = cp.Stage == ConstructionStage.TOWER_ERECTION
                    && crane is { Status: CraneBookingStatus.MOBILIZING or CraneBookingStatus.WEATHER_STANDBY };
            }
            CheckStall(we.ActiveConstructionProject is null ? null : $"{we.ActiveConstructionProject.ProjectId}:{we.ActiveConstructionProject.Stage}:{we.ActiveConstructionProject.StageTicksRemaining}",
                we.ActiveConstructionProject?.GateBlockedReason,
                $"Turbine {we.ActiveConstructionProject?.ProjectId} ({we.ActiveConstructionProject?.Stage})",
                snap.Tick, ref lastTurbSig, ref lastTurbProgressTick, ref turbStallLogged, craneWaitingOrMob, snap, AddFinding);

            var activeUpgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var upg in we.SafeActivePlantUpgrades)
            {
                activeUpgIds.Add(upg.ProjectId);
                string sig = $"{upg.TicksRemaining}:{upg.GateBlockedReason}";
                if (!lastUpgradeSigs.TryGetValue(upg.ProjectId, out var prevUpg) || prevUpg.Sig != sig)
                {
                    lastUpgradeSigs[upg.ProjectId] = (sig, snap.Tick, false);
                }
                else if (!prevUpg.Logged && snap.Tick - prevUpg.Tick >= StallThresholdTicks)
                {
                    lastUpgradeSigs[upg.ProjectId] = (sig, prevUpg.Tick, true);
                    AddFinding("WARN", "PROJECT_STALL", snap.Tick,
                        $"Plant upgrade {upg.ProjectId} ({upg.UpgradeId}) stalled >= {StallThresholdTicks} ticks",
                        $"Remaining={upg.TicksRemaining}/{upg.TotalTicks}, Gate='{upg.GateBlockedReason ?? "none"}'.");
                }
            }
            foreach (var staleId in lastUpgradeSigs.Keys.Where(k => !activeUpgIds.Contains(k)).ToList())
            {
                lastUpgradeSigs.Remove(staleId);
            }
        }

        // Phase 0: Audit greenfield start
        var startSnap = session.CurrentSnapshot;
        RecordMilestone("GreenfieldTier0", startSnap, "Initial Nevada Tier 0 greenfield state.");
        AuditSnapshot(startSnap, forceDeepChecks: true);

        if (startSnap.PlantBessGrid.SubstationTier != 0 || startSnap.TurbineFleet.Turbines.Count != 0)
        {
            AddFinding("WARN", "INITIAL_STATE", startSnap.Tick,
                "Unexpected Nevada greenfield start",
                $"SubTier={startSnap.PlantBessGrid.SubstationTier}, Turbines={startSnap.TurbineFleet.Turbines.Count}.");
        }

        for (int iter = 0; iter < options.MaxTotalTicks; iter++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snap = session.CurrentSnapshot;
            var plant = snap.PlantBessGrid;
            var we = snap.WorkEmergency;
            var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();

            ElectricalAssetState? FindAsset(string id) =>
                assets.FirstOrDefault(a => string.Equals(a.AssetId, id, StringComparison.OrdinalIgnoreCase));

            // --- Phase 1: Substation Tier 1 + Aux Power (UPS, ATS, GEN) ---
            if (phase is "PHASE_0_GREENFIELD" or "PHASE_1_SUB_AND_AUX")
            {
                phase = "PHASE_1_SUB_AND_AUX";

                if (!orderedSubT1 && plant.SubstationTier == 0 && we.ActiveSubstationUpgrade is null)
                {
                    orderedSubT1 = Send(CommandType.ORDER_SUBSTATION_UPGRADE, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
                        new Dictionary<string, string> { ["targetTier"] = "1" });
                    if (orderedSubT1) activeProjectTracker["SUB-UPG-T1"] = "SUB-UPG-T1";
                }

                if (!orderedUps && !plant.IsUpsBuilt && !we.SafeActivePlantUpgrades.Any(u => u.UpgradeId == "BUILD_UPS_001"))
                {
                    orderedUps = Send(CommandType.ORDER_PLANT_UPGRADE, EngineId.WORK_FLEET_EMERGENCY, "SITE",
                        new Dictionary<string, string> { ["upgradeId"] = "BUILD_UPS_001" });
                    if (orderedUps) activeProjectTracker["UPGRD-BLD-UPS"] = "UPGRD-BLD-UPS";
                }

                if (!orderedAts && !plant.IsAtsBuilt && !we.SafeActivePlantUpgrades.Any(u => u.UpgradeId == "BUILD_ATS_001"))
                {
                    orderedAts = Send(CommandType.ORDER_PLANT_UPGRADE, EngineId.WORK_FLEET_EMERGENCY, "SITE",
                        new Dictionary<string, string> { ["upgradeId"] = "BUILD_ATS_001" });
                    if (orderedAts) activeProjectTracker["UPGRD-BLD-ATS"] = "UPGRD-BLD-ATS";
                }

                if (!orderedGen && !plant.IsDieselBuilt && !we.SafeActivePlantUpgrades.Any(u => u.UpgradeId == "BUILD_GEN_001"))
                {
                    orderedGen = Send(CommandType.ORDER_PLANT_UPGRADE, EngineId.WORK_FLEET_EMERGENCY, "SITE",
                        new Dictionary<string, string> { ["upgradeId"] = "BUILD_GEN_001" });
                    if (orderedGen) activeProjectTracker["UPGRD-BLD-GEN"] = "UPGRD-BLD-GEN";
                }

                bool subBuiltAndClear = plant.SubstationTier >= 1 && we.ActiveSubstationUpgrade is null;
                if (subBuiltAndClear && plant.IsUpsBuilt && plant.IsAtsBuilt && plant.IsDieselBuilt)
                {
                    // Step 1a: Energize UPS-001
                    var ups = FindAsset("UPS-001");
                    if (!upsCommissioned && ups is not null)
                    {
                        if (ups.LotoLocked)
                        {
                            if (ups.LotoTransitionTicksRemaining == 0)
                            {
                                Send(CommandType.REMOVE_ELECTRICAL_LOTO, EngineId.PLANT_BESS_GRID, "UPS-001");
                            }
                        }
                        else if (plant.UpsOperatingMode == AuxUnitOperatingMode.IDLE_OFF)
                        {
                            Send(CommandType.SET_AUX_UNIT_MODE, EngineId.PLANT_BESS_GRID, "UPS-001",
                                new Dictionary<string, string> { ["mode"] = nameof(AuxUnitOperatingMode.START_RUN) });
                        }
                        else if (plant.UpsEnergizeTicksRemaining == 0 && plant.UpsOutputVoltageV >= 100.0 && !ups.BreakerClosed)
                        {
                            Send(CommandType.CLOSE_ELECTRICAL_BREAKER, EngineId.PLANT_BESS_GRID, "UPS-001");
                        }
                        else if (ups.BreakerClosed && plant.UpsOutputVoltageV >= 100.0)
                        {
                            upsCommissioned = true;
                        }
                    }

                    // Step 1b: Bring ATS-001 online in AUTO
                    var ats = FindAsset("ATS-001");
                    if (upsCommissioned && !atsCommissioned && ats is not null)
                    {
                        if (ats.LotoLocked)
                        {
                            if (ats.LotoTransitionTicksRemaining == 0)
                            {
                                Send(CommandType.REMOVE_ELECTRICAL_LOTO, EngineId.PLANT_BESS_GRID, "ATS-001");
                            }
                        }
                        else if (plant.AtsTransferMode != AtsTransferMode.AUTO)
                        {
                            Send(CommandType.SET_ATS_TRANSFER_MODE, EngineId.PLANT_BESS_GRID, "ATS-001",
                                new Dictionary<string, string> { ["mode"] = nameof(AtsTransferMode.AUTO) });
                        }
                        else if (!ats.BreakerClosed)
                        {
                            Send(CommandType.CLOSE_ELECTRICAL_BREAKER, EngineId.PLANT_BESS_GRID, "ATS-001");
                        }
                        else if (plant.AtsBusVoltageV >= 100.0 && plant.AuxBusSource != AuxBusSource.DE_ENERGIZED)
                        {
                            atsCommissioned = true;
                        }
                    }

                    // Step 1c: Energize SUB-001
                    var sub = FindAsset("SUB-001");
                    if (atsCommissioned && !subCommissioned && sub is not null)
                    {
                        if (sub.LotoLocked)
                        {
                            if (sub.LotoTransitionTicksRemaining == 0)
                            {
                                Send(CommandType.REMOVE_ELECTRICAL_LOTO, EngineId.PLANT_BESS_GRID, "SUB-001");
                            }
                        }
                        else if (!sub.BreakerClosed)
                        {
                            Send(CommandType.CLOSE_ELECTRICAL_BREAKER, EngineId.PLANT_BESS_GRID, "SUB-001");
                        }
                        else
                        {
                            subCommissioned = true;
                            if (plant.AuxBusSource != AuxBusSource.GRID_STATION_SERVICE)
                            {
                                AddFinding("WARN", "AUX_BUS_SOURCE", snap.Tick,
                                    "SUB-001 closed with ATS online, but AuxBusSource is not GRID_STATION_SERVICE",
                                    $"Actual AuxBusSource={plant.AuxBusSource}, AtsBusVoltageV={plant.AtsBusVoltageV:F1}.");
                            }
                        }
                    }

                    // Step 1d: Put UPS in AUTO_STANDBY and test GEN-001 LOTO/standby behavior
                    if (subCommissioned)
                    {
                        if (plant.UpsOperatingMode == AuxUnitOperatingMode.START_RUN)
                        {
                            Send(CommandType.SET_AUX_UNIT_MODE, EngineId.PLANT_BESS_GRID, "UPS-001",
                                new Dictionary<string, string> { ["mode"] = nameof(AuxUnitOperatingMode.AUTO_STANDBY) });
                        }

                        var gen = FindAsset("GEN-001");
                        if (gen is not null && gen.LotoLocked && gen.LotoTransitionTicksRemaining == 0)
                        {
                            Send(CommandType.REMOVE_ELECTRICAL_LOTO, EngineId.PLANT_BESS_GRID, "GEN-001");
                        }
                        else if (gen is not null && !gen.LotoLocked)
                        {
                            if (!genStandbyAttempted)
                            {
                                genStandbyAttempted = true;
                                Send(CommandType.SET_AUX_UNIT_MODE, EngineId.PLANT_BESS_GRID, "GEN-001",
                                    new Dictionary<string, string> { ["mode"] = nameof(AuxUnitOperatingMode.AUTO_STANDBY) },
                                    expectPossibleRejection: true);
                            }
                            else if (!genCloseAttempted && !gen.BreakerClosed)
                            {
                                genCloseAttempted = true;
                                Send(CommandType.CLOSE_ELECTRICAL_BREAKER, EngineId.PLANT_BESS_GRID, "GEN-001",
                                    expectPossibleRejection: true);
                            }
                            else
                            {
                                RecordMilestone("SubstationAndAuxLive", snap,
                                    $"SUB-001 closed, ATS={plant.AtsTransferMode}/{plant.AtsBusVoltageV:F0}V, AuxBus={plant.AuxBusSource}, GEN-001 fuel={plant.DieselFuelReservePct:F0}%, mode={plant.DieselOperatingMode}.");
                                phase = "PHASE_2_CREW_AND_BESS";
                            }
                        }
                    }
                }
            }

            // --- Phase 2: Staff 2 Plant Crews + Build First BESS Rack ---
            if (phase == "PHASE_2_CREW_AND_BESS")
            {
                while (crewPositionsPosted < 2)
                {
                    bool posted = Send(CommandType.POST_OPEN_POSITION, EngineId.WORK_FLEET_EMERGENCY, "SITE",
                        new Dictionary<string, string> { ["targetTier"] = nameof(CrewExperienceTier.WIND_TECH_2) });
                    crewPositionsPosted++;
                    if (!posted)
                    {
                        break;
                    }
                }

                if (!orderedBess1 && plant.SafeSubstationTelemetry.SafeRacks.Count == 0 && we.ActiveBessConstructionProject is null)
                {
                    orderedBess1 = Send(CommandType.ORDER_NEW_BESS_RACK, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
                        new Dictionary<string, string> { ["modelId"] = "bess-generac-1mwh" });
                    if (orderedBess1) activeProjectTracker["BESS-BUILD-01"] = "BESS-BUILD-01";
                }

                if (orderedBess1 && plant.SafeSubstationTelemetry.SafeRacks.Count >= 1 && we.ActiveBessConstructionProject is null)
                {
                    var bes = FindAsset("BES-001");
                    var besAux = FindAsset("BES-AUX");
                    if (bes is null || besAux is null)
                    {
                        AddFinding("ERROR", "BESS_HANDOVER", snap.Tick,
                            "BESS Rack 1 commissioned and demobilized but BES-001/BES-AUX missing",
                            $"BES-001={(bes is null ? "MISSING" : "OK")}, BES-AUX={(besAux is null ? "MISSING" : "OK")}.");
                    }
                    else
                    {
                        if (bes.LotoLocked && bes.LotoTransitionTicksRemaining == 0)
                        {
                            Send(CommandType.REMOVE_ELECTRICAL_LOTO, EngineId.PLANT_BESS_GRID, "BES-001");
                        }
                        if (besAux.LotoLocked && besAux.LotoTransitionTicksRemaining == 0)
                        {
                            Send(CommandType.REMOVE_ELECTRICAL_LOTO, EngineId.PLANT_BESS_GRID, "BES-AUX");
                        }
                        if (!bes.LotoLocked && !bes.BreakerClosed)
                        {
                            Send(CommandType.CLOSE_ELECTRICAL_BREAKER, EngineId.PLANT_BESS_GRID, "BES-001");
                        }
                        if (!besAux.LotoLocked && !besAux.BreakerClosed)
                        {
                            Send(CommandType.CLOSE_ELECTRICAL_BREAKER, EngineId.PLANT_BESS_GRID, "BES-AUX");
                        }
                        if (bes.BreakerClosed && besAux.BreakerClosed && !bessOnline)
                        {
                            Send(CommandType.SET_BESS_PCS_MODE, EngineId.PLANT_BESS_GRID, "BES-001",
                                new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) });
                            bessOnline = true;
                            int crewCount = we.CrewRoster?.Count(static c =>
                                c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid) ?? 0;
                            if (crewCount == 0 && we.SafeOpenPositionPostings.Count == 0 && !hiredFallbackCrew)
                            {
                                hiredFallbackCrew = true;
                                AddFinding("WARN", "CREW_RECRUITMENT", snap.Tick,
                                    "Posted 2 open positions but 0 crews hired and 0 postings active after BESS build",
                                    "Falling back to direct HIRE_PLANT_CREW check.");
                                Send(CommandType.HIRE_PLANT_CREW, EngineId.WORK_FLEET_EMERGENCY, "SITE");
                            }
                            RecordMilestone("BessCommissioned", snap,
                                $"BES-001 & BES-AUX closed, PCS=AUTO_PLANT_BALANCE, Racks={plant.SafeSubstationTelemetry.SafeRacks.Count}, Crews={crewCount}, Postings={we.SafeOpenPositionPostings.Count}.");
                            phase = "PHASE_3_TURBINE_BUILDOUT";
                        }
                    }
                }
            }

            // --- Phase 3: Sequential 4-Turbine Buildout (TUR-001 .. TUR-004) ---
            if (phase == "PHASE_3_TURBINE_BUILDOUT")
            {
                if (we.ActiveConstructionProject is { } cp)
                {
                    ManageActiveTurbineConstructionGates(cp, snap, Send);
                }
                else
                {
                    // Bring any newly commissioned feeders and turbines online
                    bool anyBringupPending = BringUpFeedersAndTurbines(snap, Send);

                    // Mid-buildout save/reload test once TUR-002 is commissioned & online
                    if (options.IncludeMidBuildoutSaveReload && !saveReloadAttempted
                        && snap.TurbineFleet.Turbines.Count == 2 && !anyBringupPending)
                    {
                        saveReloadAttempted = true;
                        RecordMilestone("MidBuildoutTur2", snap, "TUR-001 & TUR-002 online prior to save/reload round-trip.");
                        var reloadCheck = await PerformSaveReloadAsync(bundle, session, orchestrator, options, cancellationToken)
                            .ConfigureAwait(false);
                        await session.DisposeAsync().ConfigureAwait(false);
                        session = reloadCheck.NewSession;
                        orchestrator = reloadCheck.NewOrchestrator;
                        saveReloadPassed = reloadCheck.Passed;
                        if (!reloadCheck.Passed)
                        {
                            AddFinding("ERROR", "SAVE_RELOAD", snap.Tick,
                                "Mid-buildout save/reload continuity check failed",
                                reloadCheck.FailureDetail ?? "State mismatch after reload.");
                        }
                        else
                        {
                            AddFinding("INFO", "SAVE_RELOAD", snap.Tick,
                                "Mid-buildout save/reload round-trip passed",
                                $"Saved {reloadCheck.SavedBytes:N0} UTF-8 bytes at tick {snap.Tick}; state matched after reload.");
                        }
                        continue;
                    }

                    if (!anyBringupPending)
                    {
                        if (snap.TurbineFleet.Turbines.Count < options.TargetTurbineCount)
                        {
                            int nextIdx = snap.TurbineFleet.Turbines.Count;
                            string modelId = DefaultTurbineModels[Math.Min(nextIdx, DefaultTurbineModels.Length - 1)];
                            bool ordered = Send(CommandType.ORDER_NEW_TURBINE, EngineId.WORK_FLEET_EMERGENCY, "SITE",
                                new Dictionary<string, string> { ["modelId"] = modelId });
                            if (ordered)
                            {
                                turbinesOrdered++;
                                string projId = $"CONSTR-TUR-{nextIdx + 1:000}";
                                activeProjectTracker[projId] = projId;
                            }
                        }
                        else
                        {
                            RecordMilestone("FourTurbinesLive", snap,
                                $"{snap.TurbineFleet.Turbines.Count} turbines commissioned & released; starting {options.PostBuildoutRunTicks}-tick live run.");
                            postBuildoutStartTick = (int)snap.Tick;
                            phase = "PHASE_4_POST_BUILDOUT_RUN";
                        }
                    }
                }
            }

            // --- Phase 4: 24-Hour Live Operation Audit ---
            if (phase == "PHASE_4_POST_BUILDOUT_RUN")
            {
                postBuildoutMwSum += snap.PlantKpis.TotalOutputMw;
                postBuildoutTicksCounted++;

                // Keep tripped/parked turbines healthy if we're strictly auditing normal ops (unless faulted by live chaos)
                if (!options.EnableLiveChaos)
                {
                    BringUpFeedersAndTurbines(snap, Send);
                }

                if (snap.Tick - postBuildoutStartTick >= options.PostBuildoutRunTicks)
                {
                    RecordMilestone("PostBuildout24h", snap,
                        $"Completed {options.PostBuildoutRunTicks} ticks of live {snap.TurbineFleet.Turbines.Count}-turbine operation.");
                    completedAllPhases = true;
                    break;
                }
            }

            var nextSnap = await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
            AuditSnapshot(nextSnap, forceDeepChecks: false);
        }

        if (!completedAllPhases)
        {
            var finalSnap = session.CurrentSnapshot;
            AddFinding("ERROR", "DID_NOT_FINISH", finalSnap.Tick,
                $"Run stopped at {phase} after {options.MaxTotalTicks} iterations",
                $"SubTier={finalSnap.PlantBessGrid.SubstationTier}, Racks={finalSnap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Count}, " +
                $"Turbines={finalSnap.TurbineFleet.Turbines.Count}, ActiveSub={finalSnap.WorkEmergency.ActiveSubstationUpgrade?.UpgradeId ?? "none"}, " +
                $"ActiveBess={finalSnap.WorkEmergency.ActiveBessConstructionProject?.ProjectId ?? "none"} ({finalSnap.WorkEmergency.ActiveBessConstructionProject?.GateBlockedReason}), " +
                $"ActiveTur={finalSnap.WorkEmergency.ActiveConstructionProject?.ProjectId ?? "none"} ({finalSnap.WorkEmergency.ActiveConstructionProject?.Stage}, {finalSnap.WorkEmergency.ActiveConstructionProject?.GateBlockedReason}).");
        }

        var endSnap = session.CurrentSnapshot;
        AuditSnapshot(endSnap, forceDeepChecks: true);

        double totalStandby = endSnap.WorkEmergency.SafeCraneBookings.Sum(static c => c.AccruedStandbyFeesUsd);
        double avgPostMw = postBuildoutTicksCounted > 0 ? postBuildoutMwSum / postBuildoutTicksCounted : 0.0;

        await session.DisposeAsync().ConfigureAwait(false);
        sw.Stop();

        var sortedAlarms = alarmStats
            .OrderByDescending(static kv => kv.Value.MaxSev)
            .ThenByDescending(static kv => kv.Value.Count)
            .Select(static kv => new BuildoutAlarmSummary(
                kv.Key, kv.Value.MaxSev, kv.Value.Count, kv.Value.FirstTick, kv.Value.LastTick, kv.Value.Entity, kv.Value.Summary))
            .ToList();

        return new NevadaBuildoutAuditResult(
            Options: options,
            CompletedAllPhases: completedAllPhases,
            FinalPhase: phase,
            FinalTick: endSnap.Tick,
            ElapsedMs: sw.Elapsed.TotalMilliseconds,
            ChaosFirewallIntact: firewallOk,
            NoNaNOrInfinity: finiteOk,
            SaveReloadRoundTripPassed: saveReloadPassed,
            SaveReloadAttempted: saveReloadAttempted,
            TotalCommandsSubmitted: totalCommands,
            RouterRejectedCommands: routerRejected,
            EngineRejectedReceipts: engineRejected,
            StartingCashUsd: startingCash,
            EndingCashUsd: endSnap.PlantBessGrid.CashBalanceUsd,
            TotalCraneStandbyUsd: totalStandby,
            PeakPoiOutputMw: peakPoiMw,
            AveragePostBuildoutPoiMw: avgPostMw,
            Milestones: milestones,
            Findings: findings,
            AlarmSummaries: sortedAlarms,
            RejectedCommands: rejectedCommands,
            CompletedProjectIds: completedProjects,
            OrphanedWorkOrders: orphanedWorkOrders,
            MilestoneSnapshots: milestoneSnapshots);
    }

    private static void ManageActiveTurbineConstructionGates(
        ConstructionProjectRecord cp,
        ScadaSnapshot snap,
        Func<CommandType, EngineId, string?, Dictionary<string, string>?, bool, bool> send)
    {
        var turbineMap = snap.TurbineFleet.Turbines.ToDictionary(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase);

        void EnsureParkedAndLoto(string tid)
        {
            if (!turbineMap.TryGetValue(tid, out var t)) return;
            if (t.LotoLocked) return;
            if (t.TransitionPhase != TurbineTransitionPhase.NONE) return;

            if (t.BreakerClosed || !t.ParkedByOperator)
            {
                send(CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, EngineId.TURBINE_SUBSYSTEMS, tid, null, false);
            }
            else
            {
                send(CommandType.ENGAGE_TURBINE_LOTO, EngineId.TURBINE_SUBSYSTEMS, tid, null, false);
            }
        }

        void EnsureParked(string tid)
        {
            if (!turbineMap.TryGetValue(tid, out var t)) return;
            if (t.TransitionPhase != TurbineTransitionPhase.NONE) return;
            if (t.BreakerClosed || !t.ParkedByOperator)
            {
                send(CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, EngineId.TURBINE_SUBSYSTEMS, tid, null, false);
            }
        }

        if (cp.Stage is ConstructionStage.FOUNDATION_STAGING or ConstructionStage.TOWER_ERECTION)
        {
            foreach (string adjId in cp.RequiredAdjacentLotoUnitIds)
            {
                EnsureParkedAndLoto(adjId);
            }
        }
        else if (cp.Stage == ConstructionStage.CRANE_TRANSIT)
        {
            foreach (string corrId in cp.RequiredCorridorShutdownUnitIds)
            {
                EnsureParked(corrId);
            }
        }
        else if (cp.Stage == ConstructionStage.ELECTRICAL_TIE_IN && cp.RequiresFullFarmOutage)
        {
            foreach (var t in snap.TurbineFleet.Turbines)
            {
                EnsureParked(t.TurbineId);
            }
        }
    }

    private static bool BringUpFeedersAndTurbines(
        ScadaSnapshot snap,
        Func<CommandType, EngineId, string?, Dictionary<string, string>?, bool, bool> send)
    {
        bool anyPending = false;
        var assets = snap.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();

        var subAsset = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        if (snap.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED || subAsset is { Faulted: true } or { FireActive: true })
        {
            return true;
        }

        foreach (var asset in assets.Where(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase)))
        {
            if (asset.LotoLocked)
            {
                anyPending = true;
                if (asset.LotoTransitionTicksRemaining == 0)
                {
                    send(CommandType.REMOVE_ELECTRICAL_LOTO, EngineId.PLANT_BESS_GRID, asset.AssetId, null, false);
                }
            }
            else if (!asset.BreakerClosed)
            {
                anyPending = true;
                send(CommandType.CLOSE_ELECTRICAL_BREAKER, EngineId.PLANT_BESS_GRID, asset.AssetId, null, false);
            }
        }

        var feederClosedMap = assets
            .Where(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(static a => a.AssetId, static a => a.BreakerClosed && !a.LotoLocked, StringComparer.OrdinalIgnoreCase);

        foreach (var t in snap.TurbineFleet.Turbines)
        {
            if (t.LotoLocked)
            {
                anyPending = true;
                if (t.TransitionPhase == TurbineTransitionPhase.NONE)
                {
                    send(CommandType.REMOVE_TURBINE_LOTO, EngineId.TURBINE_SUBSYSTEMS, t.TurbineId, null, false);
                }
                continue;
            }

            if (t.TransitionPhase != TurbineTransitionPhase.NONE)
            {
                anyPending = true;
                continue;
            }

            bool restartBlocked = TurbineLockoutPolicy.GetBlockingRestartLockouts(t.LockoutReasons) != TurbineLockoutReason.None
                || t.SafeTelemetry.StatorWindingTempC >= 100.0
                || t.SafeTelemetry.ConverterTempC >= 86.0;
            bool feederReady = !feederClosedMap.TryGetValue(t.FeederId, out bool fc) || fc;
            if ((t.ParkedByOperator || !t.BreakerClosed) && feederReady && !restartBlocked)
            {
                anyPending = true;
                send(CommandType.COMMAND_TURBINE_RESTART, EngineId.TURBINE_SUBSYSTEMS, t.TurbineId, null, false);
            }
        }

        return anyPending;
    }

    private static void CheckProjectCompletionAndOrphans(
        ScadaSnapshot snap,
        Dictionary<string, string> activeProjectTracker,
        List<string> completedProjects,
        List<string> orphanedWorkOrders,
        Action<string, string, long, string, string> addFinding)
    {
        if (activeProjectTracker.Count == 0) return;
        var we = snap.WorkEmergency;
        var orders = we.WorkOrders ?? Array.Empty<WorkOrderRecord>();

        foreach (string projId in activeProjectTracker.Keys.ToList())
        {
            bool stillActive =
                string.Equals(we.ActiveSubstationUpgrade?.UpgradeId, projId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(we.ActiveBessConstructionProject?.ProjectId, projId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(we.ActiveConstructionProject?.ProjectId, projId, StringComparison.OrdinalIgnoreCase)
                || we.SafeActivePlantUpgrades.Any(u => string.Equals(u.ProjectId, projId, StringComparison.OrdinalIgnoreCase));

            if (stillActive) continue;

            // Project finished/cleared! Verify all linked WOs are closed (COMPLETED or CANCELLED).
            var linked = orders.Where(o =>
                string.Equals(o.WorkOrderId, projId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(o.ParentWorkOrderId, projId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(o.ExpansionProjectId, projId, StringComparison.OrdinalIgnoreCase)).ToList();

            if (linked.Count == 0)
            {
                // Might not have ticked yet after command enqueue; keep waiting for 1 tick if never seen.
                continue;
            }

            activeProjectTracker.Remove(projId);
            completedProjects.Add(projId);

            var openOrphans = linked.Where(o => o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED)).ToList();
            if (openOrphans.Count > 0)
            {
                foreach (var orphan in openOrphans)
                {
                    string desc = $"{orphan.WorkOrderId} ({orphan.Status}, Rem={orphan.RemainingWorkTicks}, Gate='{orphan.GateBlockedReason}')";
                    orphanedWorkOrders.Add(desc);
                }
                addFinding("WARN", "ORPHANED_WORK_ORDER", snap.Tick,
                    $"Project {projId} cleared with {openOrphans.Count} open/non-completed work order(s)",
                    string.Join(" | ", openOrphans.Select(o => $"{o.WorkOrderId}:{o.Status}")));
            }
        }
    }

    private static void CheckStall(
        string? signature,
        string? gateReason,
        string label,
        long tick,
        ref string? lastSig,
        ref long lastProgressTick,
        ref bool alreadyLogged,
        bool suppressForCraneTransitOrWeather,
        ScadaSnapshot snap,
        Action<string, string, long, string, string> addFinding)
    {
        if (signature is null)
        {
            lastSig = null;
            lastProgressTick = tick;
            alreadyLogged = false;
            return;
        }

        if (suppressForCraneTransitOrWeather)
        {
            lastProgressTick = tick;
            return;
        }

        if (!string.Equals(signature, lastSig, StringComparison.Ordinal))
        {
            lastSig = signature;
            lastProgressTick = tick;
            alreadyLogged = false;
            return;
        }

        if (!alreadyLogged && tick - lastProgressTick >= StallThresholdTicks)
        {
            alreadyLogged = true;
            addFinding("WARN", "PROJECT_STALL", tick,
                $"{label} stalled for >= {StallThresholdTicks} ticks",
                $"Sig='{signature}', Gate='{gateReason ?? "none"}', Wind={snap.WeatherSite.FreeStreamWindSpeedMps:F1} m/s, Gust={snap.WeatherSite.GustWindSpeedMps:F1} m/s, AuxBus={snap.PlantBessGrid.AuxBusSource}.");
        }
    }

    private static (SimulationOrchestrator Orchestrator, SimulationSessionHost Session) CreateSession(
        LoadedMapBundle bundle,
        SimulationWorldState world,
        ulong seed,
        NevadaBuildoutOptions options,
        SaveSessionBuffers? restoredBuffers)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: options.EnableLiveChaos ? bundle.Events.Values : Array.Empty<EventDefinition>(),
                wrenches: options.EnableLiveChaos ? bundle.Wrenches.Values : Array.Empty<WrenchDefinition>(),
                map: bundle.Map,
                bypassHoldPeriods: options.BypassChaosHoldPeriods),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads,
                turbineModels: bundle.TurbineModels,
                siteAccessMode: Enum.TryParse<SiteAccessMode>(bundle.Map.SiteAccessMode, true, out var accMode) ? accMode : SiteAccessMode.ONSHORE)
        ];

        var orchestrator = new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);

        var session = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId,
            saveRepository: null,
            activeSaveSlotId: null,
            restoredBuffers: restoredBuffers,
            autosaveIntervalTicks: 0,
            readOnlyDemoMode: true,
            disableAutoSlowdownOnAlert: true);

        return (orchestrator, session);
    }

    private static Task<(SimulationOrchestrator NewOrchestrator, SimulationSessionHost NewSession, bool Passed, int SavedBytes, string? FailureDetail)> PerformSaveReloadAsync(
        LoadedMapBundle bundle,
        SimulationSessionHost oldSession,
        SimulationOrchestrator oldOrchestrator,
        NevadaBuildoutOptions options,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var doc = oldSession.BuildSaveDocument("nv-mid-buildout");
        string json = SaveGameSerializer.Serialize(doc);
        int savedBytes = Encoding.UTF8.GetByteCount(json);
        var loaded = SaveGameSerializer.Deserialize(json);

        var (newOrch, newSession) = CreateSession(bundle, loaded.State, loaded.MasterSeed, options, loaded.SessionBuffers);
        var oldSnap = oldSession.CurrentSnapshot;
        var newSnap = newSession.CurrentSnapshot;

        var diffs = new List<string>();
        if (newSnap.Tick != oldSnap.Tick) diffs.Add($"Tick {oldSnap.Tick}->{newSnap.Tick}");
        if (newSnap.TurbineFleet.Turbines.Count != oldSnap.TurbineFleet.Turbines.Count)
            diffs.Add($"Turbines {oldSnap.TurbineFleet.Turbines.Count}->{newSnap.TurbineFleet.Turbines.Count}");
        if (newSnap.PlantBessGrid.SubstationTier != oldSnap.PlantBessGrid.SubstationTier)
            diffs.Add($"SubTier {oldSnap.PlantBessGrid.SubstationTier}->{newSnap.PlantBessGrid.SubstationTier}");
        if (newSnap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Count != oldSnap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Count)
            diffs.Add($"Racks {oldSnap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Count}->{newSnap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Count}");
        if (Math.Abs(newSnap.PlantBessGrid.CashBalanceUsd - oldSnap.PlantBessGrid.CashBalanceUsd) > 1.0)
            diffs.Add($"Cash ${oldSnap.PlantBessGrid.CashBalanceUsd:N2}->${newSnap.PlantBessGrid.CashBalanceUsd:N2}");
        if ((newSnap.PlantBessGrid.ElectricalAssets?.Count ?? 0) != (oldSnap.PlantBessGrid.ElectricalAssets?.Count ?? 0))
            diffs.Add($"ElectricalAssets {oldSnap.PlantBessGrid.ElectricalAssets?.Count ?? 0}->{newSnap.PlantBessGrid.ElectricalAssets?.Count ?? 0}");

        return Task.FromResult((newOrch, newSession, diffs.Count == 0, savedBytes, diffs.Count == 0 ? null : string.Join(", ", diffs)));
    }

    public static string FormatAuditReport(NevadaBuildoutAuditResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== WindPark Nevada {r.Options.TargetTurbineCount}-Turbine Buildout Playtest Audit ===");
        sb.AppendLine($"Mode={(r.Options.EnableLiveChaos ? "LIVE_CHAOS" : "CLEAN")} | Seed={r.Options.Seed} | Completed={r.CompletedAllPhases} | Phase={r.FinalPhase} | FinalTick={r.FinalTick} ({r.FinalTick / 60.0:F1}h) | Runtime={r.ElapsedMs:F0} ms");
        sb.AppendLine($"Firewall={(r.ChaosFirewallIntact ? "OK" : "LEAK")} | Finite={(r.NoNaNOrInfinity ? "OK" : "NaN/INF")} | SaveReload={(!r.Options.IncludeMidBuildoutSaveReload ? "SKIP" : (!r.SaveReloadAttempted ? "NOT_RUN" : (r.SaveReloadRoundTripPassed ? "PASS" : "FAIL")))}");
        sb.AppendLine($"Commands={r.TotalCommandsSubmitted} (RouterReject={r.RouterRejectedCommands}, EngineReject={r.EngineRejectedReceipts}) | Cash: ${r.StartingCashUsd:N0} -> ${r.EndingCashUsd:N0} | CraneStandby=${r.TotalCraneStandbyUsd:N0}");
        sb.AppendLine($"POI Peak={r.PeakPoiOutputMw:F2} MW | 24h Post-Buildout Avg={r.AveragePostBuildoutPoiMw:F2} MW | CompletedProjects={r.CompletedProjectIds.Count} | OrphanedWOs={r.OrphanedWorkOrders.Count}");

        sb.AppendLine("\n--- Milestones ---");
        foreach (var m in r.Milestones)
        {
            sb.AppendLine($"  T+{m.Tick,5} ({m.SimHours,6:F1}h) | {m.Name,-22} | SubT{m.SubstationTier} | Tur={m.TurbineCount} | Bess={m.BessRackCount} | Crew={m.PlantCrewCount} (Post={m.OpenPostings}) | POI={m.PoiOutputMw,5:F2} MW | ${m.CashBalanceUsd,10:N0} | Aux={m.AuxBusSource} | {m.Note}");
        }

        sb.AppendLine($"\n--- Findings ({r.Findings.Count}) ---");
        foreach (var f in r.Findings)
        {
            sb.AppendLine($"  [{f.Severity,-8}] T+{f.Tick,5} {f.Category,-22} | {f.Summary} :: {f.Details}");
        }

        sb.AppendLine($"\n--- Rejected Commands ({r.RejectedCommands.Count}) ---");
        foreach (var c in r.RejectedCommands)
        {
            sb.AppendLine($"  T+{c.Tick,5} {c.CommandType} -> {c.TargetEntityId ?? "SITE"} (RouterOk={c.AcceptedByRouter}) :: {c.RejectionReason}");
        }

        sb.AppendLine($"\n--- Orphaned Work Orders ({r.OrphanedWorkOrders.Count}) ---");
        foreach (var o in r.OrphanedWorkOrders)
        {
            sb.AppendLine($"  - {o}");
        }

        sb.AppendLine($"\n--- Alarm Summary ({r.AlarmSummaries.Count} distinct codes) ---");
        foreach (var a in r.AlarmSummaries)
        {
            sb.AppendLine($"  [{a.MaxSeverity,-8}] {a.AlarmCode,-18} x{a.Count,4} (T+{a.FirstTick}..{a.LastTick}) | {a.SampleEntity} :: {a.SampleSummary}");
        }

        return sb.ToString();
    }
}
