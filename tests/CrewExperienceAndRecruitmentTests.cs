using System.Text.Json;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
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
using Xunit;

namespace WindPark.Tests;

public sealed class CrewExperienceAndRecruitmentTests
{
    private static (SimulationOrchestrator Orch, LoadedMapBundle Bundle) CreateOrchestrator(
        string mapId = "texas-high-plains",
        ulong seed = 110001UL,
        bool includeChaos = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var initial = MapPresetLoader.CreateInitialWorld(bundle);
        var engines = new List<ISimulationEngine>
        {
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.MarketProfile, mapMaxPads: bundle.Map.MaxPads)
        };
        if (includeChaos)
        {
            engines.Add(new ChaosEngine(events: bundle.Events.Values.ToList(), wrenches: bundle.Wrenches.Values.ToList(), map: bundle.Map));
        }
        return (new SimulationOrchestrator(seed, 1, initial, engines, enforceWallClockWatchdog: false), bundle);
    }

    [Fact]
    public void DispatchCatalog_AllTemplatesClassified_AndSnapshotFirewallHasZeroLeakage()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string catalogPath = Path.Combine(dataDir, "dispatch", "dispatch-catalog.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(catalogPath));
        var types = doc.RootElement.GetProperty("dispatchTypes");
        Assert.True(types.GetArrayLength() >= 86, $"Expected >= 86 dispatch templates, got {types.GetArrayLength()}.");

        var validTiers = new HashSet<string>(["ROUTINE", "INTERMEDIATE", "COMPLEX"], StringComparer.Ordinal);
        foreach (var el in types.EnumerateArray())
        {
            Assert.True(el.TryGetProperty("taskComplexityTier", out var tierProp),
                $"Template '{el.GetProperty("templateId").GetString()}' missing taskComplexityTier.");
            Assert.Contains(tierProp.GetString() ?? string.Empty, validTiers);
        }

        // Verify global EXT-04 is present in roster.
        var catalog = DispatchCatalog.LoadDefault();
        Assert.Contains(catalog.InitialCrewRoster, static c =>
            c.CrewId == CrewExperiencePolicy.ContractWindTechCrewId
            && c.UnitCode == CrewExperiencePolicy.ContractWindTechUnitCode
            && c.ExperienceTier == CrewExperienceTier.WIND_TECH_3);

        // Verify compile-time firewall: ScadaSnapshot JSON contains ZERO hidden XP / complexity / burnout fields.
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var snap = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
        string json = JsonSerializer.Serialize(snap);
        Assert.DoesNotContain("experienceXp", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("taskComplexityTier", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("crewBurnout", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("burnoutPct", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MapStartingRosters_NevadaZeroCrews_CaliforniaBurnoutCrisis_TexasSingleTech2()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();

        // Nevada: 0 plant crews, EXT-04 present, Tier 0 blocks posting.
        var (nvOrch, _) = CreateOrchestrator("nevada-mojave-desert");
        var nvPlantCrews = nvOrch.CurrentState.WorkEmergency.CrewRoster!
            .Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
            .ToList();
        Assert.Empty(nvPlantCrews);
        Assert.Contains(nvOrch.CurrentState.WorkEmergency.CrewRoster!, static c => CrewExperiencePolicy.IsContractWindTech(c.CrewId));

        nvOrch.EnqueueCommand(new CommandEnvelope(
            "nv-post-t0", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.POST_OPEN_POSITION, new Dictionary<string, string> { ["targetTier"] = "WIND_TECH_1" }));
        var nvRes = await nvOrch.StepTickAsync();
        Assert.Contains(nvRes.EmittedEvents, static e => e.EventType == "PLANT_CREW_HIRE_REJECTED" && e.AlarmCode == "CREW-205");
        Assert.Empty(nvRes.WorldState.WorkEmergency.SafeOpenPositionPostings);

        // California: PLT-01 Sr. Tech (40% stamina, 78% burnout), PLT-02 Tech II (75%, 35%), BAY_BREAKROOM_BUNKS pre-installed.
        var (caOrch, _) = CreateOrchestrator("california-coastal-basin");
        var caPlant = caOrch.CurrentState.WorkEmergency.CrewRoster!
            .Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
            .OrderBy(static c => c.EffectiveUnitCode)
            .ToList();
        Assert.Equal(2, caPlant.Count);
        Assert.Equal("PLT-01", caPlant[0].EffectiveUnitCode);
        Assert.Equal(CrewExperienceTier.WIND_TECH_4, caPlant[0].ExperienceTier);
        Assert.Equal(40.0, caPlant[0].FatiguePct, 1);
        Assert.Equal("PLT-02", caPlant[1].EffectiveUnitCode);
        Assert.Equal(CrewExperienceTier.WIND_TECH_2, caPlant[1].ExperienceTier);
        Assert.Equal(75.0, caPlant[1].FatiguePct, 1);
        Assert.True(caOrch.CurrentState.PlantBessGrid.HasPlantUpgrade("BAY_BREAKROOM_BUNKS"));

        var plt1Burnout = caOrch.CurrentState.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(caPlant[0].CrewId);
        Assert.Equal(78.0, plt1Burnout.BurnoutPct, 1);
        Assert.Equal(1, plt1Burnout.LastResignationRollDay);

        // Day 1 tick 1: CREW-208 fires, ZERO Day-1 surprise resignation.
        var caTick1 = await caOrch.StepTickAsync();
        Assert.Contains(caTick1.EmittedEvents, static e => e.EventType == "CREW_TIME_OFF_REQUESTED" && e.AlarmCode == "CREW-208");
        Assert.DoesNotContain(caTick1.EmittedEvents, static e => e.EventType == "CREW_RESIGNED");
        Assert.Equal(2, caTick1.WorldState.WorkEmergency.CrewRoster!.Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE));

        // Texas: 1x Wind Technician II at 100% stamina, 0% burnout.
        var txBundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var txWorld = MapPresetLoader.CreateInitialWorld(txBundle);
        var txCrew = Assert.Single(txWorld.WorkEmergency.CrewRoster!, static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        Assert.Equal(CrewExperienceTier.WIND_TECH_2, txCrew.ExperienceTier);
        Assert.Equal(100.0, txCrew.FatiguePct, 1);
        Assert.Equal(65.0, txCrew.HourlyPayrollUsd, 2);
    }

    [Fact]
    public async Task PostOpenPosition_100PctEscrow_CancelRefunds80Pct_AndArrivalOnboardsAtZeroExtraCost()
    {
        var (orch, _) = CreateOrchestrator("texas-high-plains");
        double startCash = orch.CurrentState.PlantBessGrid.CashBalanceUsd;

        // 1. Insufficient cash blocks posting.
        orch.EnqueueCommand(new CommandEnvelope(
            "drain-cash", 0, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, null,
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_CASH", ["value"] = "10000" }));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope(
            "post-broke", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.POST_OPEN_POSITION, new Dictionary<string, string> { ["targetTier"] = "WIND_TECH_1" }));
        var brokeRes = await orch.StepTickAsync();
        Assert.Contains(brokeRes.EmittedEvents, static e => e.EventType == "PLANT_CREW_HIRE_REJECTED");
        Assert.Empty(brokeRes.WorldState.WorkEmergency.SafeOpenPositionPostings);

        // Restore funds and post Tech I ($15k escrow) + Tech III ($42k escrow) in parallel.
        orch.EnqueueCommand(new CommandEnvelope(
            "set-cash", 2, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, null,
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_CASH", ["value"] = startCash.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) }));
        await orch.StepTickAsync();

        double beforePostCash = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        orch.EnqueueCommand(new CommandEnvelope(
            "post-t1", 3, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.POST_OPEN_POSITION, new Dictionary<string, string> { ["targetTier"] = "WIND_TECH_1" }));
        orch.EnqueueCommand(new CommandEnvelope(
            "post-t3", 3, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.POST_OPEN_POSITION, new Dictionary<string, string> { ["targetTier"] = "WIND_TECH_3" }));
        var postedRes = await orch.StepTickAsync();
        var postings = postedRes.WorldState.WorkEmergency.SafeOpenPositionPostings;
        Assert.Equal(2, postings.Count);
        Assert.Equal("PLT-02", postings[0].ReservedUnitCode);
        Assert.Equal("PLT-03", postings[1].ReservedUnitCode);
        Assert.Contains(postedRes.EmittedEvents, static e => e.EventType == "CREW_POSITION_POSTED" && e.AlarmCode == "CREW-107");

        // Lead time bounds (Texas has no training center yet).
        double t1Days = (postings[0].ArrivalTick - postings[0].PostedTick) / 1440.0;
        double t3Days = (postings[1].ArrivalTick - postings[1].PostedTick) / 1440.0;
        Assert.InRange(t1Days, 3.0, 5.01);
        Assert.InRange(t3Days, 18.0, 22.01);

        // Next tick settles $57k escrow debit into PlantBessGridEngine.
        var afterEscrow = await orch.StepTickAsync();
        Assert.True(beforePostCash - afterEscrow.WorldState.PlantBessGrid.CashBalanceUsd > 56_000.0);

        // Cancel Tech III posting -> 80% ($33.6k) refunded, slot PLT-03 freed.
        var t3Posting = postings[1];
        orch.EnqueueCommand(new CommandEnvelope(
            "cancel-t3", afterEscrow.WorldState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, t3Posting.PostingId,
            CommandType.CANCEL_OPEN_POSITION, new Dictionary<string, string> { ["postingId"] = t3Posting.PostingId }));
        var cancelRes = await orch.StepTickAsync();
        Assert.Single(cancelRes.WorldState.WorkEmergency.SafeOpenPositionPostings);
        var cancelEv = Assert.Single(cancelRes.EmittedEvents, static e => e.EventType == "CREW_POSITION_CANCELLED" && e.AlarmCode == "CREW-108");
        Assert.Equal("33600", cancelEv.Metadata!["refundUsd"]);

        // Fast-forward to Tech I arrival tick via direct state patch or step to arrival -> $0 extra onboarding charge.
        long ticksRemaining = postings[0].ArrivalTick - cancelRes.WorldState.Tick;
        var arrivals = new List<EventEnvelope>();
        for (int s = 0; s < ticksRemaining + 2; s++)
        {
            var r = await orch.StepTickAsync();
            arrivals.AddRange(r.EmittedEvents.Where(static e => e.EventType == "PLANT_CREW_HIRED"));
            if (arrivals.Count > 0) break;
        }
        var hiredEv = Assert.Single(arrivals);
        Assert.Equal("CREW-101", hiredEv.AlarmCode);
        Assert.Equal("0", hiredEv.Metadata!["costUsd"]);
        Assert.Contains(orch.CurrentState.WorkEmergency.CrewRoster!, static c => c.EffectiveUnitCode == "PLT-02" && c.ExperienceTier == CrewExperienceTier.WIND_TECH_1);
    }

    [Fact]
    public async Task UniversalPayroll_AndExt04Contractor_DispatchAndPricing()
    {
        var (orch, _) = CreateOrchestrator("texas-high-plains");
        var analytics = new CrewAnalyticsStore();

        var step = await orch.StepTickAsync();
        analytics.RecordTick(1, 360, 60, step.WorldState.WorkEmergency, step.EmittedEvents);
        var alphaSpend = analytics.GetCrewPerformanceSummary("plant-crew-alpha", 1).Spend;
        Assert.Equal(65.0, alphaSpend.ShiftPayrollUsd, 1);

        // Dispatch EXT-04 on a pw-nacelle-inspection job (base $1,125 -> 2.25x = $2,531.25 * 1.15 NORMAL = $2,910.94).
        orch.EnqueueCommand(new CommandEnvelope(
            "ext04-job", step.WorldState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-nacelle-inspection",
                ["dispatchPriority"] = "NORMAL",
                ["requestedCrewId"] = CrewExperiencePolicy.ContractWindTechCrewId
            }));
        var res = await orch.StepTickAsync();
        var wo = Assert.Single(res.WorldState.WorkEmergency.WorkOrders!);
        Assert.True(wo.IsContractWindTechDispatch);
        Assert.Equal(DispatchResourceType.EXTERNAL_CONTRACTOR, wo.ResourceType);
        Assert.Equal(CrewExperiencePolicy.ContractWindTechCrewId, wo.RequestedCrewId);
        double expectedCost = Math.Round(CrewExperiencePolicy.ComputeContractWindTechJobCostUsd(1125.0, 1.0) * DispatchPricingPolicy.NormalCostMultiplier, 2);
        Assert.Equal(expectedCost, wo.EstimatedCostUsd, 2);

        // Verify Auto-Assign NEVER selects EXT-04 (stays strictly PLANT_WORKFORCE).
        orch.EnqueueCommand(new CommandEnvelope(
            "auto-job", res.WorldState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-002",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-grounds-facility-check",
                ["dispatchPriority"] = "EMERGENCY"
            }));
        var autoRes = await orch.StepTickAsync();
        var autoWo = Assert.Single(autoRes.WorldState.WorkEmergency.WorkOrders!, static w => w.TargetEntityId == "TUR-002");
        Assert.False(autoWo.IsContractWindTechDispatch);
        Assert.Equal(DispatchResourceType.PLANT_WORKFORCE, autoWo.ResourceType);
        Assert.Equal("plant-crew-alpha", autoWo.AssignedCrewId);
    }

    [Fact]
    public async Task Ext04Lockout_RejectsDisallowedTemplates_AndAutoRoutesAllowedPwJobsUnderContractor()
    {
        var (orch, _) = CreateOrchestrator("texas-high-plains");

        // 1. Disallowed templates with explicit EXT-04 must reject with WO-202 and create ZERO work orders.
        string[] blocked =
        [
            "ec-major-drivetrain-overhaul",
            "pw-security-sentry",
            "pw-nws-weather-forecast-briefing",
            "pw-emergency-safety-inspection",
            "pw-gearbox-bearing-overhaul",
            "pw-site-security-sweep"
        ];
        foreach (string tpl in blocked)
        {
            string target = tpl is "pw-nws-weather-forecast-briefing" or "pw-site-security-sweep" ? "SITE-WIDE" : "TUR-001";
            orch.EnqueueCommand(new CommandEnvelope(
                $"blk-{tpl}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, target,
                CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
                {
                    ["templateId"] = tpl,
                    ["dispatchPriority"] = "NORMAL",
                    ["requestedCrewId"] = CrewExperiencePolicy.ContractWindTechCrewId,
                    ["responderGroup"] = nameof(DispatchResponderGroup.EXTERNAL_CONTRACTOR)
                }));
            var r = await orch.StepTickAsync();
            Assert.Contains(r.EmittedEvents, static e => e.EventType == "WORK_ORDER_REJECTED" && e.AlarmCode == "WO-202");
            Assert.Empty(r.WorldState.WorkEmergency.WorkOrders ?? []);
        }

        // 2. pw-nacelle-inspection under EXTERNAL_CONTRACTOR with NO requestedCrewId auto-routes to EXT-04 at 2.25x pricing.
        orch.EnqueueCommand(new CommandEnvelope(
            "ext04-autoroute", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-nacelle-inspection",
                ["dispatchPriority"] = "NORMAL",
                ["responderGroup"] = nameof(DispatchResponderGroup.EXTERNAL_CONTRACTOR)
            }));
        var okRes = await orch.StepTickAsync();
        var wo = Assert.Single(okRes.WorldState.WorkEmergency.WorkOrders!);
        Assert.True(wo.IsContractWindTechDispatch);
        Assert.Equal(DispatchResourceType.EXTERNAL_CONTRACTOR, wo.ResourceType);
        Assert.Equal(CrewExperiencePolicy.ContractWindTechCrewId, wo.RequestedCrewId);
        double expectedCost = Math.Round(CrewExperiencePolicy.ComputeContractWindTechJobCostUsd(1125.0, 1.0) * DispatchPricingPolicy.NormalCostMultiplier, 2);
        Assert.Equal(expectedCost, wo.EstimatedCostUsd, 2);
    }

    [Fact]
    public async Task PostOpenPosition_RaisesCrew107Immediately_AndDeduplicatesOnNextTick()
    {
        var (orch, bundle) = CreateOrchestrator("texas-high-plains");
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, mapId: bundle.Map.MapId);

        var submitRes = session.SubmitCommand(new CommandEnvelope(
            "imm-post-1",
            session.CurrentSnapshot.Tick,
            CommandIssuer.PLAYER_OPERATOR,
            EngineId.WORK_FLEET_EMERGENCY,
            null,
            CommandType.POST_OPEN_POSITION,
            new Dictionary<string, string> { ["targetTier"] = nameof(CrewExperienceTier.WIND_TECH_2) }));
        Assert.True(submitRes.IsValid);

        // Immediately visible at t = 0 ms BEFORE stepping any tick!
        var immAlarm = Assert.Single(session.CurrentSnapshot.ActiveMessages, static a => a.AlarmCode == "CREW-107");
        Assert.Equal("PLT-02", immAlarm.TargetEntityId);
        Assert.Contains("10-14 days", MessageCatalog.Default.FormatSummary(immAlarm), StringComparison.Ordinal);

        // After 1 simulation tick, still EXACTLY ONE CREW-107 message with exact rolled arrival days.
        var afterTick = await session.StepOnceAsync();
        var postAlarm = Assert.Single(afterTick.ActiveMessages, static a => a.AlarmCode == "CREW-107");
        Assert.Equal("PLT-02", postAlarm.TargetEntityId);
        string postSummary = MessageCatalog.Default.FormatSummary(postAlarm);
        Assert.DoesNotContain("10-14 days", postSummary, StringComparison.Ordinal);
        Assert.Contains("Escrow:", postSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreexistingCrewHistory_UsesRealWorkloadModel_MatchesRoleAnd7DayLoad_AndRoundTripsSaveLoad()
    {
        // 1. California: PLT-01 (Sr. Tech, 40% stamina, 78% burnout) vs PLT-02 (Tech II, 75% stamina, 35% burnout).
        var (caOrch1, caBundle) = CreateOrchestrator("california-coastal-basin", seed: 110777UL);
        await using var caSession1 = new SimulationSessionHost(caBundle.Map.DisplayName, caOrch1, mapId: caBundle.Map.MapId);
        var plt1 = caSession1.GetCrewPerformanceSummary("plant-crew-alpha");
        var plt2 = caSession1.GetCrewPerformanceSummary("plant-crew-2");

        Assert.True(plt1.CompletedJobsCount >= 20, $"Expected Sr. Tech >= 20 completed jobs, got {plt1.CompletedJobsCount}.");
        Assert.True(plt1.EmergencyResponseCount >= 3, $"Expected Sr. Tech >= 3 emergency responses, got {plt1.EmergencyResponseCount}.");
        Assert.True(plt1.TotalFieldMinutes >= 2400, $"Expected Sr. Tech >= 40 field hours, got {plt1.TotalFieldMinutes / 60.0:F1}h.");
        Assert.True(plt1.Rolling7DayLoadPct >= 45.0, $"Expected Sr. Tech 7-day load >= 45%, got {plt1.Rolling7DayLoadPct:F1}%.");
        Assert.Contains(plt1.Daily7DayLoadPct.Take(6), static p => p > 0.0);
        Assert.Equal(plt1.JobHistory.Count(static h => h.Outcome == CrewJobOutcome.COMPLETED), plt1.CompletedJobsCount);
        Assert.Equal(plt1.JobHistory.Sum(static h => h.DurationMinutes), plt1.TotalFieldMinutes);
        Assert.True(plt1.Spend.ShiftPayrollUsd > 0.0);
        Assert.True(plt1.Spend.WorkOrderSpendUsd > 0.0);

        Assert.True(plt2.CompletedJobsCount >= 8, $"Expected Tech II PLT-02 >= 8 completed jobs, got {plt2.CompletedJobsCount}.");
        Assert.True(plt2.Rolling7DayLoadPct > 10.0 && plt2.Rolling7DayLoadPct < plt1.Rolling7DayLoadPct,
            $"Expected PLT-02 load between 10% and PLT-01 ({plt1.Rolling7DayLoadPct:F1}%), got {plt2.Rolling7DayLoadPct:F1}%.");
        Assert.True(plt1.CompletedJobsCount > plt2.CompletedJobsCount);
        Assert.True(plt1.TotalFieldMinutes > plt2.TotalFieldMinutes);

        // 2. Determinism check: identical seed produces identical history & 7-day load bars.
        var (caOrch2, _) = CreateOrchestrator("california-coastal-basin", seed: 110777UL);
        await using var caSession2 = new SimulationSessionHost(caBundle.Map.DisplayName, caOrch2, mapId: caBundle.Map.MapId);
        var plt1Copy = caSession2.GetCrewPerformanceSummary("plant-crew-alpha");
        Assert.Equal(plt1.Daily7DayLoadPct, plt1Copy.Daily7DayLoadPct);
        Assert.Equal(plt1.JobHistory.Select(static h => h.WorkOrderId), plt1Copy.JobHistory.Select(static h => h.WorkOrderId));
        Assert.Equal(plt1.Spend.WorkOrderSpendUsd, plt1Copy.Spend.WorkOrderSpendUsd);

        // 3. Save/load round-trip preserves pre-start DayNumber <= 0 utilization buckets & JobHistory.
        var saveDoc = caSession1.BuildSaveDocument("slot-prestart");
        Assert.NotNull(saveDoc.SessionBuffers?.CrewDailyUtilization);
        Assert.Contains(saveDoc.SessionBuffers!.CrewDailyUtilization!, static d => d.DayNumber <= 0);

        var (caOrchRestored, _) = CreateOrchestrator("california-coastal-basin", seed: 110777UL);
        await using var caRestored = new SimulationSessionHost(
            caBundle.Map.DisplayName,
            caOrchRestored,
            mapId: caBundle.Map.MapId,
            restoredBuffers: saveDoc.SessionBuffers);
        var restoredPlt1 = caRestored.GetCrewPerformanceSummary("plant-crew-alpha");
        Assert.Equal(plt1.Rolling7DayLoadPct, restoredPlt1.Rolling7DayLoadPct);
        Assert.Equal(plt1.Daily7DayLoadPct, restoredPlt1.Daily7DayLoadPct);
        Assert.Equal(plt1.CompletedJobsCount, restoredPlt1.CompletedJobsCount);

        // 4. Texas (Tech II, 100% stamina, 0% burnout): modest career and light 7-day load.
        var (txOrch, txBundle) = CreateOrchestrator("texas-high-plains", seed: 110778UL);
        await using var txSession = new SimulationSessionHost(txBundle.Map.DisplayName, txOrch, mapId: txBundle.Map.MapId);
        var txPlt1 = txSession.GetCrewPerformanceSummary("plant-crew-alpha");
        Assert.True(txPlt1.CompletedJobsCount >= 6);
        Assert.True(txPlt1.Rolling7DayLoadPct < 45.0, $"Expected rested Texas PLT-01 load < 45%, got {txPlt1.Rolling7DayLoadPct:F1}%.");

        // 5. Nevada (0 plant crews): 0% load and empty history.
        var (nvOrch, nvBundle) = CreateOrchestrator("nevada-mojave-desert", seed: 110779UL);
        await using var nvSession = new SimulationSessionHost(nvBundle.Map.DisplayName, nvOrch, mapId: nvBundle.Map.MapId);
        Assert.Equal(0.0, nvSession.GetPlantCrewLoadSummary().Rolling7DayLoadPct);
    }

    [Fact]
    public void UnifiedWorkQualityRisk_ModulatesByGradeXpStaminaBurnoutUrgencyAndUpgrades()
    {
        var weather = new WeatherSiteState("0.1.0", 0, 8.0, 10.0, 225.0, 1.225, 20.0, 0.0, true, 1.0, new Dictionary<string, TurbineWindSample>());
        var complexTemplate = DispatchCatalog.FindTemplate("pw-yaw-brake-service")!;
        var safetyTemplate = DispatchCatalog.FindTemplate("pw-emergency-safety-inspection")!;

        var woNormal = new WorkOrderRecord("WO-1", "TUR-001", WorkOrderSubsystem.YAW_TOWER_NACELLE, WorkOrderType.CORRECTIVE, WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.IN_PROGRESS, true, 60, 1000.0, DispatchResourceType.PLANT_WORKFORCE, DispatchPriority.NORMAL, TemplateId: "pw-yaw-brake-service", JobActionType: DispatchJobActionType.SERV);
        var woEmergency = woNormal with { Priority = DispatchPriority.EMERGENCY };
        var woSafety = woNormal with { TemplateId = "pw-emergency-safety-inspection", WorkType = WorkOrderType.EMERGENCY_SAFETY_INSPECTION };

        var freshTech1 = new CrewUnitState("c1", "Tech 1", DispatchResourceType.PLANT_WORKFORCE, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, "BAY", 10, false, 24.0, CrewOperationalStatus.WORKING, 95.0, ExperienceTier: CrewExperienceTier.WIND_TECH_1);
        var tiredTech1 = freshTech1 with { FatiguePct = 15.0 };
        var srTech15 = freshTech1 with { ExperienceTier = CrewExperienceTier.WIND_TECH_4, FatiguePct = 15.0 };
        var ext04 = freshTech1 with { CrewId = CrewExperiencePolicy.ContractWindTechCrewId, ResourceType = DispatchResourceType.EXTERNAL_CONTRACTOR, ExperienceTier = CrewExperienceTier.WIND_TECH_3 };

        var noUpg = WorkFleetEmergencyEngine.WorkforceUpgradeModifiers.Default;
        var withUpg = noUpg with { HasTrainingCenter = true, HasChiefEngineer = true, HasHydraulicTorque = true };

        var freshRisk = WorkFleetEmergencyEngine.EvaluateWorkQualityRisk(woNormal, complexTemplate, freshTech1, 0, 0, weather, noUpg);
        var xpRisk = WorkFleetEmergencyEngine.EvaluateWorkQualityRisk(woNormal, complexTemplate, freshTech1, 140, 0, weather, noUpg);
        var tiredBurnedRisk = WorkFleetEmergencyEngine.EvaluateWorkQualityRisk(woEmergency, complexTemplate, tiredTech1, 0, 80, weather, noUpg);
        var upgRisk = WorkFleetEmergencyEngine.EvaluateWorkQualityRisk(woNormal, complexTemplate, freshTech1, 0, 0, weather, withUpg);
        var srRiskAt15 = WorkFleetEmergencyEngine.EvaluateWorkQualityRisk(woNormal, complexTemplate, srTech15, 0, 0, weather, noUpg);
        var ext04Risk = WorkFleetEmergencyEngine.EvaluateWorkQualityRisk(woNormal, complexTemplate, ext04, 0, 0, weather, noUpg);
        var safetyRisk = WorkFleetEmergencyEngine.EvaluateWorkQualityRisk(woSafety, safetyTemplate, tiredTech1, 0, 95, weather, noUpg);

        Assert.True(xpRisk.CombinedRiskProb < freshRisk.CombinedRiskProb);
        Assert.True(upgRisk.CombinedRiskProb < freshRisk.CombinedRiskProb);
        Assert.True(freshRisk.CombinedRiskProb < tiredBurnedRisk.CombinedRiskProb);
        Assert.Equal(0.0, srRiskAt15.CombinedRiskProb); // Sr. Tech danger zone <= 10%
        Assert.Equal(0.0, ext04Risk.CombinedRiskProb);  // EXT-04 Tier III has 0% skill gap
        Assert.Equal(0.0, safetyRisk.CombinedRiskProb); // Safety inspections always 0%
    }

    [Fact]
    public void ContinuousResignationCurve_SmoothAboveStrain35_AndZeroWhenRestedOrResting()
    {
        Assert.Equal(0.0, WorkFleetEmergencyEngine.ComputeDailyResignationProbability(0.0, 100.0));
        Assert.Equal(0.0, WorkFleetEmergencyEngine.ComputeDailyResignationProbability(30.0, 80.0));
        double p45 = WorkFleetEmergencyEngine.ComputeDailyResignationProbability(45.0, 100.0);
        double p60 = WorkFleetEmergencyEngine.ComputeDailyResignationProbability(60.0, 100.0);
        double p75 = WorkFleetEmergencyEngine.ComputeDailyResignationProbability(75.0, 100.0);
        double p85 = WorkFleetEmergencyEngine.ComputeDailyResignationProbability(85.0, 100.0);
        double p100 = WorkFleetEmergencyEngine.ComputeDailyResignationProbability(100.0, 100.0);
        Assert.True(p45 > 0.0 && p45 < p60 && p60 < p75 && p75 < p85 && p85 < p100);
        Assert.True(p100 <= 0.75);
        // Low stamina amplifies strain vs rested crew at same burnout.
        Assert.True(WorkFleetEmergencyEngine.ComputeDailyResignationProbability(50.0, 15.0)
            > WorkFleetEmergencyEngine.ComputeDailyResignationProbability(50.0, 100.0));
    }

    [Fact]
    public void SaveGameMigrator_BackfillsExt04_Payroll_AndOpenPostings()
    {
        var bundle = MapPresetLoader.LoadMap(MapPresetLoader.LocateDataDirectory(), "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var legacyRoster = world.WorkEmergency.CrewRoster!
            .Where(static c => !CrewExperiencePolicy.IsContractWindTech(c.CrewId))
            .Select(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? c with { HourlyPayrollUsd = 0.0 }
                : c)
            .ToList();
        var legacyWorld = world with
        {
            WorkEmergency = world.WorkEmergency with { CrewRoster = legacyRoster, OpenPositionPostings = null }
        };
        var doc = new SaveGameDocument(
            SchemaVersion: "0.6.0",
            SaveId: "slot-1",
            MapId: "texas-high-plains",
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 110UL,
            CurrentTick: 1,
            State: legacyWorld,
            HistorianSummary: new SaveHistorianSummary(0, 0));
        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        Assert.Equal(SaveGameMigrator.CurrentSchemaVersion, migrated.SchemaVersion);
        Assert.Contains(migrated.State.WorkEmergency.CrewRoster!, static c => CrewExperiencePolicy.IsContractWindTech(c.CrewId));
        var migratedPlant = Assert.Single(migrated.State.WorkEmergency.CrewRoster!, static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        Assert.Equal(65.0, migratedPlant.HourlyPayrollUsd, 2);
        Assert.NotNull(migrated.State.WorkEmergency.OpenPositionPostings);
        Assert.NotNull(migrated.State.SafeDomainInternal.SafeWorkEmergency.CrewExperience);

        // Also verify legacy BL-110 wage ($145/hr) rescales cleanly to BL-108 ($65/hr).
        var preRebalanceRoster = world.WorkEmergency.CrewRoster!
            .Select(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? c with { HourlyPayrollUsd = 145.0 }
                : c)
            .ToList();
        var preRebalanceDoc = doc with
        {
            State = world with
            {
                WorkEmergency = world.WorkEmergency with { CrewRoster = preRebalanceRoster }
            }
        };
        var rescaled = SaveGameMigrator.MigrateToCurrent(preRebalanceDoc);
        var rescaledPlant = Assert.Single(rescaled.State.WorkEmergency.CrewRoster!, static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        Assert.Equal(65.0, rescaledPlant.HourlyPayrollUsd, 2);
    }

    [Fact]
    public void CrewExperiencePolicy_ReadinessBandsAndXpDecay_WorkAccurately()
    {
        Assert.Equal(CrewReadinessStage.DEVELOPING, CrewExperiencePolicy.ComputeReadinessStage(CrewExperienceTier.WIND_TECH_1, 0));
        Assert.Equal(CrewReadinessStage.PROFICIENT, CrewExperiencePolicy.ComputeReadinessStage(CrewExperienceTier.WIND_TECH_1, 60));
        Assert.Equal(CrewReadinessStage.NEAR_PROMOTION, CrewExperiencePolicy.ComputeReadinessStage(CrewExperienceTier.WIND_TECH_1, 120));
        Assert.Equal(CrewReadinessStage.MASTERED, CrewExperiencePolicy.ComputeReadinessStage(CrewExperienceTier.WIND_TECH_4, 0));
        Assert.Equal(1.0, CrewExperiencePolicy.ComputeOverqualifiedXpMultiplier(CrewExperienceTier.WIND_TECH_1, TaskComplexityTier.ROUTINE));
        Assert.Equal(0.50, CrewExperiencePolicy.ComputeOverqualifiedXpMultiplier(CrewExperienceTier.WIND_TECH_2, TaskComplexityTier.ROUTINE));
        Assert.Equal(0.20, CrewExperiencePolicy.ComputeOverqualifiedXpMultiplier(CrewExperienceTier.WIND_TECH_3, TaskComplexityTier.ROUTINE));
    }

    [Fact]
    public async Task CrewXp_InstantPromotion_Crew106_WageStepUp_AndTrainingCenterLeadTimeBonus()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);

        // Start PLT-01 as WIND_TECH_1 at 142 XP (8 XP short of 150) with BAY_TECH_TRAINING_CENTER installed (+20% XP, -15% lead time).
        var tech1Roster = baseWorld.WorkEmergency.CrewRoster!
            .Select(c => c.CrewId == "plant-crew-alpha"
                ? c with
                {
                    ExperienceTier = CrewExperienceTier.WIND_TECH_1,
                    HourlyPayrollUsd = 45.0,
                    ReadinessStage = CrewReadinessStage.NEAR_PROMOTION,
                    FatiguePct = 100.0
                }
                : c)
            .ToList();

        var startWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                InstalledPlantUpgrades = baseWorld.PlantBessGrid.SafeInstalledPlantUpgrades
                    .Append(CrewExperiencePolicy.TrainingCenterUpgradeId)
                    .ToList()
            },
            WorkEmergency = baseWorld.WorkEmergency with { CrewRoster = tech1Roster },
            DomainInternal = baseWorld.SafeDomainInternal with
            {
                WorkEmergency = baseWorld.SafeDomainInternal.SafeWorkEmergency with
                {
                    CrewExperience = new Dictionary<string, CrewExperienceInternalState>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["plant-crew-alpha"] = new CrewExperienceInternalState(142.0, 5)
                    }
                }
            }
        };

        await using var orch = new SimulationOrchestrator(
            110555UL, 1, startWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.MarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        // Verify Training Center -15% lead time on WIND_TECH_1 (3-5d * 0.85 = 2.55-4.25d).
        orch.EnqueueCommand(new CommandEnvelope(
            "trn-post-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.POST_OPEN_POSITION, new Dictionary<string, string> { ["targetTier"] = "WIND_TECH_1" }));
        var postRes = await orch.StepTickAsync();
        var posting = Assert.Single(postRes.WorldState.WorkEmergency.SafeOpenPositionPostings);
        double leadDays = (posting.ArrivalTick - posting.PostedTick) / 1440.0;
        Assert.InRange(leadDays, 2.5, 4.26);

        // Dispatch a ROUTINE grounds check at EMERGENCY priority so plant-crew-alpha is assigned immediately
        // (10 XP * 1.20x Training Center = +12 XP -> 142 + 12 = 154 >= 150 -> instant promotion!).
        orch.EnqueueCommand(new CommandEnvelope(
            "promo-wo-1", postRes.WorldState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-grounds-facility-check",
                ["dispatchPriority"] = "EMERGENCY",
                ["requestedCrewId"] = "plant-crew-alpha"
            }));
        await orch.StepTickAsync();

        // Force fast completion using debug override so promotion triggers deterministically.
        orch.EnqueueCommand(new CommandEnvelope(
            "dbg-done", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.DEBUG_WORKFORCE_OVERRIDE, new Dictionary<string, string> { ["action"] = "COMPLETE_ALL_WORK_ORDERS" }));
        var promoEvents = new List<EventEnvelope>();
        for (int i = 0; i < 6; i++)
        {
            var step = await orch.StepTickAsync();
            promoEvents.AddRange(step.EmittedEvents.Where(static e => e.EventType == "CREW_PROMOTED"));
            if (promoEvents.Count > 0) break;
        }

        var promoEv = Assert.Single(promoEvents);
        Assert.Equal("CREW-106", promoEv.AlarmCode);
        var promotedCrew = Assert.Single(orch.CurrentState.WorkEmergency.CrewRoster!, static c => c.CrewId == "plant-crew-alpha");
        Assert.Equal(CrewExperienceTier.WIND_TECH_2, promotedCrew.ExperienceTier);
        Assert.Equal(65.0, promotedCrew.HourlyPayrollUsd, 2);
        Assert.Equal(CrewReadinessStage.DEVELOPING, promotedCrew.ReadinessStage);
        var xpAfter = orch.CurrentState.SafeDomainInternal.SafeWorkEmergency.GetCrewExperience("plant-crew-alpha");
        Assert.Equal(4.0, xpAfter.ExperienceXp, 2);
    }

    [Fact]
    public async Task BotchedComplexJobs_YawBrakeDragAndLatentDefect_AwardZeroXp()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);

        // 1. Direct bus verification: INTERNAL_YAW_BRAKE_BOTCH + WORK_ORDER_COMPLETED(pw-yaw-brake-service) leaves drag active.
        var turbineEngine = new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false);
        var yawBotchEv = TestEventFactory.Create(
            "int-yaw-botch-test", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            "INTERNAL_YAW_BRAKE_BOTCH", AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null,
            "Yaw brake botch.", new Dictionary<string, string> { ["workOrderId"] = "WO-YAW-1", ["templateId"] = "pw-yaw-brake-service" });
        var yawDoneEv = TestEventFactory.Create(
            "wo-done-yaw-test", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            "WORK_ORDER_COMPLETED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WO-200",
            "Yaw brake done.", new Dictionary<string, string>
            {
                ["workOrderId"] = "WO-YAW-1",
                ["templateId"] = "pw-yaw-brake-service",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE)
            });
        var turbOut = await turbineEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, baseWorld, [], [yawBotchEv, yawDoneEv], new WindPark.Core.Rng.DeterministicRng(1UL, "t", 1)),
            CancellationToken.None);
        var afterTurb = turbOut.StatePatch!(baseWorld);
        var tur1 = afterTurb.TurbineFleet.Turbines.Single(static t => t.TurbineId == "TUR-001");
        Assert.True(tur1.YawBrakeDragActive);
        Assert.Equal(2.5, afterTurb.SafeDomainInternal.GetTurbine("TUR-001").YawBrakeDragMultiplier, 2);

        // 2. Direct bus verification: INTERNAL_SKILL_LATENT_DEFECT registers ActiveHiddenRootCause in ChaosEngine.
        var chaosEngine = new ChaosEngine(events: bundle.Events.Values.ToList(), wrenches: bundle.Wrenches.Values.ToList(), map: bundle.Map);
        var defectEv = TestEventFactory.Create(
            "int-skill-def-test", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-002",
            "INTERNAL_SKILL_LATENT_DEFECT", AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null,
            "Latent defect.", new Dictionary<string, string>
            {
                ["workOrderId"] = "WO-TORQ-1",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["defectType"] = "IMPROPER_TORQUE_ALIGNMENT"
            });
        var chaosOut = await chaosEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, baseWorld, [], [defectEv], new WindPark.Core.Rng.DeterministicRng(2UL, "c", 1)),
            CancellationToken.None);
        var afterChaos = chaosOut.StatePatch!(baseWorld);
        Assert.Contains(afterChaos.ChaosInternal.ActiveHiddenRootCauses ?? Array.Empty<ActiveHiddenRootCause>(), static r =>
            r.TargetEntityId == "TUR-002"
            && r.RuleId == "botched-bolt-torque-fatigue"
            && r.InstanceId.StartsWith("latent-defect:IMPROPER_TORQUE_ALIGNMENT:", StringComparison.OrdinalIgnoreCase));

        // 3. End-to-end zero-XP check on botched pw-yaw-brake-service by fatigued WIND_TECH_1 crew across deterministic seeds.
        bool observedBotchZeroXp = false;
        for (ulong seed = 10UL; seed < 80UL && !observedBotchZeroXp; seed++)
        {
            var r = baseWorld.WorkEmergency.CrewRoster!
                .Select(c => c.CrewId == "plant-crew-alpha"
                    ? c with { ExperienceTier = CrewExperienceTier.WIND_TECH_1, FatiguePct = 10.0, HourlyPayrollUsd = 105.0 }
                    : c)
                .ToList();
            var w = baseWorld with
            {
                WorkEmergency = baseWorld.WorkEmergency with { CrewRoster = r },
                TurbineFleet = baseWorld.TurbineFleet with
                {
                    Turbines = baseWorld.TurbineFleet.Turbines
                        .Select(t => t.TurbineId == "TUR-001"
                            ? t with { OperationalState = TurbineOperationalState.LOTO_MAINTENANCE, LockoutReasons = TurbineLockoutReason.OperatorParked | TurbineLockoutReason.Loto, BreakerClosed = false }
                            : t)
                        .ToList()
                },
                DomainInternal = baseWorld.SafeDomainInternal with
                {
                    WorkEmergency = baseWorld.SafeDomainInternal.SafeWorkEmergency with
                    {
                        CrewExperience = new Dictionary<string, CrewExperienceInternalState>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["plant-crew-alpha"] = CrewExperienceInternalState.Default
                        }
                    }
                }
            };
            await using var orch = new SimulationOrchestrator(
                seed, 1, w,
                [
                    new WeatherSiteEngine(enableDynamicRainFronts: false),
                    new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
                    new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                    new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.MarketProfile, mapMaxPads: bundle.Map.MaxPads)
                ],
                enforceWallClockWatchdog: false);
            orch.EnqueueCommand(new CommandEnvelope(
                "yb-wo", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
                CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
                {
                    ["templateId"] = "pw-yaw-brake-service",
                    ["dispatchPriority"] = "EMERGENCY",
                    ["requestedCrewId"] = "plant-crew-alpha"
                }));
            await orch.StepTickAsync();
            orch.EnqueueCommand(new CommandEnvelope(
                "yb-done", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.WORK_FLEET_EMERGENCY, null,
                CommandType.DEBUG_WORKFORCE_OVERRIDE, new Dictionary<string, string> { ["action"] = "COMPLETE_ALL_WORK_ORDERS" }));
            for (int step = 0; step < 5; step++)
            {
                var res = await orch.StepTickAsync();
                if (res.EmittedEvents.Any(static e => e.EventType == "INTERNAL_YAW_BRAKE_BOTCH"))
                {
                    var xp = orch.CurrentState.SafeDomainInternal.SafeWorkEmergency.GetCrewExperience("plant-crew-alpha");
                    Assert.Equal(0.0, xp.ExperienceXp, 2);
                    // Wait 1 more tick for upstream TurbineSubsystemsEngine to process the event.
                    await orch.StepTickAsync();
                    var tur = orch.CurrentState.TurbineFleet.Turbines.Single(static t => t.TurbineId == "TUR-001");
                    Assert.True(tur.YawBrakeDragActive);
                    Assert.Equal(2.5, orch.CurrentState.SafeDomainInternal.GetTurbine("TUR-001").YawBrakeDragMultiplier, 2);
                    observedBotchZeroXp = true;
                    break;
                }
            }
        }
        Assert.True(observedBotchZeroXp, "Expected at least one deterministic seed to trigger a botched pw-yaw-brake-service with 0 XP and caliper drag.");
    }
}
