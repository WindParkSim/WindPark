using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.SnapshotProjector;

public static partial class ScadaSensorStatusBuilder
{
    private static void AppendPlantAndSiteSensors(
        List<ScadaSensorStatusItem> list,
        ScadaSnapshot snapshot,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap)
    {
        int startIndex = list.Count;
        var wx = snapshot.WeatherSite;
        var plant = snapshot.PlantBessGrid;
        long tick = snapshot.Tick;
        int day = Math.Max(1, wx.DayNumber);

        var subTel = plant.SafeSubstationTelemetry;
        bool hasPoiDlr = plant.HasPlantUpgrade("INF_TX_LINE_UPRATE");
        var plantHealthMap = SensorCatalog.EnsureAllPlantSensors(plant.SensorHealth, day, subTel.SafeRacks, includePoiDlr: hasPoiDlr)
            .ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);

        var wxHealthMap = BuildHealthMapFast(wx.SensorHealth);
        var assetsById = (plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
            .ToDictionary(static a => a.AssetId, StringComparer.OrdinalIgnoreCase);
        assetsById.TryGetValue("FDR-001", out var feederAAsset);
        assetsById.TryGetValue("FDR-002", out var feederBAsset);
        double feederAMw = snapshot.TurbineFleet.Turbines
            .Where(static t => string.Equals(t.FeederId, "FDR-001", StringComparison.OrdinalIgnoreCase))
            .Sum(static t => t.ActivePowerMw);
        double feederBMw = snapshot.TurbineFleet.Turbines
            .Where(static t => string.Equals(t.FeederId, "FDR-002", StringComparison.OrdinalIgnoreCase))
            .Sum(static t => t.ActivePowerMw);

        // --- GRID & POI SINGLE-VALUE METERS ---
        var poiLevel = plant.PlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP
            ? ScadaSensorHealthLevel.CRITICAL
            : (plant.PlantPosture == PlantPosture.CURTAILMENT_GRID_HOLD ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-POI-MW", "Grid / BESS",
            "138 kV POI Revenue Meter (MW)",
            poiLevel,
            plant.PlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP ? "TRIPPED" : "ONLINE",
            baseMs: 38, jitterMs: 9, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: plant.PoiExportMw,
            valDisplay: $"{plant.PoiExportMw:F2} MW",
            plantHealthMap));

        double gridFreqHz = plant.UtilityBlackoutActive ? 0.0 : Math.Round(60.00 + ((tick % 5 - 2) * 0.005), 2);
        list.Add(MakeSensor(
            "SUB-001-POI-HZ", "Grid / BESS",
            "138 kV POI Grid Frequency Meter",
            plant.UtilityBlackoutActive ? ScadaSensorHealthLevel.CRITICAL : ScadaSensorHealthLevel.ONLINE,
            plant.UtilityBlackoutActive ? "BLACKOUT" : "ONLINE",
            baseMs: 36, jitterMs: 8, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: gridFreqHz,
            valDisplay: $"{gridFreqHz:F2} Hz",
            plantHealthMap));

        if (hasPoiDlr)
        {
            double dlrMw = subTel.PoiDynamicLineRatingMw > 0.1
                ? subTel.PoiDynamicLineRatingMw
                : Math.Round(plant.MaxExportMw, 1);
            var dlrLevel = plant.PoiExportMw >= dlrMw * 0.95 && dlrMw > 0.1
                ? ScadaSensorHealthLevel.WARNING
                : ScadaSensorHealthLevel.ONLINE;
            list.Add(MakeSensor(
                "SUB-001-POI-DLR", "Grid / BESS",
                "138 kV POI Dynamic Line Rating (DLR)",
                dlrLevel,
                dlrLevel == ScadaSensorHealthLevel.WARNING ? "HIGH AMPACITY" : "ONLINE",
                baseMs: 42, jitterMs: 10, tick,
                owner: EngineId.PLANT_BESS_GRID,
                hostEntityId: "SUB-001",
                numericVal: dlrMw,
                valDisplay: $"{dlrMw:F1} MW",
                plantHealthMap));
        }

        // --- SINGLE-VALUE BESS SYSTEM SENSORS (STRICTLY 1 VALUE PER SENSOR) ---
        var sysCapKwh = subTel.SafeRacks.Where(static r => !r.IsEolIsolated).Sum(static r => r.EffectiveCapacityKwh);
        var sysStoredKwh = subTel.SafeRacks.Where(static r => !r.IsEolIsolated).Sum(static r => r.StoredEnergyKwh);
        list.Add(MakeSensor(
            "BES-001-SYS-CAP", "Grid / BESS",
            "BESS System Usable Capacity",
            ScadaSensorHealthLevel.ONLINE, "ONLINE",
            baseMs: 110, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: sysCapKwh,
            valDisplay: $"{sysCapKwh:N0} kWh",
            plantHealthMap));

        list.Add(MakeSensor(
            "BES-001-SYS-STORED", "Grid / BESS",
            "BESS System Stored Energy",
            ScadaSensorHealthLevel.ONLINE, "ONLINE",
            baseMs: 112, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: sysStoredKwh,
            valDisplay: $"{sysStoredKwh:N0} kWh",
            plantHealthMap));

        var bessSocLevel = subTel.SafeRacks.Count > 0 && plant.BessSocPct < 10.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.SafeRacks.Count > 0 && plant.BessSocPct < 20.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-SYS-SOC", "Grid / BESS",
            "BESS System State of Charge",
            bessSocLevel, bessSocLevel.ToString(),
            baseMs: 115, jitterMs: 20, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.BessSocPct,
            valDisplay: $"{plant.BessSocPct:F1}%",
            plantHealthMap));

        list.Add(MakeSensor(
            "BES-001-SYS-CHG-A", "Grid / BESS",
            "BESS System Charge Current",
            plant.SystemChargeCurrentA >= 12000.0 ? ScadaSensorHealthLevel.CRITICAL
                : (plant.SystemChargeCurrentA >= 9000.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
            "ONLINE",
            baseMs: 68, jitterMs: 12, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.SystemChargeCurrentA,
            valDisplay: $"{plant.SystemChargeCurrentA:F1} A",
            plantHealthMap));

        list.Add(MakeSensor(
            "BES-001-SYS-DIS-A", "Grid / BESS",
            "BESS System Discharge Current",
            plant.SystemDischargeCurrentA >= 12000.0 ? ScadaSensorHealthLevel.CRITICAL
                : (plant.SystemDischargeCurrentA >= 9000.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
            "ONLINE",
            baseMs: 70, jitterMs: 12, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.SystemDischargeCurrentA,
            valDisplay: $"{plant.SystemDischargeCurrentA:F1} A",
            plantHealthMap));

        var sysTempLevel = plant.SystemAvgTempC >= 48.0 ? ScadaSensorHealthLevel.CRITICAL
            : (plant.SystemAvgTempC >= 38.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-SYS-TEMP", "Grid / BESS",
            "BESS System Average Temperature",
            sysTempLevel, sysTempLevel.ToString(),
            baseMs: 120, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.SystemAvgTempC,
            valDisplay: $"{plant.SystemAvgTempC:F1} °C",
            plantHealthMap));

        var sysVoltLevel = plant.SystemAvgVoltageV >= 1500.0 ? ScadaSensorHealthLevel.CRITICAL
            : (plant.SystemAvgVoltageV >= 1450.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-SYS-VOLT", "Grid / BESS",
            "BESS System Average Voltage",
            sysVoltLevel, sysVoltLevel.ToString(),
            baseMs: 72, jitterMs: 14, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.SystemAvgVoltageV,
            valDisplay: $"{plant.SystemAvgVoltageV:F1} V DC",
            plantHealthMap));

        // --- 12 STRICTLY SINGLE-VALUE SENSORS PER COMMISSIONED BESS RACK (BES-101..BES-1XX) ---
        foreach (var rack in subTel.SafeRacks)
        {
            int rackNum = int.TryParse(rack.RackId.Split('-').LastOrDefault(), out int rn) ? Math.Max(1, rn - 100) : 1;
            int rackJitter = 12 + (rackNum % 5);
            int baseRackMs = 120 + (rackNum * 6);

            var rVoltLvl = rack.RackVoltageV >= 1500.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.RackVoltageV >= 1450.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-VOLT", "Grid / BESS", $"BESS Rack #{rackNum} Voltage",
                rVoltLvl, rVoltLvl.ToString(), baseRackMs, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.RackVoltageV, valDisplay: $"{rack.RackVoltageV:F1} V DC", plantHealthMap));

            var rTempLvl = rack.RackTempC >= 55.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.RackTempC >= 42.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-TEMP", "Grid / BESS", $"BESS Rack #{rackNum} Temperature",
                rTempLvl, rTempLvl.ToString(), baseRackMs + 4, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.RackTempC, valDisplay: $"{rack.RackTempC:F1} °C", plantHealthMap));

            list.Add(MakeSensor(
                $"{rack.RackId}-STORED", "Grid / BESS", $"BESS Rack #{rackNum} Stored Energy",
                ScadaSensorHealthLevel.ONLINE, rack.IsEolIsolated ? "ISOLATED" : "ONLINE", baseRackMs + 8, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.StoredEnergyKwh, valDisplay: $"{rack.StoredEnergyKwh:N0} kWh", plantHealthMap));

            var rCapLvl = rack.EffectiveCapacityKwh <= rack.NominalCapacityKwh * 0.82 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.EffectiveCapacityKwh <= rack.NominalCapacityKwh * 0.85 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CAP", "Grid / BESS", $"BESS Rack #{rackNum} Usable Capacity",
                rCapLvl, rCapLvl.ToString(), baseRackMs + 10, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.EffectiveCapacityKwh, valDisplay: $"{rack.EffectiveCapacityKwh:N0} kWh", plantHealthMap));

            list.Add(MakeSensor(
                $"{rack.RackId}-CHG-A", "Electrical", $"BESS Rack #{rackNum} Charge Current",
                rack.ChargeCurrentA >= 1350.0 ? ScadaSensorHealthLevel.CRITICAL
                    : (rack.ChargeCurrentA >= 1000.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
                "ONLINE", baseRackMs + 12, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.ChargeCurrentA, valDisplay: $"{rack.ChargeCurrentA:F1} A", plantHealthMap));

            list.Add(MakeSensor(
                $"{rack.RackId}-DIS-A", "Electrical", $"BESS Rack #{rackNum} Discharge Current",
                rack.DischargeCurrentA >= 1350.0 ? ScadaSensorHealthLevel.CRITICAL
                    : (rack.DischargeCurrentA >= 1000.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
                "ONLINE", baseRackMs + 14, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.DischargeCurrentA, valDisplay: $"{rack.DischargeCurrentA:F1} A", plantHealthMap));

            var rInvLvl = rack.DcAcInverterTempC >= 88.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.DcAcInverterTempC >= 72.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-INV-TMP", "Electrical", $"BESS Rack #{rackNum} DC/AC Converter Temp",
                rInvLvl, rInvLvl.ToString(), baseRackMs + 16, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.DcAcInverterTempC, valDisplay: $"{rack.DcAcInverterTempC:F1} °C", plantHealthMap));

            var rChgrLvl = rack.AcDcChargerTempC >= 86.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.AcDcChargerTempC >= 70.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CHGR-TMP", "Electrical", $"BESS Rack #{rackNum} AC/DC Charge Controller Temp",
                rChgrLvl, rChgrLvl.ToString(), baseRackMs + 18, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.AcDcChargerTempC, valDisplay: $"{rack.AcDcChargerTempC:F1} °C", plantHealthMap));

            var rHealthLvl = rack.IsEolIsolated || rack.CellHealthPct <= 5.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.CellHealthPct <= BessRackTelemetry.CellHealthWarningThresholdPct ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CELL-HLTH", "Grid / BESS", $"BESS Rack #{rackNum} Cell Health",
                rHealthLvl, rack.IsEolIsolated ? "EOL ISOLATED" : rHealthLvl.ToString(), baseRackMs + 20, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.CellHealthPct, valDisplay: $"{rack.CellHealthPct:F1}%", plantHealthMap));

            var rDvLvl = rack.DeltaCellMv >= 80.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.DeltaCellMv >= 45.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CELL-DV", "Grid / BESS", $"BESS Rack #{rackNum} Cell Voltage Spread",
                rDvLvl, rDvLvl.ToString(), baseRackMs + 22, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.DeltaCellMv, valDisplay: $"{rack.DeltaCellMv:F1} mV", plantHealthMap));

            var rCycLvl = rack.EquivalentChargeCycles >= 1950.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.EquivalentChargeCycles >= 1600.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CYCLES", "Grid / BESS", $"BESS Rack #{rackNum} Thermal Cycle Counter",
                rCycLvl, rCycLvl.ToString(), baseRackMs + 24, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.EquivalentChargeCycles, valDisplay: $"{rack.EquivalentChargeCycles:F0} cycles", plantHealthMap));

            var rCoolLvl = rack.CoolantFlowPct <= 30.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.CoolantFlowPct <= 60.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-COOL-FLW", "Safety", $"BESS Rack #{rackNum} Glycol Coolant Flow",
                rCoolLvl, rCoolLvl.ToString(), baseRackMs + 26, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.CoolantFlowPct, valDisplay: $"{rack.CoolantFlowPct:F0}%", plantHealthMap));
        }

        var pcsPfLevel = subTel.BessPcsPowerFactor <= 0.85 ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessPcsPowerFactor <= 0.92 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-PCS-PF", "Electrical",
            "BESS PCS Power Factor Meter",
            pcsPfLevel, pcsPfLevel.ToString(),
            baseMs: 56, jitterMs: 11, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessPcsPowerFactor,
            valDisplay: $"{subTel.BessPcsPowerFactor:F3} PF",
            plantHealthMap));

        var offGasH2Level = subTel.BessOffGasPpm >= 100.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessOffGasPpm >= 25.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-OFFGAS-H2", "Safety",
            "BESS Hydrogen (H₂) Off-Gas Detector",
            offGasH2Level, offGasH2Level == ScadaSensorHealthLevel.ONLINE ? "ARMED" : "GAS ALERT",
            baseMs: 150, jitterMs: 24, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessOffGasPpm,
            valDisplay: $"{subTel.BessOffGasPpm:F1} ppm",
            plantHealthMap));

        var offGasCoLevel = subTel.BessOffGasCoPpm >= 120.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessOffGasCoPpm >= 35.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-OFFGAS-CO", "Safety",
            "BESS Carbon Monoxide (CO) Off-Gas Detector",
            offGasCoLevel, offGasCoLevel == ScadaSensorHealthLevel.ONLINE ? "ARMED" : "GAS ALERT",
            baseMs: 154, jitterMs: 24, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessOffGasCoPpm,
            valDisplay: $"{subTel.BessOffGasCoPpm:F1} ppm",
            plantHealthMap));

        var hvacLevel = subTel.BessHvacTempC >= 42.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessHvacTempC >= 34.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-HVAC-TMP", "Safety",
            "BESS Container HVAC Supply Temp",
            hvacLevel, hvacLevel.ToString(),
            baseMs: 480, jitterMs: 65, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessHvacTempC,
            valDisplay: $"{subTel.BessHvacTempC:F1} °C",
            plantHealthMap));

        var imdLevel = subTel.BessInsulationMohm <= 25.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessInsulationMohm <= 100.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-DC-IMD", "Electrical",
            "BESS DC Insulation Resistance (IMD)",
            imdLevel, imdLevel.ToString(),
            baseMs: 195, jitterMs: 28, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessInsulationMohm,
            valDisplay: $"{subTel.BessInsulationMohm:F0} MΩ",
            plantHealthMap));

        var xfmrOilLevel = subTel.MainXfmrTopOilTempC >= 98.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.MainXfmrTopOilTempC >= 82.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-XFMR-OIL", "Electrical",
            "138 kV Main XFMR Top-Oil Temp RTD",
            xfmrOilLevel, xfmrOilLevel.ToString(),
            baseMs: 210, jitterMs: 32, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.MainXfmrTopOilTempC,
            valDisplay: $"{subTel.MainXfmrTopOilTempC:F1} °C",
            plantHealthMap));

        double xfmrWdgTempC = Math.Round(subTel.MainXfmrTopOilTempC + 9.0, 1);
        var xfmrWdgLevel = xfmrWdgTempC >= 110.0 ? ScadaSensorHealthLevel.CRITICAL
            : (xfmrWdgTempC >= 92.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-XFMR-WDG", "Electrical",
            "138 kV Main XFMR Winding Hotspot RTD",
            xfmrWdgLevel, xfmrWdgLevel.ToString(),
            baseMs: 214, jitterMs: 32, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: xfmrWdgTempC,
            valDisplay: $"{xfmrWdgTempC:F1} °C",
            plantHealthMap));

        var dgaLevel = subTel.MainXfmrDgaH2Ppm >= 300.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.MainXfmrDgaH2Ppm >= 120.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-XFMR-DGA", "Electrical",
            "138 kV Main XFMR Dissolved Gas (DGA H₂)",
            dgaLevel, dgaLevel.ToString(),
            baseMs: 1_250, jitterMs: 180, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.MainXfmrDgaH2Ppm,
            valDisplay: $"{subTel.MainXfmrDgaH2Ppm:F1} ppm",
            plantHealthMap));

        list.Add(MakeSensor(
            "SUB-001-XFMR-BUCH", "Safety",
            "138 kV Main XFMR Buchholz Gas Relay",
            subTel.MainXfmrBuchholzNormal ? ScadaSensorHealthLevel.ONLINE : ScadaSensorHealthLevel.CRITICAL,
            subTel.MainXfmrBuchholzNormal ? "NORMAL" : "TRIPPED",
            baseMs: 120, jitterMs: 20, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.MainXfmrBuchholzNormal ? 0.0 : 2.0,
            valDisplay: subTel.MainXfmrBuchholzNormal ? "NORMAL" : "TRIPPED",
            plantHealthMap));

        var sf6Level = subTel.PoiBreakerSf6PressureBar <= 5.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.PoiBreakerSf6PressureBar <= 5.5 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-BRK-SF6", "Safety",
            "138 kV Main Breaker SF₆ Gas Pressure",
            sf6Level, sf6Level.ToString(),
            baseMs: 260, jitterMs: 35, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.PoiBreakerSf6PressureBar,
            valDisplay: $"{subTel.PoiBreakerSf6PressureBar:F2} bar",
            plantHealthMap));

        var syncLevel = subTel.PoiSyncDeltaHz >= 0.50
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.PoiSyncDeltaHz >= 0.15 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-POI-SYNC", "Grid / BESS",
            "POI ANSI 25 Synchroscope Delta Hz",
            syncLevel, syncLevel == ScadaSensorHealthLevel.ONLINE ? "IN SYNC" : "OUT OF SYNC",
            baseMs: 24, jitterMs: 6, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.PoiSyncDeltaHz,
            valDisplay: $"{subTel.PoiSyncDeltaHz:F2} Hz",
            plantHealthMap));

        var poiPfLevel = subTel.PoiPowerFactor <= 0.85 ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.PoiPowerFactor <= 0.92 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-POI-PF", "Grid / BESS",
            "138 kV POI Power Factor Meter",
            poiPfLevel, poiPfLevel.ToString(),
            baseMs: 28, jitterMs: 6, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.PoiPowerFactor,
            valDisplay: $"{subTel.PoiPowerFactor:F3} PF",
            plantHealthMap));

        double poiPu = plant.UtilityBlackoutActive ? 0.0 : plant.PoiVoltagePu;
        var poiKvLevel = poiPu <= 0.90 || poiPu >= 1.10
            ? ScadaSensorHealthLevel.CRITICAL
            : (poiPu < 0.95 || poiPu > 1.05 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-POI-KV", "Grid / BESS",
            "138 kV POI Bus Voltage Sensor",
            poiKvLevel, poiPu <= 0.01 ? "DE-ENERGIZED" : poiKvLevel.ToString(),
            baseMs: 26, jitterMs: 6, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: poiPu,
            valDisplay: $"{poiPu:F3} p.u.",
            plantHealthMap));

        var faLevel = feederAAsset is not null && (feederAAsset.Faulted || feederAAsset.FireActive)
            ? ScadaSensorHealthLevel.CRITICAL
            : (feederAAsset is not null && (!feederAAsset.BreakerClosed || feederAAsset.LotoLocked) ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        string faStatus = feederAAsset?.LotoLocked == true ? "LOTO" : (feederAAsset?.BreakerClosed == false ? "OPEN" : faLevel.ToString());
        list.Add(MakeSensor(
            "FDR-001-PWR", "Electrical",
            "34.5 kV Collector Feeder A Power Meter",
            faLevel, faStatus,
            baseMs: 46, jitterMs: 10, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "FDR-001",
            numericVal: feederAMw,
            valDisplay: $"{feederAMw:F2} MW",
            plantHealthMap));

        double feederAAmps = Math.Round(feederAMw * 16.7, 1);
        list.Add(MakeSensor(
            "FDR-001-CURR", "Electrical",
            "34.5 kV Collector Feeder A Current CT",
            faLevel, faStatus,
            baseMs: 48, jitterMs: 10, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "FDR-001",
            numericVal: feederAAmps,
            valDisplay: $"{feederAAmps:F0} A",
            plantHealthMap));

        var fbLevel = feederBAsset is not null && (feederBAsset.Faulted || feederBAsset.FireActive)
            ? ScadaSensorHealthLevel.CRITICAL
            : (feederBAsset is not null && (!feederBAsset.BreakerClosed || feederBAsset.LotoLocked) ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        string fbStatus = feederBAsset?.LotoLocked == true ? "LOTO" : (feederBAsset?.BreakerClosed == false ? "OPEN" : fbLevel.ToString());
        list.Add(MakeSensor(
            "FDR-002-PWR", "Electrical",
            "34.5 kV Collector Feeder B Power Meter",
            fbLevel, fbStatus,
            baseMs: 48, jitterMs: 10, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "FDR-002",
            numericVal: feederBMw,
            valDisplay: $"{feederBMw:F2} MW",
            plantHealthMap));

        double feederBAmps = Math.Round(feederBMw * 16.7, 1);
        list.Add(MakeSensor(
            "FDR-002-CURR", "Electrical",
            "34.5 kV Collector Feeder B Current CT",
            fbLevel, fbStatus,
            baseMs: 50, jitterMs: 10, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "FDR-002",
            numericVal: feederBAmps,
            valDisplay: $"{feederBAmps:F0} A",
            plantHealthMap));

        var dc125Level = subTel.StationDcBusVoltageV <= 108.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.StationDcBusVoltageV <= 118.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-DC-125V", "Electrical",
            "Station 125 V DC Control Bus Voltage",
            dc125Level, dc125Level.ToString(),
            baseMs: 88, jitterMs: 15, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.StationDcBusVoltageV,
            valDisplay: $"{subTel.StationDcBusVoltageV:F1} V DC",
            plantHealthMap));

        bool auxDeEnergized = plant.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        double auxBusV = auxDeEnergized ? 0.0 : 480.0;
        list.Add(MakeSensor(
            "SUB-001-AUX-BUSV", "Electrical",
            "Station Auxiliary 480 V Bus Voltage",
            auxDeEnergized ? ScadaSensorHealthLevel.CRITICAL : ScadaSensorHealthLevel.ONLINE,
            auxDeEnergized ? "DE-ENERGIZED" : "ENERGIZED",
            baseMs: 84, jitterMs: 14, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: auxBusV,
            valDisplay: $"{auxBusV:F0} V AC",
            plantHealthMap));

        var dieselLevel = subTel.DieselFuelReservePct <= 12.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselFuelReservePct <= 30.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-AUX-DSL", "Grid / BESS",
            "Black-Start Diesel Fuel Level",
            dieselLevel, subTel.DieselRunState == 1 ? "RUNNING" : dieselLevel.ToString(),
            baseMs: 920, jitterMs: 110, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselFuelReservePct,
            valDisplay: $"{subTel.DieselFuelReservePct:F1}%",
            plantHealthMap));

        var dieselTempLevel = subTel.DieselTempC >= 105.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselTempC >= 96.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-DSL-TEMP", "Grid / BESS",
            "Backup Diesel Coolant Temperature",
            dieselTempLevel, dieselTempLevel.ToString(),
            baseMs: 840, jitterMs: 95, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselTempC,
            valDisplay: $"{subTel.DieselTempC:F1} °C",
            plantHealthMap));

        var dieselOilLevel = subTel.DieselRunState == 1
            ? (subTel.DieselOilPressureBar <= 1.8
                ? ScadaSensorHealthLevel.CRITICAL
                : (subTel.DieselOilPressureBar <= 2.6 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE))
            : ScadaSensorHealthLevel.ONLINE;
        list.Add(MakeSensor(
            "GEN-001-DSL-OILP", "Grid / BESS",
            "Backup Diesel Oil Pressure",
            dieselOilLevel, subTel.DieselRunState == 1 ? dieselOilLevel.ToString() : "IDLE",
            baseMs: 820, jitterMs: 90, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselOilPressureBar,
            valDisplay: $"{subTel.DieselOilPressureBar:F2} bar",
            plantHealthMap));

        var dieselRunLevel = plant.DieselFailedToStartLocked
            ? ScadaSensorHealthLevel.CRITICAL
            : ScadaSensorHealthLevel.ONLINE;
        string dieselRunLabel = subTel.DieselRunState == 1
            ? "RUN (1)"
            : (plant.DieselFailedToStartLocked ? "LOCKED (0)" : "OFF (0)");
        list.Add(MakeSensor(
            "GEN-001-DSL-RUN", "Grid / BESS",
            "Backup Diesel Run State",
            dieselRunLevel, dieselRunLabel,
            baseMs: 780, jitterMs: 80, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselRunState,
            valDisplay: subTel.DieselRunState == 1 ? "1 (RUN)" : "0 (OFF)",
            plantHealthMap));

        list.Add(MakeSensor(
            "GEN-001-DSL-HRS", "Grid / BESS",
            "Backup Diesel Runtime Hours",
            ScadaSensorHealthLevel.ONLINE, "LOGGED",
            baseMs: 960, jitterMs: 100, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselTotalRuntimeHours,
            valDisplay: $"{subTel.DieselTotalRuntimeHours:F1} hr",
            plantHealthMap));

        var dieselPwrLevel = subTel.DieselActivePowerKw >= 1480.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselActivePowerKw >= 1350.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-PWR-KW", "Electrical",
            "Backup Diesel Power Output",
            dieselPwrLevel, subTel.DieselRunState == 1 ? dieselPwrLevel.ToString() : "STANDBY",
            baseMs: 790, jitterMs: 85, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselActivePowerKw,
            valDisplay: $"{subTel.DieselActivePowerKw:F0} kW",
            plantHealthMap));

        var dieselStatorLevel = subTel.DieselStatorWindingTempC >= 128.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselStatorWindingTempC >= 110.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-STAT-TEMP", "Electrical",
            "Backup Diesel Stator Winding Temperature",
            dieselStatorLevel, dieselStatorLevel.ToString(),
            baseMs: 830, jitterMs: 90, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselStatorWindingTempC,
            valDisplay: $"{subTel.DieselStatorWindingTempC:F1} °C",
            plantHealthMap));

        var dieselVibLevel = subTel.DieselPadVibrationMms >= 7.5
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselPadVibrationMms >= 4.5 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-PAD-VIB", "Mechanical",
            "Backup Diesel Pad Vibration",
            dieselVibLevel, subTel.DieselRunState == 1 ? dieselVibLevel.ToString() : "IDLE",
            baseMs: 810, jitterMs: 90, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselPadVibrationMms,
            valDisplay: $"{subTel.DieselPadVibrationMms:F2} mm/s",
            plantHealthMap));

        var dieselOilTempLevel = subTel.DieselLubeOilTempC >= 115.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselLubeOilTempC >= 102.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-OIL-TEMP", "Mechanical",
            "Backup Diesel Lubricating Oil Temperature",
            dieselOilTempLevel, dieselOilTempLevel.ToString(),
            baseMs: 835, jitterMs: 90, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselLubeOilTempC,
            valDisplay: $"{subTel.DieselLubeOilTempC:F1} °C",
            plantHealthMap));

        var dieselFuelFlowLevel = subTel.DieselFuelFlowRateGph >= 80.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselFuelFlowRateGph >= 60.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-FUEL-FLOW", "Grid / BESS",
            "Backup Diesel Fuel Flow Rate",
            dieselFuelFlowLevel, subTel.DieselRunState == 1 ? dieselFuelFlowLevel.ToString() : "IDLE",
            baseMs: 850, jitterMs: 95, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselFuelFlowRateGph,
            valDisplay: $"{subTel.DieselFuelFlowRateGph:F1} gal/h",
            plantHealthMap));

        var dieselRpmLevel = subTel.DieselRpm >= 1980.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselRpm >= 1890.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-ENG-RPM", "Mechanical",
            "Backup Diesel Engine Speed",
            dieselRpmLevel, subTel.DieselRunState == 1 ? "SYNC" : "STOPPED",
            baseMs: 775, jitterMs: 80, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: subTel.DieselRpm,
            valDisplay: $"{subTel.DieselRpm:F0} RPM",
            plantHealthMap));

        double starterBattV = subTel.DieselStarterBatteryVoltageV > 0.0
            ? subTel.DieselStarterBatteryVoltageV
            : (plant.DieselStarterBatteryVoltageV > 0.0 ? plant.DieselStarterBatteryVoltageV : DispatchPricingPolicy.DieselStarterBatteryNominalV);
        var dieselBattLevel = starterBattV <= DispatchPricingPolicy.DieselStarterBatteryMinCrankV
            ? ScadaSensorHealthLevel.CRITICAL
            : (starterBattV <= 22.2 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "GEN-001-BATT-V", "Electrical",
            "Backup Diesel Starting Battery Voltage",
            dieselBattLevel, dieselBattLevel == ScadaSensorHealthLevel.CRITICAL ? "LOW CRANK V" : dieselBattLevel.ToString(),
            baseMs: 860, jitterMs: 90, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "GEN-001",
            numericVal: starterBattV,
            valDisplay: $"{starterBattV:F2} V DC",
            plantHealthMap));

        var ptpLevel = subTel.PtpSyncOffsetNs >= 2000.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.PtpSyncOffsetNs >= 500.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-PTP-CLK", "Grid / BESS",
            "Substation GPS/PTP Time Offset",
            ptpLevel, ptpLevel == ScadaSensorHealthLevel.ONLINE ? "LOCKED" : "DRIFT",
            baseMs: 640, jitterMs: 85, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.PtpSyncOffsetNs,
            valDisplay: $"{subTel.PtpSyncOffsetNs:F0} ns",
            plantHealthMap));

        // --- HV SWITCHYARD, BESS SECURITY CONTACTS, SEPARATE THERMAL & MOTION CAMERAS & LATERAL OT-IDS ---
        var (subSecLvl, subSecLbl, subSecNum) = MapSecurityStatus(subTel.SubstationSecurityStatus);
        list.Add(MakeSensor(
            "SUB-001-DOOR-PACS", "Security",
            "Substation Control House Door Contact",
            subSecLvl, subSecLbl,
            baseMs: 145, jitterMs: 25, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subSecNum,
            valDisplay: subSecLbl,
            plantHealthMap));

        var subThermalLvl = subTel.SubstationThermalCamMaxTempC >= 95.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.SubstationThermalCamMaxTempC >= 78.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-THRM-CAM", "Safety",
            "HV Switchyard Radiometric Thermal Camera",
            subThermalLvl,
            subThermalLvl == ScadaSensorHealthLevel.CRITICAL ? "HOT SPOT CRIT" : (subThermalLvl == ScadaSensorHealthLevel.WARNING ? "HOT SPOT" : "ONLINE"),
            baseMs: 420, jitterMs: 65, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.SubstationThermalCamMaxTempC,
            valDisplay: $"{subTel.SubstationThermalCamMaxTempC:F1} °C",
            plantHealthMap));

        var (subCamLvl, subCamLbl, subCamNum) = MapSecurityStatus(subTel.SubstationThermalCamStatus);
        list.Add(MakeSensor(
            "SUB-001-MOT-CAM", "Security",
            "HV Switchyard Perimeter Motion Detector",
            subCamLvl, subCamLbl,
            baseMs: 380, jitterMs: 55, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subCamNum,
            valDisplay: subCamLbl,
            plantHealthMap));

        var (bessSecLvl, bessSecLbl, bessSecNum) = MapSecurityStatus(subTel.BessSecurityStatus);
        list.Add(MakeSensor(
            "BES-001-CAB-TMPR", "Security",
            "BESS Enclosure Door Tamper Switch",
            bessSecLvl, bessSecLbl,
            baseMs: 165, jitterMs: 28, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: bessSecNum,
            valDisplay: bessSecLbl,
            plantHealthMap));

        var bessThermalLvl = subTel.BessThermalCamMaxTempC >= 68.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessThermalCamMaxTempC >= 50.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-THRM-CAM", "Safety",
            "BESS Yard Radiometric Thermal Camera",
            bessThermalLvl,
            bessThermalLvl == ScadaSensorHealthLevel.CRITICAL ? "HOT SPOT CRIT" : (bessThermalLvl == ScadaSensorHealthLevel.WARNING ? "HOT SPOT" : "ONLINE"),
            baseMs: 440, jitterMs: 70, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessThermalCamMaxTempC,
            valDisplay: $"{subTel.BessThermalCamMaxTempC:F1} °C",
            plantHealthMap));

        var (bessCamLvl, bessCamLbl, bessCamNum) = MapSecurityStatus(subTel.BessThermalCamStatus);
        list.Add(MakeSensor(
            "BES-001-MOT-CAM", "Security",
            "BESS Yard Perimeter Motion Detector",
            bessCamLvl, bessCamLbl,
            baseMs: 400, jitterMs: 60, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: bessCamNum,
            valDisplay: bessCamLbl,
            plantHealthMap));

        var (subIdsLvl, subIdsLbl, subIdsNum) = MapSecurityStatus(subTel.SubstationOtIdsStatus);
        list.Add(MakeSensor(
            "SUB-001-OT-IDS", "Security",
            "Substation OT-IDS Network TAP",
            subIdsLvl, subIdsLbl,
            baseMs: 95, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subIdsNum,
            valDisplay: subIdsLbl,
            plantHealthMap));

        var (bessIdsLvl, bessIdsLbl, bessIdsNum) = MapSecurityStatus(subTel.BessOtIdsStatus);
        list.Add(MakeSensor(
            "BES-001-OT-IDS", "Security",
            "BESS VLAN Lateral OT-IDS TAP",
            bessIdsLvl, bessIdsLbl,
            baseMs: 98, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: bessIdsNum,
            valDisplay: bessIdsLbl,
            plantHealthMap));

        ApplyLiveControllerMetadata(list, startIndex, systemHealthMap, DrivetrainArchetype.GEARED_DFIG);

        // --- SITE-WIDE WEATHER, METEOROLOGICAL, WILDLIFE & PERIMETER SECURITY (DECLARATIVE DESCRIPTORS, BL-135 WAVE 1B) ---
        var wxContext = new WeatherSensorContext(
            Security: wx.SafeSiteSecurity,
            IsOffshore: wx.SiteAccessMode == SiteAccessMode.OFFSHORE);
        EvaluateDescriptors(
            list,
            WeatherAndSecuritySensorDescriptors.All,
            wx,
            wxContext,
            tick,
            wxHealthMap,
            systemHealthMap,
            defaultLastServicedDay: day);
    }
}
