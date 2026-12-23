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
        TurbineModelCapabilities? capabilities)
    {
        bool isDirectDrive = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        bool includeOilDebris = capabilities is null ? true : capabilities.HasOilDebrisMonitor;
        bool includeIntakeFilter = capabilities is null ? true : capabilities.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT;
        bool includeBladeHeaters = capabilities is null ? true : capabilities.HasBladeHeaterSystem;
        bool includeActiveHvac = capabilities is not null && capabilities.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER;
        bool includeReactiveMvar = capabilities is null ? true : capabilities.ReactivePowerCapability != ReactivePowerCapability.NONE;
        bool includeYawBattery = capabilities is not null && capabilities.HasYawBackupBattery;

        var list = new List<SensorHealthRecord>
        {
            new(
                SensorId: $"{turbineId}-GEAR-SPD",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Shaft Speed Encoder ({turbineId})" : $"Gearbox Speed Encoder ({turbineId})",
                HealthPct: 96.0,
                ExpectedLifespanDays: 165,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "RPM",
                WarningThreshold: 17.5,
                CriticalThreshold: 21.0,
                StrainDescription: "Rotating Shaft Optical Encoder (~5–6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-PITCH-RES",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Blade Pitch Angle Resolver ({turbineId})",
                HealthPct: 93.0,
                ExpectedLifespanDays: 78,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: true,
                Unit: "deg",
                WarningThreshold: 45.0,
                CriticalThreshold: 80.0,
                StrainDescription: "High Cyclic Hub Pitch Strain (~2.5 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-ROTOR-ACOUST",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Rotor Acoustic Noise Monitor ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 195,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "dBA",
                WarningThreshold: 104.0,
                CriticalThreshold: 109.0,
                StrainDescription: "Nacelle-Mounted Acoustic Emission Microphone (~6–7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-CMS-VIB",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Drivetrain CMS Vibration Sensor ({turbineId})",
                HealthPct: 94.0,
                ExpectedLifespanDays: 68,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: true,
                Unit: "mm/s",
                WarningThreshold: 2.8,
                CriticalThreshold: 5.0,
                StrainDescription: "High-Vibration Drivetrain Accelerometer (~2 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-BRK-WEAR",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Rotor Holding Brake Pad Wear Sensor ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 155,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 65.0,
                CriticalThreshold: 85.0,
                StrainDescription: "Brake Caliper Pad Wear Linear Sensor (~5 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "braking",
                ControllerModuleId: $"{turbineId}-IO-BRAK"),

            new(
                SensorId: $"{turbineId}-BRK-TEMP",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Rotor Holding Brake Disc Temp RTD ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 165,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 110.0,
                CriticalThreshold: 180.0,
                StrainDescription: "High-Speed Rotor Brake Disc Infrared Pyrometer (~5–6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "braking",
                ControllerModuleId: $"{turbineId}-IO-BRAK"),

            new(
                SensorId: $"{turbineId}-OIL-LVL",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Bearing Lube Level Sensor ({turbineId})" : $"Gearbox Sump Oil Level Sensor ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 210,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 30.0,
                CriticalThreshold: 15.0,
                ThresholdIsLowerBound: true,
                StrainDescription: "Submerged Sump Oil Float Level Transmitter (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-OIL-TEMP",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Bearing Lube Temp RTD ({turbineId})" : $"Gearbox Sump Oil Temp RTD ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 230,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 72.0,
                CriticalThreshold: 88.0,
                StrainDescription: "Submerged Sump Oil Immersion RTD (~7–8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-YAW-AZIM",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Yaw Nacelle Azimuth Encoder ({turbineId})",
                HealthPct: 96.0,
                ExpectedLifespanDays: 165,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "deg",
                WarningThreshold: 360.0,
                CriticalThreshold: 360.0,
                StrainDescription: "Yaw Ring Absolute Azimuth Encoder (~5–6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-YAW-TWIST",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Yaw Cable Twist Counter ({turbineId})",
                HealthPct: 95.0,
                ExpectedLifespanDays: 135,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: true,
                Unit: "turns",
                WarningThreshold: 2.2,
                CriticalThreshold: 3.0,
                StrainDescription: "Nacelle Drop-Loop Cable Twist Limit Switch (~4.5 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-TWR-VIB",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Tower Fore-Aft Accelerometer ({turbineId})",
                HealthPct: 96.5,
                ExpectedLifespanDays: 190,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "mm/s",
                WarningThreshold: 2.5,
                CriticalThreshold: 4.5,
                StrainDescription: "Tower-Top Structural Sway Accelerometer (~6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-GND-IED",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter Ground-Fault Relay ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 320,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "mA",
                WarningThreshold: 40.0,
                CriticalThreshold: 100.0,
                StrainDescription: "Solid-State Protection IED (~10–12 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-BRK-AUX",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"MV Breaker Auxiliary Contact ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 340,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Dry-Contact MV Circuit Breaker Position Switch (~12 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-LOTO-SW",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Turbine LOTO Isolation Interlock ({turbineId})",
                HealthPct: 99.5,
                ExpectedLifespanDays: 365,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Keyed LOTO Lock-Out Safety Interlock Contact (~12 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-STAT-RTD",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Generator Stator Winding RTD ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 280,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 92.0,
                CriticalThreshold: 105.0,
                StrainDescription: "Embedded Stator Slot Platinum RTD (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-MBRG-RTD",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Main Shaft Bearing Temp RTD ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 260,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 72.0,
                CriticalThreshold: 88.0,
                StrainDescription: "Main Rotor Bearing Outer-Race RTD (~8–9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-GEN-COOL",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Generator Cooling Loop Flow ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 230,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 65.0,
                CriticalThreshold: 40.0,
                ThresholdIsLowerBound: true,
                StrainDescription: "Generator Air/Glycol Cooling Manifold Flow Sensor (~7–8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-GEN-RPM",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Generator Shaft Speed Tachometer ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 240,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "RPM",
                WarningThreshold: 1850.0,
                CriticalThreshold: 2100.0,
                StrainDescription: "High-Speed Generator Shaft Optical Tachometer (~8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-CONV-TMP",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter IGBT Junction Temp RTD ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 260,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 78.0,
                CriticalThreshold: 95.0,
                StrainDescription: "Converter IGBT Power-Stack Thermal Probe (~8–9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-SMOKE-OPT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Optical Smoke Detector ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Photoelectric Nacelle Smoke Chamber (~10 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-FIRE-TMP",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Fire Thermal Detector ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 310,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 55.0,
                CriticalThreshold: 80.0,
                StrainDescription: "Rate-of-Rise Fire Suppression Thermal Probe (~10 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-MOIST-PRB",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Relative Humidity Sensor ({turbineId})",
                HealthPct: 96.0,
                ExpectedLifespanDays: 185,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "% RH",
                WarningThreshold: 78.0,
                CriticalThreshold: 92.0,
                StrainDescription: "Capacitive Relative Humidity Hygrometer (~6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-NAC-ENV",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Bay Ambient Temp Probe ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 270,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 45.0,
                CriticalThreshold: 65.0,
                StrainDescription: "Nacelle Bay Ambient Thermal Transmitter (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-BASE-DOOR",
                HostEntityId: turbineId,
                Category: "Security",
                DisplayName: $"Tower Base Door Contact ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 310,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Tower Base Entry Door Balanced Magnetic Switch (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-HATCH-TMPR",
                HostEntityId: turbineId,
                Category: "Security",
                DisplayName: $"Nacelle Roof Hatch Tamper Switch ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 310,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Nacelle Roof Skylight Maintenance Hatch Tamper Contact (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-LADDER-PIR",
                HostEntityId: turbineId,
                Category: "Security",
                DisplayName: $"Tower Ladder PIR Motion Sensor ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Tower Interior Ladder-Well Infrared Motion Detector (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-NAC-PIR",
                HostEntityId: turbineId,
                Category: "Security",
                DisplayName: $"Nacelle Interior PIR Motion Sensor ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Nacelle Deck Interior Infrared Motion Detector (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-LPS-MON",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Lightning Protection Continuity Sensor ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 260,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Lightning Down-Conductor Grounding Continuity Sensor (~8–9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "cms",
                ControllerModuleId: $"{turbineId}-RTU-CMS"),

            new(
                SensorId: $"{turbineId}-HEAT-RLY",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Blade Anti-Ice Heater Relay Status ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 280,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 2.0,
                CriticalThreshold: 3.0,
                StrainDescription: "Blade Anti-Ice Thermal Element Contactor Auxiliary Contact (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-NAC-ANEM",
                HostEntityId: turbineId,
                Category: "Weather",
                DisplayName: $"Nacelle Ultrasonic Anemometer ({turbineId})",
                HealthPct: 91.0,
                ExpectedLifespanDays: 45,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: true,
                Unit: "m/s",
                WarningThreshold: 14.0,
                CriticalThreshold: 22.0,
                StrainDescription: "High Mechanical Rotor-Wash Wind Strain (~45d short service life)",
                RecommendedServiceIntervalDays: 120,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-CONV-DC",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter DC-Link Bus Voltage ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 290,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "V DC",
                WarningThreshold: 1220.0,
                CriticalThreshold: 1280.0,
                StrainDescription: "High-Voltage DC-Link Bus Voltage Transducer (~9–10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-CONV-PF",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Grid-Side Inverter Power Factor ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "PF",
                WarningThreshold: 0.92,
                CriticalThreshold: 0.85,
                ThresholdIsLowerBound: true,
                StrainDescription: "3-Phase Grid Inverter Power-Factor Transducer (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-CONV-SYNC",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Grid-Side ANSI 25 Sync Delta Hz ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "Hz",
                WarningThreshold: 0.25,
                CriticalThreshold: 0.60,
                StrainDescription: "ANSI 25 Grid Synchroscope Slip-Frequency Relay (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-CONV-COOL",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter Liquid-Cooling Loop Temp ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 240,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 68.0,
                CriticalThreshold: 82.0,
                StrainDescription: "IGBT Glycol Liquid-Cooling Thermal Loop RTD (~8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-PAD-XFMR",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Pad-Mount GSU Transformer Top-Oil RTD ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 320,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 82.0,
                CriticalThreshold: 96.0,
                StrainDescription: "34.5kV Pad-Mount Transformer Top-Oil RTD (~11 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-GEN-PHASES",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Stator Winding Phase Spread Delta ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 280,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 8.0,
                CriticalThreshold: 15.0,
                StrainDescription: "Tri-Phase Stator Winding Balance RTD Bridge (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-GEN-BRG-DE",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Generator Drive-End Bearing RTD ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 220,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 82.0,
                CriticalThreshold: 95.0,
                StrainDescription: "Generator Drive-End Bearing Temperature RTD (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-GEN-BRG-NDE",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Generator Non-Drive-End Bearing RTD ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 220,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 80.0,
                CriticalThreshold: 92.0,
                StrainDescription: "Generator Non-Drive-End Bearing Temperature RTD (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-OIL-DEBRIS",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Bearing Grease Wear Debris ({turbineId})" : $"Gearbox Oil Ferrous Wear Debris ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 195,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "ppm",
                WarningThreshold: 65.0,
                CriticalThreshold: 120.0,
                StrainDescription: "Inductive Ferrous Wear Particle Counter (~6–7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-OIL-FILT-DP",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Bearing Lube Filter ΔP ({turbineId})" : $"Gearbox Oil Filter Diff Pressure ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 210,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "bar",
                WarningThreshold: 1.6,
                CriticalThreshold: 2.4,
                StrainDescription: "Inline Oil Filtration Differential-Pressure Transmitter (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-PITCH-ASYM",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Per-Blade Pitch Encoder Asymmetry B1/B2/B3 ({turbineId})",
                HealthPct: 95.0,
                ExpectedLifespanDays: 95,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: true,
                Unit: "deg Δ",
                WarningThreshold: 1.5,
                CriticalThreshold: 3.0,
                StrainDescription: "Rotating Hub 3-Blade Optical Pitch Comparator (~3 mo high-cycle life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-PITCH-RESV",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Emergency Pitch Backup Reserve ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 210,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 75.0,
                CriticalThreshold: 55.0,
                ThresholdIsLowerBound: true,
                StrainDescription: "Hub Pitch Nitrogen Accumulator / Ultracap Emergency Feather Reserve (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-BLD-STRAIN",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Blade Root Fiber-Optic Strain Gauge ({turbineId})",
                HealthPct: 94.5,
                ExpectedLifespanDays: 105,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: true,
                Unit: "µε",
                WarningThreshold: 1400.0,
                CriticalThreshold: 1900.0,
                StrainDescription: "Cyclic Flapwise/Edgewise Blade Root Fiber-Bragg Strain Array (~3.5 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-LPS-CNT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Lightning Protection (LPS) Strike Counter ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 365,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "strikes",
                WarningThreshold: 3.0,
                CriticalThreshold: 6.0,
                StrainDescription: "Tower-Base Inductive Down-Conductor Lightning Impulse Counter (~12 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "cms",
                ControllerModuleId: $"{turbineId}-RTU-CMS"),

            new(
                SensorId: $"{turbineId}-AIR-FILT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Intake Air Filter ΔP Monitor ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 230,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "Pa",
                WarningThreshold: 220.0,
                CriticalThreshold: 340.0,
                StrainDescription: "Nacelle Louver Intake Differential Pressure & Dust/Smoke Fouling Sensor (~7–8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            // BL-033: Synchronized FAA/ICAO Aviation Obstruction Lighting Strobe (~300d lifespan)
            new(
                SensorId: $"{turbineId}-AVIA-LGT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"FAA/ICAO Aviation Obstruction Beacon ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "status",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Synchronized Red/White Nacelle Aviation Strobe & Photocell (~10 mo service life; 48h FAA repair grace)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "cms",
                ControllerModuleId: $"{turbineId}-RTU-CMS"),

            // BL-063: Electro-Thermal Blade Heater Cumulative Runtime Hour Meter (heater-equipped models only)
            new(
                SensorId: $"{turbineId}-HTR-HRS",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Blade Heater Runtime Hours ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 330,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "hr",
                WarningThreshold: 720.0,
                CriticalThreshold: 1440.0,
                StrainDescription: "Blade Anti-Ice Contactor Cumulative Runtime Hour Meter (~11 mo service life)",
                RecommendedServiceIntervalDays: 90,
                ComponentKey: "cms",
                ControllerModuleId: $"{turbineId}-RTU-CMS"),

            // BL-064: Active Nacelle HVAC Chiller Runtime Hour Meter (ACTIVE_HVAC_CHILLER models only)
            new(
                SensorId: $"{turbineId}-HVAC-HRS",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle HVAC Chiller Runtime Hours ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 330,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "hr",
                WarningThreshold: 720.0,
                CriticalThreshold: 1440.0,
                StrainDescription: "Active Nacelle Chiller Compressor Runtime Hour Meter (~11 mo service life)",
                RecommendedServiceIntervalDays: 90,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            // BL-072: Converter Reactive Power Output Transducer (MVAr, reactive-capable models only)
            new(
                SensorId: $"{turbineId}-CONV-MVAR",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter Reactive Power Output ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 320,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "MVAr",
                WarningThreshold: 3.5,
                CriticalThreshold: 5.5,
                StrainDescription: "Grid-Side Converter Reactive Power / STATCOM Transducer (~10–11 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            // BL-126: Blade Ice Accretion Detector (all turbines)
            new(
                SensorId: $"{turbineId}-ICE-DET",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Blade Ice Accretion Detector ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 260,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 25.0,
                CriticalThreshold: 60.0,
                StrainDescription: "Capacitive Blade-Surface Ice Accretion Probe (~8–9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            // BL-126: Nacelle Yaw Heading Error Sensor (all turbines)
            new(
                SensorId: $"{turbineId}-YAW-ERR",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Nacelle Yaw Heading Error Sensor ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 220,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "deg",
                WarningThreshold: 20.0,
                CriticalThreshold: 35.0,
                StrainDescription: "Nacelle Vane-to-Azimuth Yaw Misalignment Comparator (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            // BL-126: Nacelle Intake Louver Damper Position Feedback Switch (non-passive-vent models)
            new(
                SensorId: $"{turbineId}-DAMP-POS",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Intake Louver Damper Position ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 280,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Intake Louver Actuator End-Switch Position Sensor (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            // BL-126: Active Nacelle HVAC Chiller Run/Status Contact (ACTIVE_HVAC_CHILLER models only)
            new(
                SensorId: $"{turbineId}-HVAC-RUN",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle HVAC Chiller Run Status ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 290,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 2.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Active Nacelle Chiller Compressor Contactor Run-Status Auxiliary Contact (~9–10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            // BL-074: External Yaw Control Storm Backup Battery SoC Monitor (equipped/retrofitted models only)
            new(
                SensorId: $"{turbineId}-YAW-BATT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Yaw Backup Battery State of Charge ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 35.0,
                CriticalThreshold: 15.0,
                ThresholdIsLowerBound: true,
                StrainDescription: "External Storm Yaw Backup Battery Pack BMS SoC Monitor (~10 mo service life)",
                RecommendedServiceIntervalDays: 90,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN")
        };

        if (!includeOilDebris)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-OIL-DEBRIS", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeIntakeFilter)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-AIR-FILT", StringComparison.OrdinalIgnoreCase)
                || s.SensorId.EndsWith("-DAMP-POS", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeBladeHeaters)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-HTR-HRS", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeActiveHvac)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-HVAC-HRS", StringComparison.OrdinalIgnoreCase)
                || s.SensorId.EndsWith("-HVAC-RUN", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeReactiveMvar)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-CONV-MVAR", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeYawBattery)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-YAW-BATT", StringComparison.OrdinalIgnoreCase));
        }

        return list;
    }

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
