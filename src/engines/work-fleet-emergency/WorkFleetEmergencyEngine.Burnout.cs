using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    public const double BurnoutAdvisoryThresholdPct = 75.0;
    public const double BurnoutAdvisoryHysteresisResetPct = 50.0;
    public const double BurnoutResignationThresholdPct = 35.0;
    public const double BurnoutWorkRatePerMin = CrewWorkloadModel.BurnoutWorkRatePerMin;
    public const double BurnoutStandbyRecoveryPerMin = CrewWorkloadModel.BurnoutStandbyRecoveryPerMin;
    public const double BurnoutCrewRestRecoveryPerMin = CrewWorkloadModel.BurnoutCrewRestRecoveryPerMin;
    public const double OffshorePassiveIsolationDriftPerMin = CrewWorkloadModel.OffshorePassiveIsolationDriftPerMin;
    public const double ExhaustionBurnoutSpikePct = 8.0;
    public const double EmergencyPreemptionBurnoutSpikePct = 10.0;

    /// <summary>
    /// BL-110 continuous nonlinear daily resignation probability combining chronic burnout and low-stamina strain.
    /// Returns 0.0 when effectiveStrain &lt;= 35.0 (~1% at 45, ~7% at 60, ~21% at 75, ~36% at 85, ~65% at 100).
    /// </summary>
    public static double ComputeDailyResignationProbability(
        double burnoutPct,
        double staminaPct,
        CrewExperienceTier tier = CrewExperienceTier.WIND_TECH_2)
    {
        double staminaStrain = staminaPct < 60.0
            ? ((60.0 - Math.Max(0.0, staminaPct)) / 60.0) * (tier == CrewExperienceTier.WIND_TECH_4 ? 12.0 : 18.0)
            : 0.0;
        double effectiveStrain = Math.Clamp(burnoutPct + staminaStrain, 0.0, 100.0);
        if (effectiveStrain <= BurnoutResignationThresholdPct)
        {
            return 0.0;
        }

        double t = (effectiveStrain - BurnoutResignationThresholdPct) / (100.0 - BurnoutResignationThresholdPct);
        return Math.Clamp(0.005 + (0.65 * Math.Pow(t, 2.4)), 0.0, 0.75);
    }

    public static double ComputeEffectiveStrain(
        double burnoutPct,
        double staminaPct,
        CrewExperienceTier tier = CrewExperienceTier.WIND_TECH_2)
    {
        double staminaStrain = staminaPct < 60.0
            ? ((60.0 - Math.Max(0.0, staminaPct)) / 60.0) * (tier == CrewExperienceTier.WIND_TECH_4 ? 12.0 : 18.0)
            : 0.0;
        return Math.Clamp(burnoutPct + staminaStrain, 0.0, 100.0);
    }

    private static Dictionary<string, CrewExperienceInternalState> CloneCrewExperienceMap(SimulationWorldState world)
    {
        var source = world.SafeDomainInternal.SafeWorkEmergency.SafeCrewExperience;
        var map = new Dictionary<string, CrewExperienceInternalState>(source.Count + 4, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in source)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
            {
                map[kv.Key] = kv.Value;
            }
        }
        return map;
    }

    private static Dictionary<string, CrewBurnoutInternalState> CloneCrewBurnoutMap(SimulationWorldState world)
    {
        var source = world.SafeDomainInternal.SafeWorkEmergency.SafeCrewBurnout;
        var map = new Dictionary<string, CrewBurnoutInternalState>(source.Count + 4, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in source)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
            {
                map[kv.Key] = kv.Value;
            }
        }
        return map;
    }

    private static void ApplyBurnoutSpike(
        Dictionary<string, CrewBurnoutInternalState> burnoutMap,
        string crewId,
        double rawDeltaPct,
        WorkforceUpgradeModifiers upgradeMods)
    {
        if (string.IsNullOrWhiteSpace(crewId) || rawDeltaPct <= 0.0)
        {
            return;
        }

        var current = burnoutMap.TryGetValue(crewId, out var existing)
            ? existing
            : CrewBurnoutInternalState.Default;
        double next = Math.Clamp(current.BurnoutPct + (rawDeltaPct * upgradeMods.BurnoutBuildupScale), 0.0, 100.0);
        burnoutMap[crewId] = current with { BurnoutPct = next };
    }

    private static void ApplyBurnoutSpikesFromEvents(
        Dictionary<string, CrewBurnoutInternalState> burnoutMap,
        IReadOnlyList<CrewUnitState> roster,
        IReadOnlyList<EventEnvelope> emitted,
        int startEventIndex,
        WorkforceUpgradeModifiers upgradeMods)
    {
        for (int i = startEventIndex; i < emitted.Count; i++)
        {
            var ev = emitted[i];
            if (ev.Metadata is null || !ev.Metadata.TryGetValue("crewId", out string? crewId) || string.IsNullOrWhiteSpace(crewId))
            {
                continue;
            }

            var crew = roster.FirstOrDefault(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
            if (crew is null || crew.ResourceType != DispatchResourceType.PLANT_WORKFORCE || crew.IsRemoteMutualAid)
            {
                continue;
            }

            if (string.Equals(ev.EventType, "CREW_REST_STARTED", StringComparison.Ordinal)
                && ev.Metadata.TryGetValue("trigger", out string? trigger)
                && string.Equals(trigger, "AUTOMATIC_LOW_STAMINA", StringComparison.Ordinal))
            {
                ApplyBurnoutSpike(burnoutMap, crewId, ExhaustionBurnoutSpikePct, upgradeMods);
            }
            else if (string.Equals(ev.EventType, "WORK_ORDER_ABORTED_PENALTY", StringComparison.Ordinal))
            {
                ApplyBurnoutSpike(burnoutMap, crewId, EmergencyPreemptionBurnoutSpikePct, upgradeMods);
            }
        }
    }

    private static void ApplyWorkforceUpgradeMoralePulse(
        Dictionary<string, CrewBurnoutInternalState> burnoutMap,
        IReadOnlyList<CrewUnitState> roster,
        IReadOnlyList<string> commissionedUpgradeIds)
    {
        foreach (string upgradeId in commissionedUpgradeIds)
        {
            var spec = UpgradeCatalog.Find(upgradeId);
            if (spec is null || spec.Category != UpgradeCategory.WORKFORCE_BAY)
            {
                continue;
            }

            double relief = string.Equals(upgradeId, "BAY_CREW_REC_WELLNESS", StringComparison.OrdinalIgnoreCase)
                ? 20.0
                : 8.0;

            foreach (var crew in roster)
            {
                if (crew.ResourceType != DispatchResourceType.PLANT_WORKFORCE || crew.IsRemoteMutualAid)
                {
                    continue;
                }

                var current = burnoutMap.TryGetValue(crew.CrewId, out var existing)
                    ? existing
                    : CrewBurnoutInternalState.Default;
                double nextPct = Math.Clamp(current.BurnoutPct - relief, 0.0, 100.0);
                bool nextWarn = nextPct < BurnoutAdvisoryHysteresisResetPct ? false : current.BurnoutWarningEmitted;
                burnoutMap[crew.CrewId] = current with
                {
                    BurnoutPct = nextPct,
                    BurnoutWarningEmitted = nextWarn
                };
            }
        }
    }

    private static void AdvanceCrewBurnoutAndResignations(
        List<CrewUnitState> roster,
        List<WorkOrderRecord> orders,
        Dictionary<string, CrewBurnoutInternalState> burnoutMap,
        Dictionary<string, CrewExperienceInternalState> experienceMap,
        WeatherSiteState weather,
        WorkforceUpgradeModifiers upgradeMods,
        int stepMinutes,
        int currentDay,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> emitted,
        ref CrewResignationNotice? pendingCrewResignation)
    {
        bool isOffshore = weather.SiteAccessMode == SiteAccessMode.OFFSHORE;

        // Iterate backward so removing a resigned crew never skips siblings.
        for (int i = roster.Count - 1; i >= 0; i--)
        {
            var crew = roster[i];
            if (crew.ResourceType != DispatchResourceType.PLANT_WORKFORCE || crew.IsRemoteMutualAid)
            {
                continue;
            }

            var state = burnoutMap.TryGetValue(crew.CrewId, out var existing)
                ? existing
                : CrewBurnoutInternalState.Default;
            double burnoutPct = state.BurnoutPct;
            bool warningEmitted = state.BurnoutWarningEmitted;
            int lastRollDay = state.LastResignationRollDay;

            if (crew.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY)
            {
                burnoutPct += CrewWorkloadModel.ComputeWorkBurnoutDelta(
                    stepMinutes,
                    crew.FatiguePct,
                    crew.Status == CrewOperationalStatus.EMERGENCY ? DispatchPriority.EMERGENCY : DispatchPriority.NORMAL,
                    isOffshore,
                    upgradeMods.BurnoutBuildupScale,
                    upgradeMods.OffshoreIsolationScale);
            }
            else if (crew.Status == CrewOperationalStatus.CREW_REST)
            {
                burnoutPct += CrewWorkloadModel.ComputeCrewRestBurnoutDelta(stepMinutes, upgradeMods.BurnoutRestRecoveryScale);
                if (isOffshore)
                {
                    // Match runtime rule: offshore passive drift is suppressed during CREW_REST.
                }
            }
            else if (crew.Status == CrewOperationalStatus.NOMINAL)
            {
                burnoutPct += CrewWorkloadModel.ComputeStandbyBurnoutDelta(
                    stepMinutes,
                    isOffshore: false,
                    upgradeMods.BurnoutRestRecoveryScale,
                    upgradeMods.OffshoreIsolationScale);
            }

            if (isOffshore && crew.Status != CrewOperationalStatus.CREW_REST)
            {
                burnoutPct += OffshorePassiveIsolationDriftPerMin
                    * stepMinutes
                    * upgradeMods.OffshoreIsolationScale;
            }

            burnoutPct = Math.Clamp(burnoutPct, 0.0, 100.0);
            double effectiveStrain = ComputeEffectiveStrain(burnoutPct, crew.FatiguePct, crew.ExperienceTier);

            if (effectiveStrain < BurnoutAdvisoryHysteresisResetPct)
            {
                warningEmitted = false;
            }
            else if (effectiveStrain >= BurnoutAdvisoryThresholdPct && !warningEmitted)
            {
                warningEmitted = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"crew-timeoff-{crew.CrewId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: crew.CrewId,
                    EventType: "CREW_TIME_OFF_REQUESTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CREW-208",
                    Summary: $"OPS: Crew {crew.EffectiveDisplayName} has requested time off due to sustained workload.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Site Operations HR & Shift Desk",
                        ["crewId"] = crew.CrewId,
                        ["crewName"] = crew.EffectiveDisplayName,
                        ["unitCode"] = crew.EffectiveUnitCode
                    }));
            }

            // Continuous probabilistic resignation check evaluated at most once per simulated day per crew (never during active Crew Rest).
            double prob = ComputeDailyResignationProbability(burnoutPct, crew.FatiguePct, crew.ExperienceTier);
            if (prob > 0.0
                && crew.Status != CrewOperationalStatus.CREW_REST
                && currentDay > lastRollDay)
            {
                lastRollDay = currentDay;
                double roll = rng.DeriveSubstream($"crew-burnout-{crew.CrewId}-d{currentDay}").NextUnitDouble();
                if (roll < prob)
                {
                    ExecuteCrewResignation(roster, orders, burnoutMap, experienceMap, i, tick, emitted, ref pendingCrewResignation);
                    continue;
                }
            }

            burnoutMap[crew.CrewId] = new CrewBurnoutInternalState(
                BurnoutPct: burnoutPct,
                BurnoutWarningEmitted: warningEmitted,
                LastResignationRollDay: lastRollDay);
        }
    }

    private static void ExecuteCrewResignation(
        List<CrewUnitState> roster,
        List<WorkOrderRecord> orders,
        Dictionary<string, CrewBurnoutInternalState> burnoutMap,
        Dictionary<string, CrewExperienceInternalState> experienceMap,
        int rosterIndex,
        long tick,
        List<EventEnvelope> emitted,
        ref CrewResignationNotice? pendingCrewResignation)
    {
        var crew = roster[rosterIndex];
        string crewId = crew.CrewId;
        string crewName = crew.EffectiveDisplayName;
        string unitCode = crew.EffectiveUnitCode;

        roster.RemoveAt(rosterIndex);
        burnoutMap.Remove(crewId);
        experienceMap.Remove(crewId);

        // Cleanly unpin and requeue any active or queued work orders referencing the departing crew.
        for (int oi = 0; oi < orders.Count; oi++)
        {
            var wo = orders[oi];
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
            {
                continue;
            }

            bool wasAssigned = string.Equals(wo.AssignedCrewId, crewId, StringComparison.OrdinalIgnoreCase);
            bool wasPinned = string.Equals(wo.RequestedCrewId, crewId, StringComparison.OrdinalIgnoreCase);
            if (!wasAssigned && !wasPinned)
            {
                continue;
            }

            var nextStatus = wo.Status is WorkOrderStatus.STAGING
                or WorkOrderStatus.EN_ROUTE_STAGING
                or WorkOrderStatus.LOTO_ISOLATION
                or WorkOrderStatus.IN_PROGRESS
                or WorkOrderStatus.DEMOBILIZING
                or WorkOrderStatus.RETURNING
                    ? WorkOrderStatus.QUEUED
                    : wo.Status;

            orders[oi] = wo with
            {
                Status = nextStatus,
                StatusReasonCode = nextStatus == WorkOrderStatus.QUEUED ? WorkOrderStatusReason.NONE : wo.StatusReasonCode,
                AssignedCrewId = wasAssigned ? null : wo.AssignedCrewId,
                AssignedCrewName = wasAssigned ? null : wo.AssignedCrewName,
                AssignedUnitCallsign = wasAssigned ? null : wo.AssignedUnitCallsign,
                RequestedCrewId = wasPinned ? null : wo.RequestedCrewId
            };
        }

        string noticeMessage = $"Crew {crewName} has resigned due to low work satisfaction. Ensure you balance work, rest, and crew needs.";
        emitted.Add(new EventEnvelope(
            EventId: $"crew-resigned-{crewId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: crewId,
            EventType: "CREW_RESIGNED",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-209",
            Summary: $"OPS: Crew {crewName} ({unitCode}) has resigned due to low work satisfaction.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site Operations HR & Shift Desk",
                ["crewId"] = crewId,
                ["crewName"] = crewName,
                ["unitCode"] = unitCode
            }));

        pendingCrewResignation = new CrewResignationNotice(
            NoticeId: $"crew-resign-{crewId}-t{tick}",
            CrewId: crewId,
            CrewName: crewName,
            UnitCode: unitCode,
            Tick: tick,
            Message: noticeMessage);
    }
}
