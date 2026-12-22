using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Persistence;

/// <summary>
/// Versioned normalizer for WindPark save slots (0.4.0 clean break under Map/Event/Wrench taxonomy, BL-046).
/// </summary>
public static class SaveGameMigrator
{
    public const string CurrentSchemaVersion = "0.4.0";

    public static SaveGameDocument MigrateToCurrent(SaveGameDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var wx = document.State.WeatherSite;
        var normalizedWeather = wx.SeasonStartDayOfYear is >= 1 and <= 365
            ? wx
            : wx with { SeasonStartDayOfYear = SeasonalClimateMath.DefaultSeasonStartDayOfYear };

        var fleet = document.State.TurbineFleet;
        bool fleetChanged = false;
        var normalizedTurbines = new List<TurbineUnitState>(fleet.Turbines.Count);
        foreach (var t in fleet.Turbines)
        {
            string? sanitizedName = TurbineUnitState.SanitizeCustomName(t.CustomName);
            if (!string.Equals(t.CustomName, sanitizedName, StringComparison.Ordinal))
            {
                fleetChanged = true;
                normalizedTurbines.Add(t with { CustomName = sanitizedName });
            }
            else
            {
                normalizedTurbines.Add(t);
            }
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
                if (!string.Equals(c.UnitCode, resolvedCode, StringComparison.Ordinal)
                    || !string.Equals(c.CustomName, sanitizedCrewName, StringComparison.Ordinal))
                {
                    rosterChanged = true;
                    normalizedRoster.Add(c with { UnitCode = resolvedCode, CustomName = sanitizedCrewName });
                }
                else
                {
                    normalizedRoster.Add(c);
                }
            }

            if (rosterChanged)
            {
                nextState = nextState with { WorkEmergency = work with { CrewRoster = normalizedRoster } };
            }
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

        // BL-104 & BL-116: Normalize cumulative backup diesel lifespan & starting battery voltage on legacy saves cleanly.
        var dieselPlant = nextState.PlantBessGrid;
        double normalizedLifespan = dieselPlant.DieselLifespanPct <= 0.0
            && dieselPlant.DieselTotalRuntimeHours <= 0.0
            && !dieselPlant.DieselFailedToStartLocked
            ? 100.0
            : Math.Clamp(dieselPlant.DieselLifespanPct, 0.0, 100.0);
        double normalizedBattV = dieselPlant.DieselStarterBatteryVoltageV <= 0.0
            ? DispatchPricingPolicy.DieselStarterBatteryNominalV
            : Math.Clamp(dieselPlant.DieselStarterBatteryVoltageV, 0.0, 32.0);
        var dieselSubTel = dieselPlant.BessSubstationTelemetry;
        bool subTelBattNeedsBackfill = dieselSubTel is not null && dieselSubTel.DieselStarterBatteryVoltageV <= 0.0;
        if (Math.Abs(normalizedLifespan - dieselPlant.DieselLifespanPct) > 1e-6
            || Math.Abs(normalizedBattV - dieselPlant.DieselStarterBatteryVoltageV) > 1e-6
            || subTelBattNeedsBackfill)
        {
            nextState = nextState with
            {
                PlantBessGrid = dieselPlant with
                {
                    DieselLifespanPct = normalizedLifespan,
                    DieselStarterBatteryVoltageV = normalizedBattV,
                    BessSubstationTelemetry = subTelBattNeedsBackfill
                        ? dieselSubTel! with { DieselStarterBatteryVoltageV = normalizedBattV }
                        : dieselSubTel
                }
            };
        }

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

        var current = document with
        {
            SchemaVersion = CurrentSchemaVersion,
            SimulatedMinutesPerTick = Math.Clamp(document.SimulatedMinutesPerTick <= 0 ? 1 : document.SimulatedMinutesPerTick, 1, 60),
            MapTitle = string.IsNullOrWhiteSpace(document.MapTitle) ? document.MapId : document.MapTitle,
            State = nextState,
            SessionBuffers = document.SessionBuffers ?? CreateEmptySessionBuffers()
        };

        return current;
    }

    public static SaveSessionBuffers CreateEmptySessionBuffers() =>
        new(
            Historian: Array.Empty<HistorianSample>(),
            ActiveAlarms: Array.Empty<EventEnvelope>(),
            AcknowledgedAlarms: Array.Empty<AcknowledgedAlarmRecord>(),
            OperationalLog: Array.Empty<OperationalLogEntry>(),
            UserAlarmNextSequence: 1,
            UserAlarmRules: Array.Empty<UserSensorAlarmRule>(),
            WatchlistEntries: Array.Empty<WatchlistEntry>(),
            SensorHistory: new Dictionary<string, List<SensorHistoryPoint>>(StringComparer.OrdinalIgnoreCase),
            SensorAlerts: new Dictionary<string, SensorAlertHistorySummary>(StringComparer.OrdinalIgnoreCase));
}
