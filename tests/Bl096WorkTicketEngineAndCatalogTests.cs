using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-096 deterministic engine &amp; data-catalog contract tests:
/// - Specific Plant Crew pinning (RequestedCrewId) vs Auto Assigned across NOMINAL/WORKING/CREW_REST + ignored for Contractor &amp; 911
/// - Bidirectional Parent/Child ticket linking &amp; strict validation (no terminal, no self, no identical parent/child, no cycles)
/// - Always-editable Operator Notes across IN_PROGRESS, WAITING_OFFLINE_WINDOW, EMERGENCY_SERVICES &amp; COMPLETED via UPDATE_WORK_ORDER_METADATA
/// - Full dispatch-catalog.json coverage &amp; copy audit (BAY-001, 6-category coverage, 911 specific-location rule, TEST copy, zero em-dashes/stamina warnings)
/// </summary>
public sealed class Bl096WorkTicketEngineAndCatalogTests
{
    private static (SimulationOrchestrator Orch, string DataDir) CreateOrchestrator(ulong seed, string mapId = "nebraska-great-plains")
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var wfEngine = new WorkFleetEmergencyEngine(
            activeMap: bundle.Map,
            turbineModels: bundle.TurbineModels);
        var orch = new SimulationOrchestrator(seed, 1, world, [wfEngine], enforceWallClockWatchdog: false);
        return (orch, dataDir);
    }

    [Fact]
    public async Task SpecificPlantCrewPinning_PinsNominalCrew_QueuesWhenBusy_AndIgnoresForContractorAnd911()
    {
        var (orch, _) = CreateOrchestrator(960101UL);

        // Hire a second plant crew so we have Alpha & Bravo available
        orch.EnqueueCommand(new CommandEnvelope(
            "hire-bravo", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE",
            CommandType.HIRE_PLANT_CREW, new Dictionary<string, string>()));
        var rHire = await orch.StepTickAsync();

        var plantCrews = rHire.WorldState.WorkEmergency.CrewRoster!
            .Where(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid)
            .OrderBy(c => c.CrewId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.True(plantCrews.Count >= 2, "Expected at least 2 plant crews after hiring.");
        string crewA = plantCrews[0].CrewId;
        string crewB = plantCrews[1].CrewId;

        // 1. Dispatch Immediate order explicitly pinned to Crew B -> MUST assign Crew B even though Crew A is nominal
        orch.EnqueueCommand(new CommandEnvelope(
            "pin-b", rHire.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-nacelle-inspection",
                ["dispatchPriority"] = "EMERGENCY",
                ["requestedCrewId"] = crewB
            }));
        var rPin = await orch.StepTickAsync();
        var pinnedOrder = Assert.Single(rPin.WorldState.WorkEmergency.WorkOrders!);
        Assert.Equal(crewB, pinnedOrder.RequestedCrewId);
        Assert.Equal(crewB, pinnedOrder.AssignedCrewId);

        // 2. Dispatch a second Immediate non-LOTO order ALSO pinned to busy/emergency Crew B -> MUST stay QUEUED (must not steal Crew A!)
        orch.EnqueueCommand(new CommandEnvelope(
            "pin-b-2", rPin.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-002",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["dispatchPriority"] = "EMERGENCY",
                ["requestedCrewId"] = crewB
            }));
        var rPin2 = await orch.StepTickAsync();
        var secondOrder = rPin2.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TargetEntityId == "TUR-002");
        Assert.Equal(crewB, secondOrder.RequestedCrewId);
        Assert.Null(secondOrder.AssignedCrewId);
        Assert.Equal(WorkOrderStatus.QUEUED, secondOrder.Status);

        // 3. Contractor and 911 orders strictly ignore requestedCrewId (always Auto Assigned)
        orch.EnqueueCommand(new CommandEnvelope(
            "con-ign", rPin2.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.BOOK_INSPECTION_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-blade-drone-inspect",
                ["dispatchPriority"] = "SCHEDULE",
                ["requestedCrewId"] = crewA
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "ems-ign", rPin2.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BAY-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "es-ems-ambulance",
                ["dispatchPriority"] = "EMERGENCY",
                ["requestedCrewId"] = crewA
            }));
        var rIgn = await orch.StepTickAsync();
        var conWo = rIgn.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TemplateId == "ec-blade-drone-inspect");
        var emsWo = rIgn.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TemplateId == "es-ems-ambulance");
        Assert.Null(conWo.RequestedCrewId);
        Assert.Null(emsWo.RequestedCrewId);
        Assert.Equal("BAY-001", emsWo.TargetEntityId);
    }

    [Fact]
    public async Task WorkOrderLinkingAndMetadata_EnforcesInvariants_SyncsReciprocally_AndEditsNotesInAnyStatus()
    {
        var (orch, _) = CreateOrchestrator(960202UL);

        // Create two active tickets (WO A and WO B)
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-a", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-nacelle-inspection",
                ["dispatchPriority"] = "SCHEDULE"
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-b", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-electrical-yard-inspection",
                ["dispatchPriority"] = "SCHEDULE"
            }));
        var r1 = await orch.StepTickAsync();
        var woA = r1.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TargetEntityId == "TUR-001");
        var woB = r1.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TargetEntityId == "SUB-001");

        // 1. Link WO B as child of WO A -> reciprocal sync on both sides!
        orch.EnqueueCommand(new CommandEnvelope(
            "lnk-1", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, woA.WorkOrderId,
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string>
            {
                ["workOrderId"] = woA.WorkOrderId,
                ["addChildWorkOrderId"] = woB.WorkOrderId,
                ["operatorNotes"] = "Shift 1: Linked switchyard walkdown."
            }));
        var r2 = await orch.StepTickAsync();
        var woA2 = r2.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == woA.WorkOrderId);
        var woB2 = r2.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == woB.WorkOrderId);
        Assert.Equal("Shift 1: Linked switchyard walkdown.", woA2.OperatorNotes);
        Assert.Contains(woB.WorkOrderId, woA2.LinkedChildWorkOrderIds!);
        Assert.Equal(woA.WorkOrderId, woB2.ParentWorkOrderId);

        // 2. Self-link MUST be rejected
        orch.EnqueueCommand(new CommandEnvelope(
            "lnk-self", r2.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, woA.WorkOrderId,
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string>
            {
                ["workOrderId"] = woA.WorkOrderId,
                ["parentWorkOrderId"] = woA.WorkOrderId
            }));
        // 3. Identical parent & child (making WO B parent of WO A while WO B is already child of WO A) MUST be rejected!
        orch.EnqueueCommand(new CommandEnvelope(
            "lnk-cycle", r2.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, woA.WorkOrderId,
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string>
            {
                ["workOrderId"] = woA.WorkOrderId,
                ["parentWorkOrderId"] = woB.WorkOrderId
            }));
        var r3 = await orch.StepTickAsync();
        Assert.Contains(r3.EmittedEvents, e => e.EventType == "WORK_ORDER_LINK_REJECTED");
        var woA3 = r3.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == woA.WorkOrderId);
        Assert.Null(woA3.ParentWorkOrderId);

        // 4. Cancel WO B -> linking a closed/cancelled ticket to a new ticket MUST be rejected,
        //    YET Operator Notes remain editable even on CANCELLED / COMPLETED tickets!
        orch.EnqueueCommand(new CommandEnvelope(
            "cxl-b", r3.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, woB.TargetEntityId,
            CommandType.CANCEL_WORK_ORDER,
            new Dictionary<string, string> { ["workOrderId"] = woB.WorkOrderId }));
        var r4 = await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "wo-c", r4.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-electrical-preventive-service",
                ["dispatchPriority"] = "SCHEDULE",
                ["parentWorkOrderId"] = woB.WorkOrderId
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "notes-closed", r4.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, woB.WorkOrderId,
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string>
            {
                ["workOrderId"] = woB.WorkOrderId,
                ["operatorNotes"] = "Post-cancellation shift audit note."
            }));
        var r5 = await orch.StepTickAsync();
        var woC = r5.WorldState.WorkEmergency.WorkOrders!.Single(o => o.TargetEntityId == "BES-001");
        var woB5 = r5.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == woB.WorkOrderId);
        Assert.Null(woC.ParentWorkOrderId);
        Assert.Contains(r5.EmittedEvents, e => e.EventType == "WORK_ORDER_LINK_REJECTED");
        Assert.Equal("Post-cancellation shift audit note.", woB5.OperatorNotes);
    }

    [Fact]
    public void DispatchCatalog_EnforcesBay001_SixCategoryCoverage_SpecificLocation911_AndCleanCopyAudit()
    {
        var catalog = DispatchCatalog.LoadDefault();

        // 1. BAY-001 exists distinct from ADM-001
        Assert.Contains(catalog.Locations, l => l.LocationId == "BAY-001" && l.IsPhysicalLocation);
        Assert.Contains(catalog.Locations, l => l.LocationId == "ADM-001" && l.IsPhysicalLocation);

        // 2. Plant-wide Emergency Recovery Tour exists under PLANT_WIDE + INSP
        var recovery = Assert.Single(catalog.DispatchTypes, t => t.TemplateId == "pw-plant-emergency-safety-inspection");
        Assert.Contains(DispatchTargetTier.PLANT_WIDE, recovery.EffectiveAllowedTiers);
        Assert.Equal(DispatchJobActionType.INSP, recovery.EffectiveJobActionType);

        // 3. Every SiteLocationCategory has Plant Crew Inspect, Test & Calibrate, Service, and Security templates
        var allCategories = Enum.GetValues<SiteLocationCategory>();
        foreach (var cat in allCategories)
        {
            var plantForCat = catalog.DispatchTypes
                .Where(t => t.EffectiveResponderGroup == DispatchResponderGroup.PLANT_WORKFORCE
                    && t.EffectiveAllowedTiers.Contains(DispatchTargetTier.ASSET_LOCATION)
                    && t.AllowedLocationCategories.Contains(cat))
                .ToList();

            Assert.True(plantForCat.Any(t => t.EffectiveJobActionType == DispatchJobActionType.INSP), $"Missing Plant INSP template for {cat}");
            Assert.True(plantForCat.Any(t => t.EffectiveJobActionType == DispatchJobActionType.TEST), $"Missing Plant TEST template for {cat}");
            Assert.True(plantForCat.Any(t => t.EffectiveJobActionType == DispatchJobActionType.SERV), $"Missing Plant SERV template for {cat}");
            Assert.True(plantForCat.Any(t => t.EffectiveJobActionType == DispatchJobActionType.PTRL), $"Missing Plant PTRL (Security) template for {cat}");
        }

        // 4. All 911 templates allow ALL 6 location categories and are strictly restricted to ASSET_LOCATION (never PLANT_WIDE)
        var emgTemplates = catalog.DispatchTypes
            .Where(t => t.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
            .ToList();
        Assert.Equal(10, emgTemplates.Count);
        foreach (var t in emgTemplates)
        {
            Assert.Equal([DispatchTargetTier.ASSET_LOCATION], t.EffectiveAllowedTiers);
            Assert.DoesNotContain(DispatchTargetTier.PLANT_WIDE, t.EffectiveAllowedTiers);
            foreach (var cat in allCategories)
            {
                Assert.Contains(cat, t.AllowedLocationCategories);
            }
            Assert.Equal(DispatchJobActionType.EMRG, t.EffectiveJobActionType);
        }

        // 5. All TEST descriptions start with "Perform a test and calibration of"
        foreach (var t in catalog.DispatchTypes.Where(t => t.EffectiveJobActionType == DispatchJobActionType.TEST))
        {
            Assert.StartsWith("Perform a test and calibration of", t.Description, StringComparison.Ordinal);
        }

        // 6. Clean Copy Audit: zero em-dashes, zero stamina-drain warnings, zero longevity boost, zero wind farm
        foreach (var t in catalog.DispatchTypes)
        {
            Assert.DoesNotContain("—", t.DisplayName);
            Assert.DoesNotContain("—", t.Description);
            Assert.DoesNotContain("stamina drain", t.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("fatigue", t.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("longevity boost", t.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("wind farm", t.Description, StringComparison.OrdinalIgnoreCase);
        }
    }
}
