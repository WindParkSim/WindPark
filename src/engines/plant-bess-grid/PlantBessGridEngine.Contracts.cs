using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private (ContractsState NextState, double TickAwardUsd) EvaluateContractsTick(
        EngineTickInput input,
        PlantBessGridState prev,
        IReadOnlyList<string> installedUpgrades,
        bool isUpsBuilt,
        bool isAtsBuilt,
        bool isDieselBuilt,
        int dieselLastTestDay,
        double tickRevenueUsd,
        double tickBaseAndPayrollOpexUsd,
        double tickMaintenanceUsd,
        double tickPenaltyUsd,
        double paidExportMwh,
        double arbitrageNetProfitUsd,
        double cumulativeFaultLostMwh,
        bool subIdsCompromised,
        List<EventEnvelope> emitted)
    {
        var world = input.ReadOnlyWorld;
        var weather = world.WeatherSite;
        var turbines = world.TurbineFleet.Turbines;
        var crewRoster = world.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>();
        int currentDay = Math.Max(1, weather.DayNumber);
        int prevDay = Math.Max(1, prev.Tick > 0 ? Math.Max(1, currentDay - (weather.MinuteOfDay == 0 && input.SimulatedMinutesPerTick == 1 ? 1 : 0)) : currentDay);
        double tickHours = Math.Max(1, input.SimulatedMinutesPerTick) / 60.0;
        double tickMinutes = Math.Max(1, input.SimulatedMinutesPerTick);

        var prevContracts = prev.SafeContractsState;
        var activeSlots = prevContracts.SafeActiveSlots.ToList();
        var completedIds = prevContracts.SafeCompletedContractIds.ToList();
        var completedTiers = new Dictionary<string, int>(prevContracts.SafeCompletedTierByContractId, StringComparer.OrdinalIgnoreCase);
        var cooldowns = new Dictionary<string, int>(prevContracts.SafeCooldownUntilDayByContractId, StringComparer.OrdinalIgnoreCase);
        var history = prevContracts.SafeCompletedHistory.ToList();

        var effectiveAccessMode = _siteAccessMode == SiteAccessMode.OFFSHORE || weather.SiteAccessMode == SiteAccessMode.OFFSHORE
            ? SiteAccessMode.OFFSHORE
            : SiteAccessMode.ONSHORE;

        // Compute fleet acoustic peak & sensor health once per tick (strict 4-tier OT/SCADA integrity).
        double fleetPeakDba = 0.0;
        string? fleetPeakUnitId = null;
        bool anyAcousticSensorOffline = false;
        bool anyUnitGenerating = false;
        for (int i = 0; i < turbines.Count; i++)
        {
            var t = turbines[i];
            if (t.ActivePowerMw > 0.05)
            {
                anyUnitGenerating = true;
            }
            double dba = t.Telemetry?.AcousticNoiseDba ?? 0.0;
            if (dba > fleetPeakDba)
            {
                fleetPeakDba = dba;
                fleetPeakUnitId = t.TurbineId;
            }
            string acoustSensorId = TurbineSensorIds.For(t.TurbineId).RotorAcoust;
            if (t.Sensors is not null)
            {
                for (int s = 0; s < t.Sensors.Count; s++)
                {
                    var rec = t.Sensors[s];
                    if (string.Equals(rec.SensorId, acoustSensorId, StringComparison.OrdinalIgnoreCase)
                        && (rec.HardwareFaultActive || rec.SoftGlitchActive || rec.RebootTicksRemaining > 0))
                    {
                        anyAcousticSensorOffline = true;
                        break;
                    }
                }
            }
        }

        // Plant workforce utilization directly from ReadOnlyWorld.WorkEmergency.CrewRoster (pure headless determinism).
        int activePlantCrews = 0;
        int busyPlantCrews = 0;
        for (int i = 0; i < crewRoster.Count; i++)
        {
            var c = crewRoster[i];
            if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid)
            {
                activePlantCrews++;
                if (c.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY)
                {
                    busyPlantCrews++;
                }
            }
        }

        // 1. Process ACCEPT_CONTRACT & ABANDON_CONTRACT commands.
        foreach (var cmd in input.Commands)
        {
            if (cmd.CommandType == CommandType.ACCEPT_CONTRACT)
            {
                HandleAcceptContractCommand(
                    cmd, input.Tick, currentDay, effectiveAccessMode,
                    weather.EffectiveResidentialNoisePermitEnabled,
                    weather.EffectiveBatActivityEnabled,
                    cumulativeFaultLostMwh,
                    activeSlots, completedIds, completedTiers, cooldowns, emitted);
            }
            else if (cmd.CommandType == CommandType.ABANDON_CONTRACT)
            {
                HandleAbandonContractCommand(cmd, input.Tick, currentDay, activeSlots, cooldowns, emitted);
            }
        }

        // 2. Scan fresh incoming events once (strictly using input.IsFreshEvent(ev)).
        bool hasOshaOrLotoBreach = false;
        bool hasWildlifeFine = false;
        bool hasFaaFine = false;
        bool hasSecurityLoss = false;
        bool hasNoiseBreach = false;
        bool hasFlickerFine = false;
        bool hasProtestFine = false;
        bool hasFalseDispatchFine = false;
        bool hasFatigueIncident = false;
        bool hasResignation = false;
        bool hasCleanDieselTest = false;
        bool hasFaultTrip = false;
        bool hasCatastrophicFailure = false;
        int capitalProjectsCompletedThisTick = 0;

        for (int i = 0; i < input.IncomingEvents.Count; i++)
        {
            var ev = input.IncomingEvents[i];
            if (!input.IsFreshEvent(ev, EngineId.PLANT_BESS_GRID)) continue;

            switch (ev.EventType)
            {
                case EventTypes.OshaLotoProceduralViolation:
                case EventTypes.LotoBreachEmergency:
                    hasOshaOrLotoBreach = true;
                    break;
                case EventTypes.WildlifeProtectedSpeciesFine:
                    hasWildlifeFine = true;
                    break;
                case EventTypes.FaaAviationBeaconFine:
                    hasFaaFine = true;
                    break;
                case EventTypes.SecurityFinancialLoss:
                    hasSecurityLoss = true;
                    break;
                case EventTypes.NighttimeAcousticBreach:
                    hasNoiseBreach = true;
                    break;
                case EventTypes.ShadowFlickerPermitFine:
                    hasFlickerFine = true;
                    break;
                case EventTypes.ProtestRegulatoryFine:
                    hasProtestFine = true;
                    break;
                case EventTypes.AuthorityFalseDispatchFine:
                    hasFalseDispatchFine = true;
                    break;
                case "FAILED_CREW_FATIGUE":
                case "ABORTED_FATIGUE_DAMAGE":
                case "WORK_ORDER_ABORTED_PENALTY":
                    if (ev.Metadata is not null && ev.Metadata.TryGetValue("reason", out var r)
                        && r.Contains("fatigue", StringComparison.OrdinalIgnoreCase))
                    {
                        hasFatigueIncident = true;
                    }
                    else if (ev.EventType is "FAILED_CREW_FATIGUE" or "ABORTED_FATIGUE_DAMAGE")
                    {
                        hasFatigueIncident = true;
                    }
                    break;
                case "CREW_RESIGNED":
                case "PLANT_CREW_RESIGNED":
                    hasResignation = true;
                    break;
                case "DIESEL_GEN_TEST_PASSED":
                case "DIESEL_TEST_COMPLETED":
                    hasCleanDieselTest = true;
                    break;
                case EventTypes.TurbineCommissioned:
                case EventTypes.TurbineRepowered:
                case "SUBSTATION_UPGRADED":
                case "BESS_RACK_COMMISSIONED":
                case EventTypes.BessRackRepowered:
                    capitalProjectsCompletedThisTick++;
                    break;
                case "TURBINE_FAULT_TRIP":
                case "SUBSTATION_XFMR_THERMAL_TRIP":
                case "SUBSTATION_XFMR_DGA_TRIP":
                    hasFaultTrip = true;
                    break;
            }
        }

        if (turbines.Any(static t => t.CatastrophicFailure))
        {
            hasCatastrophicFailure = true;
        }
        if (turbines.Any(static t => t.OperationalState == TurbineOperationalState.FAULT_TRIP))
        {
            hasFaultTrip = true;
        }

        // Availability snapshot for MUN_GRID_RELIABILITY
        int onlineCount = turbines.Count(static t => t.OperationalState is not (TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.LOTO_MAINTENANCE) && !t.CatastrophicFailure);
        double availabilityPct = turbines.Count > 0 ? (onlineCount / (double)turbines.Count) * 100.0 : 100.0;

        // Severe weather indicator for MUN_STORM_READINESS
        bool severeWeatherActive = weather.FreeStreamWindSpeedMps >= 18.0
            || weather.GustWindSpeedMps >= 22.0
            || weather.AmbientTempC >= 36.0
            || weather.AmbientTempC <= -8.0
            || weather.IceThrowExclusionActive
            || weather.PrecipitationMmph >= 8.0
            || weather.ActiveWildfireFront;

        double tickOperatingCostUsd = tickBaseAndPayrollOpexUsd + tickMaintenanceUsd + tickPenaltyUsd;
        double grantsBonusMult = ComputeGovernmentGrantBonusMultiplier(installedUpgrades);
        bool hasGrantsManager = grantsBonusMult > 1.001;
        double tickAwardUsd = 0.0;
        double rollingUtilPct = prevContracts.RollingCrewUtilizationPct;

        // 3. Advance each active contract slot.
        for (int sIdx = activeSlots.Count - 1; sIdx >= 0; sIdx--)
        {
            var slot = activeSlots[sIdx];
            var spec = ContractCatalog.Find(slot.ContractId);
            if (spec is null)
            {
                activeSlots.RemoveAt(sIdx);
                continue;
            }

            bool dayRolledOver = slot.LastEvaluatedDay > 0 && currentDay > slot.LastEvaluatedDay;
            bool completedNow = false;
            bool disqualified = false;
            string? resetReason = null;

            switch (spec.EvaluatorType)
            {
                case ContractEvaluatorType.OSHA_SAFETY_STREAK:
                {
                    int targetDays = spec.GetParamInt("targetDays", 30);
                    bool qualifiedActivity = slot.WindowQualifiedActivity || turbines.Count >= 1 || world.WorkEmergency.ActiveWorkOrderCount >= 1;
                    bool bad = slot.DayDisqualified || hasOshaOrLotoBreach;
                    int streak = slot.StreakDaysCompleted;
                    if (hasOshaOrLotoBreach)
                    {
                        disqualified = true;
                        streak = 0;
                        bad = false;
                        resetReason = "LOTO citation or breach reset streak.";
                    }
                    else if (dayRolledOver)
                    {
                        if (!bad && qualifiedActivity) streak++;
                        bad = false;
                    }
                    slot = slot with
                    {
                        StreakDaysCompleted = streak,
                        ProgressValue = streak,
                        TargetValue = targetDays,
                        WindowQualifiedActivity = qualifiedActivity,
                        DayDisqualified = bad,
                        Status = ContractSlotStatus.ACTIVE,
                        StatusDetail = $"{streak}/{targetDays} clean days",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = streak >= targetDays;
                    break;
                }

                case ContractEvaluatorType.TURBINE_RETROFIT_COVERAGE:
                {
                    double reqRatio = spec.GetParamDouble("requiredRatio", 0.5);
                    var retrofitIds = spec.GetParamStringArray("retrofitIds");
                    int eligibleCount = turbines.Count(t => retrofitIds.Any(id => t.HasRetrofit(id)));
                    int minUnits = Math.Max(1, spec.MinCommissionedTurbines);
                    int requiredUnits = turbines.Count >= minUnits
                        ? (int)Math.Ceiling(turbines.Count * reqRatio)
                        : minUnits;
                    slot = slot with
                    {
                        ProgressValue = eligibleCount,
                        TargetValue = requiredUnits,
                        StatusDetail = turbines.Count < minUnits
                            ? $"{turbines.Count}/{minUnits} commissioned units min"
                            : $"{eligibleCount}/{requiredUnits} units equipped",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = turbines.Count >= minUnits && eligibleCount >= requiredUnits;
                    break;
                }

                case ContractEvaluatorType.FAA_STROBE_COVERAGE:
                {
                    var retrofitIds = spec.GetParamStringArray("retrofitIds");
                    int eligibleCount = turbines.Count(t => retrofitIds.Any(id => t.HasRetrofit(id)));
                    int minUnits = Math.Max(1, spec.MinCommissionedTurbines);
                    int requiredUnits = Math.Max(minUnits, turbines.Count);
                    bool fineActive = hasFaaFine || turbines.Any(static t => t.AviationBeaconFineLevied);
                    slot = slot with
                    {
                        ProgressValue = eligibleCount,
                        TargetValue = requiredUnits,
                        StatusDetail = fineActive
                            ? "Active FAA beacon fine blocks verification"
                            : (turbines.Count < minUnits ? $"{turbines.Count}/{minUnits} commissioned units min" : $"{eligibleCount}/{requiredUnits} units equipped"),
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = !fineActive && turbines.Count >= minUnits && eligibleCount >= requiredUnits;
                    break;
                }

                case ContractEvaluatorType.EPA_ACOUSTIC_COMPLIANCE:
                {
                    int targetDays = spec.GetParamInt("targetDays", 30);
                    double maxDba = spec.GetParamDouble("maxDba", 95.5);
                    double dayPeak = Math.Max(slot.CurrentDayPeakAcousticDba, fleetPeakDba);
                    string? dayPeakUnit = fleetPeakDba >= slot.CurrentDayPeakAcousticDba ? fleetPeakUnitId : slot.CurrentDayPeakAcousticUnitId;
                    bool genToday = slot.CurrentDayAnyUnitGenerating || anyUnitGenerating;
                    int streak = slot.StreakDaysCompleted;
                    var slotStatus = anyAcousticSensorOffline ? ContractSlotStatus.SENSOR_OFFLINE_HOLD : ContractSlotStatus.ACTIVE;

                    if (anyAcousticSensorOffline)
                    {
                        slot = slot with
                        {
                            Status = ContractSlotStatus.SENSOR_OFFLINE_HOLD,
                            CurrentDayPeakAcousticDba = dayPeak,
                            CurrentDayPeakAcousticUnitId = dayPeakUnit,
                            CurrentDayAnyUnitGenerating = genToday,
                            StatusDetail = "SENSOR_OFFLINE_HOLD (ROTOR-ACOUST)",
                            LastEvaluatedDay = currentDay
                        };
                    }
                    else if (fleetPeakDba >= maxDba && anyUnitGenerating)
                    {
                        bool alreadyFlaggedThisEpisode = streak == 0
                            && (slot.StatusDetail?.Contains("exceeded limit", StringComparison.OrdinalIgnoreCase) ?? false);
                        if (!alreadyFlaggedThisEpisode)
                        {
                            disqualified = true;
                            resetReason = $"Fleet peak {fleetPeakDba:F1} dB(A) ({fleetPeakUnitId}) >= {maxDba:F1} dB(A).";
                        }
                        streak = 0;
                        slot = slot with
                        {
                            StreakDaysCompleted = 0,
                            ProgressValue = 0,
                            TargetValue = targetDays,
                            Status = ContractSlotStatus.ACTIVE,
                            CurrentDayPeakAcousticDba = fleetPeakDba,
                            CurrentDayPeakAcousticUnitId = fleetPeakUnitId,
                            CurrentDayAnyUnitGenerating = genToday,
                            StatusDetail = $"Peak {fleetPeakDba:F1} dB(A) ({fleetPeakUnitId}) exceeded limit",
                            LastEvaluatedDay = currentDay
                        };
                    }
                    else
                    {
                        if (dayRolledOver)
                        {
                            if (genToday && dayPeak < maxDba)
                            {
                                streak++;
                            }
                            dayPeak = fleetPeakDba;
                            dayPeakUnit = fleetPeakUnitId;
                            genToday = anyUnitGenerating;
                        }
                        slot = slot with
                        {
                            StreakDaysCompleted = streak,
                            ProgressValue = streak,
                            TargetValue = targetDays,
                            Status = slotStatus,
                            CurrentDayPeakAcousticDba = dayPeak,
                            CurrentDayPeakAcousticUnitId = dayPeakUnit,
                            CurrentDayAnyUnitGenerating = genToday,
                            StatusDetail = $"{streak}/{targetDays}d | Peak {fleetPeakDba:F1} dB(A) ({fleetPeakUnitId ?? "-"})",
                            LastEvaluatedDay = currentDay
                        };
                        completedNow = streak >= targetDays;
                    }
                    break;
                }

                case ContractEvaluatorType.PLANT_UPGRADE_PLUS_CLEAN_STREAK:
                {
                    int targetDays = spec.GetParamInt("targetDays", 14);
                    var reqUpgrades = spec.GetParamStringArray("requiredUpgrades");
                    var disqEvents = spec.GetParamStringArray("disqualifyingEvents");
                    bool checkOtIds = spec.GetParamBool("checkOtIdsClear");
                    bool allInstalled = reqUpgrades.All(id => installedUpgrades.Contains(id, StringComparer.OrdinalIgnoreCase));
                    bool hitBad = (disqEvents.Contains(EventTypes.WildlifeProtectedSpeciesFine) && hasWildlifeFine)
                        || (disqEvents.Contains(EventTypes.SecurityFinancialLoss) && hasSecurityLoss)
                        || (checkOtIds && subIdsCompromised);
                    int streak = slot.StreakDaysCompleted;
                    if (hitBad)
                    {
                        disqualified = true;
                        streak = 0;
                        resetReason = "Disqualifying compliance or security event reset streak.";
                    }
                    else if (dayRolledOver && allInstalled)
                    {
                        streak++;
                    }
                    slot = slot with
                    {
                        StreakDaysCompleted = streak,
                        ProgressValue = allInstalled ? streak : 0,
                        TargetValue = targetDays,
                        StatusDetail = allInstalled
                            ? $"{streak}/{targetDays} clean days"
                            : $"Waiting for upgrade(s): {string.Join(", ", reqUpgrades.Where(u => !installedUpgrades.Contains(u, StringComparer.OrdinalIgnoreCase)))}",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = allInstalled && streak >= targetDays;
                    break;
                }

                case ContractEvaluatorType.DOE_BLACKSTART_RESILIENCE:
                {
                    var anyOf = spec.GetParamStringArray("anyUpgradeOf");
                    bool triadBuilt = isUpsBuilt && isAtsBuilt && isDieselBuilt;
                    bool hasUpg = anyOf.Any(id => installedUpgrades.Contains(id, StringComparer.OrdinalIgnoreCase));
                    bool testDone = slot.CleanDieselLoadTestCompleted || hasCleanDieselTest || (isDieselBuilt && dieselLastTestDay >= slot.EnrolledDay);
                    int checksDone = (triadBuilt ? 1 : 0) + (hasUpg ? 1 : 0) + (testDone ? 1 : 0);
                    slot = slot with
                    {
                        CleanDieselLoadTestCompleted = testDone,
                        ProgressValue = checksDone,
                        TargetValue = 3,
                        StatusDetail = $"{checksDone}/3 prerequisites (Triad:{(triadBuilt ? "OK" : "No")}, Upg:{(hasUpg ? "OK" : "No")}, Test:{(testDone ? "OK" : "No")})",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = triadBuilt && hasUpg && testDone;
                    break;
                }

                case ContractEvaluatorType.ACTIVE_CREW_COUNT:
                {
                    int target = spec.GetParamInt("targetCrews", 4);
                    slot = slot with
                    {
                        ProgressValue = activePlantCrews,
                        TargetValue = target,
                        StatusDetail = $"{activePlantCrews}/{target} active plant crews",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = activePlantCrews >= target;
                    break;
                }

                case ContractEvaluatorType.PLANT_UPGRADE_COMMISSIONED:
                {
                    string? upgId = spec.GetParamString("upgradeId");
                    bool built = !string.IsNullOrWhiteSpace(upgId) && installedUpgrades.Contains(upgId, StringComparer.OrdinalIgnoreCase);
                    slot = slot with
                    {
                        ProgressValue = built ? 1 : 0,
                        TargetValue = 1,
                        StatusDetail = built ? "Commissioned" : $"Requires {upgId}",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = built;
                    break;
                }

                case ContractEvaluatorType.GRID_RELIABILITY_STREAK:
                {
                    var tierSpec = spec.ResolveTier(slot.TargetTier);
                    int targetDays = (int)Math.Round(tierSpec?.TargetValue ?? 14);
                    double minAvail = spec.GetParamDouble("minAvailabilityPct", 96.0);
                    int streak = slot.StreakDaysCompleted;
                    bool bad = hasFaultTrip || availabilityPct < minAvail;
                    if (bad && turbines.Count >= spec.MinCommissionedTurbines)
                    {
                        disqualified = true;
                        streak = 0;
                        resetReason = hasFaultTrip
                            ? "Fault trip reset reliability streak."
                            : $"Availability {availabilityPct:F1}% below {minAvail:F1}%.";
                    }
                    else if (dayRolledOver && turbines.Count >= spec.MinCommissionedTurbines)
                    {
                        streak++;
                    }
                    slot = slot with
                    {
                        StreakDaysCompleted = streak,
                        ProgressValue = streak,
                        TargetValue = targetDays,
                        StatusDetail = $"{streak}/{targetDays}d | Avail {availabilityPct:F1}%",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = streak >= targetDays;
                    break;
                }

                case ContractEvaluatorType.CLEAN_ENERGY_DELIVERY:
                {
                    var tierSpec = spec.ResolveTier(slot.TargetTier);
                    double targetMwh = tierSpec?.TargetValue ?? 1000.0;
                    double cumMwh = slot.CumulativeExportedMwh + paidExportMwh;
                    slot = slot with
                    {
                        CumulativeExportedMwh = cumMwh,
                        ProgressValue = Math.Round(cumMwh, 1),
                        TargetValue = targetMwh,
                        StatusDetail = $"{cumMwh:N1} / {targetMwh:N0} MWh",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = cumMwh >= targetMwh;
                    break;
                }

                case ContractEvaluatorType.STORM_READINESS_HOURS:
                {
                    double targetHrs = spec.GetParamDouble("targetHours", 6.0);
                    double cumHrs = slot.CumulativeStormHours + (severeWeatherActive ? tickHours : 0.0);
                    bool bad = hasCatastrophicFailure || hasOshaOrLotoBreach || hasFalseDispatchFine;
                    if (bad)
                    {
                        disqualified = true;
                        cumHrs = 0.0;
                        resetReason = "Failure, LOTO violation, or false-dispatch fine reset storm window.";
                    }
                    slot = slot with
                    {
                        CumulativeStormHours = cumHrs,
                        ProgressValue = Math.Round(cumHrs, 2),
                        TargetValue = targetHrs,
                        StatusDetail = $"{cumHrs:F1}/{targetHrs:F1} severe weather hr",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = cumHrs >= targetHrs;
                    break;
                }

                case ContractEvaluatorType.GOOD_NEIGHBOR_STREAK:
                {
                    int targetDays = spec.GetParamInt("targetDays", 30);
                    int streak = slot.StreakDaysCompleted;
                    if (hasNoiseBreach || hasFlickerFine || hasProtestFine)
                    {
                        disqualified = true;
                        streak = 0;
                        resetReason = "Noise, flicker, or protest fine reset streak.";
                    }
                    else if (dayRolledOver)
                    {
                        streak++;
                    }
                    slot = slot with
                    {
                        StreakDaysCompleted = streak,
                        ProgressValue = streak,
                        TargetValue = targetDays,
                        StatusDetail = $"{streak}/{targetDays} clean days",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = streak >= targetDays;
                    break;
                }

                case ContractEvaluatorType.COASTAL_MARITIME_STREAK:
                {
                    int targetDays = spec.GetParamInt("targetDays", 30);
                    var reqUpgrades = spec.GetParamStringArray("requiredUpgrades");
                    bool allInstalled = reqUpgrades.All(id => installedUpgrades.Contains(id, StringComparer.OrdinalIgnoreCase));
                    int streak = slot.StreakDaysCompleted;
                    if (hasWildlifeFine || hasFalseDispatchFine)
                    {
                        disqualified = true;
                        streak = 0;
                        resetReason = "Wildlife or maritime false-dispatch fine reset streak.";
                    }
                    else if (dayRolledOver && allInstalled)
                    {
                        streak++;
                    }
                    slot = slot with
                    {
                        StreakDaysCompleted = streak,
                        ProgressValue = allInstalled ? streak : 0,
                        TargetValue = targetDays,
                        StatusDetail = allInstalled ? $"{streak}/{targetDays} clean days" : "Requires Marine Exclusion Buoys",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = allInstalled && streak >= targetDays;
                    break;
                }

                case ContractEvaluatorType.POSITIVE_REVENUE_GROWTH:
                {
                    int targetDays = spec.GetParamInt("targetDays", 30);
                    double dayRev = slot.CurrentDayOperatingRevenueUsd + tickRevenueUsd;
                    double dayCost = slot.CurrentDayOperatingCostUsd + tickOperatingCostUsd;
                    double winRev = slot.WindowOperatingRevenueUsd + tickRevenueUsd;
                    double winCost = slot.WindowOperatingCostUsd + tickOperatingCostUsd;
                    double firstSum = slot.FirstHalfRevenueSumUsd;
                    double secondSum = slot.SecondHalfRevenueSumUsd;
                    int firstDays = slot.TrackedHalfDaysFirst;
                    int secondDays = slot.TrackedHalfDaysSecond;
                    int streak = slot.StreakDaysCompleted;

                    if (dayRolledOver)
                    {
                        if (streak < 15)
                        {
                            firstSum += slot.CurrentDayOperatingRevenueUsd;
                            firstDays++;
                        }
                        else
                        {
                            secondSum += slot.CurrentDayOperatingRevenueUsd;
                            secondDays++;
                        }
                        streak++;
                        dayRev = tickRevenueUsd;
                        dayCost = tickOperatingCostUsd;
                    }

                    double netOperating = winRev - winCost;
                    double avg1 = firstDays > 0 ? firstSum / firstDays : 0.0;
                    double avg2 = secondDays > 0 ? secondSum / secondDays : 0.0;
                    slot = slot with
                    {
                        StreakDaysCompleted = streak,
                        ProgressValue = streak,
                        TargetValue = targetDays,
                        CurrentDayOperatingRevenueUsd = dayRev,
                        CurrentDayOperatingCostUsd = dayCost,
                        WindowOperatingRevenueUsd = winRev,
                        WindowOperatingCostUsd = winCost,
                        FirstHalfRevenueSumUsd = firstSum,
                        SecondHalfRevenueSumUsd = secondSum,
                        TrackedHalfDaysFirst = firstDays,
                        TrackedHalfDaysSecond = secondDays,
                        StatusDetail = $"{streak}/{targetDays}d | Net {(netOperating >= 0 ? "+" : "-")}${Math.Abs(netOperating):N0} | D1-15 ${avg1:N0} vs D16-30 ${avg2:N0}",
                        LastEvaluatedDay = currentDay
                    };
                    if (streak >= targetDays)
                    {
                        if (netOperating > 0.0 && avg2 > avg1)
                        {
                            completedNow = true;
                        }
                        else
                        {
                            disqualified = true;
                            resetReason = "30-day window ended without positive growth.";
                            slot = slot with
                            {
                                StreakDaysCompleted = 0,
                                ProgressValue = 0,
                                WindowOperatingRevenueUsd = 0.0,
                                WindowOperatingCostUsd = 0.0,
                                FirstHalfRevenueSumUsd = 0.0,
                                SecondHalfRevenueSumUsd = 0.0,
                                TrackedHalfDaysFirst = 0,
                                TrackedHalfDaysSecond = 0
                            };
                        }
                    }
                    break;
                }

                case ContractEvaluatorType.WORKFORCE_EFFICIENCY_STREAK:
                {
                    int targetDays = spec.GetParamInt("targetDays", 14);
                    double minUtil = spec.GetParamDouble("minUtilizationPct", 35.0);
                    double activeMin = slot.DayAccumulatedActiveCrewMin + (busyPlantCrews * tickMinutes);
                    double capMin = slot.DayAccumulatedCapacityCrewMin + (activePlantCrews * tickMinutes);
                    double dayUtilPct = capMin > 0.0 ? (activeMin / capMin) * 100.0 : 0.0;
                    rollingUtilPct = dayUtilPct;
                    int streak = slot.StreakDaysCompleted;

                    if (hasFatigueIncident || hasResignation)
                    {
                        disqualified = true;
                        streak = 0;
                        activeMin = 0.0;
                        capMin = 0.0;
                        resetReason = "Crew fatigue incident or resignation reset streak.";
                    }
                    else if (dayRolledOver)
                    {
                        if (slot.DayAccumulatedCapacityCrewMin > 0.0 && (slot.DayAccumulatedActiveCrewMin / slot.DayAccumulatedCapacityCrewMin) * 100.0 > minUtil)
                        {
                            streak++;
                        }
                        else
                        {
                            disqualified = true;
                            streak = 0;
                            resetReason = $"Daily crew utilization fell to {(slot.DayAccumulatedCapacityCrewMin > 0.0 ? (slot.DayAccumulatedActiveCrewMin / slot.DayAccumulatedCapacityCrewMin) * 100.0 : 0.0):F1}%.";
                        }
                        activeMin = busyPlantCrews * tickMinutes;
                        capMin = activePlantCrews * tickMinutes;
                    }

                    slot = slot with
                    {
                        StreakDaysCompleted = streak,
                        ProgressValue = streak,
                        TargetValue = targetDays,
                        DayAccumulatedActiveCrewMin = activeMin,
                        DayAccumulatedCapacityCrewMin = capMin,
                        StatusDetail = $"{streak}/{targetDays}d | Today {dayUtilPct:F1}% util",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = streak >= targetDays;
                    break;
                }

                case ContractEvaluatorType.CAPITAL_INFRASTRUCTURE_COUNT:
                {
                    var tierSpec = spec.ResolveTier(slot.TargetTier);
                    double targetProjects = tierSpec?.TargetValue ?? 1.0;
                    double cumProjects = slot.CumulativeCapitalProjects + capitalProjectsCompletedThisTick;
                    slot = slot with
                    {
                        CumulativeCapitalProjects = cumProjects,
                        ProgressValue = cumProjects,
                        TargetValue = targetProjects,
                        StatusDetail = $"{cumProjects:F0}/{targetProjects:F0} major projects",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = cumProjects >= targetProjects;
                    break;
                }

                case ContractEvaluatorType.BESS_ARBITRAGE_PROFIT:
                {
                    var tierSpec = spec.ResolveTier(slot.TargetTier);
                    double targetUsd = tierSpec?.TargetValue ?? 10000.0;
                    double cumProfit = slot.CumulativeArbitrageNetUsd + arbitrageNetProfitUsd;
                    slot = slot with
                    {
                        CumulativeArbitrageNetUsd = cumProfit,
                        ProgressValue = Math.Round(Math.Max(0.0, cumProfit), 2),
                        TargetValue = targetUsd,
                        StatusDetail = $"${cumProfit:N0} / ${targetUsd:N0} net profit",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = cumProfit >= targetUsd;
                    break;
                }

                case ContractEvaluatorType.ZERO_UNPLANNED_DOWNTIME_STREAK:
                {
                    int targetDays = spec.GetParamInt("targetDays", 14);
                    int minUnits = Math.Max(1, spec.MinCommissionedTurbines);
                    double faultDelta = Math.Max(0.0, cumulativeFaultLostMwh - slot.DayStartFaultLostMwh);
                    int streak = slot.StreakDaysCompleted;
                    if (faultDelta > 0.001 && turbines.Count >= minUnits)
                    {
                        disqualified = true;
                        streak = 0;
                        resetReason = $"Unplanned fault derate ({faultDelta:F2} MWh) reset streak.";
                        slot = slot with { DayStartFaultLostMwh = cumulativeFaultLostMwh };
                    }
                    else if (dayRolledOver && turbines.Count >= minUnits)
                    {
                        streak++;
                        slot = slot with { DayStartFaultLostMwh = cumulativeFaultLostMwh };
                    }
                    slot = slot with
                    {
                        StreakDaysCompleted = streak,
                        ProgressValue = streak,
                        TargetValue = targetDays,
                        StatusDetail = $"{streak}/{targetDays}d | 0.0 MWh unplanned loss",
                        LastEvaluatedDay = currentDay
                    };
                    completedNow = turbines.Count >= minUnits && streak >= targetDays;
                    break;
                }
            }

            if (disqualified && !string.IsNullOrWhiteSpace(resetReason))
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"cont-rst-{spec.ContractId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "ADM-001",
                    EventType: EventTypes.ContractStreakReset,
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CONT-201",
                    Summary: $"{spec.Title}: {resetReason}"));
            }

            if (completedNow)
            {
                double basePayout = spec.ResolveBasePayoutUsd(slot.TargetTier);
                double bonusPayout = spec.Track == ContractTrack.GOVERNMENT_GRANT && hasGrantsManager
                    ? Math.Round(basePayout * (grantsBonusMult - 1.0), 2)
                    : 0.0;
                double totalPayout = Math.Round(basePayout + bonusPayout, 2);
                tickAwardUsd = Math.Round(tickAwardUsd + totalPayout, 2);

                int completedTier = slot.TargetTier;
                completedTiers[spec.ContractId] = Math.Max(completedTiers.GetValueOrDefault(spec.ContractId, 0), completedTier);

                bool isMaxTier = spec.Tiers is not { Count: > 0 } || completedTier >= spec.Tiers.Count;
                if (spec.RepeatMode == ContractRepeatMode.ONE_TIME || (spec.RepeatMode == ContractRepeatMode.TIERED && isMaxTier && !spec.RepeatableAfterMaxTier))
                {
                    if (!completedIds.Contains(spec.ContractId, StringComparer.OrdinalIgnoreCase))
                    {
                        completedIds.Add(spec.ContractId);
                    }
                }
                else if (spec.CooldownDays > 0 && (spec.RepeatMode == ContractRepeatMode.REPEATABLE || isMaxTier))
                {
                    cooldowns[spec.ContractId] = currentDay + spec.CooldownDays;
                }

                history.Insert(0, new CompletedContractRecord(
                    ContractId: spec.ContractId,
                    Title: spec.Title,
                    Track: spec.Track,
                    CompletedTier: completedTier,
                    CompletedDay: currentDay,
                    CompletedTick: input.Tick,
                    BasePayoutUsd: basePayout,
                    BonusPayoutUsd: bonusPayout,
                    TotalPayoutUsd: totalPayout));
                if (history.Count > ContractsState.MaxCompletedHistory)
                {
                    history.RemoveAt(history.Count - 1);
                }

                string payoutSummary = bonusPayout > 0.01
                    ? $"Base ${basePayout:N0} + Grants Manager ${bonusPayout:N0} = ${totalPayout:N0}"
                    : $"${totalPayout:N0}";
                emitted.Add(new EventEnvelope(
                    EventId: $"cont-done-{spec.ContractId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "ADM-001",
                    EventType: EventTypes.ContractCompleted,
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CONT-101",
                    Summary: $"{spec.Title} completed. Payout credited: {payoutSummary}.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["contractId"] = spec.ContractId,
                        ["payoutUsd"] = totalPayout.ToString(CultureInfo.InvariantCulture)
                    }));

                activeSlots.RemoveAt(sIdx);
            }
            else
            {
                activeSlots[sIdx] = slot;
            }
        }

        _ = prevDay;
        var nextState = new ContractsState(
            ActiveSlots: activeSlots,
            CompletedContractIds: completedIds,
            CompletedTierByContractId: completedTiers,
            CooldownUntilDayByContractId: cooldowns,
            CompletedHistory: history,
            FleetPeakAcousticDba: Math.Round(fleetPeakDba, 1),
            FleetPeakAcousticUnitId: fleetPeakUnitId,
            AnyAcousticSensorOffline: anyAcousticSensorOffline,
            RollingCrewUtilizationPct: Math.Round(rollingUtilPct, 1));
        return (nextState, tickAwardUsd);
    }

    private static void HandleAcceptContractCommand(
        CommandEnvelope cmd,
        long tick,
        int currentDay,
        SiteAccessMode accessMode,
        bool residentialNoisePermitEnabled,
        bool batActivityEnabled,
        double cumulativeFaultLostMwh,
        List<ActiveContractSlotState> activeSlots,
        List<string> completedIds,
        Dictionary<string, int> completedTiers,
        Dictionary<string, int> cooldowns,
        List<EventEnvelope> emitted)
    {
        string? contractId = CommandPayloadKeys.ReadFirst(cmd.Payload, "contractId") ?? cmd.TargetEntityId;
        var spec = ContractCatalog.Find(contractId);
        if (spec is null) return;
        if (!spec.IsApplicableToSite(accessMode, residentialNoisePermitEnabled, batActivityEnabled)) return;
        if (activeSlots.Count >= ContractsState.MaxConcurrentSlots) return;
        if (activeSlots.Any(s => string.Equals(s.ContractId, spec.ContractId, StringComparison.OrdinalIgnoreCase))) return;
        if (completedIds.Contains(spec.ContractId, StringComparer.OrdinalIgnoreCase)) return;
        if (cooldowns.TryGetValue(spec.ContractId, out int readyDay) && currentDay < readyDay) return;

        int nextTier = 1;
        if (spec.RepeatMode == ContractRepeatMode.TIERED && spec.Tiers is { Count: > 0 })
        {
            int doneTier = completedTiers.GetValueOrDefault(spec.ContractId, 0);
            nextTier = doneTier >= spec.Tiers.Count
                ? (spec.RepeatableAfterMaxTier ? spec.Tiers.Count : spec.Tiers.Count)
                : doneTier + 1;
        }

        double initialTarget = spec.ResolveTier(nextTier)?.TargetValue
            ?? (spec.EvaluatorType == ContractEvaluatorType.STORM_READINESS_HOURS
                ? spec.GetParamDouble("targetHours", 6.0)
                : spec.GetParamInt("targetDays", 1));

        activeSlots.Add(new ActiveContractSlotState(
            ContractId: spec.ContractId,
            TargetTier: nextTier,
            EnrolledDay: currentDay,
            EnrolledTick: tick,
            Status: ContractSlotStatus.ACTIVE,
            ProgressValue: 0.0,
            TargetValue: initialTarget,
            DayStartFaultLostMwh: cumulativeFaultLostMwh,
            LastEvaluatedDay: currentDay));

        emitted.Add(new EventEnvelope(
            EventId: $"cont-acc-{spec.ContractId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "ADM-001",
            EventType: EventTypes.ContractEnrolled,
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CONT-102",
            Summary: $"Enrolled in contract: {spec.Title} ({activeSlots.Count}/{ContractsState.MaxConcurrentSlots} slots).",
            Metadata: new Dictionary<string, string> { ["contractId"] = spec.ContractId }));
    }

    private static void HandleAbandonContractCommand(
        CommandEnvelope cmd,
        long tick,
        int currentDay,
        List<ActiveContractSlotState> activeSlots,
        Dictionary<string, int> cooldowns,
        List<EventEnvelope> emitted)
    {
        string? contractId = CommandPayloadKeys.ReadFirst(cmd.Payload, "contractId") ?? cmd.TargetEntityId;
        if (string.IsNullOrWhiteSpace(contractId)) return;
        int idx = activeSlots.FindIndex(s => string.Equals(s.ContractId, contractId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var removed = activeSlots[idx];
        activeSlots.RemoveAt(idx);
        cooldowns[removed.ContractId] = currentDay + ContractsState.AbandonCooldownDays;
        string title = ContractCatalog.Find(removed.ContractId)?.Title ?? removed.ContractId;

        emitted.Add(new EventEnvelope(
            EventId: $"cont-abn-{removed.ContractId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "ADM-001",
            EventType: EventTypes.ContractAbandoned,
            Severity: AlarmSeverity.ADVISORY,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CONT-201",
            Summary: $"Abandoned contract: {title}. Progress forfeited; 7-day re-enrollment cooldown active.",
            Metadata: new Dictionary<string, string> { ["contractId"] = removed.ContractId }));
    }
}
