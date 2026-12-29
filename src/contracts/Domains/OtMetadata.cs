using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Single-source builders for SCADA alarm metadata tuples (<c>controllerModuleId</c>, <c>sensorId</c>,
/// and canonical parenthetical <c>sensorSource</c> strings) so engines never triple-type IDs or drift display names.
/// </summary>
public static class OtMetadata
{
    public static Dictionary<string, string> ForController(
        ControllerModuleDefinition def,
        string? readingDisplay = null,
        string? workOrderId = null,
        bool isLoto = false,
        IEnumerable<KeyValuePair<string, string>>? extra = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        return BuildControllerDict(
            def.ControllerModuleId,
            def.DisplayName,
            readingDisplay,
            workOrderId,
            isLoto,
            extra);
    }

    public static Dictionary<string, string> ForController(
        string controllerModuleId,
        string? displayNameOverride = null,
        DrivetrainArchetype turbineArchetype = DrivetrainArchetype.GEARED_DFIG,
        string? readingDisplay = null,
        string? workOrderId = null,
        bool isLoto = false,
        IEnumerable<KeyValuePair<string, string>>? extra = null)
    {
        if (string.IsNullOrWhiteSpace(controllerModuleId))
        {
            throw new ArgumentException("Controller module ID is required.", nameof(controllerModuleId));
        }

        string id = controllerModuleId.Trim();
        string displayName = !string.IsNullOrWhiteSpace(displayNameOverride)
            ? displayNameOverride.Trim()
            : (ControllerModuleCatalog.ResolveByModuleId(id, turbineArchetype)?.DisplayName ?? id);

        return BuildControllerDict(id, displayName, readingDisplay, workOrderId, isLoto, extra);
    }

    public static Dictionary<string, string> ForSensor(
        string sensorId,
        string controllerModuleId,
        string? sensorDisplayName = null,
        DrivetrainArchetype turbineArchetype = DrivetrainArchetype.GEARED_DFIG,
        string? readingDisplay = null,
        string? workOrderId = null,
        bool isLoto = false,
        IEnumerable<KeyValuePair<string, string>>? extra = null)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            throw new ArgumentException("Sensor ID is required.", nameof(sensorId));
        }

        if (string.IsNullOrWhiteSpace(controllerModuleId))
        {
            throw new ArgumentException("Controller module ID is required.", nameof(controllerModuleId));
        }

        string sid = sensorId.Trim();
        string cid = controllerModuleId.Trim();
        string displayName = !string.IsNullOrWhiteSpace(sensorDisplayName)
            ? sensorDisplayName.Trim()
            : (TryResolveSensorDisplayName(sid, turbineArchetype) ?? sid);

        var dict = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sensorId"] = sid,
            ["controllerModuleId"] = cid,
            ["sensorSource"] = $"{displayName} ({sid})"
        };

        AppendOptionalFields(dict, readingDisplay, workOrderId, isLoto, extra);
        return dict;
    }

    /// <summary>
    /// Resolves the canonical <c>DisplayName</c> of any Tier-4 sensor directly from the descriptor catalogs.
    /// </summary>
    public static string? TryResolveSensorDisplayName(
        string? sensorId,
        DrivetrainArchetype turbineArchetype = DrivetrainArchetype.GEARED_DFIG)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return null;
        }

        string canonical = sensorId.Trim();

        if (PlantAndBessSensorDescriptors.TryGetBySensorId(canonical, out var plantBase)
            && plantBase is SensorDescriptor<PlantBessGridState, PlantSensorContext> plantDesc)
        {
            return string.IsNullOrWhiteSpace(plantDesc.DisplayName) ? null : plantDesc.DisplayName;
        }

        if (WeatherAndSecuritySensorDescriptors.TryGetBySensorId(canonical, out var wxBase)
            && wxBase is SensorDescriptor<WeatherSiteState, WeatherSensorContext> wxDesc)
        {
            return string.IsNullOrWhiteSpace(wxDesc.DisplayName) ? null : wxDesc.DisplayName;
        }

        if (TurbineSensorDescriptors.TryGetBySensorId(canonical, out var turbineBase)
            && turbineBase is SensorDescriptor<TurbineUnitState, TurbineSensorContext> turbineDesc)
        {
            if (!string.IsNullOrWhiteSpace(turbineDesc.DisplayName))
            {
                return turbineDesc.DisplayName;
            }

            if (turbineDesc.ResolveDisplayName is not null)
            {
                bool isDirectDrive = turbineArchetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
                var ctx = new TurbineSensorContext(
                    TurbineId: string.Empty,
                    IsDirectDrive: isDirectDrive,
                    Telemetry: null!,
                    SecurityPacs: null!,
                    Controllers: null!,
                    LocalWindMps: 0.0,
                    ConverterCommsLost: false,
                    HealthMap: null,
                    Capabilities: null,
                    IsCatalogCreation: true);
                return turbineDesc.ResolveDisplayName(null!, ctx);
            }
        }

        int lastDash = canonical.IndexOf('-', 4);
        if (canonical.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase) && lastDash > 0)
        {
            string rackId = canonical[..lastDash];
            string suffix = canonical[(lastDash + 1)..];
            foreach (var rackDesc in PlantAndBessSensorDescriptors.BessRackSensors)
            {
                if (string.Equals(rackDesc.Key, suffix, StringComparison.OrdinalIgnoreCase))
                {
                    if (rackDesc.ResolveDisplayName is not null)
                    {
                        var ctx = BessRackSensorContext.Create(rackId);
                        return rackDesc.ResolveDisplayName(null!, ctx);
                    }

                    return rackDesc.DisplayName;
                }
            }
        }

        return null;
    }

    private static Dictionary<string, string> BuildControllerDict(
        string controllerModuleId,
        string displayName,
        string? readingDisplay,
        string? workOrderId,
        bool isLoto,
        IEnumerable<KeyValuePair<string, string>>? extra)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["controllerModuleId"] = controllerModuleId,
            ["sensorSource"] = $"{displayName} ({controllerModuleId})"
        };

        AppendOptionalFields(dict, readingDisplay, workOrderId, isLoto, extra);
        return dict;
    }

    private static void AppendOptionalFields(
        Dictionary<string, string> dict,
        string? readingDisplay,
        string? workOrderId,
        bool isLoto,
        IEnumerable<KeyValuePair<string, string>>? extra)
    {
        if (!string.IsNullOrWhiteSpace(readingDisplay))
        {
            dict["readingDisplay"] = readingDisplay.Trim();
        }

        if (!string.IsNullOrWhiteSpace(workOrderId))
        {
            dict["workOrderId"] = workOrderId.Trim();
        }

        if (isLoto)
        {
            dict["isLoto"] = "true";
        }

        if (extra is not null)
        {
            foreach (var kv in extra)
            {
                dict[kv.Key] = kv.Value;
            }
        }
    }
}
