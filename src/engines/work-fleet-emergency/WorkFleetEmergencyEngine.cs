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
public sealed class WorkFleetEmergencyEngine : ISimulationEngine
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
    public const double StandbyFatigueRecoveryPerMin = 50.0 / (5.0 * 1440.0);              // 1x: +50% over 5 days on standby (plant crews)
    public const double ContractorStandbyFatigueRecoveryPerMin = StandbyFatigueRecoveryPerMin * 2.5; // 2.5x: +50% over 2 days on standby (contractors)
    public const double CrewRestFatigueRecoveryPerMin = StandbyFatigueRecoveryPerMin * 5.0;          // 5x: +50% over 24h mandatory plant rest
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
        bool debugForceCompleteAll = false;
        var shipments = prev.SafePartsShipments.ToList();
        var cranes = prev.SafeCraneBookings.ToList();
        var activeConstruction = prev.ActiveConstructionProject;
        var activeSubstationUpgrade = prev.ActiveSubstationUpgrade;
        var activeBessConstruction = prev.ActiveBessConstructionProject;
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

        // Advance per-crew cool-downs, passive rest recovery, and weather-hold availability.
        AdvanceCrewRosterStates(roster, weather, injuredCrewCount, stepMinutes, input.Tick, emitted);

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
                            if (ord.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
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
                HandleHirePlantCrew(input, world, effectiveMaxPlantCrews, roster, emitted);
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

            if (cmd.CommandType == CommandType.EXPEDITE_WORK_ORDER)
            {
                HandleExpediteWorkOrder(cmd, input, orders, shipments, emitted);
                continue;
            }

            if (cmd.CommandType == CommandType.ORDER_TURBINE_RETROFIT
                && !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
                && cmd.Payload.TryGetValue("retrofitId", out string? rawRetrofitId))
            {
                var spec = TurbineRetrofitCatalog.Find(rawRetrofitId);
                var targetUnit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, cmd.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                if (spec is not null
                    && targetUnit is not null
                    && !targetUnit.HasRetrofit(spec.RetrofitId)
                    && !orders.Any(w =>
                        string.Equals(w.TargetEntityId, targetUnit.TurbineId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(w.MajorComponentName, spec.RetrofitId, StringComparison.OrdinalIgnoreCase)
                        && w.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED))
                {
                    orderIndex++;
                    string woId = $"MNT-RTRF-{targetUnit.TurbineId}-{orderIndex:D3}";
                    int leadTicks = Math.Max(30, 180);
                    orders.Add(new WorkOrderRecord(
                        WorkOrderId: woId,
                        TargetEntityId: targetUnit.TurbineId,
                        TargetSubsystem: WorkOrderSubsystem.CMS_ANCILLARY,
                        WorkType: WorkOrderType.PREVENTIVE,
                        SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                        Status: WorkOrderStatus.SCHEDULED,
                        RequiresLoto: true,
                        RemainingWorkTicks: spec.WorkDurationTicks,
                        EstimatedCostUsd: spec.CapexUsd,
                        ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                        Priority: DispatchPriority.NORMAL,
                        EmergencyAgency: EmergencyAgencyType.NONE,
                        EmergencyRole: EmergencyUnitRole.NONE,
                        TemplateId: "ec-turbine-oem-retrofit",
                        DisplayTitle: $"OEM Retrofit: {spec.DisplayName}",
                        ScheduledArrivalTick: input.Tick + leadTicks,
                        LotoScope: LotoScope.TURBINE,
                        BaseCostUsd: spec.CapexUsd,
                        MajorComponentName: spec.RetrofitId,
                        TargetTier: DispatchTargetTier.ASSET_LOCATION,
                        ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                        JobActionType: DispatchJobActionType.SERV,
                        CreatedAtTick: input.Tick,
                        ArrivalSequence: orderIndex));

                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-rtrf-queued-{woId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: targetUnit.TurbineId,
                        EventType: "WORK_ORDER_CREATED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-100",
                        Summary: $"{targetUnit.TurbineId}: Ordered OEM Hardware Retrofit [{spec.DisplayName}] (${spec.CapexUsd:N0}, LOTO required, WO {woId}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["workOrderId"] = woId,
                            ["retrofitId"] = spec.RetrofitId
                        }));
                }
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
        foreach (var ev in input.IncomingEvents.Where(e => e.Tick == input.Tick && e.Metadata is not null))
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
                && string.Equals(wCat, "CREW_OPS_FRICTION", StringComparison.OrdinalIgnoreCase))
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
        AdvanceLogisticsAndCranes(shipments, cranes, orders, weather, stepMinutes, input.Tick, emitted);

        // 1C. Advance BL-041 4-Stage Phased Construction, 3-Day BESS Rack Construction, & Substation Tier Upgrade projects,
        //     and synchronize BL-050 Capital Expansion Master & Per-Phase Work Orders in the Work Orders list.
        if (!plantEmergencyActive)
        {
            AdvanceConstructionProject(ref activeConstruction, turbines, electricalAssets, weather, cranes, input.Tick, emitted);
            AdvanceSubstationUpgrade(ref activeSubstationUpgrade, electricalAssets, mapMaxPads, _activeMap?.StartingTurbineCount, input.Tick, emitted, ref effectiveMaxPlantCrews);
            AdvanceBessConstructionProject(ref activeBessConstruction, world.PlantBessGrid, electricalAssets, stepMinutes, input.Tick, emitted);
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

            orders.Add(new WorkOrderRecord(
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
                LotoScope: LotoScope.TURBINE));

            if (lotoReady)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-rc-start-{woId}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "ROUTINE_INSPECTION_STARTED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "MAINT-102",
                    Summary: $"{turbine.TurbineId}: Unit parked and LOTO verified in clear weather. Routine {kindLabel} started (${RoutineComplianceBaseCostUsd:N0}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "On-Site Maintenance Crew Dispatch",
                        ["workOrderId"] = woId
                    }));
            }
            else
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
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED or WorkOrderStatus.EMERGENCY_HOLD)
            {
                continue;
            }
            if (wo.IsCapitalExpansion || wo.IsMasterWorkOrder)
            {
                continue;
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
                    orders[i] = wo with { Status = WorkOrderStatus.IN_PROGRESS, RemainingTravelTicks = 0 };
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
                && !IsLocationLotoReady(wo, targetTurbine, targetElec))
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
                orders.Add(new WorkOrderRecord(
                    WorkOrderId: rescueId,
                    TargetEntityId: wo.TargetEntityId,
                    TargetSubsystem: wo.TargetSubsystem,
                    WorkType: WorkOrderType.EMERGENCY_RESCUE_RESPONSE,
                    SchedulingMode: WorkSchedulingMode.EMERGENCY_EXPEDITED,
                    Status: WorkOrderStatus.IN_PROGRESS,
                    RequiresLoto: false,
                    RemainingWorkTicks: 6,
                    EstimatedCostUsd: 0.0,
                    ResourceType: DispatchResourceType.EMERGENCY_SERVICES,
                    Priority: DispatchPriority.EMERGENCY,
                    EmergencyAgency: rescueAgency,
                    EmergencyRole: rescueRole,
                    DisplayTitle: "Emergency Rescue & Scene Stabilization",
                    LotoScope: LotoScope.NONE));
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
            if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW)
            {
                bool ready = IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid);
                if (ready)
                {
                    orders[i] = wo with
                    {
                        Status = (!isRoutineOrder || (clearWeather && !otherWarningOrCriticalActive))
                            ? WorkOrderStatus.QUEUED
                            : WorkOrderStatus.WAITING_WEATHER_GATE
                    };
                }
                continue;
            }

            if (wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
            {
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
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Safety Inspection En Route: {firstZone.DisplayLabel} (1/{zones.Length})");
                }
                else
                {
                    orders[i] = wo with { Status = WorkOrderStatus.IN_PROGRESS };
                    string activeVerb = wo.RequiresVehicleExit ? "Working" : "On Site";
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"{activeVerb}: {wo.DisplayTitle ?? wo.WorkType.ToString()} @ {wo.TargetEntityId}");
                }

                // Only field-entry jobs where crews exit vehicles into enclosed/PACS areas trigger PACS entry alarms.
                if (wo.RequiresVehicleExit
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
                orders[i] = wo with { Status = WorkOrderStatus.IN_PROGRESS };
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
                int remaining = Math.Max(0, wo.RemainingWorkTicks - stepMinutes);
                if (remaining == 0)
                {
                    double assignedFatigue = roster.FirstOrDefault(c => string.Equals(c.CrewId, wo.AssignedCrewId, StringComparison.OrdinalIgnoreCase))?.FatiguePct ?? prev.CrewFatiguePct;

                    if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES || wo.WorkType == WorkOrderType.EMERGENCY_RESCUE_RESPONSE)
                    {
                        orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0 };
                        ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                        string agencyCode = wo.EmergencyAgency switch
                        {
                            EmergencyAgencyType.FIRE => "FIRE-100",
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

                    // BL-044: Low-stamina task failure & accidental equipment damage risk curve (identical for Plant Crews & External Contractors).
                    // Strictly 0% risk when crew stamina > 20%; escalates from 2% at 20% to 25% at 0% stamina.
                    if (wo.ResourceType is DispatchResourceType.PLANT_WORKFORCE or DispatchResourceType.EXTERNAL_CONTRACTOR
                        && assignedFatigue <= 20.0
                        && !IsWeatherBureauForecastTemplate(wo.TemplateId))
                    {
                        double failProb = ComputeLowStaminaFailureProbability(assignedFatigue);
                        var staminaRng = input.Rng.DeriveSubstream($"crew-stamina-fail-{wo.WorkOrderId}");
                        if (staminaRng.NextUnitDouble() < failProb)
                        {
                            bool equipDamage = staminaRng.NextUnitDouble() >= 0.50;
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
                                    Summary: $"{wo.TargetEntityId}: Fatigue incident. {wo.AssignedCrewName ?? wo.ResourceType.ToString()} ({assignedFatigue:F0}% stamina) damaged equipment during {wo.DisplayTitle ?? wo.WorkType.ToString()}. Order aborted.",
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
                                    Summary: "Internal fatigue equipment damage handoff.",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                                        ["healthPenaltyPct"] = "10.0"
                                    }));
                            }
                            else
                            {
                                emitted.Add(new EventEnvelope(
                                    EventId: $"wo-fat-fail-{wo.WorkOrderId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                    TargetEntityId: wo.TargetEntityId,
                                    EventType: "WORK_ORDER_FAILED_FATIGUE",
                                    Severity: AlarmSeverity.WARNING,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: "WO-301",
                                    Summary: $"{wo.TargetEntityId}: Failed dispatch. {wo.AssignedCrewName ?? wo.ResourceType.ToString()} ({assignedFatigue:F0}% stamina) unable to complete {wo.DisplayTitle ?? wo.WorkType.ToString()}.",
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
                        ["costUsd"] = wo.EstimatedCostUsd.ToString(CultureInfo.InvariantCulture),
                        ["resourceType"] = wo.ResourceType.ToString(),
                        ["priority"] = wo.Priority.ToString(),
                        ["crewStaminaPct"] = assignedFatigue.ToString("F1", CultureInfo.InvariantCulture)
                    };
                    if (!string.IsNullOrWhiteSpace(wo.TargetSensorId))
                    {
                        completedMeta["targetSensorId"] = wo.TargetSensorId;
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

                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-done-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "WORK_ORDER_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-200",
                        Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Crew"} completed {wo.DisplayTitle ?? wo.WorkType.ToString()} ({wo.TargetSubsystem}, ${wo.EstimatedCostUsd:N0}).{lotoClearNote}",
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
                    orders[i] = wo with { RemainingWorkTicks = remaining };
                }
                continue;
            }

            // 3F. DEMOBILIZING: Crew exited work zone (PACS Exit logged, repair applied) and is packing up tools/equipment before rolling back.
            // Removing LOTO in this window triggers an escalating non-injury, non-damage OSHA Procedural Violation ($15k -> $30k -> $50k).
            if (wo.Status == WorkOrderStatus.DEMOBILIZING)
            {
                if (wo.RequiresLoto
                    && !wo.OshaProceduralViolationLogged
                    && !IsLocationLotoReady(wo, targetTurbine, targetElec))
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

        // Keep active orders + recent completed/cancelled/aborted orders bounded (newest first).
        if (orders.Count > 35)
        {
            orders = orders
                .OrderByDescending(static o => o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED))
                .ThenByDescending(static o => o.ArrivalSequence)
                .Take(35)
                .ToList();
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
            OshaProceduralViolationDays = oshaViolationDays
        };

        return Task.FromResult(new EngineTickOutput(
            ModuleId: ModuleId,
            OwnerEngine: EngineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            StatePatch: world => world with { WorkEmergency = nextWork },
            EmittedEvents: emitted));
    }

    private void IngestDispatchCommand(
        CommandEnvelope cmd,
        EngineTickInput input,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<CrewUnitState> roster,
        List<PartsShipmentRecord> shipments,
        List<CraneBookingRecord> cranes,
        List<EventEnvelope> emitted,
        int currentDay,
        int stepMinutes,
        bool clearWeather,
        bool otherWarningOrCriticalActive,
        ref int orderIndex,
        ref double fatigueDelta)
    {
        string rawTargetId = cmd.TargetEntityId!.Trim();
        cmd.Payload.TryGetValue("templateId", out string? templateId);
        var template = DispatchCatalog.FindTemplate(templateId, _catalog);

        // BL-051: Tier-1 Plant-Wide tickets ALWAYS expand into a live Master Work Order + linked child tickets for every unit/zone!
        if (template is not null
            && !string.IsNullOrWhiteSpace(template.PlantWideChildTemplateId)
            && !cmd.Payload.ContainsKey("parentWorkOrderId"))
        {
            var childTargets = ResolvePlantWideChildTargets(template, weather.SiteAccessMode, turbines);
            if (childTargets.Count == 0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-pw-empty-{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "SITE-WIDE",
                    EventType: "WORK_ORDER_REJECTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-202",
                    Summary: $"SITE-WIDE: Dispatch '{template.DisplayName}' rejected. No commissioned target units on site."));
                return;
            }

            string masterId = GenerateWorkOrderId(template.EffectiveWorkOrderTypeCode, template.EffectiveWorkOrderRoleCode, "SITE", orders, ref orderIndex);
            var masterPriority = cmd.Payload.TryGetValue("dispatchPriority", out var mPriRaw)
                && Enum.TryParse<DispatchPriority>(mPriRaw, true, out var mPri)
                ? mPri
                : DispatchPriority.SCHEDULE;

            orders.Add(new WorkOrderRecord(
                WorkOrderId: masterId,
                TargetEntityId: "SITE-WIDE",
                TargetSubsystem: template.MappedSubsystem,
                WorkType: template.MappedWorkType,
                SchedulingMode: masterPriority == DispatchPriority.EMERGENCY ? WorkSchedulingMode.EMERGENCY_EXPEDITED : WorkSchedulingMode.PLANNED_WINDOW,
                Status: masterPriority == DispatchPriority.SCHEDULE ? WorkOrderStatus.SCHEDULED : WorkOrderStatus.QUEUED,
                RequiresLoto: template.RequiresLoto,
                RemainingWorkTicks: template.WorkDurationTicks * childTargets.Count,
                EstimatedCostUsd: 0.0,
                ResourceType: template.ResourceType,
                Priority: masterPriority,
                TemplateId: template.TemplateId,
                DisplayTitle: $"{template.DisplayName} [0/{childTargets.Count} Done]",
                AssignedCrewName: $"{DispatchOrderTemplate.FormatResponderGroupLabel(template.EffectiveResponderGroup)} ({childTargets.Count} tickets)",
                TargetTier: DispatchTargetTier.PLANT_WIDE,
                ResponderGroup: template.EffectiveResponderGroup,
                JobActionType: template.EffectiveJobActionType,
                IsMasterWorkOrder: true,
                PhaseTotalCount: childTargets.Count));

            for (int ci = 0; ci < childTargets.Count; ci++)
            {
                var childPayload = new Dictionary<string, string>(cmd.Payload, StringComparer.OrdinalIgnoreCase)
                {
                    ["templateId"] = template.PlantWideChildTemplateId!,
                    ["parentWorkOrderId"] = masterId,
                    ["targetTier"] = nameof(DispatchTargetTier.ASSET_LOCATION),
                    ["responderGroup"] = template.EffectiveResponderGroup.ToString(),
                    ["jobActionType"] = template.EffectiveJobActionType.ToString()
                };
                var childCmd = cmd with
                {
                    CommandId = $"{cmd.CommandId}-c{ci + 1}",
                    TargetEntityId = childTargets[ci],
                    Payload = childPayload
                };
                IngestDispatchCommand(
                    childCmd, input, weather, turbines, electricalAssets, orders, roster, shipments, cranes,
                    emitted, currentDay, stepMinutes, clearWeather, otherWarningOrCriticalActive, ref orderIndex, ref fatigueDelta);
            }

            emitted.Add(new EventEnvelope(
                EventId: $"wo-mstr-{masterId}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SITE-WIDE",
                EventType: "WORK_ORDER_CREATED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-100",
                Summary: $"SITE-WIDE: Dispatched Master Ticket {masterId} ({template.DisplayName}) with {childTargets.Count} linked child tickets ({string.Join(", ", childTargets.Take(6))}{(childTargets.Count > 6 ? ", ..." : "")}).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "CMMS Hierarchy Dispatch Console",
                    ["workOrderId"] = masterId
                }));
            return;
        }

        var bessRacks = input.ReadOnlyWorld.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        var location = DispatchCatalog.FindLocation(rawTargetId, turbines, _catalog, weather.SiteAccessMode, bessRacks);
        string targetId = location?.LocationId ?? rawTargetId.ToUpperInvariant();

        var resourceType = template?.ResourceType
            ?? (cmd.Payload.TryGetValue("resourceType", out var rawRes) && Enum.TryParse<DispatchResourceType>(rawRes, true, out var parsedRes)
                ? parsedRes
                : (cmd.CommandType == CommandType.DISPATCH_EMERGENCY_SERVICE
                    ? DispatchResourceType.EMERGENCY_SERVICES
                    : DispatchResourceType.PLANT_WORKFORCE));

        bool hasExplicitPriority = cmd.Payload.TryGetValue("dispatchPriority", out string? rawPri)
            && Enum.TryParse<DispatchPriority>(rawPri, true, out var explicitPriority);

        var priority = resourceType == DispatchResourceType.EMERGENCY_SERVICES
            ? DispatchPriority.EMERGENCY
            : (hasExplicitPriority
                ? (Enum.TryParse<DispatchPriority>(rawPri, true, out var p) ? p : DispatchPriority.NORMAL)
                : (cmd.Payload.TryGetValue("schedulingMode", out var smRaw)
                   && string.Equals(smRaw, nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED), StringComparison.OrdinalIgnoreCase)
                    ? DispatchPriority.EMERGENCY
                    : DispatchPriority.NORMAL));

        var subsystem = template?.MappedSubsystem
            ?? (cmd.Payload.TryGetValue("targetSubsystem", out string? rawSub)
                && Enum.TryParse<WorkOrderSubsystem>(rawSub, true, out var parsedSub)
                ? parsedSub
                : WorkOrderSubsystem.YAW_TOWER_NACELLE);

        var workType = template?.MappedWorkType
            ?? (cmd.CommandType == CommandType.BOOK_INSPECTION_SERVICE
                ? WorkOrderType.LONGEVITY_INSPECTION
                : (cmd.CommandType == CommandType.DISPATCH_EMERGENCY_SERVICE
                    ? WorkOrderType.EMERGENCY_RESCUE_RESPONSE
                    : (cmd.Payload.TryGetValue("workType", out string? rawType)
                        && Enum.TryParse<WorkOrderType>(rawType, true, out var parsedType)
                        ? parsedType
                        : WorkOrderType.CORRECTIVE)));

        var emergencyAgency = template?.EmergencyAgency
            ?? (cmd.Payload.TryGetValue("emergencyAgency", out var rawAg) && Enum.TryParse<EmergencyAgencyType>(rawAg, true, out var parsedAg)
                ? parsedAg
                : EmergencyAgencyType.NONE);

        var emergencyRole = template?.EmergencyRole
            ?? (cmd.Payload.TryGetValue("emergencyRole", out var rawRole) && Enum.TryParse<EmergencyUnitRole>(rawRole, true, out var parsedRole)
                ? parsedRole
                : EmergencyUnitRole.NONE);

        var mode = priority switch
        {
            DispatchPriority.EMERGENCY => WorkSchedulingMode.EMERGENCY_EXPEDITED,
            DispatchPriority.SCHEDULE => WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
            _ => cmd.Payload.TryGetValue("schedulingMode", out var rawMode) && Enum.TryParse<WorkSchedulingMode>(rawMode, true, out var pm)
                ? pm
                : WorkSchedulingMode.PLANNED_WINDOW
        };

        var targetTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, targetId, StringComparison.OrdinalIgnoreCase));
        var targetElec = ResolveElectricalAssetForTarget(electricalAssets, targetId);

        LotoScope lotoScope = LotoScope.NONE;
        bool requiresLoto = false;
        bool templateRequiresLoto = template?.RequiresLoto ?? true;
        if (templateRequiresLoto && resourceType != DispatchResourceType.EMERGENCY_SERVICES && workType != WorkOrderType.EMERGENCY_RESCUE_RESPONSE)
        {
            if (targetTurbine is not null && WorkOrderPolicy.RequiresTurbineLoto(subsystem, workType))
            {
                requiresLoto = true;
                lotoScope = LotoScope.TURBINE;
            }
            else if (targetElec is not null || location?.LotoScope == LotoScope.ELECTRICAL_ASSET)
            {
                requiresLoto = true;
                lotoScope = LotoScope.ELECTRICAL_ASSET;
            }
        }

        bool isRoutineCompliance = workType == WorkOrderType.ROUTINE_COMPLIANCE;
        bool requiresVehicleExit = template?.RequiresVehicleExit
            ?? (resourceType != DispatchResourceType.EMERGENCY_SERVICES
                && workType != WorkOrderType.EMERGENCY_RESCUE_RESPONSE
                && !IsWeatherBureauForecastTemplate(templateId));
        double stagingDelayMultiplier = template?.EffectiveStagingDelayMultiplier ?? 1.0;

        int baseTicks = template?.WorkDurationTicks ?? workType switch
        {
            WorkOrderType.LONGEVITY_INSPECTION => 4,
            WorkOrderType.PREVENTIVE => 5,
            WorkOrderType.ROUTINE_COMPLIANCE => 5,
            WorkOrderType.EMERGENCY_SAFETY_INSPECTION => 3,
            WorkOrderType.MAJOR_COMPONENT_SWAP => 8,
            WorkOrderType.EMERGENCY_RESCUE_RESPONSE => 5,
            _ => 6
        };
        bool isSentryOrder = string.Equals(templateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
        bool keepFixedDuration = workType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION || isSentryOrder;
        int durationTicks = keepFixedDuration
            ? baseTicks
            : (priority == DispatchPriority.EMERGENCY && resourceType != DispatchResourceType.EMERGENCY_SERVICES
                ? DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(baseTicks, DispatchPriority.EMERGENCY)
                : baseTicks);

        // Determine scheduled lead days (3–10 days) early so sliding scheduled discount applies accurately.
        int scheduledLeadDays = DispatchPricingPolicy.MinScheduledLeadDays;
        if (cmd.Payload.TryGetValue("scheduledLeadDays", out var rawLeadDays) && int.TryParse(rawLeadDays, out int parsedLeadDays))
        {
            scheduledLeadDays = Math.Clamp(parsedLeadDays, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
        }

        double baseCostForRecord = template?.BaseCostUsd ?? workType switch
        {
            WorkOrderType.LONGEVITY_INSPECTION => 1_125.0,
            WorkOrderType.PREVENTIVE => 1_625.0,
            WorkOrderType.ROUTINE_COMPLIANCE => RoutineComplianceBaseCostUsd,
            WorkOrderType.EMERGENCY_SAFETY_INSPECTION => RoutineComplianceBaseCostUsd * EmergencySafetyMultiplier,
            WorkOrderType.MAJOR_COMPONENT_SWAP => 21_250.0,
            _ => 3_000.0
        };

        // Cost computation: Emergency Services are ALWAYS $0!
        double finalCost;
        string costNote = string.Empty;
        if (resourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            finalCost = 0.0;
            costNote = " [FREE Public Emergency Service]";
        }
        else if (string.Equals(templateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
        {
            var matchedRack = bessRacks.FirstOrDefault(r => string.Equals(r.RackId, targetId, StringComparison.OrdinalIgnoreCase))
                ?? bessRacks.OrderBy(static r => r.CellHealthPct).FirstOrDefault();
            double initialRackCapex = matchedRack is not null && matchedRack.InitialCapexUsd > 0.0
                ? matchedRack.InitialCapexUsd
                : (_activeMap?.SafeBessExpansionSlots.FirstOrDefault() is { } firstSlot
                    ? ExpansionPricingPolicy.ComputeBessRackCapexUsd(firstSlot, _activeMap)
                    : 1_300_000.0);
            finalCost = ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(initialRackCapex);
            costNote = " [50% Initial Rack CapEx]";
        }
        else if (string.Equals(templateId, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))
        {
            var (gallonsNeeded, bulkTotalUsd) = DispatchPricingPolicy.ComputeDieselRefuelPricing(
                input.ReadOnlyWorld.PlantBessGrid.DieselFuelReservePct,
                input.ReadOnlyWorld.PlantBessGrid.DieselTankCapacityGal,
                priority,
                scheduledLeadDays);
            finalCost = bulkTotalUsd;
            costNote = $" [{gallonsNeeded:N0} gal bulk ULSD @ ${DispatchPricingPolicy.DieselBulkPricePerGallonUsd:F2}/gal]";
        }
        else if (workType == WorkOrderType.EMERGENCY_SAFETY_INSPECTION)
        {
            finalCost = Math.Round(RoutineComplianceBaseCostUsd * EmergencySafetyMultiplier, 2);
            costNote = " [+50% Emergency Safety]";
        }
        else if (workType == WorkOrderType.ROUTINE_COMPLIANCE)
        {
            bool orderedEarly = targetTurbine is not null
                && targetTurbine.ComplianceRequestRaisedDay is null
                && currentDay < targetTurbine.NextComplianceDueDay;
            finalCost = orderedEarly
                ? Math.Round(RoutineComplianceBaseCostUsd * EarlyRoutineSurchargeMultiplier, 2)
                : RoutineComplianceBaseCostUsd;
            if (orderedEarly) costNote = " [+20% Early Order]";
        }
        else if (template is not null && hasExplicitPriority)
        {
            finalCost = DispatchPricingPolicy.ComputeEstimatedCostUsd(template, priority, scheduledLeadDays);
            double extraPct = DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(scheduledLeadDays);
            costNote = priority switch
            {
                DispatchPriority.SCHEDULE => extraPct > 0.0
                    ? $" [Scheduled -20% + Extra -{extraPct * 100.0:F1}% Lead]"
                    : " [Scheduled -20%]",
                DispatchPriority.EMERGENCY => " [Emergency Premium]",
                _ => string.Empty
            };
        }
        else
        {
            finalCost = priority == DispatchPriority.EMERGENCY ? baseCostForRecord * 1.75 : baseCostForRecord;
        }

        if (priority == DispatchPriority.EMERGENCY && resourceType != DispatchResourceType.EMERGENCY_SERVICES)
        {
            fatigueDelta -= 12.0;
        }

        cmd.Payload.TryGetValue("operatorNotes", out string? operatorNotes);
        cmd.Payload.TryGetValue("targetSensorId", out string? targetSensorId);
        cmd.Payload.TryGetValue("targetControllerModuleId", out string? targetControllerId);
        cmd.Payload.TryGetValue("parentWorkOrderId", out string? parentWorkOrderId);
        DispatchTargetTier targetTier = cmd.Payload.TryGetValue("targetTier", out var rawTier)
            && Enum.TryParse<DispatchTargetTier>(rawTier, true, out var parsedTier)
            ? parsedTier
            : (!string.IsNullOrWhiteSpace(targetSensorId)
                ? DispatchTargetTier.SENSOR
                : (!string.IsNullOrWhiteSpace(targetControllerId)
                    ? DispatchTargetTier.CONTROLLER_SUBSYSTEM
                    : DispatchTargetTier.ASSET_LOCATION));
        DispatchResponderGroup? responderGroup = cmd.Payload.TryGetValue("responderGroup", out var rawGrp)
            && Enum.TryParse<DispatchResponderGroup>(rawGrp, true, out var parsedGrp)
            ? DispatchOrderTemplate.NormalizeResponderGroup(parsedGrp, resourceType)
            : template?.EffectiveResponderGroup;
        DispatchJobActionType? jobActionType = cmd.Payload.TryGetValue("jobActionType", out var rawAct)
            && Enum.TryParse<DispatchJobActionType>(rawAct, true, out var parsedAct)
            ? (parsedAct is DispatchJobActionType.INSP or DispatchJobActionType.ANLZ ? DispatchJobActionType.SURV : parsedAct)
            : template?.EffectiveJobActionType;
        string displayTitle = template?.DisplayName ?? $"{workType} ({subsystem})";
        if (!string.IsNullOrWhiteSpace(targetSensorId) && !displayTitle.Contains(targetSensorId, StringComparison.OrdinalIgnoreCase))
        {
            displayTitle = $"{displayTitle} [{targetSensorId}]";
        }
        else if (!string.IsNullOrWhiteSpace(targetControllerId) && !displayTitle.Contains(targetControllerId, StringComparison.OrdinalIgnoreCase))
        {
            displayTitle = $"{displayTitle} [{targetControllerId}]";
        }
        var (woTypeCode, woRoleCode) = ResolveWorkOrderCodes(template, workType, subsystem, emergencyAgency, emergencyRole);
        string woId = GenerateWorkOrderId(woTypeCode, woRoleCode, targetId, orders, ref orderIndex);

        // Determine lead time / 2-stage staging + travel delay & crew assignment!
        long? scheduledArrivalTick = null;
        int stagingTicks = 0;
        int travelTicks = 0;
        string? assignedCrewId = null;
        string? assignedCrewName = null;
        WorkOrderStatus initialStatus = WorkOrderStatus.QUEUED;
        bool lotoWarningRaised = false;

        if (resourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            // Nearest available matching local unit (5-7 min), overflowing to Regional Mutual Aid Pool (20m + 10m/unit)!
            var (chosenCrew, etaMin) = AssignEmergencyServiceUnit(roster, emergencyAgency, emergencyRole, weather, orders, woId, targetId, displayTitle);
            assignedCrewId = chosenCrew.CrewId;
            assignedCrewName = chosenCrew.DisplayName;
            travelTicks = Math.Max(1, etaMin);
            initialStatus = WorkOrderStatus.EN_ROUTE_STAGING;
        }
        else if (priority == DispatchPriority.SCHEDULE)
        {
            int leadTicks = scheduledLeadDays * 1440;
            scheduledArrivalTick = input.Tick + leadTicks;
            initialStatus = WorkOrderStatus.SCHEDULED;
        }
        else if (hasExplicitPriority && priority == DispatchPriority.NORMAL)
        {
            if (IsWeatherBureauForecastTemplate(templateId))
            {
                // Control-room phone/AWIPS desk call to local NWS Weather Forecast Office (unaffected by road washouts).
                travelTicks = 5;
                initialStatus = WorkOrderStatus.EN_ROUTE_STAGING;
            }
            else
            {
                bool isRapidSecurity = template is not null && template.NormalPlanningHoursMin == 0 && template.NormalPlanningHoursMax <= 2;
                double plantStamina = resourceType == DispatchResourceType.PLANT_WORKFORCE
                    ? ResolvePlantCrewStaminaForNormalBoost(roster, input.ReadOnlyWorld.WorkEmergency.CrewFatiguePct)
                    : 80.0;
                (stagingTicks, travelTicks) = RollStagingAndTravelTicks(
                    resourceType,
                    DispatchPriority.NORMAL,
                    plantStamina,
                    weather.RoadTransitMultiplier,
                    isRapidSecurity,
                    input.Rng,
                    stagingDelayMultiplier);
                initialStatus = stagingTicks > 0 ? WorkOrderStatus.STAGING : WorkOrderStatus.EN_ROUTE_STAGING;
            }
        }
        else if (hasExplicitPriority && priority == DispatchPriority.EMERGENCY)
        {
            if (IsWeatherBureauForecastTemplate(templateId))
            {
                travelTicks = 2;
            }
            else
            {
                (stagingTicks, travelTicks) = RollStagingAndTravelTicks(
                    resourceType,
                    DispatchPriority.EMERGENCY,
                    plantStaminaPct: 80.0,
                    weather.RoadTransitMultiplier,
                    isRapidSecurity: false,
                    input.Rng,
                    stagingDelayMultiplier);
            }

            WorkOrderStatus activeMobStatus = stagingTicks > 0 ? WorkOrderStatus.STAGING : WorkOrderStatus.EN_ROUTE_STAGING;

            // Emergency maintenance tries a NOMINAL crew first, otherwise preempts a WORKING (non-emergency) crew with abort penalty!
            // Strictly NEVER overrides FATIGUED or UNAVAILABLE crews!
            var tempWo = new WorkOrderRecord(woId, targetId, subsystem, workType, mode, activeMobStatus, requiresLoto, durationTicks, finalCost, resourceType, priority, emergencyAgency, emergencyRole, templateId, displayTitle, null, null, null, travelTicks, false, false, operatorNotes, lotoScope, RemainingStagingTicks: stagingTicks);
            var assigned = TryAssignAvailableCrew(roster, tempWo, weather);
            if (assigned is null)
            {
                assigned = TryPreemptWorkingCrewForEmergency(roster, orders, tempWo, input.Tick, emitted);
            }

            if (assigned is not null)
            {
                assignedCrewId = assigned.CrewId;
                assignedCrewName = assigned.DisplayName;
                initialStatus = activeMobStatus;
            }
            else
            {
                // All compatible crews are FATIGUED, UNAVAILABLE, or already on another EMERGENCY!
                initialStatus = WorkOrderStatus.QUEUED;
                emitted.Add(new EventEnvelope(
                    EventId: $"crew-lockout-{woId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: targetId,
                    EventType: "CREW_FATIGUED_OR_UNAVAILABLE",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CREW-201",
                    Summary: $"{targetId}: No eligible {resourceType} crew available for EMERGENCY order '{displayTitle}'. Order queued pending crew availability.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Workforce Dispatch & Fatigue Safety Desk",
                        ["workOrderId"] = woId
                    }));
            }
        }
        else
        {
            // Legacy/direct engine call (no explicit dispatchPriority): immediate arrival behavior for backwards compatibility.
            bool readyForCrewEntry = IsLocationLotoReady(
                new WorkOrderRecord(woId, targetId, subsystem, workType, mode, WorkOrderStatus.QUEUED, requiresLoto, durationTicks, finalCost, resourceType, priority, TemplateId: templateId, LotoScope: lotoScope),
                targetTurbine,
                targetElec,
                input.ReadOnlyWorld.PlantBessGrid);

            if (requiresLoto && !readyForCrewEntry)
            {
                initialStatus = WorkOrderStatus.WAITING_OFFLINE_WINDOW;
                lotoWarningRaised = true;
            }
            else if (isRoutineCompliance && (!clearWeather || otherWarningOrCriticalActive))
            {
                initialStatus = WorkOrderStatus.WAITING_WEATHER_GATE;
            }
        }

        // BL-011: Automatic major-component supply-chain shipment & Heavy Crane / Jack-Up Vessel booking
        // for major swaps / heavy-lift templates (preserves instant direct-command legacy test path).
        bool explicitLogistics = cmd.Payload.TryGetValue("enableLogistics", out string? rawEnLog)
            && string.Equals(rawEnLog, "true", StringComparison.OrdinalIgnoreCase);
        bool explicitHeavyCrane = cmd.Payload.TryGetValue("requiresHeavyCrane", out string? rawHc)
            && string.Equals(rawHc, "true", StringComparison.OrdinalIgnoreCase);
        bool expeditedFreight = cmd.Payload.TryGetValue("expeditedFreight", out string? rawExp)
            && string.Equals(rawExp, "true", StringComparison.OrdinalIgnoreCase);

        MajorComponentLogisticsSpec? logisticsSpec = (hasExplicitPriority || template is not null || explicitLogistics || explicitHeavyCrane)
            ? MajorComponentLogisticsCatalog.ResolveForOrder(templateId, workType, subsystem, weather.SiteAccessMode, explicitHeavyCrane)
            : null;

        bool requiresHeavyCrane = logisticsSpec?.RequiresHeavyCrane ?? false;
        string? majorComponentName = logisticsSpec?.ComponentName;

        if (logisticsSpec is not null)
        {
            int leadMin = expeditedFreight ? logisticsSpec.ExpeditedDeliveryMinutes : logisticsSpec.NormalDeliveryMinutes;
            shipments.Add(new PartsShipmentRecord(
                ShipmentId: $"SHP-{woId}",
                WorkOrderId: woId,
                TargetEntityId: targetId,
                ComponentName: logisticsSpec.ComponentName,
                DeliveryTicksRemaining: leadMin,
                InitialDeliveryTicks: leadMin,
                Expedited: expeditedFreight,
                ExpediteFeeUsd: logisticsSpec.ExpediteFeeUsd,
                Arrived: leadMin <= 0));

            if (expeditedFreight && logisticsSpec.ExpediteFeeUsd > 0.0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"log-exp-init-{woId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: targetId,
                    EventType: "PARTS_EXPEDITE_FEE",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "LOG-103",
                    Summary: $"{targetId}: Expedited freight booked for {logisticsSpec.ComponentName} ({woId}). Lead time reduced to {leadMin / 60.0:F0}h (+${logisticsSpec.ExpediteFeeUsd:N0}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                        ["workOrderId"] = woId,
                        ["costUsd"] = logisticsSpec.ExpediteFeeUsd.ToString(CultureInfo.InvariantCulture)
                    }));
            }

            if (logisticsSpec.RequiresHeavyCrane)
            {
                cranes.Add(new CraneBookingRecord(
                    BookingId: $"CRN-{woId}",
                    WorkOrderId: woId,
                    TargetEntityId: targetId,
                    AssetLabel: logisticsSpec.CraneAssetLabel,
                    Status: CraneBookingStatus.MOBILIZING,
                    MobilizationTicksRemaining: logisticsSpec.CraneMobilizationMinutes,
                    DailyStandbyRateUsd: logisticsSpec.DailyStandbyRateUsd,
                    AccruedStandbyFeesUsd: 0.0,
                    IsOffshoreJackUp: weather.SiteAccessMode == SiteAccessMode.OFFSHORE));
            }

            initialStatus = WorkOrderStatus.WAITING_PARTS_OR_CRANE;
            lotoWarningRaised = false;
        }

        var created = new WorkOrderRecord(
            WorkOrderId: woId,
            TargetEntityId: targetId,
            TargetSubsystem: subsystem,
            WorkType: workType,
            SchedulingMode: mode,
            Status: initialStatus,
            RequiresLoto: requiresLoto,
            RemainingWorkTicks: durationTicks,
            EstimatedCostUsd: finalCost,
            ResourceType: resourceType,
            Priority: priority,
            EmergencyAgency: emergencyAgency,
            EmergencyRole: emergencyRole,
            TemplateId: templateId,
            DisplayTitle: displayTitle,
            AssignedCrewId: assignedCrewId,
            AssignedCrewName: assignedCrewName,
            ScheduledArrivalTick: scheduledArrivalTick,
            RemainingTravelTicks: travelTicks,
            TwoHourHeadsUpSent: false,
            LotoRequestRaised: lotoWarningRaised,
            OperatorNotes: operatorNotes,
            LotoScope: lotoScope,
            TargetSensorId: string.IsNullOrWhiteSpace(targetSensorId) ? null : targetSensorId,
            ScheduledLeadDays: scheduledLeadDays,
            BaseCostUsd: baseCostForRecord,
            RequiresHeavyCrane: requiresHeavyCrane,
            ExpeditedFreight: expeditedFreight,
            MajorComponentName: majorComponentName,
            TargetTier: targetTier,
            TargetControllerModuleId: string.IsNullOrWhiteSpace(targetControllerId) ? null : targetControllerId,
            ResponderGroup: responderGroup,
            JobActionType: jobActionType,
            ParentWorkOrderId: string.IsNullOrWhiteSpace(parentWorkOrderId) ? null : parentWorkOrderId,
            RemainingStagingTicks: stagingTicks,
            RequiresVehicleExit: requiresVehicleExit,
            StagingDelayMultiplier: stagingDelayMultiplier);

        bool isSafetyInspectionCreated = IsPlantEmergencySafetyInspection(created);
        bool allowSafetyInspectionNow = isSafetyInspectionCreated
            && input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION;
        if (input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyActive
            && resourceType != DispatchResourceType.EMERGENCY_SERVICES
            && !allowSafetyInspectionNow)
        {
            // BL-081: Allow operators to queue work orders during Plant Emergency Shutdown; hold execution until reset
            // (or Step 8 for the Plant-Wide Safety Inspection).
            if (!string.IsNullOrWhiteSpace(assignedCrewId))
            {
                var releaseStub = created with { AssignedCrewId = assignedCrewId, AssignedCrewName = assignedCrewName };
                ReleaseAssignedCrew(roster, releaseStub, completedWork: false, input.Tick, emitted);
            }
            created = created with
            {
                PreEmergencyStatus = resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR ? initialStatus : null,
                Status = resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR ? WorkOrderStatus.EMERGENCY_HOLD : WorkOrderStatus.QUEUED,
                StatusReasonCode = resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR ? WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE : WorkOrderStatusReason.NONE,
                AssignedCrewId = null,
                AssignedCrewName = null,
                AssignedUnitCallsign = null
            };
        }

        orders.Add(created);

        int totalEtaMin = stagingTicks + travelTicks;
        string statusHint = initialStatus switch
        {
            WorkOrderStatus.SCHEDULED => $" Scheduled for Day {currentDay + (int)((scheduledArrivalTick!.Value - input.Tick) / 1440)}.",
            WorkOrderStatus.STAGING => $" {(assignedCrewName is not null ? $"{assignedCrewName} staging" : "Staging")} (~{FormatCompactEta(stagingTicks)}), on-site ETA ~{FormatCompactEta(totalEtaMin)}.",
            WorkOrderStatus.EN_ROUTE_STAGING => $" {(assignedCrewName is not null ? $"{assignedCrewName} en route" : "En route")}. ETA ~{FormatCompactEta(travelTicks)}.",
            WorkOrderStatus.WAITING_PARTS_OR_CRANE => $" Parts shipment ({majorComponentName}) and {(requiresHeavyCrane ? (weather.SiteAccessMode == SiteAccessMode.OFFSHORE ? "Jack-Up Vessel" : "Heavy Crane") : "staging")} booked. Status: WAITING_PARTS_OR_CRANE.",
            WorkOrderStatus.WAITING_OFFLINE_WINDOW => $" Status: WAITING_OFFLINE_WINDOW ({(lotoScope == LotoScope.ELECTRICAL_ASSET ? "Electrical" : "Turbine")} LOTO not active).",
            WorkOrderStatus.WAITING_WEATHER_GATE => " Holding for clear weather & zero WARNING/CRITICAL alerts.",
            _ => string.Empty
        };

        emitted.Add(new EventEnvelope(
            EventId: $"wo-created-{woId}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: targetId,
            EventType: "WORK_ORDER_CREATED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "WO-100",
            Summary: $"{targetId}: Dispatched {displayTitle} [{resourceType} / {priority}, est. ${finalCost:N0}{costNote}].{statusHint}",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Modular Dispatch Console (Operator Command)",
                ["workOrderId"] = woId,
                ["resourceType"] = resourceType.ToString(),
                ["priority"] = priority.ToString()
            }));

        if (lotoWarningRaised)
        {
            EmitCrewLotoRequestWarning(emitted, input.Tick, woId, targetId, workType, subsystem, lotoScope);
        }
    }

    private static List<string> ResolvePlantWideChildTargets(
        DispatchOrderTemplate template,
        SiteAccessMode accessMode,
        IReadOnlyList<TurbineUnitState> turbines)
    {
        var scope = template.PlantWideChildScope ?? PlantWideChildScope.ALL_TURBINES;
        return scope switch
        {
            PlantWideChildScope.ALL_TURBINES => turbines
                .OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase)
                .Select(static t => t.TurbineId)
                .ToList(),
            PlantWideChildScope.PERIMETER_ZONES => accessMode == SiteAccessMode.OFFSHORE
                ? ["SUB-001", "MET-001", "ADM-001"]
                : (string.Equals(template.TemplateId, "pw-site-grounds-wildlife-survey", StringComparison.OrdinalIgnoreCase)
                    ? ["FNC-001", "FNC-002", "CLV-001", "ROD-001", "MET-001"]
                    : ["GAT-001", "GAT-002", "FNC-001", "FNC-002"]),
            PlantWideChildScope.ALL_ASSETS => turbines
                .OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase)
                .Select(static t => t.TurbineId)
                .Concat(["SUB-001", "BES-001"])
                .ToList(),
            _ => turbines.Select(static t => t.TurbineId).ToList()
        };
    }

    private void HandleUpdateWorkOrderPriority(
        CommandEnvelope cmd,
        EngineTickInput input,
        WeatherSiteState weather,
        List<WorkOrderRecord> orders,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted,
        int currentDay,
        ref double fatigueDelta)
    {
        string? woId = cmd.Payload.TryGetValue("workOrderId", out var pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid
            : cmd.TargetEntityId;
        if (string.IsNullOrWhiteSpace(woId)) return;

        int idx = orders.FindIndex(o => string.Equals(o.WorkOrderId, woId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var wo = orders[idx];
        if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES || wo.IsCapitalExpansion || wo.IsMasterWorkOrder)
        {
            return; // Emergency services, capital expansions, and master roll-up tickets keep priority locked.
        }

        if (!DispatchPricingPolicy.IsWorkOrderNotYetStarted(wo.Status))
        {
            return; // Cannot reprioritize work orders already in LOTO_ISOLATION, IN_PROGRESS, or terminal states.
        }

        if (!cmd.Payload.TryGetValue("dispatchPriority", out var rawPri)
            || !Enum.TryParse<DispatchPriority>(rawPri, true, out var newPriority))
        {
            return;
        }

        int newLeadDays = wo.ScheduledLeadDays;
        if (cmd.Payload.TryGetValue("scheduledLeadDays", out var rawDays) && int.TryParse(rawDays, out int parsedDays))
        {
            newLeadDays = Math.Clamp(parsedDays, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
        }
        else
        {
            newLeadDays = Math.Clamp(newLeadDays, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
        }

        string? nextNotes = cmd.Payload.TryGetValue("operatorNotes", out var updatedNotes)
            ? (string.IsNullOrWhiteSpace(updatedNotes) ? null : updatedNotes.Trim())
            : wo.OperatorNotes;

        var template = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
        double baseCost = template?.BaseCostUsd ?? (wo.BaseCostUsd > 0.0 ? wo.BaseCostUsd : wo.EstimatedCostUsd);
        double newCost = template is not null
            ? DispatchPricingPolicy.ComputeEstimatedCostUsd(template, newPriority, newLeadDays)
            : Math.Round(baseCost * (newPriority switch
            {
                DispatchPriority.SCHEDULE => DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(newLeadDays)),
                DispatchPriority.EMERGENCY => DispatchPricingPolicy.EmergencyCostMultiplier,
                _ => DispatchPricingPolicy.NormalCostMultiplier
            }), 2);

        var newMode = newPriority switch
        {
            DispatchPriority.EMERGENCY => WorkSchedulingMode.EMERGENCY_EXPEDITED,
            DispatchPriority.SCHEDULE => WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
            _ => WorkSchedulingMode.PLANNED_WINDOW
        };

        // Release any currently reserved crew before re-staging under the new priority.
        if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
        {
            ReleaseReservedCrewWithoutFatigue(roster, wo.AssignedCrewId);
        }

        long? scheduledArrivalTick = null;
        int stagingTicks = 0;
        int travelTicks = 0;
        string? assignedCrewId = null;
        string? assignedCrewName = null;
        WorkOrderStatus nextStatus;

        if (newPriority == DispatchPriority.SCHEDULE)
        {
            scheduledArrivalTick = input.Tick + (newLeadDays * 1440L);
            nextStatus = WorkOrderStatus.SCHEDULED;
        }
        else if (newPriority == DispatchPriority.NORMAL)
        {
            bool isRapidSecurity = template is not null && template.NormalPlanningHoursMin == 0 && template.NormalPlanningHoursMax <= 2;
            double plantStamina = wo.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? ResolvePlantCrewStaminaForNormalBoost(roster, input.ReadOnlyWorld.WorkEmergency.CrewFatiguePct)
                : 80.0;
            (stagingTicks, travelTicks) = RollStagingAndTravelTicks(
                wo.ResourceType,
                DispatchPriority.NORMAL,
                plantStamina,
                weather.RoadTransitMultiplier,
                isRapidSecurity,
                input.Rng,
                wo.StagingDelayMultiplier);
            nextStatus = stagingTicks > 0 ? WorkOrderStatus.STAGING : WorkOrderStatus.EN_ROUTE_STAGING;
        }
        else
        {
            // Escalated to EMERGENCY: short staging (<=15m plant * stagingDelayMultiplier) + try NOMINAL crew, else preempt WORKING non-emergency crew!
            fatigueDelta -= 12.0;
            (stagingTicks, travelTicks) = RollStagingAndTravelTicks(
                wo.ResourceType,
                DispatchPriority.EMERGENCY,
                plantStaminaPct: 80.0,
                weather.RoadTransitMultiplier,
                isRapidSecurity: false,
                input.Rng,
                wo.StagingDelayMultiplier);
            WorkOrderStatus activeMobStatus = stagingTicks > 0 ? WorkOrderStatus.STAGING : WorkOrderStatus.EN_ROUTE_STAGING;

            var probe = wo with
            {
                Priority = DispatchPriority.EMERGENCY,
                SchedulingMode = newMode,
                Status = activeMobStatus,
                EstimatedCostUsd = newCost,
                AssignedCrewId = null,
                AssignedCrewName = null,
                RemainingStagingTicks = stagingTicks,
                RemainingTravelTicks = travelTicks
            };
            var assigned = TryAssignAvailableCrew(roster, probe, weather)
                ?? TryPreemptWorkingCrewForEmergency(roster, orders, probe, input.Tick, emitted);

            if (assigned is not null)
            {
                assignedCrewId = assigned.CrewId;
                assignedCrewName = assigned.DisplayName;
                nextStatus = activeMobStatus;
            }
            else
            {
                nextStatus = WorkOrderStatus.QUEUED;
                emitted.Add(new EventEnvelope(
                    EventId: $"crew-lockout-upd-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "CREW_FATIGUED_OR_UNAVAILABLE",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CREW-201",
                    Summary: $"{wo.TargetEntityId}: Reprioritized '{wo.DisplayTitle ?? wo.WorkOrderId}' to EMERGENCY. No eligible crew available; order queued.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Workforce Dispatch & Fatigue Safety Desk",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }
        }

        bool keepFixedDuration = wo.WorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
            || string.Equals(wo.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
        int updatedWorkTicks = (template is not null && !keepFixedDuration)
            ? DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(template.WorkDurationTicks, newPriority)
            : wo.RemainingWorkTicks;

        orders[idx] = wo with
        {
            Priority = newPriority,
            SchedulingMode = newMode,
            Status = nextStatus,
            RemainingWorkTicks = updatedWorkTicks,
            EstimatedCostUsd = newCost,
            ScheduledLeadDays = newLeadDays,
            ScheduledArrivalTick = scheduledArrivalTick,
            RemainingStagingTicks = stagingTicks,
            RemainingTravelTicks = travelTicks,
            TwoHourHeadsUpSent = false,
            AssignedCrewId = assignedCrewId,
            AssignedCrewName = assignedCrewName,
            AssignedUnitCallsign = string.IsNullOrWhiteSpace(assignedCrewId) ? null : wo.AssignedUnitCallsign,
            OperatorNotes = nextNotes
        };

        string scheduleNote = newPriority == DispatchPriority.SCHEDULE
            ? $" (Day {currentDay + newLeadDays}, {newLeadDays}d lead)"
            : (travelTicks > 0 ? $" (ETA ~{(travelTicks >= 120 ? $"{travelTicks / 60.0:F1} hr" : $"{travelTicks} min")})" : string.Empty);

        emitted.Add(new EventEnvelope(
            EventId: $"wo-pri-{wo.WorkOrderId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "WORK_ORDER_PRIORITY_UPDATED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "WO-105",
            Summary: $"{wo.TargetEntityId}: Work order {wo.WorkOrderId} priority changed {wo.Priority} -> {newPriority}{scheduleNote}. Updated est. cost: ${newCost:N0}.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Work Order Management Console",
                ["workOrderId"] = wo.WorkOrderId,
                ["oldPriority"] = wo.Priority.ToString(),
                ["newPriority"] = newPriority.ToString()
            }));
    }

    private static void HandleCancelWorkOrder(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<CrewUnitState> roster,
        List<CraneBookingRecord> cranes,
        List<int> falseDispatchDays,
        List<EventEnvelope> emitted,
        int currentDay,
        ref AuthorityFineNotice? pendingFine,
        ref ConstructionProjectRecord? activeConstruction,
        ref SubstationUpgradeProjectRecord? activeSubstationUpgrade,
        ref BessConstructionProjectRecord? activeBessConstruction)
    {
        string? woId = cmd.Payload.TryGetValue("workOrderId", out var pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid
            : cmd.TargetEntityId;
        if (string.IsNullOrWhiteSpace(woId)) return;

        int idx = orders.FindIndex(o => string.Equals(o.WorkOrderId, woId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var wo = orders[idx];
        if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
        {
            return;
        }

        // BL-050: Capital Expansion cancellation (allowed prior to final Electrical Tie-In, cascades to Master + Phases + Crane release).
        if (wo.IsCapitalExpansion)
        {
            string projectId = wo.ExpansionProjectId ?? wo.ParentWorkOrderId ?? wo.WorkOrderId;
            if (activeConstruction is not null && string.Equals(activeConstruction.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))
            {
                if (activeConstruction.Stage == ConstructionStage.ELECTRICAL_TIE_IN)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-exp-cxl-blk-{projectId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: activeConstruction.TurbineId,
                        EventType: "WORK_ORDER_CANCEL_REJECTED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-202",
                        Summary: $"{activeConstruction.TurbineId}: Cancellation rejected for capital build {projectId}. Electrical Tie-In (Phase 4/4) in progress."));
                    return;
                }

                double demobFeeUsd = Math.Round(activeConstruction.CapexUsd * 0.10, 2);
                string tid = activeConstruction.TurbineId;
                for (int ci = 0; ci < cranes.Count; ci++)
                {
                    if (string.Equals(cranes[ci].WorkOrderId, projectId, StringComparison.OrdinalIgnoreCase))
                    {
                        cranes[ci] = cranes[ci] with { Status = CraneBookingStatus.RELEASED, MobilizationTicksRemaining = 0 };
                    }
                }
                for (int oi = 0; oi < orders.Count; oi++)
                {
                    var o = orders[oi];
                    if (o.IsCapitalExpansion
                        && string.Equals(o.ExpansionProjectId ?? o.ParentWorkOrderId ?? o.WorkOrderId, projectId, StringComparison.OrdinalIgnoreCase)
                        && o.Status != WorkOrderStatus.COMPLETED)
                    {
                        orders[oi] = o with { Status = WorkOrderStatus.CANCELLED, RemainingWorkTicks = 0, GateBlockedReason = "Cancelled by operator" };
                    }
                }

                activeConstruction = null;
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-exp-cxl-{projectId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: tid,
                    EventType: "WORK_ORDER_CANCELLED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-106",
                    Summary: $"{tid}: Capital construction project {projectId} cancelled prior to Electrical Tie-In. Demobilization fee ${demobFeeUsd:N0} applied, crane released.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Capital Expansion & Construction Desk",
                        ["workOrderId"] = projectId,
                        ["costUsd"] = demobFeeUsd.ToString("F2", CultureInfo.InvariantCulture)
                    }));
                return;
            }

            if (activeSubstationUpgrade is not null && string.Equals(activeSubstationUpgrade.UpgradeId, projectId, StringComparison.OrdinalIgnoreCase))
            {
                var subAsset = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                bool tieInStarted = subAsset is not null && !subAsset.BreakerClosed && subAsset.LotoLocked && activeSubstationUpgrade.TicksRemaining < 5;
                if (tieInStarted)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-sub-cxl-blk-{projectId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: "SUB-001",
                        EventType: "WORK_ORDER_CANCEL_REJECTED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-202",
                        Summary: $"SUB-001: Cancellation rejected for Substation Tier {activeSubstationUpgrade.TargetTier} upgrade. Transformer tie-in in progress."));
                    return;
                }

                double demobFeeUsd = Math.Round(activeSubstationUpgrade.CapexUsd * 0.10, 2);
                for (int oi = 0; oi < orders.Count; oi++)
                {
                    var o = orders[oi];
                    if (o.IsCapitalExpansion
                        && string.Equals(o.ExpansionProjectId ?? o.ParentWorkOrderId ?? o.WorkOrderId, projectId, StringComparison.OrdinalIgnoreCase)
                        && o.Status != WorkOrderStatus.COMPLETED)
                    {
                        orders[oi] = o with { Status = WorkOrderStatus.CANCELLED, RemainingWorkTicks = 0, GateBlockedReason = "Cancelled by operator" };
                    }
                }

                activeSubstationUpgrade = null;
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-sub-cxl-{projectId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "SUB-001",
                    EventType: "WORK_ORDER_CANCELLED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-106",
                    Summary: $"SUB-001: Substation upgrade project {projectId} cancelled prior to tie-in. Demobilization fee ${demobFeeUsd:N0} applied.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Capital Expansion & Construction Desk",
                        ["workOrderId"] = projectId,
                        ["costUsd"] = demobFeeUsd.ToString("F2", CultureInfo.InvariantCulture)
                    }));
                return;
            }

            if (activeBessConstruction is not null && string.Equals(activeBessConstruction.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))
            {
                bool installWellUnderway = activeBessConstruction.TicksRemaining < (activeBessConstruction.TotalTicks / 2);
                if (installWellUnderway)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-bess-cxl-blk-{projectId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: "BES-001",
                        EventType: "WORK_ORDER_CANCEL_REJECTED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-202",
                        Summary: $"BES-001: Cancellation rejected for BESS rack build {activeBessConstruction.TargetRackId}. Commissioning is over 50% complete."));
                    return;
                }

                double demobFeeUsd = Math.Round(activeBessConstruction.CapexUsd * 0.10, 2);
                string rackId = activeBessConstruction.TargetRackId;
                for (int oi = 0; oi < orders.Count; oi++)
                {
                    var o = orders[oi];
                    if (o.IsCapitalExpansion
                        && string.Equals(o.ExpansionProjectId ?? o.ParentWorkOrderId ?? o.WorkOrderId, projectId, StringComparison.OrdinalIgnoreCase)
                        && o.Status != WorkOrderStatus.COMPLETED)
                    {
                        orders[oi] = o with { Status = WorkOrderStatus.CANCELLED, RemainingWorkTicks = 0, GateBlockedReason = "Cancelled by operator" };
                    }
                }

                activeBessConstruction = null;
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-bess-cxl-{projectId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "BES-001",
                    EventType: "WORK_ORDER_CANCELLED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-106",
                    Summary: $"BES-001: BESS rack construction project {projectId} ({rackId}) cancelled. Demobilization fee ${demobFeeUsd:N0} applied.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Capital Expansion & Construction Desk",
                        ["workOrderId"] = projectId,
                        ["costUsd"] = demobFeeUsd.ToString("F2", CultureInfo.InvariantCulture)
                    }));
                return;
            }
            return;
        }

        // BL-051: Cancelling a Tier-1 Plant-Wide Master Work Order cascades cancellation to all unstarted children.
        if (wo.IsMasterWorkOrder)
        {
            int cancelledChildren = 0;
            for (int oi = 0; oi < orders.Count; oi++)
            {
                var child = orders[oi];
                if (!string.Equals(child.ParentWorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase)) continue;
                if (DispatchPricingPolicy.IsWorkOrderNotYetStarted(child.Status))
                {
                    if (!string.IsNullOrWhiteSpace(child.AssignedCrewId))
                    {
                        ReleaseReservedCrewWithoutFatigue(roster, child.AssignedCrewId);
                    }
                    orders[oi] = child with
                    {
                        Status = WorkOrderStatus.CANCELLED,
                        RemainingWorkTicks = 0,
                        RemainingTravelTicks = 0,
                        StatusReasonCode = WorkOrderStatusReason.CANCELLED_OPERATOR,
                        StatusReasonMetric = null
                    };
                    cancelledChildren++;
                }
            }
            orders[idx] = wo with
            {
                Status = WorkOrderStatus.CANCELLED,
                RemainingWorkTicks = 0,
                RemainingTravelTicks = 0,
                StatusReasonCode = WorkOrderStatusReason.CANCELLED_OPERATOR,
                StatusReasonMetric = null
            };
            emitted.Add(new EventEnvelope(
                EventId: $"wo-mstr-cxl-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_CANCELLED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-106",
                Summary: $"SITE-WIDE: Master work order {wo.WorkOrderId} cancelled ({cancelledChildren} unstarted child ticket(s) cancelled)."));
            return;
        }

        if (IsNonRecallableSecurityOrder(wo.TemplateId)
            && wo.Status is WorkOrderStatus.STAGING or WorkOrderStatus.EN_ROUTE_STAGING or WorkOrderStatus.QUEUED or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-sentry-norecall-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_CANCEL_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-202",
                Summary: $"{wo.TargetEntityId}: Recall blocked for active Security Sentry ({wo.WorkOrderId}). {wo.RemainingWorkTicks} min remaining.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Site Security Operations & Dispatch Control",
                    ["workOrderId"] = wo.WorkOrderId
                }));
            return;
        }

        if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            // Emergency 911 stand-down is ALWAYS free regardless of status, but needless-dispatch penalty tracking remains active!
            var targetTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
            var targetElec = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
            bool qualifying = HasQualifyingEmergency(wo, world, targetTurbine, targetElec, orders);

            orders[idx] = wo with
            {
                Status = WorkOrderStatus.CANCELLED,
                RemainingWorkTicks = 0,
                RemainingTravelTicks = 0,
                StatusReasonCode = WorkOrderStatusReason.CANCELLED_OPERATOR,
                StatusReasonMetric = null
            };

            if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
            {
                ReleaseReservedCrewWithoutFatigue(roster, wo.AssignedCrewId);
            }

            emitted.Add(new EventEnvelope(
                EventId: $"wo-standdown-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_CANCELLED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-106",
                Summary: $"{wo.TargetEntityId}: Emergency Services stand-down issued for {wo.AssignedCrewName ?? wo.EmergencyAgency.ToString()} ({wo.WorkOrderId}). Stand-down fee: $0.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Emergency Response Command (Stand-Down)",
                    ["workOrderId"] = wo.WorkOrderId,
                    ["costUsd"] = "0"
                }));

            if (!qualifying)
            {
                HandleFalseEmergencyDispatch(wo, input.Tick, currentDay, falseDispatchDays, emitted, ref pendingFine);
            }
            return;
        }

        // Plant Workforce / External Contractor: only cancellable before LOTO_ISOLATION / IN_PROGRESS.
        if (!DispatchPricingPolicy.IsWorkOrderNotYetStarted(wo.Status))
        {
            return;
        }

        double cancelFeeUsd = DispatchPricingPolicy.ComputeCancellationFeeUsd(wo);
        orders[idx] = wo with
        {
            Status = WorkOrderStatus.CANCELLED,
            RemainingWorkTicks = 0,
            RemainingTravelTicks = 0,
            StatusReasonCode = WorkOrderStatusReason.CANCELLED_OPERATOR,
            StatusReasonMetric = null
        };

        if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
        {
            ReleaseReservedCrewWithoutFatigue(roster, wo.AssignedCrewId);
        }

        string feeText = cancelFeeUsd > 0.0
            ? $"10% staging mobilization fee applied (${cancelFeeUsd:N0})."
            : "Cancelled free of charge ($0).";

        emitted.Add(new EventEnvelope(
            EventId: $"wo-cancel-{wo.WorkOrderId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "WORK_ORDER_CANCELLED",
            Severity: cancelFeeUsd > 0.0 ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "WO-106",
            Summary: $"{wo.TargetEntityId}: Work order {wo.WorkOrderId} cancelled ({wo.DisplayTitle ?? wo.WorkType.ToString()}). {feeText}",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Work Order Management Console",
                ["workOrderId"] = wo.WorkOrderId,
                ["costUsd"] = cancelFeeUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private static void ReleaseReservedCrewWithoutFatigue(List<CrewUnitState> roster, string crewId)
    {
        int idx = roster.FindIndex(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || roster[idx].IsRemoteMutualAid) return;

        var c = roster[idx];
        if (c.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY)
        {
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.NOMINAL,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = "Standby: Ready for dispatch"
            };
        }
    }

    private static (CrewUnitState Assigned, int EtaMin) AssignEmergencyServiceUnit(
        List<CrewUnitState> roster,
        EmergencyAgencyType agency,
        EmergencyUnitRole role,
        WeatherSiteState weather,
        List<WorkOrderRecord> orders,
        string workOrderId,
        string targetId,
        string taskTitle)
    {
        // Pick the nearest NOMINAL local unit matching exact role (or agency fallback) whose wind limit is safe.
        int bestIndex = -1;
        int bestEta = int.MaxValue;

        for (int i = 0; i < roster.Count; i++)
        {
            var c = roster[i];
            if (c.ResourceType != DispatchResourceType.EMERGENCY_SERVICES || c.IsRemoteMutualAid) continue;
            if (c.Status != CrewOperationalStatus.NOMINAL) continue;
            if (weather.FreeStreamWindSpeedMps > c.WeatherWindLimitMps) continue;

            bool roleMatch = role != EmergencyUnitRole.NONE
                ? c.EmergencyRole == role
                : (agency == EmergencyAgencyType.NONE || c.EmergencyAgency == agency);

            if (!roleMatch) continue;

            if (c.BaseEtaMin < bestEta)
            {
                bestEta = c.BaseEtaMin;
                bestIndex = i;
            }
        }

        if (bestIndex >= 0)
        {
            var unit = roster[bestIndex];
            bool isAir = unit.EmergencyRole == EmergencyUnitRole.SAR_AERIAL_HELICOPTER;
            int eta = isAir
                ? unit.BaseEtaMin
                : Math.Max(5, (int)Math.Round(unit.BaseEtaMin * Math.Max(1.0, weather.RoadTransitMultiplier)));

            var updated = unit with
            {
                Status = CrewOperationalStatus.EMERGENCY,
                AssignedWorkOrderId = workOrderId,
                AssignedLocationId = targetId,
                CurrentTaskSummary = $"Responding to {targetId}: {taskTitle}"
            };
            roster[bestIndex] = updated;
            return (updated, eta);
        }

        // All local matching units busy or weather-grounded -> overflow to infinite Remote Emergency Services with escalating ETA!
        int activeRemote = orders.Count(static o =>
            string.Equals(o.AssignedCrewId, "remote-ems-pool", StringComparison.OrdinalIgnoreCase)
            && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED));
        int remoteEta = DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(activeRemote, weather.RoadTransitMultiplier);

        var remotePool = roster.FirstOrDefault(static c => c.IsRemoteMutualAid)
            ?? new CrewUnitState("remote-ems-pool", "Remote Emergency Services (Regional Mutual Aid)", DispatchResourceType.EMERGENCY_SERVICES, agency, role, "Regional Mutual Aid", 45, true, 40.0, CrewOperationalStatus.EMERGENCY);
        return (remotePool, remoteEta);
    }

    private static double ResolvePlantCrewStaminaForNormalBoost(IReadOnlyList<CrewUnitState> roster, double fallbackAvgStamina)
    {
        double bestNominal = -1.0;
        foreach (var c in roster)
        {
            if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                && !c.IsRemoteMutualAid
                && c.Status == CrewOperationalStatus.NOMINAL
                && c.FatiguePct > bestNominal)
            {
                bestNominal = c.FatiguePct;
            }
        }
        return bestNominal >= 0.0 ? bestNominal : fallbackAvgStamina;
    }

    private static CrewUnitState? TryAssignAvailableCrew(
        List<CrewUnitState> roster,
        WorkOrderRecord wo,
        WeatherSiteState weather)
    {
        int bestIdx = -1;
        double bestStamina = -1.0;
        for (int i = 0; i < roster.Count; i++)
        {
            var c = roster[i];
            if (c.ResourceType != wo.ResourceType || c.IsRemoteMutualAid) continue;
            if (c.Status != CrewOperationalStatus.NOMINAL) continue;
            if (!ContractorMatchesSubsystem(c, wo)) continue;
            if (weather.GustWindSpeedMps > c.WeatherWindLimitMps) continue;

            if (wo.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
            {
                if (bestIdx < 0 || c.FatiguePct > bestStamina)
                {
                    bestIdx = i;
                    bestStamina = c.FatiguePct;
                }
            }
            else
            {
                bestIdx = i;
                break;
            }
        }

        if (bestIdx >= 0)
        {
            var c = roster[bestIdx];
            string phasePrefix = wo.Status switch
            {
                WorkOrderStatus.STAGING => "Staging",
                WorkOrderStatus.EN_ROUTE_STAGING => "En Route",
                _ => wo.Priority.ToString()
            };
            var updated = c with
            {
                Status = wo.Priority == DispatchPriority.EMERGENCY ? CrewOperationalStatus.EMERGENCY : CrewOperationalStatus.WORKING,
                AssignedWorkOrderId = wo.WorkOrderId,
                AssignedLocationId = wo.TargetEntityId,
                CurrentTaskSummary = $"{phasePrefix}: {wo.DisplayTitle ?? wo.WorkType.ToString()} @ {wo.TargetEntityId}"
            };
            roster[bestIdx] = updated;
            return updated;
        }

        return null;
    }

    private static void UpdateCrewTaskSummary(List<CrewUnitState> roster, string? crewId, string summary)
    {
        if (string.IsNullOrWhiteSpace(crewId)) return;
        int idx = roster.FindIndex(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0 && !roster[idx].IsRemoteMutualAid)
        {
            roster[idx] = roster[idx] with { CurrentTaskSummary = summary };
        }
    }

    private static (int StagingTicks, int TravelTicks) RollStagingAndTravelTicks(
        DispatchResourceType resourceType,
        DispatchPriority priority,
        double plantStaminaPct,
        double roadMultiplier,
        bool isRapidSecurity,
        ISeededRng rng,
        double stagingDelayMultiplier = 1.0)
    {
        var bounds = DispatchPricingPolicy.ComputeMobilizationBounds(
            resourceType,
            priority,
            plantStaminaPct,
            roadMultiplier,
            isRapidSecurity,
            stagingDelayMultiplier);

        int stage = bounds.MinStagingMin >= bounds.MaxStagingMin
            ? bounds.MinStagingMin
            : bounds.MinStagingMin + (int)Math.Round(rng.NextUnitDouble() * (bounds.MaxStagingMin - bounds.MinStagingMin));
        stage = Math.Clamp(stage, bounds.MinStagingMin, bounds.MaxStagingMin);

        int maxTravelFit = Math.Min(bounds.MaxTravelMin, Math.Max(bounds.MinTravelMin, bounds.MaxTotalOnSiteMin - stage));
        int travel = bounds.MinTravelMin >= maxTravelFit
            ? bounds.MinTravelMin
            : bounds.MinTravelMin + (int)Math.Round(rng.NextUnitDouble() * (maxTravelFit - bounds.MinTravelMin));
        travel = Math.Clamp(travel, bounds.MinTravelMin, maxTravelFit);

        return (stage, travel);
    }

    private static (int DemobTicks, int ReturnTicks) RollDemobAndReturnTicks(
        WorkOrderRecord wo,
        DispatchCatalogPreset catalog,
        double roadMultiplier,
        ISeededRng rng)
    {
        var template = DispatchCatalog.FindTemplate(wo.TemplateId, catalog);
        int? demobBase = template?.EffectiveDemobilizationBaseMinutes ?? (wo.RequiresVehicleExit ? 12 : 0);
        var bounds = DispatchPricingPolicy.ComputeDemobAndReturnBounds(
            wo.ResourceType,
            wo.RequiresVehicleExit,
            wo.StagingDelayMultiplier,
            demobBase,
            roadMultiplier,
            skipReturnTransit: IsWeatherBureauForecastTemplate(wo.TemplateId));

        int demob = bounds.MinDemobMin >= bounds.MaxDemobMin
            ? bounds.MinDemobMin
            : bounds.MinDemobMin + (int)Math.Round(rng.NextUnitDouble() * (bounds.MaxDemobMin - bounds.MinDemobMin));
        demob = Math.Clamp(demob, bounds.MinDemobMin, bounds.MaxDemobMin);

        int ret = bounds.MinReturnMin >= bounds.MaxReturnMin
            ? bounds.MinReturnMin
            : bounds.MinReturnMin + (int)Math.Round(rng.NextUnitDouble() * (bounds.MaxReturnMin - bounds.MinReturnMin));
        ret = Math.Clamp(ret, bounds.MinReturnMin, bounds.MaxReturnMin);

        return (demob, ret);
    }

    private static string FormatCompactEta(int minutes) =>
        minutes >= 120 ? $"{minutes / 60.0:F1} hr" : $"{minutes} min";

    private static CrewUnitState? TryPreemptWorkingCrewForEmergency(
        List<CrewUnitState> roster,
        List<WorkOrderRecord> orders,
        WorkOrderRecord emergencyWo,
        long tick,
        List<EventEnvelope> emitted)
    {
        // Only preempt a WORKING (non-emergency) crew; NEVER preempt FATIGUED, UNAVAILABLE, or already-EMERGENCY crews!
        for (int i = 0; i < roster.Count; i++)
        {
            var c = roster[i];
            if (c.ResourceType != emergencyWo.ResourceType || c.IsRemoteMutualAid) continue;
            if (c.Status != CrewOperationalStatus.WORKING) continue;
            if (!ContractorMatchesSubsystem(c, emergencyWo)) continue;

            string? interruptedId = c.AssignedWorkOrderId;
            WorkOrderRecord? existingOrder = !string.IsNullOrWhiteSpace(interruptedId)
                ? orders.FirstOrDefault(o => o.WorkOrderId == interruptedId)
                : null;
            if (existingOrder is not null)
            {
                if (IsNonRecallableSecurityOrder(existingOrder.TemplateId))
                {
                    // Never pull a crew off a non-recallable active Security Sentry post!
                    continue;
                }
                if (existingOrder.Status == WorkOrderStatus.DEMOBILIZING)
                {
                    // Do not pull crews mid-pack-up with loose tools/equipment still on the pad.
                    continue;
                }
                if (existingOrder.Status == WorkOrderStatus.RETURNING
                    && existingOrder.StatusReasonCode is WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION
                        or WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                        or WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD)
                {
                    // Allow evacuating or aborted crews to finish returning safely to the maintenance bay.
                    continue;
                }
            }

            bool wasReturning = existingOrder is not null && existingOrder.Status == WorkOrderStatus.RETURNING;
            double abortPenaltyUsd = wasReturning ? 0.0 : DispatchPricingPolicy.MinAbortedWorkPenaltyUsd;
            string interruptedLocation = c.AssignedLocationId ?? "unknown";

            if (!string.IsNullOrWhiteSpace(interruptedId))
            {
                int woIdx = orders.FindIndex(o => o.WorkOrderId == interruptedId);
                if (woIdx >= 0)
                {
                    var oldWo = orders[woIdx];
                    interruptedLocation = oldWo.TargetEntityId;
                    if (wasReturning)
                    {
                        // Work already completed; crew simply redirects from return drive without aborting or penalizing the completed job.
                        orders[woIdx] = oldWo with
                        {
                            Status = WorkOrderStatus.COMPLETED,
                            RemainingReturnTicks = 0
                        };
                    }
                    else
                    {
                        abortPenaltyUsd = DispatchPricingPolicy.ComputeAbortedWorkPenaltyUsd(oldWo.EstimatedCostUsd);
                        orders[woIdx] = oldWo with
                        {
                            Status = WorkOrderStatus.ABORTED_FAILED,
                            RemainingWorkTicks = 0,
                            AssignedCrewId = null,
                            AssignedCrewName = null
                        };
                    }
                }
            }

            double nextStamina = Math.Max(0.0, c.FatiguePct - 20.0); // Immediate emergency reassignment stamina drain
            var reassigned = c with
            {
                Status = CrewOperationalStatus.EMERGENCY,
                FatiguePct = Math.Round(nextStamina, 1),
                AssignedWorkOrderId = emergencyWo.WorkOrderId,
                AssignedLocationId = emergencyWo.TargetEntityId,
                CurrentTaskSummary = $"EMERGENCY OVERRIDE: {emergencyWo.DisplayTitle ?? emergencyWo.WorkType.ToString()} @ {emergencyWo.TargetEntityId}"
            };
            roster[i] = reassigned;

            if (!wasReturning)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-abort-{interruptedId ?? "job"}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: interruptedLocation,
                    EventType: "WORK_ORDER_ABORTED_PENALTY",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-301",
                    Summary: $"{interruptedLocation}: {c.DisplayName} reassigned from active job ({interruptedId}) to emergency order at {emergencyWo.TargetEntityId}. Interrupted job aborted (penalty: ${abortPenaltyUsd:N0}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Workforce Dispatch & Cost Control",
                        ["abortedWorkOrderId"] = interruptedId ?? string.Empty,
                        ["costUsd"] = abortPenaltyUsd.ToString(CultureInfo.InvariantCulture)
                    }));
            }

            return reassigned;
        }

        return null;
    }

    private static bool ContractorMatchesSubsystem(CrewUnitState crew, WorkOrderRecord wo)
    {
        if (crew.ResourceType != DispatchResourceType.EXTERNAL_CONTRACTOR) return true;
        return crew.CrewId switch
        {
            "contractor-crane-1" => wo.TargetSubsystem is WorkOrderSubsystem.DRIVETRAIN_GEARBOX or WorkOrderSubsystem.ROTOR_BLADES_PITCH or WorkOrderSubsystem.GENERATOR_STATOR,
            "contractor-hv-1" => wo.TargetSubsystem is WorkOrderSubsystem.MV_FEEDER_SUBSTATION or WorkOrderSubsystem.BESS_PCS or WorkOrderSubsystem.CONVERTER_ELECTRICAL,
            "contractor-civil-1" => wo.TargetSubsystem == WorkOrderSubsystem.CIVIL_ROAD_PAD,
            _ => true
        };
    }

    private static void ReleaseAssignedCrew(
        List<CrewUnitState> roster,
        WorkOrderRecord wo,
        bool completedWork,
        long tick,
        List<EventEnvelope> emitted,
        bool injured = false)
    {
        if (string.IsNullOrWhiteSpace(wo.AssignedCrewId)) return;
        int idx = roster.FindIndex(c => c.CrewId == wo.AssignedCrewId);
        if (idx < 0 || roster[idx].IsRemoteMutualAid) return;

        var c = roster[idx];
        if (injured)
        {
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.UNAVAILABLE,
                FatiguePct = Math.Max(0.0, c.FatiguePct - 30.0),
                CooldownTicksRemaining = InjuredCrewRecoveryTicks,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = "UNAVAILABLE: Crew member injured in LOTO breach incident"
            };
            return;
        }

        if (c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            // Short 15-min restock/turnaround before local emergency unit returns to NOMINAL.
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.UNAVAILABLE,
                CooldownTicksRemaining = 15,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = "Returning to station / restocking apparatus"
            };
            return;
        }

        bool isCompletedSentry = completedWork && string.Equals(wo.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
        double staminaDrain = isCompletedSentry
            ? 14.0
            : (completedWork
                ? wo.Priority switch
                {
                    DispatchPriority.EMERGENCY => 34.0,
                    DispatchPriority.NORMAL => 18.0,
                    _ => 10.0
                }
                : 6.0);

        double nextStamina = Math.Clamp(c.FatiguePct - staminaDrain, 0.0, 100.0);
        if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && nextStamina < AutoCrewRestThresholdPct)
        {
            // Unified mandatory 24-hour CREW REST automatically ordered upon job completion when stamina drops below 10%.
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.CREW_REST,
                FatiguePct = nextStamina,
                CooldownTicksRemaining = MandatoryCrewRestMinutes,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = $"Mandatory 24-Hour Crew Rest: {FormatRestCountdown(MandatoryCrewRestMinutes)} remaining (5x Recovery)"
            };
            emitted.Add(new EventEnvelope(
                EventId: $"crew-rest-auto-{c.CrewId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: c.CrewId,
                EventType: "CREW_REST_STARTED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-103",
                Summary: $"{c.DisplayName}: Automatic mandatory 24-hour crew rest started (Stamina {nextStamina:F0}% < 10%). Unavailable until rest expires.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                    ["crewId"] = c.CrewId,
                    ["trigger"] = "AUTOMATIC_LOW_STAMINA"
                }));
        }
        else if (c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR && nextStamina <= AutoCrewRestThresholdPct)
        {
            // Automatic 12-hour contractor CREW REST once reaching <= 10% stamina upon job completion (10x recovery).
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.CREW_REST,
                FatiguePct = nextStamina,
                CooldownTicksRemaining = ContractorCrewRestMinutes,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = $"Automatic 12-Hour Contractor Crew Rest: {FormatRestCountdown(ContractorCrewRestMinutes)} remaining (10x Recovery)"
            };
            emitted.Add(new EventEnvelope(
                EventId: $"crew-rest-auto-{c.CrewId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: c.CrewId,
                EventType: "CREW_REST_STARTED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-103",
                Summary: $"{c.DisplayName}: Automatic 12-hour contractor crew rest started (Stamina {nextStamina:F0}% <= 10%). Unavailable until rest expires.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                    ["crewId"] = c.CrewId,
                    ["trigger"] = "AUTOMATIC_CONTRACTOR_LOW_STAMINA"
                }));
        }
        else if (isCompletedSentry)
        {
            // 3-hour Sentry incurs a modest stamina drain (-14%) plus a 90-minute post-sentry recovery period.
            const int sentryRecoveryMin = 90;
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.UNAVAILABLE,
                FatiguePct = nextStamina,
                CooldownTicksRemaining = sentryRecoveryMin,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = $"Post-sentry recovery & rest ({sentryRecoveryMin} min remaining)"
            };
        }
        else
        {
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.NOMINAL,
                FatiguePct = nextStamina,
                CooldownTicksRemaining = 0,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = "Standby: Ready for dispatch"
            };
        }
    }

    private static void AdvanceCrewRosterStates(
        List<CrewUnitState> roster,
        WeatherSiteState weather,
        int injuredCrewCount,
        int stepMinutes,
        long tick,
        List<EventEnvelope> emitted)
    {
        for (int i = 0; i < roster.Count; i++)
        {
            var c = roster[i];
            if (c.IsRemoteMutualAid) continue;

            if (c.Status == CrewOperationalStatus.CREW_REST)
            {
                bool isContractor = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR;
                double restRecoveryRate = isContractor
                    ? ContractorCrewRestFatigueRecoveryPerMin
                    : CrewRestFatigueRecoveryPerMin;
                int nextCd = Math.Max(0, c.CooldownTicksRemaining - stepMinutes);
                double nextStamina = Math.Min(100.0, c.FatiguePct + (restRecoveryRate * stepMinutes));
                if (nextCd <= 0)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.NOMINAL,
                        FatiguePct = nextStamina,
                        CooldownTicksRemaining = 0,
                        CurrentTaskSummary = "Standby: Ready for dispatch"
                    };
                    string restWindowLabel = isContractor ? "Automatic 12-hour contractor" : "Mandatory 24-hour";
                    emitted.Add(new EventEnvelope(
                        EventId: $"crew-rest-done-{c.CrewId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.CrewId,
                        EventType: "CREW_REST_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CREW-104",
                        Summary: $"{c.DisplayName}: {restWindowLabel} crew rest complete. Crew returned to standby (NOMINAL, Stamina {nextStamina:F0}%).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                            ["crewId"] = c.CrewId
                        }));
                }
                else
                {
                    string remDisplay = FormatRestCountdown(nextCd);
                    string restDetail = isContractor
                        ? (nextStamina >= 99.95
                            ? $"Automatic 12-Hour Contractor Crew Rest: {remDisplay} remaining (100% Rested, holding full 12h)"
                            : $"Automatic 12-Hour Contractor Crew Rest: {remDisplay} remaining (10x Recovery)")
                        : (nextStamina >= 99.95
                            ? $"Mandatory 24-Hour Crew Rest: {remDisplay} remaining (100% Rested, holding full 24h)"
                            : $"Mandatory 24-Hour Crew Rest: {remDisplay} remaining (5x Recovery)");
                    roster[i] = c with
                    {
                        FatiguePct = nextStamina,
                        CooldownTicksRemaining = nextCd,
                        CurrentTaskSummary = restDetail
                    };
                }
            }
            else if (c.Status == CrewOperationalStatus.FATIGUED)
            {
                int nextCd = Math.Max(0, c.CooldownTicksRemaining - stepMinutes);
                double nextStamina = Math.Min(85.0, c.FatiguePct + (0.18 * stepMinutes));
                if (nextCd <= 0 && nextStamina >= FatigueRecoveryTargetPct)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.NOMINAL,
                        FatiguePct = Math.Round(nextStamina, 1),
                        CooldownTicksRemaining = 0,
                        CurrentTaskSummary = "Restored: Ready for dispatch"
                    };
                    emitted.Add(new EventEnvelope(
                        EventId: $"crew-ready-{c.CrewId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.CrewId,
                        EventType: "CREW_COOLDOWN_COMPLETE",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CREW-100",
                        Summary: $"{c.DisplayName}: Fatigue cool-down complete. Crew returned to NOMINAL status.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                            ["crewId"] = c.CrewId
                        }));
                }
                else
                {
                    roster[i] = c with
                    {
                        FatiguePct = Math.Round(nextStamina, 1),
                        CooldownTicksRemaining = nextCd,
                        CurrentTaskSummary = $"Mandatory Fatigue Cool-Down (~{Math.Max(0.1, nextCd / 60.0):F1} hr remaining)"
                    };
                }
            }
            else if (c.Status == CrewOperationalStatus.UNAVAILABLE && c.CooldownTicksRemaining > 0)
            {
                int nextCd = Math.Max(0, c.CooldownTicksRemaining - stepMinutes);
                double standbyRate = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    ? ContractorStandbyFatigueRecoveryPerMin
                    : StandbyFatigueRecoveryPerMin;
                double nextStamina = Math.Min(100.0, c.FatiguePct + (standbyRate * stepMinutes));
                if (nextCd <= 0)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.NOMINAL,
                        CooldownTicksRemaining = 0,
                        FatiguePct = nextStamina,
                        CurrentTaskSummary = "Standby: Ready for dispatch"
                    };
                }
                else
                {
                    roster[i] = c with
                    {
                        CooldownTicksRemaining = nextCd,
                        FatiguePct = nextStamina
                    };
                }
            }
            else if (c.Status == CrewOperationalStatus.NOMINAL)
            {
                // Check weather hold on wind-sensitive units (e.g., SAR Helicopter or Heavy Crane)
                double checkWind = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    ? weather.GustWindSpeedMps
                    : weather.FreeStreamWindSpeedMps;
                if (checkWind > c.WeatherWindLimitMps)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.UNAVAILABLE,
                        CurrentTaskSummary = $"Weather Hold (wind > {c.WeatherWindLimitMps:F1} m/s)"
                    };
                }
                else if (c.FatiguePct < 100.0)
                {
                    double standbyRate = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                        ? ContractorStandbyFatigueRecoveryPerMin
                        : StandbyFatigueRecoveryPerMin;
                    double nextStamina = Math.Min(100.0, c.FatiguePct + (standbyRate * stepMinutes));
                    roster[i] = c with { FatiguePct = nextStamina };
                }
            }
            else if (c.Status == CrewOperationalStatus.UNAVAILABLE && c.CooldownTicksRemaining == 0)
            {
                double checkWind = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    ? weather.GustWindSpeedMps
                    : weather.FreeStreamWindSpeedMps;
                double standbyRate = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    ? ContractorStandbyFatigueRecoveryPerMin
                    : StandbyFatigueRecoveryPerMin;
                double nextStamina = c.FatiguePct < 100.0
                    ? Math.Min(100.0, c.FatiguePct + (standbyRate * stepMinutes))
                    : c.FatiguePct;
                if (checkWind <= c.WeatherWindLimitMps && injuredCrewCount == 0)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.NOMINAL,
                        FatiguePct = nextStamina,
                        CurrentTaskSummary = "Standby: Ready for dispatch"
                    };
                }
                else if (nextStamina > c.FatiguePct)
                {
                    roster[i] = c with { FatiguePct = nextStamina };
                }
            }
        }
    }

    /// <summary>
    /// Canonical BL-044 Low-Stamina Failure Risk Curve (identical for Plant Field Crews &amp; External Contractors):
    /// strictly 0% above 20% stamina; 2% at 20%, 4% at 10%, 10% at 5%, 12% at 4%, 15% at 3%, 18% at 2%, 20% at 1%, 25% at 0%.
    /// </summary>
    public static double ComputeLowStaminaFailureProbability(double staminaPct)
    {
        if (staminaPct > 20.0) return 0.0;
        double s = Math.Clamp(staminaPct, 0.0, 20.0);
        if (s >= 10.0) return 0.04 - ((s - 10.0) / 10.0) * 0.02;
        if (s >= 5.0) return 0.10 - ((s - 5.0) / 5.0) * 0.06;
        if (s >= 4.0) return 0.12 - (s - 4.0) * 0.02;
        if (s >= 3.0) return 0.15 - (s - 3.0) * 0.03;
        if (s >= 2.0) return 0.18 - (s - 2.0) * 0.03;
        if (s >= 1.0) return 0.20 - (s - 1.0) * 0.02;
        return 0.25 - s * 0.05;
    }

    private static bool HasQualifyingEmergency(
        WorkOrderRecord wo,
        SimulationWorldState world,
        TurbineUnitState? targetTurbine,
        ElectricalAssetState? targetElec,
        List<WorkOrderRecord> orders)
    {
        bool anyTurbineFire = targetTurbine?.NacelleFireActive == true
            || (targetTurbine is null && world.TurbineFleet.Turbines.Any(static t => t.NacelleFireActive));
        bool anyElecFire = targetElec?.FireActive == true
            || (targetElec is null && (world.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>()).Any(static a => a.FireActive));
        bool anyCatastrophic = targetTurbine?.CatastrophicFailure == true || targetElec?.Faulted == true;
        bool activeRescueNeeded = world.WorkEmergency.InjuredCrewCount > 0
            || orders.Any(o =>
                o.WorkOrderId != wo.WorkOrderId
                && o.WorkType == WorkOrderType.EMERGENCY_RESCUE_RESPONSE
                && o.Status == WorkOrderStatus.IN_PROGRESS
                && string.Equals(o.TargetEntityId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
        bool activeWildfire = world.WeatherSite.ActiveWildfireFront;
        bool extremeFlood = world.WeatherSite.PrecipitationMmph >= 18.0
            && wo.TargetEntityId is "CLV-001" or "ROD-001" or "GAT-001";

        var siteSec = world.WeatherSite.SafeSiteSecurity;
        var subTel = world.PlantBessGrid.SafeSubstationTelemetry;
        bool anyUnresolvedSecurity = siteSec.ShelterInPlaceActive
            || siteSec.ActiveIncidents.Any(static i => i.Unresolved);
        bool anyPendingForensics = siteSec.ActiveIncidents.Any(static i => i.ForensicEvidencePending);
        bool anySecurityRequiresEms = siteSec.ActiveIncidents.Any(static i => i.Unresolved && i.RequiresEms);
        bool anySecurityRequiresFire = siteSec.ActiveIncidents.Any(static i => i.Unresolved && i.RequiresFire);
        bool anyForcedOrTamperPacs = world.TurbineFleet.Turbines.Any(static t =>
                t.SafeSecurityPacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER)
            || subTel.SubstationSecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
            || subTel.BessSecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
            || subTel.SubstationThermalCamStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
            || subTel.BessThermalCamStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
            || subTel.SubstationOtIdsStatus is SecuritySensorStatus.MOTION_ALERT or SecuritySensorStatus.TAMPER
            || subTel.BessOtIdsStatus is SecuritySensorStatus.MOTION_ALERT or SecuritySensorStatus.TAMPER;

        // Note: benign single-zone wind/wildlife perimeter nuisances (ActiveNuisanceTicksRemaining > 0 with NO real incident)
        // intentionally do NOT qualify for Police dispatch — preserving municipal false-dispatch stakes!
        bool policeQualifies = anyTurbineFire
            || anyElecFire
            || activeRescueNeeded
            || anyUnresolvedSecurity
            || anyForcedOrTamperPacs
            || (wo.EmergencyRole == EmergencyUnitRole.POLICE_INVESTIGATIVE && anyPendingForensics);

        return wo.EmergencyAgency switch
        {
            EmergencyAgencyType.FIRE => anyTurbineFire || anyElecFire || activeWildfire || anySecurityRequiresFire || (targetTurbine?.SafeTelemetry.SmokeDetected == true),
            EmergencyAgencyType.EMS => anyTurbineFire || anyElecFire || anyCatastrophic || activeRescueNeeded || anySecurityRequiresEms,
            EmergencyAgencyType.SAR => anyTurbineFire || anyCatastrophic || activeWildfire || activeRescueNeeded || extremeFlood || anySecurityRequiresEms,
            EmergencyAgencyType.POLICE => policeQualifies,
            _ => true
        };
    }

    private static void EmitAuthorizedCrewPacsAndObservations(
        WorkOrderRecord wo,
        long tick,
        WeatherSiteState weather,
        List<EventEnvelope> emitted,
        bool isExit,
        double crewFatiguePct,
        double fatigueRoll01)
    {
        bool fatiguedDoorHeldOpen = isExit && crewFatiguePct <= 35.0 && fatigueRoll01 < 0.28;
        string crewName = wo.AssignedCrewName ?? "Plant Field Crew";

        emitted.Add(new EventEnvelope(
            EventId: $"crew-pacs-{(isExit ? "exit" : "entry")}-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "CREW_PACS_ACCESS",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"{crewName} PACS {(isExit ? "exit" : "entry")} at {wo.TargetEntityId}.",
            Metadata: new Dictionary<string, string>
            {
                ["phase"] = isExit ? "EXIT" : "ENTRY",
                ["doorHeldOpen"] = fatiguedDoorHeldOpen ? "true" : "false",
                ["crewName"] = crewName
            }));

        // Non-Sensor Operational Event: Authorized crew badge/gate access log (never silenciable)
        emitted.Add(new EventEnvelope(
            EventId: $"sec-crew-{(isExit ? "out" : "in")}-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: isExit ? "AUTHORIZED_CREW_PACS_EXIT" : "AUTHORIZED_CREW_PACS_ENTRY",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: isExit ? "SEC-102" : "SEC-101",
            Summary: isExit
                ? $"[{wo.TargetEntityId}] Authorized PACS badge exit logged for {crewName} ({wo.WorkOrderId})."
                : $"[{wo.TargetEntityId}] Authorized PACS badge access granted for {crewName} ({wo.WorkOrderId}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site PACS Access Audit Log (Authorized Crew)"
            }));

        // Qualitative Non-Sensor Operational Event: Field Personnel Security Observation (SEC-210)
        if (!isExit && !IsSecurityDispatchTemplate(wo.TemplateId) && !IsWeatherBureauForecastTemplate(wo.TemplateId))
        {
            var siteSec = weather.SafeSiteSecurity;
            var matchingInc = siteSec.ActiveIncidents.FirstOrDefault(i =>
                (i.Unresolved || i.ForensicEvidencePending)
                && (string.Equals(i.ZoneId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(i.TargetEntityId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase)));
            if (matchingInc is not null)
            {
                string detail = matchingInc.TunnelingAttempt
                    ? "disturbed soil and excavation beneath the perimeter fence footing"
                    : (matchingInc.Stage == SecurityIncidentStage.PROTEST
                        ? "unauthorized demonstrators gathered along the entry roadway"
                        : "fresh wire-cutter marks, pry tooling scratches, and boot prints heading into the array");
                emitted.Add(new EventEnvelope(
                    EventId: $"sec-obs-{wo.WorkOrderId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "FIELD_PERSONNEL_SECURITY_OBSERVATION",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-210",
                    Summary: $"{wo.TargetEntityId}: Field crew security report ({crewName}): observed {detail}.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Field Crew Visual Observation ({crewName})"
                    }));
            }
        }
    }

    private static bool IsSecurityDispatchTemplate(string? templateId) =>
        !string.IsNullOrWhiteSpace(templateId)
        && templateId.StartsWith("pw-security-", StringComparison.OrdinalIgnoreCase);

    private static bool IsWeatherBureauForecastTemplate(string? templateId) =>
        string.Equals(templateId, "pw-nws-weather-forecast-briefing", StringComparison.OrdinalIgnoreCase);

    private static bool IsNonRecallableSecurityOrder(string? templateId) =>
        string.Equals(templateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);

    private static void ExecuteSecurityDispatchCompletion(
        WorkOrderRecord wo,
        SimulationWorldState world,
        EngineTickInput input,
        List<EventEnvelope> emitted)
    {
        string crewName = wo.AssignedCrewName ?? "Plant Field Crew";
        string loc = wo.TargetEntityId;
        var siteSec = world.WeatherSite.SafeSiteSecurity;
        var subTel = world.PlantBessGrid.SafeSubstationTelemetry;
        var targetTurbine = world.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, loc, StringComparison.OrdinalIgnoreCase));

        var matchingInc = siteSec.ActiveIncidents.FirstOrDefault(i =>
            (i.Unresolved || i.ForensicEvidencePending)
            && (string.Equals(i.ZoneId, loc, StringComparison.OrdinalIgnoreCase)
                || string.Equals(i.TargetEntityId, loc, StringComparison.OrdinalIgnoreCase)));

        bool physicalTamperDetected = (targetTurbine is not null
                && targetTurbine.SafeSecurityPacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_HELD_OPEN)
            || (string.Equals(loc, "SUB-001", StringComparison.OrdinalIgnoreCase)
                && (subTel.SubstationSecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_HELD_OPEN
                    || subTel.SubstationOtIdsStatus is SecuritySensorStatus.MOTION_ALERT or SecuritySensorStatus.TAMPER))
            || (string.Equals(loc, "BES-001", StringComparison.OrdinalIgnoreCase)
                && (subTel.BessSecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_HELD_OPEN
                    || subTel.BessOtIdsStatus is SecuritySensorStatus.MOTION_ALERT or SecuritySensorStatus.TAMPER));

        // Rule 4: Armed intruder encounter -> immediate CRITICAL SCADA alarm + Facility Security Lockdown until Police clear!
        bool armedEncounter = matchingInc is not null
            && matchingInc.Unresolved
            && (matchingInc.ResolvedOutcome == SecurityIncidentOutcome.ARMED_ASSAULT
                || matchingInc.ShelterInPlaceActive
                || (matchingInc.ResolvedOutcome == SecurityIncidentOutcome.NONE
                    && input.Rng.DeriveSubstream($"sec-armed-{wo.WorkOrderId}").NextUnitDouble() < 0.08));

        if (armedEncounter)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"sec-worker-armed-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: loc,
                EventType: "SECURITY_ARMED_INTRUDER_LOCKDOWN",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SEC-902",
                Summary: $"{loc}: Facility Security Lockdown activated. {crewName} identified armed intruder at {loc}.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Field Crew Emergency Security Report ({crewName})",
                    ["workOrderId"] = wo.WorkOrderId
                }));

            emitted.Add(new EventEnvelope(
                EventId: $"int-armed-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: loc,
                EventType: "INTERNAL_WORKER_ARMED_INTRUDER",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"Worker encountered armed intruder at {loc}."));
            return;
        }

        // Job 1: Patrol / Survey Location
        if (string.Equals(wo.TemplateId, "pw-security-patrol", StringComparison.OrdinalIgnoreCase))
        {
            if (matchingInc is not null || physicalTamperDetected)
            {
                string detail = matchingInc is not null
                    ? (matchingInc.Unresolved
                        ? $"Confirmed intruder activity ({matchingInc.Stage}) and tampered barrier/controls at {loc}."
                        : $"Signs of recent tampering/damage ({matchingInc.ResolvedOutcome}); fences/locks disturbed.")
                    : $"Unlatched or tampered physical enclosure/door contacts at {loc}.";

                emitted.Add(new EventEnvelope(
                    EventId: $"sec-patrol-find-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: loc,
                    EventType: "FIELD_PERSONNEL_SECURITY_OBSERVATION",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-210",
                    Summary: $"{loc}: Security patrol report ({crewName}): {detail}",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Security Patrol & Tamper Survey ({crewName})",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }
            else
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"sec-patrol-clear-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: loc,
                    EventType: "SECURITY_PATROL_ALL_CLEAR",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-104",
                    Summary: $"{loc}: Security patrol all clear ({crewName}). Zero signs of intruders or tampering.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Security Patrol & Tamper Survey ({crewName})",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }
            return;
        }

        // Job 2: Maintain Location Sentry (3 Hours — Non-Recallable)
        if (string.Equals(wo.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"sec-sentry-done-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: loc,
                EventType: "SECURITY_SENTRY_COMPLETED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SEC-104",
                Summary: $"{loc}: 3-hour security sentry complete ({crewName}). Crew entering 90-minute recovery.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Site Security Sentry Watch ({crewName})",
                    ["workOrderId"] = wo.WorkOrderId
                }));
            return;
        }

        // Job 3: Security Sensor Test & Physical Inspection
        if (string.Equals(wo.TemplateId, "pw-security-test-inspection", StringComparison.OrdinalIgnoreCase))
        {
            bool isOffshore = world.WeatherSite.SiteAccessMode == SiteAccessMode.OFFSHORE;
            var hostSecuritySensors = new List<SensorHealthRecord>();

            if (world.WeatherSite.SensorHealth is not null)
            {
                hostSecuritySensors.AddRange(world.WeatherSite.SensorHealth.Where(s =>
                    string.Equals(s.Category, "Security", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.HostEntityId, loc, StringComparison.OrdinalIgnoreCase)));
            }
            if (world.PlantBessGrid.SensorHealth is not null)
            {
                hostSecuritySensors.AddRange(world.PlantBessGrid.SensorHealth.Where(s =>
                    string.Equals(s.Category, "Security", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.HostEntityId, loc, StringComparison.OrdinalIgnoreCase)));
            }
            if (targetTurbine?.Sensors is not null)
            {
                hostSecuritySensors.AddRange(targetTurbine.Sensors.Where(s =>
                    string.Equals(s.Category, "Security", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.HostEntityId, loc, StringComparison.OrdinalIgnoreCase)));
            }

            int testedPass = 0;
            var failedSensors = new List<string>();
            int bypassedCount = 0;

            foreach (var sensor in hostSecuritySensors)
            {
                bool bypassedOffshore = isOffshore
                    && (sensor.SensorId.StartsWith("FNC-", StringComparison.OrdinalIgnoreCase)
                        || sensor.SensorId.StartsWith("GAT-", StringComparison.OrdinalIgnoreCase));
                if (bypassedOffshore)
                {
                    bypassedCount++;
                    continue;
                }

                bool faulted = sensor.HardwareFaultActive || sensor.SoftGlitchActive || sensor.RebootTicksRemaining > 0 || sensor.HealthPct <= 0.0;
                if (faulted)
                {
                    failedSensors.Add(sensor.SensorId);
                    continue;
                }

                // Purposefully trigger the real OEM SCADA alarm for each functioning security sensor in the group!
                var oemAlerts = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(sensor.SensorId);
                var primaryOem = oemAlerts.FirstOrDefault();
                if (primaryOem is not null)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"sec-test-{sensor.SensorId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: loc,
                        EventType: "SECURITY_SENSOR_LIVE_TEST_TRIGGERED",
                        Severity: primaryOem.Severity,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: primaryOem.AlarmCode,
                        Summary: $"{loc}: [TEST] Live security sensor test triggered {sensor.DisplayName} ({sensor.SensorId}). Verified SCADA alarm {primaryOem.AlarmCode}.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = $"Security Test & Inspection ({crewName})",
                            ["sensorId"] = sensor.SensorId,
                            ["isSecurityTest"] = "true",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                    testedPass++;
                }
            }

            bool anyIssue = failedSensors.Count > 0 || physicalTamperDetected || matchingInc is not null;
            string sensorClause = hostSecuritySensors.Count == 0
                ? "No electronic security sensors installed at this location; physical locks, doors, and perimeter hardware inspected."
                : (failedSensors.Count > 0
                    ? $"Tested {testedPass} sensor(s) OK. Failed/unresponsive: {string.Join(", ", failedSensors)}."
                    : $"All {testedPass} installed security sensor(s) triggered live [TEST] SCADA alarms and verified functional{(bypassedCount > 0 ? $" ({bypassedCount} offshore-bypassed)" : string.Empty)}.");
            string physicalClause = (physicalTamperDetected || matchingInc is not null)
                ? " Physical inspection found signs of tampering, damage, or intruder activity."
                : " Physical locks, doors, hatches, controls, and fences intact.";

            emitted.Add(new EventEnvelope(
                EventId: $"sec-test-rpt-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: loc,
                EventType: "SECURITY_TEST_INSPECTION_REPORT",
                Severity: anyIssue ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: anyIssue ? "SEC-210" : "SEC-105",
                Summary: $"{loc}: Security test and inspection report ({crewName}): {sensorClause}{physicalClause}",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Security Test & Inspection Report ({crewName})",
                    ["workOrderId"] = wo.WorkOrderId,
                    ["testedPassCount"] = testedPass.ToString(CultureInfo.InvariantCulture),
                    ["failedSensorCount"] = failedSensors.Count.ToString(CultureInfo.InvariantCulture)
                }));
        }
    }

    private static void HandleFalseEmergencyDispatch(
        WorkOrderRecord wo,
        long tick,
        int currentDay,
        List<int> falseDispatchDays,
        List<EventEnvelope> emitted,
        ref AuthorityFineNotice? pendingFine)
    {
        falseDispatchDays.RemoveAll(d => d < currentDay - FalseDispatchRollingWindowDays);
        falseDispatchDays.Add(currentDay);
        int offenseCount = falseDispatchDays.Count;
        string agencyLabel = wo.AssignedCrewName ?? wo.EmergencyAgency.ToString();

        if (offenseCount == 1)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"auth-warn-{wo.WorkOrderId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "AUTHORITY_FALSE_DISPATCH_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "AUTH-201",
                Summary: $"{wo.TargetEntityId}: Local authorities warning: {agencyLabel} found no qualifying emergency. First needless call carries $0 fee; repeat calls within 30 days incur municipal fines.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "County Emergency Dispatch & Municipal Authorities",
                    ["offenseCount30d"] = "1"
                }));
            return;
        }

        double fineUsd = 25_000.0 * (offenseCount - 1);
        string msg =
            $"Local authorities have levied a serious municipal fine of ${fineUsd:N0} against WindPark Operations.\n\n" +
            $"Your careless and needless dispatch of {agencyLabel} to '{wo.TargetEntityId}' (offense #{offenseCount} within 30 days) diverted critical public emergency resources from the community with no qualifying emergency present.\n\n" +
            $"The ${fineUsd:N0} penalty has been deducted immediately from plant operating funds. Further false dispatches will incur escalating fines.";

        pendingFine = new AuthorityFineNotice(
            NoticeId: $"fine-{tick}-{offenseCount}",
            Tick: tick,
            DayNumber: currentDay,
            AgencyName: agencyLabel,
            DispatchedLocationId: wo.TargetEntityId,
            OffenseNumberIn30Days: offenseCount,
            FineAmountUsd: fineUsd,
            Message: msg);

        emitted.Add(new EventEnvelope(
            EventId: $"auth-fine-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "AUTHORITY_FALSE_DISPATCH_FINE",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "AUTH-401",
            Summary: $"{wo.TargetEntityId}: Municipal fine levied (${fineUsd:N0}). Needless dispatch of {agencyLabel} (offense #{offenseCount} in 30 days).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "County Municipal Emergency Authority",
                ["costUsd"] = fineUsd.ToString(CultureInfo.InvariantCulture),
                ["offenseCount30d"] = offenseCount.ToString(CultureInfo.InvariantCulture),
                ["workOrderId"] = wo.WorkOrderId,
                ["crewId"] = wo.AssignedCrewId ?? string.Empty
            }));
    }

    private static void HandleOshaProceduralLotoViolation(
        WorkOrderRecord wo,
        long tick,
        int currentDay,
        List<int> oshaViolationDays,
        List<EventEnvelope> emitted,
        ref AuthorityFineNotice? pendingFine)
    {
        oshaViolationDays.RemoveAll(d => d < currentDay - FalseDispatchRollingWindowDays);
        oshaViolationDays.Add(currentDay);
        int offenseCount = oshaViolationDays.Count;
        double fineUsd = DispatchPricingPolicy.ComputeOshaProceduralFineUsd(offenseCount);
        string crewLabel = wo.AssignedCrewName ?? "Field Maintenance Crew";

        string msg =
            $"OSHA Field Safety Compliance has issued a procedural LOTO citation of ${fineUsd:N0} against WindPark Operations (offense #{offenseCount} within 30 days).\n\n" +
            $"Lockout/Tagout at '{wo.TargetEntityId}' was removed while {crewLabel} had exited the work zone but was still demobilizing tools and personnel on the pad ({wo.WorkOrderId}).\n\n" +
            $"No crew injury and no equipment damage occurred, and the completed repair remains intact. Wait until the work order shows RETURNING (En Route to Maintenance Bay) before removing LOTO. Repeat procedural violations within 30 days escalate up to $50,000.";

        pendingFine = new AuthorityFineNotice(
            NoticeId: $"osha-loto-{tick}-{offenseCount}",
            Tick: tick,
            DayNumber: currentDay,
            AgencyName: "OSHA Field Safety Compliance",
            DispatchedLocationId: wo.TargetEntityId,
            OffenseNumberIn30Days: offenseCount,
            FineAmountUsd: fineUsd,
            Message: msg);

        emitted.Add(new EventEnvelope(
            EventId: $"osha-loto-proc-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "OSHA_LOTO_PROCEDURAL_VIOLATION",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOTO-401",
            Summary: $"{wo.TargetEntityId}: OSHA procedural LOTO violation (${fineUsd:N0}, offense #{offenseCount} in 30d). LOTO removed during crew demobilization (no injury, no equipment damage).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "OSHA Field Safety Compliance Audit",
                ["workOrderId"] = wo.WorkOrderId,
                ["costUsd"] = fineUsd.ToString(CultureInfo.InvariantCulture),
                ["offenseCount30d"] = offenseCount.ToString(CultureInfo.InvariantCulture),
                ["injuryOccurred"] = "false",
                ["equipmentDamaged"] = "false"
            }));
    }

    private static ElectricalAssetState? ResolveElectricalAssetForTarget(
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        string? targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId)) return null;
        if (targetId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase))
        {
            return electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
        }
        return electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, targetId, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsLocationLotoReady(
        WorkOrderRecord wo,
        TurbineUnitState? targetTurbine,
        ElectricalAssetState? targetElec,
        PlantBessGridState? plantBessGrid = null)
    {
        if (!wo.RequiresLoto || wo.LotoScope == LotoScope.NONE)
        {
            return true;
        }

        if (wo.LotoScope == LotoScope.ELECTRICAL_ASSET)
        {
            bool lotoOk = targetElec is not null && targetElec.LotoLocked && !targetElec.BreakerClosed;
            if (!lotoOk) return false;

            if (plantBessGrid is not null && string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
            {
                var racks = plantBessGrid.SafeSubstationTelemetry.SafeRacks;
                if (wo.TargetEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase))
                {
                    var rack = racks.FirstOrDefault(r => string.Equals(r.RackId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                    return rack is null || rack.RackSocPct <= BessRackTelemetry.ConstructionMaxSocPct + 0.01;
                }
                return racks.All(static r => r.RackSocPct <= BessRackTelemetry.ConstructionMaxSocPct + 0.01);
            }

            return true;
        }

        return targetTurbine is not null && IsTurbineReadyForLotoCrew(targetTurbine);
    }

    private static void EmitCrewLotoRequestWarning(
        List<EventEnvelope> emitted,
        long tick,
        string workOrderId,
        string targetId,
        WorkOrderType workType,
        WorkOrderSubsystem subsystem,
        LotoScope scope)
    {
        string scopeLabel = scope == LotoScope.ELECTRICAL_ASSET
            ? "Electrical LOTO isolation"
            : "turbine Park & LOTO isolation";

        emitted.Add(new EventEnvelope(
            EventId: $"loto-req-{workOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: targetId,
            EventType: "CREW_LOTO_REQUESTED",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOTO-200",
            Summary: $"{targetId}: Crew holding for isolation ({workType}, {subsystem}). Awaiting {scopeLabel} clearance.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Field Maintenance Crew Radio Request ({workOrderId})",
                ["workOrderId"] = workOrderId,
                ["targetSubsystem"] = subsystem.ToString(),
                ["lotoScope"] = scope.ToString()
            }));
    }

    private sealed record LotoBreachScenario(
        string AlarmCode,
        string SensorSource,
        string Summary,
        double FineUsd,
        double RescueCostUsd,
        bool CauseFire = false,
        bool CatastrophicFailure = false,
        bool SealDestroyed = false,
        bool GroundFault = false,
        bool LpsDestroyed = false,
        bool HarnessRescue = false);

    private static LotoBreachScenario BuildLotoBreachScenario(WorkOrderRecord wo)
    {
        if (wo.LotoScope == LotoScope.ELECTRICAL_ASSET)
        {
            if (string.Equals(wo.TargetEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
                || wo.TargetSubsystem == WorkOrderSubsystem.BESS_PCS)
            {
                return new(
                    AlarmCode: "FIRE-904",
                    SensorSource: "BESS Rack Thermal Runaway & Fire Alarm (BES-001)",
                    Summary: $"{wo.TargetEntityId}: Electrical LOTO breach at BESS yard. Re-energizing 1500 V DC racks during maintenance caused lithium thermal-runaway fire and technician injury. Fire and EMS dispatched. OSHA fine: $130,000. Rescue: $30,000.",
                    FineUsd: 130_000.0,
                    RescueCostUsd: 30_000.0,
                    CauseFire: true,
                    CatastrophicFailure: true);
            }

            if (string.Equals(wo.TargetEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase))
            {
                return new(
                    AlarmCode: "EMS-910",
                    SensorSource: "138 kV Main Substation Arc-Flash Relay (SUB-001)",
                    Summary: $"{wo.TargetEntityId}: Electrical LOTO breach at 138 kV switchyard. Closing disconnect during HV busbar work caused arc-flash blast, electrocution injury, and transformer fire. Fire and EMS dispatched. OSHA fine: $150,000. Rescue: $32,000.",
                    FineUsd: 150_000.0,
                    RescueCostUsd: 32_000.0,
                    CauseFire: true,
                    CatastrophicFailure: true);
            }

            return new(
                AlarmCode: "EMS-911",
                SensorSource: $"34.5 kV Collector Feeder Protection Relay ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: Electrical LOTO breach on 34.5 kV feeder. Energizing MV line during splice work caused electrocution injury and feeder fault. EMS and Fire dispatched. OSHA fine: $125,000. Rescue: $26,000.",
                FineUsd: 125_000.0,
                RescueCostUsd: 26_000.0,
                CatastrophicFailure: true,
                GroundFault: true);
        }

        return wo.TargetSubsystem switch
        {
            WorkOrderSubsystem.DRIVETRAIN_GEARBOX => new(
                AlarmCode: "FIRE-903",
                SensorSource: $"Nacelle Fire & EMS Emergency Beacon ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during gearbox service. Lubricant ignited with oil sump open; nacelle fire active and technician injured. Fire and High-Angle EMS dispatched. OSHA fine: $95,000. Rescue: $24,000.",
                FineUsd: 95_000.0,
                RescueCostUsd: 24_000.0,
                CauseFire: true,
                CatastrophicFailure: true,
                HarnessRescue: true),

            WorkOrderSubsystem.CONVERTER_ELECTRICAL => new(
                AlarmCode: "EMS-903",
                SensorSource: $"Switchgear Arc-Flash Relay & EMS Dispatch ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during electrical work. Re-energizing switchgear with panels open caused arc-flash explosion, technician injury, and converter fire. EMS and Fire dispatched. OSHA fine: $120,000. Rescue: $28,000.",
                FineUsd: 120_000.0,
                RescueCostUsd: 28_000.0,
                CauseFire: true,
                CatastrophicFailure: true,
                GroundFault: true),

            WorkOrderSubsystem.ROTOR_BLADES_PITCH => new(
                AlarmCode: "EMS-902",
                SensorSource: $"Hub Emergency Stop Pull-Cord & Rescue Command ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during rotor/pitch work. Pitch hydraulics and rotor unlocked while technician occupied hub; crush injury and actuator rupture. High-Angle Rescue and EMS dispatched. OSHA fine: $110,000. Rescue: $26,000.",
                FineUsd: 110_000.0,
                RescueCostUsd: 26_000.0,
                CatastrophicFailure: true,
                HarnessRescue: true),

            WorkOrderSubsystem.BRAKING_SPEED => new(
                AlarmCode: "EMS-904",
                SensorSource: $"Nacelle Trauma Alert & EMS Dispatch ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during brake service. High-speed shaft rotated with guards removed; technician trauma and shattered brake disc. EMS and Technical Rescue dispatched. OSHA fine: $105,000. Rescue: $22,000.",
                FineUsd: 105_000.0,
                RescueCostUsd: 22_000.0,
                CatastrophicFailure: true,
                HarnessRescue: true),

            WorkOrderSubsystem.GENERATOR_STATOR => new(
                AlarmCode: "EMS-906",
                SensorSource: $"Generator Thermal/Arc Sensor & EMS Dispatch ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during generator work. Generator energized with stator hatches open; winding flashover ignited fire and injured technician. Fire and EMS dispatched. OSHA fine: $100,000. Rescue: $25,000.",
                FineUsd: 100_000.0,
                RescueCostUsd: 25_000.0,
                CauseFire: true,
                CatastrophicFailure: true),

            WorkOrderSubsystem.NACELLE_HOUSING_SEAL => new(
                AlarmCode: "EMS-907",
                SensorSource: $"Crew Man-Down Radio & High-Angle Rescue ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during nacelle roof sealing. Unexpected yaw/rotor motion left technician suspended on fall-arrest harness; roof hatch damaged. High-Angle Rope Rescue dispatched. OSHA fine: $75,000. Rescue: $20,000.",
                FineUsd: 75_000.0,
                RescueCostUsd: 20_000.0,
                SealDestroyed: true,
                HarnessRescue: true),

            WorkOrderSubsystem.CMS_ANCILLARY => new(
                AlarmCode: "EMS-908",
                SensorSource: $"Tower-Base Crew Emergency Call & EMS ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during grounds/CMS work. Rotor sweep struck crew beneath tower; technician injured and CMS/LPS sensors damaged. EMS dispatched. OSHA fine: $65,000. Rescue: $16,000.",
                FineUsd: 65_000.0,
                RescueCostUsd: 16_000.0,
                LpsDestroyed: true),

            _ => new(
                AlarmCode: "EMS-905",
                SensorSource: $"Nacelle Yaw-Deck Emergency Radio & Rescue ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during nacelle/yaw work. Yaw drive engaged while crew occupied yaw ring; technician pinned and yaw pinion sheared. High-Angle Rescue and EMS dispatched. OSHA fine: $85,000. Rescue: $22,000.",
                FineUsd: 85_000.0,
                RescueCostUsd: 22_000.0,
                CatastrophicFailure: true,
                HarnessRescue: true)
        };
    }

    public static bool IsClearWeatherForRoutineInspection(WeatherSiteState weather) =>
        weather.PrecipitationMmph < 1.0 && weather.FreeStreamWindSpeedMps < 14.0;

    public static bool IsTurbineSafelyParked(TurbineUnitState turbine) =>
        turbine.TransitionPhase == TurbineTransitionPhase.NONE
        && (turbine.ParkedByOperator
            || turbine.LotoLocked
            || turbine.OperationalState is TurbineOperationalState.PITCH_TO_FEATHER or TurbineOperationalState.LOTO_MAINTENANCE);

    public static bool IsTurbineReadyForLotoCrew(TurbineUnitState turbine) =>
        turbine.LotoLocked
        && turbine.TransitionPhase == TurbineTransitionPhase.NONE
        && !turbine.BreakerClosed;

    public static bool HasOtherWarningOrCriticalSystemAlert(
        SimulationWorldState world,
        IReadOnlyList<EventEnvelope> incomingEvents)
    {
        if (world.WeatherSite.PrecipitationMmph >= 5.0 || world.WeatherSite.FreeStreamWindSpeedMps >= 14.0)
        {
            return true;
        }

        if (world.PlantBessGrid.PlantPosture is PlantPosture.EMERGENCY_PLANT_TRIP or PlantPosture.STORM_HIGH_WIND_SAFE_MODE)
        {
            return true;
        }

        foreach (var t in world.TurbineFleet.Turbines)
        {
            if (t.GroundFaultAlarm
                || t.CatastrophicFailure
                || t.NacelleFireActive
                || !t.PlcHeartbeatOk
                || t.NacelleMoistureAlert
                || t.OperationalState == TurbineOperationalState.FAULT_TRIP
                || t.SafeTelemetry.GearboxOilLevelPct <= 30.0)
            {
                return true;
            }
        }

        return incomingEvents.Any(static e =>
            e.Visibility == EventVisibility.PLAYER_SCADA
            && e.SourceEngine != EngineId.CHAOS_ENGINE
            && e.Severity >= AlarmSeverity.WARNING
            && !string.Equals(e.AlarmCode, "MAINT-205", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(e.AlarmCode, "LOTO-200", StringComparison.OrdinalIgnoreCase));
    }

    private static void HandleHirePlantCrew(
        EngineTickInput input,
        SimulationWorldState world,
        int maxHireable,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted)
    {
        var plantCrews = roster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).ToList();
        if (plantCrews.Count >= Math.Max(1, maxHireable))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-hire-cap-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: null,
                EventType: "PLANT_CREW_HIRE_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-205",
                Summary: $"OPS: Crew hire rejected. Workforce at maximum capacity ({plantCrews.Count}/{maxHireable}).",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Site Operations HR & Shift Desk" }));
            return;
        }

        if (world.PlantBessGrid.CashBalanceUsd < PlantCrewHiringCostUsd)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-hire-funds-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: null,
                EventType: "PLANT_CREW_HIRE_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-205",
                Summary: $"OPS: Crew hire rejected. Insufficient funds (Required: ${PlantCrewHiringCostUsd:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0}).",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Site Operations HR & Shift Desk" }));
            return;
        }

        // Allocate next unused PLT-XX slot (PLT-01 is reserved for starter plant-crew-alpha).
        int nextSlot = 2;
        while (roster.Any(c =>
            string.Equals(c.CrewId, $"plant-crew-{nextSlot}", StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.EffectiveUnitCode, $"PLT-{nextSlot:D2}", StringComparison.OrdinalIgnoreCase)))
        {
            nextSlot++;
        }

        string phonetic = nextSlot <= PlantCrewDesignations.Length
            ? PlantCrewDesignations[nextSlot - 1]
            : $"Unit {nextSlot}";
        string crewId = $"plant-crew-{nextSlot}";
        string unitCode = $"PLT-{nextSlot:D2}";
        string displayName = $"Plant Field Crew {phonetic}";

        int insertIdx = roster.FindLastIndex(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        var newCrew = new CrewUnitState(
            CrewId: crewId,
            DisplayName: displayName,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            EmergencyAgency: EmergencyAgencyType.NONE,
            EmergencyRole: EmergencyUnitRole.NONE,
            HomeStation: "On-Site Maintenance Bay (Admin HQ)",
            BaseEtaMin: 15,
            Status: CrewOperationalStatus.NOMINAL,
            FatiguePct: 100.0,
            CooldownTicksRemaining: 0,
            AssignedWorkOrderId: null,
            CurrentTaskSummary: "Standby: Ready for dispatch",
            WeatherWindLimitMps: 15.0,
            IsRemoteMutualAid: false,
            UnitCode: unitCode,
            CustomName: null);

        if (insertIdx >= 0) roster.Insert(insertIdx + 1, newCrew);
        else roster.Insert(0, newCrew);

        emitted.Add(new EventEnvelope(
            EventId: $"crew-hired-{crewId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: crewId,
            EventType: "PLANT_CREW_HIRED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-101",
            Summary: $"OPS: Onboarded {displayName} ({plantCrews.Count + 1}/{maxHireable} plant crews). Onboarding: ${PlantCrewHiringCostUsd:N0}. Payroll: +${ExtraPlantCrewHourlyPayrollUsd:N0}/hr.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site Operations HR & Shift Desk",
                ["costUsd"] = PlantCrewHiringCostUsd.ToString(CultureInfo.InvariantCulture),
                ["crewId"] = crewId
            }));
    }

    private static void HandleDismissPlantCrew(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted)
    {
        var plantCrews = roster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).ToList();
        if (plantCrews.Count <= 1)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-dismiss-min-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: null,
                EventType: "PLANT_CREW_DISMISS_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-206",
                Summary: "OPS: Crew dismissal rejected. Minimum 1 on-site plant crew required.",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Site Operations HR & Shift Desk" }));
            return;
        }

        CrewUnitState? target = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? plantCrews.FirstOrDefault(c => string.Equals(c.CrewId, cmd.TargetEntityId, StringComparison.OrdinalIgnoreCase))
            : plantCrews.LastOrDefault(c => c.Status is CrewOperationalStatus.NOMINAL or CrewOperationalStatus.FATIGUED);

        if (target is null || target.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY or CrewOperationalStatus.CREW_REST)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-dismiss-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: target?.CrewId,
                EventType: "PLANT_CREW_DISMISS_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-206",
                Summary: "OPS: Crew dismissal rejected. Crew assigned to active work, emergency, or mandatory rest.",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Site Operations HR & Shift Desk" }));
            return;
        }

        roster.RemoveAll(c => string.Equals(c.CrewId, target.CrewId, StringComparison.OrdinalIgnoreCase));
        emitted.Add(new EventEnvelope(
            EventId: $"crew-dismissed-{target.CrewId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: target.CrewId,
            EventType: "PLANT_CREW_DISMISSED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-102",
            Summary: $"OPS: Dismissed {target.DisplayName} ({plantCrews.Count - 1} plant crew(s) remaining). Payroll reduced by ${ExtraPlantCrewHourlyPayrollUsd:N0}/hr.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site Operations HR & Shift Desk",
                ["crewId"] = target.CrewId
            }));
    }

    private static void HandleOrderCrewRest(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted)
    {
        string? crewId = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? cmd.TargetEntityId
            : (cmd.Payload.TryGetValue("crewId", out string? payloadCrewId) ? payloadCrewId : null);

        if (string.IsNullOrWhiteSpace(crewId))
        {
            return;
        }

        int idx = roster.FindIndex(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return;
        }

        var crew = roster[idx];
        if (crew.ResourceType != DispatchResourceType.PLANT_WORKFORCE)
        {
            return;
        }

        if (crew.Status == CrewOperationalStatus.CREW_REST)
        {
            return;
        }

        if (crew.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-rest-busy-{crew.CrewId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: crew.CrewId,
                EventType: "CREW_REST_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-207",
                Summary: $"{crew.DisplayName}: Crew rest rejected. Crew assigned to active task or emergency.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                    ["crewId"] = crew.CrewId
                }));
            return;
        }

        // Preserve HomeStation (On-Site Maintenance Bay / Admin HQ) since crew members take personal vehicles home.
        roster[idx] = crew with
        {
            Status = CrewOperationalStatus.CREW_REST,
            CooldownTicksRemaining = MandatoryCrewRestMinutes,
            AssignedWorkOrderId = null,
            AssignedLocationId = null,
            CurrentTaskSummary = $"Mandatory 24-Hour Crew Rest: {FormatRestCountdown(MandatoryCrewRestMinutes)} remaining (5x Fatigue Recovery)"
        };

        emitted.Add(new EventEnvelope(
            EventId: $"crew-rest-start-{crew.CrewId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: crew.CrewId,
            EventType: "CREW_REST_STARTED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-103",
            Summary: $"{crew.EffectiveUnitCode} ({crew.EffectiveDisplayName}): Mandatory 24-hour crew rest started. Unavailable until rest expires (5x recovery).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                ["crewId"] = crew.CrewId
            }));
    }

    private static void HandleRenamePlantCrew(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted)
    {
        string? crewId = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? cmd.TargetEntityId
            : (cmd.Payload.TryGetValue("crewId", out string? payloadCrewId) ? payloadCrewId : null);

        if (string.IsNullOrWhiteSpace(crewId))
        {
            return;
        }

        int idx = roster.FindIndex(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return;
        }

        var crew = roster[idx];
        if (crew.ResourceType != DispatchResourceType.PLANT_WORKFORCE)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-rename-rej-{crew.CrewId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: crew.CrewId,
                EventType: "PLANT_CREW_RENAME_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-208",
                Summary: $"{crew.EffectiveUnitCode}: Crew rename rejected. Custom names apply only to on-site plant field crews.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Site Operations HR & Shift Desk",
                    ["crewId"] = crew.CrewId
                }));
            return;
        }

        cmd.Payload.TryGetValue("customName", out string? rawName);
        string? sanitized = CrewUnitState.SanitizeCustomName(rawName);
        string unitCode = crew.EffectiveUnitCode;
        var updated = crew with { UnitCode = unitCode, CustomName = sanitized };
        roster[idx] = updated;

        string summary = sanitized is null
            ? $"{unitCode}: Custom crew name cleared. Reverted to default designation ({crew.DisplayName})."
            : $"{unitCode}: Plant crew display name updated to \"{sanitized}\".";

        emitted.Add(new EventEnvelope(
            EventId: $"crew-renamed-{crew.CrewId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: crew.CrewId,
            EventType: "PLANT_CREW_RENAMED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-105",
            Summary: summary,
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site Operations HR & Shift Desk",
                ["crewId"] = crew.CrewId,
                ["unitCode"] = unitCode,
                ["customName"] = sanitized ?? string.Empty
            }));
    }

    private static string FormatRestCountdown(int remainingMinutes)
    {
        int clamped = Math.Max(0, remainingMinutes);
        int hours = clamped / 60;
        int mins = clamped % 60;
        return $"{hours:D2}h {mins:D2}m";
    }

    private static int NextWorkOrderSequence(IReadOnlyList<WorkOrderRecord> orders)
    {
        int maxSeq = 0;
        foreach (var order in orders)
        {
            if (string.IsNullOrWhiteSpace(order.WorkOrderId)) continue;
            int lastDash = order.WorkOrderId.LastIndexOf('-');
            if (lastDash >= 0 && lastDash + 1 < order.WorkOrderId.Length
                && int.TryParse(order.WorkOrderId[(lastDash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seq)
                && seq > maxSeq)
            {
                maxSeq = seq;
            }
        }
        return Math.Max(orders.Count, maxSeq) + 1;
    }

    private static string GenerateWorkOrderId(
        string typeCode,
        string roleCode,
        string targetEntityId,
        IReadOnlyList<WorkOrderRecord> existingOrders,
        ref int orderIndex)
    {
        string typeToken = string.IsNullOrWhiteSpace(typeCode) ? "MNT" : typeCode.Trim().ToUpperInvariant();
        string roleToken = string.IsNullOrWhiteSpace(roleCode) ? "TASK" : roleCode.Trim().ToUpperInvariant();
        string locToken = string.IsNullOrWhiteSpace(targetEntityId) ? "PLT-000" : targetEntityId.Trim().ToUpperInvariant();

        string candidate;
        do
        {
            candidate = $"{typeToken}-{roleToken}-{locToken}-{orderIndex:D3}";
            orderIndex++;
        }
        while (existingOrders.Any(o => string.Equals(o.WorkOrderId, candidate, StringComparison.OrdinalIgnoreCase)));

        return candidate;
    }

    private static (string TypeCode, string RoleCode) ResolveWorkOrderCodes(
        DispatchOrderTemplate? template,
        WorkOrderType workType,
        WorkOrderSubsystem subsystem,
        EmergencyAgencyType agency,
        EmergencyUnitRole role)
    {
        if (template is not null)
        {
            return (template.EffectiveWorkOrderTypeCode, template.EffectiveWorkOrderRoleCode);
        }

        if (agency != EmergencyAgencyType.NONE)
        {
            return agency switch
            {
                EmergencyAgencyType.POLICE => ("POL", role switch
                {
                    EmergencyUnitRole.POLICE_K9 => "KNIN",
                    EmergencyUnitRole.POLICE_INVESTIGATIVE => "INVS",
                    _ => "SQUD"
                }),
                EmergencyAgencyType.FIRE => ("FIR", role switch
                {
                    EmergencyUnitRole.FIRE_WILDFIRE_TRUCK => "BRSH",
                    EmergencyUnitRole.FIRE_LADDER_COMPANY => "LADR",
                    EmergencyUnitRole.FIRE_HIGH_RISE_AERIAL => "AERI",
                    _ => "PUMP"
                }),
                EmergencyAgencyType.EMS => ("EMS", "AMBL"),
                EmergencyAgencyType.SAR => ("SAR", role switch
                {
                    EmergencyUnitRole.SAR_AERIAL_HELICOPTER => "HELI",
                    _ => "HARN"
                }),
                _ => ("EMS", "AMBL")
            };
        }

        return workType switch
        {
            WorkOrderType.ROUTINE_COMPLIANCE => ("INS", "COMP"),
            WorkOrderType.EMERGENCY_SAFETY_INSPECTION => ("INS", "SAFE"),
            WorkOrderType.LONGEVITY_INSPECTION => ("INS", "LNGV"),
            WorkOrderType.MAJOR_COMPONENT_SWAP => ("HMC", "SWAP"),
            WorkOrderType.PREVENTIVE => ("MNT", "PREV"),
            WorkOrderType.EMERGENCY_RESCUE_RESPONSE => ("EMS", "AMBL"),
            _ => ("MNT", subsystem switch
            {
                WorkOrderSubsystem.DRIVETRAIN_GEARBOX => "GEAR",
                WorkOrderSubsystem.ROTOR_BLADES_PITCH => "PTCH",
                WorkOrderSubsystem.GENERATOR_STATOR => "GENR",
                WorkOrderSubsystem.BRAKING_SPEED => "BRAK",
                WorkOrderSubsystem.NACELLE_HOUSING_SEAL => "SEAL",
                WorkOrderSubsystem.CONVERTER_ELECTRICAL => "CONV",
                WorkOrderSubsystem.CMS_ANCILLARY => "SENS",
                WorkOrderSubsystem.MV_FEEDER_SUBSTATION => "SUBS",
                WorkOrderSubsystem.BESS_PCS => "BESS",
                WorkOrderSubsystem.CIVIL_ROAD_PAD => "ROAD",
                _ => "YAWN"
            })
        };
    }

    private static string FormatInspectionKind(RoutineInspectionKind? kind) => kind switch
    {
        RoutineInspectionKind.SAFETY_INSPECTION => "Safety Inspection",
        RoutineInspectionKind.GROUNDS_INSPECTION => "Grounds Inspection",
        _ => "Compliance Inspection"
    };

    private static void HandleExpediteWorkOrder(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<WorkOrderRecord> orders,
        List<PartsShipmentRecord> shipments,
        List<EventEnvelope> emitted)
    {
        string? woId = cmd.Payload.TryGetValue("workOrderId", out string? pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid
            : cmd.TargetEntityId;
        if (string.IsNullOrWhiteSpace(woId)) return;

        int shipIdx = shipments.FindIndex(s =>
            (string.Equals(s.WorkOrderId, woId, StringComparison.OrdinalIgnoreCase)
             || string.Equals(s.ShipmentId, woId, StringComparison.OrdinalIgnoreCase))
            && !s.Arrived
            && !s.Expedited);
        if (shipIdx < 0) return;

        var ship = shipments[shipIdx];
        int cutTicks = Math.Max(1, ship.DeliveryTicksRemaining / 2);
        shipments[shipIdx] = ship with
        {
            DeliveryTicksRemaining = cutTicks,
            Expedited = true
        };

        int woIdx = orders.FindIndex(o => string.Equals(o.WorkOrderId, ship.WorkOrderId, StringComparison.OrdinalIgnoreCase));
        if (woIdx >= 0)
        {
            orders[woIdx] = orders[woIdx] with { ExpeditedFreight = true };
        }

        emitted.Add(new EventEnvelope(
            EventId: $"log-exp-{ship.ShipmentId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: ship.TargetEntityId,
            EventType: "PARTS_EXPEDITE_FEE",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOG-103",
            Summary: $"{ship.TargetEntityId}: Upgraded {ship.ComponentName} ({ship.WorkOrderId}) to expedited freight (+${ship.ExpediteFeeUsd:N0}). Remaining ETA: {cutTicks / 60.0:F1}h.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                ["workOrderId"] = ship.WorkOrderId,
                ["shipmentId"] = ship.ShipmentId,
                ["costUsd"] = ship.ExpediteFeeUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private static void AdvanceLogisticsAndCranes(
        List<PartsShipmentRecord> shipments,
        List<CraneBookingRecord> cranes,
        IReadOnlyList<WorkOrderRecord> orders,
        WeatherSiteState weather,
        int stepMinutes,
        long tick,
        List<EventEnvelope> emitted)
    {
        for (int i = 0; i < shipments.Count; i++)
        {
            var s = shipments[i];
            if (s.Arrived) continue;

            var wo = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, s.WorkOrderId, StringComparison.OrdinalIgnoreCase));
            if (wo is not null && wo.Status is WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
            {
                shipments[i] = s with { DeliveryTicksRemaining = 0, Arrived = true };
                continue;
            }

            int nextTicks = Math.Max(0, s.DeliveryTicksRemaining - stepMinutes);
            bool arrivedNow = nextTicks <= 0;
            shipments[i] = s with { DeliveryTicksRemaining = nextTicks, Arrived = arrivedNow };

            if (arrivedNow)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"log-arr-{s.ShipmentId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: s.TargetEntityId,
                    EventType: "PARTS_SHIPMENT_ARRIVED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "LOG-101",
                    Summary: $"{s.TargetEntityId}: Major component delivered on site: {s.ComponentName} ({s.WorkOrderId}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                        ["workOrderId"] = s.WorkOrderId,
                        ["shipmentId"] = s.ShipmentId
                    }));
            }
        }

        for (int i = 0; i < cranes.Count; i++)
        {
            var c = cranes[i];
            if (c.Status == CraneBookingStatus.RELEASED) continue;

            bool isConstructionBooking = c.WorkOrderId.StartsWith("CONSTR-", StringComparison.OrdinalIgnoreCase);
            var wo = isConstructionBooking
                ? null
                : orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, c.WorkOrderId, StringComparison.OrdinalIgnoreCase));

            if (!isConstructionBooking
                && (wo is null || wo.Status is WorkOrderStatus.DEMOBILIZING or WorkOrderStatus.RETURNING or WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED))
            {
                cranes[i] = c with { Status = CraneBookingStatus.RELEASED, MobilizationTicksRemaining = 0 };
                continue;
            }

            if (c.Status == CraneBookingStatus.MOBILIZING)
            {
                int nextMob = Math.Max(0, c.MobilizationTicksRemaining - stepMinutes);
                if (nextMob > 0)
                {
                    cranes[i] = c with { MobilizationTicksRemaining = nextMob };
                    continue;
                }

                var arrivedStatus = weather.CraneMobilizationAllowed
                    ? CraneBookingStatus.READY
                    : CraneBookingStatus.WEATHER_STANDBY;
                cranes[i] = c with { MobilizationTicksRemaining = 0, Status = arrivedStatus };

                emitted.Add(new EventEnvelope(
                    EventId: $"log-crn-mob-{c.BookingId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: c.TargetEntityId,
                    EventType: "CRANE_MOBILIZED_ON_SITE",
                    Severity: arrivedStatus == CraneBookingStatus.WEATHER_STANDBY ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: arrivedStatus == CraneBookingStatus.WEATHER_STANDBY ? "LOG-201" : "LOG-102",
                    Summary: arrivedStatus == CraneBookingStatus.WEATHER_STANDBY
                        ? $"{c.TargetEntityId}: {c.AssetLabel} mobilized ({c.WorkOrderId}). Held on WEATHER STANDBY (${c.DailyStandbyRateUsd:N0}/day) due to wind/wave limit."
                        : $"[{c.TargetEntityId}] {c.AssetLabel} mobilized and READY for lift ({c.WorkOrderId}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                        ["workOrderId"] = c.WorkOrderId,
                        ["bookingId"] = c.BookingId
                    }));
                continue;
            }

            // Mobilized on site: check wind/wave crane gate!
            if (!weather.CraneMobilizationAllowed)
            {
                bool enteringStandby = c.Status != CraneBookingStatus.WEATHER_STANDBY;
                double tickStandbyFee = Math.Round(c.DailyStandbyRateUsd * (stepMinutes / 1440.0), 2);
                double nextAccrued = Math.Round(c.AccruedStandbyFeesUsd + tickStandbyFee, 2);
                cranes[i] = c with
                {
                    Status = CraneBookingStatus.WEATHER_STANDBY,
                    AccruedStandbyFeesUsd = nextAccrued
                };

                if (tickStandbyFee > 0.0)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"log-crn-fee-{c.BookingId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.TargetEntityId,
                        EventType: "CRANE_STANDBY_FEE",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: $"{c.TargetEntityId}: {c.AssetLabel} weather-standby fee accrued (${tickStandbyFee:N2}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["bookingId"] = c.BookingId,
                            ["workOrderId"] = c.WorkOrderId,
                            ["costUsd"] = tickStandbyFee.ToString(CultureInfo.InvariantCulture)
                        }));
                }

                if (enteringStandby)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"log-crn-stby-{c.BookingId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.TargetEntityId,
                        EventType: "CRANE_WEATHER_STANDBY",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOG-201",
                        Summary: $"{c.TargetEntityId}: {c.AssetLabel} placed on WEATHER STANDBY (${c.DailyStandbyRateUsd:N0}/day). Wind {weather.FreeStreamWindSpeedMps:F1} m/s exceeds lift limit.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                            ["workOrderId"] = c.WorkOrderId,
                            ["bookingId"] = c.BookingId
                        }));
                }
            }
            else
            {
                bool wasStandby = c.Status == CraneBookingStatus.WEATHER_STANDBY;
                var nextStatus = wo is not null && wo.Status is WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.LOTO_ISOLATION
                    ? CraneBookingStatus.LIFTING
                    : CraneBookingStatus.READY;
                cranes[i] = c with { Status = nextStatus };

                if (wasStandby)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"log-crn-clr-{c.BookingId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.TargetEntityId,
                        EventType: "CRANE_WEATHER_CLEAR",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOG-104",
                        Summary: $"{c.TargetEntityId}: Wind window clear. {c.AssetLabel} off weather standby and ready for lift (accrued standby: ${c.AccruedStandbyFeesUsd:N0}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                            ["workOrderId"] = c.WorkOrderId,
                            ["bookingId"] = c.BookingId
                        }));
                }
            }
        }

        // Keep completed/released logistics history bounded to 20 entries so memory stays flat on multi-year runs.
        TrimLogisticsHistory(shipments, static s => s.Arrived, 20);
        TrimLogisticsHistory(cranes, static c => c.Status == CraneBookingStatus.RELEASED, 20);
    }

    private static void TrimLogisticsHistory<T>(List<T> items, Func<T, bool> isClosed, int maxClosed)
    {
        int closedCount = items.Count(isClosed);
        if (closedCount <= maxClosed) return;
        int toRemove = closedCount - maxClosed;
        for (int i = 0; i < items.Count && toRemove > 0; i++)
        {
            if (isClosed(items[i]))
            {
                items.RemoveAt(i);
                i--;
                toRemove--;
            }
        }
    }

    private void HandleOrderNewTurbine(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        List<CraneBookingRecord> cranes,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref ConstructionProjectRecord? activeConstruction)
    {
        if (activeConstruction is not null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: activeConstruction.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-201",
                Summary: $"SITE: Construction order rejected. Build active for {activeConstruction.TurbineId} ({activeConstruction.Stage})."));
            return;
        }

        if (_activeMap is null || _activeMap.ExpansionPads.Count == 0)
        {
            return;
        }

        var existingIds = turbines.Select(static t => t.TurbineId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextPad = _activeMap.ExpansionPads
            .OrderBy(static p => p.PadIndex)
            .FirstOrDefault(p => !existingIds.Contains(p.TurbineId));

        if (nextPad is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-full-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SITE",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-202",
                Summary: $"SITE: Construction order rejected. All {_activeMap.MaxPads} engineered pads commissioned."));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        int tierTurbineCap = ExpansionPricingPolicy.GetMaxTurbinesForTier(currentTier, _activeMap.MaxPads, _activeMap.StartingTurbineCount);
        int requiredTier = Math.Max(1, Math.Max(nextPad.SubstationTierRequired,
            ExpansionPricingPolicy.ResolveRequiredSubstationTierForPad(nextPad.PadIndex, _activeMap.MaxPads, _activeMap.StartingTurbineCount)));
        if (currentTier <= 0 || requiredTier > currentTier || turbines.Count >= tierTurbineCap)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-tier-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SUB-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: currentTier <= 0
                    ? $"SITE: Construction order rejected. Substation Tier 1 not present for Pad #{nextPad.PadIndex} ({nextPad.TurbineId})."
                    : $"SITE: Construction order rejected. Pad #{nextPad.PadIndex} ({nextPad.TurbineId}) requires Substation Tier {Math.Max(requiredTier, currentTier + 1)} (current: Tier {currentTier}, cap {tierTurbineCap} turbines)."));
            return;
        }

        bool explicitModelRequested = cmd.Payload.TryGetValue("modelId", out string? rawMid) && !string.IsNullOrWhiteSpace(rawMid);
        string requestedModelId = explicitModelRequested
            ? rawMid!.Trim()
            : (_activeMap.AvailableTurbineModels.FirstOrDefault() ?? "geared-dfig-3mw");

        TurbineModelPreset? model = _turbineModels is not null && _turbineModels.TryGetValue(requestedModelId, out var foundModel)
            ? foundModel
            : (!explicitModelRequested ? _turbineModels?.Values.FirstOrDefault() : null);

        if (model is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-badmodel-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: nextPad.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"SITE: Construction order rejected. Unknown turbine model '{requestedModelId}'."));
            return;
        }

        // BL-060: Enforce map siteAccessMode, rotor diameter cap, allowMegaTurbines, and Substation Tier (Tier 4 for Mega-Class).
        var (eligible, eligibilityBlock) = ExpansionPricingPolicy.CheckTurbineModelEligibility(model, _activeMap, currentTier);
        bool inMapCatalog = _activeMap.AvailableTurbineModels.Count == 0
            || _activeMap.AvailableTurbineModels.Any(m => string.Equals(m, model.ModelId, StringComparison.OrdinalIgnoreCase));
        if (!eligible || !inMapCatalog)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-modelgate-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: nextPad.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"SITE: Construction order rejected for {model.DisplayName}. {eligibilityBlock ?? $"Model is not permitted on {_activeMap.DisplayName}."}"));
            return;
        }

        double capexUsd = ExpansionPricingPolicy.ComputeTurbineCapexUsd(model, _activeMap);

        if (world.PlantBessGrid.CashBalanceUsd < capexUsd)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: nextPad.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-204",
                Summary: $"SITE: Construction order rejected for {nextPad.TurbineId} ({requestedModelId}). Insufficient funds (Required: ${capexUsd:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        // Only require LOTO / corridor shutdown on turbines that already exist on the farm!
        var reqAdj = nextPad.AdjacentLotoUnitIds.Where(id => existingIds.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var reqCorr = nextPad.CraneCorridorUnitIds.Where(id => existingIds.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string projectId = $"CONSTR-{nextPad.TurbineId}";

        var craneSpec = MajorComponentLogisticsCatalog.CreateConstructionCraneSpec(weather.SiteAccessMode, _activeMap.EconomyProfile.HeavyLiftCostMultiplier);
        cranes.Add(new CraneBookingRecord(
            BookingId: $"CRN-{projectId}",
            WorkOrderId: projectId,
            TargetEntityId: nextPad.TurbineId,
            AssetLabel: craneSpec.CraneAssetLabel,
            Status: CraneBookingStatus.MOBILIZING,
            MobilizationTicksRemaining: craneSpec.CraneMobilizationMinutes,
            DailyStandbyRateUsd: craneSpec.DailyStandbyRateUsd,
            AccruedStandbyFeesUsd: 0.0,
            IsOffshoreJackUp: weather.SiteAccessMode == SiteAccessMode.OFFSHORE));

        activeConstruction = new ConstructionProjectRecord(
            ProjectId: projectId,
            PadIndex: nextPad.PadIndex,
            TurbineId: nextPad.TurbineId,
            ModelId: model?.ModelId ?? requestedModelId,
            FeederId: nextPad.FeederId,
            Position: nextPad.Position,
            Stage: ConstructionStage.FOUNDATION_STAGING,
            StageTicksRemaining: 4,
            RequiredAdjacentLotoUnitIds: reqAdj,
            RequiredCorridorShutdownUnitIds: reqCorr,
            RequiresFullFarmOutage: existingIds.Count > 0,
            CapexUsd: capexUsd,
            GateBlockedReason: reqAdj.Count > 0 ? $"Awaiting Park + LOTO on adjacent units: {string.Join(", ", reqAdj)}" : null);

        // BL-050: Spawn live-updating Master Capital Work Order + 4 linked per-phase child Work Orders!
        string modelLabel = model?.DisplayName ?? requestedModelId;
        orders.Add(new WorkOrderRecord(
            WorkOrderId: projectId,
            TargetEntityId: nextPad.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: reqAdj.Count > 0 ? WorkOrderStatus.WAITING_OFFLINE_WINDOW : WorkOrderStatus.IN_PROGRESS,
            RequiresLoto: reqAdj.Count > 0 || existingIds.Count > 0,
            RemainingWorkTicks: 17,
            EstimatedCostUsd: capexUsd,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Build {nextPad.TurbineId} ({modelLabel}, Pad #{nextPad.PadIndex}) | Stage 1/4",
            AssignedCrewName: "Capital Construction Contractor",
            BaseCostUsd: capexUsd,
            RequiresHeavyCrane: true,
            MajorComponentName: $"{modelLabel} Tower, Nacelle & Rotor Kit",
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsMasterWorkOrder: true,
            IsCapitalExpansion: true,
            ExpansionProjectId: projectId,
            PhaseIndex: 1,
            PhaseTotalCount: 4,
            GateBlockedReason: activeConstruction.GateBlockedReason));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P1",
            TargetEntityId: nextPad.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
            WorkType: WorkOrderType.CIVIL_REPAIR,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: reqAdj.Count > 0 ? WorkOrderStatus.WAITING_OFFLINE_WINDOW : WorkOrderStatus.IN_PROGRESS,
            RequiresLoto: reqAdj.Count > 0,
            RemainingWorkTicks: 4,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Phase 1/4: Foundation Staging & Civil Prep (Pad #{nextPad.PadIndex})",
            AssignedCrewName: "Civil & Foundation Crew",
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 1,
            PhaseTotalCount: 4,
            GateBlockedReason: activeConstruction.GateBlockedReason));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P2",
            TargetEntityId: nextPad.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
            WorkType: WorkOrderType.CIVIL_REPAIR,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.QUEUED,
            RequiresLoto: false,
            RemainingWorkTicks: 4,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Phase 2/4: Heavy Crane / Blade Corridor Transit",
            AssignedCrewName: craneSpec.CraneAssetLabel,
            RequiresHeavyCrane: true,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 2,
            PhaseTotalCount: 4,
            GateBlockedReason: "Queued: waiting for Phase 1/4 Foundation Staging."));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P3",
            TargetEntityId: nextPad.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.ROTOR_BLADES_PITCH,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.QUEUED,
            RequiresLoto: reqAdj.Count > 0,
            RemainingWorkTicks: 6,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Phase 3/4: Tower, Nacelle & Rotor Erection",
            AssignedCrewName: craneSpec.CraneAssetLabel,
            RequiresHeavyCrane: true,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 3,
            PhaseTotalCount: 4,
            GateBlockedReason: "Queued: waiting for Phase 2/4 Crane Transit."));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P4",
            TargetEntityId: nextPad.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.QUEUED,
            RequiresLoto: existingIds.Count > 0,
            RemainingWorkTicks: 3,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Phase 4/4: Electrical Tie-In & Commissioning ({nextPad.FeederId})",
            AssignedCrewName: "HV Commissioning Crew",
            LotoScope: LotoScope.ELECTRICAL_ASSET,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 4,
            PhaseTotalCount: 4,
            GateBlockedReason: "Queued: waiting for Phase 3/4 Tower Erection."));

        emitted.Add(new EventEnvelope(
            EventId: $"exp-start-{nextPad.TurbineId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: nextPad.TurbineId,
            EventType: "CONSTRUCTION_CAPEX",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-100",
            Summary: $"{nextPad.TurbineId}: Ordered {model?.DisplayName ?? requestedModelId} on Pad #{nextPad.PadIndex} ({nextPad.FeederId}) for ${capexUsd:N0}. Stage 1/4: Foundation & Staging initiated.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Construction Desk",
                ["projectId"] = projectId,
                ["costUsd"] = capexUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private void HandleOrderTurbineRepower(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        List<CraneBookingRecord> cranes,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref ConstructionProjectRecord? activeConstruction)
    {
        if (_activeMap is null) return;

        if (activeConstruction is not null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: activeConstruction.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-201",
                Summary: $"SITE: Repower order rejected. Active turbine construction project '{activeConstruction.ProjectId}' is already in progress."));
            return;
        }

        string targetTurbineId = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? cmd.TargetEntityId.Trim()
            : (cmd.Payload.TryGetValue("turbineId", out var rawTid) ? rawTid.Trim() : string.Empty);

        var targetUnit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, targetTurbineId, StringComparison.OrdinalIgnoreCase));
        if (targetUnit is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-notfound-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: string.IsNullOrWhiteSpace(targetTurbineId) ? "SITE" : targetTurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"SITE: Repower order rejected. Commissioned turbine '{targetTurbineId}' was not found."));
            return;
        }

        string requestedModelId = cmd.Payload.TryGetValue("modelId", out string? rawMid) && !string.IsNullOrWhiteSpace(rawMid)
            ? rawMid.Trim()
            : string.Empty;

        TurbineModelPreset? targetModel = _turbineModels is not null && !string.IsNullOrWhiteSpace(requestedModelId) && _turbineModels.TryGetValue(requestedModelId, out var tm)
            ? tm
            : null;
        if (targetModel is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-badmodel-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetUnit.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"{targetUnit.TurbineId}: Repower order rejected. Unknown target turbine model '{requestedModelId}'."));
            return;
        }

        if (string.Equals(targetModel.ModelId, targetUnit.ModelId, StringComparison.OrdinalIgnoreCase))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-same-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetUnit.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"{targetUnit.TurbineId}: Repower order rejected. Unit is already running {targetModel.DisplayName}."));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        var (eligible, eligibilityBlock) = ExpansionPricingPolicy.CheckTurbineModelEligibility(targetModel, _activeMap, currentTier);
        bool inMapCatalog = _activeMap.AvailableTurbineModels.Count == 0
            || _activeMap.AvailableTurbineModels.Any(m => string.Equals(m, targetModel.ModelId, StringComparison.OrdinalIgnoreCase));
        if (!eligible || !inMapCatalog)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-gate-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetUnit.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"{targetUnit.TurbineId}: Repower order rejected for {targetModel.DisplayName}. {eligibilityBlock ?? $"Model is not permitted on {_activeMap.DisplayName}."}"));
            return;
        }

        TurbineModelPreset? retiredModel = _turbineModels is not null && _turbineModels.TryGetValue(targetUnit.ModelId, out var rm)
            ? rm
            : null;
        var (grossCapex, salvageCredit, netCapex) = ExpansionPricingPolicy.ComputeTurbineRepowerPricing(
            targetModel,
            retiredModel,
            _activeMap,
            targetUnit.OverallHealthPct);

        if (world.PlantBessGrid.CashBalanceUsd < netCapex)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetUnit.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-204",
                Summary: $"{targetUnit.TurbineId}: Repower order rejected ({targetModel.DisplayName}). Insufficient funds (Net CAPEX: ${netCapex:N0} after ${salvageCredit:N0} salvage credit. Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        int padIndex = 1;
        if (targetUnit.TurbineId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(targetUnit.TurbineId[4..], out int parsedPad)
            && parsedPad > 0)
        {
            padIndex = parsedPad;
        }

        // Target unit itself MUST be parked + LOTO-locked for decommissioning/foundation reinforcement & erection!
        var reqAdj = new List<string> { targetUnit.TurbineId };
        var nearbyNeighbors = turbines
            .Where(t => !string.Equals(t.TurbineId, targetUnit.TurbineId, StringComparison.OrdinalIgnoreCase))
            .Select(t => (Unit: t, Dist: double.Hypot(t.Position.XM - targetUnit.Position.XM, t.Position.YM - targetUnit.Position.YM)))
            .Where(static x => x.Dist <= 650.0)
            .OrderBy(static x => x.Dist)
            .Take(1)
            .Select(static x => x.Unit.TurbineId)
            .ToList();
        reqAdj.AddRange(nearbyNeighbors);

        var reqCorr = nearbyNeighbors.ToList();
        string projectId = $"CONSTR-REPOWER-{targetUnit.TurbineId}";
        int foundationTicks = Math.Max(2, (int)Math.Round(4.0 * Math.Clamp(targetModel.RepowerFoundationSpeedMultiplier, 0.25, 1.0)));

        var craneSpec = MajorComponentLogisticsCatalog.CreateConstructionCraneSpec(weather.SiteAccessMode, _activeMap.EconomyProfile.HeavyLiftCostMultiplier);
        cranes.Add(new CraneBookingRecord(
            BookingId: $"CRN-{projectId}",
            WorkOrderId: projectId,
            TargetEntityId: targetUnit.TurbineId,
            AssetLabel: craneSpec.CraneAssetLabel,
            Status: CraneBookingStatus.MOBILIZING,
            MobilizationTicksRemaining: craneSpec.CraneMobilizationMinutes,
            DailyStandbyRateUsd: craneSpec.DailyStandbyRateUsd,
            AccruedStandbyFeesUsd: 0.0,
            IsOffshoreJackUp: weather.SiteAccessMode == SiteAccessMode.OFFSHORE));

        string initialGate = $"Awaiting Park + LOTO on repower target & adjacent units: {string.Join(", ", reqAdj)}";
        activeConstruction = new ConstructionProjectRecord(
            ProjectId: projectId,
            PadIndex: padIndex,
            TurbineId: targetUnit.TurbineId,
            ModelId: targetModel.ModelId,
            FeederId: targetUnit.FeederId,
            Position: targetUnit.Position,
            Stage: ConstructionStage.FOUNDATION_STAGING,
            StageTicksRemaining: foundationTicks,
            RequiredAdjacentLotoUnitIds: reqAdj,
            RequiredCorridorShutdownUnitIds: reqCorr,
            RequiresFullFarmOutage: turbines.Count > 1,
            CapexUsd: netCapex,
            GateBlockedReason: initialGate,
            ProjectKind: ConstructionProjectKind.REPOWER_EXISTING,
            SalvageCreditUsd: salvageCredit,
            PreviousModelId: targetUnit.ModelId);

        string retiredLabel = retiredModel?.DisplayName ?? targetUnit.ModelId;
        int totalTicks = foundationTicks + 13;
        orders.Add(new WorkOrderRecord(
            WorkOrderId: projectId,
            TargetEntityId: targetUnit.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.WAITING_OFFLINE_WINDOW,
            RequiresLoto: true,
            RemainingWorkTicks: totalTicks,
            EstimatedCostUsd: netCapex,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Repower {targetUnit.TurbineId} ({retiredLabel} -> {targetModel.DisplayName}) | Stage 1/4",
            AssignedCrewName: "Capital Repowering Contractor",
            BaseCostUsd: grossCapex,
            RequiresHeavyCrane: true,
            MajorComponentName: $"{targetModel.DisplayName} Repower Kit (Salvage Credit: ${salvageCredit:N0})",
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsMasterWorkOrder: true,
            IsCapitalExpansion: true,
            ExpansionProjectId: projectId,
            PhaseIndex: 1,
            PhaseTotalCount: 4,
            GateBlockedReason: initialGate));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P1",
            TargetEntityId: targetUnit.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
            WorkType: WorkOrderType.CIVIL_REPAIR,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.WAITING_OFFLINE_WINDOW,
            RequiresLoto: true,
            RemainingWorkTicks: foundationTicks,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Phase 1/4: Decommission & Pad Reinforcement ({targetUnit.TurbineId})",
            AssignedCrewName: "Civil & Repowering Crew",
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 1,
            PhaseTotalCount: 4,
            GateBlockedReason: initialGate));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P2",
            TargetEntityId: targetUnit.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
            WorkType: WorkOrderType.CIVIL_REPAIR,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.QUEUED,
            RequiresLoto: false,
            RemainingWorkTicks: 4,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: "Phase 2/4: Heavy Crane / Blade Corridor Transit",
            AssignedCrewName: craneSpec.CraneAssetLabel,
            RequiresHeavyCrane: true,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 2,
            PhaseTotalCount: 4,
            GateBlockedReason: "Queued: waiting for Phase 1/4 Decommission & Pad Reinforcement."));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P3",
            TargetEntityId: targetUnit.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.ROTOR_BLADES_PITCH,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.QUEUED,
            RequiresLoto: true,
            RemainingWorkTicks: 6,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: "Phase 3/4: Repowered Tower, Nacelle & Rotor Erection",
            AssignedCrewName: craneSpec.CraneAssetLabel,
            RequiresHeavyCrane: true,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 3,
            PhaseTotalCount: 4,
            GateBlockedReason: "Queued: waiting for Phase 2/4 Crane Transit."));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P4",
            TargetEntityId: targetUnit.TurbineId,
            TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.QUEUED,
            RequiresLoto: true,
            RemainingWorkTicks: 3,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Phase 4/4: Electrical Tie-In & Re-Commissioning ({targetUnit.FeederId})",
            AssignedCrewName: "HV Commissioning Crew",
            LotoScope: LotoScope.ELECTRICAL_ASSET,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 4,
            PhaseTotalCount: 4,
            GateBlockedReason: "Queued: waiting for Phase 3/4 Tower Erection."));

        emitted.Add(new EventEnvelope(
            EventId: $"exp-repower-start-{targetUnit.TurbineId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: targetUnit.TurbineId,
            EventType: "CONSTRUCTION_CAPEX",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-100",
            Summary: $"{targetUnit.TurbineId}: Funded phased repowering from {retiredLabel} to {targetModel.DisplayName} (Net CAPEX: ${netCapex:N0} after ${salvageCredit:N0} salvage credit). Stage 1/4 status: awaiting Park + LOTO isolation.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Repowering Desk",
                ["projectId"] = projectId,
                ["costUsd"] = netCapex.ToString(CultureInfo.InvariantCulture),
                ["salvageCreditUsd"] = salvageCredit.ToString(CultureInfo.InvariantCulture),
                ["previousModelId"] = targetUnit.ModelId,
                ["targetModelId"] = targetModel.ModelId
            }));
    }

    private void HandleOrderSubstationUpgrade(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref SubstationUpgradeProjectRecord? activeUpgrade)
    {
        if (activeUpgrade is not null || _activeMap is null) return;

        int currentTier = world.PlantBessGrid.SubstationTier;
        if (currentTier >= ExpansionPricingPolicy.MaxSubstationTier)
        {
            return;
        }

        int targetTier = currentTier + 1;
        if (cmd.Payload.TryGetValue("targetTier", out var rawReqTier)
            && int.TryParse(rawReqTier, CultureInfo.InvariantCulture, out int requestedTier)
            && requestedTier != targetTier)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-sub-seq-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SUB-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-204",
                Summary: $"SUB-001: Substation upgrade to Tier {requestedTier} rejected. Tiers must be built in order (next required: Tier {targetTier})."));
            return;
        }

        double capexUsd = ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(targetTier, _activeMap);
        if (world.PlantBessGrid.CashBalanceUsd < capexUsd)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-sub-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SUB-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-205",
                Summary: $"SUB-001: Substation Tier {targetTier} construction rejected. Insufficient funds (Required: ${capexUsd:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        bool isGreenfieldBuild = currentTier <= 0;
        string upgradeId = $"SUB-UPG-T{targetTier}";
        activeUpgrade = new SubstationUpgradeProjectRecord(
            UpgradeId: upgradeId,
            TargetTier: targetTier,
            CapexUsd: capexUsd,
            TicksRemaining: 5,
            RequiresFullSubstationLoto: !isGreenfieldBuild,
            GateBlockedReason: isGreenfieldBuild
                ? null
                : "Awaiting SUB-001 breaker open + Electrical LOTO for transformer tie-in.");

        // BL-050: Spawn Master Capital Work Order + 2 linked per-phase child orders for Substation Tier Construction/Upgrade!
        orders.Add(new WorkOrderRecord(
            WorkOrderId: upgradeId,
            TargetEntityId: "SUB-001",
            TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: isGreenfieldBuild ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
            RequiresLoto: !isGreenfieldBuild,
            RemainingWorkTicks: 5,
            EstimatedCostUsd: capexUsd,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: isGreenfieldBuild
                ? $"Build Tier {targetTier} Substation (SUB-001) | Greenfield"
                : $"Substation Tier {targetTier} Upgrade (SUB-001) | Awaiting LOTO",
            AssignedCrewName: "HV Switchyard Engineering Contractor",
            LotoScope: isGreenfieldBuild ? LotoScope.NONE : LotoScope.ELECTRICAL_ASSET,
            BaseCostUsd: capexUsd,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsMasterWorkOrder: true,
            IsCapitalExpansion: true,
            ExpansionProjectId: upgradeId,
            PhaseIndex: 1,
            PhaseTotalCount: 2,
            GateBlockedReason: activeUpgrade.GateBlockedReason));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{upgradeId}-P1",
            TargetEntityId: "SUB-001",
            TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: isGreenfieldBuild ? WorkOrderStatus.COMPLETED : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
            RequiresLoto: !isGreenfieldBuild,
            RemainingWorkTicks: isGreenfieldBuild ? 0 : 1,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: isGreenfieldBuild
                ? "Phase 1/2: Greenfield Substation Pad & Grounding Complete"
                : "Phase 1/2: Switchyard Isolation & SUB-001 Electrical LOTO Gate",
            AssignedCrewName: isGreenfieldBuild ? "HV Switchyard Engineering Contractor" : "Operator Isolation Required",
            LotoScope: isGreenfieldBuild ? LotoScope.NONE : LotoScope.ELECTRICAL_ASSET,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: upgradeId,
            ExpansionProjectId: upgradeId,
            PhaseIndex: 1,
            PhaseTotalCount: 2,
            GateBlockedReason: "Required LOTO safety clearance is not verified."));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{upgradeId}-P2",
            TargetEntityId: "SUB-001",
            TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.QUEUED,
            RequiresLoto: true,
            RemainingWorkTicks: 5,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Phase 2/2: Busbar, 138kV Transformer & Tier {targetTier} Re-Commissioning",
            AssignedCrewName: "HV Switchyard Engineering Contractor",
            LotoScope: LotoScope.ELECTRICAL_ASSET,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: upgradeId,
            ExpansionProjectId: upgradeId,
            PhaseIndex: 2,
            PhaseTotalCount: 2,
            GateBlockedReason: "Queued: waiting for Phase 1/2 LOTO safety clearance."));

        emitted.Add(new EventEnvelope(
            EventId: $"exp-sub-start-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SUB-001",
            EventType: "SUBSTATION_UPGRADE_CAPEX",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-110",
            Summary: $"SUB-001: Substation Tier {targetTier} upgrade funded (${capexUsd:N0}). Awaiting SUB-001 electrical LOTO for tie-in.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Construction Desk",
                ["upgradeId"] = upgradeId,
                ["costUsd"] = capexUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private void HandleOrderNewBessRack(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref BessConstructionProjectRecord? activeBessConstruction)
    {
        if (activeBessConstruction is not null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-210",
                Summary: $"BES-001: BESS rack construction order rejected. Rack {activeBessConstruction.TargetRackId} is already under construction."));
            return;
        }

        if (_activeMap is null) return;

        var existingRacks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        var existingIds = existingRacks.Select(static r => r.RackId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextSlot = _activeMap.SafeBessExpansionSlots
            .OrderBy(static s => s.SlotIndex)
            .FirstOrDefault(s => !existingIds.Contains(s.RackId));

        if (nextSlot is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-max-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-211",
                Summary: "BES-001: All pre-engineered BESS rack bays on this map are already commissioned."));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        if (currentTier <= 0 || currentTier < nextSlot.RequiredSubstationTier)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-tier-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BESS-203",
                Summary: currentTier <= 0
                    ? $"BES-001: Rack {nextSlot.RackId} construction rejected. Substation Tier 1 not present."
                    : $"BES-001: Rack {nextSlot.RackId} construction rejected. Requires Substation Tier {nextSlot.RequiredSubstationTier} (current: Tier {currentTier})."));
            return;
        }

        double capexUsd = ExpansionPricingPolicy.ComputeBessRackCapexUsd(nextSlot, _activeMap);
        if (world.PlantBessGrid.CashBalanceUsd < capexUsd)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-212",
                Summary: $"BES-001: Rack {nextSlot.RackId} construction rejected. Insufficient funds (Required: ${capexUsd:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        int totalTicks = BessConstructionProjectRecord.DefaultBuildTicks;
        var (socGateCleared, lotoGateCleared, gateBlockedReason) = EvaluateBessConstructionGates(world.PlantBessGrid, electricalAssets);
        bool gatesCleared = socGateCleared && lotoGateCleared;
        string projectId = $"BESS-BUILD-{nextSlot.SlotIndex:00}";

        activeBessConstruction = new BessConstructionProjectRecord(
            ProjectId: projectId,
            TargetRackId: nextSlot.RackId,
            SlotIndex: nextSlot.SlotIndex,
            NominalPowerMw: nextSlot.NominalPowerMw,
            NominalCapacityKwh: nextSlot.NominalCapacityKwh,
            CapexUsd: capexUsd,
            TicksRemaining: totalTicks,
            TotalTicks: totalTicks,
            RackSpecLabel: nextSlot.RackSpecLabel,
            SocGateCleared: socGateCleared,
            LotoGateCleared: lotoGateCleared,
            GateBlockedReason: gateBlockedReason);

        // Spawn Master Capital Work Order + 2 linked Phase Children for 3-day External BESS Specialist installation.
        orders.Add(new WorkOrderRecord(
            WorkOrderId: projectId,
            TargetEntityId: "BES-001",
            TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: gatesCleared ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
            RequiresLoto: existingRacks.Count > 0,
            RemainingWorkTicks: totalTicks,
            EstimatedCostUsd: capexUsd,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: gatesCleared
                ? $"Build BESS Rack {nextSlot.RackId} ({nextSlot.NominalCapacityKwh:N0} kWh / {nextSlot.NominalPowerMw:F2} MW) | Stage 2/2 (In Progress)"
                : $"Build BESS Rack {nextSlot.RackId} ({nextSlot.NominalCapacityKwh:N0} kWh / {nextSlot.NominalPowerMw:F2} MW) | Stage 1/2 (Awaiting Storage SoC & LOTO)",
            AssignedCrewName: "External BESS Specialist Contractor",
            LotoScope: existingRacks.Count > 0 ? LotoScope.ELECTRICAL_ASSET : LotoScope.NONE,
            BaseCostUsd: capexUsd,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsMasterWorkOrder: true,
            IsCapitalExpansion: true,
            ExpansionProjectId: projectId,
            PhaseIndex: gatesCleared ? 2 : 1,
            PhaseTotalCount: 2,
            GateBlockedReason: gateBlockedReason));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P1",
            TargetEntityId: "BES-001",
            TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: gatesCleared ? WorkOrderStatus.COMPLETED : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
            RequiresLoto: existingRacks.Count > 0,
            RemainingWorkTicks: gatesCleared ? 0 : 1,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: existingRacks.Count == 0
                ? "Phase 1/2: Greenfield BESS Pad & Interconnect Clear"
                : "Phase 1/2: Storage Charge (<= 45% SoC) & BES-001 Electrical LOTO Gate",
            AssignedCrewName: gatesCleared ? "External BESS Specialist Contractor" : "Operator Safety Gate Required",
            LotoScope: existingRacks.Count > 0 ? LotoScope.ELECTRICAL_ASSET : LotoScope.NONE,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 1,
            PhaseTotalCount: 2,
            GateBlockedReason: gateBlockedReason));

        orders.Add(new WorkOrderRecord(
            WorkOrderId: $"{projectId}-P2",
            TargetEntityId: "BES-001",
            TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: gatesCleared ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.QUEUED,
            RequiresLoto: existingRacks.Count > 0,
            RemainingWorkTicks: totalTicks,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: $"Phase 2/2: 3-Day BESS Rack {nextSlot.RackId} Install, Integrated DC/AC & AC/DC Wiring & Commissioning",
            AssignedCrewName: "External BESS Specialist Contractor",
            LotoScope: existingRacks.Count > 0 ? LotoScope.ELECTRICAL_ASSET : LotoScope.NONE,
            TargetTier: DispatchTargetTier.ASSET_LOCATION,
            ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            JobActionType: DispatchJobActionType.OVHL,
            IsCapitalExpansion: true,
            ParentWorkOrderId: projectId,
            ExpansionProjectId: projectId,
            PhaseIndex: 2,
            PhaseTotalCount: 2,
            GateBlockedReason: gatesCleared ? null : "Queued: waiting for Phase 1/2 BESS <=45% SoC & LOTO safety clearance."));

        emitted.Add(new EventEnvelope(
            EventId: $"exp-bess-start-{nextSlot.RackId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "BES-001",
            EventType: "BESS_CONSTRUCTION_CAPEX",
            Severity: gatesCleared ? AlarmSeverity.INFO : AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-120",
            Summary: gatesCleared
                ? $"BES-001: BESS Rack {nextSlot.RackId} ({nextSlot.NominalCapacityKwh:N0} kWh / {nextSlot.NominalPowerMw:F2} MW, integrated DC/AC & AC/DC) funded (${capexUsd:N0}). 3-day external BESS specialist installation started."
                : $"BES-001: BESS Rack {nextSlot.RackId} ({nextSlot.NominalCapacityKwh:N0} kWh / {nextSlot.NominalPowerMw:F2} MW) funded (${capexUsd:N0}). 3-day build held: {gateBlockedReason}",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Construction Desk",
                ["projectId"] = projectId,
                ["rackId"] = nextSlot.RackId,
                ["costUsd"] = capexUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private static (bool SocGateCleared, bool LotoGateCleared, string? BlockedReason) EvaluateBessConstructionGates(
        PlantBessGridState plant,
        IReadOnlyList<ElectricalAssetState> electricalAssets)
    {
        var racks = plant.SafeSubstationTelemetry.SafeRacks;
        bool hasExistingRacks = racks.Count > 0;
        var besAsset = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));

        // Greenfield first BESS rack (0 racks installed & BES-001 not yet built): no live BESS yard to discharge/lock out.
        if (!hasExistingRacks && besAsset is null)
        {
            return (true, true, null);
        }

        double maxSoc = hasExistingRacks ? racks.Max(static r => r.RackSocPct) : plant.BessSocPct;
        bool socCleared = !hasExistingRacks || racks.All(static r => r.RackSocPct <= BessRackTelemetry.ConstructionMaxSocPct + 0.01);
        bool lotoCleared = besAsset is not null && !besAsset.BreakerClosed && besAsset.LotoLocked;

        if (socCleared && lotoCleared)
        {
            return (true, true, null);
        }

        var parts = new List<string>(2);
        if (!socCleared)
        {
            parts.Add($"BESS rack SoC exceeds {BessRackTelemetry.ConstructionMaxSocPct:F0}% limit (current max: {maxSoc:F1}%)");
        }
        if (!lotoCleared)
        {
            parts.Add("required LOTO safety clearance is not verified");
        }
        return (socCleared, lotoCleared, string.Join(" AND ", parts) + ".");
    }

    private static void AdvanceBessConstructionProject(
        ref BessConstructionProjectRecord? project,
        PlantBessGridState plant,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        int stepMinutes,
        long tick,
        List<EventEnvelope> emitted)
    {
        if (project is null) return;

        var (socCleared, lotoCleared, blockedReason) = EvaluateBessConstructionGates(plant, electricalAssets);
        if (!socCleared || !lotoCleared)
        {
            project = project with { SocGateCleared = socCleared, LotoGateCleared = lotoCleared, GateBlockedReason = blockedReason };
            return;
        }

        int rem = Math.Max(0, project.TicksRemaining - Math.Max(1, stepMinutes));
        if (rem > 0)
        {
            project = project with { TicksRemaining = rem, SocGateCleared = true, LotoGateCleared = true, GateBlockedReason = null };
            return;
        }

        var finished = project;
        project = null;

        emitted.Add(new EventEnvelope(
            EventId: $"exp-bess-done-{finished.TargetRackId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: finished.TargetRackId,
            EventType: "BESS_RACK_COMMISSIONED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-121",
            Summary: $"{finished.TargetRackId}: BESS rack commissioned ({finished.NominalCapacityKwh:N0} kWh / {finished.NominalPowerMw:F2} MW, integrated DC/AC inverter & AC/DC charger). 12 single-value rack sensors online.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "External BESS Specialist Commissioning Team",
                ["projectId"] = finished.ProjectId,
                ["rackId"] = finished.TargetRackId,
                ["slotIndex"] = finished.SlotIndex.ToString(CultureInfo.InvariantCulture),
                ["nominalPowerMw"] = finished.NominalPowerMw.ToString(CultureInfo.InvariantCulture),
                ["nominalCapacityKwh"] = finished.NominalCapacityKwh.ToString(CultureInfo.InvariantCulture),
                ["capexUsd"] = finished.CapexUsd.ToString(CultureInfo.InvariantCulture),
                ["rackSpecLabel"] = finished.RackSpecLabel
            }));
    }

    private static void AdvanceConstructionProject(
        ref ConstructionProjectRecord? project,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        WeatherSiteState weather,
        List<CraneBookingRecord> cranes,
        long tick,
        List<EventEnvelope> emitted)
    {
        if (project is null) return;

        var turbineLookup = turbines.ToDictionary(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase);

        switch (project.Stage)
        {
            case ConstructionStage.FOUNDATION_STAGING:
            {
                var missingLoto = project.RequiredAdjacentLotoUnitIds
                    .Where(id => turbineLookup.TryGetValue(id, out var t) && !IsTurbineReadyForLotoCrew(t))
                    .ToList();
                if (missingLoto.Count > 0)
                {
                    project = project with { GateBlockedReason = "Adjacent work-zone LOTO clearance is not verified." };
                    return;
                }

                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                project = project with
                {
                    Stage = ConstructionStage.CRANE_TRANSIT,
                    StageTicksRemaining = 4,
                    GateBlockedReason = project.RequiredCorridorShutdownUnitIds.Count > 0
                        ? $"Awaiting corridor shutdown on units: {string.Join(", ", project.RequiredCorridorShutdownUnitIds)}"
                        : null
                };
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-s2-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "CONSTRUCTION_STAGE_ADVANCED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-101",
                    Summary: $"{project.TurbineId}: Stage 2/4: Heavy Crane & Blade Corridor Transit ready." +
                        (project.RequiredCorridorShutdownUnitIds.Count > 0
                            ? $" Haul-corridor units not parked: {string.Join(", ", project.RequiredCorridorShutdownUnitIds)}."
                            : " Haul corridor clear.")));
                return;
            }

            case ConstructionStage.CRANE_TRANSIT:
            {
                var spinningCorridor = project.RequiredCorridorShutdownUnitIds
                    .Where(id => turbineLookup.TryGetValue(id, out var t) && !IsTurbineSafelyParked(t))
                    .ToList();
                if (spinningCorridor.Count > 0)
                {
                    project = project with { GateBlockedReason = "Haul-corridor shutdown clearance is not verified." };
                    return;
                }

                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                project = project with
                {
                    Stage = ConstructionStage.TOWER_ERECTION,
                    StageTicksRemaining = 6,
                    GateBlockedReason = null
                };
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-s3-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "CONSTRUCTION_STAGE_ADVANCED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-102",
                    Summary: $"{project.TurbineId}: Stage 3/4: Tower Erection & Rotor Lift. Awaiting mobilized crane and safe wind window."));
                return;
            }

            case ConstructionStage.TOWER_ERECTION:
            {
                var missingLoto = project.RequiredAdjacentLotoUnitIds
                    .Where(id => turbineLookup.TryGetValue(id, out var t) && !IsTurbineReadyForLotoCrew(t))
                    .ToList();
                if (missingLoto.Count > 0)
                {
                    project = project with { GateBlockedReason = "Adjacent work-zone LOTO clearance is not verified during lift." };
                    return;
                }

                string projId = project.ProjectId;
                int craneIdx = cranes.FindIndex(c => string.Equals(c.WorkOrderId, projId, StringComparison.OrdinalIgnoreCase));
                if (craneIdx >= 0 && cranes[craneIdx].Status == CraneBookingStatus.MOBILIZING)
                {
                    project = project with { GateBlockedReason = $"Awaiting {cranes[craneIdx].AssetLabel} mobilization." };
                    return;
                }

                if (!weather.CraneMobilizationAllowed)
                {
                    project = project with { GateBlockedReason = $"Heavy lift wind hold ({weather.FreeStreamWindSpeedMps:F1} m/s). Crane on weather standby." };
                    return;
                }

                if (craneIdx >= 0)
                {
                    cranes[craneIdx] = cranes[craneIdx] with { Status = CraneBookingStatus.LIFTING };
                }

                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                project = project with
                {
                    Stage = ConstructionStage.ELECTRICAL_TIE_IN,
                    StageTicksRemaining = 3,
                    GateBlockedReason = project.RequiresFullFarmOutage
                        ? "Full-plant electrical isolation not active (SUB-001 POI breaker closed and turbines energized)."
                        : null
                };
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-s4-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "CONSTRUCTION_STAGE_ADVANCED",
                    Severity: project.RequiresFullFarmOutage ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-103",
                    Summary: $"{project.TurbineId}: Stage 4/4: Electrical Tie-In & Commissioning ready on {project.FeederId}." +
                        (project.RequiresFullFarmOutage
                            ? " Awaiting SUB-001 POI isolation or parked fleet."
                            : " Site tie-in clear; commissioning initiated.")));
                return;
            }

            case ConstructionStage.ELECTRICAL_TIE_IN:
            {
                if (project.RequiresFullFarmOutage && turbines.Count > 0)
                {
                    var sub = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                    bool subIsolated = sub is not null && !sub.BreakerClosed;
                    bool allParked = turbines.All(IsTurbineSafelyParked);
                    if (!subIsolated && !allParked)
                    {
                        project = project with { GateBlockedReason = "Full-plant de-energization clearance is not verified." };
                        return;
                    }
                }

                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                // Release construction crane!
                for (int ci = 0; ci < cranes.Count; ci++)
                {
                    if (string.Equals(cranes[ci].WorkOrderId, project.ProjectId, StringComparison.OrdinalIgnoreCase))
                    {
                        cranes[ci] = cranes[ci] with { Status = CraneBookingStatus.RELEASED, MobilizationTicksRemaining = 0 };
                    }
                }

                bool isRepower = project.ProjectKind == ConstructionProjectKind.REPOWER_EXISTING;
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-comm-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: isRepower ? "TURBINE_REPOWERED" : "TURBINE_COMMISSIONED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-104",
                    Summary: isRepower
                        ? $"{project.TurbineId}: Repowering commissioned ({project.PreviousModelId ?? "legacy"} -> {project.ModelId} on {project.FeederId}). OT controllers and SCADA instrumentation migrated."
                        : $"{project.TurbineId}: Commissioned on line ({project.ModelId} on {project.FeederId}, Pad #{project.PadIndex}). Full SCADA instrumentation registered.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Capital Expansion & Commissioning Team",
                        ["turbineId"] = project.TurbineId,
                        ["modelId"] = project.ModelId,
                        ["previousModelId"] = project.PreviousModelId ?? string.Empty,
                        ["salvageCreditUsd"] = project.SalvageCreditUsd.ToString(CultureInfo.InvariantCulture),
                        ["feederId"] = project.FeederId,
                        ["posX"] = project.Position.XM.ToString(CultureInfo.InvariantCulture),
                        ["posY"] = project.Position.YM.ToString(CultureInfo.InvariantCulture)
                    }));

                project = null;
                return;
            }
        }
    }

    private static void AdvanceSubstationUpgrade(
        ref SubstationUpgradeProjectRecord? upgrade,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        int mapMaxPads,
        int? startingTurbineCount,
        long tick,
        List<EventEnvelope> emitted,
        ref int effectiveMaxPlantCrews)
    {
        if (upgrade is null) return;

        var sub = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        bool subLotoReady = sub is not null && !sub.BreakerClosed && sub.LotoLocked;
        if (upgrade.RequiresFullSubstationLoto && !subLotoReady)
        {
            upgrade = upgrade with { GateBlockedReason = "Required LOTO safety clearance is not verified." };
            return;
        }

        int rem = Math.Max(0, upgrade.TicksRemaining - 1);
        if (rem > 0)
        {
            upgrade = upgrade with { TicksRemaining = rem, GateBlockedReason = null };
            return;
        }

        int newTier = upgrade.TargetTier;
        int newMaxCrews = ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(newTier, mapMaxPads);
        int newMaxTurbines = ExpansionPricingPolicy.GetMaxTurbinesForTier(newTier, mapMaxPads, startingTurbineCount);
        var (_, newMaxBessMwh, _) = ExpansionPricingPolicy.GetMaxBessCeilingsForTier(newTier, mapMaxPads);
        effectiveMaxPlantCrews = Math.Max(effectiveMaxPlantCrews, newMaxCrews);

        emitted.Add(new EventEnvelope(
            EventId: $"exp-sub-done-t{newTier}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SUB-001",
            EventType: "SUBSTATION_UPGRADED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-111",
            Summary: newTier == 1
                ? $"SUB-001: Tier 1 Substation commissioned. Capacity: {newMaxTurbines} turbines, {newMaxCrews} plant crews, {newMaxBessMwh:F0} MWh BESS."
                : $"SUB-001: Substation upgraded to Tier {newTier}. Capacity: {newMaxTurbines} turbines, {newMaxCrews} plant crews, {newMaxBessMwh:F0} MWh BESS.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & HV Switchyard Engineering",
                ["newTier"] = newTier.ToString(CultureInfo.InvariantCulture),
                ["maxPlantCrews"] = newMaxCrews.ToString(CultureInfo.InvariantCulture)
            }));

        upgrade = null;
    }

    private static WorkOrderStatus ClassifyGateStatus(string? gateReason)
    {
        if (string.IsNullOrWhiteSpace(gateReason)) return WorkOrderStatus.IN_PROGRESS;
        if (gateReason.Contains("wind", StringComparison.OrdinalIgnoreCase) || gateReason.Contains("weather", StringComparison.OrdinalIgnoreCase))
        {
            return WorkOrderStatus.WAITING_WEATHER_GATE;
        }
        if (gateReason.Contains("mobiliz", StringComparison.OrdinalIgnoreCase) || gateReason.Contains("crane", StringComparison.OrdinalIgnoreCase))
        {
            return WorkOrderStatus.WAITING_PARTS_OR_CRANE;
        }
        return WorkOrderStatus.WAITING_OFFLINE_WINDOW;
    }

    private static void SyncCapitalExpansionWorkOrders(
        List<WorkOrderRecord> orders,
        ConstructionProjectRecord? activeConstruction,
        SubstationUpgradeProjectRecord? activeSubstationUpgrade,
        BessConstructionProjectRecord? activeBessConstruction,
        PlantBessGridState plant,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        bool plantEmergencyActive = false)
    {
        var sub = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        bool subLotoReady = sub is not null && !sub.BreakerClosed && sub.LotoLocked;
        var (bessSocReady, bessLotoReady, bessGateReason) = EvaluateBessConstructionGates(plant, electricalAssets);
        bool bessGatesReady = bessSocReady && bessLotoReady;

        for (int i = 0; i < orders.Count; i++)
        {
            var wo = orders[i];
            if (!wo.IsCapitalExpansion || wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED)
            {
                continue;
            }

            if (plantEmergencyActive)
            {
                if (wo.Status != WorkOrderStatus.EMERGENCY_HOLD)
                {
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.EMERGENCY_HOLD,
                        StatusReasonCode = WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE,
                        StatusReasonMetric = null
                    };
                }
                continue;
            }

            string projId = wo.ExpansionProjectId ?? wo.ParentWorkOrderId ?? wo.WorkOrderId;
            if (projId.StartsWith("CONSTR-", StringComparison.OrdinalIgnoreCase))
            {
                if (activeConstruction is null || !string.Equals(activeConstruction.ProjectId, projId, StringComparison.OrdinalIgnoreCase))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0, GateBlockedReason = null };
                    continue;
                }

                int activePhase = activeConstruction.Stage switch
                {
                    ConstructionStage.FOUNDATION_STAGING => 1,
                    ConstructionStage.CRANE_TRANSIT => 2,
                    ConstructionStage.TOWER_ERECTION => 3,
                    ConstructionStage.ELECTRICAL_TIE_IN => 4,
                    _ => 5
                };
                int remainingTotal = activePhase switch
                {
                    1 => activeConstruction.StageTicksRemaining + 13,
                    2 => activeConstruction.StageTicksRemaining + 9,
                    3 => activeConstruction.StageTicksRemaining + 3,
                    4 => activeConstruction.StageTicksRemaining,
                    _ => 0
                };
                WorkOrderStatus activeStatus = ClassifyGateStatus(activeConstruction.GateBlockedReason);

                if (wo.IsMasterWorkOrder)
                {
                    string masterVerb = activeConstruction.ProjectKind == ConstructionProjectKind.REPOWER_EXISTING
                        ? $"Repower {activeConstruction.TurbineId} ({activeConstruction.PreviousModelId ?? "unit"} -> {activeConstruction.ModelId})"
                        : $"Build {activeConstruction.TurbineId} ({activeConstruction.ModelId}, Pad #{activeConstruction.PadIndex})";
                    orders[i] = wo with
                    {
                        Status = activeStatus,
                        RemainingWorkTicks = remainingTotal,
                        PhaseIndex = Math.Min(4, activePhase),
                        DisplayTitle = $"{masterVerb} | Stage {Math.Min(4, activePhase)}/4 ({activeConstruction.Stage})",
                        GateBlockedReason = activeConstruction.GateBlockedReason
                    };
                }
                else if (wo.PhaseIndex is int pIdx)
                {
                    if (pIdx < activePhase)
                    {
                        orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0, GateBlockedReason = null };
                    }
                    else if (pIdx == activePhase)
                    {
                        orders[i] = wo with
                        {
                            Status = activeStatus,
                            RemainingWorkTicks = activeConstruction.StageTicksRemaining,
                            GateBlockedReason = activeConstruction.GateBlockedReason
                        };
                    }
                    else
                    {
                        orders[i] = wo with
                        {
                            Status = WorkOrderStatus.QUEUED,
                            GateBlockedReason = $"Queued: waiting for Phase {pIdx - 1}/4 to complete."
                        };
                    }
                }
            }
            else if (projId.StartsWith("SUB-UPG-", StringComparison.OrdinalIgnoreCase))
            {
                if (activeSubstationUpgrade is null || !string.Equals(activeSubstationUpgrade.UpgradeId, projId, StringComparison.OrdinalIgnoreCase))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0, GateBlockedReason = null };
                    continue;
                }

                int activePhase = subLotoReady ? 2 : 1;
                WorkOrderStatus activeStatus = subLotoReady ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW;

                if (wo.IsMasterWorkOrder)
                {
                    orders[i] = wo with
                    {
                        Status = activeStatus,
                        RemainingWorkTicks = activeSubstationUpgrade.TicksRemaining,
                        PhaseIndex = activePhase,
                        DisplayTitle = subLotoReady
                            ? $"Substation Tier {activeSubstationUpgrade.TargetTier} Upgrade (SUB-001) | Stage 2/2 (In Progress)"
                            : $"Substation Tier {activeSubstationUpgrade.TargetTier} Upgrade (SUB-001) | Stage 1/2 (Awaiting SUB-001 LOTO)",
                        GateBlockedReason = activeSubstationUpgrade.GateBlockedReason
                    };
                }
                else if (wo.PhaseIndex == 1)
                {
                    orders[i] = subLotoReady
                        ? wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0, GateBlockedReason = null }
                        : wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW, RemainingWorkTicks = 1, GateBlockedReason = activeSubstationUpgrade.GateBlockedReason };
                }
                else if (wo.PhaseIndex == 2)
                {
                    orders[i] = subLotoReady
                        ? wo with { Status = WorkOrderStatus.IN_PROGRESS, RemainingWorkTicks = activeSubstationUpgrade.TicksRemaining, GateBlockedReason = null }
                        : wo with { Status = WorkOrderStatus.QUEUED, RemainingWorkTicks = activeSubstationUpgrade.TicksRemaining, GateBlockedReason = "Queued: waiting for Phase 1/2 LOTO safety clearance." };
                }
            }
            else if (projId.StartsWith("BESS-BUILD-", StringComparison.OrdinalIgnoreCase))
            {
                if (activeBessConstruction is null || !string.Equals(activeBessConstruction.ProjectId, projId, StringComparison.OrdinalIgnoreCase))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0, GateBlockedReason = null };
                    continue;
                }

                int activePhase = bessGatesReady ? 2 : 1;
                WorkOrderStatus activeStatus = bessGatesReady ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW;

                if (wo.IsMasterWorkOrder)
                {
                    orders[i] = wo with
                    {
                        Status = activeStatus,
                        RemainingWorkTicks = activeBessConstruction.TicksRemaining,
                        PhaseIndex = activePhase,
                        DisplayTitle = bessGatesReady
                            ? $"Build BESS Rack {activeBessConstruction.TargetRackId} ({activeBessConstruction.NominalCapacityKwh:N0} kWh / {activeBessConstruction.NominalPowerMw:F2} MW) | Stage 2/2 (In Progress)"
                            : $"Build BESS Rack {activeBessConstruction.TargetRackId} ({activeBessConstruction.NominalCapacityKwh:N0} kWh / {activeBessConstruction.NominalPowerMw:F2} MW) | Stage 1/2 (Safety Gate Hold)",
                        GateBlockedReason = activeBessConstruction.GateBlockedReason ?? bessGateReason
                    };
                }
                else if (wo.PhaseIndex == 1)
                {
                    orders[i] = bessGatesReady
                        ? wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0, GateBlockedReason = null }
                        : wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW, RemainingWorkTicks = 1, GateBlockedReason = activeBessConstruction.GateBlockedReason ?? bessGateReason };
                }
                else if (wo.PhaseIndex == 2)
                {
                    orders[i] = bessGatesReady
                        ? wo with { Status = WorkOrderStatus.IN_PROGRESS, RemainingWorkTicks = activeBessConstruction.TicksRemaining, GateBlockedReason = null }
                        : wo with { Status = WorkOrderStatus.QUEUED, RemainingWorkTicks = activeBessConstruction.TicksRemaining, GateBlockedReason = "Queued: waiting for Phase 1/2 <=45% SoC & LOTO safety clearance." };
                }
            }
        }
    }

    private static void SyncPlantWideMasterWorkOrders(List<WorkOrderRecord> orders)
    {
        for (int i = 0; i < orders.Count; i++)
        {
            var master = orders[i];
            if (!master.IsMasterWorkOrder || master.IsCapitalExpansion || master.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED)
            {
                continue;
            }

            var children = orders
                .Where(o => string.Equals(o.ParentWorkOrderId, master.WorkOrderId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (children.Count == 0) continue;

            int doneCount = children.Count(static c => c.Status == WorkOrderStatus.COMPLETED);
            int cancelledCount = children.Count(static c => c.Status == WorkOrderStatus.CANCELLED);
            int failedCount = children.Count(static c => c.Status == WorkOrderStatus.ABORTED_FAILED);
            int remainingTicks = children
                .Where(static c => c.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED)
                .Sum(static c => c.RemainingWorkTicks + c.RemainingStagingTicks + c.RemainingTravelTicks + c.RemainingDemobTicks + c.RemainingReturnTicks);

            WorkOrderStatus nextStatus;
            string? blocker = null;
            if (doneCount == children.Count)
            {
                nextStatus = WorkOrderStatus.COMPLETED;
            }
            else if (doneCount + cancelledCount + failedCount == children.Count)
            {
                nextStatus = failedCount > 0 ? WorkOrderStatus.ABORTED_FAILED : WorkOrderStatus.CANCELLED;
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.IN_PROGRESS))
            {
                nextStatus = WorkOrderStatus.IN_PROGRESS;
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.DEMOBILIZING))
            {
                nextStatus = WorkOrderStatus.DEMOBILIZING;
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.RETURNING))
            {
                nextStatus = WorkOrderStatus.RETURNING;
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.EMERGENCY_HOLD))
            {
                nextStatus = WorkOrderStatus.EMERGENCY_HOLD;
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW))
            {
                nextStatus = WorkOrderStatus.WAITING_OFFLINE_WINDOW;
                int blockedCount = children.Count(static c => c.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW);
                blocker = $"One or more child work orders are waiting on LOTO safety clearance ({blockedCount} ticket(s)).";
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.WAITING_WEATHER_GATE))
            {
                nextStatus = WorkOrderStatus.WAITING_WEATHER_GATE;
                int blockedCount = children.Count(static c => c.Status == WorkOrderStatus.WAITING_WEATHER_GATE);
                blocker = $"One or more child work orders are holding for weather or site gates ({blockedCount} ticket(s)).";
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.EN_ROUTE_STAGING))
            {
                nextStatus = WorkOrderStatus.EN_ROUTE_STAGING;
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.STAGING))
            {
                nextStatus = WorkOrderStatus.STAGING;
            }
            else if (children.Any(static c => c.Status == WorkOrderStatus.SCHEDULED))
            {
                nextStatus = WorkOrderStatus.SCHEDULED;
            }
            else
            {
                nextStatus = WorkOrderStatus.QUEUED;
            }

            string baseTitle = master.DisplayTitle ?? "Plant-Wide Master Order";
            int progressIdx = baseTitle.IndexOf(" [", StringComparison.Ordinal);
            if (progressIdx > 0) baseTitle = baseTitle[..progressIdx];

            orders[i] = master with
            {
                Status = nextStatus,
                RemainingWorkTicks = remainingTicks,
                DisplayTitle = $"{baseTitle} [{doneCount}/{children.Count} Done]",
                GateBlockedReason = blocker
            };
        }
    }

    private static void ClassifyActiveWorkOrderStatusReasons(
        List<WorkOrderRecord> orders,
        SimulationWorldState world,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<CrewUnitState> roster,
        List<PartsShipmentRecord> shipments,
        List<CraneBookingRecord> cranes,
        bool clearWeather,
        bool otherWarningOrCriticalActive,
        bool plantEmergencyActive,
        int plantEmergencyHoldMinutes)
    {
        var weather = world.WeatherSite;
        bool isOffshore = weather.SiteAccessMode == SiteAccessMode.OFFSHORE;
        bool shelterInPlace = weather.SafeSiteSecurity.ShelterInPlaceActive;

        for (int i = 0; i < orders.Count; i++)
        {
            var wo = orders[i];
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
            {
                if (wo.Status == WorkOrderStatus.COMPLETED && wo.StatusReasonCode != WorkOrderStatusReason.NONE)
                {
                    orders[i] = wo with { StatusReasonCode = WorkOrderStatusReason.NONE, StatusReasonMetric = null };
                }
                continue;
            }

            WorkOrderStatusReason reason = WorkOrderStatusReason.NONE;
            string? metric = null;

            // 1. Plant Emergency Shutdown holds, active evacuation returns, and 7-area safety inspection progress (BL-081)
            if (wo.Status == WorkOrderStatus.RETURNING
                && wo.StatusReasonCode is WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION
                    or WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                    or WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD)
            {
                continue;
            }
            if (IsPlantEmergencySafetyInspection(wo)
                && wo.Status == WorkOrderStatus.IN_PROGRESS
                && wo.StatusReasonCode is WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING
                    or WorkOrderStatusReason.SAFETY_INSPECTION_INSPECTING)
            {
                continue;
            }
            if (wo.Status == WorkOrderStatus.EMERGENCY_HOLD)
            {
                reason = (wo.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR || wo.IsCapitalExpansion)
                    ? WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE
                    : WorkOrderStatusReason.EMERGENCY_HOLD_AWAITING_RESET;
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = null };
                continue;
            }
            if (plantEmergencyActive
                && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                && !wo.IsMasterWorkOrder
                && !(IsPlantEmergencySafetyInspection(wo) && world.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION))
            {
                reason = WorkOrderStatusReason.EMERGENCY_HOLD_AWAITING_RESET;
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = null };
                continue;
            }

            // 2. Plant-Wide Master Work Order rollups (non-capital)
            if (wo.IsMasterWorkOrder && !wo.IsCapitalExpansion)
            {
                if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW)
                {
                    int n = orders.Count(c => string.Equals(c.ParentWorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase) && c.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW);
                    reason = WorkOrderStatusReason.MASTER_LOTO_HOLD;
                    metric = Math.Max(1, n).ToString(CultureInfo.InvariantCulture);
                }
                else if (wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
                {
                    int n = orders.Count(c => string.Equals(c.ParentWorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase) && c.Status == WorkOrderStatus.WAITING_WEATHER_GATE);
                    reason = WorkOrderStatusReason.MASTER_WEATHER_HOLD;
                    metric = Math.Max(1, n).ToString(CultureInfo.InvariantCulture);
                }
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = metric };
                continue;
            }

            // 3. Capital Expansion Master & Per-Phase Work Orders
            if (wo.IsCapitalExpansion)
            {
                string g = wo.GateBlockedReason ?? string.Empty;
                if (wo.Status == WorkOrderStatus.QUEUED && wo.PhaseIndex is int pIdx && pIdx > 1)
                {
                    reason = WorkOrderStatusReason.WAITING_PRIOR_PHASE;
                    metric = $"{pIdx - 1}/{wo.PhaseTotalCount ?? 4}";
                }
                else if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW)
                {
                    if (g.Contains("SoC", StringComparison.OrdinalIgnoreCase) && g.Contains("LOTO", StringComparison.OrdinalIgnoreCase))
                        reason = WorkOrderStatusReason.AWAITING_BESS_SAFETY_GATE;
                    else if (g.Contains("SoC", StringComparison.OrdinalIgnoreCase))
                        reason = WorkOrderStatusReason.AWAITING_BESS_SOC_LIMIT;
                    else if (g.Contains("adjacent", StringComparison.OrdinalIgnoreCase))
                        reason = WorkOrderStatusReason.AWAITING_ADJACENT_LOTO;
                    else if (g.Contains("corridor", StringComparison.OrdinalIgnoreCase))
                        reason = WorkOrderStatusReason.AWAITING_CORRIDOR_CLEAR;
                    else if (g.Contains("full-plant", StringComparison.OrdinalIgnoreCase) || g.Contains("outage", StringComparison.OrdinalIgnoreCase) || g.Contains("de-energiz", StringComparison.OrdinalIgnoreCase))
                        reason = WorkOrderStatusReason.AWAITING_PLANT_OUTAGE;
                    else
                        reason = WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE;
                }
                else if (wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
                {
                    reason = isOffshore ? WorkOrderStatusReason.WEATHER_HOLD_SEA_STATE : WorkOrderStatusReason.WEATHER_HOLD_CRANE_WIND;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                }
                else if (wo.Status == WorkOrderStatus.WAITING_PARTS_OR_CRANE)
                {
                    reason = isOffshore ? WorkOrderStatusReason.WAITING_VESSEL_MOBILIZING : WorkOrderStatusReason.WAITING_CRANE_MOBILIZING;
                }
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = metric };
                continue;
            }

            // 4. Standard Maintenance / Inspection / Emergency Work Orders
            var targetTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
            var targetElec = ResolveElectricalAssetForTarget(electricalAssets, wo.TargetEntityId);
            bool isDeskCall = IsWeatherBureauForecastTemplate(wo.TemplateId);

            if (shelterInPlace
                && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                && !isDeskCall
                && wo.Status is WorkOrderStatus.QUEUED or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS)
            {
                reason = WorkOrderStatusReason.SECURITY_LOCKDOWN_HOLD;
            }
            else if (wo.Status == WorkOrderStatus.IN_PROGRESS && wo.RequiresHeavyCrane && !weather.CraneMobilizationAllowed)
            {
                reason = isOffshore ? WorkOrderStatusReason.WEATHER_HOLD_SEA_STATE : WorkOrderStatusReason.WEATHER_HOLD_CRANE_WIND;
                metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
            }
            else if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW)
            {
                if (string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
                {
                    bool elecLotoOk = targetElec is not null && targetElec.LotoLocked && !targetElec.BreakerClosed;
                    var racks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
                    bool socOk = racks.All(static r => r.RackSocPct <= BessRackTelemetry.ConstructionMaxSocPct + 0.01);
                    reason = (!socOk && !elecLotoOk)
                        ? WorkOrderStatusReason.AWAITING_BESS_SAFETY_GATE
                        : (!socOk ? WorkOrderStatusReason.AWAITING_BESS_SOC_LIMIT : WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE);
                }
                else if (targetTurbine is not null && targetTurbine.TransitionPhase != TurbineTransitionPhase.NONE)
                {
                    reason = WorkOrderStatusReason.AWAITING_ZERO_ENERGY_STATE;
                }
                else
                {
                    reason = WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE;
                }
            }
            else if (wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
            {
                bool iceBlocked = weather.IceThrowExclusionActive
                    && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                    && targetTurbine is not null
                    && (targetTurbine.SafeTelemetry.RotorRpm > 1.0 || targetTurbine.BladeIceAccumulationPct >= 20.0);

                if (string.Equals(wo.TemplateId, "ec-blade-drone-inspect", StringComparison.OrdinalIgnoreCase))
                {
                    bool windPrecipBlocked = weather.PrecipitationMmph >= 0.5 || weather.FreeStreamWindSpeedMps >= 10.0;
                    bool rotorSpinning = targetTurbine is not null && !targetTurbine.ParkedByOperator && targetTurbine.BreakerClosed;
                    if (windPrecipBlocked)
                    {
                        reason = WorkOrderStatusReason.WEATHER_HOLD_DRONE_LIMIT;
                        metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                    }
                    else if (rotorSpinning)
                    {
                        reason = WorkOrderStatusReason.WAITING_ROTOR_STOPPED;
                    }
                    else
                    {
                        reason = WorkOrderStatusReason.WEATHER_HOLD_DRONE_LIMIT;
                        metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                    }
                }
                else if (string.Equals(wo.TemplateId, "ec-blade-rope-access-repair", StringComparison.OrdinalIgnoreCase))
                {
                    reason = WorkOrderStatusReason.WEATHER_HOLD_ROPE_ACCESS;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                }
                else if (iceBlocked)
                {
                    reason = WorkOrderStatusReason.HOLD_ICE_THROW_EXCLUSION;
                }
                else if (wo.WorkType == WorkOrderType.ROUTINE_COMPLIANCE && !clearWeather)
                {
                    reason = WorkOrderStatusReason.WEATHER_HOLD_WIND_RAIN;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s, {weather.PrecipitationMmph:F1} mm/h";
                }
                else if (wo.WorkType == WorkOrderType.ROUTINE_COMPLIANCE && otherWarningOrCriticalActive)
                {
                    reason = WorkOrderStatusReason.HELD_ACTIVE_PLANT_FAULT;
                }
                else
                {
                    reason = WorkOrderStatusReason.WEATHER_HOLD_WIND_RAIN;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s, {weather.PrecipitationMmph:F1} mm/h";
                }
            }
            else if (wo.Status == WorkOrderStatus.WAITING_PARTS_OR_CRANE)
            {
                var ship = shipments.FirstOrDefault(s => string.Equals(s.WorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase));
                var crane = cranes.FirstOrDefault(c => string.Equals(c.WorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase));
                bool partsReady = ship is null || ship.Arrived;
                bool craneOnSite = !wo.RequiresHeavyCrane || (crane is not null && crane.Status is CraneBookingStatus.READY or CraneBookingStatus.LIFTING);
                if (!partsReady && !craneOnSite)
                {
                    reason = WorkOrderStatusReason.WAITING_PARTS_AND_CRANE;
                    metric = ship?.ComponentName ?? wo.MajorComponentName;
                }
                else if (!partsReady)
                {
                    reason = WorkOrderStatusReason.WAITING_PARTS_SHIPMENT;
                    metric = ship?.ComponentName ?? wo.MajorComponentName;
                }
                else if (!craneOnSite)
                {
                    reason = isOffshore ? WorkOrderStatusReason.WAITING_VESSEL_MOBILIZING : WorkOrderStatusReason.WAITING_CRANE_MOBILIZING;
                }
                else if (wo.RequiresHeavyCrane && !weather.CraneMobilizationAllowed)
                {
                    reason = isOffshore ? WorkOrderStatusReason.WEATHER_HOLD_SEA_STATE : WorkOrderStatusReason.WEATHER_HOLD_CRANE_WIND;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                }
            }
            else if (wo.Status == WorkOrderStatus.QUEUED && string.IsNullOrWhiteSpace(wo.AssignedCrewId))
            {
                var matchingCrews = roster
                    .Where(c => c.ResourceType == wo.ResourceType && !c.IsRemoteMutualAid && ContractorMatchesSubsystem(c, wo))
                    .ToList();
                var nominalCrews = matchingCrews.Where(static c => c.Status == CrewOperationalStatus.NOMINAL).ToList();
                bool gustWindHeld = matchingCrews.Count > 0
                    && matchingCrews.Any(c => weather.GustWindSpeedMps > c.WeatherWindLimitMps)
                    && nominalCrews.All(c => weather.GustWindSpeedMps > c.WeatherWindLimitMps);
                if (gustWindHeld)
                {
                    reason = WorkOrderStatusReason.WEATHER_HOLD_WIND_GUSTS;
                    metric = $"{weather.GustWindSpeedMps:F1} m/s";
                }
                else if (nominalCrews.Count == 0 && matchingCrews.Count > 0)
                {
                    if (matchingCrews.Any(static c => c.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY))
                    {
                        reason = wo.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                            ? WorkOrderStatusReason.QUEUED_CONTRACTORS_BUSY
                            : WorkOrderStatusReason.QUEUED_CREWS_BUSY;
                    }
                    else if (matchingCrews.Any(static c => c.Status is CrewOperationalStatus.CREW_REST or CrewOperationalStatus.FATIGUED))
                    {
                        reason = WorkOrderStatusReason.QUEUED_CREWS_RESTING;
                    }
                    else
                    {
                        reason = WorkOrderStatusReason.QUEUED_CREW_UNAVAILABLE;
                    }
                }
            }

            if (wo.StatusReasonCode != reason || !string.Equals(wo.StatusReasonMetric, metric, StringComparison.Ordinal))
            {
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = metric };
            }
        }
    }

    private static bool IsBladeContractorWeatherBlocked(
        WorkOrderRecord wo,
        WeatherSiteState weather,
        TurbineUnitState? targetTurbine)
    {
        if (string.Equals(wo.TemplateId, "ec-blade-drone-inspect", StringComparison.OrdinalIgnoreCase))
        {
            bool turbineSpinning = targetTurbine is not null && !targetTurbine.ParkedByOperator && targetTurbine.BreakerClosed;
            return weather.PrecipitationMmph >= 0.5 || weather.FreeStreamWindSpeedMps >= 10.0 || turbineSpinning;
        }

        if (string.Equals(wo.TemplateId, "ec-blade-rope-access-repair", StringComparison.OrdinalIgnoreCase))
        {
            return weather.PrecipitationMmph >= 0.5 || weather.FreeStreamWindSpeedMps >= 8.0;
        }

        return false;
    }

    private sealed record SafetyInspectionZoneDef(string ZoneKey, string DisplayLabel, int BaseTravelMin);

    private static readonly SafetyInspectionZoneDef[] OnshoreSafetyInspectionZones =
    [
        new("MAIN_GATE", "Main Access Gate", 3),
        new("ADMIN_BUILDING", "Administrative Building", 3),
        new("CENTRAL_SWITCHYARD", "Central Switchyard", 4),
        new("BESS_YARD", "BESS Yard", 3),
        new("COLLECTOR_FEEDERS", "Collector Feeders", 5),
        new("WIND_TURBINE_FIELD", "Wind Turbine Field", 6),
        new("AUXILIARY_GATE", "Auxiliary Access Gate", 5)
    ];

    private static readonly SafetyInspectionZoneDef[] OffshoreSafetyInspectionZones =
    [
        new("MAIN_GATE", "Main Marine Pier & Access", 3),
        new("ADMIN_BUILDING", "Onshore Admin & Marine Control", 3),
        new("BESS_YARD", "Onshore BESS & Cable Landing", 4),
        new("AUXILIARY_GATE", "Auxiliary Helideck & Staging", 4),
        new("CENTRAL_SWITCHYARD", "Offshore Substation Platform", 15),
        new("COLLECTOR_FEEDERS", "Subsea Collector Feeders", 8),
        new("WIND_TURBINE_FIELD", "Offshore Wind Turbine Field", 10)
    ];

    private static bool IsPlantEmergencySafetyInspection(WorkOrderRecord wo) =>
        string.Equals(wo.TemplateId, "pw-plant-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase);

    private static SafetyInspectionZoneDef[] GetSafetyInspectionZones(SiteAccessMode accessMode) =>
        accessMode == SiteAccessMode.OFFSHORE ? OffshoreSafetyInspectionZones : OnshoreSafetyInspectionZones;

    private static void AdvancePlantSafetyInspectionOrder(
        List<WorkOrderRecord> orders,
        int orderIndex,
        List<CrewUnitState> roster,
        SimulationWorldState world,
        WeatherSiteState weather,
        long tick,
        int stepMinutes,
        bool debugForceCompleteAll,
        ISeededRng rng,
        List<EventEnvelope> emitted)
    {
        var wo = orders[orderIndex];
        var zones = GetSafetyInspectionZones(weather.SiteAccessMode);

        // Initialize zone 0 if not yet set (e.g., direct IN_PROGRESS entry from save/test).
        if (string.IsNullOrWhiteSpace(wo.SafetyInspectionZoneLabel))
        {
            var z0 = zones[0];
            int initTravel = Math.Max(1, (int)Math.Round(z0.BaseTravelMin * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.5)));
            wo = wo with
            {
                SafetyInspectionZoneIndex = 0,
                SafetyInspectionInTransit = true,
                SafetyInspectionZoneLabel = z0.DisplayLabel,
                SafetyInspectionZoneTicksRemaining = initTravel,
                StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING,
                StatusReasonMetric = $"{z0.DisplayLabel} (1/{zones.Length})"
            };
            orders[orderIndex] = wo;
            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Safety Inspection En Route: {z0.DisplayLabel} (1/{zones.Length})");
            return;
        }

        int zIdx = Math.Clamp(wo.SafetyInspectionZoneIndex, 0, zones.Length - 1);
        var zone = zones[zIdx];
        int rem = debugForceCompleteAll ? 0 : Math.Max(0, wo.SafetyInspectionZoneTicksRemaining - stepMinutes);

        if (wo.SafetyInspectionInTransit)
        {
            if (rem > 0)
            {
                orders[orderIndex] = wo with
                {
                    SafetyInspectionZoneTicksRemaining = rem,
                    SafetyInspectionZoneLabel = zone.DisplayLabel,
                    RemainingWorkTicks = Math.Max(1, ((zones.Length - 1 - zIdx) * 11) + rem + 7),
                    StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING,
                    StatusReasonMetric = $"{zone.DisplayLabel} ({zIdx + 1}/{zones.Length})"
                };
                return;
            }

            // Arrived at zone — check for active 911 services or major safety events immediately!
            if (HasActiveSafetyHazardOr911InZone(zone.ZoneKey, world, orders, out string? arrivalHazard))
            {
                FailSafetyInspectionAtZone(orders, orderIndex, roster, weather, tick, zone, arrivalHazard!, emitted);
                return;
            }

            var zoneRng = rng.DeriveSubstream($"safety-insp-{wo.WorkOrderId}-z{zIdx}");
            int inspectMin = debugForceCompleteAll ? 1 : Math.Clamp(5 + (int)(zoneRng.NextUnitDouble() * 6.0), 5, 10);
            orders[orderIndex] = wo with
            {
                SafetyInspectionInTransit = false,
                SafetyInspectionZoneLabel = zone.DisplayLabel,
                SafetyInspectionZoneTicksRemaining = inspectMin,
                RemainingWorkTicks = Math.Max(1, ((zones.Length - 1 - zIdx) * 11) + inspectMin),
                StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_INSPECTING,
                StatusReasonMetric = $"{zone.DisplayLabel} ({zIdx + 1}/{zones.Length})"
            };
            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Safety Inspection: {zone.DisplayLabel} ({zIdx + 1}/{zones.Length})");
            return;
        }

        // Actively inspecting this zone — verify no active 911 services or major safety events!
        if (HasActiveSafetyHazardOr911InZone(zone.ZoneKey, world, orders, out string? activeHazard))
        {
            FailSafetyInspectionAtZone(orders, orderIndex, roster, weather, tick, zone, activeHazard!, emitted);
            return;
        }

        if (rem > 0)
        {
            orders[orderIndex] = wo with
            {
                SafetyInspectionZoneTicksRemaining = rem,
                SafetyInspectionZoneLabel = zone.DisplayLabel,
                RemainingWorkTicks = Math.Max(1, ((zones.Length - 1 - zIdx) * 11) + rem),
                StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_INSPECTING,
                StatusReasonMetric = $"{zone.DisplayLabel} ({zIdx + 1}/{zones.Length})"
            };
            return;
        }

        // Current zone passed visual safety inspection!
        emitted.Add(new EventEnvelope(
            EventId: $"safe-insp-z{zIdx + 1}-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "PLANT",
            EventType: "PLANT_SAFETY_INSPECTION_ZONE_CLEAR",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: $"SAFE-10{zIdx + 1}",
            Summary: $"PLANT: Safety inspection clear at {zone.DisplayLabel} ({zIdx + 1}/{zones.Length}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "On-Site Plant Field Crew Safety Inspection",
                ["workOrderId"] = wo.WorkOrderId,
                ["zoneKey"] = zone.ZoneKey,
                ["zoneLabel"] = zone.DisplayLabel
            }));

        if (zIdx + 1 < zones.Length)
        {
            var nextZone = zones[zIdx + 1];
            int nextTravel = debugForceCompleteAll
                ? 1
                : Math.Max(1, (int)Math.Round(nextZone.BaseTravelMin * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.5)));
            orders[orderIndex] = wo with
            {
                SafetyInspectionZoneIndex = zIdx + 1,
                SafetyInspectionInTransit = true,
                SafetyInspectionZoneLabel = nextZone.DisplayLabel,
                SafetyInspectionZoneTicksRemaining = nextTravel,
                RemainingWorkTicks = Math.Max(1, ((zones.Length - 2 - zIdx) * 11) + nextTravel + 7),
                StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING,
                StatusReasonMetric = $"{nextZone.DisplayLabel} ({zIdx + 2}/{zones.Length})"
            };
            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Safety Inspection En Route: {nextZone.DisplayLabel} ({zIdx + 2}/{zones.Length})");
            return;
        }

        // All 7 zones passed cleanly! Unlock Plant Emergency System reset!
        orders[orderIndex] = wo with
        {
            Status = WorkOrderStatus.COMPLETED,
            RemainingWorkTicks = 0,
            RemainingDemobTicks = 0,
            RemainingReturnTicks = 0,
            SafetyInspectionZoneTicksRemaining = 0,
            SafetyInspectionInTransit = false,
            StatusReasonCode = WorkOrderStatusReason.NONE,
            StatusReasonMetric = null
        };
        ReleaseAssignedCrew(roster, wo, completedWork: true, tick, emitted);

        emitted.Add(new EventEnvelope(
            EventId: $"safe-insp-pass-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "PLANT",
            EventType: "PLANT_SAFETY_INSPECTION_PASSED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "SAFE-100",
            Summary: "PLANT: Plant-wide safety inspection passed across all 7 areas. Emergency system reset unlocked.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "On-Site Plant Field Crew Safety Inspection",
                ["workOrderId"] = wo.WorkOrderId
            }));

        emitted.Add(new EventEnvelope(
            EventId: $"int-safe-insp-pass-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "PLANT",
            EventType: "INTERNAL_PLANT_SAFETY_INSPECTION_PASSED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Internal bus broadcast: 7-area plant-wide safety inspection passed."));
    }

    private static void FailSafetyInspectionAtZone(
        List<WorkOrderRecord> orders,
        int orderIndex,
        List<CrewUnitState> roster,
        WeatherSiteState weather,
        long tick,
        SafetyInspectionZoneDef zone,
        string hazardReason,
        List<EventEnvelope> emitted)
    {
        var wo = orders[orderIndex];
        int retTicks = Math.Clamp((int)Math.Round(5 * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.0)), 4, 10);
        orders[orderIndex] = wo with
        {
            Status = WorkOrderStatus.RETURNING,
            RemainingWorkTicks = 0,
            RemainingDemobTicks = 0,
            RemainingReturnTicks = retTicks,
            SafetyInspectionZoneTicksRemaining = 0,
            SafetyInspectionInTransit = false,
            SafetyInspectionZoneLabel = zone.DisplayLabel,
            StatusReasonCode = WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD,
            StatusReasonMetric = zone.DisplayLabel
        };
        UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Inspection Failed ({zone.DisplayLabel}) -> Returning to Bay");

        emitted.Add(new EventEnvelope(
            EventId: $"safe-insp-fail-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "PLANT",
            EventType: "PLANT_SAFETY_INSPECTION_FAILED",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "SAFE-301",
            Summary: $"PLANT: Plant-wide safety inspection failed at {zone.DisplayLabel} ({hazardReason}). Resolve active hazard or 911 response and restart safety inspection.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "On-Site Plant Field Crew Safety Inspection",
                ["workOrderId"] = wo.WorkOrderId,
                ["zoneKey"] = zone.ZoneKey,
                ["zoneLabel"] = zone.DisplayLabel,
                ["hazardReason"] = hazardReason
            }));
    }

    private static bool HasActiveSafetyHazardOr911InZone(
        string zoneKey,
        SimulationWorldState world,
        IReadOnlyList<WorkOrderRecord> orders,
        out string? reason)
    {
        var active911 = orders.Where(static o =>
            o.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)).ToList();

        var security = world.WeatherSite.SafeSiteSecurity;
        var unresolvedIncidents = security.ActiveIncidents.Where(static inc => inc.Unresolved).ToList();
        var elecAssets = world.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();

        static bool TargetMatches(string? targetId, params string[] prefixes)
        {
            if (string.IsNullOrWhiteSpace(targetId)) return false;
            foreach (var p in prefixes)
            {
                if (targetId.Contains(p, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        switch (zoneKey)
        {
            case "MAIN_GATE":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "GATE-MAIN", "MAIN-GATE", "PERIM", "PIER", "SITE-GATE", "PLANT")))
                {
                    reason = "active 911 emergency response in Main Access area";
                    return true;
                }
                if (security.ShelterInPlaceActive || unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "MAIN", "GATE", "PERIM") || i.ShelterInPlaceActive))
                {
                    reason = "active perimeter security incident or lockdown";
                    return true;
                }
                break;

            case "ADMIN_BUILDING":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "ADMIN", "OPS", "CTRL", "OFFICE")))
                {
                    reason = "active 911 emergency response at Administrative Building";
                    return true;
                }
                if (security.ShelterInPlaceActive || unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "ADMIN", "OPS", "CTRL")))
                {
                    reason = "active security incident at Administrative Building";
                    return true;
                }
                break;

            case "CENTRAL_SWITCHYARD":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "SUB-")))
                {
                    reason = "active 911 emergency response at Central Switchyard";
                    return true;
                }
                if (elecAssets.Any(a => a.AssetId.StartsWith("SUB-", StringComparison.OrdinalIgnoreCase) && (a.FireActive || a.EmergencyLockout)))
                {
                    reason = "active fire or emergency lockout at Central Switchyard";
                    return true;
                }
                if (unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "SUB", "SWITCH") || TargetMatches(i.TargetEntityId, "SUB-")))
                {
                    reason = "active security incident at Central Switchyard";
                    return true;
                }
                break;

            case "BESS_YARD":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "BES-")))
                {
                    reason = "active 911 emergency response at BESS Yard";
                    return true;
                }
                if (world.PlantBessGrid.BessOffGasDetected
                    || world.PlantBessGrid.BessThermalLockoutActive
                    || elecAssets.Any(a => a.AssetId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase) && (a.FireActive || a.EmergencyLockout)))
                {
                    reason = "active BESS fire, off-gas, or thermal safety lockout";
                    return true;
                }
                if (unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "BES") || TargetMatches(i.TargetEntityId, "BES-")))
                {
                    reason = "active security incident at BESS Yard";
                    return true;
                }
                break;

            case "COLLECTOR_FEEDERS":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "FDR-")))
                {
                    reason = "active 911 emergency response on Collector Feeders";
                    return true;
                }
                if (elecAssets.Any(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) && (a.FireActive || a.EmergencyLockout)))
                {
                    reason = "active collector feeder fire or emergency lockout";
                    return true;
                }
                break;

            case "WIND_TURBINE_FIELD":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "TUR-", "FLEET")))
                {
                    reason = "active 911 emergency response in Wind Turbine Field";
                    return true;
                }
                if (world.TurbineFleet.Turbines.Any(static t => t.NacelleFireActive || t.CatastrophicFailure))
                {
                    reason = "active turbine nacelle fire or catastrophic structural failure";
                    return true;
                }
                if (unresolvedIncidents.Any(i => TargetMatches(i.TargetEntityId, "TUR-")))
                {
                    reason = "active security incident in Wind Turbine Field";
                    return true;
                }
                break;

            case "AUXILIARY_GATE":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "GATE-AUX", "AUX", "HELIDECK")))
                {
                    reason = "active 911 emergency response at Auxiliary Access Gate";
                    return true;
                }
                if (unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "AUX", "HELIDECK", "REAR")))
                {
                    reason = "active security incident at Auxiliary Access Gate";
                    return true;
                }
                break;
        }

        reason = null;
        return false;
    }
}
