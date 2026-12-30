using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

/// <summary>
/// Engine 4: Work, Fleet, Maintenance &amp; Emergency Engine.
/// Manages the modular dispatch catalog, discrete scalable workforce roster (Plant Workforce,
/// External Contractors, 12 Local Emergency Station Units + Infinite Escalating Remote Mutual Aid),
/// three response tiers (SCHEDULE >= 3d, NORMAL 4-48h, EMERGENCY), crew fatigue &amp; strict cool-down lockouts,
/// emergency reassignment with failed-work penalties, unified Turbine &amp; Electrical Asset LOTO gates,
/// LOTO breach emergencies, and free public emergency services with rolling 30-day municipal false-dispatch fines.
/// </summary>
public sealed partial class WorkFleetEmergencyEngine : ISimulationEngine
{
    public const double RoutineComplianceBaseCostUsd = 450.0;
    public const double EarlyRoutineSurchargeMultiplier = 1.20;
    public const double EmergencySafetyMultiplier = 1.50;
    public const int InjuredCrewRecoveryTicks = 1440; // 1 full game day per injury
    /// <summary>
    /// Crew Stamina / Rest scale: 100% = Fully Rested, 0% = Exhausted.
    /// Plant field crews finishing a job below 10% automatically enter mandatory 24-hour CREW_REST (5x recovery).
    /// External contractors recover at 2.5x standby rate and automatically enter 12-hour CREW_REST (10x recovery)
    /// upon reaching &lt;= 10% stamina at job completion.
    /// </summary>
    public const double AutoCrewRestThresholdPct = 10.0;
    public const double FatigueRecoveryTargetPct = 75.0;    // Legacy FATIGUED save fallback recovery target (>= 75%)
    public const int MandatoryCrewRestMinutes = 1440;       // 24 simulated hours mandatory plant crew rest
    public const int ContractorCrewRestMinutes = 720;       // 12 simulated hours automatic external contractor crew rest
    public const double StandbyFatigueRecoveryPerMin = CrewWorkloadModel.StandbyStaminaRecoveryPerMin;              // 1x: +50% over 5 days on standby (plant crews)
    public const double ContractorStandbyFatigueRecoveryPerMin = StandbyFatigueRecoveryPerMin * 2.5; // 2.5x: +50% over 2 days on standby (contractors)
    public const double CrewRestFatigueRecoveryPerMin = CrewWorkloadModel.CrewRestStaminaRecoveryPerMin;          // 5x: +50% over 24h mandatory plant rest
    public const double ContractorCrewRestFatigueRecoveryPerMin = StandbyFatigueRecoveryPerMin * 10.0; // 10x: +50% over 12h contractor rest
    public const int TwoHourHeadsUpTicks = 120;
    public const int FalseDispatchRollingWindowDays = 30;
    public const double PlantCrewHiringCostUsd = 35_000.0;
    public const double ExtraPlantCrewHourlyPayrollUsd = 145.0;

    private static readonly string[] PlantCrewDesignations =
    [
        "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot",
        "Golf", "Hotel", "India", "Juliet", "Kilo", "Lima",
        "Mike", "November", "Oscar", "Papa", "Quebec", "Romeo",
        "Sierra", "Tango", "Uniform", "Victor", "Whiskey", "X-Ray",
        "Yankee", "Zulu"
    ];

    private readonly DispatchCatalogPreset _catalog;
    private readonly MapPreset? _activeMap;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset>? _turbineModels;

    public string ModuleId => "engine-work-fleet-emergency";
    public EngineId EngineId => EngineId.WORK_FLEET_EMERGENCY;
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
    public int SimulatedLatencyTicks { get; }
    public TimeSpan WatchdogTimeout { get; }

    public WorkFleetEmergencyEngine(
        int simulatedLatencyTicks = 0,
        TimeSpan? watchdogTimeout = null,
        DispatchCatalogPreset? catalog = null,
        MapPreset? activeMap = null,
        IReadOnlyDictionary<string, TurbineModelPreset>? turbineModels = null)
    {
        SimulatedLatencyTicks = simulatedLatencyTicks;
        WatchdogTimeout = watchdogTimeout ?? TimeSpan.FromSeconds(2);
        _catalog = catalog ?? DispatchCatalog.LoadDefault();
        _activeMap = activeMap;
        _turbineModels = turbineModels;
    }

    public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var world = input.ReadOnlyWorld;
        var weather = world.WeatherSite;
        var turbines = world.TurbineFleet.Turbines;
        var electricalAssets = world.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets();
        var prev = world.WorkEmergency;
        var orders = (prev.WorkOrders ?? Array.Empty<WorkOrderRecord>()).ToList();
        var roster = (prev.CrewRoster is { Count: > 0 }
            ? prev.CrewRoster
            : DispatchCatalog.CreateInitialCrewRoster(_catalog)).ToList();
        var falseDispatchDays = (prev.FalseEmergencyDispatchDays ?? Array.Empty<int>()).ToList();
        var oshaViolationDays = (prev.OshaProceduralViolationDays ?? Array.Empty<int>()).ToList();
        var pendingFine = prev.PendingAuthorityFine;
        var pendingCrewResignation = prev.PendingCrewResignation;
        var crewBurnoutMap = CloneCrewBurnoutMap(world);
        var crewExperienceMap = CloneCrewExperienceMap(world);
        var openPostings = prev.SafeOpenPositionPostings.ToList();
        double hiringCostMult = _activeMap?.EconomyProfile.CrewHiringCostMultiplier ?? 1.0;
        double payrollMult = _activeMap?.EconomyProfile.CrewPayrollMultiplier ?? 1.0;
        var commissionedUpgradeIds = new List<string>();
        bool debugForceCompleteAll = false;
        var shipments = prev.SafePartsShipments.ToList();
        var cranes = prev.SafeCraneBookings.ToList();
        var activeConstruction = prev.ActiveConstructionProject;
        var activeSubstationUpgrade = prev.ActiveSubstationUpgrade;
        var activeBessConstruction = prev.ActiveBessConstructionProject;
        var activePlantUpgrades = prev.SafeActivePlantUpgrades.ToList();
        var upgradeMods = ComputeWorkforceUpgradeModifiers(world.PlantBessGrid, weather);
        int mapMaxPads = _activeMap?.MaxPads ?? (int)ExpansionPricingPolicy.BaselineMaxPads;
        int effectiveMaxPlantCrews = ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(
            world.PlantBessGrid.SubstationTier,
            mapMaxPads);
        var emitted = new List<EventEnvelope>();

        int stepMinutes = Math.Max(1, input.SimulatedMinutesPerTick);
        int currentDay = Math.Max(1, weather.DayNumber);
        double fatigueDelta = 0.35;
        int injuredCrewCount = prev.InjuredCrewCount;
        int injuredRecoveryTicks = prev.InjuredCrewRecoveryTicksRemaining;

        if (injuredCrewCount > 0)
        {
            injuredRecoveryTicks -= stepMinutes;
            if (injuredRecoveryTicks <= 0)
            {
                injuredCrewCount = Math.Max(0, injuredCrewCount - 1);
                injuredRecoveryTicks = injuredCrewCount > 0 ? InjuredCrewRecoveryTicks : 0;
            }
        }

        // Advance per-crew cool-downs, passive rest recovery, weather-hold availability, and open recruitment postings.
        AdvanceCrewRosterStates(roster, weather, injuredCrewCount, stepMinutes, input.Tick, emitted, upgradeMods.RestRecoveryScale);
        AdvanceOpenPositionPostings(openPostings, roster, crewBurnoutMap, crewExperienceMap, currentDay, input.Tick, emitted);

        bool clearWeather = IsClearWeatherForRoutineInspection(weather);
        bool otherWarningOrCriticalActive = HasOtherWarningOrCriticalSystemAlert(world, input.IncomingEvents);

        // 1. Ingest operator commands (dispatches, priority updates, cancellations, & fine acknowledgements).
        int orderIndex = NextWorkOrderSequence(orders);
        foreach (var cmd in input.Commands)
        {
            if (cmd.CommandType == CommandType.ACKNOWLEDGE_AUTHORITY_FINE)
            {
                pendingFine = null;
                continue;
            }

            if (cmd.CommandType == CommandType.ACKNOWLEDGE_CREW_RESIGNATION)
            {
                pendingCrewResignation = null;
                continue;
            }

            if (cmd.CommandType == CommandType.DEBUG_WORKFORCE_OVERRIDE
                && cmd.Payload.TryGetValue("action", out string? dbgWfAction))
            {
                switch (dbgWfAction.Trim().ToUpperInvariant())
                {
                    case "COMPLETE_ALL_WORK_ORDERS":
                        debugForceCompleteAll = true;
                        for (int oi = 0; oi < orders.Count; oi++)
                        {
                            var ord = orders[oi];
                            if (ord.Status is WorkOrderStatus.PENDING_APPROVAL or WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
                            {
                                continue;
                            }
                            if (ord.Status is WorkOrderStatus.DEMOBILIZING or WorkOrderStatus.RETURNING)
                            {
                                orders[oi] = ord with
                                {
                                    Status = WorkOrderStatus.COMPLETED,
                                    RemainingWorkTicks = 0,
                                    RemainingDemobTicks = 0,
                                    RemainingReturnTicks = 0
                                };
                                ReleaseAssignedCrew(roster, ord, completedWork: true, input.Tick, emitted);
                                continue;
                            }
                            orders[oi] = ord with
                            {
                                Status = WorkOrderStatus.IN_PROGRESS,
                                ScheduledArrivalTick = input.Tick,
                                RemainingStagingTicks = 0,
                                RemainingTravelTicks = 0,
                                RemainingWorkTicks = 1,
                                RemainingDemobTicks = 0,
                                RemainingReturnTicks = 0
                            };
                        }
                        for (int si = 0; si < shipments.Count; si++)
                        {
                            shipments[si] = shipments[si] with { DeliveryTicksRemaining = 0, Arrived = true };
                        }
                        for (int ci = 0; ci < cranes.Count; ci++)
                        {
                            if (cranes[ci].Status != CraneBookingStatus.RELEASED)
                            {
                                cranes[ci] = cranes[ci] with { MobilizationTicksRemaining = 0, Status = CraneBookingStatus.READY };
                            }
                        }
                        break;

                    case "CLEAR_FATIGUE_AND_COOLDOWNS":
                        fatigueDelta = 100.0;
                        for (int ri = 0; ri < roster.Count; ri++)
                        {
                            var unit = roster[ri];
                            var clearedStatus = unit.AssignedWorkOrderId is null
                                ? CrewOperationalStatus.NOMINAL
                                : unit.Status;
                            roster[ri] = unit with
                            {
                                FatiguePct = 100.0,
                                CooldownTicksRemaining = 0,
                                Status = clearedStatus
                            };
                            if (unit.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !unit.IsRemoteMutualAid)
                            {
                                crewBurnoutMap[unit.CrewId] = CrewBurnoutInternalState.Default;
                            }
                        }
                        break;

                    case "CLEAR_INJURIES":
                        injuredCrewCount = 0;
                        injuredRecoveryTicks = 0;
                        pendingFine = null;
                        break;
                }
                continue;
            }

            if (cmd.CommandType == CommandType.HIRE_PLANT_CREW)
            {
                HandleHirePlantCrew(cmd, input, world, effectiveMaxPlantCrews, hiringCostMult, payrollMult, currentDay, roster, openPostings, crewBurnoutMap, crewExperienceMap, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.POST_OPEN_POSITION)
            {
                HandlePostOpenPosition(cmd, input, world, effectiveMaxPlantCrews, hiringCostMult, payrollMult, upgradeMods, roster, openPostings, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.CANCEL_OPEN_POSITION)
            {
                HandleCancelOpenPosition(cmd, input, openPostings, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.DISMISS_PLANT_CREW)
            {
                HandleDismissPlantCrew(cmd, input, roster, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_CREW_REST)
            {
                HandleOrderCrewRest(cmd, input, roster, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.RENAME_PLANT_CREW)
            {
                HandleRenamePlantCrew(cmd, input, roster, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.UPDATE_WORK_ORDER_PRIORITY)
            {
                HandleUpdateWorkOrderPriority(cmd, input, weather, orders, roster, emitted, currentDay, ref fatigueDelta);
                continue;
            }

            if (cmd.CommandType == CommandType.APPROVE_WORK_ORDER)
            {
                HandleApproveWorkOrder(cmd, input, world, weather, turbines, electricalAssets, orders, roster, shipments, cranes, emitted, currentDay, ref fatigueDelta);
                continue;
            }

            if (cmd.CommandType == CommandType.UPDATE_WORK_ORDER_METADATA)
            {
                HandleUpdateWorkOrderMetadata(cmd, input, orders, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.CANCEL_WORK_ORDER)
            {
                HandleCancelWorkOrder(cmd, input, world, turbines, electricalAssets, orders, roster, cranes, falseDispatchDays, emitted, currentDay, ref pendingFine, ref activeConstruction, ref activeSubstationUpgrade, ref activeBessConstruction);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_NEW_TURBINE)
            {
                HandleOrderNewTurbine(cmd, input, world, weather, turbines, cranes, orders, emitted, ref activeConstruction);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_TURBINE_REPOWER)
            {
                HandleOrderTurbineRepower(cmd, input, world, weather, turbines, cranes, orders, emitted, ref activeConstruction);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_TURBINE_BEARING_REPLACEMENT)
            {
                HandleOrderTurbineBearingReplacement(cmd, input, world, weather, turbines, cranes, orders, emitted, ref activeConstruction);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_NEW_BESS_RACK)
            {
                HandleOrderNewBessRack(cmd, input, world, electricalAssets, orders, emitted, ref activeBessConstruction);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_SUBSTATION_UPGRADE)
            {
                HandleOrderSubstationUpgrade(cmd, input, world, orders, emitted, ref activeSubstationUpgrade);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_PLANT_UPGRADE)
            {
                HandleOrderPlantUpgrade(cmd, input, world, weather, electricalAssets, orders, activePlantUpgrades, emitted, ref orderIndex);
                continue;
            }

            if (cmd.CommandType == CommandType.EXPEDITE_WORK_ORDER)
            {
                HandleExpediteWorkOrder(cmd, input, orders, shipments, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_TURBINE_RETROFIT)
            {
                HandleOrderTurbineRetrofit(cmd, input, world, weather, turbines, orders, emitted, ref orderIndex);
                continue;
            }

            if (cmd.CommandType is CommandType.CREATE_WORK_ORDER or CommandType.BOOK_INSPECTION_SERVICE or CommandType.DISPATCH_EMERGENCY_SERVICE
                && !string.IsNullOrWhiteSpace(cmd.TargetEntityId))
            {
                IngestDispatchCommand(
                    cmd,
                    input,
                    weather,
                    turbines,
                    electricalAssets,
                    orders,
                    roster,
                    shipments,
                    cranes,
                    emitted,
                    currentDay,
                    stepMinutes,
                    clearWeather,
                    otherWarningOrCriticalActive,
                    ref orderIndex,
                    ref fatigueDelta);
            }
        }

        // 1A. Handle ChaosEngine INTERNAL_QUALITATIVE_CLUE (non-spoiling field inspection reports), supply-crunch events, & crew-ops friction wrenches.
        foreach (var ev in input.IncomingEvents.Where(static e => e.Metadata is not null))
        {
            if (ev.EventType == "INTERNAL_QUALITATIVE_CLUE"
                && ev.Metadata!.TryGetValue("clueText", out string? clueText)
                && !string.IsNullOrWhiteSpace(clueText))
            {
                string target = ev.TargetEntityId ?? "SITE";
                emitted.Add(new EventEnvelope(
                    EventId: $"insp-clue-{target}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: target,
                    EventType: "FIELD_INSPECTION_CLUE_REPORTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "INSP-105",
                    Summary: $"{target}: Field crew inspection note: \"{clueText}\"",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "On-Site Field Inspection Crew Report"
                    }));
            }
            else if (ev.EventType == "INTERNAL_EVENT_EFFECT"
                && ev.Metadata!.TryGetValue("eventId", out var eid)
                && string.Equals(eid, "heavy-crane-supply-crunch", StringComparison.OrdinalIgnoreCase))
            {
                for (int si = 0; si < shipments.Count; si++)
                {
                    if (!shipments[si].Arrived)
                    {
                        int extended = (int)Math.Round(shipments[si].DeliveryTicksRemaining * 1.40);
                        shipments[si] = shipments[si] with { DeliveryTicksRemaining = extended };
                    }
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"log-crunch-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "ADM-001",
                    EventType: "SUPPLY_CHAIN_CRUNCH_ADVISORY",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "LOG-202",
                    Summary: "ADM-001: Regional heavy-crane and major-parts supply crunch active. In-transit major component ETAs extended (+40%).",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = "Supply-Chain & Crane Logistics Desk" }));
            }
            else if (ev.EventType == "INTERNAL_WRENCH_EFFECT"
                && ev.Metadata!.TryGetValue("category", out var wCat)
                && (string.Equals(wCat, "CREW_OPS_FRICTION", StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(wCat, "CREW_OPERATIONS", StringComparison.OrdinalIgnoreCase)
                        && (!ev.Metadata.TryGetValue("wrenchId", out var cwId)
                            || string.IsNullOrWhiteSpace(cwId)
                            || string.Equals(cwId, "service-vehicle-flat-delay", StringComparison.OrdinalIgnoreCase)))))
            {
                int enRouteIdx = orders.FindIndex(o =>
                    o.Status is WorkOrderStatus.STAGING or WorkOrderStatus.EN_ROUTE_STAGING
                    && o.ResourceType != DispatchResourceType.EMERGENCY_SERVICES);
                if (enRouteIdx >= 0)
                {
                    orders[enRouteIdx] = orders[enRouteIdx] with
                    {
                        RemainingTravelTicks = orders[enRouteIdx].RemainingTravelTicks + 30
                    };
                }
                ev.Metadata.TryGetValue("alarmText", out var wText);
                emitted.Add(new EventEnvelope(
                    EventId: $"ops-fric-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: enRouteIdx >= 0 ? orders[enRouteIdx].TargetEntityId : "ADM-001",
                    EventType: "CREW_TRANSIT_FRICTION",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "OPS-201",
                    Summary: $"OPS: {wText ?? "Field crew vehicle or staging delay (+30 min)."}",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = "Workforce Dispatch Desk" }));
            }
        }

        // 1A-2. BL-081 Steps 2 & 3: Plant Emergency Shutdown evacuation & workforce protocol:
        //       - Plant Crews immediately evacuate: all projects fail (with abandonment equipment-damage risk for IN_PROGRESS jobs)
        //         and all dispatched field crews immediately show RETURNING (En Route to Maintenance Bay) before finalizing ABORTED_FAILED.
        //       - External Contractors & Capital Expansion immediately shelter in place (EMERGENCY_HOLD / CONTRACTOR_SHELTER_IN_PLACE).
        //       - 911 Emergency Services continue all dispatched tasks without interruption.
        bool plantEmergencyEvacuate = input.IncomingEvents.Any(static e =>
            e.EventType is "INTERNAL_PLANT_EMERGENCY_EVACUATE" or "INTERNAL_PLANT_EMERGENCY_INITIATED");
        bool plantEmergencyReset = input.IncomingEvents.Any(static e => e.EventType == "INTERNAL_PLANT_EMERGENCY_RESET");
        bool plantEmergencyActive = (world.PlantBessGrid.PlantEmergencyActive || plantEmergencyEvacuate) && !plantEmergencyReset;

        if (plantEmergencyEvacuate)
        {
            int failedPlantCount = 0;
            int evacuatingCrewsCount = 0;
            int heldContractorCount = 0;
            int active911Count = 0;

            for (int oi = 0; oi < orders.Count; oi++)
            {
                var ord = orders[oi];
                if (ord.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
                {
                    continue;
                }

                if (ord.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
                {
                    active911Count++;
                    continue;
                }

                if (ord.IsMasterWorkOrder)
                {
                    continue;
                }

                if (ord.IsCapitalExpansion)
                {
                    if (ord.Status != WorkOrderStatus.EMERGENCY_HOLD)
                    {
                        orders[oi] = ord with
                        {
                            PreEmergencyStatus = ord.Status,
                            Status = WorkOrderStatus.EMERGENCY_HOLD,
                            StatusReasonCode = WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE,
                            StatusReasonMetric = null
                        };
                        heldContractorCount++;
                    }
                    continue;
                }

                if (ord.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
                {
                    bool wasInField = !IsWeatherBureauForecastTemplate(ord.TemplateId)
                        && !string.IsNullOrWhiteSpace(ord.AssignedCrewId)
                        && ord.Status is WorkOrderStatus.EN_ROUTE_STAGING or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.DEMOBILIZING or WorkOrderStatus.RETURNING;

                    bool damagedDuringEvac = false;
                    if (ord.Status == WorkOrderStatus.IN_PROGRESS && !IsWeatherBureauForecastTemplate(ord.TemplateId))
                    {
                        double assignedFatigue = roster.FirstOrDefault(c => string.Equals(c.CrewId, ord.AssignedCrewId, StringComparison.OrdinalIgnoreCase))?.FatiguePct ?? prev.CrewFatiguePct;
                        double dmgProb = Math.Min(0.85, 0.12 + ComputeLowStaminaFailureProbability(assignedFatigue));
                        var evacRng = input.Rng.DeriveSubstream($"evac-abandon-dmg-{ord.WorkOrderId}");
                        if (evacRng.NextUnitDouble() < dmgProb)
                        {
                            damagedDuringEvac = true;
                            emitted.Add(new EventEnvelope(
                                EventId: $"wo-evac-dmg-{ord.WorkOrderId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                TargetEntityId: ord.TargetEntityId,
                                EventType: "CREW_FATIGUE_EQUIPMENT_DAMAGE",
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "WO-302",
                                Summary: $"{ord.TargetEntityId}: Emergency evacuation incident. {ord.AssignedCrewName ?? "Plant Crew"} abandoned active work ({ord.DisplayTitle ?? ord.WorkType.ToString()}) resulting in equipment damage.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = "Field Operations Safety & Quality Audit",
                                    ["workOrderId"] = ord.WorkOrderId,
                                    ["targetSubsystem"] = ord.TargetSubsystem.ToString(),
                                    ["crewStaminaPct"] = assignedFatigue.ToString("F1", CultureInfo.InvariantCulture)
                                }));
                            emitted.Add(new EventEnvelope(
                                EventId: $"int-evac-dmg-{ord.WorkOrderId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                TargetEntityId: ord.TargetEntityId,
                                EventType: "INTERNAL_FATIGUE_EQUIPMENT_DAMAGE",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                AlarmCode: null,
                                Summary: "Internal evacuation abandonment equipment damage handoff.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["targetSubsystem"] = ord.TargetSubsystem.ToString(),
                                    ["healthPenaltyPct"] = "10.0"
                                }));
                        }
                    }

                    if (wasInField)
                    {
                        int retMin = ord.Status == WorkOrderStatus.RETURNING && ord.RemainingReturnTicks > 0
                            ? ord.RemainingReturnTicks
                            : Math.Clamp((int)Math.Round(6 * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.0)), 4, 12);
                        orders[oi] = ord with
                        {
                            Status = WorkOrderStatus.RETURNING,
                            RemainingStagingTicks = 0,
                            RemainingTravelTicks = 0,
                            RemainingWorkTicks = 0,
                            RemainingDemobTicks = 0,
                            RemainingReturnTicks = retMin,
                            StatusReasonCode = damagedDuringEvac
                                ? WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                                : WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION,
                            StatusReasonMetric = null,
                            GateBlockedReason = null
                        };
                        UpdateCrewTaskSummary(roster, ord.AssignedCrewId, $"Evacuating -> En Route to Maintenance Bay (from {ord.TargetEntityId})");
                        evacuatingCrewsCount++;
                    }
                    else
                    {
                        orders[oi] = ord with
                        {
                            Status = WorkOrderStatus.ABORTED_FAILED,
                            RemainingStagingTicks = 0,
                            RemainingTravelTicks = 0,
                            RemainingWorkTicks = 0,
                            RemainingDemobTicks = 0,
                            RemainingReturnTicks = 0,
                            StatusReasonCode = WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION,
                            StatusReasonMetric = null,
                            GateBlockedReason = null
                        };
                        ReleaseAssignedCrew(roster, ord, completedWork: false, input.Tick, emitted);
                    }
                    failedPlantCount++;
                }
                else
                {
                    var priorStatus = ord.Status == WorkOrderStatus.EMERGENCY_HOLD
                        ? ord.PreEmergencyStatus
                        : ord.Status;
                    ReleaseAssignedCrew(roster, ord, completedWork: false, input.Tick, emitted);
                    orders[oi] = ord with
                    {
                        PreEmergencyStatus = priorStatus,
                        Status = WorkOrderStatus.EMERGENCY_HOLD,
                        StatusReasonCode = WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE,
                        StatusReasonMetric = null,
                        AssignedCrewId = null,
                        AssignedCrewName = null,
                        AssignedUnitCallsign = null
                    };
                    heldContractorCount++;
                }
            }
        }
        else if (plantEmergencyReset || !plantEmergencyActive)
        {
            int resumedContractorCount = 0;
            for (int oi = 0; oi < orders.Count; oi++)
            {
                var ord = orders[oi];
                if (ord.Status != WorkOrderStatus.EMERGENCY_HOLD || ord.IsCapitalExpansion || ord.IsMasterWorkOrder)
                {
                    continue;
                }

                var resumeStatus = ord.PreEmergencyStatus switch
                {
                    WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.DEMOBILIZING or WorkOrderStatus.RETURNING => WorkOrderStatus.QUEUED,
                    WorkOrderStatus.EMERGENCY_HOLD or null => WorkOrderStatus.QUEUED,
                    var s => s.Value
                };

                orders[oi] = ord with
                {
                    Status = resumeStatus,
                    PreEmergencyStatus = null,
                    StatusReasonCode = WorkOrderStatusReason.NONE,
                    StatusReasonMetric = null
                };
                resumedContractorCount++;
            }

            if (plantEmergencyReset)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"plant-emerg-wf-rst-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "OPS",
                    EventType: "PLANT_EMERGENCY_WORKFORCE_RESUMED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EMERG-106",
                    Summary: $"OPS: Plant Emergency reset acknowledged. Released {resumedContractorCount} contractor job(s) from shelter-in-place hold; plant crew dispatch queue unlocked.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Workforce Dispatch & Emergency Operations Desk",
                        ["resumedContractorJobs"] = resumedContractorCount.ToString(CultureInfo.InvariantCulture)
                    }));
            }
        }

        // 1B. Advance in-transit major-component shipments & Heavy Crane / Jack-Up Vessel mobilization + weather-standby fees (BL-011).
        AdvanceLogisticsAndCranes(shipments, cranes, orders, weather, stepMinutes, input.Tick, emitted, upgradeMods.CraneStandbyScale);

        // 1C. Advance BL-041 4-Stage Phased Construction, 3-Day BESS Rack Construction, & Substation Tier Upgrade projects,
        //     and synchronize BL-050 Capital Expansion Master & Per-Phase Work Orders in the Work Orders list.
        if (!plantEmergencyActive)
        {
            AdvanceConstructionProject(ref activeConstruction, turbines, electricalAssets, weather, cranes, input.Tick, emitted);
            AdvanceSubstationUpgrade(ref activeSubstationUpgrade, electricalAssets, mapMaxPads, _activeMap?.StartingTurbineCount, stepMinutes, input.Tick, emitted, ref effectiveMaxPlantCrews);
            AdvanceBessConstructionProject(ref activeBessConstruction, world.PlantBessGrid, electricalAssets, stepMinutes, input.Tick, emitted);
        }
        AdvanceActivePlantUpgrades(activePlantUpgrades, orders, electricalAssets, stepMinutes, input.Tick, plantEmergencyActive, emitted, commissionedUpgradeIds);
        if (commissionedUpgradeIds.Count > 0)
        {
            ApplyWorkforceUpgradeMoralePulse(crewBurnoutMap, roster, commissionedUpgradeIds);
        }
        SyncCapitalExpansionWorkOrders(orders, activeConstruction, activeSubstationUpgrade, activeBessConstruction, world.PlantBessGrid, electricalAssets, plantEmergencyActive);

        // 2. Auto-start pending 30-day Routine Compliance inspections once the operator has parked (and engaged LOTO)
        //    during clear weather with no other WARNING/CRITICAL alerts in the system.
        foreach (var turbine in turbines)
        {
            if (plantEmergencyActive) break;
            if (turbine.ComplianceRequestRaisedDay is null) continue;
            if (!IsTurbineSafelyParked(turbine)) continue;
            if (!clearWeather || otherWarningOrCriticalActive) continue;

            bool alreadyHasActiveRoutineOrder = orders.Any(o =>
                o.TargetEntityId == turbine.TurbineId
                && o.WorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
                && o.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED);

            if (alreadyHasActiveRoutineOrder) continue;

            string woId = GenerateWorkOrderId("INS", "COMP", turbine.TurbineId, orders, ref orderIndex);
            string kindLabel = FormatInspectionKind(turbine.PendingComplianceKind);
            bool lotoReady = IsTurbineReadyForLotoCrew(turbine);

            RegisterWorkOrder(
                orders,
                emitted,
                input.Tick,
                new WorkOrderRecord(
                    WorkOrderId: woId,
                    TargetEntityId: turbine.TurbineId,
                    TargetSubsystem: WorkOrderSubsystem.YAW_TOWER_NACELLE,
                    WorkType: WorkOrderType.ROUTINE_COMPLIANCE,
                    SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                    Status: lotoReady ? WorkOrderStatus.QUEUED : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                    RequiresLoto: true,
                    RemainingWorkTicks: 5,
                    EstimatedCostUsd: RoutineComplianceBaseCostUsd,
                    ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                    Priority: DispatchPriority.NORMAL,
                    DisplayTitle: $"Routine {kindLabel}",
                    LotoRequestRaised: !lotoReady,
                    LotoScope: LotoScope.TURBINE),
                sourceLabel: "On-Site Maintenance Crew Dispatch",
                detailSuffix: lotoReady
                    ? " Unit parked and LOTO verified in clear weather; crew queued to start."
                    : " Awaiting turbine LOTO verification before crew entry.");

            if (!lotoReady)
            {
                EmitCrewLotoRequestWarning(
                    emitted,
                    input.Tick,
                    woId,
                    turbine.TurbineId,
                    WorkOrderType.ROUTINE_COMPLIANCE,
                    WorkOrderSubsystem.YAW_TOWER_NACELLE,
                    LotoScope.TURBINE);
            }
        }

        // 3. Advance all active/scheduled/staging/queued/in-progress work orders deterministically!
        for (int i = 0; i < orders.Count; i++)
        {
            var wo = orders[i];
            if (wo.Status is WorkOrderStatus.PENDING_APPROVAL or WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED or WorkOrderStatus.EMERGENCY_HOLD)
            {
                continue;
            }
            if (wo.IsCapitalExpansion || wo.IsMasterWorkOrder)
            {
                continue;
            }
            // BL-114: Sequential multi-day bearing shift child tickets wait for prior shift completion (allowing crew rotation).
            if (wo.PhaseIndex is int seqIdx && seqIdx > 1 && !string.IsNullOrWhiteSpace(wo.ParentWorkOrderId))
            {
                bool priorDone = orders.Any(o =>
                    string.Equals(o.ParentWorkOrderId, wo.ParentWorkOrderId, StringComparison.OrdinalIgnoreCase)
                    && o.PhaseIndex == seqIdx - 1
                    && o.Status == WorkOrderStatus.COMPLETED);
                if (!priorDone)
                {
                    if (wo.Status is not WorkOrderStatus.QUEUED)
                    {
                        orders[i] = wo with { Status = WorkOrderStatus.QUEUED, GateBlockedReason = $"Waiting for Shift {seqIdx - 1}/{wo.PhaseTotalCount ?? seqIdx} completion." };
                    }
                    continue;
                }
            }
            bool isEmergencySafetyInspection = IsPlantEmergencySafetyInspection(wo);
            bool allowDuringPlantEmergency = wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
                || wo.Status == WorkOrderStatus.RETURNING
                || (isEmergencySafetyInspection && world.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION);
            if (plantEmergencyActive && !allowDuringPlantEmergency)
            {
                // Newly queued non-911 work orders wait until Plant Emergency System is reset (except Step 8 safety inspection and evacuating RETURNING crews).
                continue;
            }

            bool isRoutineOrder = wo.WorkType == WorkOrderType.ROUTINE_COMPLIANCE;
            var targetTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
            var targetElec = ResolveElectricalAssetForTarget(electricalAssets, wo.TargetEntityId);

            // 3A. SCHEDULED future orders (>= 3 days lead time): emit 2-hour heads-up, then stage on arrival!
            if (wo.Status == WorkOrderStatus.SCHEDULED)
            {
                long arrivalTick = wo.ScheduledArrivalTick ?? input.Tick;
                long ticksUntil = arrivalTick - input.Tick;

                if (!wo.TwoHourHeadsUpSent && ticksUntil <= TwoHourHeadsUpTicks && ticksUntil > 0)
                {
                    orders[i] = wo with { TwoHourHeadsUpSent = true };
                    emitted.Add(new EventEnvelope(
                        EventId: $"disp-headsup-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "SCHEDULED_DISPATCH_HEADS_UP",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "DISP-101",
                        Summary: $"{wo.TargetEntityId}: Scheduled crew for '{wo.DisplayTitle ?? wo.WorkType.ToString()}' ({wo.ResourceType}) arriving in ~{Math.Max(1, ticksUntil / 60.0):F1} hr{(wo.RequiresLoto ? " (LOTO required)" : string.Empty)}.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Maintenance Scheduling Coordinator",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                    continue;
                }

                if (ticksUntil <= 0)
                {
                    // Scheduled window arrived! Check if LOTO (and BESS <=45% storage SoC for cell refresh) is ready!
                    bool lotoReady = IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid);
                    if (wo.RequiresLoto && !lotoReady)
                    {
                        orders[i] = wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW, LotoRequestRaised = true };
                        if (!wo.LotoRequestRaised)
                        {
                            EmitCrewLotoRequestWarning(emitted, input.Tick, wo.WorkOrderId, wo.TargetEntityId, wo.WorkType, wo.TargetSubsystem, wo.LotoScope);
                        }
                    }
                    else
                    {
                        orders[i] = wo with { Status = WorkOrderStatus.QUEUED };
                    }
                }
                continue;
            }

            // 3A-2. STAGING (crew preparing tools, PPE, and dispatch briefing before rolling en route):
            if (wo.Status == WorkOrderStatus.STAGING)
            {
                int remStage = Math.Max(0, wo.RemainingStagingTicks - stepMinutes);
                if (remStage > 0)
                {
                    orders[i] = wo with { RemainingStagingTicks = remStage };
                    continue;
                }

                // Staging complete -> crew rolls EN ROUTE to the target location!
                orders[i] = wo with { Status = WorkOrderStatus.EN_ROUTE_STAGING, RemainingStagingTicks = 0 };
                if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
                {
                    int crewIdx = roster.FindIndex(c => c.CrewId == wo.AssignedCrewId);
                    if (crewIdx >= 0 && !roster[crewIdx].IsRemoteMutualAid)
                    {
                        roster[crewIdx] = roster[crewIdx] with
                        {
                            CurrentTaskSummary = $"En Route: {wo.DisplayTitle ?? wo.WorkType.ToString()} @ {wo.TargetEntityId}"
                        };
                    }
                }
                continue;
            }

            // 3B. EN_ROUTE_STAGING (En Route travel to target location for Maintenance/Contractors or 911 Emergency Services):
            if (wo.Status == WorkOrderStatus.EN_ROUTE_STAGING)
            {
                int remTravel = Math.Max(0, wo.RemainingTravelTicks - stepMinutes);
                if (remTravel > 0)
                {
                    orders[i] = wo with { RemainingTravelTicks = remTravel };
                    continue;
                }

                // Arrived on scene!
                if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
                {
                    bool qualifying = HasQualifyingEmergency(wo, world, targetTurbine, targetElec, orders);
                    if (!qualifying)
                    {
                        // Needless / false emergency dispatch!
                        orders[i] = wo with
                        {
                            Status = WorkOrderStatus.CANCELLED,
                            RemainingWorkTicks = 0,
                            RemainingTravelTicks = 0,
                            StatusReasonCode = WorkOrderStatusReason.CANCELLED_NO_EMERGENCY,
                            StatusReasonMetric = null
                        };
                        ReleaseAssignedCrew(roster, wo, completedWork: false, input.Tick, emitted);
                        HandleFalseEmergencyDispatch(
                            wo,
                            input.Tick,
                            currentDay,
                            falseDispatchDays,
                            emitted,
                            ref pendingFine);
                        continue;
                    }

                    // Legitimate emergency — begin on-scene intervention immediately!
                    bool isFireDispatch = wo.EmergencyAgency == EmergencyAgencyType.FIRE;
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.IN_PROGRESS,
                        RemainingTravelTicks = 0,
                        FireSuppressionCompleted = false,
                        FireOverhaulTicksRemaining = 0,
                        StatusReasonCode = isFireDispatch
                            ? WorkOrderStatusReason.FIRE_ACTIVE_SUPPRESSION
                            : WorkOrderStatusReason.NONE
                    };
                    emitted.Add(new EventEnvelope(
                        EventId: $"ems-onscene-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "EMERGENCY_UNIT_ON_SCENE",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "DISP-102",
                        Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? wo.EmergencyAgency.ToString()} arrived on scene. Emergency response started.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = $"{wo.AssignedCrewName ?? "Emergency Services"} Radio",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                    continue;
                }

                // Maintenance / Contractor arrived on site!
                bool lotoReadyOnArrival = IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid);
                if (wo.RequiresLoto && !lotoReadyOnArrival)
                {
                    orders[i] = wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW, RemainingTravelTicks = 0, LotoRequestRaised = true };
                    if (!wo.LotoRequestRaised)
                    {
                        EmitCrewLotoRequestWarning(emitted, input.Tick, wo.WorkOrderId, wo.TargetEntityId, wo.WorkType, wo.TargetSubsystem, wo.LotoScope);
                    }
                }
                else
                {
                    orders[i] = wo with { Status = WorkOrderStatus.QUEUED, RemainingTravelTicks = 0 };
                }
                continue;
            }

            // 3C. CRITICAL SAFETY CHECK: Did the operator remove Turbine OR Electrical LOTO while crews were actively working?!
            if (wo.RequiresLoto
                && wo.Status is WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS
                && !IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid))
            {
                orders[i] = wo with
                {
                    Status = WorkOrderStatus.CANCELLED,
                    RemainingWorkTicks = 0,
                    StatusReasonCode = WorkOrderStatusReason.CANCELLED_LOTO_BREACH,
                    StatusReasonMetric = null
                };
                ReleaseAssignedCrew(roster, wo, completedWork: false, input.Tick, emitted, injured: true);

                var breach = BuildLotoBreachScenario(wo);
                double totalIncidentCostUsd = breach.FineUsd + breach.RescueCostUsd;
                injuredCrewCount++;
                injuredRecoveryTicks = Math.Max(injuredRecoveryTicks, InjuredCrewRecoveryTicks);
                fatigueDelta -= 25.0;

                emitted.Add(new EventEnvelope(
                    EventId: $"loto-breach-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "LOTO_BREACH_EMERGENCY",
                    Severity: AlarmSeverity.EMERGENCY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: breach.AlarmCode,
                    Summary: breach.Summary,
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = breach.SensorSource,
                        ["workOrderId"] = wo.WorkOrderId,
                        ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                        ["lotoScope"] = wo.LotoScope.ToString(),
                        ["costUsd"] = totalIncidentCostUsd.ToString(CultureInfo.InvariantCulture),
                        ["fineUsd"] = breach.FineUsd.ToString(CultureInfo.InvariantCulture),
                        ["rescueCostUsd"] = breach.RescueCostUsd.ToString(CultureInfo.InvariantCulture),
                        ["causeFire"] = breach.CauseFire ? "true" : "false",
                        ["catastrophicFailure"] = breach.CatastrophicFailure ? "true" : "false",
                        ["sealDestroyed"] = breach.SealDestroyed ? "true" : "false",
                        ["groundFault"] = breach.GroundFault ? "true" : "false",
                        ["lpsDestroyed"] = breach.LpsDestroyed ? "true" : "false",
                        ["harnessRescue"] = breach.HarnessRescue ? "true" : "false"
                    }));

                // Auto-dispatch emergency rescue extraction!
                var rescueAgency = breach.CauseFire ? EmergencyAgencyType.FIRE : EmergencyAgencyType.SAR;
                var rescueRole = breach.HarnessRescue ? EmergencyUnitRole.SAR_HIGH_ANGLE_HARNESS : EmergencyUnitRole.EMS_AMBULANCE;
                var (rescueTypeCode, rescueRoleCode) = ResolveWorkOrderCodes(null, WorkOrderType.EMERGENCY_RESCUE_RESPONSE, wo.TargetSubsystem, rescueAgency, rescueRole);
                string rescueId = GenerateWorkOrderId(rescueTypeCode, rescueRoleCode, wo.TargetEntityId, orders, ref orderIndex);
                RegisterWorkOrder(
                    orders,
                    emitted,
                    input.Tick,
                    new WorkOrderRecord(
                        WorkOrderId: rescueId,
                        TargetEntityId: wo.TargetEntityId,
                        TargetSubsystem: wo.TargetSubsystem,
                        WorkType: WorkOrderType.EMERGENCY_RESCUE_RESPONSE,
                        SchedulingMode: WorkSchedulingMode.EMERGENCY_EXPEDITED,
                        Status: WorkOrderStatus.IN_PROGRESS,
                        RequiresLoto: false,
                        RemainingWorkTicks: rescueAgency == EmergencyAgencyType.FIRE ? 60 : 6,
                        EstimatedCostUsd: 0.0,
                        ResourceType: DispatchResourceType.EMERGENCY_SERVICES,
                        Priority: DispatchPriority.EMERGENCY,
                        EmergencyAgency: rescueAgency,
                        EmergencyRole: rescueRole,
                        DisplayTitle: "Emergency Rescue & Scene Stabilization",
                        LotoScope: LotoScope.NONE,
                        StatusReasonCode: rescueAgency == EmergencyAgencyType.FIRE
                            ? WorkOrderStatusReason.FIRE_ACTIVE_SUPPRESSION
                            : WorkOrderStatusReason.NONE),
                    sourceLabel: "Emergency Response Auto-Dispatch",
                    detailSuffix: $" {rescueAgency} unit dispatched immediately after LOTO breach.");
                continue;
            }

            // 3D. Inclement weather cancels in-flight routine compliance inspections (unit stays in LOTO until operator clears).
            if (isRoutineOrder && !clearWeather && wo.Status is WorkOrderStatus.QUEUED or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS)
            {
                orders[i] = wo with
                {
                    Status = WorkOrderStatus.CANCELLED,
                    RemainingWorkTicks = 0,
                    StatusReasonCode = WorkOrderStatusReason.CANCELLED_WEATHER,
                    StatusReasonMetric = null
                };
                ReleaseAssignedCrew(roster, wo, completedWork: false, input.Tick, emitted);

                emitted.Add(new EventEnvelope(
                    EventId: $"maint-cancel-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "ROUTINE_INSPECTION_CANCELLED_WEATHER",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "MAINT-103",
                    Summary: $"{wo.TargetEntityId}: Routine inspection cancelled due to inclement weather ({weather.PrecipitationMmph:F1} mm/h, {weather.FreeStreamWindSpeedMps:F1} m/s). Personnel clear of work zone.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "On-Site Maintenance Crew Safety Hold",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
                continue;
            }

            // 3D-2. WAITING_PARTS_OR_CRANE (BL-011): Hold until major-component shipment arrives AND Heavy Crane / Jack-Up Vessel is READY in safe wind!
            if (wo.Status == WorkOrderStatus.WAITING_PARTS_OR_CRANE)
            {
                var ship = shipments.FirstOrDefault(s => string.Equals(s.WorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase));
                var crane = cranes.FirstOrDefault(c => string.Equals(c.WorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase));
                bool partsReady = ship is null || ship.Arrived;
                bool craneReady = !wo.RequiresHeavyCrane
                    || (crane is not null
                        && crane.Status is CraneBookingStatus.READY or CraneBookingStatus.LIFTING
                        && weather.CraneMobilizationAllowed);

                if (partsReady && craneReady)
                {
                    bool lotoReadyNow = IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid);
                    if (wo.RequiresLoto && !lotoReadyNow)
                    {
                        orders[i] = wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW, LotoRequestRaised = true };
                        if (!wo.LotoRequestRaised)
                        {
                            EmitCrewLotoRequestWarning(emitted, input.Tick, wo.WorkOrderId, wo.TargetEntityId, wo.WorkType, wo.TargetSubsystem, wo.LotoScope);
                        }
                    }
                    else
                    {
                        orders[i] = wo with { Status = WorkOrderStatus.QUEUED };
                    }
                }
                continue;
            }

            // 3E. Waiting gate: operator MUST safely Park/Isolate AND engage LOTO (plus <=45% SoC for BESS cell refresh) before crew enters hazardous zone.
            bool holdForFireScene = wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                && wo.WorkType != WorkOrderType.EMERGENCY_RESCUE_RESPONSE
                && !isEmergencySafetyInspection
                && !IsWeatherBureauForecastTemplate(wo.TemplateId)
                && IsFireSceneActiveForTarget(orders, wo.TargetEntityId);

            if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW)
            {
                if (holdForFireScene)
                {
                    if (wo.StatusReasonCode != WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE)
                    {
                        orders[i] = wo with { StatusReasonCode = WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE };
                    }
                    continue;
                }
                bool ready = IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid);
                if (ready)
                {
                    orders[i] = wo with
                    {
                        Status = (!isRoutineOrder || (clearWeather && !otherWarningOrCriticalActive))
                            ? WorkOrderStatus.QUEUED
                            : WorkOrderStatus.WAITING_WEATHER_GATE,
                        StatusReasonCode = wo.StatusReasonCode == WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE
                            ? WorkOrderStatusReason.NONE
                            : wo.StatusReasonCode
                    };
                }
                else if (wo.StatusReasonCode == WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE)
                {
                    orders[i] = wo with { StatusReasonCode = WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE };
                }
                continue;
            }

            if (wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
            {
                if (holdForFireScene)
                {
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                        StatusReasonCode = WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE
                    };
                    continue;
                }
                bool ready = IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid);
                bool iceExclusionBlocked = weather.IceThrowExclusionActive
                    && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                    && targetTurbine is not null
                    && (targetTurbine.SafeTelemetry.RotorRpm > 1.0 || targetTurbine.BladeIceAccumulationPct >= 20.0);
                bool bladeWeatherBlocked = IsBladeContractorWeatherBlocked(wo, weather, targetTurbine);
                if (!ready)
                {
                    orders[i] = wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW };
                }
                else if ((!isRoutineOrder || (clearWeather && !otherWarningOrCriticalActive))
                    && !iceExclusionBlocked
                    && !bladeWeatherBlocked)
                {
                    orders[i] = wo with { Status = WorkOrderStatus.QUEUED };
                }
                continue;
            }

            // 3F. QUEUED: Ensure LOTO ready, weather/alert clear, shelter-in-place clear, ice-throw exclusion clear, AND an assigned NOMINAL crew is locked in!
            if (wo.Status == WorkOrderStatus.QUEUED)
            {
                if (holdForFireScene)
                {
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                        StatusReasonCode = WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE
                    };
                    continue;
                }
                if (weather.SafeSiteSecurity.ShelterInPlaceActive
                    && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                    && !IsWeatherBureauForecastTemplate(wo.TemplateId))
                {
                    // Armed assault lockdown active: field crews remain sheltered until Police clear the site.
                    continue;
                }

                if (weather.IceThrowExclusionActive
                    && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                    && !IsWeatherBureauForecastTemplate(wo.TemplateId)
                    && targetTurbine is not null
                    && (targetTurbine.SafeTelemetry.RotorRpm > 1.0 || targetTurbine.BladeIceAccumulationPct >= 20.0))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.WAITING_WEATHER_GATE };
                    continue;
                }

                if (IsBladeContractorWeatherBlocked(wo, weather, targetTurbine))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.WAITING_WEATHER_GATE };
                    continue;
                }

                if (wo.RequiresLoto && !IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW };
                    continue;
                }

                if (isRoutineOrder && otherWarningOrCriticalActive)
                {
                    orders[i] = wo with { Status = WorkOrderStatus.WAITING_WEATHER_GATE };
                    continue;
                }

                // Assign an available NOMINAL crew if not already assigned!
                if (string.IsNullOrWhiteSpace(wo.AssignedCrewId))
                {
                    var assigned = TryAssignAvailableCrew(roster, wo, weather);
                    if (assigned is null)
                    {
                        // No NOMINAL crew available yet — stay cleanly in QUEUED until a crew finishes or cools down!
                        continue;
                    }

                    wo = wo with { AssignedCrewId = assigned.CrewId, AssignedCrewName = assigned.DisplayName };
                    orders[i] = wo;
                }

                if (wo.RequiresLoto)
                {
                    orders[i] = wo with { Status = WorkOrderStatus.LOTO_ISOLATION };
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"LOTO Entry: {wo.DisplayTitle ?? wo.WorkType.ToString()} @ {wo.TargetEntityId}");
                    emitted.Add(new EventEnvelope(
                        EventId: $"loto-enter-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "WORK_ORDER_CREW_ENTERED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-103",
                        Summary: $"{wo.TargetEntityId}: LOTO verified. {wo.AssignedCrewName ?? "Field crew"} entered work zone for {wo.DisplayTitle ?? wo.WorkType.ToString()} ({wo.WorkOrderId}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Field Crew Safety Tag / Site LOTO Registry",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                }
                else if (isEmergencySafetyInspection)
                {
                    var zones = GetSafetyInspectionZones(weather.SiteAccessMode);
                    var firstZone = zones[0];
                    int firstTravel = Math.Max(1, (int)Math.Round(firstZone.BaseTravelMin * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.5)));
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.IN_PROGRESS,
                        SafetyInspectionZoneIndex = 0,
                        SafetyInspectionInTransit = true,
                        SafetyInspectionZoneLabel = firstZone.DisplayLabel,
                        SafetyInspectionZoneTicksRemaining = firstTravel,
                        StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING,
                        StatusReasonMetric = $"{firstZone.DisplayLabel} (1/{zones.Length})"
                    };
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Safety Inspection En Route: {firstZone.DisplayLabel} (1/{zones.Length})", firstZone.LocationEntityId);
                }
                else
                {
                    bool isFireStart = wo.EmergencyAgency == EmergencyAgencyType.FIRE;
                    var assignedStartCrew = roster.FirstOrDefault(c => string.Equals(c.CrewId, wo.AssignedCrewId, StringComparison.OrdinalIgnoreCase));
                    int scaledWorkTicks = isFireStart
                        ? wo.RemainingWorkTicks
                        : ScaleWorkTicksForCrew(wo.RemainingWorkTicks, assignedStartCrew);
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.IN_PROGRESS,
                        RemainingWorkTicks = scaledWorkTicks,
                        FireSuppressionCompleted = isFireStart ? false : wo.FireSuppressionCompleted,
                        FireOverhaulTicksRemaining = isFireStart ? 0 : wo.FireOverhaulTicksRemaining,
                        StatusReasonCode = isFireStart
                            ? WorkOrderStatusReason.FIRE_ACTIVE_SUPPRESSION
                            : wo.StatusReasonCode
                    };
                    string activeVerb = isFireStart ? "Active Fire Suppression" : (wo.RequiresVehicleExit ? "Working" : "On Site");
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"{activeVerb}: {wo.DisplayTitle ?? wo.WorkType.ToString()} @ {wo.TargetEntityId}");
                }

                // Only field-entry jobs where crews exit vehicles into enclosed/PACS areas trigger PACS entry alarms.
                // 7-Area Post-Emergency Safety Inspection emits per-location PACS events upon arrival at each gated zone (BL-106).
                if (wo.RequiresVehicleExit
                    && !isEmergencySafetyInspection
                    && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                    && !IsWeatherBureauForecastTemplate(wo.TemplateId))
                {
                    EmitAuthorizedCrewPacsAndObservations(wo, input.Tick, weather, emitted, isExit: false, crewFatiguePct: 0.0, fatigueRoll01: 1.0);
                }
                continue;
            }

            if (wo.Status == WorkOrderStatus.LOTO_ISOLATION)
            {
                if (weather.SafeSiteSecurity.ShelterInPlaceActive
                    && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES)
                {
                    continue;
                }
                var assignedLotoCrew = roster.FirstOrDefault(c => string.Equals(c.CrewId, wo.AssignedCrewId, StringComparison.OrdinalIgnoreCase));
                orders[i] = wo with
                {
                    Status = WorkOrderStatus.IN_PROGRESS,
                    RemainingWorkTicks = ScaleWorkTicksForCrew(wo.RemainingWorkTicks, assignedLotoCrew)
                };
                UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Working: {wo.DisplayTitle ?? wo.WorkType.ToString()} @ {wo.TargetEntityId}");
                continue;
            }

            if (wo.Status == WorkOrderStatus.IN_PROGRESS)
            {
                if (isEmergencySafetyInspection)
                {
                    AdvancePlantSafetyInspectionOrder(
                        orders,
                        i,
                        roster,
                        world,
                        weather,
                        input.Tick,
                        stepMinutes,
                        debugForceCompleteAll,
                        input.Rng,
                        emitted);
                    continue;
                }
                if (weather.SafeSiteSecurity.ShelterInPlaceActive
                    && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                    && !IsWeatherBureauForecastTemplate(wo.TemplateId))
                {
                    continue;
                }
                if (wo.RequiresHeavyCrane && !weather.CraneMobilizationAllowed)
                {
                    // High wind / wave gate safely pauses active heavy lift while crane accrues weather standby.
                    continue;
                }

                // Multi-stage Fire Department lifecycle: Phase 1 Active Suppression -> Phase 2 Overhaul & Smoke Clearing -> DEMOBILIZING -> RETURNING -> COMPLETED.
                if (wo.EmergencyAgency == EmergencyAgencyType.FIRE && wo.FireSuppressionCompleted)
                {
                    int remOverhaul = debugForceCompleteAll ? 0 : Math.Max(0, wo.FireOverhaulTicksRemaining - stepMinutes);
                    if (remOverhaul > 0)
                    {
                        orders[i] = wo with
                        {
                            FireOverhaulTicksRemaining = remOverhaul,
                            StatusReasonCode = WorkOrderStatusReason.FIRE_OVERHAUL_AND_SMOKE_CLEARING
                        };
                        continue;
                    }

                    emitted.Add(new EventEnvelope(
                        EventId: $"fire-ovhl-done-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "FIRE_OVERHAUL_COMPLETE",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "FIRE-102",
                        Summary: $"{wo.TargetEntityId}: Fire overhaul, hot-spot thermal checks, and smoke clearing complete. Apparatus demobilizing and packing gear.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Fire Department Incident Command",
                            ["workOrderId"] = wo.WorkOrderId
                        }));

                    if (debugForceCompleteAll)
                    {
                        orders[i] = wo with
                        {
                            Status = WorkOrderStatus.COMPLETED,
                            RemainingWorkTicks = 0,
                            FireOverhaulTicksRemaining = 0,
                            RemainingDemobTicks = 0,
                            RemainingReturnTicks = 0,
                            StatusReasonCode = WorkOrderStatusReason.NONE
                        };
                        ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                        emitted.Add(new EventEnvelope(
                            EventId: $"fire-rel-{wo.WorkOrderId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                            TargetEntityId: wo.TargetEntityId,
                            EventType: "FIRE_SCENE_RELEASED",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "FIRE-100",
                            Summary: $"{wo.TargetEntityId}: Fire apparatus demobilized and released scene. Safe for operator post-incident inspection and maintenance crews.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Fire Department Incident Command",
                                ["workOrderId"] = wo.WorkOrderId
                            }));
                        continue;
                    }

                    var fireTpl = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
                    int fireDemobTicks = Math.Max(60, fireTpl?.EffectiveDemobilizationBaseMinutes ?? 60);
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.DEMOBILIZING,
                        RemainingWorkTicks = 0,
                        FireOverhaulTicksRemaining = 0,
                        RemainingDemobTicks = fireDemobTicks,
                        RemainingReturnTicks = 15,
                        StatusReasonCode = WorkOrderStatusReason.NONE
                    };
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Fire: Packing Gear / Demobilizing @ {wo.TargetEntityId}");
                    continue;
                }

                int remaining = debugForceCompleteAll ? 0 : Math.Max(0, wo.RemainingWorkTicks - stepMinutes);
                if (remaining == 0)
                {
                    double assignedFatigue = roster.FirstOrDefault(c => string.Equals(c.CrewId, wo.AssignedCrewId, StringComparison.OrdinalIgnoreCase))?.FatiguePct ?? prev.CrewFatiguePct;

                    if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES || wo.WorkType == WorkOrderType.EMERGENCY_RESCUE_RESPONSE)
                    {
                        if (wo.EmergencyAgency == EmergencyAgencyType.FIRE)
                        {
                            bool isBessFire = ElectricalAssetTargetNormalizer.IsBessPowerTarget(wo.TargetEntityId) && world.PlantBessGrid.BessFireDamageActive;
                            bool activeFireAtTarget = targetElec?.FireActive == true || targetTurbine?.NacelleFireActive == true || isBessFire;
                            int overhaulTicks = debugForceCompleteAll
                                ? 0
                                : (string.Equals(wo.TemplateId, "es-fire-wildfire", StringComparison.OrdinalIgnoreCase)
                                    ? 120
                                    : (activeFireAtTarget ? 180 : 30));

                            emitted.Add(new EventEnvelope(
                                EventId: $"ems-done-{wo.WorkOrderId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                TargetEntityId: wo.TargetEntityId,
                                EventType: "EMERGENCY_RESCUE_COMPLETED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "FIRE-101",
                                Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Fire Department"} extinguished active fire ({wo.DisplayTitle ?? "Fire Suppression"}). {(overhaulTicks > 0 ? $"Transitioning to overhaul, hot-spot monitoring, and smoke clearing ({overhaulTicks} min)." : "Scene stabilized.")}",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = "Fire Department Incident Command",
                                    ["workOrderId"] = wo.WorkOrderId,
                                    ["emergencyAgency"] = wo.EmergencyAgency.ToString(),
                                    ["emergencyRole"] = wo.EmergencyRole.ToString()
                                }));

                            if (overhaulTicks > 0)
                            {
                                orders[i] = wo with
                                {
                                    RemainingWorkTicks = 0,
                                    FireSuppressionCompleted = true,
                                    FireOverhaulTicksRemaining = overhaulTicks,
                                    StatusReasonCode = WorkOrderStatusReason.FIRE_OVERHAUL_AND_SMOKE_CLEARING
                                };
                                UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Fire Overhaul & Smoke Clearing @ {wo.TargetEntityId}");
                            }
                            else
                            {
                                orders[i] = wo with
                                {
                                    Status = WorkOrderStatus.COMPLETED,
                                    RemainingWorkTicks = 0,
                                    FireSuppressionCompleted = true,
                                    FireOverhaulTicksRemaining = 0,
                                    StatusReasonCode = WorkOrderStatusReason.NONE
                                };
                                ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                            }
                            continue;
                        }

                        orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0 };
                        ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                        string agencyCode = wo.EmergencyAgency switch
                        {
                            EmergencyAgencyType.POLICE => "POL-100",
                            EmergencyAgencyType.SAR => "SAR-100",
                            _ => "EMS-100"
                        };
                        emitted.Add(new EventEnvelope(
                            EventId: $"ems-done-{wo.WorkOrderId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                            TargetEntityId: wo.TargetEntityId,
                            EventType: "EMERGENCY_RESCUE_COMPLETED",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: agencyCode,
                            Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Emergency Response"} completed incident intervention ({wo.DisplayTitle ?? wo.EmergencyAgency.ToString()}). Scene stabilized.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Emergency Response Command (Police / Fire / EMS / SAR)",
                                ["workOrderId"] = wo.WorkOrderId,
                                ["emergencyAgency"] = wo.EmergencyAgency.ToString(),
                                ["emergencyRole"] = wo.EmergencyRole.ToString()
                            }));
                        continue;
                    }

                    // PACS exit fires ONLY when hands-on work finishes and ONLY for jobs where crews exited vehicles into a work zone.
                    if (wo.RequiresVehicleExit && !IsWeatherBureauForecastTemplate(wo.TemplateId))
                    {
                        EmitAuthorizedCrewPacsAndObservations(
                            wo,
                            input.Tick,
                            weather,
                            emitted,
                            isExit: true,
                            crewFatiguePct: assignedFatigue,
                            fatigueRoll01: input.Rng.DeriveSubstream($"crew-pacs-{wo.WorkOrderId}").NextUnitDouble());
                    }

                    // BL-110 unified multi-factor field work quality risk (complexity, grade, XP, stamina, burnout, urgency, upgrades, weather).
                    bool skipXp = false;
                    var woTemplate = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
                    var assignedUnit = roster.FirstOrDefault(c => string.Equals(c.CrewId, wo.AssignedCrewId, StringComparison.OrdinalIgnoreCase));
                    if (wo.ResourceType is DispatchResourceType.PLANT_WORKFORCE or DispatchResourceType.EXTERNAL_CONTRACTOR
                        && assignedUnit is not null
                        && !IsWeatherBureauForecastTemplate(wo.TemplateId)
                        && !IsPostIncidentSafetyInspection(wo.TemplateId, wo.WorkType))
                    {
                        double crewXp = crewExperienceMap.TryGetValue(assignedUnit.CrewId, out var xpRec) ? xpRec.ExperienceXp : 0.0;
                        double crewBurnout = crewBurnoutMap.TryGetValue(assignedUnit.CrewId, out var brRec) ? brRec.BurnoutPct : 0.0;
                        var quality = EvaluateWorkQualityRisk(wo, woTemplate, assignedUnit, crewXp, crewBurnout, weather, upgradeMods);
                        var qualityRng = input.Rng.DeriveSubstream($"crew-quality-{wo.WorkOrderId}");
                        if (quality.CombinedRiskProb > 0.0 && qualityRng.NextUnitDouble() < quality.CombinedRiskProb)
                        {
                            skipXp = true;
                            bool isYawBrakeTpl = string.Equals(wo.TemplateId, "pw-yaw-brake-service", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(wo.TemplateId, "pw-fleet-yaw-brake-service", StringComparison.OrdinalIgnoreCase);

                            if (quality.Complexity == TaskComplexityTier.COMPLEX && isYawBrakeTpl)
                            {
                                // Deferred BL-111 hook: appears completed, silently leaves caliper drag active with 0 XP.
                                emitted.Add(new EventEnvelope(
                                    EventId: $"int-yaw-botch-{wo.WorkOrderId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                    TargetEntityId: wo.TargetEntityId,
                                    EventType: "INTERNAL_YAW_BRAKE_BOTCH",
                                    Severity: AlarmSeverity.INFO,
                                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                    AlarmCode: null,
                                    Summary: "Internal yaw brake caliper drag defect handoff.",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["workOrderId"] = wo.WorkOrderId,
                                        ["templateId"] = wo.TemplateId ?? string.Empty
                                    }));
                            }
                            else if (quality.Complexity == TaskComplexityTier.COMPLEX
                                && qualityRng.NextUnitDouble() < 0.55
                                && wo.TargetEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
                            {
                                string defectType = wo.TargetSubsystem == WorkOrderSubsystem.NACELLE_HOUSING_SEAL
                                    ? "INCOMPLETE_SEAL"
                                    : (IsSensorOrControllerTemplate(wo.TemplateId)
                                        ? "UNCALIBRATED_SENSOR"
                                        : "IMPROPER_TORQUE_ALIGNMENT");
                                emitted.Add(new EventEnvelope(
                                    EventId: $"int-skill-def-{wo.WorkOrderId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                    TargetEntityId: wo.TargetEntityId,
                                    EventType: "INTERNAL_SKILL_LATENT_DEFECT",
                                    Severity: AlarmSeverity.INFO,
                                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                    AlarmCode: null,
                                    Summary: "Internal latent maintenance defect handoff.",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["workOrderId"] = wo.WorkOrderId,
                                        ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                                        ["defectType"] = defectType
                                    }));
                            }
                            else
                            {
                                bool equipDamage = (quality.Complexity == TaskComplexityTier.COMPLEX && quality.SkillGap > 0)
                                    || (quality.LowStaminaZoneActive && qualityRng.NextUnitDouble() >= 0.50);
                                orders[i] = wo with
                                {
                                    Status = WorkOrderStatus.ABORTED_FAILED,
                                    RemainingWorkTicks = 0,
                                    StatusReasonCode = equipDamage
                                        ? WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                                        : WorkOrderStatusReason.FAILED_CREW_FATIGUE,
                                    StatusReasonMetric = null
                                };
                                ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                                if (equipDamage)
                                {
                                    emitted.Add(new EventEnvelope(
                                        EventId: $"wo-fat-dmg-{wo.WorkOrderId}-t{input.Tick}",
                                        Tick: input.Tick,
                                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                        TargetEntityId: wo.TargetEntityId,
                                        EventType: "CREW_FATIGUE_EQUIPMENT_DAMAGE",
                                        Severity: AlarmSeverity.WARNING,
                                        Visibility: EventVisibility.PLAYER_SCADA,
                                        AlarmCode: "WO-302",
                                        Summary: $"{wo.TargetEntityId}: Workmanship incident. {wo.AssignedCrewName ?? wo.ResourceType.ToString()} damaged equipment during {wo.DisplayTitle ?? wo.WorkType.ToString()}. Order aborted.",
                                        Metadata: new Dictionary<string, string>
                                        {
                                            ["sensorSource"] = "Field Operations Safety & Quality Audit",
                                            ["workOrderId"] = wo.WorkOrderId,
                                            ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                                            ["crewStaminaPct"] = assignedFatigue.ToString("F1", CultureInfo.InvariantCulture)
                                        }));
                                    emitted.Add(new EventEnvelope(
                                        EventId: $"int-fat-dmg-{wo.WorkOrderId}-t{input.Tick}",
                                        Tick: input.Tick,
                                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                        TargetEntityId: wo.TargetEntityId,
                                        EventType: "INTERNAL_FATIGUE_EQUIPMENT_DAMAGE",
                                        Severity: AlarmSeverity.INFO,
                                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                        AlarmCode: null,
                                        Summary: "Internal equipment damage handoff.",
                                        Metadata: new Dictionary<string, string>
                                        {
                                            ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                                            ["healthPenaltyPct"] = "10.0"
                                        }));
                                }
                                else
                                {
                                    string alarmCode = quality.LowStaminaZoneActive && quality.SkillGap == 0 ? "WO-301" : "WO-303";
                                    string eventType = alarmCode == "WO-301" ? "WORK_ORDER_FAILED_FATIGUE" : "WORK_ORDER_FAILED_QUALITY";
                                    emitted.Add(new EventEnvelope(
                                        EventId: $"wo-qual-fail-{wo.WorkOrderId}-t{input.Tick}",
                                        Tick: input.Tick,
                                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                        TargetEntityId: wo.TargetEntityId,
                                        EventType: eventType,
                                        Severity: AlarmSeverity.WARNING,
                                        Visibility: EventVisibility.PLAYER_SCADA,
                                        AlarmCode: alarmCode,
                                        Summary: $"{wo.TargetEntityId}: Incomplete work. {wo.AssignedCrewName ?? wo.ResourceType.ToString()} unable to complete {wo.DisplayTitle ?? wo.WorkType.ToString()}; rework required.",
                                        Metadata: new Dictionary<string, string>
                                        {
                                            ["sensorSource"] = "Field Operations Safety & Quality Audit",
                                            ["workOrderId"] = wo.WorkOrderId,
                                            ["crewStaminaPct"] = assignedFatigue.ToString("F1", CultureInfo.InvariantCulture)
                                        }));
                                }
                                continue;
                            }
                        }
                    }

                    if (!skipXp)
                    {
                        AwardCrewExperienceAndCheckPromotion(
                            roster,
                            crewExperienceMap,
                            wo,
                            woTemplate?.TaskComplexityTier ?? TaskComplexityTier.INTERMEDIATE,
                            upgradeMods,
                            payrollMult,
                            input.Tick,
                            emitted);
                    }

                    bool isDeskCall = IsWeatherBureauForecastTemplate(wo.TemplateId);
                    var (demobTicks, returnTicks) = (debugForceCompleteAll || isDeskCall)
                        ? (0, 0)
                        : RollDemobAndReturnTicks(wo, _catalog, weather.RoadTransitMultiplier, input.Rng.DeriveSubstream($"demob-ret-{wo.WorkOrderId}"));

                    if (demobTicks > 0)
                    {
                        orders[i] = wo with
                        {
                            Status = WorkOrderStatus.DEMOBILIZING,
                            RemainingWorkTicks = 0,
                            RemainingDemobTicks = demobTicks,
                            RemainingReturnTicks = returnTicks
                        };
                        UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Packing Up / Demobilizing @ {wo.TargetEntityId}");
                    }
                    else if (returnTicks > 0)
                    {
                        orders[i] = wo with
                        {
                            Status = WorkOrderStatus.RETURNING,
                            RemainingWorkTicks = 0,
                            RemainingDemobTicks = 0,
                            RemainingReturnTicks = returnTicks
                        };
                        UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"En Route to Maintenance Bay (from {wo.TargetEntityId})");
                    }
                    else
                    {
                        orders[i] = wo with
                        {
                            Status = WorkOrderStatus.COMPLETED,
                            RemainingWorkTicks = 0,
                            RemainingDemobTicks = 0,
                            RemainingReturnTicks = 0
                        };
                        ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                    }

                    string lotoClearNote = wo.RequiresLoto
                        ? (demobTicks > 0
                            ? " Crew exited work zone; equipment pack-up and demobilization in progress."
                            : " All personnel and tools clear of work zone.")
                        : string.Empty;

                    var completedMeta = new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Field Maintenance Crew Completion Report",
                        ["workOrderId"] = wo.WorkOrderId,
                        ["templateId"] = wo.TemplateId ?? string.Empty,
                        ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                        ["workType"] = wo.WorkType.ToString(),
                        ["lotoScope"] = wo.LotoScope.ToString(),
                        ["costUsd"] = wo.UpfrontCostSettled ? "0" : wo.EstimatedCostUsd.ToString(CultureInfo.InvariantCulture),
                        ["resourceType"] = wo.ResourceType.ToString(),
                        ["priority"] = wo.Priority.ToString(),
                        ["crewStaminaPct"] = assignedFatigue.ToString("F1", CultureInfo.InvariantCulture)
                    };
                    if (!string.IsNullOrWhiteSpace(wo.TargetSensorId))
                    {
                        completedMeta["targetSensorId"] = wo.TargetSensorId;
                    }
                    if (!string.IsNullOrWhiteSpace(wo.TargetControllerModuleId))
                    {
                        completedMeta["targetControllerModuleId"] = wo.TargetControllerModuleId;
                    }
                    if (wo.UpfrontCostSettled)
                    {
                        completedMeta["upfrontCostSettled"] = "true";
                    }
                    if (wo.PhaseIndex.HasValue)
                    {
                        completedMeta["phaseIndex"] = wo.PhaseIndex.Value.ToString(CultureInfo.InvariantCulture);
                    }
                    if (wo.PhaseTotalCount.HasValue)
                    {
                        completedMeta["phaseTotalCount"] = wo.PhaseTotalCount.Value.ToString(CultureInfo.InvariantCulture);
                    }

                    if (IsSecurityDispatchTemplate(wo.TemplateId))
                    {
                        ExecuteSecurityDispatchCompletion(wo, world, input, emitted);
                    }
                    else if (isDeskCall)
                    {
                        emitted.Add(new EventEnvelope(
                            EventId: $"int-wx-fcst-req-{wo.WorkOrderId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                            TargetEntityId: "MET-001",
                            EventType: "INTERNAL_WEATHER_FORECAST_REQUESTED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: "Control-room request for NWS WFO 72-hour site weather forecast briefing.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["workOrderId"] = wo.WorkOrderId,
                                ["templateId"] = wo.TemplateId ?? string.Empty
                            }));
                    }
                    else if (string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
                    {
                        emitted.Add(new EventEnvelope(
                            EventId: $"bess-rfrh-done-{wo.WorkOrderId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                            TargetEntityId: wo.TargetEntityId,
                            EventType: "BESS_RACK_CELLS_REFRESHED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: $"{wo.TargetEntityId}: BESS rack LFP cell module refresh work order completed.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["workOrderId"] = wo.WorkOrderId,
                                ["rackId"] = wo.TargetEntityId
                            }));
                    }

                    if (string.Equals(wo.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(wo.MajorComponentName))
                    {
                        emitted.Add(new EventEnvelope(
                            EventId: $"rtrf-done-{wo.WorkOrderId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                            TargetEntityId: wo.TargetEntityId,
                            EventType: "TURBINE_RETROFIT_INSTALLED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: $"{wo.TargetEntityId}: OEM hardware retrofit {wo.MajorComponentName} installation completed.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["workOrderId"] = wo.WorkOrderId,
                                ["retrofitId"] = wo.MajorComponentName
                            }));
                    }

                    if (string.Equals(wo.TemplateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
                        && !isEmergencySafetyInspection)
                    {
                        ExecutePerAssetPostIncidentSurvey(orders, i, world, weather, input.Tick, ref orderIndex, emitted);
                    }

                    string completionCostPart = wo.EstimatedCostUsd > 0.0
                        ? (wo.UpfrontCostSettled
                            ? $" (${wo.EstimatedCostUsd:N0}, paid upfront)"
                            : $" (${wo.EstimatedCostUsd:N0})")
                        : string.Empty;

                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-done-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "WORK_ORDER_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-200",
                        Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Crew"} completed {wo.DisplayTitle ?? wo.WorkType.ToString()}{completionCostPart}.{lotoClearNote}",
                        Metadata: completedMeta));

                    if (wo.RequiresLoto && demobTicks <= 0)
                    {
                        emitted.Add(new EventEnvelope(
                            EventId: $"loto-clear-ready-{wo.WorkOrderId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                            TargetEntityId: wo.TargetEntityId,
                            EventType: "WORK_ORDER_CREW_CLEAR",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "LOTO-102",
                            Summary: $"{wo.TargetEntityId}: Crew signed off and clear of hazard zone ({wo.WorkOrderId}). Zero personnel in LOTO zone.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Field Crew Safety Tag / Site LOTO Registry",
                                ["workOrderId"] = wo.WorkOrderId
                            }));
                    }
                }
                else
                {
                    bool isBessOverhaul = string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase);
                    int? nextPhaseIndex = wo.PhaseIndex ?? (isBessOverhaul ? 1 : null);
                    int? nextPhaseTotal = wo.PhaseTotalCount ?? (isBessOverhaul ? 2 : null);
                    if (isBessOverhaul)
                    {
                        var rfrhTpl = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
                        int totalDur = rfrhTpl is not null
                            ? DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(rfrhTpl.WorkDurationTicks, wo.Priority)
                            : 8640;
                        int halfDur = Math.Max(1, totalDur / 2);
                        int desiredPhase = remaining <= halfDur ? 2 : 1;
                        if (nextPhaseIndex != desiredPhase)
                        {
                            nextPhaseIndex = desiredPhase;
                            nextPhaseTotal = 2;
                            string phaseTask = desiredPhase == 1
                                ? $"Phase 1/2: Damaged Rack Removal & Disposal @ {wo.TargetEntityId}"
                                : $"Phase 2/2: Replacement Install, Commissioning & 45% Bank Equalization @ {wo.TargetEntityId}";
                            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, phaseTask);
                        }
                    }

                    orders[i] = wo with
                    {
                        RemainingWorkTicks = remaining,
                        PhaseIndex = nextPhaseIndex,
                        PhaseTotalCount = nextPhaseTotal
                    };
                }
                continue;
            }

            // 3F. DEMOBILIZING: Crew exited work zone (PACS Exit logged, repair applied) and is packing up tools/equipment before rolling back.
            // Removing LOTO in this window triggers an escalating non-injury, non-damage OSHA Procedural Violation ($15k -> $30k -> $50k).
            if (wo.Status == WorkOrderStatus.DEMOBILIZING)
            {
                if (wo.RequiresLoto
                    && !wo.OshaProceduralViolationLogged
                    && !IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid))
                {
                    HandleOshaProceduralLotoViolation(
                        wo,
                        input.Tick,
                        currentDay,
                        oshaViolationDays,
                        emitted,
                        ref pendingFine);
                    wo = wo with { OshaProceduralViolationLogged = true };
                    orders[i] = wo;
                }

                int remDemob = Math.Max(0, wo.RemainingDemobTicks - stepMinutes);
                if (remDemob > 0)
                {
                    orders[i] = wo with { RemainingDemobTicks = remDemob };
                    continue;
                }

                // Pack-up finished -> crew is now EN ROUTE back to maintenance bay; LOTO is now safe to remove!
                if (wo.RemainingReturnTicks > 0)
                {
                    orders[i] = wo with { Status = WorkOrderStatus.RETURNING, RemainingDemobTicks = 0 };
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"En Route to Maintenance Bay (from {wo.TargetEntityId})");
                }
                else
                {
                    orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingDemobTicks = 0, RemainingReturnTicks = 0 };
                    ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                }

                if (wo.EmergencyAgency == EmergencyAgencyType.FIRE)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"fire-rel-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "FIRE_SCENE_RELEASED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "FIRE-100",
                        Summary: $"{wo.TargetEntityId}: Fire apparatus demobilized and released scene. Safe for operator post-incident inspection and maintenance crews.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Fire Department Incident Command",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                }

                if (wo.RequiresLoto)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"loto-clear-ready-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "WORK_ORDER_CREW_CLEAR",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-102",
                        Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Crew"} completed demobilization and departed site ({wo.WorkOrderId}). Zero personnel in LOTO zone.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Field Crew Safety Tag / Site LOTO Registry",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                }
                continue;
            }

            // 3G. RETURNING: Crew is en route back to the maintenance bay / depot. LOTO removal is 100% safe here.
            if (wo.Status == WorkOrderStatus.RETURNING)
            {
                int remReturn = Math.Max(0, wo.RemainingReturnTicks - stepMinutes);
                if (remReturn > 0)
                {
                    orders[i] = wo with { RemainingReturnTicks = remReturn };
                    continue;
                }

                bool abortedReturn = wo.StatusReasonCode is WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION
                    or WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                    or WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD;
                orders[i] = wo with
                {
                    Status = abortedReturn ? WorkOrderStatus.ABORTED_FAILED : WorkOrderStatus.COMPLETED,
                    RemainingReturnTicks = 0
                };
                ReleaseAssignedCrew(roster, wo, completedWork: !abortedReturn, input.Tick, emitted);
                continue;
            }
        }

        // Stamp monotonic ArrivalSequence + CreatedAtTick on newly created orders and allocate sequential unit callsigns
        // (PLT-01, EXT-01, CPX-01, PD-01, FD-01, EMS-01, SAR-01) once a unit is assigned to execute (null = Pending).
        long nextArrivalSeq = orders.Count > 0 ? orders.Max(static o => o.ArrivalSequence) : 0L;
        for (int i = 0; i < orders.Count; i++)
        {
            var wo = orders[i];
            bool changed = false;
            if (wo.ArrivalSequence <= 0)
            {
                wo = wo with { CreatedAtTick = input.Tick, ArrivalSequence = ++nextArrivalSeq };
                changed = true;
            }

            if (!wo.IsMasterWorkOrder
                && string.IsNullOrWhiteSpace(wo.AssignedUnitCallsign)
                && (!string.IsNullOrWhiteSpace(wo.AssignedCrewId) || wo.Status == WorkOrderStatus.IN_PROGRESS))
            {
                string callsign = DispatchPricingPolicy.AllocateNextUnitCallsign(wo, orders);
                wo = wo with { AssignedUnitCallsign = callsign };
                changed = true;
            }

            if (changed)
            {
                orders[i] = wo;
            }
        }

        // Retain ALL active (non-terminal) work orders unconditionally so Plant-Wide sweeps (>35 orders) never truncate active tickets;
        // bound only terminal (completed/cancelled/aborted) history.
        if (orders.Count > 35)
        {
            static bool IsTerminalWorkOrder(WorkOrderRecord o) =>
                o.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;

            var activeOrders = orders.Where(static o => !IsTerminalWorkOrder(o)).ToList();
            var terminalOrders = orders
                .Where(IsTerminalWorkOrder)
                .OrderByDescending(static o => o.ArrivalSequence)
                .Take(25);
            orders = activeOrders.Concat(terminalOrders).ToList();
        }

        int activeCount = orders.Count(static o => o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED));
        int activeEmergencyDispatches = orders.Count(static o =>
            (o.ResourceType == DispatchResourceType.EMERGENCY_SERVICES || o.WorkType == WorkOrderType.EMERGENCY_RESCUE_RESPONSE)
            && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED));
        int remoteActiveCount = orders.Count(static o =>
            string.Equals(o.AssignedCrewId, "remote-ems-pool", StringComparison.OrdinalIgnoreCase)
            && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED));

        // Keep Remote Emergency Services pool entry synced with live active concurrent count.
        for (int r = 0; r < roster.Count; r++)
        {
            if (roster[r].IsRemoteMutualAid)
            {
                roster[r] = roster[r] with
                {
                    ActiveConcurrentRemoteCount = remoteActiveCount,
                    Status = remoteActiveCount > 0 ? CrewOperationalStatus.EMERGENCY : CrewOperationalStatus.NOMINAL,
                    CurrentTaskSummary = remoteActiveCount > 0
                        ? $"{remoteActiveCount} mutual-aid unit(s) active • Next ETA ~{DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(remoteActiveCount, weather.RoadTransitMultiplier)} min"
                        : $"Regional mutual aid standby • Next ETA ~{DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(0, weather.RoadTransitMultiplier)} min"
                };
            }
        }

        // Roll up any BL-051 Tier-1 Plant-Wide Master Work Orders from their linked child tickets.
        SyncPlantWideMasterWorkOrders(orders);

        // BL-080 / BL-081: Deterministically classify typed StatusReasonCode & non-LOTO/non-ETA StatusReasonMetric on every active order.
        int effectiveHoldMinutes = 0;
        ClassifyActiveWorkOrderStatusReasons(
            orders,
            world,
            turbines,
            electricalAssets,
            roster,
            shipments,
            cranes,
            clearWeather,
            otherWarningOrCriticalActive,
            plantEmergencyActive,
            effectiveHoldMinutes);

        // BL-112: Apply chronic-overwork spikes from exhaustion/preemption events, then advance hidden burnout & daily resignation rolls.
        ApplyBurnoutSpikesFromEvents(crewBurnoutMap, roster, emitted, 0, upgradeMods);
        AdvanceCrewBurnoutAndResignations(
            roster,
            orders,
            crewBurnoutMap,
            crewExperienceMap,
            weather,
            upgradeMods,
            stepMinutes,
            currentDay,
            input.Tick,
            input.Rng,
            emitted,
            ref pendingCrewResignation);

        int nominalPlantSlots = roster.Count(static c =>
            c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
            && c.Status == CrewOperationalStatus.NOMINAL);
        double avgPlantFatigue = roster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
            .Select(static c => c.FatiguePct)
            .DefaultIfEmpty(Math.Clamp(prev.CrewFatiguePct + fatigueDelta, 0.0, 100.0))
            .Average();

        // Prune false dispatch & OSHA procedural violation history older than 30 days.
        falseDispatchDays = falseDispatchDays.Where(d => d >= currentDay - FalseDispatchRollingWindowDays).ToList();
        oshaViolationDays = oshaViolationDays.Where(d => d >= currentDay - FalseDispatchRollingWindowDays).ToList();

        var nextWork = prev with
        {
            Tick = input.Tick,
            CrewFatiguePct = Math.Round(Math.Clamp(avgPlantFatigue, 0.0, 100.0), 1),
            AvailableCrewSlots = nominalPlantSlots,
            ActiveWorkOrderCount = activeCount,
            ActiveEmergencyDispatchCount = activeEmergencyDispatches,
            WorkOrders = orders,
            InjuredCrewCount = injuredCrewCount,
            InjuredCrewRecoveryTicksRemaining = injuredRecoveryTicks,
            CrewRoster = roster,
            MaxHireablePlantCrews = effectiveMaxPlantCrews,
            RemoteEmergencyActiveCount = remoteActiveCount,
            FalseEmergencyDispatchDays = falseDispatchDays,
            PendingAuthorityFine = pendingFine,
            PartsShipments = shipments,
            CraneBookings = cranes,
            ActiveConstructionProject = activeConstruction,
            ActiveSubstationUpgrade = activeSubstationUpgrade,
            ActiveBessConstructionProject = activeBessConstruction,
            OshaProceduralViolationDays = oshaViolationDays,
            ActivePlantUpgrades = activePlantUpgrades,
            PendingCrewResignation = pendingCrewResignation,
            OpenPositionPostings = openPostings
        };

        var nextWorkInternal = new WorkEmergencyInternalState(crewBurnoutMap, crewExperienceMap);

        return Task.FromResult(new EngineTickOutput(
            ModuleId: ModuleId,
            OwnerEngine: EngineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            StatePatch: world => world with
            {
                WorkEmergency = nextWork,
                DomainInternal = world.SafeDomainInternal with
                {
                    Tick = input.Tick,
                    WorkEmergency = nextWorkInternal
                }
            },
            EmittedEvents: emitted));
    }

}
