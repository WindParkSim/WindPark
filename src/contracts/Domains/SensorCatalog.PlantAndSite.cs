using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

public static partial class SensorCatalog
{
    public static IReadOnlyList<SensorHealthRecord> CreateDefaultWeatherSensors(int startDay = 1) =>
    [
        new(
            SensorId: "MET-001-ANEM-90",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Met Mast #1 Hub Wind Speed (90m)",
            HealthPct: 92.0,
            ExpectedLifespanDays: 52,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: true,
            Unit: "m/s",
            WarningThreshold: 14.0,
            CriticalThreshold: 22.0,
            StrainDescription: "Exposed 90m Ultrasonic Wind Speed Sensor (~50d short service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-VANE-90",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Met Mast #1 Hub Wind Direction Vane",
            HealthPct: 95.0,
            ExpectedLifespanDays: 85,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: true,
            Unit: "deg",
            WarningThreshold: 360.0,
            CriticalThreshold: 360.0,
            StrainDescription: "Exposed 90m Potentiometric Wind Direction Vane (~85d service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-ANEM-40",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Met Mast #1 Lower Wind Speed (40m)",
            HealthPct: 95.0,
            ExpectedLifespanDays: 68,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: true,
            Unit: "m/s",
            WarningThreshold: 14.0,
            CriticalThreshold: 22.0,
            StrainDescription: "Exposed 40m Lower Mast Anemometer (~65d service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-002-LIDAR",
            HostEntityId: "MET-002",
            Category: "Weather",
            DisplayName: "Site LiDAR Mean Wind Speed Profiler",
            HealthPct: 98.0,
            ExpectedLifespanDays: 225,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "m/s",
            WarningThreshold: 14.0,
            CriticalThreshold: 22.0,
            StrainDescription: "Optical Doppler Mean Wind Speed Profiler (~7–8 mo service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-002-RTU"),

        new(
            SensorId: "MET-002-GUST",
            HostEntityId: "MET-002",
            Category: "Weather",
            DisplayName: "Site LiDAR Peak Wind Gust Sensor",
            HealthPct: 98.0,
            ExpectedLifespanDays: 225,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "m/s",
            WarningThreshold: 18.0,
            CriticalThreshold: 26.0,
            StrainDescription: "High-Rate Optical Doppler Peak Gust Channel (~7–8 mo service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-002-RTU"),

        new(
            SensorId: "MET-001-TEMP",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Site Ambient Air Temperature Probe",
            HealthPct: 99.0,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 35.0,
            CriticalThreshold: 45.0,
            StrainDescription: "Aspirated Meteorological Platinum RTD (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-BARO",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Site Barometric Pressure Sensor",
            HealthPct: 99.0,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "hPa",
            WarningThreshold: 985.0,
            CriticalThreshold: 965.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Silicon-Diaphragm Barometric Pressure Transducer (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-HUMID",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Site Relative Humidity Hygrometer",
            HealthPct: 98.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "%",
            WarningThreshold: 88.0,
            CriticalThreshold: 96.0,
            StrainDescription: "Aspirated Capacitive Relative Humidity Hygrometer (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-DENS",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Site Air Density Transmitter",
            HealthPct: 99.0,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "kg/m³",
            WarningThreshold: 1.05,
            CriticalThreshold: 0.95,
            ThresholdIsLowerBound: true,
            StrainDescription: "Met-Tower Air Density Telemetry Channel (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-AVIAN-RDR",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Avian / Raptor Surveillance Radar",
            HealthPct: 98.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "% density",
            WarningThreshold: 55.0,
            CriticalThreshold: 85.0,
            StrainDescription: "X-Band Vertical & Horizontal Avian Migration Radar (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-BAT-DET",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Ultrasonic Acoustic Bat Detector",
            HealthPct: 97.5,
            ExpectedLifespanDays: 210,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "% activity",
            WarningThreshold: 55.0,
            CriticalThreshold: 85.0,
            StrainDescription: "Nacelle-Height Ultrasonic Echolocation Microphone Array (~7 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-002-ICE",
            HostEntityId: "MET-002",
            Category: "Weather",
            DisplayName: "Ultrasonic Rime-Ice Detector",
            HealthPct: 96.0,
            ExpectedLifespanDays: 145,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: true,
            Unit: "% risk",
            WarningThreshold: 30.0,
            CriticalThreshold: 70.0,
            StrainDescription: "Heated Exposed Vibrating Probe (~5 mo service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-002-RTU"),

        new(
            SensorId: "MET-001-RAIN",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Tipping-Bucket Rain Gauge",
            HealthPct: 97.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "mm/h",
            WarningThreshold: 5.0,
            CriticalThreshold: 12.0,
            StrainDescription: "Mechanical Tipping-Bucket Collector (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "CLV-001-FLOOD",
            HostEntityId: "CLV-001",
            Category: "Weather",
            DisplayName: "South Culvert Flood Water Depth Sensor",
            HealthPct: 97.0,
            ExpectedLifespanDays: 190,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "mm",
            WarningThreshold: 200.0,
            CriticalThreshold: 350.0,
            StrainDescription: "Culvert Water-Depth Ultrasonic Level Sensor (~6 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-roads",
            ControllerModuleId: "CLV-001-RTU"),

        // Onshore Perimeter Security (Terrain-Obscured West & East Fences: PIDS + Radar + Buried Seismic)
        new(
            SensorId: "FNC-001-PIDS",
            HostEntityId: "FNC-001",
            Category: "Security",
            DisplayName: "West Fence Fiber-Optic PIDS",
            HealthPct: 97.5,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Fence-Mounted Fiber Vibration PIDS (West Boundary, -280m, 560m) (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-001-PIDS-PNL"),

        new(
            SensorId: "FNC-001-RADAR",
            HostEntityId: "FNC-001",
            Category: "Security",
            DisplayName: "West Perimeter Surveillance Radar",
            HealthPct: 98.0,
            ExpectedLifespanDays: 270,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Terrain-Penetrating Perimeter Doppler Radar (West Boundary, -280m, 560m) (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-001-PIDS-PNL"),

        new(
            SensorId: "FNC-001-SEISMIC",
            HostEntityId: "FNC-001",
            Category: "Security",
            DisplayName: "West Fence Buried Seismic Array",
            HealthPct: 98.5,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Buried 0.6m Geophone Tunneling Detector (West Boundary, -280m, 560m) (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-001-PIDS-PNL"),

        new(
            SensorId: "FNC-002-PIDS",
            HostEntityId: "FNC-002",
            Category: "Security",
            DisplayName: "East Fence Fiber-Optic PIDS",
            HealthPct: 97.5,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Fence-Mounted Fiber Vibration PIDS (East Boundary, 1640m, 600m) (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-002-PIDS-PNL"),

        new(
            SensorId: "FNC-002-RADAR",
            HostEntityId: "FNC-002",
            Category: "Security",
            DisplayName: "East Perimeter Surveillance Radar",
            HealthPct: 98.0,
            ExpectedLifespanDays: 270,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Terrain-Penetrating Perimeter Doppler Radar (East Boundary, 1640m, 600m) (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-002-PIDS-PNL"),

        new(
            SensorId: "FNC-002-SEISMIC",
            HostEntityId: "FNC-002",
            Category: "Security",
            DisplayName: "East Fence Buried Seismic Array",
            HealthPct: 98.5,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Buried 0.6m Geophone Tunneling Detector (East Boundary, 1640m, 600m) (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-002-PIDS-PNL"),

        // High Foot-Traffic South & North Entry Gates + Admin HQ Security + Lateral OT-IDS Core
        new(
            SensorId: "GAT-001-PACS",
            HostEntityId: "GAT-001",
            Category: "Security",
            DisplayName: "South Entry Gate Contact Sensor",
            HealthPct: 98.0,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Main Entry Gate Magnetic Position Contact (South Boundary, 520m, -340m) (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-gates",
            ControllerModuleId: "GAT-001-PACS-PNL"),

        new(
            SensorId: "GAT-002-PACS",
            HostEntityId: "GAT-002",
            Category: "Security",
            DisplayName: "North Service Gate Contact Sensor",
            HealthPct: 98.0,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "North Utility Gate Magnetic Position Contact (North Boundary, 620m, 1480m) (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-gates",
            ControllerModuleId: "GAT-001-PACS-PNL"),

        new(
            SensorId: "ADM-001-PACS",
            HostEntityId: "ADM-001",
            Category: "Security",
            DisplayName: "Admin HQ Main Door Contact Sensor",
            HealthPct: 99.0,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Exterior Main Door Balanced Magnetic Contact (South-Central, 520m, -180m) (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "admin-security",
            ControllerModuleId: "ADM-001-PACS-PNL"),

        new(
            SensorId: "ADM-001-BIOM",
            HostEntityId: "ADM-001",
            Category: "Security",
            DisplayName: "Admin HQ Biometric Access Reader",
            HealthPct: 99.0,
            ExpectedLifespanDays: 310,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Hardened Biometric Entry Reader (Blocks ~95% Unauthorized Entry While Online, 520m, -180m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "admin-security",
            ControllerModuleId: "ADM-001-PACS-PNL"),

        new(
            SensorId: "ADM-001-GLASS",
            HostEntityId: "ADM-001",
            Category: "Security",
            DisplayName: "Admin HQ Acoustic Glass-Break Array",
            HealthPct: 99.0,
            ExpectedLifespanDays: 350,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Perimeter Glazing Acoustic Shatter Sensor (South-Central, 520m, -180m) (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "admin-security",
            ControllerModuleId: "ADM-001-PACS-PNL"),

        new(
            SensorId: "ADM-001-OT-IDS",
            HostEntityId: "ADM-001",
            Category: "Security",
            DisplayName: "Admin SCADA Core Lateral OT-IDS Probe",
            HealthPct: 99.5,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Passive Deep-Packet OT Network Intrusion Probe (SCADA Core Switch, 520m, -180m)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "ot-cybersecurity",
            ControllerModuleId: "ADM-001-IDS-GW")
    ];

    /// <summary>
    /// Ensures all canonical site weather sensors exist without overwriting existing persisted health records
    /// (preserving forward-compatibility when loading older save slots).
    /// </summary>
    public static List<SensorHealthRecord> EnsureAllWeatherSensors(IReadOnlyList<SensorHealthRecord>? existing, int startDay = 1) =>
        EnsureSensorsMerged(existing, CreateDefaultWeatherSensors(startDay));

    public static IReadOnlyList<SensorHealthRecord> CreateDefaultPlantSensors(int startDay = 1) =>
    [
        new(
            SensorId: "SUB-001-POI-MW",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "138 kV POI Revenue Meter (MW)",
            HealthPct: 99.0,
            ExpectedLifespanDays: 360,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "MW",
            WarningThreshold: 22.0,
            CriticalThreshold: 28.0,
            StrainDescription: "Substation Control-House Active Power Revenue Meter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        new(
            SensorId: "SUB-001-POI-HZ",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "138 kV POI Grid Frequency Meter",
            HealthPct: 99.5,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "Hz",
            WarningThreshold: 60.20,
            CriticalThreshold: 60.50,
            StrainDescription: "Substation Precision Grid Frequency Transducer (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        // --- SINGLE-VALUE BESS SYSTEM SENSORS (STRICTLY 1 VALUE PER SENSOR) ---
        new(
            SensorId: "BES-001-SYS-CAP",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Usable Capacity",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "kWh",
            WarningThreshold: 0.0,
            CriticalThreshold: 0.0,
            StrainDescription: "Master BMS Aggregated Usable Rack Capacity Channel (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-STORED",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Stored Energy",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "kWh",
            WarningThreshold: 0.0,
            CriticalThreshold: 0.0,
            StrainDescription: "Master BMS Aggregated Stored Energy Channel (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-SOC",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System State of Charge",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "%",
            WarningThreshold: 20.0,
            CriticalThreshold: 10.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Master BMS Coulomb-Counted System SoC Channel (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-CHG-A",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Charge Current",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "A",
            WarningThreshold: 9000.0,
            CriticalThreshold: 12000.0,
            StrainDescription: "Hall-Effect Main DC Bus Charge Shunt (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-DIS-A",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Discharge Current",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "A",
            WarningThreshold: 9000.0,
            CriticalThreshold: 12000.0,
            StrainDescription: "Hall-Effect Main DC Bus Discharge Shunt (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-TEMP",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Average Temperature",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 38.0,
            CriticalThreshold: 48.0,
            StrainDescription: "Master BMS Rack Thermal Averaging Channel (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-VOLT",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Average Voltage",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "V DC",
            WarningThreshold: 1450.0,
            CriticalThreshold: 1500.0,
            StrainDescription: "Main DC Bus Voltage Transducer (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-PCS-PF",
            HostEntityId: "BES-001",
            Category: "Electrical",
            DisplayName: "BESS PCS Power Factor Meter",
            HealthPct: 98.5,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "PF",
            WarningThreshold: 0.92,
            CriticalThreshold: 0.85,
            ThresholdIsLowerBound: true,
            StrainDescription: "PCS AC-Side Power Factor Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-pcs",
            ControllerModuleId: "BES-001-PLC-PCS"),

        new(
            SensorId: "BES-001-OFFGAS-H2",
            HostEntityId: "BES-001",
            Category: "Safety",
            DisplayName: "BESS Hydrogen (H₂) Off-Gas Detector",
            HealthPct: 99.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "ppm",
            WarningThreshold: 25.0,
            CriticalThreshold: 100.0,
            StrainDescription: "Electrochemical Hydrogen Early Venting Detector (~8 mo calibration)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-safety",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-OFFGAS-CO",
            HostEntityId: "BES-001",
            Category: "Safety",
            DisplayName: "BESS Carbon Monoxide (CO) Off-Gas Detector",
            HealthPct: 99.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "ppm",
            WarningThreshold: 35.0,
            CriticalThreshold: 120.0,
            StrainDescription: "Electrochemical Carbon Monoxide Thermal Venting Detector (~8 mo calibration)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-safety",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-HVAC-TMP",
            HostEntityId: "BES-001",
            Category: "Safety",
            DisplayName: "BESS Container HVAC Supply Temp",
            HealthPct: 97.0,
            ExpectedLifespanDays: 210,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 34.0,
            CriticalThreshold: 42.0,
            StrainDescription: "Container Glycol Chiller Supply Temperature RTD (~7 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-safety",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-DC-IMD",
            HostEntityId: "BES-001",
            Category: "Electrical",
            DisplayName: "BESS DC Insulation Resistance (IMD)",
            HealthPct: 99.0,
            ExpectedLifespanDays: 350,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "MΩ",
            WarningThreshold: 100.0,
            CriticalThreshold: 25.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Active DC Ground-Isolation Relay (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-pcs",
            ControllerModuleId: "BES-001-PLC-PCS"),

        // --- SUBSTATION, SWITCHYARD, FEEDERS & BLACK-START AUX (STRICTLY SINGLE-VALUE) ---
        new(
            SensorId: "SUB-001-XFMR-OIL",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "138 kV Main XFMR Top-Oil Temp RTD",
            HealthPct: 98.5,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 82.0,
            CriticalThreshold: 98.0,
            StrainDescription: "Main Step-Up Transformer Top-Oil Immersion RTD (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-xfmr",
            ControllerModuleId: "SUB-001-RTU-XFMR"),

        new(
            SensorId: "SUB-001-XFMR-WDG",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "138 kV Main XFMR Winding Hotspot RTD",
            HealthPct: 98.5,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 92.0,
            CriticalThreshold: 110.0,
            StrainDescription: "Main Step-Up Transformer Fiber-Optic Winding Hotspot RTD (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-xfmr",
            ControllerModuleId: "SUB-001-RTU-XFMR"),

        new(
            SensorId: "SUB-001-XFMR-DGA",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "138 kV Main XFMR Dissolved Gas (DGA H₂)",
            HealthPct: 98.0,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "ppm",
            WarningThreshold: 120.0,
            CriticalThreshold: 300.0,
            StrainDescription: "Online Dissolved Hydrogen Gas Analyzer (~10 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "substation-xfmr",
            ControllerModuleId: "SUB-001-RTU-XFMR"),

        new(
            SensorId: "SUB-001-XFMR-BUCH",
            HostEntityId: "SUB-001",
            Category: "Safety",
            DisplayName: "138 kV Main XFMR Buchholz Gas Relay",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Conservator Tank Buchholz Gas Accumulation Trip Relay (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-xfmr",
            ControllerModuleId: "SUB-001-RTU-XFMR"),

        new(
            SensorId: "SUB-001-BRK-SF6",
            HostEntityId: "SUB-001",
            Category: "Safety",
            DisplayName: "138 kV Main Breaker SF₆ Gas Pressure",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "bar",
            WarningThreshold: 5.5,
            CriticalThreshold: 5.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "HV Circuit-Breaker SF₆ Density Transmitter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        new(
            SensorId: "SUB-001-POI-SYNC",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "POI ANSI 25 Synchroscope Delta Hz",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "Hz",
            WarningThreshold: 0.15,
            CriticalThreshold: 0.50,
            StrainDescription: "Substation ANSI 25 Sync-Check Slip Frequency Relay (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        new(
            SensorId: "SUB-001-POI-PF",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "138 kV POI Power Factor Meter",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "PF",
            WarningThreshold: 0.92,
            CriticalThreshold: 0.85,
            ThresholdIsLowerBound: true,
            StrainDescription: "Substation 138 kV Interconnection Power Factor Meter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        // BL-126: 138 kV POI Bus Voltage p.u. Transducer
        new(
            SensorId: "SUB-001-POI-KV",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "138 kV POI Bus Voltage Sensor",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "p.u.",
            WarningThreshold: 0.95,
            CriticalThreshold: 0.90,
            ThresholdIsLowerBound: true,
            StrainDescription: "138 kV POI Capacitive Voltage Transformer (CVT) Bus Voltmeter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        new(
            SensorId: "FDR-001-PWR",
            HostEntityId: "FDR-001",
            Category: "Electrical",
            DisplayName: "34.5 kV Collector Feeder A Power Meter",
            HealthPct: 98.0,
            ExpectedLifespanDays: 310,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "MW",
            WarningThreshold: 18.0,
            CriticalThreshold: 24.0,
            StrainDescription: "34.5kV Collector Feeder A Active Power Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "mv-feeder",
            ControllerModuleId: "FDR-001-IED"),

        new(
            SensorId: "FDR-001-CURR",
            HostEntityId: "FDR-001",
            Category: "Electrical",
            DisplayName: "34.5 kV Collector Feeder A Current CT",
            HealthPct: 98.5,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "A",
            WarningThreshold: 320.0,
            CriticalThreshold: 450.0,
            StrainDescription: "34.5kV Collector Feeder A Current Transformer (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "mv-feeder",
            ControllerModuleId: "FDR-001-IED"),

        new(
            SensorId: "FDR-002-PWR",
            HostEntityId: "FDR-002",
            Category: "Electrical",
            DisplayName: "34.5 kV Collector Feeder B Power Meter",
            HealthPct: 98.0,
            ExpectedLifespanDays: 310,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "MW",
            WarningThreshold: 18.0,
            CriticalThreshold: 24.0,
            StrainDescription: "34.5kV Collector Feeder B Active Power Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "mv-feeder",
            ControllerModuleId: "FDR-002-IED"),

        new(
            SensorId: "FDR-002-CURR",
            HostEntityId: "FDR-002",
            Category: "Electrical",
            DisplayName: "34.5 kV Collector Feeder B Current CT",
            HealthPct: 98.5,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "A",
            WarningThreshold: 320.0,
            CriticalThreshold: 450.0,
            StrainDescription: "34.5kV Collector Feeder B Current Transformer (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "mv-feeder",
            ControllerModuleId: "FDR-002-IED"),

        new(
            SensorId: "SUB-001-DC-125V",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "Station 125 V DC Control Bus Voltage",
            HealthPct: 99.0,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "V DC",
            WarningThreshold: 118.0,
            CriticalThreshold: 108.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Control-House Protection Relay 125 V DC Bus Voltmeter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        // BL-126: Station Auxiliary 480 V AC Bus Voltage Sensor
        new(
            SensorId: "SUB-001-AUX-BUSV",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "Station Auxiliary 480 V Bus Voltage",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "V AC",
            WarningThreshold: 430.0,
            CriticalThreshold: 100.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Station Service 480 V AC Auxiliary Bus Potential Transformer (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-AUX-DSL",
            HostEntityId: "GEN-001",
            Category: "Grid / BESS",
            DisplayName: "Black-Start Diesel Fuel Level",
            HealthPct: 98.0,
            ExpectedLifespanDays: 260,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "%",
            WarningThreshold: 30.0,
            CriticalThreshold: 12.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Standby Generator Ultrasonic Fuel Tank Level Probe (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-DSL-TEMP",
            HostEntityId: "GEN-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Coolant Temperature",
            HealthPct: 98.0,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 96.0,
            CriticalThreshold: 105.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Backup Diesel Engine Jacket Coolant RTD (~10 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-DSL-OILP",
            HostEntityId: "GEN-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Oil Pressure",
            HealthPct: 98.0,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "bar",
            WarningThreshold: 2.6,
            CriticalThreshold: 1.8,
            ThresholdIsLowerBound: true,
            StrainDescription: "Backup Diesel Lube Oil Gallery Pressure Transducer (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-DSL-RUN",
            HostEntityId: "GEN-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Run State",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 99.0,
            CriticalThreshold: 99.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Backup Diesel Auxiliary Run Contact (1 = Running, 0 = Off) (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-DSL-HRS",
            HostEntityId: "GEN-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Runtime Hours",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "hr",
            WarningThreshold: 999999.0,
            CriticalThreshold: 999999.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Backup Diesel Engine Cumulative Hour Meter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-PWR-KW",
            HostEntityId: "GEN-001",
            Category: "Electrical",
            DisplayName: "Backup Diesel Power Output",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "kW",
            WarningThreshold: 1350.0,
            CriticalThreshold: 1480.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Generator Output Wattmeter Transducer (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-STAT-TEMP",
            HostEntityId: "GEN-001",
            Category: "Electrical",
            DisplayName: "Backup Diesel Stator Winding Temperature",
            HealthPct: 98.5,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 110.0,
            CriticalThreshold: 128.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Alternator Stator Slot Pt100 RTD (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-PAD-VIB",
            HostEntityId: "GEN-001",
            Category: "Mechanical",
            DisplayName: "Backup Diesel Pad Vibration",
            HealthPct: 97.5,
            ExpectedLifespanDays: 190,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: true,
            Unit: "mm/s",
            WarningThreshold: 4.5,
            CriticalThreshold: 7.5,
            ThresholdIsLowerBound: false,
            StrainDescription: "Generator Skid Triaxial Piezo Accelerometer (~6 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-OIL-TEMP",
            HostEntityId: "GEN-001",
            Category: "Mechanical",
            DisplayName: "Backup Diesel Lubricating Oil Temperature",
            HealthPct: 98.5,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 102.0,
            CriticalThreshold: 115.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Crankcase Lube-Oil Immersion RTD (~9 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-FUEL-FLOW",
            HostEntityId: "GEN-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Fuel Flow Rate",
            HealthPct: 98.5,
            ExpectedLifespanDays: 260,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "gal/h",
            WarningThreshold: 60.0,
            CriticalThreshold: 80.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Fuel Supply Positive-Displacement Flowmeter (~8-9 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-ENG-RPM",
            HostEntityId: "GEN-001",
            Category: "Mechanical",
            DisplayName: "Backup Diesel Engine Speed",
            HealthPct: 98.5,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "RPM",
            WarningThreshold: 1890.0,
            CriticalThreshold: 1980.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Flywheel Magnetic Pickup Speed Sensor (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "GEN-001-BATT-V",
            HostEntityId: "GEN-001",
            Category: "Electrical",
            DisplayName: "Backup Diesel Starting Battery Voltage",
            HealthPct: 99.0,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "V DC",
            WarningThreshold: 22.2,
            CriticalThreshold: 21.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "24 V Lead-Acid Starting Battery Bus Voltmeter (~11 mo service life; no OEM low-voltage alarm)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "diesel-gen",
            ControllerModuleId: "GEN-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-PTP-CLK",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "Substation GPS/PTP Time Offset",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "ns",
            WarningThreshold: 500.0,
            CriticalThreshold: 2000.0,
            StrainDescription: "IEEE 1588 PTP Grandmaster Synchrophasor Offset Monitor (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        // HV Switchyard & BESS Physical Security Contacts, Separated Thermal vs Motion Sensors & Lateral OT-IDS (BL-024)
        new(
            SensorId: "SUB-001-DOOR-PACS",
            HostEntityId: "SUB-001",
            Category: "Security",
            DisplayName: "Substation Control House Door Contact",
            HealthPct: 99.0,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Control-House Entry Door Magnetic Contact (Central Ridge, 650m, 620m) (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-security",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-THRM-CAM",
            HostEntityId: "SUB-001",
            Category: "Safety",
            DisplayName: "HV Switchyard Radiometric Thermal Camera",
            HealthPct: 98.0,
            ExpectedLifespanDays: 260,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 78.0,
            CriticalThreshold: 95.0,
            StrainDescription: "Radiometric Exterior Thermal Hotspot Camera (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "substation-security",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-MOT-CAM",
            HostEntityId: "SUB-001",
            Category: "Security",
            DisplayName: "HV Switchyard Perimeter Motion Detector",
            HealthPct: 98.5,
            ExpectedLifespanDays: 270,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Optical Perimeter Intrusion Motion Detector (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "substation-security",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "BES-001-CAB-TMPR",
            HostEntityId: "BES-001",
            Category: "Security",
            DisplayName: "BESS Enclosure Door Tamper Switch",
            HealthPct: 98.5,
            ExpectedLifespanDays: 310,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Container Door Tamper Microswitch (Central-East, 820m, 620m) (~10 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-security",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-THRM-CAM",
            HostEntityId: "BES-001",
            Category: "Safety",
            DisplayName: "BESS Yard Radiometric Thermal Camera",
            HealthPct: 98.0,
            ExpectedLifespanDays: 260,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 50.0,
            CriticalThreshold: 68.0,
            StrainDescription: "Radiometric Exterior BESS Thermal Hotspot Camera (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-security",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-MOT-CAM",
            HostEntityId: "BES-001",
            Category: "Security",
            DisplayName: "BESS Yard Perimeter Motion Detector",
            HealthPct: 98.5,
            ExpectedLifespanDays: 270,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Optical Perimeter Intrusion Motion Detector (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-security",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "SUB-001-OT-IDS",
            HostEntityId: "SUB-001",
            Category: "Security",
            DisplayName: "Substation OT-IDS Network TAP",
            HealthPct: 99.5,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Passive Lateral Modbus/IEC-61850 Intrusion Sensor (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "ot-cybersecurity",
            ControllerModuleId: "SUB-001-IDS-GW"),

        new(
            SensorId: "BES-001-OT-IDS",
            HostEntityId: "BES-001",
            Category: "Security",
            DisplayName: "BESS VLAN Lateral OT-IDS TAP",
            HealthPct: 99.5,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Passive Lateral BMS/PCS VLAN Intrusion Sensor (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "ot-cybersecurity",
            ControllerModuleId: "SUB-001-IDS-GW")
    ];

    public static IReadOnlyList<SensorHealthRecord> CreateBessRackSensors(string rackId, int startDay = 1)
    {
        string rid = rackId.Trim().ToUpperInvariant();
        string rackLabel = rid.StartsWith("BES-1", StringComparison.Ordinal) && int.TryParse(rid[4..], out int num)
            ? $"#{num - 100}"
            : rid;
        string ctrlId = $"{rid}-IO-CELL";
        return
        [
            new($"{rid}-VOLT", rid, "Grid / BESS", $"BESS Rack {rackLabel} Voltage", 98.5, 320, startDay,
                IsCriticalControlSensor: true, Unit: "V DC", WarningThreshold: 1450.0, CriticalThreshold: 1500.0,
                StrainDescription: "Rack String Voltage Transducer (~10–11 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-TEMP", rid, "Grid / BESS", $"BESS Rack {rackLabel} Temperature", 98.5, 300, startDay,
                IsCriticalControlSensor: true, Unit: "°C", WarningThreshold: 42.0, CriticalThreshold: 55.0,
                StrainDescription: "LFP Rack Cell Stack RTD Array (~10 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-STORED", rid, "Grid / BESS", $"BESS Rack {rackLabel} Stored Energy", 99.0, 365, startDay,
                IsCriticalControlSensor: false, Unit: "kWh", WarningThreshold: 400.0, CriticalThreshold: 200.0, ThresholdIsLowerBound: true,
                StrainDescription: "Rack Coulomb-Counted Stored Energy Integrator (~12 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CAP", rid, "Grid / BESS", $"BESS Rack {rackLabel} Usable Capacity", 99.0, 365, startDay,
                IsCriticalControlSensor: false, Unit: "kWh", WarningThreshold: 3360.0, CriticalThreshold: 3240.0, ThresholdIsLowerBound: true,
                StrainDescription: "Rack Effective Capacity Fade Estimator (~12 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CHG-A", rid, "Electrical", $"BESS Rack {rackLabel} Charge Current", 98.5, 310, startDay,
                IsCriticalControlSensor: false, Unit: "A", WarningThreshold: 1000.0, CriticalThreshold: 1350.0,
                StrainDescription: "Rack Input Hall-Effect Charge Shunt (~10 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-DIS-A", rid, "Electrical", $"BESS Rack {rackLabel} Discharge Current", 98.5, 310, startDay,
                IsCriticalControlSensor: false, Unit: "A", WarningThreshold: 1000.0, CriticalThreshold: 1350.0,
                StrainDescription: "Rack Output Hall-Effect Discharge Shunt (~10 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-INV-TMP", rid, "Electrical", $"BESS Rack {rackLabel} DC/AC Converter Temp", 98.0, 270, startDay,
                IsCriticalControlSensor: true, Unit: "°C", WarningThreshold: 72.0, CriticalThreshold: 88.0,
                StrainDescription: "Integrated Rack DC/AC Inverter IGBT Heatsink RTD (~9 mo service life)", RecommendedServiceIntervalDays: 180,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CHGR-TMP", rid, "Electrical", $"BESS Rack {rackLabel} AC/DC Charge Controller Temp", 98.0, 270, startDay,
                IsCriticalControlSensor: true, Unit: "°C", WarningThreshold: 70.0, CriticalThreshold: 86.0,
                StrainDescription: "Integrated Rack AC/DC Rectifier Heatsink RTD (~9 mo service life)", RecommendedServiceIntervalDays: 180,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CELL-HLTH", rid, "Grid / BESS", $"BESS Rack {rackLabel} Cell Health", 99.0, 365, startDay,
                IsCriticalControlSensor: false, Unit: "%", WarningThreshold: 20.0, CriticalThreshold: 5.0, ThresholdIsLowerBound: true,
                StrainDescription: "LFP Rack State-of-Health Impedance Estimator (~12 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CELL-DV", rid, "Grid / BESS", $"BESS Rack {rackLabel} Cell Voltage Spread", 98.0, 290, startDay,
                IsCriticalControlSensor: false, Unit: "mV", WarningThreshold: 45.0, CriticalThreshold: 80.0,
                StrainDescription: "LFP Rack Cell-Balancing ΔV Monitor (~9–10 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CYCLES", rid, "Grid / BESS", $"BESS Rack {rackLabel} Thermal Cycle Counter", 99.5, 365, startDay,
                IsCriticalControlSensor: false, Unit: "cycles", WarningThreshold: 1600.0, CriticalThreshold: 1950.0,
                StrainDescription: "Non-Volatile Thermal-Weighted Charge Cycle Counter (~12 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-COOL-FLW", rid, "Safety", $"BESS Rack {rackLabel} Glycol Coolant Flow", 98.0, 260, startDay,
                IsCriticalControlSensor: false, Unit: "%", WarningThreshold: 60.0, CriticalThreshold: 30.0, ThresholdIsLowerBound: true,
                StrainDescription: "Rack Cold-Plate Glycol Manifold Flow Sensor (~9 mo service life)", RecommendedServiceIntervalDays: 180,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId)
        ];
    }

    /// <summary>
    /// Ensures all canonical plant/BESS/substation sensors (plus 12 single-value sensors per commissioned BESS rack)
    /// exist without overwriting existing persisted health records.
    /// </summary>
    public static SensorHealthRecord CreatePoiDynamicLineRatingSensor(int startDay = 1) =>
        new(
            SensorId: "SUB-001-POI-DLR",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "138 kV POI Dynamic Line Rating (DLR)",
            HealthPct: 99.0,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "MW",
            WarningThreshold: 120.0,
            CriticalThreshold: 165.0,
            StrainDescription: "HTLS Conductor Dynamic Thermal Line-Rating Sensor (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI");

    public static List<SensorHealthRecord> EnsureAllPlantSensors(
        IReadOnlyList<SensorHealthRecord>? existing,
        int startDay = 1,
        IReadOnlyList<BessRackTelemetry>? racks = null,
        bool includePoiDlr = false)
    {
        var activeRacks = racks ?? PlantBessSubstationTelemetry.DefaultRacks;
        var defaults = new List<SensorHealthRecord>(CreateDefaultPlantSensors(startDay));
        if (includePoiDlr)
        {
            defaults.Add(CreatePoiDynamicLineRatingSensor(startDay));
        }
        foreach (var r in activeRacks)
        {
            defaults.AddRange(CreateBessRackSensors(r.RackId, startDay));
        }
        return EnsureSensorsMerged(existing, defaults);
    }

    private static readonly Dictionary<string, string> LegacySensorIdAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SUB-001-AUX-DSL"] = "GEN-001-AUX-DSL",
        ["SUB-001-DSL-TEMP"] = "GEN-001-DSL-TEMP",
        ["SUB-001-DSL-OILP"] = "GEN-001-DSL-OILP",
        ["SUB-001-DSL-RUN"] = "GEN-001-DSL-RUN",
        ["SUB-001-DSL-HRS"] = "GEN-001-DSL-HRS"
    };

    private static List<SensorHealthRecord> EnsureSensorsMergedFast(
        IReadOnlyList<SensorHealthRecord> existing,
        IReadOnlyList<SensorHealthRecord> defaults,
        Dictionary<string, SensorHealthRecord> defaultsById,
        int startDay)
    {
        var result = new List<SensorHealthRecord>(Math.Max(existing.Count, defaults.Count));
        var seen = new HashSet<string>(Math.Max(existing.Count, defaults.Count), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < existing.Count; i++)
        {
            var rec = existing[i];
            string canonicalId = LegacySensorIdAliases.TryGetValue(rec.SensorId, out string? mapped) ? mapped : rec.SensorId;
            if (!seen.Add(canonicalId))
            {
                continue;
            }
            if (defaultsById.TryGetValue(canonicalId, out var def))
            {
                if (string.Equals(rec.SensorId, def.SensorId, StringComparison.Ordinal)
                    && string.Equals(rec.HostEntityId, def.HostEntityId, StringComparison.Ordinal)
                    && string.Equals(rec.ComponentKey, def.ComponentKey, StringComparison.Ordinal)
                    && string.Equals(rec.ControllerModuleId, def.ControllerModuleId, StringComparison.Ordinal))
                {
                    result.Add(rec);
                }
                else
                {
                    result.Add(rec with
                    {
                        SensorId = def.SensorId,
                        HostEntityId = def.HostEntityId,
                        ComponentKey = def.ComponentKey,
                        ControllerModuleId = def.ControllerModuleId
                    });
                }
            }
            else
            {
                result.Add(rec);
            }
        }

        for (int i = 0; i < defaults.Count; i++)
        {
            var def = defaults[i];
            if (seen.Add(def.SensorId))
            {
                result.Add(def.LastServicedDay == startDay ? def : def with { LastServicedDay = startDay });
            }
        }

        return result;
    }

    private static List<SensorHealthRecord> EnsureSensorsMerged(
        IReadOnlyList<SensorHealthRecord>? existing,
        IReadOnlyList<SensorHealthRecord> defaults)
    {
        if (existing is null || existing.Count == 0)
        {
            return defaults.ToList();
        }

        var defaultsById = defaults.ToDictionary(static d => d.SensorId, StringComparer.OrdinalIgnoreCase);
        var result = new List<SensorHealthRecord>(Math.Max(existing.Count, defaults.Count));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rec in existing)
        {
            string canonicalId = LegacySensorIdAliases.TryGetValue(rec.SensorId, out string? mapped) ? mapped : rec.SensorId;
            if (!seen.Add(canonicalId))
            {
                continue;
            }
            if (defaultsById.TryGetValue(canonicalId, out var def))
            {
                // Always reconcile canonical 4-tier linkage (SensorId, HostEntityId, ComponentKey, ControllerModuleId)
                // so legacy saves seamlessly migrate re-homed sensors (e.g., GEN-001 diesel sensors in BL-115/BL-116).
                result.Add(rec with
                {
                    SensorId = def.SensorId,
                    HostEntityId = def.HostEntityId,
                    ComponentKey = def.ComponentKey,
                    ControllerModuleId = def.ControllerModuleId
                });
            }
            else
            {
                result.Add(rec);
            }
        }

        foreach (var def in defaults)
        {
            if (seen.Add(def.SensorId))
            {
                result.Add(def);
            }
        }
        return result;
    }

    /// <summary>
    /// Deterministically advances a single sensor's health, soft glitches, reboot timer, and hardware failure events.
    /// </summary>
    public static SensorHealthRecord AdvanceSensor(
        SensorHealthRecord sensor,
        EngineId ownerEngine,
        long tick,
        int currentDay,
        int stepMinutes,
        double environmentalStressMultiplier,
        bool rebootRequested,
        bool servicedCompleted,
        double glitchRoll01,
        List<EventEnvelope> emitted)
    {
        // 1. Field crew inspection / replacement restores sensor to 100% factory health!
        if (servicedCompleted)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"sens-replaced-{sensor.SensorId}-t{tick}",
                Tick: tick,
                SourceEngine: ownerEngine,
                TargetEntityId: sensor.HostEntityId,
                EventType: "SENSOR_SERVICED_REPLACED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-103",
                Summary: $"{sensor.HostEntityId}: Field crew calibrated/replaced {sensor.DisplayName} ({sensor.SensorId}). Service interval reset and telemetry verified nominal.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "SCADA Instrumentation & Field Maintenance",
                    ["sensorId"] = sensor.SensorId
                }));

            return sensor with
            {
                HealthPct = 100.0,
                LastServicedDay = currentDay,
                SoftGlitchActive = false,
                HardwareFaultActive = false,
                RebootTicksRemaining = 0
            };
        }

        double health = sensor.HealthPct;
        bool softGlitch = sensor.SoftGlitchActive;
        bool hardFault = sensor.HardwareFaultActive;
        int rebootRem = sensor.RebootTicksRemaining;

        // 2. Operator requested sensor reboot
        if (rebootRequested && rebootRem == 0)
        {
            rebootRem = RebootDurationTicks;
            emitted.Add(new EventEnvelope(
                EventId: $"sens-reboot-start-{sensor.SensorId}-t{tick}",
                Tick: tick,
                SourceEngine: ownerEngine,
                TargetEntityId: sensor.HostEntityId,
                EventType: "SENSOR_REBOOT_INITIATED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-101",
                Summary: $"{sensor.HostEntityId}: Remote SCADA reboot command sent to {sensor.DisplayName} ({sensor.SensorId}). Running power-cycle & self-diagnostics.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "SCADA RTU / Sensor Diagnostics",
                    ["sensorId"] = sensor.SensorId
                }));
        }
        else if (rebootRem > 0)
        {
            rebootRem = Math.Max(0, rebootRem - 1);
            if (rebootRem == 0)
            {
                if (hardFault || health <= 0.0)
                {
                    // Hardware wear fault cannot be cleared by a remote reboot!
                    emitted.Add(new EventEnvelope(
                        EventId: $"sens-reboot-fail-{sensor.SensorId}-t{tick}",
                        Tick: tick,
                        SourceEngine: ownerEngine,
                        TargetEntityId: sensor.HostEntityId,
                        EventType: "SENSOR_REBOOT_HARDWARE_FAULT_PERSISTS",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SENS-202",
                        Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) reboot complete. Hardware fault persists.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "SCADA RTU / Sensor Diagnostics",
                            ["sensorId"] = sensor.SensorId
                        }));
                }
                else
                {
                    bool clearedGlitch = softGlitch;
                    softGlitch = false;
                    emitted.Add(new EventEnvelope(
                        EventId: $"sens-reboot-ok-{sensor.SensorId}-t{tick}",
                        Tick: tick,
                        SourceEngine: ownerEngine,
                        TargetEntityId: sensor.HostEntityId,
                        EventType: "SENSOR_REBOOT_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SENS-102",
                        Summary: clearedGlitch
                            ? $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) reboot complete. Telemetry communications restored."
                            : $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) reboot complete. Self-test passed, telemetry nominal.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "SCADA RTU / Sensor Diagnostics",
                            ["sensorId"] = sensor.SensorId
                        }));
                }
            }
        }

        // 3. Gradual deterministic wear based on expected lifespan & environmental/mechanical stress
        double prevHealth = health;
        double daysElapsed = stepMinutes / 1440.0;
        double baseWearPct = (daysElapsed / Math.Max(1.0, sensor.ExpectedLifespanDays)) * 100.0;
        double wear = baseWearPct * Math.Clamp(environmentalStressMultiplier, 0.4, 3.5);
        health = Math.Clamp(health - wear, 0.0, 100.0);

        // Threshold crossings: <= 25% Degraded WARNING, 0% Hard Hardware Fault CRITICAL
        if (prevHealth > DegradedHealthWarningPct && health <= DegradedHealthWarningPct && !hardFault)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"sens-degraded-{sensor.SensorId}-t{tick}",
                Tick: tick,
                SourceEngine: ownerEngine,
                TargetEntityId: sensor.HostEntityId,
                EventType: "SENSOR_HEALTH_DEGRADED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-201",
                Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) signal quality degraded / calibration drift detected.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = sensor.DisplayName,
                    ["sensorId"] = sensor.SensorId
                }));
        }

        if (health <= 0.0 && !hardFault)
        {
            hardFault = true;
            softGlitch = false;
            emitted.Add(new EventEnvelope(
                EventId: $"sens-hard-fault-{sensor.SensorId}-t{tick}",
                Tick: tick,
                SourceEngine: ownerEngine,
                TargetEntityId: sensor.HostEntityId,
                EventType: "SENSOR_HARDWARE_FAILED",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-401",
                Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) HARDWARE FAILURE. Signal lost.{(sensor.IsCriticalControlSensor ? " Critical control telemetry unavailable." : string.Empty)}",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = sensor.DisplayName,
                    ["sensorId"] = sensor.SensorId
                }));
        }

        // 4. Rare transient soft telemetry glitch (can be cleared by Reboot Sensor!)
        // Tuned conservatively so fleet-wide nuisance timeouts remain occasional (~1 every ~9-10 game days on a 6-unit farm)
        // with an 8-game-hour startup grace window.
        if (!hardFault && !softGlitch && rebootRem == 0 && tick > 480)
        {
            double baseGlitchPerDay = sensor.HighMechanicalStrain ? 0.0012 : 0.00035;
            double ageFactor = health < 50.0 ? 1.5 : 1.0;
            double prob = baseGlitchPerDay * ageFactor * daysElapsed;
            if (glitchRoll01 < prob)
            {
                softGlitch = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"sens-glitch-{sensor.SensorId}-t{tick}",
                    Tick: tick,
                    SourceEngine: ownerEngine,
                    TargetEntityId: sensor.HostEntityId,
                    EventType: "SENSOR_SOFT_GLITCH",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-201",
                    Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) telemetry comms timeout. No response from sensor.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = sensor.DisplayName,
                        ["sensorId"] = sensor.SensorId
                    }));
            }
        }

        return sensor with
        {
            HealthPct = Math.Round(health, 2),
            SoftGlitchActive = softGlitch,
            HardwareFaultActive = hardFault,
            RebootTicksRemaining = rebootRem
        };
    }

    /// <summary>
    /// Applies a -debug-ui sensor fault/heal override deterministically inside the owning engine.
    /// </summary>
    public static SensorHealthRecord ApplyDebugSensorAction(
        SensorHealthRecord sensor,
        string action,
        EngineId ownerEngine,
        long tick,
        int currentDay,
        List<EventEnvelope> emitted)
    {
        switch (action.Trim().ToUpperInvariant())
        {
            case "GLITCH":
                emitted.Add(new EventEnvelope(
                    EventId: $"dbg-sens-glitch-{sensor.SensorId}-t{tick}",
                    Tick: tick,
                    SourceEngine: ownerEngine,
                    TargetEntityId: sensor.HostEntityId,
                    EventType: "SENSOR_SOFT_GLITCH",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-201",
                    Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) telemetry comms timeout (Debug Injected).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"{sensor.DisplayName} [Debug]",
                        ["sensorId"] = sensor.SensorId
                    }));
                return sensor with { SoftGlitchActive = true, HardwareFaultActive = false, RebootTicksRemaining = 0 };

            case "FAIL":
                emitted.Add(new EventEnvelope(
                    EventId: $"dbg-sens-fail-{sensor.SensorId}-t{tick}",
                    Tick: tick,
                    SourceEngine: ownerEngine,
                    TargetEntityId: sensor.HostEntityId,
                    EventType: "SENSOR_HARDWARE_FAILED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-401",
                    Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) HARDWARE FAILURE (Debug Injected).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"{sensor.DisplayName} [Debug]",
                        ["sensorId"] = sensor.SensorId
                    }));
                return sensor with { HealthPct = 0.0, SoftGlitchActive = false, HardwareFaultActive = true, RebootTicksRemaining = 0 };

            case "DEGRADE_LOW":
                emitted.Add(new EventEnvelope(
                    EventId: $"dbg-sens-deg-{sensor.SensorId}-t{tick}",
                    Tick: tick,
                    SourceEngine: ownerEngine,
                    TargetEntityId: sensor.HostEntityId,
                    EventType: "SENSOR_HEALTH_DEGRADED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-201",
                    Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) signal quality degraded (Debug Injected).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"{sensor.DisplayName} [Debug]",
                        ["sensorId"] = sensor.SensorId
                    }));
                return sensor with { HealthPct = 18.0, SoftGlitchActive = false, HardwareFaultActive = false, RebootTicksRemaining = 0 };

            case "HEAL":
            default:
                return sensor with
                {
                    HealthPct = 100.0,
                    LastServicedDay = currentDay,
                    SoftGlitchActive = false,
                    HardwareFaultActive = false,
                    RebootTicksRemaining = 0
                };
        }
    }
}
