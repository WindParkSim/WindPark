using System.Collections.Concurrent;
using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

public static partial class SensorCatalog
{
    public const int RebootDurationTicks = 3;
    public const double DegradedHealthWarningPct = 25.0;

    /// <summary>
    /// Resolves a canonical equipment component/subsystem key to its operator-facing display label
    /// used in WP-TAB-SENSORS component filtering and equipment detail navigation.
    /// </summary>
    public static string ResolveComponentDisplay(string? componentKey)
    {
        if (string.IsNullOrWhiteSpace(componentKey)) return "General";
        return componentKey.Trim().ToLowerInvariant() switch
        {
            // Turbine detail components (matches TurbineDetailWindow rows)
            "drivetrain" => "Drivetrain & Lubrication",
            "rotor" => "Rotor, Blades & Pitch",
            "generator" => "Generator & Stator",
            "braking" => "Rotor Holding Brake",
            "yaw" => "Yaw, Tower & Fire",
            "seal" => "Nacelle Structure",
            "converter" => "Converter, XFMR & PLC",
            "cms" => "CMS, Heaters & LPS",

            // BESS & Switchyard / Substation components (for future BESS & Substation detail dialogs)
            "bess-bank" => "BESS Bank & BMS",
            "bess-racks" => "BESS Cell Racks",
            "bess-pcs" => "BESS PCS & Isolation",
            "bess-safety" => "BESS Thermal & Off-Gas",
            "substation-xfmr" => "138 kV Main Transformer",
            "substation-poi" => "Switchyard & POI",
            "mv-feeder" => "MV Collector Feeders",
            "station-aux" => "Station Aux & Sync",
            "diesel-gen" => "Backup Diesel Generator",

            // Site Meteorological & Civil Access components (for future Weather/Site detail dialogs)
            "site-wind" => "Wind Profiling",
            "site-atmo" => "Atmosphere & Icing",
            "site-roads" => "Access Roads & Drainage",

            // Industrial Physical Security & OT Cybersecurity components (BL-024)
            "perimeter-pids" => "Perimeter PIDS, Radar & Seismic",
            "site-gates" => "Entry Gates PACS",
            "admin-security" => "Admin HQ Access & Intrusion",
            "substation-security" => "Switchyard Security & Thermal Cam",
            "bess-security" => "BESS Security & Thermal Cam",
            "ot-cybersecurity" => "OT Network Cybersecurity IDS",

            _ => componentKey.Trim()
        };
    }

    public static IReadOnlyList<SensorHealthRecord> CreateDefaultTurbineSensors(
        string turbineId,
        DrivetrainArchetype archetype,
        int startDay = 1) =>
        CreateDefaultTurbineSensors(turbineId, archetype, startDay, capabilities: null);

    public static int CountTurbineSensors(
        DrivetrainArchetype archetype,
        TurbineModelCapabilities? capabilities = null) =>
        CreateDefaultTurbineSensors("TUR-000", archetype, 1, capabilities).Count;

    public static IReadOnlyList<SensorHealthRecord> CreateDefaultTurbineSensors(
        string turbineId,
        DrivetrainArchetype archetype,
        int startDay,
        TurbineModelCapabilities? capabilities) =>
        TurbineSensorDescriptors.CreateDefaultHealthRecords(turbineId, archetype, startDay, capabilities);

    private sealed record CachedTurbineSensorTemplate(
        IReadOnlyList<SensorHealthRecord> Defaults,
        Dictionary<string, SensorHealthRecord> ById);

    private static readonly ConcurrentDictionary<(string TurbineId, DrivetrainArchetype Archetype, int CapsMask), CachedTurbineSensorTemplate> CachedTurbineTemplates = new();

    private static int ComputeCapabilitiesMask(TurbineModelCapabilities? capabilities)
    {
        if (capabilities is null) return -1;
        int mask = 0;
        if (capabilities.HasOilDebrisMonitor) mask |= 1 << 0;
        if (capabilities.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT) mask |= 1 << 1;
        if (capabilities.HasBladeHeaterSystem) mask |= 1 << 2;
        if (capabilities.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER) mask |= 1 << 3;
        if (capabilities.ReactivePowerCapability != ReactivePowerCapability.NONE) mask |= 1 << 4;
        if (capabilities.HasYawBackupBattery) mask |= 1 << 5;
        if (capabilities.HasSpinnerLidarPack) mask |= 1 << 6;
        if (capabilities.HasHeatedSonicAnemometer) mask |= 1 << 7;
        if (capabilities.CoolingArchitecture is { } cool)
        {
            if (cool.HasFactoryCoolerTop) mask |= 1 << 8;
            if (cool.ConverterCoolingKind == ConverterCoolingKind.LIQUID_GLYCOL_LOOP) mask |= 1 << 9;
            if (cool.GearboxCoolingKind != GearboxCoolingKind.NONE) mask |= 1 << 10;
        }
        return mask;
    }

    private static CachedTurbineSensorTemplate GetOrCreateDefaultTemplate(
        string turbineId,
        DrivetrainArchetype archetype,
        TurbineModelCapabilities? capabilities)
    {
        string normalizedId = turbineId.ToUpperInvariant();
        int capsMask = ComputeCapabilitiesMask(capabilities);
        return CachedTurbineTemplates.GetOrAdd((normalizedId, archetype, capsMask), static (key, caps) =>
        {
            var defaults = CreateDefaultTurbineSensors(key.TurbineId, key.Archetype, startDay: 1, capabilities: caps);
            var byId = new Dictionary<string, SensorHealthRecord>(defaults.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < defaults.Count; i++)
            {
                byId[defaults[i].SensorId] = defaults[i];
            }
            return new CachedTurbineSensorTemplate(defaults, byId);
        }, capabilities);
    }

    /// <summary>
    /// Ensures all canonical turbine sensors exist without overwriting existing persisted health records
    /// (preserving forward-compatibility when loading older save slots and backfilling missing ComponentKey values).
    /// </summary>
    public static List<SensorHealthRecord> EnsureAllTurbineSensors(
        IReadOnlyList<SensorHealthRecord>? existing,
        string turbineId,
        DrivetrainArchetype archetype,
        int startDay = 1,
        TurbineModelCapabilities? capabilities = null)
    {
        if (existing is { Count: > 0 })
        {
            var template = GetOrCreateDefaultTemplate(turbineId, archetype, capabilities);
            return EnsureSensorsMergedFast(existing, template.Defaults, template.ById, startDay);
        }

        return EnsureSensorsMerged(existing, CreateDefaultTurbineSensors(turbineId, archetype, startDay, capabilities));
    }
}
