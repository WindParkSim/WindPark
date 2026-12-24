using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.SnapshotProjector;

public static partial class ScadaSensorStatusBuilder
{
    private static void AppendTurbineSensors(
        List<ScadaSensorStatusItem> list,
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap)
    {
        var wx = snapshot.WeatherSite;
        long tick = snapshot.Tick;
        int day = Math.Max(1, wx.DayNumber);
        var tel = unit.SafeTelemetry;
        string uid = unit.TurbineId;

        var healthMap = BuildHealthMapFast(unit.Sensors);
        bool converterCommsLost = !unit.PlcHeartbeatOk
            || (systemHealthMap.TryGetValue($"{uid}-converter-electrical", out var convHealth)
                && convHealth is SupervisionHealthState.WATCHDOG_FAULT or SupervisionHealthState.COMMS_LOSS);

        double localWind = wx.TurbineWindSamples.TryGetValue(uid, out var sample)
            ? sample.EffectiveWindSpeedMps
            : wx.FreeStreamWindSpeedMps;

        var turbineContext = new TurbineSensorContext(
            TurbineId: uid,
            IsDirectDrive: unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS,
            Telemetry: tel,
            SecurityPacs: unit.SafeSecurityPacs,
            Controllers: TurbineControllerIds.For(uid),
            LocalWindMps: localWind,
            ConverterCommsLost: converterCommsLost,
            HealthMap: healthMap,
            Capabilities: null,
            IsCatalogCreation: false);

        EvaluateDescriptors(
            list,
            TurbineSensorDescriptors.All,
            unit,
            turbineContext,
            tick,
            healthMap,
            systemHealthMap,
            turbineArchetype: unit.Archetype,
            defaultLastServicedDay: day);
    }
}
