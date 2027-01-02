using System.Text.Json.Nodes;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Persistence;

/// <summary>
/// Versioned normalizer for WindPark save slots (0.4.0 clean break under Map/Event/Wrench taxonomy, BL-046).
/// </summary>
public static class SaveGameMigrator
{
    public const string CurrentSchemaVersion = "0.9.0";

    public static SaveGameDocument MigrateToCurrent(SaveGameDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.State is null
            || document.State.WeatherSite is null
            || document.State.TurbineFleet?.Turbines is null
            || document.State.PlantBessGrid is null
            || document.State.WorkEmergency is null
            || document.State.ChaosInternal is null)
        {
            throw new InvalidDataException("Save file is missing required simulation world state slices.");
        }

        var wx = document.State.WeatherSite;
        var normalizedWeather = wx.SeasonStartDayOfYear is >= 1 and <= 365
            ? wx
            : wx with { SeasonStartDayOfYear = SeasonalClimateMath.DefaultSeasonStartDayOfYear };
        // BL-181: Backfill per-map environmental compliance flags safely on legacy 0.8.0 saves.
        if (normalizedWeather.ShadowFlickerEnabled is null
            || normalizedWeather.ResidentialNoisePermitEnabled is null
            || normalizedWeather.WildlifeCurtailmentSiteEnabled is null
            || normalizedWeather.BatActivityEnabled is null)
        {
            bool isOnshore = normalizedWeather.SiteAccessMode == SiteAccessMode.ONSHORE;
            string mapKey = (normalizedWeather.MapId ?? document.MapId ?? string.Empty).Trim().ToLowerInvariant();
            bool exemptResidential = !isOnshore || mapKey is "nevada-mojave-desert" or "utah-redrock-canyon";
            var batDefault = isOnshore
                ? (mapKey switch
                {
                    "michigan-upper-peninsula" => new WindPark.Contracts.Presets.BatActivityProfile(true, 121, 288, 196, 283, 4.5, 1.15),
                    "colorado-front-range" => new WindPark.Contracts.Presets.BatActivityProfile(true, 105, 293, 196, 283, 4.5, 0.95),
                    "nebraska-great-plains" => new WindPark.Contracts.Presets.BatActivityProfile(true, 105, 293, 196, 283, 4.5, 1.00),
                    "utah-redrock-canyon" => new WindPark.Contracts.Presets.BatActivityProfile(true, 91, 304, 196, 288, 4.5, 0.85),
                    "nevada-mojave-desert" => new WindPark.Contracts.Presets.BatActivityProfile(true, 60, 319, 196, 304, 4.5, 0.90),
                    "texas-high-plains" => new WindPark.Contracts.Presets.BatActivityProfile(true, 60, 319, 196, 304, 4.5, 1.05),
                    "california-coastal-basin" => new WindPark.Contracts.Presets.BatActivityProfile(true, 60, 319, 196, 304, 4.5, 1.00),
                    _ => WindPark.Contracts.Presets.BatActivityProfile.Default
                })
                : WindPark.Contracts.Presets.BatActivityProfile.Disabled;
            normalizedWeather = normalizedWeather with
            {
                ShadowFlickerEnabled = normalizedWeather.ShadowFlickerEnabled ?? !exemptResidential,
                ResidentialNoisePermitEnabled = normalizedWeather.ResidentialNoisePermitEnabled ?? !exemptResidential,
                WildlifeCurtailmentSiteEnabled = normalizedWeather.WildlifeCurtailmentSiteEnabled ?? true,
                BatActivityEnabled = normalizedWeather.BatActivityEnabled ?? batDefault.Enabled,
                BatSeasonActiveStartDay = normalizedWeather.BatSeasonActiveStartDay ?? batDefault.ActiveStartDay,
                BatSeasonActiveEndDay = normalizedWeather.BatSeasonActiveEndDay ?? batDefault.ActiveEndDay,
                BatSeasonPeakStartDay = normalizedWeather.BatSeasonPeakStartDay ?? batDefault.PeakStartDay,
                BatSeasonPeakEndDay = normalizedWeather.BatSeasonPeakEndDay ?? batDefault.PeakEndDay,
                BatMinTempC = normalizedWeather.BatMinTempC ?? batDefault.MinTempC,
                BatPeakIntensityScale = normalizedWeather.BatPeakIntensityScale ?? batDefault.PeakIntensityScale
            };
        }
        if (normalizedWeather.TurbineWindSamples is not null)
        {
            var caseInsensitiveWind = new Dictionary<string, TurbineWindSample>(normalizedWeather.TurbineWindSamples.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in normalizedWeather.TurbineWindSamples)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                {
                    caseInsensitiveWind[kv.Key] = kv.Value;
                }
            }
            normalizedWeather = normalizedWeather with { TurbineWindSamples = caseInsensitiveWind };
        }
        if (normalizedWeather.SiteSecurity?.ZoneStatuses is not null)
        {
            var caseInsensitiveZones = new Dictionary<string, SecuritySensorStatus>(normalizedWeather.SiteSecurity.ZoneStatuses.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in normalizedWeather.SiteSecurity.ZoneStatuses)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                {
                    caseInsensitiveZones[kv.Key] = kv.Value;
                }
            }
            normalizedWeather = normalizedWeather with
            {
                SiteSecurity = normalizedWeather.SiteSecurity with { ZoneStatuses = caseInsensitiveZones }
            };
        }
        if (normalizedWeather.ControllerStates is { Count: > 0 })
        {
            var normWxCtrls = OtControllerPolicy.NormalizeLegacyStates(normalizedWeather.ControllerStates, out bool wxCtrlChanged);
            if (wxCtrlChanged)
            {
                normalizedWeather = normalizedWeather with { ControllerStates = normWxCtrls };
            }
        }

        var fleet = document.State.TurbineFleet;
        int currentMigrationDay = Math.Max(1, normalizedWeather.DayNumber);
        bool fleetChanged = false;
        var normalizedTurbines = new List<TurbineUnitState>(fleet.Turbines.Count);
        foreach (var t in fleet.Turbines)
        {
            var updatedT = t;
            string? sanitizedName = TurbineUnitState.SanitizeCustomName(t.CustomName);
            if (!string.Equals(t.CustomName, sanitizedName, StringComparison.Ordinal))
            {
                updatedT = updatedT with { CustomName = sanitizedName };
                fleetChanged = true;
            }

            if (updatedT.Telemetry is not null)
            {
                double clampedDepth = Math.Clamp(updatedT.Telemetry.YawBrakePadDepthMm, 0.0, TurbineSensorDescriptors.YawBrakePadNominalDepthMm);
                int clampedSvcDay = Math.Max(1, updatedT.Telemetry.YawBrakeLastServicedDay);
                double normHubAz = ((updatedT.Telemetry.RotorHubAzimuthDeg % 360.0) + 360.0) % 360.0;
                if (Math.Abs(clampedDepth - updatedT.Telemetry.YawBrakePadDepthMm) > 0.0001
                    || clampedSvcDay != updatedT.Telemetry.YawBrakeLastServicedDay
                    || Math.Abs(normHubAz - updatedT.Telemetry.RotorHubAzimuthDeg) > 0.0001)
                {
                    updatedT = updatedT with
                    {
                        Telemetry = updatedT.Telemetry with
                        {
                            YawBrakePadDepthMm = clampedDepth,
                            YawBrakeLastServicedDay = clampedSvcDay,
                            RotorHubAzimuthDeg = Math.Round(normHubAz, 2)
                        }
                    };
                    fleetChanged = true;
                }
            }

            if (updatedT.TransitionPhase != TurbineTransitionPhase.ROTOR_INDEXING && updatedT.TargetRotorHubAzimuthDeg.HasValue)
            {
                updatedT = updatedT with { TargetRotorHubAzimuthDeg = null };
                fleetChanged = true;
            }

            if (updatedT.ControllerStates is { Count: > 0 })
            {
                var normCtrls = OtControllerPolicy.NormalizeLegacyStates(updatedT.ControllerStates, out bool ctrlChanged);
                if (ctrlChanged)
                {
                    updatedT = updatedT with { ControllerStates = normCtrls };
                    fleetChanged = true;
                }
            }

            // BL-111 Step 2A: Backfill ONLY missing universal YAW-BRK-DEP / YAW-MOT-TMP records on legacy saves
            // (never calling EnsureAllTurbineSensors(..., capabilities: null), which would inject ghost optional sensors).
            if (updatedT.Sensors is { Count: > 0 })
            {
                string brkDepId = $"{updatedT.TurbineId}-YAW-BRK-DEP";
                string motTmpId = $"{updatedT.TurbineId}-YAW-MOT-TMP";
                bool hasBrkDep = updatedT.Sensors.Any(s => string.Equals(s.SensorId, brkDepId, StringComparison.OrdinalIgnoreCase));
                bool hasMotTmp = updatedT.Sensors.Any(s => string.Equals(s.SensorId, motTmpId, StringComparison.OrdinalIgnoreCase));
                if (!hasBrkDep || !hasMotTmp)
                {
                    var defaults = TurbineSensorDescriptors.CreateDefaultHealthRecords(updatedT.TurbineId, updatedT.Archetype, currentMigrationDay);
                    var nextSensors = updatedT.Sensors.ToList();
                    foreach (var d in defaults)
                    {
                        if ((!hasBrkDep && string.Equals(d.SensorId, brkDepId, StringComparison.OrdinalIgnoreCase))
                            || (!hasMotTmp && string.Equals(d.SensorId, motTmpId, StringComparison.OrdinalIgnoreCase)))
                        {
                            nextSensors.Add(d);
                        }
                    }

                    if (nextSensors.Count != updatedT.Sensors.Count)
                    {
                        updatedT = updatedT with { Sensors = nextSensors };
                        fleetChanged = true;
                    }
                }
            }

            normalizedTurbines.Add(updatedT);
        }

        var nextState = document.State;
        if (!ReferenceEquals(normalizedWeather, wx))
        {
            nextState = nextState with { WeatherSite = normalizedWeather };
        }
        if (fleetChanged)
        {
            nextState = nextState with { TurbineFleet = fleet with { Turbines = normalizedTurbines } };
        }
        // BL-056: Prevent migrated saves past Day 1 from retroactively firing a map's Day-1 opening trigger.
        if (normalizedWeather.DayNumber > 1 && !nextState.ChaosInternal.DayOneTriggerFired)
        {
            nextState = nextState with
            {
                ChaosInternal = nextState.ChaosInternal with { DayOneTriggerFired = true }
            };
        }

        // BL-067: Normalize legacy PlantPosture states (STORM_HIGH_WIND_SAFE_MODE, CURTAILMENT_GRID_HOLD, or
        // orphaned EMERGENCY_PLANT_TRIP without an active BL-076 Plant Emergency Shutdown) so older saves
        // cannot be trapped after the top-bar Global Posture dropdown is removed.
        var plant = nextState.PlantBessGrid;
        bool legacyPostureNeedsReset = plant.PlantPosture is PlantPosture.STORM_HIGH_WIND_SAFE_MODE or PlantPosture.CURTAILMENT_GRID_HOLD
            || (plant.PlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP && !plant.PlantEmergencyActive)
            || plant.TargetPlantPosture is PlantPosture.STORM_HIGH_WIND_SAFE_MODE or PlantPosture.CURTAILMENT_GRID_HOLD
            || (plant.TargetPlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP && !plant.PlantEmergencyActive);
        if (legacyPostureNeedsReset)
        {
            nextState = nextState with
            {
                PlantBessGrid = plant with
                {
                    PlantPosture = plant.PlantEmergencyActive ? PlantPosture.EMERGENCY_PLANT_TRIP : PlantPosture.NORMAL_AUTO_DISPATCH,
                    TargetPlantPosture = null,
                    PostureTransitionTicksRemaining = 0
                }
            };
        }

        // BL-081: Migrate active BL-076 emergency saves that predate PlantEmergencyPhase into STEP_8_AWAITING_SAFETY_INSPECTION.
        var migratedPlant = nextState.PlantBessGrid;
        if (migratedPlant.ControllerStates is { Count: > 0 })
        {
            var normPlantCtrls = OtControllerPolicy.NormalizeLegacyStates(migratedPlant.ControllerStates, out bool plantCtrlChanged);
            if (plantCtrlChanged)
            {
                migratedPlant = migratedPlant with { ControllerStates = normPlantCtrls };
                nextState = nextState with { PlantBessGrid = migratedPlant };
            }
        }
        if (migratedPlant.ContractsState is null)
        {
            migratedPlant = migratedPlant with { ContractsState = ContractsState.Empty };
            nextState = nextState with { PlantBessGrid = migratedPlant };
        }
        // BL-177: Infer declarative BESS model specs on legacy 0.8.0 racks when missing or defaulted without matching capacity.
        if (migratedPlant.BessSubstationTelemetry?.BessRacks is { Count: > 0 } legacyRacks)
        {
            bool racksChanged = false;
            var normalizedRacks = new List<BessRackTelemetry>(legacyRacks.Count);
            foreach (var r in legacyRacks)
            {
                bool needsInference = string.IsNullOrWhiteSpace(r.ModelId)
                    || (string.Equals(r.ModelId, WindPark.Contracts.Presets.BessModelPreset.Standard4MwhId, StringComparison.OrdinalIgnoreCase)
                        && (r.NominalCapacityKwh <= 1500.0 || r.NominalCapacityKwh >= 6000.0))
                    || r.RoundTripEfficiencyRatio < 0.70
                    || r.CycleWearMultiplier < 0.50;
                if (needsInference)
                {
                    var inferred = WindPark.Contracts.Presets.BessModelPreset.InferLegacySpecs(r.NominalCapacityKwh);
                    normalizedRacks.Add(r with
                    {
                        ModelId = inferred.ModelId,
                        RoundTripEfficiencyRatio = inferred.Rte,
                        CycleWearMultiplier = inferred.CycleWear
                    });
                    racksChanged = true;
                }
                else
                {
                    normalizedRacks.Add(r);
                }
            }
            if (racksChanged)
            {
                migratedPlant = migratedPlant with
                {
                    BessSubstationTelemetry = migratedPlant.BessSubstationTelemetry with { BessRacks = normalizedRacks }
                };
                nextState = nextState with { PlantBessGrid = migratedPlant };
            }
        }
        if (migratedPlant.PlantEmergencyActive && migratedPlant.PlantEmergencyPhase == PlantEmergencyPhase.NONE)
        {
            nextState = nextState with
            {
                PlantBessGrid = migratedPlant with
                {
                    PlantEmergencyPhase = migratedPlant.PlantSafetyInspectionPassed
                        ? PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                        : PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                    PlantEmergencyHoldMinutesRemaining = 0
                }
            };
        }

        // BL-087: Backfill locked canonical UnitCode prefixes and sanitize Plant Crew custom names on legacy saves.
        var work = nextState.WorkEmergency;
        if (work.CrewRoster is { Count: > 0 })
        {
            bool rosterChanged = false;
            var usedPlantCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var normalizedRoster = new List<CrewUnitState>(work.CrewRoster.Count);
            foreach (var c in work.CrewRoster)
            {
                string resolvedCode = c.EffectiveUnitCode;
                if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
                {
                    if (!usedPlantCodes.Add(resolvedCode))
                    {
                        int nextNum = 2;
                        while (!usedPlantCodes.Add($"PLT-{nextNum:D2}")) nextNum++;
                        resolvedCode = $"PLT-{nextNum:D2}";
                    }
                }

                string? sanitizedCrewName = c.CanRename ? CrewUnitState.SanitizeCustomName(c.CustomName) : null;
                double resolvedPayroll = c.HourlyPayrollUsd;
                if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
                {
                    if (c.HourlyPayrollUsd <= 0.0)
                    {
                        resolvedPayroll = CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(c.ExperienceTier, 1.0);
                    }
                    else
                    {
                        double legacyBase = CrewExperiencePolicy.GetLegacyBaseHourlyPayrollUsd(c.ExperienceTier);
                        if (c.HourlyPayrollUsd >= legacyBase * 0.90)
                        {
                            double inferredMult = Math.Clamp(c.HourlyPayrollUsd / legacyBase, 0.5, 3.0);
                            resolvedPayroll = CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(c.ExperienceTier, inferredMult);
                        }
                    }
                }
                var crewXp = nextState.SafeDomainInternal.SafeWorkEmergency.GetCrewExperience(c.CrewId);
                var resolvedReadiness = c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                    ? CrewExperiencePolicy.ComputeReadinessStage(c.ExperienceTier, crewXp.ExperienceXp)
                    : c.ReadinessStage;
                if (!string.Equals(c.UnitCode, resolvedCode, StringComparison.Ordinal)
                    || !string.Equals(c.CustomName, sanitizedCrewName, StringComparison.Ordinal)
                    || Math.Abs(c.HourlyPayrollUsd - resolvedPayroll) > 0.001
                    || c.ReadinessStage != resolvedReadiness)
                {
                    rosterChanged = true;
                    normalizedRoster.Add(c with
                    {
                        UnitCode = resolvedCode,
                        CustomName = sanitizedCrewName,
                        HourlyPayrollUsd = resolvedPayroll,
                        ReadinessStage = resolvedReadiness
                    });
                }
                else
                {
                    normalizedRoster.Add(c);
                }
            }

            // BL-110: Backfill global EXT-04 Wind Technician Contractor on legacy saves.
            if (!normalizedRoster.Any(static c => CrewExperiencePolicy.IsContractWindTech(c.CrewId)))
            {
                rosterChanged = true;
                normalizedRoster.Add(new CrewUnitState(
                    CrewId: CrewExperiencePolicy.ContractWindTechCrewId,
                    DisplayName: "Wind Technician Contractor (Tier III)",
                    ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                    EmergencyAgency: EmergencyAgencyType.NONE,
                    EmergencyRole: EmergencyUnitRole.NONE,
                    HomeStation: "Regional Wind O&M Services Depot (36 km)",
                    BaseEtaMin: 35,
                    IsRemoteMutualAid: false,
                    WeatherWindLimitMps: 24.0,
                    Status: CrewOperationalStatus.NOMINAL,
                    FatiguePct: 100.0,
                    CooldownTicksRemaining: 0,
                    UnitCode: CrewExperiencePolicy.ContractWindTechUnitCode,
                    ExperienceTier: CrewExperienceTier.WIND_TECH_3,
                    ReadinessStage: CrewExperiencePolicy.ComputeReadinessStage(CrewExperienceTier.WIND_TECH_3, 0.0),
                    HourlyPayrollUsd: 0.0));
            }

            // BL-180: Backfill licensed EXT-05 Security Services Contractor on legacy saves.
            if (!normalizedRoster.Any(static c => CrewExperiencePolicy.IsSecurityContractor(c.CrewId)))
            {
                rosterChanged = true;
                normalizedRoster.Add(new CrewUnitState(
                    CrewId: CrewExperiencePolicy.SecurityContractorCrewId,
                    DisplayName: "Licensed Site Security Contractor",
                    ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                    EmergencyAgency: EmergencyAgencyType.NONE,
                    EmergencyRole: EmergencyUnitRole.NONE,
                    HomeStation: "Regional Licensed Security Operations Center (24 km)",
                    BaseEtaMin: 25,
                    IsRemoteMutualAid: false,
                    WeatherWindLimitMps: 25.0,
                    Status: CrewOperationalStatus.NOMINAL,
                    FatiguePct: 100.0,
                    CooldownTicksRemaining: 0,
                    UnitCode: CrewExperiencePolicy.SecurityContractorUnitCode,
                    ExperienceTier: CrewExperienceTier.WIND_TECH_2,
                    ReadinessStage: CrewExperiencePolicy.ComputeReadinessStage(CrewExperienceTier.WIND_TECH_2, 0.0),
                    HourlyPayrollUsd: 0.0));
            }

            if (rosterChanged)
            {
                nextState = nextState with { WorkEmergency = work with { CrewRoster = normalizedRoster } };
            }
        }

        if (nextState.WorkEmergency.OpenPositionPostings is null)
        {
            nextState = nextState with
            {
                WorkEmergency = nextState.WorkEmergency with { OpenPositionPostings = Array.Empty<OpenPositionPosting>() }
            };
        }

        if (nextState.SafeDomainInternal.SafeWorkEmergency.CrewExperience is null)
        {
            nextState = nextState with
            {
                DomainInternal = nextState.SafeDomainInternal with
                {
                    WorkEmergency = nextState.SafeDomainInternal.SafeWorkEmergency with
                    {
                        CrewExperience = new Dictionary<string, CrewExperienceInternalState>(StringComparer.OrdinalIgnoreCase)
                    }
                }
            };
        }

        // BL-100: Normalize InstalledPlantUpgrades (deduplicate) and ensure ActivePlantUpgrades is never null.
        if (nextState.PlantBessGrid.InstalledPlantUpgrades is not null)
        {
            var distinctUpgrades = nextState.PlantBessGrid.InstalledPlantUpgrades
                .Where(static id => !string.IsNullOrWhiteSpace(id))
                .Select(static id => id.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (distinctUpgrades.Count != nextState.PlantBessGrid.InstalledPlantUpgrades.Count)
            {
                nextState = nextState with
                {
                    PlantBessGrid = nextState.PlantBessGrid with { InstalledPlantUpgrades = distinctUpgrades }
                };
            }
        }
        else
        {
            nextState = nextState with
            {
                PlantBessGrid = nextState.PlantBessGrid with { InstalledPlantUpgrades = Array.Empty<string>() }
            };
        }

        if (nextState.WorkEmergency.ActivePlantUpgrades is null)
        {
            nextState = nextState with
            {
                WorkEmergency = nextState.WorkEmergency with { ActivePlantUpgrades = Array.Empty<PlantUpgradeProjectRecord>() }
            };
        }

        // Normalize expanded BESS EMS Arbitrage & Thermal Management rules on legacy saves.
        var emsPlant = nextState.PlantBessGrid;
        var rawEms = emsPlant.SafeEmsRules;
        bool isLegacyZeroEms = rawEms.MaxAutoSocPct <= 0.0
            || rawEms.MaxChargePowerPct <= 0.0
            || rawEms.MaxDischargePowerPct <= 0.0
            || rawEms.ThermalAutoPauseTempC <= 0.0;
        double normFloorSoc = Math.Clamp(rawEms.ReserveSocFloorPct, 10.0, 90.0);
        double normMaxSoc = rawEms.MaxAutoSocPct <= 0.0
            ? Math.Max(90.0, Math.Min(100.0, normFloorSoc + 5.0))
            : Math.Clamp(rawEms.MaxAutoSocPct, Math.Min(100.0, normFloorSoc + 5.0), 100.0);
        double normMaxChgPct = rawEms.MaxChargePowerPct <= 0.0 ? 100.0 : Math.Clamp(rawEms.MaxChargePowerPct, 25.0, 100.0);
        double normMaxDisPct = rawEms.MaxDischargePowerPct <= 0.0 ? 100.0 : Math.Clamp(rawEms.MaxDischargePowerPct, 25.0, 100.0);
        double normPauseC = rawEms.ThermalAutoPauseTempC <= 0.0 ? 40.0 : Math.Clamp(rawEms.ThermalAutoPauseTempC, 28.0, 50.0);
        bool normTmEnabled = isLegacyZeroEms ? true : rawEms.ThermalManagementEnabled;
        var normLoopMode = isLegacyZeroEms ? BessThermalLoopMode.AUTO_RUN : rawEms.ThermalLoopMode;
        double normRte = emsPlant.BessRoundTripEfficiencyRatio <= 0.0 ? 0.90 : Math.Clamp(emsPlant.BessRoundTripEfficiencyRatio, 0.85, 0.92);
        var normalizedEms = rawEms with
        {
            ReserveSocFloorPct = normFloorSoc,
            MaxAutoSocPct = normMaxSoc,
            ThermalManagementEnabled = normTmEnabled,
            MaxChargePowerPct = normMaxChgPct,
            MaxDischargePowerPct = normMaxDisPct,
            ThermalAutoPauseTempC = normPauseC,
            ThermalLoopMode = normLoopMode
        };
        if (normalizedEms != emsPlant.EmsArbitrageRules || Math.Abs(normRte - emsPlant.BessRoundTripEfficiencyRatio) > 1e-6)
        {
            nextState = nextState with
            {
                PlantBessGrid = emsPlant with
                {
                    EmsArbitrageRules = normalizedEms,
                    BessRoundTripEfficiencyRatio = normRte
                }
            };
        }

        // BL-104 & BL-116: Normalize cumulative backup diesel lifespan & starting battery voltage on legacy saves cleanly.
        var dieselPlant = nextState.PlantBessGrid;
        double rawDieselLifespan = nextState.DomainInternal?.PlantBessGrid?.DieselLifespanPct ?? 100.0;
        double normalizedLifespan = rawDieselLifespan <= 0.0
            && dieselPlant.DieselTotalRuntimeHours <= 0.0
            && !dieselPlant.DieselFailedToStartLocked
            ? 100.0
            : Math.Clamp(rawDieselLifespan, 0.0, 100.0);
        double normalizedBattV = dieselPlant.DieselStarterBatteryVoltageV <= 0.0
            ? DispatchPricingPolicy.DieselStarterBatteryNominalV
            : Math.Clamp(dieselPlant.DieselStarterBatteryVoltageV, 0.0, 32.0);
        if (Math.Abs(normalizedBattV - dieselPlant.DieselStarterBatteryVoltageV) > 1e-6)
        {
            nextState = nextState with
            {
                PlantBessGrid = dieselPlant with
                {
                    DieselStarterBatteryVoltageV = normalizedBattV
                }
            };
        }

        // BL-135 Phase 2: Normalize compile-time firewalled DomainInternalState (0.4.0 JSON saves are pre-lifted by PreMigrateRawJsonNode).
        var existingDom = nextState.DomainInternal;
        var existingWxInt = existingDom?.Weather;
        var normalizedWxInternal = existingWxInt is not null
            ? existingWxInt with
            {
                InternalWeatherQueue = existingWxInt.InternalWeatherQueue ?? Array.Empty<ScheduledWeatherQueueEntry>(),
                EventTicksRemaining = Math.Max(0, existingWxInt.EventTicksRemaining),
                CooldownTicksRemaining = Math.Max(0, existingWxInt.CooldownTicksRemaining),
                DiurnalAmplitudeScale = existingWxInt.DiurnalAmplitudeScale <= 0.0 ? 1.0 : existingWxInt.DiurnalAmplitudeScale,
                WindDynamics = existingWxInt.WindDynamics ?? WindDynamicsInternalState.Default
            }
            : WeatherInternalState.Default;

        double rawDieselHealth = existingDom?.PlantBessGrid?.DieselHealthPct ?? 100.0;
        double rawDemandNoise = existingDom?.PlantBessGrid?.DemandNoiseOffsetRatio ?? 0.0;
        var normalizedPlantInternal = new PlantBessGridInternalState(
            DieselHealthPct: Math.Clamp(rawDieselHealth, 0.0, 100.0),
            DieselLifespanPct: normalizedLifespan,
            DemandNoiseOffsetRatio: Math.Clamp(rawDemandNoise, -0.05, 0.05));

        var normalizedTurbineInternal = new Dictionary<string, TurbineInternalState>(
            nextState.TurbineFleet.Turbines.Count,
            StringComparer.OrdinalIgnoreCase);
        if (existingDom?.Turbines is not null)
        {
            foreach (var kv in existingDom.Turbines)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value is null)
                {
                    continue;
                }

                normalizedTurbineInternal[kv.Key.Trim()] = new TurbineInternalState(
                    BearingMicroPittingStage: Math.Clamp(kv.Value.BearingMicroPittingStage, 0.0, 100.0),
                    YawBackupBatteryHealthPct: Math.Clamp(kv.Value.YawBackupBatteryHealthPct, 0.0, 100.0),
                    SubsurfaceDelaminationLatent: kv.Value.SubsurfaceDelaminationLatent,
                    PitchSealSeepageRate: Math.Clamp(kv.Value.PitchSealSeepageRate, 0.0, 1.0),
                    LpsReceptorIntegrityPct: Math.Clamp(kv.Value.LpsReceptorIntegrityPct, 0.0, 100.0),
                    YawMotorWearPct: Math.Clamp(kv.Value.YawMotorWearPct, 0.0, 100.0),
                    YawBrakeDragMultiplier: kv.Value.YawBrakeDragMultiplier <= 0.0
                        ? 1.0
                        : Math.Clamp(kv.Value.YawBrakeDragMultiplier, 1.0, 5.0),
                    GearboxPumpWearPct: Math.Clamp(kv.Value.GearboxPumpWearPct, 0.0, 100.0),
                    CoolingFanWearPct: Math.Clamp(kv.Value.CoolingFanWearPct, 0.0, 100.0),
                    ConverterPumpWearPct: Math.Clamp(kv.Value.ConverterPumpWearPct, 0.0, 100.0),
                    ConverterCoolantSeepageRate: Math.Clamp(kv.Value.ConverterCoolantSeepageRate, 0.0, 1.0),
                    CoolerTopFoulingPct: Math.Clamp(kv.Value.CoolerTopFoulingPct, 0.0, 100.0),
                    MainBearingWearPct: Math.Clamp(kv.Value.MainBearingWearPct, 0.0, 100.0),
                    GearboxBearingWearPct: Math.Clamp(kv.Value.GearboxBearingWearPct, 0.0, 100.0),
                    GeneratorBearingWearPct: Math.Clamp(kv.Value.GeneratorBearingWearPct, 0.0, 100.0),
                    PitchBearingWearPct: Math.Clamp(kv.Value.PitchBearingWearPct, 0.0, 100.0),
                    YawBearingWearPct: Math.Clamp(kv.Value.YawBearingWearPct, 0.0, 100.0),
                    BearingTripOverrideCount: Math.Max(0, kv.Value.BearingTripOverrideCount),
                    TrippedBearingAssembly: kv.Value.TrippedBearingAssembly);
            }
        }

        foreach (var t in nextState.TurbineFleet.Turbines)
        {
            if (!normalizedTurbineInternal.ContainsKey(t.TurbineId))
            {
                normalizedTurbineInternal[t.TurbineId] = TurbineInternalState.Default;
            }
        }

        var normalizedCrewBurnout = new Dictionary<string, CrewBurnoutInternalState>(StringComparer.OrdinalIgnoreCase);
        if (existingDom?.WorkEmergency?.CrewBurnout is not null)
        {
            foreach (var kv in existingDom.WorkEmergency.CrewBurnout)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value is null)
                {
                    continue;
                }

                normalizedCrewBurnout[kv.Key.Trim()] = new CrewBurnoutInternalState(
                    BurnoutPct: Math.Clamp(kv.Value.BurnoutPct, 0.0, 100.0),
                    BurnoutWarningEmitted: kv.Value.BurnoutWarningEmitted,
                    LastResignationRollDay: Math.Max(0, kv.Value.LastResignationRollDay));
            }
        }

        var normalizedCrewExperience = new Dictionary<string, CrewExperienceInternalState>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in nextState.SafeDomainInternal.SafeWorkEmergency.SafeCrewExperience)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
            {
                normalizedCrewExperience[kv.Key] = new CrewExperienceInternalState(
                    ExperienceXp: Math.Max(0.0, kv.Value.ExperienceXp),
                    CompletedQualifiedJobs: Math.Max(0, kv.Value.CompletedQualifiedJobs));
            }
        }

        if (nextState.WorkEmergency.CrewRoster is { Count: > 0 } migRoster)
        {
            foreach (var c in migRoster)
            {
                if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid)
                {
                    if (!normalizedCrewBurnout.ContainsKey(c.CrewId))
                    {
                        normalizedCrewBurnout[c.CrewId] = CrewBurnoutInternalState.Default;
                    }
                    if (!normalizedCrewExperience.ContainsKey(c.CrewId))
                    {
                        normalizedCrewExperience[c.CrewId] = CrewExperienceInternalState.Default;
                    }
                }
            }
        }

        nextState = nextState with
        {
            DomainInternal = new DomainInternalState(
                SchemaVersion: CurrentSchemaVersion,
                Tick: nextState.Tick,
                VisibilityClassification: "INTERNAL_ONLY",
                Weather: normalizedWxInternal,
                PlantBessGrid: normalizedPlantInternal,
                Turbines: normalizedTurbineInternal,
                WorkEmergency: new WorkEmergencyInternalState(normalizedCrewBurnout, normalizedCrewExperience))
        };

        // BL-115: Reconcile plant sensor 4-tier linkage (migrating legacy SUB-001 diesel sensors to GEN-001 / GEN-001-RTU-AUX).
        var sensorPlant = nextState.PlantBessGrid;
        if (sensorPlant.SensorHealth is { Count: > 0 })
        {
            var normalizedSensors = SensorCatalog.EnsureAllPlantSensors(
                sensorPlant.SensorHealth,
                Math.Max(1, nextState.WeatherSite.DayNumber),
                sensorPlant.SafeSubstationTelemetry.SafeRacks,
                includePoiDlr: sensorPlant.HasPlantUpgrade("INF_TX_LINE_UPRATE"));
            nextState = nextState with
            {
                PlantBessGrid = sensorPlant with { SensorHealth = normalizedSensors }
            };
        }

        // BL-117: Backfill GEN-001 Backup Diesel Generator tie breaker into ElectricalAssets for legacy saves with a commissioned substation.
        var elecPlant = nextState.PlantBessGrid;
        if (elecPlant.SubstationTier >= 1
            && elecPlant.ElectricalAssets is { Count: > 0 }
            && !elecPlant.ElectricalAssets.Any(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)))
        {
            var withGen = elecPlant.ElectricalAssets.ToList();
            withGen.Add(new ElectricalAssetState("GEN-001", "Backup Diesel Generator Tie Breaker", "480 V / 34.5 kV Aux", "1.5 MW Black-Start Genset"));
            nextState = nextState with
            {
                PlantBessGrid = elecPlant with { ElectricalAssets = withGen }
            };
        }

        var migratedBuffers = MigrateSessionEventQueues(document.SessionBuffers ?? CreateEmptySessionBuffers());

        var current = document with
        {
            SchemaVersion = CurrentSchemaVersion,
            SimulatedMinutesPerTick = Math.Clamp(document.SimulatedMinutesPerTick <= 0 ? 1 : document.SimulatedMinutesPerTick, 1, 60),
            MapTitle = string.IsNullOrWhiteSpace(document.MapTitle) ? document.MapId : document.MapTitle,
            State = nextState,
            SessionBuffers = migratedBuffers
        };

        return current;
    }

    /// <summary>
    /// Pre-deserialization JSON AST forward-migrator (0.4.0 -> 0.5.0, BL-135 Phase 2).
    /// Lifts legacy hidden fields from public domain JSON objects into <c>state.domainInternal</c>
    /// before <see cref="System.Text.Json.JsonSerializer"/> binds strongly typed C# records,
    /// guaranteeing 0.4.0 saves remain loadable even after legacy hidden properties are removed at compile time.
    /// </summary>
    public static void PreMigrateRawJsonNode(JsonNode? root)
    {
        if (root is not JsonObject rootObj || !TryGetObject(rootObj, "state", out var stateObj))
        {
            return;
        }

        if (IsAlreadyCleanCurrentRawJson(rootObj, stateObj))
        {
            return;
        }

        long tick = TryGetInt64(stateObj, "tick", out long stTick)
            ? stTick
            : (TryGetInt64(rootObj, "currentTick", out long curTick) ? curTick : 0L);

        if (!TryGetObject(stateObj, "domainInternal", out var domainObj))
        {
            domainObj = new JsonObject();
            stateObj["domainInternal"] = domainObj;
        }

        if (TryGetObject(rootObj, "sessionBuffers", out var sessObj))
        {
            PreMigrateLegacySessionEventsJson(sessObj);
        }

        if (!ContainsKeyIgnoreCase(domainObj, "schemaVersion"))
        {
            domainObj["schemaVersion"] = CurrentSchemaVersion;
        }
        if (!ContainsKeyIgnoreCase(domainObj, "tick"))
        {
            domainObj["tick"] = Math.Max(0L, tick);
        }
        if (!ContainsKeyIgnoreCase(domainObj, "visibilityClassification"))
        {
            domainObj["visibilityClassification"] = "INTERNAL_ONLY";
        }

        // 1. Lift state.weatherSite.internalWeatherQueue -> state.domainInternal.weather.internalWeatherQueue
        if (!TryGetObject(domainObj, "weather", out var wxIntObj))
        {
            wxIntObj = new JsonObject();
            domainObj["weather"] = wxIntObj;
        }

        if (!ContainsKeyIgnoreCase(wxIntObj, "internalWeatherQueue"))
        {
            if (TryGetObject(stateObj, "weatherSite", out var wxObj)
                && TryGetArray(wxObj, "internalWeatherQueue", out var legacyQueue))
            {
                wxIntObj["internalWeatherQueue"] = legacyQueue.DeepClone();
            }
            else
            {
                wxIntObj["internalWeatherQueue"] = new JsonArray();
            }
        }

        // 2. Lift state.plantBessGrid.{dieselHealthPct, dieselLifespanPct} -> state.domainInternal.plantBessGrid
        if (!TryGetObject(domainObj, "plantBessGrid", out var plantIntObj))
        {
            plantIntObj = new JsonObject();
            domainObj["plantBessGrid"] = plantIntObj;
        }

        TryGetObject(stateObj, "plantBessGrid", out var plantObj);
        if (plantObj is not null)
        {
            // BL-135 Wave 3A: One-home-per-fact lift & cleanup for duplicate diesel shadow fields on bessSubstationTelemetry
            // and computed SystemAvgTempC rollup on plantBessGrid.
            RemoveCaseInsensitive(plantObj, "systemAvgTempC");
            if (TryGetObject(plantObj, "bessSubstationTelemetry", out var subTelObj))
            {
                if (!ContainsKeyIgnoreCase(plantObj, "dieselFuelReservePct")
                    && TryGetDouble(subTelObj, "dieselFuelReservePct", out double telFuel))
                {
                    plantObj["dieselFuelReservePct"] = Math.Clamp(telFuel, 0.0, 100.0);
                }

                if (!ContainsKeyIgnoreCase(plantObj, "dieselTotalRuntimeHours")
                    && TryGetDouble(subTelObj, "dieselTotalRuntimeHours", out double telHours))
                {
                    plantObj["dieselTotalRuntimeHours"] = Math.Max(0.0, telHours);
                }

                if ((!TryGetDouble(plantObj, "dieselStarterBatteryVoltageV", out double plantBattV) || plantBattV <= 0.0)
                    && TryGetDouble(subTelObj, "dieselStarterBatteryVoltageV", out double telBattV)
                    && telBattV > 0.0)
                {
                    plantObj["dieselStarterBatteryVoltageV"] = Math.Clamp(telBattV, 0.0, 32.0);
                }

                RemoveCaseInsensitive(subTelObj, "dieselFuelReservePct");
                RemoveCaseInsensitive(subTelObj, "dieselTotalRuntimeHours");
                RemoveCaseInsensitive(subTelObj, "dieselStarterBatteryVoltageV");
            }
        }
        if (!ContainsKeyIgnoreCase(plantIntObj, "dieselHealthPct"))
        {
            double health = plantObj is not null && TryGetDouble(plantObj, "dieselHealthPct", out double h) ? h : 100.0;
            plantIntObj["dieselHealthPct"] = health;
        }
        if (!ContainsKeyIgnoreCase(plantIntObj, "dieselLifespanPct"))
        {
            double lifespan = plantObj is not null && TryGetDouble(plantObj, "dieselLifespanPct", out double l) ? l : 100.0;
            plantIntObj["dieselLifespanPct"] = lifespan;
        }
        if (!ContainsKeyIgnoreCase(plantIntObj, "demandNoiseOffsetRatio"))
        {
            plantIntObj["demandNoiseOffsetRatio"] = 0.0;
        }

        // 3. Lift per-turbine hidden wear/defect/seepage/LPS/yaw-battery fields -> state.domainInternal.turbines[turbineId]
        if (!TryGetObject(domainObj, "turbines", out var turbinesIntObj))
        {
            turbinesIntObj = new JsonObject();
            domainObj["turbines"] = turbinesIntObj;
        }

        double fallbackAmbientC = TryGetObject(stateObj, "weatherSite", out var wxObjForDefaults)
            && TryGetDouble(wxObjForDefaults, "ambientTempC", out double wxAmb)
            ? wxAmb
            : 20.0;
        int fallbackDay = TryGetObject(stateObj, "weatherSite", out var wxObjForDay)
            && TryGetInt64(wxObjForDay, "dayNumber", out long wxDay)
            && wxDay >= 1
            ? (int)Math.Min(int.MaxValue, wxDay)
            : 1;
        double defaultYawMotorTempC = Math.Round(Math.Max(18.0, fallbackAmbientC + 6.0), 1);

        if (TryGetObject(stateObj, "turbineFleet", out var fleetObj)
            && TryGetArray(fleetObj, "turbines", out var turbinesArr))
        {
            foreach (var item in turbinesArr)
            {
                if (item is not JsonObject tObj
                    || !TryGetString(tObj, "turbineId", out string? rawTid)
                    || string.IsNullOrWhiteSpace(rawTid))
                {
                    continue;
                }

                // BL-135 Wave 3B & 3C: Lift legacy 0.4.0/0.5.0 top-level lockout booleans and competing transition timers.
                LiftLegacyTurbineLockoutBooleans(tObj);
                LiftLegacyTurbineTransitionTimers(tObj);

                // BL-160 (0.8.0): Normalize retired NOISE_SUPPRESSION_TIP_TURBULENCE and legacy environmentalOverrides keys.
                if (TryGetString(tObj, "pitchAlgorithm", out string? pAlgo)
                    && string.Equals(pAlgo, "NOISE_SUPPRESSION_TIP_TURBULENCE", StringComparison.OrdinalIgnoreCase))
                {
                    tObj["pitchAlgorithm"] = "BALANCED_NOMINAL";
                }
                if (TryGetString(tObj, "targetPitchAlgorithm", out string? tpAlgo)
                    && string.Equals(tpAlgo, "NOISE_SUPPRESSION_TIP_TURBULENCE", StringComparison.OrdinalIgnoreCase))
                {
                    tObj["targetPitchAlgorithm"] = null;
                }
                if (TryGetObject(tObj, "environmentalOverrides", out var envOvObj))
                {
                    if (!ContainsKeyIgnoreCase(envOvObj, "lowNoiseEnabled")
                        && TryGetBool(envOvObj, "nightLowNoiseEnabled", out bool legacyNightNoise))
                    {
                        envOvObj["lowNoiseEnabled"] = legacyNightNoise;
                    }
                    RemoveCaseInsensitive(envOvObj, "inheritFleet");
                    RemoveCaseInsensitive(envOvObj, "nightLowNoiseEnabled");
                    RemoveCaseInsensitive(envOvObj, "shadowFlickerOverride");
                    RemoveCaseInsensitive(envOvObj, "batCurtailmentOverride");
                }

                // BL-111 Step 2A: Populate ambient-anchored defaults for legacy saves missing yaw brake/motor telemetry.
                if (TryGetObject(tObj, "telemetry", out var telObj))
                {
                    if (!ContainsKeyIgnoreCase(telObj, "yawBrakePadDepthMm"))
                    {
                        telObj["yawBrakePadDepthMm"] = TurbineSensorDescriptors.YawBrakePadNominalDepthMm;
                    }
                    if (!ContainsKeyIgnoreCase(telObj, "yawMotorTempC"))
                    {
                        telObj["yawMotorTempC"] = defaultYawMotorTempC;
                    }
                    if (!ContainsKeyIgnoreCase(telObj, "yawBrakeLastServicedDay"))
                    {
                        telObj["yawBrakeLastServicedDay"] = fallbackDay;
                    }
                }

                string tid = rawTid.Trim();
                if (ContainsKeyIgnoreCase(turbinesIntObj, tid))
                {
                    continue;
                }

                turbinesIntObj[tid] = new JsonObject
                {
                    ["bearingMicroPittingStage"] = TryGetDouble(tObj, "bearingMicroPittingStage", out double bmp) ? bmp : 0.0,
                    ["yawBackupBatteryHealthPct"] = TryGetDouble(tObj, "yawBackupBatteryHealthPct", out double ybh) ? ybh : 100.0,
                    ["subsurfaceDelaminationLatent"] = TryGetBool(tObj, "subsurfaceDelaminationLatent", out bool sdl) && sdl,
                    ["pitchSealSeepageRate"] = TryGetDouble(tObj, "pitchSealSeepageRate", out double pssr) ? pssr : 0.0,
                    ["lpsReceptorIntegrityPct"] = TryGetDouble(tObj, "lpsReceptorIntegrityPct", out double lps) ? lps : 100.0,
                    ["yawMotorWearPct"] = 0.0,
                    ["yawBrakeDragMultiplier"] = 1.0
                };
            }
        }
    }

    private static bool IsAlreadyCleanCurrentRawJson(JsonObject rootObj, JsonObject stateObj)
    {
        if (!TryGetString(rootObj, "schemaVersion", out string? sv)
            || !string.Equals(sv, CurrentSchemaVersion, StringComparison.Ordinal))
        {
            return false;
        }

        if (!TryGetObject(stateObj, "domainInternal", out var domainObj)
            || !domainObj.ContainsKey("schemaVersion")
            || !domainObj.ContainsKey("tick")
            || !domainObj.ContainsKey("visibilityClassification")
            || !TryGetObject(domainObj, "weather", out var wxIntObj)
            || !wxIntObj.ContainsKey("internalWeatherQueue")
            || !TryGetObject(domainObj, "plantBessGrid", out var plantIntObj)
            || !plantIntObj.ContainsKey("dieselHealthPct")
            || !plantIntObj.ContainsKey("dieselLifespanPct")
            || !plantIntObj.ContainsKey("demandNoiseOffsetRatio")
            || !TryGetObject(domainObj, "turbines", out var turbinesIntObj))
        {
            return false;
        }

        if (TryGetObject(stateObj, "plantBessGrid", out var plantObj))
        {
            if (ContainsKeyIgnoreCase(plantObj, "systemAvgTempC"))
            {
                return false;
            }
            if (TryGetObject(plantObj, "bessSubstationTelemetry", out var subTelObj)
                && (ContainsKeyIgnoreCase(subTelObj, "dieselFuelReservePct")
                    || ContainsKeyIgnoreCase(subTelObj, "dieselTotalRuntimeHours")
                    || ContainsKeyIgnoreCase(subTelObj, "dieselStarterBatteryVoltageV")))
            {
                return false;
            }
        }

        if (TryGetObject(stateObj, "turbineFleet", out var fleetObj)
            && TryGetArray(fleetObj, "turbines", out var turbinesArr))
        {
            foreach (var item in turbinesArr)
            {
                if (item is not JsonObject tObj
                    || !TryGetString(tObj, "turbineId", out string? rawTid)
                    || string.IsNullOrWhiteSpace(rawTid)
                    || !tObj.ContainsKey("lockoutReasons")
                    || !turbinesIntObj.ContainsKey(rawTid.Trim())
                    || ContainsKeyIgnoreCase(tObj, "emergencySysArmTicksRemaining")
                    || ContainsKeyIgnoreCase(tObj, "yawUntwistTicksRemaining"))
                {
                    return false;
                }

                for (int i = 0; i < LegacyTurbineLockoutMap.Length; i++)
                {
                    if (ContainsKeyIgnoreCase(tObj, LegacyTurbineLockoutMap[i].LegacyBoolKey))
                    {
                        return false;
                    }
                }

                if ((TryGetString(tObj, "pitchAlgorithm", out string? pAlgo)
                        && string.Equals(pAlgo, "NOISE_SUPPRESSION_TIP_TURBULENCE", StringComparison.OrdinalIgnoreCase))
                    || (TryGetString(tObj, "targetPitchAlgorithm", out string? tpAlgo)
                        && string.Equals(tpAlgo, "NOISE_SUPPRESSION_TIP_TURBULENCE", StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                if (TryGetObject(tObj, "environmentalOverrides", out var envOvObj)
                    && (ContainsKeyIgnoreCase(envOvObj, "inheritFleet")
                        || ContainsKeyIgnoreCase(envOvObj, "nightLowNoiseEnabled")
                        || ContainsKeyIgnoreCase(envOvObj, "shadowFlickerOverride")
                        || ContainsKeyIgnoreCase(envOvObj, "batCurtailmentOverride")))
                {
                    return false;
                }

                if (TryGetObject(tObj, "securityPacs", out var pacsObj)
                    && TryGetBool(pacsObj, "intrusionLockoutActive", out bool intr)
                    && intr)
                {
                    return false;
                }

                if (TryGetObject(tObj, "telemetry", out var telObj)
                    && (!telObj.ContainsKey("yawBrakePadDepthMm")
                        || !telObj.ContainsKey("yawMotorTempC")
                        || !telObj.ContainsKey("yawBrakeLastServicedDay")))
                {
                    return false;
                }
            }
        }

        if (TryGetObject(rootObj, "sessionBuffers", out var cleanSessObj)
            && !ContainsKeyIgnoreCase(cleanSessObj, "eventQueues")
            && (ContainsKeyIgnoreCase(cleanSessObj, "activeAlarms")
                || ContainsKeyIgnoreCase(cleanSessObj, "acknowledgedAlarms")
                || ContainsKeyIgnoreCase(cleanSessObj, "operationalLog")))
        {
            return false;
        }

        return true;
    }

    private static readonly (string LegacyBoolKey, TurbineLockoutReason Flag)[] LegacyTurbineLockoutMap =
    [
        ("lotoLocked", TurbineLockoutReason.Loto),
        ("emergencyStopLockout", TurbineLockoutReason.EmergencyStop),
        ("catastrophicFailure", TurbineLockoutReason.CatastrophicFailure),
        ("nacelleFireActive", TurbineLockoutReason.NacelleFire),
        ("pitchLockoutActive", TurbineLockoutReason.PitchSafetyLockout),
        ("stormBroadsideDamageActive", TurbineLockoutReason.StormBroadsideLockout),
        ("yawTwistHangFault", TurbineLockoutReason.YawTwistHang),
        ("groundFaultAlarm", TurbineLockoutReason.GroundFaultTrip),
        ("parkedByOperator", TurbineLockoutReason.OperatorParked),
        ("highWindCutOutLatched", TurbineLockoutReason.HighWindCutOut)
    ];

    private static void LiftLegacyTurbineLockoutBooleans(JsonObject tObj)
    {
        TurbineLockoutReason lifted = TurbineLockoutReason.None;
        bool hadExistingArray = false;

        if (TryGetArray(tObj, "lockoutReasons", out var existingArr))
        {
            hadExistingArray = true;
            foreach (var elem in existingArr)
            {
                if (elem is JsonValue val
                    && val.TryGetValue<string>(out string? s)
                    && TurbineLockoutReasonJsonConverter.TryParseToken(s, out var parsed))
                {
                    lifted |= parsed;
                }
            }
        }

        bool foundLegacyBool = false;
        for (int i = 0; i < LegacyTurbineLockoutMap.Length; i++)
        {
            var (legacyKey, flag) = LegacyTurbineLockoutMap[i];
            if (ContainsKeyIgnoreCase(tObj, legacyKey))
            {
                foundLegacyBool = true;
                if (TryGetBool(tObj, legacyKey, out bool active) && active)
                {
                    lifted |= flag;
                }
                RemoveCaseInsensitive(tObj, legacyKey);
            }
        }

        if (TryGetObject(tObj, "securityPacs", out var pacsObj)
            && TryGetBool(pacsObj, "intrusionLockoutActive", out bool intrusion)
            && intrusion)
        {
            lifted |= TurbineLockoutReason.SecurityIntrusion;
        }

        if (!hadExistingArray || foundLegacyBool || (lifted & TurbineLockoutReason.SecurityIntrusion) != 0)
        {
            var nextArr = new JsonArray();
            var ordered = TurbineLockoutReasonJsonConverter.OrderedTokens;
            for (int i = 0; i < ordered.Count; i++)
            {
                var (flag, token) = ordered[i];
                if ((lifted & flag) != 0)
                {
                    nextArr.Add(token);
                }
            }
            RemoveCaseInsensitive(tObj, "lockoutReasons");
            tObj["lockoutReasons"] = nextArr;
        }
    }

    private static void LiftLegacyTurbineTransitionTimers(JsonObject tObj)
    {
        if (ContainsKeyIgnoreCase(tObj, "emergencySysArmTicksRemaining"))
        {
            int legacyArm = TryGetInt64(tObj, "emergencySysArmTicksRemaining", out long armL) ? (int)Math.Max(0L, armL) : 0;
            if (legacyArm > 0)
            {
                string? curPhase = TryGetString(tObj, "transitionPhase", out string? p) ? p : null;
                if (string.IsNullOrWhiteSpace(curPhase)
                    || string.Equals(curPhase, "NONE", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(curPhase, "EMERGENCY_SYS_ARMING", StringComparison.OrdinalIgnoreCase))
                {
                    tObj["transitionPhase"] = "EMERGENCY_SYS_ARMING";
                    if (!TryGetInt64(tObj, "transitionTicksRemaining", out long curRem) || curRem <= 0)
                    {
                        tObj["transitionTicksRemaining"] = legacyArm;
                        tObj["transitionTotalTicks"] = legacyArm;
                    }
                }
            }
            RemoveCaseInsensitive(tObj, "emergencySysArmTicksRemaining");
        }

        if (ContainsKeyIgnoreCase(tObj, "yawUntwistTicksRemaining"))
        {
            int legacyUntwist = TryGetInt64(tObj, "yawUntwistTicksRemaining", out long utL) ? (int)Math.Max(0L, utL) : 0;
            if (legacyUntwist > 0)
            {
                string? curPhase = TryGetString(tObj, "transitionPhase", out string? p) ? p : null;
                if (string.Equals(curPhase, "SPINNING_DOWN_PITCH", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(curPhase, "SPINNING_DOWN_BREAKER", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(curPhase, "SPINNING_DOWN_BRAKE", StringComparison.OrdinalIgnoreCase))
                {
                    tObj["yawUntwistAfterSpinDown"] = true;
                }
                else if (string.IsNullOrWhiteSpace(curPhase)
                    || string.Equals(curPhase, "NONE", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(curPhase, "YAW_UNTWISTING", StringComparison.OrdinalIgnoreCase))
                {
                    tObj["transitionPhase"] = "YAW_UNTWISTING";
                    tObj["transitionTicksRemaining"] = legacyUntwist;
                    tObj["transitionTotalTicks"] = legacyUntwist;
                    tObj["yawUntwistAfterSpinDown"] = false;
                }
            }
            RemoveCaseInsensitive(tObj, "yawUntwistTicksRemaining");
        }
    }

    private static void RemoveCaseInsensitive(JsonObject obj, string key)
    {
        if (obj.Remove(key))
        {
            return;
        }

        string? matched = null;
        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                matched = kv.Key;
                break;
            }
        }

        if (matched is not null)
        {
            obj.Remove(matched);
        }
    }

    private static bool ContainsKeyIgnoreCase(JsonObject obj, string key)
    {
        if (obj.ContainsKey(key)) return true;
        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryGetNodeCaseInsensitive(JsonObject obj, string key, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(key, out value))
        {
            return value is not null;
        }

        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return value is not null;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetObject(JsonObject parent, string key, out JsonObject result)
    {
        if (TryGetNodeCaseInsensitive(parent, key, out var node) && node is JsonObject obj)
        {
            result = obj;
            return true;
        }
        result = null!;
        return false;
    }

    private static bool TryGetArray(JsonObject parent, string key, out JsonArray result)
    {
        if (TryGetNodeCaseInsensitive(parent, key, out var node) && node is JsonArray arr)
        {
            result = arr;
            return true;
        }
        result = null!;
        return false;
    }

    private static bool TryGetString(JsonObject parent, string key, out string? result)
    {
        if (TryGetNodeCaseInsensitive(parent, key, out var node)
            && node is JsonValue val
            && val.TryGetValue<string>(out string? s))
        {
            result = s;
            return true;
        }
        result = null;
        return false;
    }

    private static bool TryGetDouble(JsonObject parent, string key, out double result)
    {
        if (TryGetNodeCaseInsensitive(parent, key, out var node)
            && node is JsonValue val
            && val.TryGetValue<double>(out double d)
            && double.IsFinite(d))
        {
            result = d;
            return true;
        }
        result = 0.0;
        return false;
    }

    private static bool TryGetInt64(JsonObject parent, string key, out long result)
    {
        if (TryGetNodeCaseInsensitive(parent, key, out var node)
            && node is JsonValue val
            && val.TryGetValue<long>(out long l))
        {
            result = l;
            return true;
        }
        result = 0L;
        return false;
    }

    private static bool TryGetBool(JsonObject parent, string key, out bool result)
    {
        if (TryGetNodeCaseInsensitive(parent, key, out var node)
            && node is JsonValue val
            && val.TryGetValue<bool>(out bool b))
        {
            result = b;
            return true;
        }
        result = false;
        return false;
    }

    public static SaveSessionBuffers CreateEmptySessionBuffers() =>
        new(
            Historian: Array.Empty<HistorianSample>(),
            UserAlarmNextSequence: 1,
            UserAlarmRules: Array.Empty<UserSensorAlarmRule>(),
            WatchlistEntries: Array.Empty<WatchlistEntry>(),
            SensorHistory: new Dictionary<string, List<SensorHistoryPoint>>(StringComparer.OrdinalIgnoreCase),
            SensorAlerts: new Dictionary<string, SensorAlertHistorySummary>(StringComparer.OrdinalIgnoreCase),
            EventQueues: SaveEventQueueBuffers.Empty);

    private static void PreMigrateLegacySessionEventsJson(JsonObject sessObj)
    {
        if (TryGetArray(sessObj, "activeAlarms", out var activeArr))
        {
            foreach (var node in activeArr)
            {
                if (node is JsonObject evObj)
                {
                    NormalizeLegacyEventEnvelopeJson(evObj);
                }
            }
        }

        if (TryGetArray(sessObj, "acknowledgedAlarms", out var ackArr))
        {
            foreach (var node in ackArr)
            {
                if (node is JsonObject ackObj && TryGetObject(ackObj, "alarm", out var evObj))
                {
                    NormalizeLegacyEventEnvelopeJson(evObj);
                }
            }
        }
    }

    private static void NormalizeLegacyEventEnvelopeJson(JsonObject evObj)
    {
        if (!ContainsKeyIgnoreCase(evObj, "channel"))
        {
            string? vis = TryGetString(evObj, "visibility", out string? v) ? v : "PLAYER_SCADA";
            evObj["channel"] = string.Equals(vis, "PLAYER_SCADA", StringComparison.OrdinalIgnoreCase) ? "ALERT" : "INTERNAL";
        }

        if (!ContainsKeyIgnoreCase(evObj, "args")
            && TryGetString(evObj, "summary", out string? rawSum)
            && !string.IsNullOrWhiteSpace(rawSum))
        {
            evObj["args"] = new JsonArray
            {
                new JsonObject
                {
                    ["key"] = "rawText",
                    ["kind"] = "STRING",
                    ["stringValue"] = rawSum
                }
            };
        }

        if (!ContainsKeyIgnoreCase(evObj, "alert"))
        {
            string sev = TryGetString(evObj, "severity", out string? rawSev) && !string.IsNullOrWhiteSpace(rawSev)
                ? rawSev
                : "INFO";
            string code = TryGetString(evObj, "alarmCode", out string? rawCode) && !string.IsNullOrWhiteSpace(rawCode)
                ? rawCode
                : "EVT-000";
            evObj["alert"] = new JsonObject
            {
                ["alarmCode"] = code,
                ["severity"] = sev,
                ["originKind"] = "NON_SENSOR_OPERATIONAL"
            };
        }
    }

    private static SaveSessionBuffers MigrateSessionEventQueues(SaveSessionBuffers buffers)
    {
        if (buffers.EventQueues is not null)
        {
            var q = buffers.EventQueues;
            long maxExistingSeq = 0L;
            void ScanMax(IReadOnlyList<EventEnvelope>? list)
            {
                if (list is null) return;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].SequenceId > maxExistingSeq)
                    {
                        maxExistingSeq = list[i].SequenceId;
                    }
                }
            }

            ScanMax(q.ActiveAlerts);
            ScanMax(q.HistoricalAlerts);
            ScanMax(q.ActiveMessages);
            ScanMax(q.ArchivedMessages);
            ScanMax(q.NoticeOpLogQueue);
            ScanMax(q.NoticeOperationalQueue);
            ScanMax(q.NoticeMilestoneQueue);

            long nextSeq = Math.Max(Math.Max(1L, q.NextEventSequenceId), maxExistingSeq + 1L);
            return buffers with
            {
                ActiveAlarms = null,
                AcknowledgedAlarms = null,
                OperationalLog = null,
                EventQueues = new SaveEventQueueBuffers(
                    NextEventSequenceId: nextSeq,
                    ActiveAlerts: (q.ActiveAlerts ?? Array.Empty<EventEnvelope>()).Take(250).ToList(),
                    HistoricalAlerts: (q.HistoricalAlerts ?? Array.Empty<EventEnvelope>()).Take(200).ToList(),
                    ActiveMessages: (q.ActiveMessages ?? Array.Empty<EventEnvelope>()).Take(250).ToList(),
                    ArchivedMessages: (q.ArchivedMessages ?? Array.Empty<EventEnvelope>()).Take(200).ToList(),
                    NoticeOpLogQueue: (q.NoticeOpLogQueue ?? Array.Empty<EventEnvelope>()).Take(300).ToList(),
                    NoticeOperationalQueue: (q.NoticeOperationalQueue ?? Array.Empty<EventEnvelope>()).Take(200).ToList(),
                    NoticeMilestoneQueue: (q.NoticeMilestoneQueue ?? Array.Empty<EventEnvelope>()).Take(100).ToList())
            };
        }

        // Lift legacy 0.4.0..0.8.0 ActiveAlarms, AcknowledgedAlarms, and OperationalLog into the 7 canonical lanes.
        var staged = new List<(long Tick, int TieOrder, string Lane, EventEnvelope Envelope)>();
        int tie = 0;

        // OperationalLog is stored newest-first in 0.8.0; iterate oldest-first so sequenceId increases monotonically with time.
        var legacyLogs = buffers.OperationalLog ?? Array.Empty<LegacySaveOperationalLogEntry>();
        for (int i = legacyLogs.Count - 1; i >= 0; i--)
        {
            var entry = legacyLogs[i];
            string target = string.IsNullOrWhiteSpace(entry.TargetEntityId) ? "PLANT-WIDE" : entry.TargetEntityId;
            if (entry.Category == LegacySaveOperationalLogCategory.OPERATOR_NOTE)
            {
                var noteEv = ScadaEventEmitter.SessionUi.EmitNtcUiOperatorNote(
                    sourceEngine: EngineId.PLANT_BESS_GRID,
                    eventId: string.IsNullOrWhiteSpace(entry.EntryId) ? $"mig-note-{i}" : entry.EntryId,
                    tick: Math.Max(0L, entry.Tick),
                    targetEntityId: target,
                    noteText: entry.Summary ?? string.Empty);
                staged.Add((noteEv.Tick, tie++, "milestone", noteEv));
            }
            else
            {
                var (tag, prio, lane) = entry.Category switch
                {
                    LegacySaveOperationalLogCategory.COMMAND => (NoticeTag.COMMAND, NoticePriority.OP_LOG, "opLog"),
                    LegacySaveOperationalLogCategory.ADJUSTMENT => (NoticeTag.ADJUSTMENT, NoticePriority.OP_LOG, "opLog"),
                    LegacySaveOperationalLogCategory.PLANT_POSTURE => (NoticeTag.PLANT_STATE, NoticePriority.OP_LOG, "opLog"),
                    LegacySaveOperationalLogCategory.WORK_ORDER => (NoticeTag.WORK_ORDER, NoticePriority.OPERATIONAL, "operational"),
                    LegacySaveOperationalLogCategory.EMERGENCY => (NoticeTag.PLANT_STATE, NoticePriority.MILESTONE_NOTE, "milestone"),
                    _ => (NoticeTag.SYSTEM, NoticePriority.MILESTONE_NOTE, "milestone")
                };

                var actorKind = (entry.Actor ?? string.Empty).Contains("DEBUG", StringComparison.OrdinalIgnoreCase)
                    ? NoticeActorKind.DEBUG_TOOLS
                    : ((entry.Actor ?? string.Empty).Contains("Operator", StringComparison.OrdinalIgnoreCase)
                        ? NoticeActorKind.OPERATOR
                        : NoticeActorKind.SCADA_SYSTEM);

                var ntcEv = ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
                    sourceEngine: EngineId.PLANT_BESS_GRID,
                    eventId: string.IsNullOrWhiteSpace(entry.EntryId) ? $"mig-ntc-{i}" : entry.EntryId,
                    tick: Math.Max(0L, entry.Tick),
                    targetEntityId: target,
                    rawText: entry.Summary ?? string.Empty,
                    noticeTag: tag,
                    noticePriority: prio,
                    actorKind: actorKind);
                staged.Add((ntcEv.Tick, tie++, lane, ntcEv));
            }
        }

        var legacyAck = buffers.AcknowledgedAlarms ?? Array.Empty<LegacySaveAcknowledgedAlarm>();
        for (int i = legacyAck.Count - 1; i >= 0; i--)
        {
            var ack = legacyAck[i];
            if (ack?.Alarm is null) continue;
            var converted = LiftLegacyEnvelope(ack.Alarm, isHistorical: true, disposedAtTick: ack.AcknowledgedAtTick, fallbackIndex: i);
            string lane = converted.Channel == EventChannel.MESSAGE ? "archMsg" : "histAlert";
            staged.Add((converted.Tick, tie++, lane, converted));
        }

        var legacyActive = buffers.ActiveAlarms ?? Array.Empty<EventEnvelope>();
        for (int i = legacyActive.Count - 1; i >= 0; i--)
        {
            var raw = legacyActive[i];
            if (raw is null) continue;
            var converted = LiftLegacyEnvelope(raw, isHistorical: false, disposedAtTick: null, fallbackIndex: i);
            string lane = converted.Channel switch
            {
                EventChannel.MESSAGE => "activeMsg",
                EventChannel.NOTICE => "operational",
                _ => "activeAlert"
            };
            staged.Add((converted.Tick, tie++, lane, converted));
        }

        staged.Sort(static (a, b) =>
        {
            int cmp = a.Tick.CompareTo(b.Tick);
            return cmp != 0 ? cmp : a.TieOrder.CompareTo(b.TieOrder);
        });

        var activeAlerts = new List<EventEnvelope>();
        var histAlerts = new List<EventEnvelope>();
        var activeMsgs = new List<EventEnvelope>();
        var archMsgs = new List<EventEnvelope>();
        var opLog = new List<EventEnvelope>();
        var operational = new List<EventEnvelope>();
        var milestone = new List<EventEnvelope>();

        long seq = 1L;
        for (int i = 0; i < staged.Count; i++)
        {
            var item = staged[i];
            var stamped = item.Envelope with { SequenceId = seq++ };
            switch (item.Lane)
            {
                case "activeAlert": activeAlerts.Add(stamped); break;
                case "histAlert": histAlerts.Add(stamped); break;
                case "activeMsg": activeMsgs.Add(stamped); break;
                case "archMsg": archMsgs.Add(stamped); break;
                case "opLog": opLog.Add(stamped); break;
                case "operational": operational.Add(stamped); break;
                case "milestone": milestone.Add(stamped); break;
            }
        }

        static List<EventEnvelope> ReverseAndCap(List<EventEnvelope> list, int cap)
        {
            list.Reverse();
            return list.Count > cap ? list.GetRange(0, cap) : list;
        }

        return buffers with
        {
            ActiveAlarms = null,
            AcknowledgedAlarms = null,
            OperationalLog = null,
            EventQueues = new SaveEventQueueBuffers(
                NextEventSequenceId: seq,
                ActiveAlerts: ReverseAndCap(activeAlerts, 250),
                HistoricalAlerts: ReverseAndCap(histAlerts, 200),
                ActiveMessages: ReverseAndCap(activeMsgs, 250),
                ArchivedMessages: ReverseAndCap(archMsgs, 200),
                NoticeOpLogQueue: ReverseAndCap(opLog, 300),
                NoticeOperationalQueue: ReverseAndCap(operational, 200),
                NoticeMilestoneQueue: ReverseAndCap(milestone, 100))
        };
    }

    private static EventEnvelope LiftLegacyEnvelope(EventEnvelope raw, bool isHistorical, long? disposedAtTick, int fallbackIndex)
    {
        if (!string.IsNullOrWhiteSpace(raw.MessageId))
        {
            if (!isHistorical)
            {
                return raw;
            }

            return raw.Channel == EventChannel.MESSAGE
                ? raw with
                {
                    InboxState = EventInboxState.ARCHIVED,
                    IsRead = true,
                    Message = raw.Message is not null ? raw.Message with { ArchivedAtTick = disposedAtTick } : null
                }
                : raw with
                {
                    InboxState = EventInboxState.SHELVED,
                    IsRead = true,
                    Alert = raw.Alert is not null ? raw.Alert with { ShelvedAtTick = disposedAtTick } : null
                };
        }

        string evId = string.IsNullOrWhiteSpace(raw.EventId) ? $"mig-ev-{fallbackIndex}" : raw.EventId;
        EngineId srcEng = raw.SourceEngine == EngineId.CHAOS_ENGINE ? EngineId.PLANT_BESS_GRID : raw.SourceEngine;
        string rawText = raw.Summary;
        string code = (raw.AlarmCode ?? string.Empty).Trim().ToUpperInvariant();
        string evType = string.IsNullOrWhiteSpace(raw.EventType) ? "LEGACY_MIGRATED_ALERT" : raw.EventType;

        bool isMessage = ClassifyLegacyIsMessage(code, evType, raw.Severity, raw.Metadata);
        if (isMessage)
        {
            var urgency = code is "LOTO-200" ? MessageUrgency.PRIORITY : MessageUrgency.ROUTINE;
            var msgEv = ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
                sourceEngine: srcEng,
                eventId: evId,
                tick: Math.Max(0L, raw.Tick),
                targetEntityId: raw.TargetEntityId,
                rawText: rawText,
                urgency: urgency,
                referenceCodeOverride: string.IsNullOrEmpty(code) ? null : code,
                eventTypeOverride: evType,
                metadata: raw.Metadata);
            return isHistorical
                ? msgEv with
                {
                    InboxState = EventInboxState.ARCHIVED,
                    IsRead = true,
                    Message = msgEv.Message! with { ArchivedAtTick = disposedAtTick }
                }
                : msgEv;
        }

        int dashIdx = code.IndexOf('-');
        string prefix = dashIdx > 0 ? code[..dashIdx] : code;
        bool isLotoBlock = (code.StartsWith("LOTO-", StringComparison.OrdinalIgnoreCase)
                && code is not ("LOTO-101" or "LOTO-104"))
            || (raw.Metadata is not null
                && raw.Metadata.TryGetValue("isLoto", out string? lf)
                && string.Equals(lf, "true", StringComparison.OrdinalIgnoreCase)
                && code is not ("LOTO-101" or "LOTO-104"));

        if (!isHistorical
            && !isLotoBlock
            && raw.Severity == AlarmSeverity.INFO
            && !string.Equals(code, "SCADA-100", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(prefix, "EMERG", StringComparison.OrdinalIgnoreCase))
        {
            bool isCommissioning = prefix is "EXP" or "UPGRD" or "RETROFIT"
                || evType is "TURBINE_COMMISSIONED" or "TURBINE_REPOWERED" or "BESS_RACK_COMMISSIONED" or "SUBSTATION_UPGRADED" or "PLANT_UPGRADE_COMMISSIONED";
            return ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
                sourceEngine: srcEng,
                eventId: evId,
                tick: Math.Max(0L, raw.Tick),
                targetEntityId: raw.TargetEntityId,
                rawText: rawText,
                noticeTag: isCommissioning ? NoticeTag.CONSTRUCTION : (prefix == "WO" || evType.StartsWith("WORK_ORDER", StringComparison.Ordinal) ? NoticeTag.WORK_ORDER : NoticeTag.PLANT_STATE),
                noticePriority: isCommissioning ? NoticePriority.MILESTONE_NOTE : NoticePriority.OPERATIONAL,
                actorKind: srcEng == EngineId.WORK_FLEET_EMERGENCY ? NoticeActorKind.DISPATCH_SYSTEM : NoticeActorKind.SCADA_SYSTEM,
                eventTypeOverride: evType,
                metadata: raw.Metadata);
        }

        string? sensorId = raw.Metadata is not null && raw.Metadata.TryGetValue(EventMetadataKeys.SensorId, out string? sid) ? sid : null;
        string? ctrlId = raw.Metadata is not null && raw.Metadata.TryGetValue(EventMetadataKeys.ControllerModuleId, out string? cid) ? cid : null;
        var alertEv = ScadaEventEmitter.SessionUi.EmitAltSysLegacyMigrated(
            sourceEngine: srcEng,
            eventId: evId,
            tick: Math.Max(0L, raw.Tick),
            targetEntityId: raw.TargetEntityId,
            rawText: rawText,
            severity: raw.Severity,
            alarmCodeOverride: string.IsNullOrEmpty(code) ? "EVT-000" : code,
            isLotoOverride: isLotoBlock,
            sensorId: sensorId,
            controllerModuleId: ctrlId,
            eventTypeOverride: evType,
            metadata: raw.Metadata);

        return isHistorical
            ? alertEv with
            {
                InboxState = EventInboxState.SHELVED,
                IsRead = true,
                Alert = alertEv.Alert! with { ShelvedAtTick = disposedAtTick }
            }
            : alertEv;
    }

    private static bool ClassifyLegacyIsMessage(
        string code,
        string evType,
        AlarmSeverity severity,
        IReadOnlyDictionary<string, string>? metadata)
    {
        if (code is "LOTO-200" or "LOTO-102" or "LOTO-103") return true;
        if (severity is AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL or AlarmSeverity.WARNING or AlarmSeverity.ADVISORY)
        {
            return false;
        }

        if (code is "AUX-105" or "BLD-105" or "CMS-100" or "YAW-105" or "SEC-104" or "SEC-105" or "INSP-106"
            or "LOG-101" or "LOG-102" or "LOG-104" or "MAINT-103" or "OPS-105")
        {
            return true;
        }

        if (metadata is not null
            && ((metadata.TryGetValue("route", out string? r) && string.Equals(r, "message", StringComparison.OrdinalIgnoreCase))
                || (metadata.TryGetValue("eventClass", out string? c) && string.Equals(c, "message", StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        int dash = code.IndexOf('-');
        string prefix = dash > 0 ? code[..dash] : code;
        return prefix is "CREW" or "DISP" or "INSP" or "COM" or "EMS" or "SAFE" or "FIRE";
    }
}
