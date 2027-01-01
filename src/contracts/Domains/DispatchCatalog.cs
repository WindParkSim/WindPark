using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Loads and caches the data-driven WindPark dispatch catalog from data/dispatch/dispatch-catalog.json,
/// merges active scenario turbines into the dispatchable locations list, and builds initial crew rosters.
/// </summary>
public static class DispatchCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static DispatchCatalogPreset? _cached;

    public static DispatchCatalogPreset LoadDefault(string? startDirectory = null)
    {
        if (_cached is not null && startDirectory is null)
        {
            return _cached;
        }

        string? catalogPath = TryLocateCatalogFile(startDirectory);
        if (catalogPath is not null)
        {
            string json = File.ReadAllText(catalogPath);
            var loaded = JsonSerializer.Deserialize<DispatchCatalogPreset>(json, JsonOptions);
            if (loaded is not null)
            {
                if (startDirectory is null) _cached = loaded;
                return loaded;
            }
        }

        var fallback = CreateBuiltInFallback();
        if (startDirectory is null) _cached = fallback;
        return fallback;
    }

    public static IReadOnlyList<CrewUnitState> CreateInitialCrewRoster(DispatchCatalogPreset? catalog = null)
    {
        var preset = catalog ?? LoadDefault();
        return preset.InitialCrewRoster.Select(static def =>
        {
            var tier = def.ExperienceTier
                ?? (CrewExperiencePolicy.IsContractWindTech(def.CrewId)
                    ? CrewExperienceTier.WIND_TECH_3
                    : CrewExperienceTier.WIND_TECH_2);
            double payroll = def.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? CrewExperiencePolicy.GetBaseHourlyPayrollUsd(tier)
                : 0.0;
            return new CrewUnitState(
                CrewId: def.CrewId,
                DisplayName: def.DisplayName,
                ResourceType: def.ResourceType,
                EmergencyAgency: def.EmergencyAgency,
                EmergencyRole: def.EmergencyRole,
                HomeStation: def.HomeStation,
                BaseEtaMin: def.BaseEtaMin,
                IsRemoteMutualAid: def.IsRemoteMutualAid,
                WeatherWindLimitMps: def.WeatherWindLimitMps,
                Status: CrewOperationalStatus.NOMINAL,
                FatiguePct: def.ResourceType == DispatchResourceType.PLANT_WORKFORCE ? 94.0 : 100.0,
                CooldownTicksRemaining: 0,
                UnitCode: def.UnitCode ?? CrewUnitState.InferDefaultUnitCode(def.CrewId, def.ResourceType, def.EmergencyAgency, def.IsRemoteMutualAid),
                ExperienceTier: tier,
                ReadinessStage: CrewExperiencePolicy.ComputeReadinessStage(tier, 0.0),
                HourlyPayrollUsd: payroll);
        }).ToList();
    }

    public static bool IsElectricalLocationCommissioned(string? locationId, PlantBessGridState? plant)
    {
        if (plant is null || string.IsNullOrWhiteSpace(locationId))
        {
            return true;
        }

        if (string.Equals(locationId, "SUB-001", StringComparison.OrdinalIgnoreCase))
        {
            return plant.SubstationTier >= 1;
        }
        if (string.Equals(locationId, "BES-001", StringComparison.OrdinalIgnoreCase))
        {
            return plant.BessCapacityMwh > 0.01;
        }
        if (string.Equals(locationId, "BES-AUX", StringComparison.OrdinalIgnoreCase))
        {
            return plant.BessCapacityMwh > 0.01 && plant.IsAtsBuilt;
        }
        if (locationId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase))
        {
            return plant.BessCapacityMwh > 0.01
                && plant.SafeSubstationTelemetry.SafeRacks.Any(r =>
                    string.Equals(r.RackId, locationId, StringComparison.OrdinalIgnoreCase));
        }
        if (string.Equals(locationId, "GEN-001", StringComparison.OrdinalIgnoreCase))
        {
            return plant.IsDieselBuilt;
        }
        if (string.Equals(locationId, "UPS-001", StringComparison.OrdinalIgnoreCase))
        {
            return plant.IsUpsBuilt;
        }
        if (string.Equals(locationId, "ATS-001", StringComparison.OrdinalIgnoreCase))
        {
            return plant.IsAtsBuilt;
        }
        if (locationId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
        {
            return plant.ElectricalAssets?.Any(a =>
                string.Equals(a.AssetId, locationId, StringComparison.OrdinalIgnoreCase)) ?? false;
        }

        return true;
    }

    public static IReadOnlyList<SiteLocationDefinition> BuildAllLocations(
        IReadOnlyList<TurbineUnitState> turbines,
        DispatchCatalogPreset? catalog = null,
        SiteAccessMode siteAccessMode = SiteAccessMode.ONSHORE,
        IReadOnlyList<BessRackTelemetry>? bessRacks = null,
        PlantBessGridState? plant = null)
    {
        var preset = catalog ?? LoadDefault();
        var list = new List<SiteLocationDefinition>(turbines.Count + preset.Locations.Count + (bessRacks?.Count ?? 0));

        foreach (var t in turbines)
        {
            string sector = siteAccessMode == SiteAccessMode.OFFSHORE
                ? $"Offshore Collector String ({t.FeederId})"
                : $"{t.FeederId} Pad Corridor";
            list.Add(new SiteLocationDefinition(
                LocationId: t.TurbineId,
                DisplayName: siteAccessMode == SiteAccessMode.OFFSHORE
                    ? $"Offshore Monopile {t.TurbineId} ({t.ModelId})"
                    : $"Wind Turbine {t.TurbineId} ({t.ModelId})",
                Category: SiteLocationCategory.TURBINE,
                CompassSector: sector,
                RelativeOrientationNote: $"{sector} @ ({t.Position.XM:F0}m E, {t.Position.YM:F0}m N). Requires Turbine Park & LOTO.",
                RequiresLoto: true,
                LotoScope: LotoScope.TURBINE));
        }

        if (siteAccessMode == SiteAccessMode.OFFSHORE)
        {
            foreach (var loc in preset.Locations)
            {
                // Suppress onshore-only perimeter fences, secondary north land gate, and road culverts offshore.
                if (loc.LocationId is "FNC-001" or "FNC-002" or "GAT-002" or "CLV-001" or "MET-002")
                {
                    continue;
                }
                if (plant is not null && !IsElectricalLocationCommissioned(loc.LocationId, plant))
                {
                    continue;
                }

                list.Add(loc.LocationId switch
                {
                    "SUB-001" => loc with
                    {
                        DisplayName = "Offshore Substation Platform (OSP)",
                        CompassSector = "Central Lease Block",
                        RelativeOrientationNote = "Multi-deck offshore steel platform with helideck, boat landing PACS & 66/230 kV transformers (Requires Electrical LOTO)."
                    },
                    "ADM-001" => loc with
                    {
                        DisplayName = "Onshore O&M Port & Marine Control Center",
                        CompassSector = "Coastal Port Terminal",
                        RelativeOrientationNote = "Crew Transfer Vessel (CTV) dock, helipad, and onshore SCADA control room (No LOTO)."
                    },
                    "BAY-001" => loc with
                    {
                        DisplayName = "Onshore Marine Staging Bay & Spares Depot",
                        CompassSector = "Coastal Port Terminal",
                        RelativeOrientationNote = "Marine crew staging bay, tooling locker, and coastal spare-parts depot (No LOTO)."
                    },
                    "GAT-001" => loc with
                    {
                        DisplayName = "Port Terminal Access Gate",
                        CompassSector = "Onshore Port Perimeter",
                        RelativeOrientationNote = "Main coastal O&M port gate for marine crews and supply trucks (No LOTO)."
                    },
                    "BES-001" => loc with
                    {
                        DisplayName = "Onshore Grid-Landing BESS Storage Yard",
                        CompassSector = "Coastal Substation Landing",
                        RelativeOrientationNote = "Co-located coastal LFP BESS yard buffering subsea export cable swings (Requires Electrical LOTO)."
                    },
                    "MET-001" => loc with
                    {
                        DisplayName = "Metocean Wind & Wave Buoy",
                        CompassSector = "Upwind Atlantic Array",
                        RelativeOrientationNote = "Floating metocean buoy monitoring wind speed & significant wave height Hs (No LOTO)."
                    },
                    "ROD-001" => loc with
                    {
                        DisplayName = "Marine CTV & Vessel Transit Corridor",
                        CompassSector = "Port-to-Array Sea Lane",
                        RelativeOrientationNote = "27-mile marine vessel corridor gated by wave height (CTV <= 1.8m, Helicopter <= 3.5m) (No LOTO)."
                    },
                    _ => loc
                });
            }
        }
        else
        {
            foreach (var loc in preset.Locations)
            {
                if (plant is not null && !IsElectricalLocationCommissioned(loc.LocationId, plant))
                {
                    continue;
                }
                list.Add(loc);
            }
        }

        if (plant?.ElectricalAssets is { Count: > 0 })
        {
            foreach (var asset in plant.ElectricalAssets)
            {
                if (!asset.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (list.Any(l => string.Equals(l.LocationId, asset.AssetId, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                list.Add(new SiteLocationDefinition(
                    LocationId: asset.AssetId,
                    DisplayName: asset.DisplayName,
                    Category: SiteLocationCategory.ELECTRICAL_SYSTEM,
                    CompassSector: "MV Collector Corridor",
                    RelativeOrientationNote: $"{asset.DisplayName} (Requires Electrical LOTO).",
                    RequiresLoto: true,
                    LotoScope: LotoScope.ELECTRICAL_ASSET));
            }
        }

        if (bessRacks is { Count: > 0 } && (plant is null || plant.BessCapacityMwh > 0.01))
        {
            foreach (var r in bessRacks.OrderBy(static x => x.RackId, StringComparer.OrdinalIgnoreCase))
            {
                string eolNote = r.IsEolIsolated ? " [EOL ISOLATED]" : string.Empty;
                list.Add(new SiteLocationDefinition(
                    LocationId: r.RackId,
                    DisplayName: $"BESS Rack {r.RackId} ({r.NominalCapacityKwh:N0} kWh • {r.CellHealthPct:F0}% Health{eolNote})",
                    Category: SiteLocationCategory.ELECTRICAL_SYSTEM,
                    CompassSector: "BESS Storage Yard (BES-001)",
                    RelativeOrientationNote: $"Containerized LFP rack {r.RackId} ({r.NominalPowerMw:F2} MW / {r.EffectiveCapacityKwh:N0} of {r.NominalCapacityKwh:N0} kWh usable, {r.EquivalentChargeCycles:F0} cycles). Requires BES-001 Electrical LOTO & <= 45% SoC for cell refresh.",
                    RequiresLoto: true,
                    LotoScope: LotoScope.ELECTRICAL_ASSET));
            }
        }

        return list.OrderBy(static l => l.LocationId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<DispatchOrderTemplate> GetTemplatesForSiteMode(
        SiteAccessMode siteAccessMode,
        DispatchCatalogPreset? catalog = null)
    {
        var preset = catalog ?? LoadDefault();
        if (siteAccessMode != SiteAccessMode.OFFSHORE)
        {
            return preset.DispatchTypes;
        }

        var result = new List<DispatchOrderTemplate>(preset.DispatchTypes.Count);
        foreach (var t in preset.DispatchTypes)
        {
            // Brush wildfire engines and overland gravel road/culvert earthworks do not exist offshore.
            if (t.TemplateId is "es-fire-wildfire" or "ec-civil-culvert-earthworks")
            {
                continue;
            }

            result.Add(t.TemplateId switch
            {
                "ec-security-patrol" => t with
                {
                    AllowedLocationIds = ["ADM-001", "BAY-001", "GAT-001", "BES-001"],
                    Description = "Dispatch licensed unarmed security contractor (EXT-05) for a 60-minute patrol of onshore port and coastal landing facilities (ADM-001, BAY-001, GAT-001, BES-001)."
                },
                "ec-security-sentry" => t with
                {
                    AllowedLocationIds = ["ADM-001", "BAY-001", "GAT-001", "BES-001"],
                    Description = "Station licensed unarmed security contractor (EXT-05) on continuous 3-hour fixed watch at onshore port and coastal landing facilities (ADM-001, BAY-001, GAT-001, BES-001). 30-minute turnaround after shift."
                },
                "ec-major-drivetrain-overhaul" => t with
                {
                    DisplayName = "Offshore Jack-Up Vessel Major Drivetrain / Fire Overhaul",
                    WorkOrderGroup = "Jack-Up Vessel & Heavy Marine",
                    Description = "Specialized offshore Jack-Up Vessel & marine OEM team for monopile drivetrain swap or nacelle fire recovery (Wave-height & wind gated)."
                },
                "ec-hv-electrical-contractor" => t with
                {
                    DisplayName = "Offshore HV Subsea Cable & OSP Specialist Vessel",
                    Description = "Marine HV electrical & subsea cable repair specialist for 66 kV collector strings and Offshore Substation Platform (Requires Electrical LOTO)."
                },
                "es-police-squad" => t with
                {
                    DisplayName = "US Coast Guard: Marine Exclusion Patrol Cutter",
                    WorkOrderGroup = "US Coast Guard",
                    Description = "USCG patrol cutter responding to exclusion-zone vessel breaches, wayward sailboats, or port terminal security incidents."
                },
                "es-police-k9" => t with
                {
                    DisplayName = "US Coast Guard: Harbor & Boarding Security Team",
                    WorkOrderGroup = "US Coast Guard"
                },
                "es-police-investigative" => t with
                {
                    DisplayName = "US Coast Guard: Maritime AIS & Cable Liability Investigation",
                    WorkOrderGroup = "US Coast Guard",
                    Description = "USCG maritime investigators tracking AIS vessel logs for subsea cable anchor-drag or platform collision restitution (~50% recovery)."
                },
                "es-fire-pumper" or "es-fire-ladder" or "es-fire-aerial" => t with
                {
                    DisplayName = t.TemplateId == "es-fire-aerial"
                        ? "Marine Fireboat: Elevated Offshore Nacelle Suppression"
                        : "Marine Fireboat: Offshore Platform / Vessel Fire Suppression",
                    WorkOrderGroup = "Marine Fireboat"
                },
                "es-sar-helicopter" => t with
                {
                    DisplayName = "US Coast Guard: Air/Sea SAR Rescue Helicopter",
                    WorkOrderGroup = "Coast Guard SAR"
                },
                "es-ems-ambulance" => t with
                {
                    DisplayName = "Marine EMS / Medevac Fast-Response Launch",
                    WorkOrderGroup = "Marine EMS / Medevac"
                },
                _ => t
            });
        }

        return result;
    }

    public static SiteLocationDefinition? FindLocation(
        string? locationId,
        IReadOnlyList<TurbineUnitState> turbines,
        DispatchCatalogPreset? catalog = null,
        SiteAccessMode siteAccessMode = SiteAccessMode.ONSHORE,
        IReadOnlyList<BessRackTelemetry>? bessRacks = null,
        PlantBessGridState? plant = null)
    {
        if (string.IsNullOrWhiteSpace(locationId)) return null;
        return BuildAllLocations(turbines, catalog, siteAccessMode, bessRacks, plant)
            .FirstOrDefault(l => string.Equals(l.LocationId, locationId, StringComparison.OrdinalIgnoreCase));
    }

    public static DispatchOrderTemplate? FindTemplate(string? templateId, DispatchCatalogPreset? catalog = null)
    {
        if (string.IsNullOrWhiteSpace(templateId)) return null;
        var preset = catalog ?? LoadDefault();
        return preset.DispatchTypes
            .FirstOrDefault(t => string.Equals(t.TemplateId, templateId, StringComparison.OrdinalIgnoreCase));
    }

    private static string? TryLocateCatalogFile(string? startDirectory)
    {
        foreach (var root in new[] { startDirectory, AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var dir = new DirectoryInfo(root);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "data", "dispatch", "dispatch-catalog.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }
        }

        return null;
    }

    private static DispatchCatalogPreset CreateBuiltInFallback() => new(
        SchemaVersion: "0.1.0",
        CatalogId: "fallback-dispatch-catalog",
        MaxHireablePlantCrews: 5,
        Locations:
        [
            new("ADM-001", "Main Administrative & SCADA Building", SiteLocationCategory.ADMIN_BUILDING, "South-Central", "Operator control center north of South Gate (No LOTO).", false, LotoScope.NONE),
            new("ATS-001", "Automatic Transfer Switch & Aux Bus Panel", SiteLocationCategory.ELECTRICAL_SYSTEM, "Central Switchyard Aux Room", "480 V station auxiliary bus automatic transfer switch and feeder distribution panel (Requires Electrical LOTO).", true, LotoScope.ELECTRICAL_ASSET),
            new("BAY-001", "O&M Maintenance Bay & Staging Yard", SiteLocationCategory.ADMIN_BUILDING, "South-West", "Plant field crew home bay, service trucks, and spares warehouse east of Main Entry (No LOTO).", false, LotoScope.NONE),
            new("BES-001", "BESS Battery Storage Yard", SiteLocationCategory.ELECTRICAL_SYSTEM, "Central-East", "Adjacent to Central Switchyard (Requires Electrical LOTO).", true, LotoScope.ELECTRICAL_ASSET),
            new("CLV-001", "South Heavy-Haul Culvert", SiteLocationCategory.GROUNDS_INFRASTRUCTURE, "South-West", "Drainage crossing on south haul road (No LOTO).", false, LotoScope.NONE),
            new("FDR-001", "MV Collector Feeder A (34.5 kV)", SiteLocationCategory.ELECTRICAL_SYSTEM, "South Ridge", "Links South Ridge turbines to Switchyard (Requires Electrical LOTO).", true, LotoScope.ELECTRICAL_ASSET),
            new("FDR-002", "MV Collector Feeder B (34.5 kV)", SiteLocationCategory.ELECTRICAL_SYSTEM, "North Ridge", "Links North Ridge turbines to Switchyard (Requires Electrical LOTO).", true, LotoScope.ELECTRICAL_ASSET),
            new("FNC-001", "West Perimeter Fence", SiteLocationCategory.PERIMETER_SECURITY, "West Boundary", "Upwind western fence line (No LOTO).", false, LotoScope.NONE),
            new("FNC-002", "East Perimeter Fence", SiteLocationCategory.PERIMETER_SECURITY, "East Boundary", "Downwind eastern fence line (No LOTO).", false, LotoScope.NONE),
            new("GAT-001", "South Entry Gate", SiteLocationCategory.PERIMETER_SECURITY, "South Boundary", "Main entrance off County Highway (No LOTO).", false, LotoScope.NONE),
            new("GAT-002", "North Service Gate", SiteLocationCategory.PERIMETER_SECURITY, "North Boundary", "Secondary utility access gate (No LOTO).", false, LotoScope.NONE),
            new("GEN-001", "Backup Diesel Generator Pad (1.5 MW Black-Start)", SiteLocationCategory.ELECTRICAL_SYSTEM, "Central Ridge", "Adjacent to Central Switchyard auxiliary control house (Requires Electrical LOTO).", true, LotoScope.ELECTRICAL_ASSET),
            new("MET-001", "Met Mast #1 Pad", SiteLocationCategory.MONITORING_STATION, "West-Southwest", "90m upwind met tower (No LOTO).", false, LotoScope.NONE),
            new("MET-002", "Central Ridge LiDAR Station", SiteLocationCategory.MONITORING_STATION, "Central Ridge", "Remote wind profiler pad (No LOTO).", false, LotoScope.NONE),
            new("ROD-001", "Central Ridge Access Road", SiteLocationCategory.GROUNDS_INFRASTRUCTURE, "Central Spine", "Primary gravel spine road (No LOTO).", false, LotoScope.NONE),
            new("SUB-001", "Central Switchyard & 138 kV Substation", SiteLocationCategory.ELECTRICAL_SYSTEM, "Central Ridge", "Main step-up substation (Requires Electrical LOTO).", true, LotoScope.ELECTRICAL_ASSET),
            new("UPS-001", "Station Control UPS Battery Bank (24 V / 120 V)", SiteLocationCategory.ELECTRICAL_SYSTEM, "Control Room Electrical Bay", "Station 24 V DC / 120 V AC control-power UPS cabinet serving SCADA and breaker trip coils (Requires Electrical LOTO).", true, LotoScope.ELECTRICAL_ASSET)
        ],
        DispatchTypes:
        [
            new("pw-nacelle-inspection", "Nacelle & Component Diagnostic Inspection", DispatchResourceType.PLANT_WORKFORCE, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, WorkOrderType.LONGEVITY_INSPECTION, WorkOrderSubsystem.YAW_TOWER_NACELLE, [SiteLocationCategory.TURBINE], true, 1125, 4, 12, 15, 90, "Perform a mechanical and visual inspection of nacelle seals, drivetrain mounts, and structural fasteners.", JobActionType: DispatchJobActionType.INSP, RequiresVehicleExit: true, StagingDelayMultiplier: 1.0, DemobilizationBaseMinutes: 12, TaskComplexityTier: TaskComplexityTier.INTERMEDIATE),
            new("pw-gearbox-oil-service", "Gearbox / Bearing Oil Reservoir Service", DispatchResourceType.PLANT_WORKFORCE, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, WorkOrderType.PREVENTIVE, WorkOrderSubsystem.DRIVETRAIN_GEARBOX, [SiteLocationCategory.TURBINE], true, 1625, 8, 24, 20, 180, "Service gearbox lubrication sump to rated operating level, replace primary and inline lube filter elements to clear bypass clogs, sample bearing oil, and inspect oil-level float hardware and drivetrain bearing assemblies.", JobActionType: DispatchJobActionType.SERV, RequiresVehicleExit: true, StagingDelayMultiplier: 1.0, DemobilizationBaseMinutes: 12, TaskComplexityTier: TaskComplexityTier.INTERMEDIATE),
            new("es-police-squad", "Police Squad: Trespass / Security", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.POLICE, EmergencyUnitRole.POLICE_SQUAD, WorkOrderType.EMERGENCY_RESCUE_RESPONSE, WorkOrderSubsystem.CIVIL_ROAD_PAD, [SiteLocationCategory.TURBINE, SiteLocationCategory.ELECTRICAL_SYSTEM, SiteLocationCategory.GROUNDS_INFRASTRUCTURE, SiteLocationCategory.PERIMETER_SECURITY, SiteLocationCategory.MONITORING_STATION, SiteLocationCategory.ADMIN_BUILDING], false, 0, 0, 0, 12, 4, "Dispatch county law enforcement patrol squad to a specific site location for active trespass or security threats.", JobActionType: DispatchJobActionType.EMRG, RequiresVehicleExit: false, StagingDelayMultiplier: 1.0, DemobilizationBaseMinutes: 0, TaskComplexityTier: TaskComplexityTier.ROUTINE)
        ],
        InitialCrewRoster:
        [
            new("plant-crew-alpha", "Plant Field Crew Alpha", DispatchResourceType.PLANT_WORKFORCE, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, "On-Site Maintenance Bay", 10, false, 24.0, "PLT-01", CrewExperienceTier.WIND_TECH_2),
            new("contractor-crane-1", "Heavy Crane & Drivetrain Contractor", DispatchResourceType.EXTERNAL_CONTRACTOR, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, "Regional Depot", 40, false, 12.5, "EXT-01"),
            new("contractor-hv-1", "HV Substation & BESS Specialist Crew", DispatchResourceType.EXTERNAL_CONTRACTOR, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, "Utility Grid Yard", 30, false, 22.0, "EXT-02"),
            new("contractor-civil-1", "Civil Earthworks & Road Contractor", DispatchResourceType.EXTERNAL_CONTRACTOR, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, "County Civil Depot", 35, false, 25.0, "EXT-03"),
            new("contractor-wind-tech-1", "Wind Technician Contractor (Tier III)", DispatchResourceType.EXTERNAL_CONTRACTOR, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, "Regional Wind O&M Services Depot (36 km)", 35, false, 24.0, "EXT-04", CrewExperienceTier.WIND_TECH_3),
            new("contractor-security-1", "Licensed Site Security Contractor", DispatchResourceType.EXTERNAL_CONTRACTOR, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, "Regional Licensed Security Operations Center (24 km)", 25, false, 25.0, "EXT-05"),
            new("pol-squad-1", "Police Squad 1", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.POLICE, EmergencyUnitRole.POLICE_SQUAD, "County Substation South", 5, false, 40.0),
            new("pol-squad-2", "Police Squad 2", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.POLICE, EmergencyUnitRole.POLICE_SQUAD, "Township Precinct East", 6, false, 40.0),
            new("pol-k9-1", "Police K9 Unit", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.POLICE, EmergencyUnitRole.POLICE_K9, "County Sheriff HQ", 6, false, 40.0),
            new("pol-inv-1", "Police Investigative Unit", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.POLICE, EmergencyUnitRole.POLICE_INVESTIGATIVE, "County Sheriff HQ", 7, false, 40.0),
            new("fire-wildfire-1", "Wildfire Response Truck (Brush 1)", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.FIRE, EmergencyUnitRole.FIRE_WILDFIRE_TRUCK, "Rural Fire District Station 1", 5, false, 40.0),
            new("fire-pumper-1", "Fire Pumper Truck (Engine 2)", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.FIRE, EmergencyUnitRole.FIRE_PUMPER_TRUCK, "Township Fire Station 2", 6, false, 40.0),
            new("fire-ladder-1", "Fire Ladder Company (Truck 4)", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.FIRE, EmergencyUnitRole.FIRE_LADDER_COMPANY, "Municipal Fire Station 4", 6, false, 35.0),
            new("fire-aerial-1", "High-Rise Aerial Platform (Tower 7)", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.FIRE, EmergencyUnitRole.FIRE_HIGH_RISE_AERIAL, "Regional Fire HQ", 7, false, 28.0),
            new("ems-amb-1", "EMS Ambulance 1 (Medic 1)", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.EMS, EmergencyUnitRole.EMS_AMBULANCE, "County EMS Bay 1", 5, false, 40.0),
            new("ems-amb-2", "EMS Ambulance 2 (Medic 2)", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.EMS, EmergencyUnitRole.EMS_AMBULANCE, "Regional Hospital Station", 6, false, 40.0),
            new("sar-harness-1", "SAR High-Angle Harness Team", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.SAR, EmergencyUnitRole.SAR_HIGH_ANGLE_HARNESS, "County Technical Rescue Station", 6, false, 24.0),
            new("sar-heli-1", "SAR Aerial Helicopter Team (Air Rescue 1)", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.SAR, EmergencyUnitRole.SAR_AERIAL_HELICOPTER, "Regional Airfield Helipad", 7, false, 18.0),
            new("remote-ems-pool", "Remote Emergency Services", DispatchResourceType.EMERGENCY_SERVICES, EmergencyAgencyType.NONE, EmergencyUnitRole.NONE, "State / Regional Mutual Aid", 20, true, 40.0)
        ]);
}
