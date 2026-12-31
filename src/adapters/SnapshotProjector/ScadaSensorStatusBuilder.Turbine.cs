using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.SnapshotProjector;

public static partial class ScadaSensorStatusBuilder
{
    private static TurbineSensorContext BuildTurbineContext(
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        IReadOnlyDictionary<string, SensorHealthRecord>? healthMap,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap)
    {
        var wx = snapshot.WeatherSite;
        var tel = unit.SafeTelemetry;
        string uid = unit.TurbineId;
        var controllers = TurbineControllerIds.For(uid);

        bool converterCommsLost = !unit.PlcHeartbeatOk
            || (systemHealthMap.TryGetValue(controllers.PlcConv, out var convHealth)
                && convHealth is SupervisionHealthState.WATCHDOG_FAULT or SupervisionHealthState.COMMS_LOSS);

        double localWind = wx.TurbineWindSamples.TryGetValue(uid, out var sample)
            ? sample.EffectiveWindSpeedMps
            : wx.FreeStreamWindSpeedMps;

        return new TurbineSensorContext(
            TurbineId: uid,
            IsDirectDrive: unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS,
            Telemetry: tel,
            SecurityPacs: unit.SafeSecurityPacs,
            Controllers: controllers,
            LocalWindMps: localWind,
            ConverterCommsLost: converterCommsLost,
            HealthMap: healthMap,
            Capabilities: null,
            IsCatalogCreation: false,
            PrecomputedSensorIds: TurbineSensorIds.For(uid),
            RawSensors: unit.Sensors);
    }

    private static bool IsTurbineParentLoto(TurbineUnitState unit) =>
        unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE
        || unit.LotoLocked;

    private static void AppendTurbineSensors(
        List<ScadaSensorStatusItem> list,
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap)
    {
        long tick = snapshot.Tick;
        int day = Math.Max(1, snapshot.WeatherSite.DayNumber);
        var healthMap = BuildHealthMapFast(unit.Sensors);
        var turbineContext = BuildTurbineContext(snapshot, unit, healthMap, systemHealthMap);

        EvaluateDescriptors(
            list,
            TurbineSensorDescriptors.All,
            unit,
            turbineContext,
            tick,
            healthMap,
            systemHealthMap,
            turbineArchetype: unit.Archetype,
            defaultLastServicedDay: day,
            parentAssetLotoLocked: IsTurbineParentLoto(unit));
    }

    private static bool TryBuildSingleTurbineSensor(
        ScadaSnapshot snapshot,
        string canonicalSensorId,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap,
        ref Dictionary<string, TurbineUnitState>? lazyTurbinesById,
        out ScadaSensorStatusItem? sensor)
    {
        sensor = null;
        int secondDash = canonicalSensorId.IndexOf('-', 4);
        if (secondDash <= 4 || secondDash >= canonicalSensorId.Length - 1)
        {
            return false;
        }

        string turbineId = canonicalSensorId[..secondDash];
        var turbines = snapshot.TurbineFleet.Turbines;
        if (lazyTurbinesById is null)
        {
            lazyTurbinesById = new Dictionary<string, TurbineUnitState>(turbines.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < turbines.Count; i++)
            {
                lazyTurbinesById.TryAdd(turbines[i].TurbineId, turbines[i]);
            }
        }
        if (!lazyTurbinesById.TryGetValue(turbineId, out var unit))
        {
            return false;
        }

        if (!TurbineSensorDescriptors.TryGetBySensorId(canonicalSensorId, out var rawDesc)
            || rawDesc is not SensorDescriptor<TurbineUnitState, TurbineSensorContext> descriptor)
        {
            return false;
        }

        var healthMap = BuildHealthMapFast(unit.Sensors);
        var turbineContext = BuildTurbineContext(snapshot, unit, healthMap, systemHealthMap);
        if (!descriptor.CheckInstalled(unit, turbineContext))
        {
            return false;
        }

        sensor = EvaluateSingleDescriptor(
            descriptor,
            unit,
            turbineContext,
            snapshot.Tick,
            healthMap,
            systemHealthMap,
            turbineArchetype: unit.Archetype,
            defaultLastServicedDay: Math.Max(1, snapshot.WeatherSite.DayNumber),
            parentAssetLotoLocked: IsTurbineParentLoto(unit));
        return true;
    }

    private static void SampleTurbineNumericReadings(
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap,
        Func<string, int, bool> shouldSample,
        Action<string, float> onSample)
    {
        IReadOnlyDictionary<string, SensorHealthRecord>? lazyHealthMap = null;
        var turbineContext = BuildTurbineContext(snapshot, unit, healthMap: null, systemHealthMap);
        SampleDescriptors(
            TurbineSensorDescriptors.All,
            unit,
            turbineContext,
            unit.Sensors,
            ref lazyHealthMap,
            systemHealthMap,
            unit.Archetype,
            shouldSample,
            onSample);
    }
}
