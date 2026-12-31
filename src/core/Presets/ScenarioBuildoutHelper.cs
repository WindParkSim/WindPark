using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;

namespace WindPark.Core.Presets;

/// <summary>
/// Programmatic buildout tier presets shared by BL-053 deterministic demo scenarios
/// and BL-057 at-scale stress-test world generation.
/// </summary>
public enum ScenarioBuildoutPreset
{
    STARTER,
    MID_EXPANSION,
    FULL_48_SCALE
}

/// <summary>
/// Options controlling deterministic world scaling built on top of MapPresetLoader.CreateInitialWorld.
/// </summary>
public sealed record ScenarioBuildoutOptions(
    ScenarioBuildoutPreset Preset = ScenarioBuildoutPreset.STARTER,
    int? TargetTurbineCount = null,
    int? TargetSubstationTier = null,
    int? TargetBessRackCount = null,
    int? TargetPlantCrewCount = null,
    double? CashOverrideUsd = null);

/// <summary>
/// Builds deterministic, schema-current scaled SimulationWorldState snapshots from canonical MapPresets
/// (upgraded Substation tiers, commissioned ExpansionPads across MV feeders, modular BESS racks, and hired crews)
/// without violating engine boundaries or duplicating MapPresetLoader defaults.
/// </summary>
public static class ScenarioBuildoutHelper
{
    private static readonly string[] PlantCrewDesignations =
    [
        "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel",
        "India", "Juliet", "Kilo", "Lima", "Mike", "November", "Oscar", "Papa"
    ];

    public static SimulationWorldState CreateScaledWorld(
        LoadedMapBundle bundle,
        ScenarioBuildoutOptions options)
    {
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);
        var map = bundle.Map;

        int defaultTurbines = options.Preset switch
        {
            ScenarioBuildoutPreset.FULL_48_SCALE => map.MaxPads,
            ScenarioBuildoutPreset.MID_EXPANSION => Math.Min(map.MaxPads, Math.Max(map.StartingTurbineCount, Math.Min(14, map.StartingTurbineCount + 6))),
            _ => map.StartingTurbineCount
        };
        int desiredTurbines = Math.Clamp(options.TargetTurbineCount ?? defaultTurbines, map.StartingTurbineCount, map.MaxPads);

        int defaultTier = options.Preset switch
        {
            ScenarioBuildoutPreset.FULL_48_SCALE => map.AllowMegaTurbines ? 4 : 3,
            ScenarioBuildoutPreset.MID_EXPANSION => Math.Max(baseWorld.PlantBessGrid.SubstationTier, 2),
            _ => baseWorld.PlantBessGrid.SubstationTier
        };
        int desiredTier = Math.Clamp(
            Math.Max(baseWorld.PlantBessGrid.SubstationTier, options.TargetSubstationTier ?? defaultTier),
            0,
            4);

        // Ensure Substation tier is at least high enough to support all commissioned pads.
        var orderedPads = map.ExpansionPads
            .OrderBy(static p => p.PadIndex)
            .ToList();
        var existingIds = baseWorld.TurbineFleet.Turbines
            .Select(static t => t.TurbineId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var turbines = baseWorld.TurbineFleet.Turbines.ToList();
        var availableModels = ResolveEligibleBuildModels(bundle, desiredTier);
        var addedPads = new List<ExpansionPadPreset>();

        foreach (var pad in orderedPads)
        {
            if (turbines.Count >= desiredTurbines)
            {
                break;
            }

            if (existingIds.Contains(pad.TurbineId))
            {
                continue;
            }

            int reqTier = Math.Max(1, Math.Max(
                pad.SubstationTierRequired,
                ExpansionPricingPolicy.ResolveRequiredSubstationTierForPad(pad.PadIndex, map.MaxPads, map.StartingTurbineCount)));
            if (reqTier > desiredTier)
            {
                desiredTier = Math.Min(4, reqTier);
                availableModels = ResolveEligibleBuildModels(bundle, desiredTier);
            }

            var model = availableModels[turbines.Count % availableModels.Count];
            turbines.Add(BuildCommissionedTurbine(pad, model, map, turbines.Count));
            existingIds.Add(pad.TurbineId);
            addedPads.Add(pad);
        }

        // Ensure all active MV feeders referenced by commissioned turbines exist as ElectricalAssets.
        var electricalAssets = (baseWorld.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>()).ToList();
        if (desiredTier > 0 && electricalAssets.Count == 0)
        {
            electricalAssets.AddRange(DispatchPricingPolicy.CreateDefaultElectricalAssets());
        }

        foreach (string feederId in turbines
                     .Select(static t => t.FeederId)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!electricalAssets.Any(a => string.Equals(a.AssetId, feederId, StringComparison.OrdinalIgnoreCase)))
            {
                electricalAssets.Add(new ElectricalAssetState(
                    AssetId: feederId,
                    DisplayName: $"MV Collector Feeder {feederId} (34.5 kV)",
                    VoltageClass: "34.5 kV AC",
                    LinkedFeederOrScope: feederId));
            }
        }

        // Scale modular BESS racks from map's SafeBessExpansionSlots.
        var allSlots = map.SafeBessExpansionSlots
            .Where(s => s.RequiredSubstationTier <= Math.Max(1, desiredTier))
            .OrderBy(static s => s.SlotIndex)
            .ToList();

        int currentRackCount = baseWorld.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Count;
        int defaultRacks = options.Preset switch
        {
            ScenarioBuildoutPreset.FULL_48_SCALE => allSlots.Count,
            ScenarioBuildoutPreset.MID_EXPANSION => Math.Min(allSlots.Count, Math.Max(currentRackCount, Math.Min(allSlots.Count, currentRackCount + 4))),
            _ => currentRackCount
        };
        int desiredRacks = Math.Clamp(options.TargetBessRackCount ?? defaultRacks, currentRackCount, allSlots.Count);

        var racks = baseWorld.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.ToList();
        var existingRackIds = racks.Select(static r => r.RackId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        double baseRackTemp = Math.Clamp(map.EnvironmentProfile.BaselineAmbientTempC + 10.5, 19.0, 29.0);
        double initSoc = baseWorld.PlantBessGrid.BessSocPct > 1.0 ? baseWorld.PlantBessGrid.BessSocPct : 62.0;

        foreach (var slot in allSlots)
        {
            if (racks.Count >= desiredRacks)
            {
                break;
            }

            if (existingRackIds.Contains(slot.RackId))
            {
                continue;
            }

            double effKwh = BessRackTelemetry.ComputeEffectiveCapacityKwh(slot.NominalCapacityKwh, slot.InitialCellHealthPct);
            double storedKwh = Math.Round(effKwh * (initSoc / 100.0), 1);
            double eqCycles = Math.Round((100.0 - Math.Clamp(slot.InitialCellHealthPct, 0.0, 100.0)) / 100.0 * BessRackTelemetry.FullLifeThermalCycles, 1);
            double capex = ExpansionPricingPolicy.ComputeBessRackCapexUsd(slot, map);
            double rackTemp = Math.Round(baseRackTemp + ((slot.SlotIndex % 3) * 0.4), 1);
            double rackVolt = Math.Round(1260.0 + (initSoc * 1.15), 1);
            racks.Add(new BessRackTelemetry(
                RackId: slot.RackId,
                MinCellMv: Math.Round(3240.0 + (initSoc * 0.9), 1),
                MaxCellMv: Math.Round(3250.0 + (initSoc * 0.9) + ((100.0 - slot.InitialCellHealthPct) * 0.25), 1),
                DeltaCellMv: Math.Round(10.0 + ((100.0 - slot.InitialCellHealthPct) * 0.25), 1),
                MinTempC: Math.Round(rackTemp - 1.2, 1),
                MaxTempC: Math.Round(rackTemp + 1.2, 1),
                SlotIndex: slot.SlotIndex,
                NominalPowerMw: slot.NominalPowerMw,
                NominalCapacityKwh: slot.NominalCapacityKwh,
                EffectiveCapacityKwh: effKwh,
                StoredEnergyKwh: storedKwh,
                RackSocPct: initSoc,
                RackVoltageV: rackVolt,
                RackTempC: rackTemp,
                RestingBaselineTempC: Math.Round(baseRackTemp, 1),
                ChargeCurrentA: 0.0,
                DischargeCurrentA: 0.0,
                DcAcInverterTempC: Math.Round(baseRackTemp + 8.0, 1),
                AcDcChargerTempC: Math.Round(baseRackTemp + 7.0, 1),
                CellHealthPct: slot.InitialCellHealthPct,
                EquivalentChargeCycles: eqCycles,
                CoolantFlowPct: 100.0,
                IsEolIsolated: slot.InitialCellHealthPct <= 0.0,
                InitialCapexUsd: capex,
                CellHealthWarnRaised: slot.InitialCellHealthPct <= BessRackTelemetry.CellHealthWarningThresholdPct,
                CellHealthEolRaised: slot.InitialCellHealthPct <= 0.0));
            existingRackIds.Add(slot.RackId);
        }

        double totalBessPowerMw = racks.Count > 0 ? Math.Round(racks.Sum(static r => r.NominalPowerMw), 2) : baseWorld.PlantBessGrid.BessRatedPowerMw;
        double totalEffKwh = Math.Round(racks.Sum(static r => r.EffectiveCapacityKwh), 1);
        double totalStoredKwh = Math.Round(racks.Sum(static r => r.StoredEnergyKwh), 1);
        double totalBessCapMwh = racks.Count > 0 ? Math.Round(totalEffKwh / 1000.0, 2) : baseWorld.PlantBessGrid.BessCapacityMwh;
        double avgSoh = racks.Count > 0 ? Math.Round(racks.Average(static r => r.CellHealthPct), 2) : baseWorld.PlantBessGrid.BessSohPct;
        double avgVolt = racks.Count > 0 ? Math.Round(racks.Average(static r => r.RackVoltageV), 1) : baseWorld.PlantBessGrid.SystemAvgVoltageV;
        double effectiveSoc = totalEffKwh > 0.1 ? Math.Round(Math.Clamp((totalStoredKwh / totalEffKwh) * 100.0, 0.0, 100.0), 1) : baseWorld.PlantBessGrid.BessSocPct;

        double installedFleetMw = turbines.Sum(static t => t.RatedPowerMw);
        double maxExportMw = Math.Round(Math.Max(
            baseWorld.PlantBessGrid.MaxExportMw,
            Math.Max(map.SafeMarketProfile.TransmissionLineCapMw, installedFleetMw * 1.15)), 1);

        double cashUsd = options.CashOverrideUsd
            ?? options.Preset switch
            {
                ScenarioBuildoutPreset.FULL_48_SCALE => 1_000_000_000_000.0,
                ScenarioBuildoutPreset.MID_EXPANSION => Math.Max(baseWorld.PlantBessGrid.CashBalanceUsd, 18_500_000.0),
                _ => baseWorld.PlantBessGrid.CashBalanceUsd
            };

        var updatedSubTel = baseWorld.PlantBessGrid.SafeSubstationTelemetry with
        {
            BessRacks = racks,
            BessBankDcVoltageV = avgVolt
        };

        var updatedPlant = baseWorld.PlantBessGrid with
        {
            CashBalanceUsd = cashUsd,
            ElectricalAssets = electricalAssets,
            BessSubstationTelemetry = updatedSubTel,
            BessRatedPowerMw = totalBessPowerMw,
            BessCapacityMwh = totalBessCapMwh,
            BessSocPct = effectiveSoc,
            BessSohPct = avgSoh,
            SubstationTier = desiredTier,
            MaxExportMw = maxExportMw,
            EffectivePoiCapMw = maxExportMw,
            TransmissionCongestionCapMw = maxExportMw,
            BessContainerCount = racks.Count,
            BessUnitEnergyMwh = racks.Count > 0 ? Math.Round(racks[0].NominalCapacityKwh / 1000.0, 2) : baseWorld.PlantBessGrid.BessUnitEnergyMwh,
            BessFootprintAcres = BessSizingCatalog.ComputeFootprintAcres(totalBessPowerMw, totalBessCapMwh),
            BessUseCaseProfile = BessSizingCatalog.ClassifyUseCase(totalBessPowerMw, totalBessCapMwh),
            SystemCapacityKwh = totalEffKwh,
            SystemStoredEnergyKwh = totalStoredKwh,
            SystemAvgVoltageV = avgVolt
        };

        // Scale plant field crews cleanly up to target count.
        int maxHireableCrews = Math.Max(
            baseWorld.WorkEmergency.MaxHireablePlantCrews,
            ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(desiredTier, map.MaxPads));
        var roster = (baseWorld.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>()).ToList();
        int existingPlantCrews = roster.Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        int defaultCrews = options.Preset switch
        {
            ScenarioBuildoutPreset.FULL_48_SCALE => maxHireableCrews,
            ScenarioBuildoutPreset.MID_EXPANSION => Math.Min(maxHireableCrews, Math.Max(existingPlantCrews, 6)),
            _ => existingPlantCrews
        };
        int desiredCrews = Math.Clamp(options.TargetPlantCrewCount ?? defaultCrews, existingPlantCrews, maxHireableCrews);

        int nextCrewSlot = 1;
        while (roster.Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE) < desiredCrews)
        {
            while (roster.Any(c => string.Equals(c.CrewId, $"plant-crew-{nextCrewSlot}", StringComparison.OrdinalIgnoreCase)))
            {
                nextCrewSlot++;
            }

            string phonetic = nextCrewSlot <= PlantCrewDesignations.Length
                ? PlantCrewDesignations[nextCrewSlot - 1]
                : $"Unit {nextCrewSlot}";
            string unitCode = $"PLT-{nextCrewSlot:D2}";
            double payrollUsd = CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(
                CrewExperienceTier.WIND_TECH_2,
                map.EconomyProfile.CrewPayrollMultiplier);
            var crew = new CrewUnitState(
                CrewId: $"plant-crew-{nextCrewSlot}",
                DisplayName: $"Plant Field Crew {phonetic}",
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                EmergencyAgency: EmergencyAgencyType.NONE,
                EmergencyRole: EmergencyUnitRole.NONE,
                HomeStation: "On-Site Maintenance Bay (Admin HQ)",
                BaseEtaMin: 10,
                Status: CrewOperationalStatus.NOMINAL,
                FatiguePct: 100.0,
                CooldownTicksRemaining: 0,
                AssignedWorkOrderId: null,
                CurrentTaskSummary: "Standby: Ready for dispatch",
                WeatherWindLimitMps: 24.0,
                IsRemoteMutualAid: false,
                UnitCode: unitCode,
                ExperienceTier: CrewExperienceTier.WIND_TECH_2,
                ReadinessStage: CrewReadinessStage.DEVELOPING,
                HourlyPayrollUsd: payrollUsd);

            int insertIdx = roster.FindLastIndex(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
            if (insertIdx >= 0) roster.Insert(insertIdx + 1, crew);
            else roster.Insert(0, crew);
            nextCrewSlot++;
        }

        int finalPlantCrews = roster.Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        var updatedWork = baseWorld.WorkEmergency with
        {
            CrewRoster = roster,
            AvailableCrewSlots = finalPlantCrews,
            MaxHireablePlantCrews = maxHireableCrews
        };

        var baseInternal = baseWorld.SafeDomainInternal;
        var turbinesInternal = new Dictionary<string, TurbineInternalState>(baseInternal.SafeTurbines, StringComparer.OrdinalIgnoreCase);
        foreach (var t in turbines)
        {
            if (!turbinesInternal.ContainsKey(t.TurbineId))
            {
                turbinesInternal[t.TurbineId] = TurbineInternalState.Default;
            }
        }
        var crewBurnout = new Dictionary<string, CrewBurnoutInternalState>(baseInternal.SafeWorkEmergency.SafeCrewBurnout, StringComparer.OrdinalIgnoreCase);
        var crewExperience = new Dictionary<string, CrewExperienceInternalState>(baseInternal.SafeWorkEmergency.SafeCrewExperience, StringComparer.OrdinalIgnoreCase);
        foreach (var c in roster)
        {
            if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid)
            {
                if (!crewBurnout.ContainsKey(c.CrewId))
                {
                    crewBurnout[c.CrewId] = CrewBurnoutInternalState.Default;
                }
                if (!crewExperience.ContainsKey(c.CrewId))
                {
                    crewExperience[c.CrewId] = CrewExperienceInternalState.Default;
                }
            }
        }
        var updatedDomainInternal = baseInternal with
        {
            Turbines = turbinesInternal,
            WorkEmergency = new WorkEmergencyInternalState(crewBurnout, crewExperience)
        };

        return baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = turbines },
            PlantBessGrid = updatedPlant,
            WorkEmergency = updatedWork,
            DomainInternal = updatedDomainInternal
        };
    }

    private static List<TurbineModelPreset> ResolveEligibleBuildModels(LoadedMapBundle bundle, int substationTier)
    {
        var eligible = new List<TurbineModelPreset>();
        foreach (string modelId in bundle.Map.AvailableTurbineModels)
        {
            if (!bundle.TurbineModels.TryGetValue(modelId, out var model))
            {
                continue;
            }

            if (model.RequiredSubstationTier <= Math.Max(1, substationTier))
            {
                eligible.Add(model);
            }
        }

        if (eligible.Count == 0)
        {
            eligible.AddRange(bundle.TurbineModels.Values
                .Where(m => string.Equals(m.SiteAccessMode, bundle.Map.SiteAccessMode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(static m => m.RatedPowerMw)
                .Take(2));
        }

        // Prefer modern mid-to-large utility models for visually interesting mixed fleets.
        return eligible
            .OrderByDescending(static m => m.RatedPowerMw)
            .Take(Math.Min(3, eligible.Count))
            .ToList();
    }

    private static TurbineUnitState BuildCommissionedTurbine(
        ExpansionPadPreset pad,
        TurbineModelPreset model,
        MapPreset map,
        int index)
    {
        double oilPct = 90.0 + (index % 8);
        double gearWear = Math.Round(3.5 + (index % 5) * 0.6, 1);
        double leePct = Math.Round(3.0 + (index % 6) * 0.9, 1);
        double overallHealth = Math.Round(98.5 - (index % 6) * 0.4, 2);

        var telemetry = new TurbineComponentTelemetry(
            RotorRpm: model.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 9.6 : 12.0,
            PitchAngleDeg: 2.0,
            LeadingEdgeErosionPct: leePct,
            RotorLastServiceDay: 1,
            GearboxOilLevelPct: oilPct,
            GearboxOilTempC: 56.0 + (index % 6 * 0.7),
            GearboxOilPressureBar: 3.2,
            GearboxVibrationMmS: 1.15 + (index % 6 * 0.06),
            GearboxWearPct: gearWear,
            GearboxLastServiceDay: 1,
            GeneratorRpm: model.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 9.6 : 1490.0,
            StatorWindingTempC: 65.5 + (index % 6 * 0.6),
            MainBearingTempC: 49.5 + (index % 6 * 0.5),
            CoolingFlowPct: 97.5,
            GeneratorWearPct: 4.0 + (index % 6 * 0.6),
            GeneratorLastServiceDay: 1,
            HoldingBrakeEngaged: false,
            BrakePadWearPct: 6.0 + (index % 6 * 0.8),
            BrakeDiscTempC: 31.5,
            BrakeLastServiceDay: 1,
            YawAngleDeg: map.SiteModifiers.PrevailingWindDeg,
            YawErrorDeg: 0.4,
            CableTwistTurns: ((index % 5) - 2) * 0.12,
            TowerVibrationMmS: 0.82,
            YawWearPct: 4.0 + (index % 5 * 0.5),
            YawLastServiceDay: 1,
            SealLastServiceDay: 1,
            SmokeDetected: false,
            FireSuppressionArmed: true,
            ConverterTempC: 46.5 + (index % 6 * 0.4),
            TransformerTempC: 52.5 + (index % 6 * 0.5),
            ConverterWearPct: 3.8 + (index % 6 * 0.5),
            ConverterLastServiceDay: 1,
            NacelleAmbientTempC: Math.Max(15.0, map.EnvironmentProfile.BaselineAmbientTempC + 8.0),
            NacelleHumidityPct: 45.0,
            HeatersActive: false,
            LpsIntact: true,
            CmsLastServiceDay: 1,
            YawBrakePadDepthMm: Math.Round(18.0 - ((index % 5) * 0.3), 1),
            YawMotorTempC: Math.Round(Math.Max(18.0, map.EnvironmentProfile.BaselineAmbientTempC + 6.0), 1),
            YawBrakeLastServicedDay: 1);

        var capabilities = model.EffectiveCapabilities;
        var sensors = SensorCatalog.CreateDefaultTurbineSensors(pad.TurbineId, model.Archetype, startDay: 1, capabilities);
        var bladeHeaterMode = capabilities.HasBladeHeaterSystem ? BladeHeaterMode.AUTO : BladeHeaterMode.OFF;

        return new TurbineUnitState(
            TurbineId: pad.TurbineId,
            ModelId: model.ModelId,
            Archetype: model.Archetype,
            FeederId: pad.FeederId,
            Position: pad.Position,
            OperationalState: TurbineOperationalState.NOMINAL,
            ActivePowerMw: 0.0,
            DerateCapPct: 100.0,
            BreakerClosed: true,
            HousingSealIntegrityPct: 97.0,
            PlcHeartbeatOk: true,
            NacelleMoistureAlert: false,
            InspectedSealIntegrityPct: null,
            InspectionBoostTicksRemaining: 0,
            RotorDiameterM: model.RotorDiameterM,
            RatedPowerMw: model.RatedPowerMw,
            OverallHealthPct: overallHealth,
            WearRateMultiplier: map.ModifierProfile.LegacyAgingWearRisk,
            WindExposureTier: WindExposureTier.LEADING_EDGE,
            LastServiceDay: 1,
            LastServiceMinuteOfDay: 360,
            Telemetry: telemetry,
            Sensors: sensors,
            LastComplianceInspectionDay: (index % 6) == 5 ? 1 : 0,
            NextComplianceDueDay: Math.Min(31, 6 + ((index % 6) * 4)),
            BladeHeaterMode: bladeHeaterMode);
    }
}
