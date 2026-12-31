using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

public enum BreakerControlPowerState
{
    ENERGIZED,
    UNPOWERED,
    SENSOR_FAULT
}

public sealed record BreakerControlPowerResult(
    BreakerControlPowerState State,
    string BackingSensorId,
    string ControllerModuleId,
    string ReadingDisplay,
    string Reason);

/// <summary>
/// Single source of truth for sensor-verified remote breaker control power (BL-133, BL-120, BL-127).
/// Shared between PlantBessGridEngine (interlock enforcement) and WindPark.UI (Switchyard lamp LEDs).
/// </summary>
public static class BreakerControlPowerEvaluator
{
    public const double IslandedBessDropoutMinSocPct = 8.0;
    public const double IslandedBessCutInMinSocPct = 10.0;

    /// <summary>
    /// Canonical islanded BESS control-power SoC hysteresis threshold:
    /// 10.0% to cut in, holding down to 8.0% once actively feeding BESS_ISLANDED_PCS.
    /// </summary>
    public static double GetIslandedBessMinSocPct(AuxBusSource currentSource) =>
        currentSource == AuxBusSource.BESS_ISLANDED_PCS
            ? IslandedBessDropoutMinSocPct
            : IslandedBessCutInMinSocPct;
    public static BreakerControlPowerResult Evaluate(
        string assetId,
        PlantBessGridState plant,
        IReadOnlyDictionary<string, SupervisionHealthState>? controllerHealth = null)
    {
        ArgumentNullException.ThrowIfNull(plant);
        string id = (assetId ?? string.Empty).Trim().ToUpperInvariant();

        if (string.Equals(id, "UPS-001", StringComparison.OrdinalIgnoreCase))
        {
            if (IsSensorOrControllerFaulted(plant, "UPS-001-OUT-V", "UPS-001-PLC", controllerHealth, out string faultReason))
            {
                return new(BreakerControlPowerState.SENSOR_FAULT, "UPS-001-OUT-V", "UPS-001-PLC", "COMMS_LOSS", faultReason);
            }

            bool live = plant.IsUpsBuilt
                && plant.UpsOperatingMode != AuxUnitOperatingMode.IDLE_OFF
                && plant.UpsChargePct > 0.1
                && plant.UpsEnergizeTicksRemaining == 0
                && plant.UpsOutputVoltageV >= 100.0;
            return live
                ? new(BreakerControlPowerState.ENERGIZED, "UPS-001-OUT-V", "UPS-001-PLC", $"{plant.UpsOutputVoltageV:F1} V DC", "Verified 125 V DC UPS output.")
                : new(BreakerControlPowerState.UNPOWERED, "UPS-001-OUT-V", "UPS-001-PLC", "0.0 V DC",
                    !plant.IsUpsBuilt ? "UPS-001 is not built."
                        : (plant.UpsOperatingMode == AuxUnitOperatingMode.IDLE_OFF ? "UPS-001 is in Idle / Off."
                            : (plant.UpsEnergizeTicksRemaining > 0 ? "UPS-001 inverter output stabilizing."
                                : "UPS-001 battery depleted (0%).")));
        }

        if (string.Equals(id, "GEN-001", StringComparison.OrdinalIgnoreCase))
        {
            if (IsSensorOrControllerFaulted(plant, "GEN-001-OUT-V", "GEN-001-RTU-AUX", controllerHealth, out string faultReason))
            {
                return new(BreakerControlPowerState.SENSOR_FAULT, "GEN-001-OUT-V", "GEN-001-RTU-AUX", "COMMS_LOSS", faultReason);
            }

            bool live = plant.IsDieselBuilt
                && (plant.DieselOutputVoltageV >= 400.0 || plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR);
            return live
                ? new(BreakerControlPowerState.ENERGIZED, "GEN-001-OUT-V", "GEN-001-RTU-AUX", $"{Math.Max(480.0, plant.DieselOutputVoltageV):F0} V AC", "Verified 480 V AC generator output.")
                : new(BreakerControlPowerState.UNPOWERED, "GEN-001-OUT-V", "GEN-001-RTU-AUX", "0 V AC",
                    !plant.IsDieselBuilt ? "GEN-001 is not built."
                        : (plant.DieselSpoolUpTicksRemaining > 0 ? "GEN-001 cranking and synchronizing."
                            : "GEN-001 output voltage is 0 V AC."));
        }

        if (string.Equals(id, "BES-001", StringComparison.OrdinalIgnoreCase))
        {
            if (IsSensorOrControllerFaulted(plant, "BES-001-SYS-VOLT", "BES-001-PLC-BMS", controllerHealth, out string faultReason))
            {
                return new(BreakerControlPowerState.SENSOR_FAULT, "BES-001-SYS-VOLT", "BES-001-PLC-BMS", "COMMS_LOSS", faultReason);
            }

            double minBessSoc = GetIslandedBessMinSocPct(plant.AuxBusSource);
            bool live = plant.BessCapacityMwh > 0.01 && plant.BessSocPct > minBessSoc && !plant.BessThermalLockoutActive;
            double dcV = plant.SystemAvgVoltageV > 100.0 ? plant.SystemAvgVoltageV : 1215.0 + (plant.BessSocPct * 2.15);
            return live
                ? new(BreakerControlPowerState.ENERGIZED, "BES-001-SYS-VOLT", "BES-001-PLC-BMS", $"{dcV:F0} V DC", $"Verified BESS DC bank voltage (SoC > {minBessSoc:F0}%).")
                : new(BreakerControlPowerState.UNPOWERED, "BES-001-SYS-VOLT", "BES-001-PLC-BMS", "LOW / LOCK",
                    plant.BessCapacityMwh <= 0.01 ? "BESS is not built."
                        : (plant.BessThermalLockoutActive ? "BESS thermal lockout active." : $"BESS SoC <= {minBessSoc:F0}%."));
        }

        if (string.Equals(id, "BES-AUX", StringComparison.OrdinalIgnoreCase))
        {
            if (IsSensorOrControllerFaulted(plant, "BES-001-SYS-VOLT", "BES-001-PLC-BMS", controllerHealth, out string bmsFault))
            {
                return new(BreakerControlPowerState.SENSOR_FAULT, "BES-001-SYS-VOLT", "BES-001-PLC-BMS", "COMMS_LOSS", bmsFault);
            }
            if (IsSensorOrControllerFaulted(plant, "ATS-001-BUS-V", "ATS-001-PLC", controllerHealth, out string atsFault))
            {
                return new(BreakerControlPowerState.SENSOR_FAULT, "ATS-001-BUS-V", "ATS-001-PLC", "COMMS_LOSS", atsFault);
            }

            double minAuxBessSoc = GetIslandedBessMinSocPct(plant.AuxBusSource);
            bool bessLive = plant.BessCapacityMwh > 0.01 && plant.BessSocPct > minAuxBessSoc && !plant.BessThermalLockoutActive;
            bool auxLive = plant.IsAtsBuilt && plant.AtsBusVoltageV >= 100.0 && plant.AuxBusSource != AuxBusSource.DE_ENERGIZED;
            return (bessLive || auxLive)
                ? new(BreakerControlPowerState.ENERGIZED, "BES-001-SYS-VOLT", "BES-001-PLC-BMS", bessLive ? "DC LIVE" : "AUX LIVE", "BES-AUX isolator control power verified.")
                : new(BreakerControlPowerState.UNPOWERED, "BES-001-SYS-VOLT", "BES-001-PLC-BMS", "0 V", "Neither BESS DC bank nor ATS-001 aux bus is energized.");
        }

        if (string.Equals(id, "ATS-001", StringComparison.OrdinalIgnoreCase))
        {
            if (IsSensorOrControllerFaulted(plant, "ATS-001-BUS-V", "ATS-001-PLC", controllerHealth, out string faultReason))
            {
                return new(BreakerControlPowerState.SENSOR_FAULT, "ATS-001-BUS-V", "ATS-001-PLC", "COMMS_LOSS", faultReason);
            }

            bool inputLive = HasAnyLiveAtsInput(plant);
            return inputLive
                ? new(BreakerControlPowerState.ENERGIZED, "ATS-001-BUS-V", "ATS-001-PLC", "INPUT LIVE", "Upstream source is feeding ATS-001 terminals.")
                : new(BreakerControlPowerState.UNPOWERED, "ATS-001-BUS-V", "ATS-001-PLC", "0 V", "No live upstream source feeding ATS-001.");
        }

        // SUB-001, FDR-001..FDR-008, and all other downstream breakers strictly verify ATS-001-BUS-V (zero 0 V stopgap).
        if (IsSensorOrControllerFaulted(plant, "ATS-001-BUS-V", "ATS-001-PLC", controllerHealth, out string downFault))
        {
            return new(BreakerControlPowerState.SENSOR_FAULT, "ATS-001-BUS-V", "ATS-001-PLC", "COMMS_LOSS", downFault);
        }

        bool busLive = plant.IsAtsBuilt && plant.AtsBusVoltageV >= 100.0 && plant.AuxBusSource != AuxBusSource.DE_ENERGIZED;
        return busLive
            ? new(BreakerControlPowerState.ENERGIZED, "ATS-001-BUS-V", "ATS-001-PLC", $"{plant.AtsBusVoltageV:F0} V", $"Verified via ATS-001 ({plant.AuxBusSource}).")
            : new(BreakerControlPowerState.UNPOWERED, "ATS-001-BUS-V", "ATS-001-PLC", "0 V",
                !plant.IsAtsBuilt
                    ? "ATS-001 is not built (0 V control power)."
                    : "ATS-001 auxiliary bus is unpowered (0 V).");
    }

    public static bool HasAnyLiveAtsInput(PlantBessGridState plant)
    {
        var assets = plant.ElectricalAssets;
        static ElectricalAssetState? Find(IReadOnlyList<ElectricalAssetState>? list, string id) =>
            list?.FirstOrDefault(a => string.Equals(a.AssetId, id, StringComparison.OrdinalIgnoreCase));

        var ups = Find(assets, "UPS-001");
        bool upsIn = plant.IsUpsBuilt
            && ups is { BreakerClosed: true, LotoLocked: false, Faulted: false, FireActive: false }
            && plant.UpsOperatingMode != AuxUnitOperatingMode.IDLE_OFF
            && plant.UpsChargePct > 0.1
            && plant.UpsEnergizeTicksRemaining == 0
            && plant.UpsOutputVoltageV >= 100.0;

        var gen = Find(assets, "GEN-001");
        bool genIn = plant.IsDieselBuilt
            && gen is { BreakerClosed: true, LotoLocked: false, Faulted: false, FireActive: false }
            && (plant.DieselOutputVoltageV >= 400.0 || plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR);

        var sub = Find(assets, "SUB-001");
        bool gridIn = plant.SubstationTier >= 1
            && !plant.UtilityBlackoutActive
            && sub is { BreakerClosed: true, LotoLocked: false, Faulted: false, FireActive: false };

        var bes = Find(assets, "BES-001");
        var besAux = Find(assets, "BES-AUX");
        bool besAuxOk = besAux is null || (besAux.BreakerClosed && !besAux.LotoLocked && !besAux.Faulted && !besAux.FireActive);
        double minAtsBessSoc = GetIslandedBessMinSocPct(plant.AuxBusSource);
        bool bessIn = plant.BessCapacityMwh > 0.01
            && plant.BessSocPct > minAtsBessSoc
            && !plant.BessThermalLockoutActive
            && (plant.BessPcsMode == BessPcsMode.ISLANDED_BLACK_START || plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS)
            && bes is { BreakerClosed: true, LotoLocked: false, Faulted: false, FireActive: false }
            && besAuxOk;

        return upsIn || genIn || gridIn || bessIn;
    }

    private static bool IsSensorOrControllerFaulted(
        PlantBessGridState plant,
        string sensorId,
        string controllerModuleId,
        IReadOnlyDictionary<string, SupervisionHealthState>? controllerHealth,
        out string reason)
    {
        if (controllerHealth is not null
            && controllerHealth.TryGetValue(controllerModuleId, out var ctrlState)
            && ctrlState is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT)
        {
            reason = $"{sensorId} ({controllerModuleId}) {ctrlState}. Fail-safe breaker CLOSE blocked.";
            return true;
        }

        var sensors = plant.SensorHealth;
        if (sensors is not null)
        {
            for (int i = 0; i < sensors.Count; i++)
            {
                var s = sensors[i];
                if (string.Equals(s.SensorId, sensorId, StringComparison.OrdinalIgnoreCase)
                    && (s.HardwareFaultActive || s.SoftGlitchActive || s.RebootTicksRemaining > 0))
                {
                    string cause = s.HardwareFaultActive ? "HARDWARE_FAULT" : (s.RebootTicksRemaining > 0 ? "REBOOTING" : "COMMS_LOSS");
                    reason = $"{sensorId} ({controllerModuleId}) {cause}. Fail-safe breaker CLOSE blocked.";
                    return true;
                }
            }
        }

        reason = string.Empty;
        return false;
    }
}
