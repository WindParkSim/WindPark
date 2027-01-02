using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Contracts.Presets;

public sealed record PowerCurvePoint(double WindSpeedMps, double PowerMw);

public enum NacelleCoolingType
{
    PASSIVE_VENT,
    FORCED_AIR_FANS,
    ACTIVE_HVAC_CHILLER
}

public enum ReactivePowerCapability
{
    NONE,
    DYNAMIC_ONLINE_ONLY,
    STOPPED_ROTOR_STATCOM
}

public enum CoolerTopKind
{
    NONE,
    VESTAS_PASSIVE_FREE_FLOW,
    EXTERNAL_CLOSED_LOOP_LIQUID
}

public enum GearboxCoolingKind
{
    NONE,
    OIL_TO_AIR_FAN,
    COOLERTOP_OIL_LOOP
}

public enum GeneratorCoolingKind
{
    FORCED_AIR_BLOWER,
    CLOSED_LOOP_AIR_TO_AIR_PLATE,
    CLOSED_LOOP_GLYCOL_COOLERTOP
}

public enum ConverterCoolingKind
{
    AIR_COOLED_STACK,
    LIQUID_GLYCOL_LOOP
}

/// <summary>
/// Model-authentic multi-loop cooling architecture and verified external CoolerTop metadata (BL-137).
/// </summary>
public sealed record TurbineCoolingArchitecture(
    bool HasFactoryCoolerTop = false,
    CoolerTopKind CoolerTopKind = CoolerTopKind.NONE,
    bool SupportsExtendedCoolerTopUpgrade = false,
    GearboxCoolingKind GearboxCoolingKind = GearboxCoolingKind.OIL_TO_AIR_FAN,
    GeneratorCoolingKind GeneratorCoolingKind = GeneratorCoolingKind.FORCED_AIR_BLOWER,
    ConverterCoolingKind ConverterCoolingKind = ConverterCoolingKind.LIQUID_GLYCOL_LOOP,
    bool HasDualRedundantPumps = true)
{
    public static TurbineCoolingArchitecture DefaultFor(DrivetrainArchetype archetype) =>
        archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
            ? new(
                HasFactoryCoolerTop: false,
                CoolerTopKind: CoolerTopKind.NONE,
                SupportsExtendedCoolerTopUpgrade: false,
                GearboxCoolingKind: GearboxCoolingKind.NONE,
                GeneratorCoolingKind: GeneratorCoolingKind.CLOSED_LOOP_AIR_TO_AIR_PLATE,
                ConverterCoolingKind: ConverterCoolingKind.LIQUID_GLYCOL_LOOP,
                HasDualRedundantPumps: true)
            : new(
                HasFactoryCoolerTop: false,
                CoolerTopKind: CoolerTopKind.NONE,
                SupportsExtendedCoolerTopUpgrade: false,
                GearboxCoolingKind: GearboxCoolingKind.OIL_TO_AIR_FAN,
                GeneratorCoolingKind: GeneratorCoolingKind.FORCED_AIR_BLOWER,
                ConverterCoolingKind: ConverterCoolingKind.LIQUID_GLYCOL_LOOP,
                HasDualRedundantPumps: true);
}

/// <summary>
/// Declarative OEM hardware capabilities, operating envelopes, sensor presence gates,
/// and eligible retrofit packages per turbine model (BL-069).
/// </summary>
public sealed record TurbineModelCapabilities(
    NacelleCoolingType NacelleCoolingType = NacelleCoolingType.FORCED_AIR_FANS,
    bool HasBladeHeaterSystem = true,
    double BladeHeaterDrawKw = 120.0,
    double FlexibleRatingMinPct = 70.0,
    double FlexibleRatingMaxBoostPct = 100.0,
    bool HighWindRideThroughSupported = false,
    double? HwrtRampStartMps = null,
    double? HwrtFinalCutOutMps = null,
    ReactivePowerCapability ReactivePowerCapability = ReactivePowerCapability.DYNAMIC_ONLINE_ONLY,
    double MaxReactiveMvar = 1.0,
    bool HasYawBackupBattery = false,
    bool HasOilDebrisMonitor = true,
    double AmbientTempMinC = -15.0,
    double AmbientDerateStartC = 30.0,
    double AmbientTempMaxC = 40.0,
    IReadOnlyList<string>? EligibleRetrofits = null,
    bool HasSpinnerLidarPack = false,
    bool HasHeatedSonicAnemometer = false,
    TurbineCoolingArchitecture? CoolingArchitecture = null)
{
    public TurbineCoolingArchitecture EffectiveCoolingArchitecture(DrivetrainArchetype archetype) =>
        CoolingArchitecture ?? TurbineCoolingArchitecture.DefaultFor(archetype);
    public static TurbineModelCapabilities DefaultFor(DrivetrainArchetype archetype) =>
        archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
            ? new(
                NacelleCoolingType: NacelleCoolingType.ACTIVE_HVAC_CHILLER,
                HasBladeHeaterSystem: true,
                BladeHeaterDrawKw: 160.0,
                FlexibleRatingMinPct: 50.0,
                FlexibleRatingMaxBoostPct: 108.0,
                HighWindRideThroughSupported: true,
                HwrtRampStartMps: 24.0,
                HwrtFinalCutOutMps: 30.0,
                ReactivePowerCapability: ReactivePowerCapability.STOPPED_ROTOR_STATCOM,
                MaxReactiveMvar: 2.5,
                HasYawBackupBattery: true,
                HasOilDebrisMonitor: false,
                AmbientTempMinC: -20.0,
                AmbientDerateStartC: 32.0,
                AmbientTempMaxC: 45.0)
            : new(HasOilDebrisMonitor: true);

    public IReadOnlyList<string> BuildCapabilityBadges()
    {
        var badges = new List<string>(8)
        {
            NacelleCoolingType switch
            {
                NacelleCoolingType.PASSIVE_VENT => "Passive Vent",
                NacelleCoolingType.ACTIVE_HVAC_CHILLER => "Active HVAC",
                _ => "Forced Air Fans"
            }
        };

        if (FlexibleRatingMaxBoostPct > 100.0)
        {
            badges.Add($"Boost {FlexibleRatingMaxBoostPct:F0}%");
        }
        else if (FlexibleRatingMinPct < 100.0)
        {
            badges.Add($"Flex {FlexibleRatingMinPct:F0}-100%");
        }

        if (HighWindRideThroughSupported && HwrtFinalCutOutMps.HasValue)
        {
            badges.Add($"HWRT {HwrtFinalCutOutMps.Value:F0} m/s");
        }

        if (ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM)
        {
            badges.Add("WindFREE STATCOM");
        }
        else if (ReactivePowerCapability == ReactivePowerCapability.DYNAMIC_ONLINE_ONLY)
        {
            badges.Add("Dynamic Q");
        }

        if (HasBladeHeaterSystem)
        {
            badges.Add("Blade Heaters");
        }

        if (HasYawBackupBattery)
        {
            badges.Add("Storm Yaw Batt");
        }

        if (HasOilDebrisMonitor)
        {
            badges.Add("Oil Debris CMS");
        }
        if (HasSpinnerLidarPack)
        {
            badges.Add("Spinner LiDAR");
        }
        if (HasHeatedSonicAnemometer)
        {
            badges.Add("Heated Sonic Anem.");
        }

        badges.Add($"{AmbientTempMinC:F0}°..+{AmbientTempMaxC:F0}°C");
        return badges;
    }

    public string BuildCompactSummary() => string.Join(" • ", BuildCapabilityBadges());

    /// <summary>
    /// Returns effective turbine capabilities augmented by any commissioned OEM retrofits
    /// (BLADE_ANTI_ICE_RETROFIT, HWRT_CONTROL_PACK, STATCOM_REACTIVE_KIT, YAW_BACKUP_BATTERY, OIL_DEBRIS_CMS).
    /// </summary>
    public TurbineModelCapabilities WithInstalledRetrofits(IReadOnlyList<string>? installedRetrofits)
    {
        if (installedRetrofits is null || installedRetrofits.Count == 0) return this;
        bool hasAntiIce = HasBladeHeaterSystem || installedRetrofits.Contains("BLADE_ANTI_ICE_RETROFIT", StringComparer.OrdinalIgnoreCase);
        bool hasHwrt = HighWindRideThroughSupported || installedRetrofits.Contains("HWRT_CONTROL_PACK", StringComparer.OrdinalIgnoreCase);
        bool hasStatcom = ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM
            || installedRetrofits.Contains("STATCOM_REACTIVE_KIT", StringComparer.OrdinalIgnoreCase);
        bool hasYawBatt = HasYawBackupBattery || installedRetrofits.Contains("YAW_BACKUP_BATTERY", StringComparer.OrdinalIgnoreCase);
        bool hasOilCms = HasOilDebrisMonitor || installedRetrofits.Contains("OIL_DEBRIS_CMS", StringComparer.OrdinalIgnoreCase);
        bool hasSpinnerLidar = HasSpinnerLidarPack || installedRetrofits.Contains("SPINNER_LIDAR_PACK", StringComparer.OrdinalIgnoreCase);
        bool hasHeatedSonic = HasHeatedSonicAnemometer || installedRetrofits.Contains("HEATED_SONIC_ANEMOMETER", StringComparer.OrdinalIgnoreCase);

        return this with
        {
            HasBladeHeaterSystem = hasAntiIce,
            BladeHeaterDrawKw = hasAntiIce ? Math.Max(120.0, BladeHeaterDrawKw) : BladeHeaterDrawKw,
            HighWindRideThroughSupported = hasHwrt,
            HwrtRampStartMps = hasHwrt ? (HwrtRampStartMps ?? 24.0) : HwrtRampStartMps,
            HwrtFinalCutOutMps = hasHwrt ? (HwrtFinalCutOutMps ?? 29.0) : HwrtFinalCutOutMps,
            ReactivePowerCapability = hasStatcom ? ReactivePowerCapability.STOPPED_ROTOR_STATCOM : ReactivePowerCapability,
            MaxReactiveMvar = hasStatcom ? Math.Max(1.0, MaxReactiveMvar) : MaxReactiveMvar,
            HasYawBackupBattery = hasYawBatt,
            HasOilDebrisMonitor = hasOilCms,
            HasSpinnerLidarPack = hasSpinnerLidar,
            HasHeatedSonicAnemometer = hasHeatedSonic
        };
    }

    public string BuildUpgradeDeltaSummary(TurbineModelCapabilities? current, int currentSensorCount, int targetSensorCount)
    {
        if (current is null) return string.Empty;
        var gains = new List<string>();
        var losses = new List<string>();

        if (NacelleCoolingType > current.NacelleCoolingType)
        {
            gains.Add(NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER ? "+Active HVAC Chiller" : "+Forced Air Fans");
        }
        else if (NacelleCoolingType < current.NacelleCoolingType)
        {
            losses.Add("-Downgrades Cooling");
        }

        if (HighWindRideThroughSupported && !current.HighWindRideThroughSupported)
        {
            gains.Add($"+HWRT ({HwrtFinalCutOutMps ?? 30.0:F0} m/s)");
        }

        if (FlexibleRatingMaxBoostPct > current.FlexibleRatingMaxBoostPct)
        {
            gains.Add($"+Boost {FlexibleRatingMaxBoostPct:F0}%");
        }

        if (ReactivePowerCapability > current.ReactivePowerCapability)
        {
            gains.Add(ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM ? "+WindFREE™ STATCOM" : "+Dynamic Q");
        }

        if (HasBladeHeaterSystem && !current.HasBladeHeaterSystem)
        {
            gains.Add("+Blade Heaters");
        }

        if (HasYawBackupBattery && !current.HasYawBackupBattery)
        {
            gains.Add("+Storm Yaw Battery");
        }

        if (HasOilDebrisMonitor && !current.HasOilDebrisMonitor)
        {
            gains.Add("+Oil Debris CMS");
        }

        if (HasSpinnerLidarPack && !current.HasSpinnerLidarPack)
        {
            gains.Add("+Spinner LiDAR");
        }

        if (HasHeatedSonicAnemometer && !current.HasHeatedSonicAnemometer)
        {
            gains.Add("+Heated Sonic Anemometer");
        }

        if (AmbientDerateStartC > current.AmbientDerateStartC + 0.5)
        {
            gains.Add($"+Heat Margin (>{AmbientDerateStartC:F0}°C)");
        }

        int sensorDelta = targetSensorCount - currentSensorCount;
        string sensorNote = sensorDelta > 0
            ? $" (+{sensorDelta} OT sensors)"
            : (sensorDelta < 0 ? $" ({sensorDelta} OT sensors)" : string.Empty);

        var parts = new List<string>();
        if (gains.Count > 0) parts.Add($"Unlocks: {string.Join(", ", gains)}");
        if (losses.Count > 0) parts.Add(string.Join(", ", losses));
        return parts.Count == 0
            ? (sensorDelta != 0 ? $"Instrumentation change:{sensorNote.TrimStart()}" : string.Empty)
            : $"{string.Join("  |  ", parts)}{sensorNote}";
    }
}

public sealed record TurbineRetrofitSpec(
    string RetrofitId,
    string DisplayName,
    string ShortBadge,
    double CapexUsd,
    int WorkDurationTicks,
    string BenefitSummary);

/// <summary>
/// Canonical catalog of installable OEM hardware retrofit packages for commissioned turbines (BL-075).
/// </summary>
public static class TurbineRetrofitCatalog
{
    public static IReadOnlyList<TurbineRetrofitSpec> All { get; } =
    [
        new("SERRATED_BLADES", "Low-Noise Serrated Trailing Edges (DinoTails)", "Serrated Blades", 28_000.0, 120,
            "Reduces measured rotor acoustic emission by -5.2 dBA with <0.5% AEP delta, keeping onshore units below night acoustic limits without power derating."),
        new("PROBLADE_LEP", "Polymeric Leading-Edge Armor (ProBlade Ultra LEP)", "ProBlade LEP", 22_000.0, 120,
            "Cuts blade leading-edge rain, hail, and airborne particulate erosion wear rate by -55%, preserving measured rotor power-curve output."),
        new("ULTRASONIC_BAT", "Nacelle Ultrasonic Bat Deterrent Array", "Ultrasonic Bat", 18_000.0, 90,
            "Emits an ultrasonic deterrent field across the rotor sweep, allowing uninterrupted MW generation during warm-evening low-wind bat activity windows."),
        new("HIGH_TEMP_COOLING", "High-Temp Extended CoolerTop / Cooling Upgrade", "High-Temp Cooling", 34_000.0, 150,
            "Installs an Extended CoolerTop roof radiator on the 7 verified CoolerTop models (or upgraded internal high-temp heat exchangers on non-CoolerTop models), raising ambient derate threshold by +5 C, heat rejection by +35%, and cutting steady-state stator/converter temperatures by -4 C."),
        new("RADAR_AVIATION_STROBE", "Radar-Activated Aviation Strobe (InteliLight)", "Radar Strobe", 16_000.0, 75,
            "Replaces continuous night FAA strobes with aircraft-triggered radar lighting; keeps nacelle beacons dark when airspace is clear and cuts lamp wear by -60%."),
        new("YAW_BACKUP_BATTERY", "Extended Yaw Storm Backup Battery Pack", "Yaw Storm Batt", 32_000.0, 120,
            "Equips DC storm-yaw battery backup (registering -YAW-BATT telemetry) or doubles battery endurance on models with factory yaw backup."),
        new("OIL_DEBRIS_CMS", "Online Ferrous Oil Debris Particle Counter", "Oil Debris CMS", 14_000.0, 90,
            "Installs inline inductive ferrous wear particle counting (-OIL-DEBRIS / GEAR-205) on geared drivetrains to surface gearbox bearing wear early in SCADA."),
        new("AERO_VORTEX_GEN", "Aerodynamic Vortex Generators & Gurney Flaps", "Vortex Gen", 15_000.0, 90,
            "Bonded blade root and mid-span flow-control strips raising measured power-curve output by +2.5% in 5 to 11 m/s winds and lowering blade-root stall vibration."),
        new("NACELLE_WEATHER_SEALS", "Enhanced Nacelle Weather Seals & Desiccant Kit", "Weather Seals", 12_500.0, 90,
            "Upgrades hub, hatch, and cable-gland seals to heavy-duty EPDM with desiccant breathers, reducing moisture and salt-spray seal wear rate by -60%."),
        new("LIGHTNING_BRUSH_KIT", "Upgraded Lightning Receptors & Carbon Ground Brushes", "Lightning Kit", 14_500.0, 90,
            "Installs tungsten blade-tip lightning receptors and dual main-shaft carbon grounding brushes, cutting lightning blade/bearing health damage by -50%."),
        new("BLADE_ANTI_ICE_RETROFIT", "Blade Anti-Ice Electro-Thermal Retrofit Kit", "Anti-Ice Kit", 42_000.0, 180,
            "Equips electro-thermal leading-edge de-icing strips (120 kW draw) on starter or legacy models shipped without factory blade heaters."),
        new("HWRT_CONTROL_PACK", "High-Wind Ride-Through Pitch & Firmware Pack", "HWRT Pack", 26_000.0, 120,
            "Upgrades pitch controller firmware and load dampers to smoothly ramp active power through 24 to 29 m/s winds instead of tripping at 25 m/s cut-out."),
        new("STATCOM_REACTIVE_KIT", "WindFREE Stopped-Rotor STATCOM Reactive Kit", "STATCOM Kit", 38_000.0, 150,
            "Adds converter DC-link pre-charge and contactor hardware enabling stopped-rotor reactive MVAr output when wind is below cut-in."),
        new("SPINNER_LIDAR_PACK", "Nacelle / Spinner Inflow-Preview LiDAR", "Spinner LiDAR", 29_000.0, 120,
            "Scans inflow gusts ahead of the rotor plane (registering -LIDAR-INFL) so the Pitch PLC can pre-pitch against turbulence, cutting cyclic wear by -28%."),
        new("HEATED_SONIC_ANEMOMETER", "Heated 3-Axis Ultrasonic Anemometer", "Heated Sonic", 16_500.0, 90,
            "Replaces unheated cup anemometer to prevent STALE/BAD icing freezeouts and registers -ANEM-TI for high-precision Turbulence Intensity (%) telemetry.")
    ];

    public static TurbineRetrofitSpec? Find(string? retrofitId) =>
        string.IsNullOrWhiteSpace(retrofitId)
            ? null
            : All.FirstOrDefault(r => string.Equals(r.RetrofitId, retrofitId.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Declarative OEM rotor mass, rotational inertia, operating RPM envelope, pitch actuator slew limits,
/// braking torque/thermal capacity, and yaw slew bounds per turbine model (BL-182).
/// </summary>
public sealed record TurbineRotorPhysics(
    double RotorMassTonnes,
    double RotorInertiaKgM2,
    double MinOperatingRpm,
    double RatedRotorRpm,
    double MaxOverspeedRpm,
    double GearboxRatio,
    double NormalPitchSlewDegPerSec,
    double EmergencyPitchSlewDegPerSec,
    double MechanicalBrakeTorqueKnm,
    double BrakeEngagementMaxRpm,
    double BrakeThermalCapacityKjPerC,
    double MaxYawSlewDegPerSec)
{
    public double RatedAngularVelocityRadPerSec => RatedRotorRpm * (2.0 * Math.PI / 60.0);

    public double RatedKineticEnergyMj =>
        0.5 * RotorInertiaKgM2 * RatedAngularVelocityRadPerSec * RatedAngularVelocityRadPerSec / 1_000_000.0;

    /// <summary>
    /// Scaling-law fallback for custom or legacy presets missing an explicit <c>rotorPhysics</c> block.
    /// </summary>
    public static TurbineRotorPhysics ComputeFallback(
        double rotorDiameterM,
        double ratedPowerMw,
        DrivetrainArchetype archetype)
    {
        double d = Math.Clamp(rotorDiameterM, 20.0, 320.0);
        double mw = Math.Clamp(ratedPowerMw, 0.25, 25.0);
        bool isDirectDrive = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;

        double targetTipSpeedMps = isDirectDrive ? 88.0 : 80.0;
        double ratedRpm = Math.Clamp(Math.Round((60.0 * targetTipSpeedMps) / (Math.PI * d), 1), 4.0, 40.0);
        double minRpm = Math.Clamp(Math.Round(ratedRpm * 0.48, 1), 1.0, 25.0);
        double maxOverspeedRpm = Math.Clamp(Math.Round(ratedRpm * 1.25, 1), 5.0, 50.0);

        double rotorMassTonnes = Math.Clamp(Math.Round(0.00027 * Math.Pow(d, 2.55) * (isDirectDrive ? 1.12 : 1.0), 1), 5.0, 1200.0);
        double rotorInertiaKgM2 = Math.Clamp(Math.Round(5.8 * Math.Pow(d, 3.35) * (isDirectDrive ? 1.15 : 1.0), 0), 100_000.0, 2_000_000_000.0);
        double gearboxRatio = isDirectDrive ? 1.0 : Math.Clamp(Math.Round(1300.0 / Math.Max(4.0, ratedRpm), 1), 40.0, 200.0);

        double normalPitchSlew = Math.Clamp(Math.Round(7.8 - (d * 0.021), 1), 2.2, 15.0);
        double emergencyPitchSlew = Math.Clamp(Math.Round(normalPitchSlew * 1.95, 1), 4.5, 25.0);

        double ratedOmega = ratedRpm * (2.0 * Math.PI / 60.0);
        double ratedTorqueKnm = (mw * 1000.0) / Math.Max(0.1, ratedOmega);
        double brakeTorqueKnm = Math.Clamp(Math.Round(ratedTorqueKnm * 1.12, 0), 100.0, 50_000.0);
        double brakeEngageMaxRpm = Math.Clamp(Math.Round(3.4 - (d * 0.01), 1), 0.8, 6.0);
        double brakeThermalCap = Math.Clamp(Math.Round(65.0 + (mw * 72.0), 0), 40.0, 3000.0);
        double maxYawSlew = Math.Clamp(Math.Round(0.68 - (d * 0.0016), 2), 0.20, 2.0);

        return new TurbineRotorPhysics(
            RotorMassTonnes: rotorMassTonnes,
            RotorInertiaKgM2: rotorInertiaKgM2,
            MinOperatingRpm: minRpm,
            RatedRotorRpm: ratedRpm,
            MaxOverspeedRpm: maxOverspeedRpm,
            GearboxRatio: gearboxRatio,
            NormalPitchSlewDegPerSec: normalPitchSlew,
            EmergencyPitchSlewDegPerSec: emergencyPitchSlew,
            MechanicalBrakeTorqueKnm: brakeTorqueKnm,
            BrakeEngagementMaxRpm: brakeEngageMaxRpm,
            BrakeThermalCapacityKjPerC: brakeThermalCap,
            MaxYawSlewDegPerSec: maxYawSlew);
    }
}

public sealed record TurbineModelPreset(
    string SchemaVersion,
    string ModelId,
    string DisplayName,
    string? OemReferenceClass,
    DrivetrainArchetype Archetype,
    double RatedPowerMw,
    double RotorDiameterM,
    double HubHeightM,
    double CutInWindSpeedMps,
    double RatedWindSpeedMps,
    double CutOutWindSpeedMps,
    double ReCutInWindSpeedMps,
    double CapexUsd,
    double BaseAnnualOpexUsd,
    IReadOnlyList<string> EnabledSubsystems,
    IReadOnlyList<PowerCurvePoint> PowerCurvePoints,
    string SiteAccessMode = "ONSHORE",
    string SizeClass = "STANDARD_UTILITY",
    int RequiredSubstationTier = 1,
    double RepowerFoundationSpeedMultiplier = 0.5,
    TurbineModelCapabilities? Capabilities = null,
    int? NominalSpinDownTicks = null,
    int? NominalSpinUpTicks = null,
    TurbineRotorPhysics? RotorPhysics = null)
{
    public TurbineModelCapabilities EffectiveCapabilities =>
        Capabilities ?? TurbineModelCapabilities.DefaultFor(Archetype);
    public TurbineRotorPhysics EffectiveRotorPhysics =>
        RotorPhysics ?? TurbineRotorPhysics.ComputeFallback(RotorDiameterM, RatedPowerMw, Archetype);
    public bool IsMegaClass =>
        string.Equals(SizeClass, "MEGA_CLASS", StringComparison.OrdinalIgnoreCase)
        || RequiredSubstationTier >= 4;

    public int EffectiveNominalSpinDownTicks =>
        NominalSpinDownTicks is >= 2 and <= 24
            ? NominalSpinDownTicks.Value
            : ComputeFallbackNominalSpinDownTicks(RotorDiameterM, RatedPowerMw, Archetype);

    public int EffectiveNominalSpinUpTicks =>
        NominalSpinUpTicks is >= 2 and <= 16
            ? NominalSpinUpTicks.Value
            : ComputeFallbackNominalSpinUpTicks(EffectiveNominalSpinDownTicks);

    public static int ComputeFallbackNominalSpinDownTicks(
        double rotorDiameterM,
        double ratedPowerMw,
        DrivetrainArchetype archetype)
    {
        double ddBonus = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 1.0 : 0.0;
        double est = 1.4 + ((Math.Max(40.0, rotorDiameterM) - 50.0) * 0.035) + (Math.Max(0.5, ratedPowerMw) * 0.44) + ddBonus;
        return Math.Clamp((int)Math.Round(est), 3, 18);
    }

    public static int ComputeFallbackNominalSpinUpTicks(int nominalSpinDownTicks) =>
        Math.Clamp((int)Math.Round(nominalSpinDownTicks * 0.58), 2, 10);

    public string FormatSizeClassLabel() => SizeClass.ToUpperInvariant() switch
    {
        "COMPACT_STARTER" => "COMPACT STARTER",
        "HEAVY_UTILITY" => "HEAVY UTILITY",
        "MEGA_CLASS" => "MEGA-CLASS (TIER 4)",
        _ => "STANDARD UTILITY"
    };
    public double InterpolatePowerMw(double windSpeedMps)
    {
        if (windSpeedMps < CutInWindSpeedMps || windSpeedMps >= CutOutWindSpeedMps || PowerCurvePoints.Count == 0)
        {
            return 0.0;
        }

        if (windSpeedMps <= PowerCurvePoints[0].WindSpeedMps)
        {
            return PowerCurvePoints[0].PowerMw;
        }

        for (int i = 1; i < PowerCurvePoints.Count; i++)
        {
            var prev = PowerCurvePoints[i - 1];
            var next = PowerCurvePoints[i];
            if (windSpeedMps <= next.WindSpeedMps)
            {
                double span = next.WindSpeedMps - prev.WindSpeedMps;
                if (span <= 0.0)
                {
                    return next.PowerMw;
                }

                double ratio = (windSpeedMps - prev.WindSpeedMps) / span;
                return prev.PowerMw + (ratio * (next.PowerMw - prev.PowerMw));
            }
        }

        return 0.0;
    }
}

public sealed record EventTriggerConditions(
    double? MinPrecipitationMmph = null,
    double? MinWindSpeedMps = null,
    double? MinAmbientTempC = null,
    double? MaxAmbientTempC = null,
    double? MaxSealIntegrityPct = null,
    int? IngressDelayTicks = null,
    double? MoistureSensorThresholdMmph = null);

public sealed record EventHiddenRootCause(string Subsystem, string InternalSummary);

public sealed record EventSurfaceSymptom(
    string Subsystem,
    string AlarmCode,
    AlarmSeverity Severity,
    string ScadaAlarmText,
    bool ForcesTurbineTrip,
    bool ClearedByControllerReboot);

public sealed record EventResolutionCriteria(
    string RequiredWorkOrderSubsystem,
    string RequiredWorkType,
    bool InspectionRevealsRootCause);

public sealed record EventTriggerSpec(
    string TriggerKind,
    string SourceTag,
    double BaseDailyProbability,
    string MapModifierKey,
    string ConditionSummary);

public sealed record EventOtHierarchyMapping(
    IReadOnlyList<string> Tier2HostTargets,
    IReadOnlyList<string> Tier3Controllers,
    IReadOnlyList<string> Tier4Sensors,
    IReadOnlyList<string> NonSensorOperationalSignals);

/// <summary>
/// Canonical Event definition validated by schemas/presets/event.schema.json (BL-046).
/// </summary>
public sealed record EventDefinition(
    string SchemaVersion,
    string EventId,
    string DisplayName,
    string Description,
    string Category,
    string Structure,
    string Scope,
    IReadOnlyList<string> EligibleMaps,
    IReadOnlyList<string> ExcludedMaps,
    double StressWeight,
    string ZoneScope,
    string RetriggerPolicy,
    int CooldownGameDays,
    IReadOnlyList<EventTriggerSpec> Triggers,
    IReadOnlyList<string> ChainsFrom,
    IReadOnlyList<string> ChainsTo,
    EventHiddenRootCause HiddenRootCause,
    EventSurfaceSymptom SurfaceSymptom,
    IReadOnlyList<string> CorroboratingClues,
    EventResolutionCriteria ResolutionCriteria,
    EventOtHierarchyMapping OtHierarchyMapping,
    string EngineReadiness = "SHIPPED_READY",
    IReadOnlyList<string>? BacklogDependencies = null,
    IReadOnlyDictionary<string, double>? MapWeightOverrides = null,
    EventTriggerConditions? TriggerConditions = null,
    IReadOnlyList<string>? InspectionClueTemplates = null,
    IReadOnlyList<PlayerOutputDirective>? PlayerOutputs = null);

public sealed record WrenchTriggerSpec(
    string TriggerKind,
    double BaseDailyProbability,
    string MapModifierKey,
    string ConditionSummary);

public sealed record WrenchOtHierarchyMapping(
    string Tier2HostTarget,
    string Tier3Controller,
    IReadOnlyList<string> Tier4SensorsAffected,
    IReadOnlyList<string> NonSensorSignals);

/// <summary>
/// Canonical ambient Chaos Wrench definition validated by schemas/presets/wrench.schema.json (BL-046).
/// </summary>
public sealed record WrenchDefinition(
    string SchemaVersion,
    string WrenchId,
    string DisplayName,
    string Description,
    string Category,
    string Scope,
    IReadOnlyList<string> EligibleMaps,
    double StressWeight,
    int CooldownGameDays,
    WrenchTriggerSpec Trigger,
    string TargetSelection,
    WrenchOtHierarchyMapping OtHierarchyMapping,
    bool RemoteResetClears,
    bool RequiresPhysicalDispatch,
    IReadOnlyList<string> EscalationChainsTo,
    string EngineReadiness = "SHIPPED_READY",
    IReadOnlyList<string>? BacklogDependencies = null,
    string? SurfaceAlarmCode = null,
    AlarmSeverity? SurfaceAlarmSeverity = null,
    string? SurfaceAlarmText = null,
    IReadOnlyList<PlayerOutputDirective>? PlayerOutputs = null);

public sealed record MapEnvironmentProfile(
    string ClimateZone = "TEMPERATE_PLAINS",
    double LatitudeDeg = 41.2,
    double ElevationM = 640.0,
    double PrevailingWindDeg = 240.0,
    double MeanWindSpeedMps = 8.6,
    double TurbulenceIntensityRatio = 0.13,
    double BaselineAmbientTempC = 12.5,
    double SeasonalTempAmplitudeC = 19.5,
    double VegetationFuelDensity = 0.62,
    double MarineSaltExposure = 0.0,
    double CoastalTsunamiRisk = 0.0)
{
    public static readonly MapEnvironmentProfile DefaultTemperatePlains = new();
}

public sealed record MapEconomyProfile(
    double TurbineBuildCapexMultiplier = 1.0,
    double FoundationCapexMultiplier = 1.0,
    double CrewHiringCostMultiplier = 1.0,
    double CrewPayrollMultiplier = 1.0,
    double ContractorDispatchMultiplier = 1.0,
    double HeavyLiftCostMultiplier = 1.0,
    double BaseWholesalePriceUsdPerMwh = 48.0,
    double PeakEveningPriceMultiplier = 1.4,
    string ElectricityPricePattern = "BALANCED_DIURNAL")
{
    public static readonly MapEconomyProfile Default = new();
}

public sealed record SeasonalDemandMultipliers(
    double SpringFall = 0.92,
    double Summer = 1.18,
    double Winter = 1.05)
{
    public static readonly SeasonalDemandMultipliers Default = new();
}

public sealed record BaseloadMixProfile(
    double Nuclear = 0.7,
    double Hydro = 0.6,
    double CoalGas = 1.3)
{
    public static readonly BaseloadMixProfile Default = new();
}

public sealed record MapMarketProfile(
    double PpaShareRatio = 0.60,
    double PpaPriceUsdPerMwh = 44.0,
    double MonthlyDemandGrowthPct = 1.8,
    double BasePeakDemandMw = 22.0,
    double TransmissionLineCapMw = 145.0,
    double PoiRampRateLimitMwPerMin = 8.0,
    SeasonalDemandMultipliers? SeasonalDemandMultipliers = null,
    IReadOnlyList<double>? HourlyDemandWeights = null,
    IReadOnlyList<double>? HourlyPriceOffsetsUsdPerMwh = null,
    BaseloadMixProfile? BaseloadMix = null,
    double StateRecUsdPerMwh = 4.0)
{
    public static readonly double[] DefaultHourlyDemand =
        [0.46, 0.42, 0.40, 0.41, 0.45, 0.56, 0.70, 0.84, 0.92, 0.95, 0.96, 0.97, 0.96, 0.98, 1.00, 1.04, 1.10, 1.18, 1.22, 1.16, 1.04, 0.88, 0.70, 0.56];

    public static readonly double[] DefaultHourlyPriceOffsets =
        [-46.0, -56.0, -60.0, -58.0, -48.0, -24.0, -8.0, 2.0, 6.0, 4.0, 2.0, 4.0, 6.0, 8.0, 10.0, 14.0, 22.0, 30.0, 34.0, 26.0, 12.0, -2.0, -18.0, -32.0];

    public static readonly MapMarketProfile Default = new(
        SeasonalDemandMultipliers: SeasonalDemandMultipliers.Default,
        HourlyDemandWeights: DefaultHourlyDemand,
        HourlyPriceOffsetsUsdPerMwh: DefaultHourlyPriceOffsets,
        BaseloadMix: BaseloadMixProfile.Default);

    public SeasonalDemandMultipliers SafeSeasonal => SeasonalDemandMultipliers ?? SeasonalDemandMultipliers.Default;
    public IReadOnlyList<double> SafeDemandWeights => HourlyDemandWeights is { Count: 24 } ? HourlyDemandWeights : DefaultHourlyDemand;
    public IReadOnlyList<double> SafePriceOffsets => HourlyPriceOffsetsUsdPerMwh is { Count: 24 } ? HourlyPriceOffsetsUsdPerMwh : DefaultHourlyPriceOffsets;
    public BaseloadMixProfile SafeBaseloadMix => BaseloadMix ?? BaseloadMixProfile.Default;
}

public sealed record MapModifierProfile(
    double WildfireRisk = 1.0,
    double IcingRisk = 1.0,
    double HeatWaveRisk = 1.0,
    double DustFoulingRisk = 1.0,
    double SevereStormRisk = 1.0,
    double WindShearTurbulenceRisk = 1.0,
    double FlashFloodRisk = 1.0,
    double SeismicRisk = 0.2,
    double MarineCorrosionRisk = 0.0,
    double HurricaneNoreasterRisk = 0.0,
    double WildlifeActivityRisk = 1.0,
    double CommunityScrutinyRisk = 1.0,
    double TrespassSecurityRisk = 1.0,
    double UtilityPspsRisk = 0.3,
    double LegacyAgingWearRisk = 1.0)
{
    public static readonly MapModifierProfile Default = new();

    public double ResolveMultiplier(string? modifierKey) =>
        (modifierKey ?? "NONE").Trim() switch
        {
            "NONE" or "" => 1.0,
            "wildfireRisk" => WildfireRisk,
            "icingRisk" => IcingRisk,
            "heatWaveRisk" => HeatWaveRisk,
            "dustFoulingRisk" => DustFoulingRisk,
            "severeStormRisk" => SevereStormRisk,
            "windShearTurbulenceRisk" => WindShearTurbulenceRisk,
            "flashFloodRisk" => FlashFloodRisk,
            "seismicRisk" => SeismicRisk,
            "marineCorrosionRisk" => MarineCorrosionRisk,
            "hurricaneNoreasterRisk" => HurricaneNoreasterRisk,
            "wildlifeActivityRisk" => WildlifeActivityRisk,
            "communityScrutinyRisk" => CommunityScrutinyRisk,
            "trespassSecurityRisk" => TrespassSecurityRisk,
            "utilityPspsRisk" => UtilityPspsRisk,
            "legacyAgingWearRisk" => LegacyAgingWearRisk,
            _ => 1.0
        };
}

public enum WindRegimeType
{
    PERSISTENT_CORRIDOR,
    SYNOPTIC_FRONTAL_BIMODAL,
    DIURNAL_COASTAL_BREEZE,
    GUSTY_DESERT_LULLS,
    SUSTAINED_LAKES_GALES,
    MARINE_HIGH_CAPACITY,
    CANYON_MONSOON_REVERSAL,
    FRONT_RANGE_VARIABLE
}

public sealed record WindRegimeProfile(
    WindRegimeType RegimeType = WindRegimeType.PERSISTENT_CORRIDOR,
    double SecondaryWindDeg = 240.0,
    double DirectionalSpreadDeg = 17.5,
    double DiurnalSpeedAmplitudeMps = 1.6,
    double DiurnalDirectionSwingDeg = 8.0,
    double GustVariabilityScale = 1.0,
    double LullProbabilityPerDay = 0.04,
    double GalePersistenceHours = 8.0,
    double FrontalFlipIntervalDays = 0.0)
{
    public static readonly WindRegimeProfile Default = new();
}

/// <summary>
/// Shared diurnal wind-regime bearing math reused by both MapPresetLoader (Tick 0) and
/// WeatherSiteEngine (Tick 1+) so startup wind directions and turbine headings match seamlessly.
/// </summary>
public static class WindRegimeMath
{
    public static double NormalizeSignedAngle(double deg)
    {
        double a = deg % 360.0;
        if (a > 180.0) a -= 360.0;
        if (a <= -180.0) a += 360.0;
        return a;
    }

    public static double ComputeDiurnalBaseBearingDeg(
        double prevailingWindDeg,
        double synopticBearingDeg,
        WindRegimeProfile regime,
        double hourOfDay)
    {
        if (regime.RegimeType == WindRegimeType.DIURNAL_COASTAL_BREEZE)
        {
            double onshoreWeight = 0.5 + (0.5 * Math.Sin((hourOfDay - 9.0) * (Math.PI / 12.0)));
            double swingDeg = NormalizeSignedAngle(regime.SecondaryWindDeg - prevailingWindDeg);
            return (prevailingWindDeg + ((1.0 - onshoreWeight) * swingDeg) + 360.0) % 360.0;
        }

        return synopticBearingDeg;
    }

    public static double ComputeDiurnalBreezeShiftDeg(WindRegimeProfile regime, double hourOfDay) =>
        (regime.RegimeType == WindRegimeType.DIURNAL_COASTAL_BREEZE ? 4.0 : Math.Min(28.0, regime.DiurnalDirectionSwingDeg * 0.45))
        * Math.Sin((hourOfDay - 9.0) * (Math.PI / 12.0));

    public static double ComputeStartupWindDirectionDeg(
        double prevailingWindDeg,
        WindRegimeProfile regime,
        double hourOfDay = 6.0)
    {
        double baseBearing = ComputeDiurnalBaseBearingDeg(prevailingWindDeg, prevailingWindDeg, regime, hourOfDay);
        double shift = ComputeDiurnalBreezeShiftDeg(regime, hourOfDay);
        double clampedShift = Math.Clamp(shift, -regime.DirectionalSpreadDeg, regime.DirectionalSpreadDeg);
        double rounded = Math.Round(((baseBearing + clampedShift) % 360.0 + 360.0) % 360.0, 1);
        return rounded >= 360.0 ? 0.0 : rounded;
    }
}

public sealed record BatActivityProfile(
    bool Enabled = true,
    int ActiveStartDay = 105,
    int ActiveEndDay = 293,
    int PeakStartDay = 196,
    int PeakEndDay = 283,
    double MinTempC = 4.5,
    double PeakIntensityScale = 1.0)
{
    public static readonly BatActivityProfile Default = new();
    public static readonly BatActivityProfile Disabled = new(Enabled: false, ActiveStartDay: 196, ActiveEndDay: 288, PeakStartDay: 196, PeakEndDay: 288, MinTempC: 4.5, PeakIntensityScale: 0.0);

    public bool IsDayInActiveSeason(int dayOfYear) =>
        Enabled && dayOfYear >= ActiveStartDay && dayOfYear <= ActiveEndDay;

    public bool IsDayInPeakSeason(int dayOfYear) =>
        Enabled && dayOfYear >= PeakStartDay && dayOfYear <= PeakEndDay;

    /// <summary>
    /// Computes seasonal, nighttime, low-wind, temperature-gated bat baseline activity ratio (0..0.95).
    /// Anchored to USFWS/REWI guidance: nighttime only (19:30-05:30), wind &lt; 6.0 m/s, nacelle temp &gt;= MinTempC (4.5 C).
    /// </summary>
    public double EvaluateBaselineActivityRatio(int dayOfYear, double hourOfDay, double ambientTempC, double windSpeedMps)
    {
        if (!Enabled || !IsDayInActiveSeason(dayOfYear))
        {
            return 0.0;
        }
        bool isNighttime = hourOfDay >= 19.5 || hourOfDay <= 5.5;
        if (!isNighttime || windSpeedMps >= 6.0 || ambientTempC < MinTempC)
        {
            return 0.0;
        }

        double tempFactor = Math.Clamp((ambientTempC - MinTempC) / 7.5, 0.25, 1.0);
        double seasonBase = IsDayInPeakSeason(dayOfYear) ? 0.62 : 0.36;
        return Math.Round(Math.Clamp(seasonBase * tempFactor * Math.Max(0.0, PeakIntensityScale), 0.0, 0.95), 3);
    }

    public static string FormatDayOfYearMonthDay(int dayOfYear)
    {
        int clamped = Math.Clamp(dayOfYear, 1, 365);
        var dt = new DateTime(2025, 1, 1).AddDays(clamped - 1);
        return dt.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);
    }

    public string FormatSeasonSummary() =>
        !Enabled
            ? "Not applicable on this site"
            : $"Season: {FormatDayOfYearMonthDay(ActiveStartDay)} to {FormatDayOfYearMonthDay(ActiveEndDay)} (Peak {FormatDayOfYearMonthDay(PeakStartDay)} to {FormatDayOfYearMonthDay(PeakEndDay)})";
}

public sealed record MapSiteModifiers(
    double PrevailingWindDeg,
    string TerrainRoughnessClass,
    string FoundationType,
    double FoundationCapexMultiplier,
    string SoilResistivityRisk,
    bool WildlifeCurtailmentEnabled,
    bool? ShadowFlickerEnabled = null,
    bool? ResidentialNoisePermitEnabled = null,
    BatActivityProfile? BatActivityProfile = null)
{
    public bool EffectiveShadowFlickerEnabled(SiteAccessMode accessMode = SiteAccessMode.ONSHORE) =>
        ShadowFlickerEnabled ?? (accessMode == SiteAccessMode.ONSHORE);

    public bool EffectiveResidentialNoisePermitEnabled(SiteAccessMode accessMode = SiteAccessMode.ONSHORE) =>
        ResidentialNoisePermitEnabled ?? (accessMode == SiteAccessMode.ONSHORE);

    public BatActivityProfile EffectiveBatActivityProfile(SiteAccessMode accessMode = SiteAccessMode.ONSHORE) =>
        BatActivityProfile ?? (accessMode == SiteAccessMode.ONSHORE ? BatActivityProfile.Default : BatActivityProfile.Disabled);
}

public sealed record MapBessConfig(
    double RatedPowerMw,
    double CapacityMwh,
    double InitialSocPct,
    double InitialSohPct,
    string UseCaseProfile = "CURTAILMENT_CAPTURE");

public sealed record TurbineInitialConditionOverrides(
    double? OperatingHours = null,
    double? GearboxOilLevelPct = null,
    double? GearboxWearPct = null,
    double? HousingSealIntegrityPct = null,
    double? LeadingEdgeErosionPct = null,
    double? OverallHealthPct = null);

public sealed record StartupNumericRange(double Min, double Max);

public sealed record StartupIntRange(int Min, int Max);

public sealed record StartupCableTwistProfile(
    StartupNumericRange? NormalAbsTurnsRange = null,
    StartupIntRange? UrgentCountRange = null,
    StartupNumericRange? UrgentAbsTurnsRange = null,
    double? UrgentProbabilityPerUnit = null);

public sealed record StartupComplianceProfile(
    StartupIntRange? DueDayRange = null,
    double OverdueProbability = 0.0,
    StartupIntRange? OverdueDaysRange = null,
    int ScriptedDueSoonCount = 0,
    StartupIntRange? ScriptedDueSoonDayRange = null);

public sealed record StartupEquipmentInspectionsProfile(
    StartupNumericRange? YawBrakeAgeRatioRange = null,
    StartupNumericRange? GearboxOilAgeRatioRange = null,
    StartupNumericRange? BladeHeaterAgeRatioRange = null,
    StartupNumericRange? HvacAgeRatioRange = null,
    StartupNumericRange? YawBatteryAgeRatioRange = null,
    StartupNumericRange? PitchExerciseAgeRatioRange = null,
    double OverdueProbability = 0.0,
    double OverdueMaxExtraRatio = 0.0);

public sealed record StartupDieselConditionProfile(
    StartupNumericRange? StarterBatteryVoltageRange = null,
    StartupIntRange? LastTestAgeDaysRange = null,
    StartupNumericRange? HoursSinceServiceRange = null,
    StartupNumericRange? TotalRuntimeHoursRange = null,
    StartupNumericRange? LifespanPctRange = null);

public sealed record MapStartupConditionProfile(
    StartupCableTwistProfile? CableTwist = null,
    StartupComplianceProfile? ComplianceWindows = null,
    StartupEquipmentInspectionsProfile? EquipmentInspections = null,
    StartupDieselConditionProfile? DieselGenerator = null,
    StartupIntRange? TotalOverdueInspectionsRange = null);

public sealed record UnitStartupConditionOverrides(
    StartupNumericRange? CableTwistAbsRange = null,
    double? CableTwistUrgentProbability = null,
    StartupIntRange? ComplianceDueDayRange = null,
    double? ComplianceOverdueProbability = null,
    double? InspectionAgeRatioMultiplier = null);

public sealed record TurbinePlacementPreset(
    string TurbineId,
    string ModelId,
    string FeederId,
    Point2D Position,
    TurbineInitialConditionOverrides? InitialConditionOverrides = null,
    UnitStartupConditionOverrides? StartupConditionOverrides = null);

public sealed record ExpansionPadPreset(
    int PadIndex,
    string TurbineId,
    string FeederId,
    Point2D Position,
    int SubstationTierRequired,
    IReadOnlyList<string> AdjacentLotoUnitIds,
    IReadOnlyList<string> CraneCorridorUnitIds);

public sealed record BessModelPreset(
    string SchemaVersion,
    string ModelId,
    string DisplayName,
    string Manufacturer,
    string SizeClass,
    int RequiredSubstationTier,
    double NominalPowerMw,
    double NominalCapacityKwh,
    double CapexUsd,
    double RoundTripEfficiencyRatio,
    double CycleWearMultiplier,
    string CoolingType,
    int BuildDurationTicks,
    int RepowerDurationTicks,
    string Description)
{
    public const string Legacy1MwhId = "bess-generac-1mwh";
    public const string Standard4MwhId = "bess-tesla-megapack-2xl-4mwh";
    public const string HighDensity8MwhId = "bess-envision-8mwh";

    public double NominalCapacityMwh => NominalCapacityKwh / 1000.0;
    public double CapexPerMwhUsd => NominalCapacityMwh > 0.001 ? CapexUsd / NominalCapacityMwh : 0.0;
    public double DurationHours => NominalPowerMw > 0.001 ? NominalCapacityMwh / NominalPowerMw : 0.0;

    public string FormatSizeClassLabel() => SizeClass.ToUpperInvariant() switch
    {
        "LEGACY_COMPACT" => "Legacy Compact",
        "HIGH_DENSITY" => "High Density",
        _ => "Standard Utility"
    };

    public static (string ModelId, double Rte, double CycleWear) InferLegacySpecs(double nominalCapacityKwh)
    {
        if (nominalCapacityKwh <= 1500.0) return (Legacy1MwhId, 0.86, 1.15);
        if (nominalCapacityKwh >= 6000.0) return (HighDensity8MwhId, 0.92, 0.85);
        return (Standard4MwhId, 0.90, 1.00);
    }
}

public sealed record BessExpansionSlotPreset(
    int SlotIndex,
    string RackId,
    int RequiredSubstationTier,
    double NominalPowerMw,
    double NominalCapacityKwh,
    double BaseCapexUsd,
    string RackSpecLabel,
    bool IsStarterRack,
    double InitialCellHealthPct = 99.0,
    string? DefaultModelId = null);

public sealed record MapDayOneTriggerConfig(
    bool Enabled = false,
    int EarliestHour = 8,
    int LatestHour = 14,
    bool ExcludeCatastrophic = true);

public sealed record StartingPlantCrewPreset(
    string UnitCode,
    CrewExperienceTier Tier,
    double InitialStaminaPct = 100.0,
    double InitialBurnoutPct = 0.0);

/// <summary>
/// Canonical US-State Map preset validated by schemas/presets/map.schema.json (BL-046).
/// </summary>
public sealed record MapPreset(
    string SchemaVersion,
    string MapId,
    string DisplayName,
    string Description,
    string UsState,
    string RegionCode,
    string Biome,
    string SiteAccessMode,
    string Difficulty,
    string StartingArchetype,
    ulong DefaultSeed,
    int SimulatedMinutesPerTick,
    double StartingCashUsd,
    int StartingTurbineCount,
    int MaxPads,
    int MaxFeeders,
    string GeometryType,
    MapSiteModifiers SiteModifiers,
    MapEnvironmentProfile EnvironmentProfile,
    MapEconomyProfile EconomyProfile,
    IReadOnlyList<string> AvailableTurbineModels,
    MapBessConfig StartingBessConfig,
    MapModifierProfile ModifierProfile,
    IReadOnlyList<TurbinePlacementPreset> TurbinePlacements,
    IReadOnlyList<ExpansionPadPreset> ExpansionPads,
    string EngineReadiness = "SHIPPED_READY",
    IReadOnlyList<string>? BacklogDependencies = null,
    MapMarketProfile? MarketProfile = null,
    IReadOnlyList<BessExpansionSlotPreset>? BessExpansionSlots = null,
    double? MaxRotorDiameterM = null,
    bool AllowMegaTurbines = false,
    double StartingDieselFuelPct = 80.0,
    WindRegimeProfile? WindRegimeProfile = null,
    int ChaosHoldDays = 0,
    MapDayOneTriggerConfig? DayOneTrigger = null,
    IReadOnlyList<StartingPlantCrewPreset>? StartingPlantCrews = null,
    IReadOnlyList<string>? StartingInstalledUpgrades = null,
    MapStartupConditionProfile? StartupConditionProfile = null,
    IReadOnlyList<string>? AvailableBessModels = null)
{
    public MapMarketProfile SafeMarketProfile => MarketProfile ?? MapMarketProfile.Default;
    public IReadOnlyList<BessExpansionSlotPreset> SafeBessExpansionSlots => BessExpansionSlots ?? Array.Empty<BessExpansionSlotPreset>();
    public IReadOnlyList<string> SafeAvailableBessModels => AvailableBessModels ?? [BessModelPreset.Legacy1MwhId, BessModelPreset.Standard4MwhId, BessModelPreset.HighDensity8MwhId];
    public WindRegimeProfile SafeWindRegimeProfile => WindRegimeProfile ?? WindRegimeProfile.Default;
    public IReadOnlyList<StartingPlantCrewPreset> SafeStartingPlantCrews => StartingPlantCrews ?? Array.Empty<StartingPlantCrewPreset>();
    public IReadOnlyList<string> SafeStartingInstalledUpgrades => StartingInstalledUpgrades ?? Array.Empty<string>();
}

public sealed record LoadedMapBundle(
    MapPreset Map,
    IReadOnlyDictionary<string, TurbineModelPreset> TurbineModels,
    IReadOnlyDictionary<string, EventDefinition> Events,
    IReadOnlyDictionary<string, WrenchDefinition> Wrenches,
    IReadOnlyDictionary<string, BessModelPreset>? BessModels = null)
{
    public IReadOnlyDictionary<string, BessModelPreset> SafeBessModels =>
        BessModels ?? EmptyBessModels;

    private static readonly IReadOnlyDictionary<string, BessModelPreset> EmptyBessModels =
        new Dictionary<string, BessModelPreset>(0, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Single source of truth for verifying whether a declarative EventDefinition or WrenchDefinition
/// is eligible on a given US-state MapPreset. Shared by ChaosEngine and presentation-layer adapters.
/// </summary>
public static class ChaosCatalogEligibility
{
    public static bool IsEventEligible(
        EventDefinition ev,
        string mapId,
        MapEnvironmentProfile env,
        string siteAccessMode,
        bool includePlannedGate = false)
    {
        if (!includePlannedGate && string.Equals(ev.EngineReadiness, "PLANNED_GATE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(ev.Scope, "ONSHORE_ONLY", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(siteAccessMode, "ONSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(ev.Scope, "OFFSHORE_ONLY", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(siteAccessMode, "OFFSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (ev.ExcludedMaps.Any(m => string.Equals(m, mapId, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        bool matchesAll = ev.EligibleMaps.Any(m => string.Equals(m, "ALL", StringComparison.OrdinalIgnoreCase));
        if (!matchesAll && !ev.EligibleMaps.Any(m => string.Equals(m, mapId, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // Physical fuel guard: brush wildfires cannot ignite on sparse desert / marine sites (< 0.20 fuel density).
        if (string.Equals(ev.EventId, "brush-wildfire-front", StringComparison.OrdinalIgnoreCase)
            && env.VegetationFuelDensity < 0.20)
        {
            return false;
        }

        return true;
    }

    public static bool IsEventEligible(EventDefinition ev, MapPreset map, bool includePlannedGate = false) =>
        IsEventEligible(ev, map.MapId, map.EnvironmentProfile, map.SiteAccessMode, includePlannedGate);

    public static bool IsWrenchEligible(
        WrenchDefinition wrench,
        string mapId,
        string siteAccessMode,
        bool includePlannedGate = false)
    {
        if (!includePlannedGate && string.Equals(wrench.EngineReadiness, "PLANNED_GATE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(wrench.Scope, "ONSHORE_ONLY", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(siteAccessMode, "ONSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(wrench.Scope, "OFFSHORE_ONLY", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(siteAccessMode, "OFFSHORE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool matchesAll = wrench.EligibleMaps.Any(m => string.Equals(m, "ALL", StringComparison.OrdinalIgnoreCase));
        return matchesAll || wrench.EligibleMaps.Any(m => string.Equals(m, mapId, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsWrenchEligible(WrenchDefinition wrench, MapPreset map, bool includePlannedGate = false) =>
        IsWrenchEligible(wrench, map.MapId, map.SiteAccessMode, includePlannedGate);
}
