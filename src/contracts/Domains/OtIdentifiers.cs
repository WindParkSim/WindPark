using System.Collections.Concurrent;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Canonical Tier-3 controller module IDs for Plant, Substation, MV Collector Feeders,
/// Station Aux (UPS/ATS), Backup Diesel, and BESS assets.
/// </summary>
public static class PlantControllerIds
{
    public const string BesPlcBms = "BES-001-PLC-BMS";
    public const string BesPlcPcs = "BES-001-PLC-PCS";
    public const string BesRtuSafe = "BES-001-RTU-SAFE";
    public const string SubRtuXfmr = "SUB-001-RTU-XFMR";
    public const string SubIedPoi = "SUB-001-IED-POI";
    public const string SubRtuAux = "SUB-001-RTU-AUX";
    public const string SubIdsGw = "SUB-001-IDS-GW";
    public const string Fdr1Ied = "FDR-001-IED";
    public const string Fdr2Ied = "FDR-002-IED";
    public const string UpsPlc = "UPS-001-PLC";
    public const string AtsPlc = "ATS-001-PLC";
    public const string GenRtuAux = "GEN-001-RTU-AUX";

    private static readonly ConcurrentDictionary<string, string> FeederIedCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, string> BessRackCellIoCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the cached canonical protective relay IED ID for an MV collector feeder (e.g. <c>FDR-001-IED</c>).
    /// </summary>
    public static string FeederIed(string feederId)
    {
        if (string.IsNullOrWhiteSpace(feederId))
        {
            throw new ArgumentException("Feeder ID is required.", nameof(feederId));
        }

        return FeederIedCache.GetOrAdd(
            feederId.Trim(),
            static key => $"{key.ToUpperInvariant()}-IED");
    }

    /// <summary>
    /// Returns the cached canonical cell and converter I/O module ID for a BESS rack (e.g. <c>BES-101-IO-CELL</c>).
    /// </summary>
    public static string BessRackCellIo(string rackId)
    {
        if (string.IsNullOrWhiteSpace(rackId))
        {
            throw new ArgumentException("BESS rack ID is required.", nameof(rackId));
        }

        return BessRackCellIoCache.GetOrAdd(
            rackId.Trim(),
            static key => $"{key.ToUpperInvariant()}-IO-CELL");
    }
}

/// <summary>
/// Canonical Tier-3 controller module IDs for Site Weather, Civil Drainage, Physical Security (PIDS/PACS),
/// and Core OT-IDS Gateway assets.
/// </summary>
public static class WeatherControllerIds
{
    public const string Met1Rtu = "MET-001-RTU";
    public const string Met2Rtu = "MET-002-RTU";
    public const string Clv1Rtu = "CLV-001-RTU";
    public const string Fnc1PidsPnl = "FNC-001-PIDS-PNL";
    public const string Fnc2PidsPnl = "FNC-002-PIDS-PNL";
    public const string Gat1PacsPnl = "GAT-001-PACS-PNL";
    public const string Adm1PacsPnl = "ADM-001-PACS-PNL";
    public const string Adm1IdsGw = "ADM-001-IDS-GW";
}

/// <summary>
/// Canonical Tier-4 static singleton sensor IDs for Plant, Substation, MV Collector Feeders,
/// Station Aux (UPS/ATS), Backup Diesel, BESS Bank, and Substation/BESS Security &amp; OT-IDS instrumentation.
/// </summary>
public static class PlantSensorIds
{
    // Substation 138 kV POI & MPT
    public const string SubPoiMw = "SUB-001-POI-MW";
    public const string SubPoiHz = "SUB-001-POI-HZ";
    public const string SubPoiDlr = "SUB-001-POI-DLR";
    public const string SubXfmrOil = "SUB-001-XFMR-OIL";
    public const string SubXfmrWdg = "SUB-001-XFMR-WDG";
    public const string SubXfmrDga = "SUB-001-XFMR-DGA";
    public const string SubXfmrBuch = "SUB-001-XFMR-BUCH";
    public const string SubBrkSf6 = "SUB-001-BRK-SF6";
    public const string SubPoiSync = "SUB-001-POI-SYNC";
    public const string SubPoiPf = "SUB-001-POI-PF";
    public const string SubPoiKv = "SUB-001-POI-KV";
    public const string SubDc125v = "SUB-001-DC-125V";
    public const string SubAuxBusV = "SUB-001-AUX-BUSV";
    public const string SubPtpClk = "SUB-001-PTP-CLK";
    public const string SubDoorPacs = "SUB-001-DOOR-PACS";
    public const string SubThrmCam = "SUB-001-THRM-CAM";
    public const string SubMotCam = "SUB-001-MOT-CAM";
    public const string SubOtIds = "SUB-001-OT-IDS";

    // BESS Yard System Bank
    public const string BesSysCap = "BES-001-SYS-CAP";
    public const string BesSysStored = "BES-001-SYS-STORED";
    public const string BesSysSoc = "BES-001-SYS-SOC";
    public const string BesSysChgA = "BES-001-SYS-CHG-A";
    public const string BesSysDisA = "BES-001-SYS-DIS-A";
    public const string BesSysTemp = "BES-001-SYS-TEMP";
    public const string BesSysVolt = "BES-001-SYS-VOLT";
    public const string BesPcsPf = "BES-001-PCS-PF";
    public const string BesOffgasH2 = "BES-001-OFFGAS-H2";
    public const string BesOffgasCo = "BES-001-OFFGAS-CO";
    public const string BesHvacTmp = "BES-001-HVAC-TMP";
    public const string BesDcImd = "BES-001-DC-IMD";
    public const string BesCabTmpr = "BES-001-CAB-TMPR";
    public const string BesThrmCam = "BES-001-THRM-CAM";
    public const string BesMotCam = "BES-001-MOT-CAM";
    public const string BesOtIds = "BES-001-OT-IDS";

    // MV Collector Feeders
    public const string Fdr1Pwr = "FDR-001-PWR";
    public const string Fdr1Curr = "FDR-001-CURR";
    public const string Fdr2Pwr = "FDR-002-PWR";
    public const string Fdr2Curr = "FDR-002-CURR";

    // Station Emergency UPS & Automatic Transfer Switch
    public const string UpsOutV = "UPS-001-OUT-V";
    public const string UpsSoc = "UPS-001-SOC";
    public const string UpsChgA = "UPS-001-CHG-A";
    public const string UpsInvT = "UPS-001-INV-T";
    public const string AtsBusV = "ATS-001-BUS-V";
    public const string AtsState = "ATS-001-STATE";

    // Backup Diesel Generator
    public const string GenOutV = "GEN-001-OUT-V";
    public const string GenAuxDsl = "GEN-001-AUX-DSL";
    public const string GenDslTemp = "GEN-001-DSL-TEMP";
    public const string GenDslOilP = "GEN-001-DSL-OILP";
    public const string GenDslRun = "GEN-001-DSL-RUN";
    public const string GenDslHrs = "GEN-001-DSL-HRS";
    public const string GenPwrKw = "GEN-001-PWR-KW";
    public const string GenStatTemp = "GEN-001-STAT-TEMP";
    public const string GenPadVib = "GEN-001-PAD-VIB";
    public const string GenOilTemp = "GEN-001-OIL-TEMP";
    public const string GenFuelFlow = "GEN-001-FUEL-FLOW";
    public const string GenEngRpm = "GEN-001-ENG-RPM";
    public const string GenBattV = "GEN-001-BATT-V";
}

/// <summary>
/// Canonical Tier-4 static sensor IDs for Site Weather, Meteorological, Civil Flood,
/// Physical Security (PIDS/PACS/Radar/Seismic/Biometric/Glass-Break), and Admin OT-IDS instrumentation.
/// </summary>
public static class WeatherSensorIds
{
    public const string Met1Anem90 = "MET-001-ANEM-90";
    public const string Met1Vane90 = "MET-001-VANE-90";
    public const string Met1Anem40 = "MET-001-ANEM-40";
    public const string Met2Lidar = "MET-002-LIDAR";
    public const string Met2Gust = "MET-002-GUST";
    public const string Met1Temp = "MET-001-TEMP";
    public const string Met1Smoke = "MET-001-SMOKE";
    public const string Met1Dust = "MET-001-DUST";
    public const string Met1Baro = "MET-001-BARO";
    public const string Met1Humid = "MET-001-HUMID";
    public const string Met1Dens = "MET-001-DENS";
    public const string Met1AvianRdr = "MET-001-AVIAN-RDR";
    public const string Met1BatDet = "MET-001-BAT-DET";
    public const string Met2Ice = "MET-002-ICE";
    public const string Met1Rain = "MET-001-RAIN";
    public const string Clv1Flood = "CLV-001-FLOOD";
    public const string Fnc1Pids = "FNC-001-PIDS";
    public const string Fnc1Radar = "FNC-001-RADAR";
    public const string Fnc1Seismic = "FNC-001-SEISMIC";
    public const string Fnc2Pids = "FNC-002-PIDS";
    public const string Fnc2Radar = "FNC-002-RADAR";
    public const string Fnc2Seismic = "FNC-002-SEISMIC";
    public const string Gat1Pacs = "GAT-001-PACS";
    public const string Gat2Pacs = "GAT-002-PACS";
    public const string Adm1Pacs = "ADM-001-PACS";
    public const string Adm1Biom = "ADM-001-BIOM";
    public const string Adm1Glass = "ADM-001-GLASS";
    public const string Adm1OtIds = "ADM-001-OT-IDS";
}

/// <summary>
/// Canonical suffix constants for all 64 per-turbine Tier-4 sensor descriptors.
/// </summary>
public static class TurbineSensorSuffix
{
    public const string GearSpd = "GEAR-SPD";
    public const string PitchRes = "PITCH-RES";
    public const string RotorAcoust = "ROTOR-ACOUST";
    public const string CmsVib = "CMS-VIB";
    public const string BrkWear = "BRK-WEAR";
    public const string BrkTemp = "BRK-TEMP";
    public const string OilLvl = "OIL-LVL";
    public const string OilTemp = "OIL-TEMP";
    public const string YawAzim = "YAW-AZIM";
    public const string YawTwist = "YAW-TWIST";
    public const string TwrVib = "TWR-VIB";
    public const string GndIed = "GND-IED";
    public const string BrkAux = "BRK-AUX";
    public const string LotoSw = "LOTO-SW";
    public const string StatRtd = "STAT-RTD";
    public const string MbrgRtd = "MBRG-RTD";
    public const string GenCool = "GEN-COOL";
    public const string GenRpm = "GEN-RPM";
    public const string ConvTmp = "CONV-TMP";
    public const string SmokeOpt = "SMOKE-OPT";
    public const string FireTmp = "FIRE-TMP";
    public const string MoistPrb = "MOIST-PRB";
    public const string NacEnv = "NAC-ENV";
    public const string BaseDoor = "BASE-DOOR";
    public const string HatchTmpr = "HATCH-TMPR";
    public const string LadderPir = "LADDER-PIR";
    public const string NacPir = "NAC-PIR";
    public const string LpsMon = "LPS-MON";
    public const string HeatRly = "HEAT-RLY";
    public const string HtrHrs = "HTR-HRS";
    public const string NacAnem = "NAC-ANEM";
    public const string LidarInfl = "LIDAR-INFL";
    public const string AnemTi = "ANEM-TI";
    public const string ConvDc = "CONV-DC";
    public const string ConvPf = "CONV-PF";
    public const string ConvSync = "CONV-SYNC";
    public const string ConvCool = "CONV-COOL";
    public const string PadXfmr = "PAD-XFMR";
    public const string GenPhases = "GEN-PHASES";
    public const string GenBrgDe = "GEN-BRG-DE";
    public const string GenBrgNde = "GEN-BRG-NDE";
    public const string OilDebris = "OIL-DEBRIS";
    public const string OilFiltDp = "OIL-FILT-DP";
    public const string PitchAsym = "PITCH-ASYM";
    public const string PitchResv = "PITCH-RESV";
    public const string BldStrain = "BLD-STRAIN";
    public const string LpsCnt = "LPS-CNT";
    public const string AviaLgt = "AVIA-LGT";
    public const string AirFilt = "AIR-FILT";
    public const string DampPos = "DAMP-POS";
    public const string HvacHrs = "HVAC-HRS";
    public const string HvacRun = "HVAC-RUN";
    public const string IceDet = "ICE-DET";
    public const string YawErr = "YAW-ERR";
    public const string ConvMvar = "CONV-MVAR";
    public const string YawBatt = "YAW-BATT";
    public const string YawBrkDep = "YAW-BRK-DEP";
    public const string YawMotTmp = "YAW-MOT-TMP";
    public const string GbxCflw = "GBX-CFLW";
    public const string GbxCfan = "GBX-CFAN";
    public const string ConvPbar = "CONV-PBAR";
    public const string ConvPrun = "CONV-PRUN";
    public const string CtopDt = "CTOP-DT";
    public const string GbrgRtd = "GBRG-RTD";
}

/// <summary>
/// Pre-allocated per-turbine Tier-4 sensor ID set cached once per TurbineId
/// so high-frequency evaluation and alarm emission allocate zero sensor-ID strings per tick.
/// </summary>
public sealed record TurbineSensorIds(
    string TurbineId,
    string GearSpd,
    string PitchRes,
    string RotorAcoust,
    string CmsVib,
    string BrkWear,
    string BrkTemp,
    string OilLvl,
    string OilTemp,
    string YawAzim,
    string YawTwist,
    string TwrVib,
    string GndIed,
    string BrkAux,
    string LotoSw,
    string StatRtd,
    string MbrgRtd,
    string GenCool,
    string GenRpm,
    string ConvTmp,
    string SmokeOpt,
    string FireTmp,
    string MoistPrb,
    string NacEnv,
    string BaseDoor,
    string HatchTmpr,
    string LadderPir,
    string NacPir,
    string LpsMon,
    string HeatRly,
    string HtrHrs,
    string NacAnem,
    string LidarInfl,
    string AnemTi,
    string ConvDc,
    string ConvPf,
    string ConvSync,
    string ConvCool,
    string PadXfmr,
    string GenPhases,
    string GenBrgDe,
    string GenBrgNde,
    string OilDebris,
    string OilFiltDp,
    string PitchAsym,
    string PitchResv,
    string BldStrain,
    string LpsCnt,
    string AviaLgt,
    string AirFilt,
    string DampPos,
    string HvacHrs,
    string HvacRun,
    string IceDet,
    string YawErr,
    string ConvMvar,
    string YawBatt,
    string YawBrkDep,
    string YawMotTmp,
    string GbxCflw,
    string GbxCfan,
    string ConvPbar,
    string ConvPrun,
    string CtopDt,
    string GbrgRtd)
{
    private static readonly ConcurrentDictionary<string, TurbineSensorIds> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<(string TurbineId, string Suffix), string> DynamicSuffixCache =
        new();

    public static TurbineSensorIds For(string turbineId) =>
        Cache.GetOrAdd(turbineId, static uid => new TurbineSensorIds(
            TurbineId: uid,
            GearSpd: $"{uid}-{TurbineSensorSuffix.GearSpd}",
            PitchRes: $"{uid}-{TurbineSensorSuffix.PitchRes}",
            RotorAcoust: $"{uid}-{TurbineSensorSuffix.RotorAcoust}",
            CmsVib: $"{uid}-{TurbineSensorSuffix.CmsVib}",
            BrkWear: $"{uid}-{TurbineSensorSuffix.BrkWear}",
            BrkTemp: $"{uid}-{TurbineSensorSuffix.BrkTemp}",
            OilLvl: $"{uid}-{TurbineSensorSuffix.OilLvl}",
            OilTemp: $"{uid}-{TurbineSensorSuffix.OilTemp}",
            YawAzim: $"{uid}-{TurbineSensorSuffix.YawAzim}",
            YawTwist: $"{uid}-{TurbineSensorSuffix.YawTwist}",
            TwrVib: $"{uid}-{TurbineSensorSuffix.TwrVib}",
            GndIed: $"{uid}-{TurbineSensorSuffix.GndIed}",
            BrkAux: $"{uid}-{TurbineSensorSuffix.BrkAux}",
            LotoSw: $"{uid}-{TurbineSensorSuffix.LotoSw}",
            StatRtd: $"{uid}-{TurbineSensorSuffix.StatRtd}",
            MbrgRtd: $"{uid}-{TurbineSensorSuffix.MbrgRtd}",
            GenCool: $"{uid}-{TurbineSensorSuffix.GenCool}",
            GenRpm: $"{uid}-{TurbineSensorSuffix.GenRpm}",
            ConvTmp: $"{uid}-{TurbineSensorSuffix.ConvTmp}",
            SmokeOpt: $"{uid}-{TurbineSensorSuffix.SmokeOpt}",
            FireTmp: $"{uid}-{TurbineSensorSuffix.FireTmp}",
            MoistPrb: $"{uid}-{TurbineSensorSuffix.MoistPrb}",
            NacEnv: $"{uid}-{TurbineSensorSuffix.NacEnv}",
            BaseDoor: $"{uid}-{TurbineSensorSuffix.BaseDoor}",
            HatchTmpr: $"{uid}-{TurbineSensorSuffix.HatchTmpr}",
            LadderPir: $"{uid}-{TurbineSensorSuffix.LadderPir}",
            NacPir: $"{uid}-{TurbineSensorSuffix.NacPir}",
            LpsMon: $"{uid}-{TurbineSensorSuffix.LpsMon}",
            HeatRly: $"{uid}-{TurbineSensorSuffix.HeatRly}",
            HtrHrs: $"{uid}-{TurbineSensorSuffix.HtrHrs}",
            NacAnem: $"{uid}-{TurbineSensorSuffix.NacAnem}",
            LidarInfl: $"{uid}-{TurbineSensorSuffix.LidarInfl}",
            AnemTi: $"{uid}-{TurbineSensorSuffix.AnemTi}",
            ConvDc: $"{uid}-{TurbineSensorSuffix.ConvDc}",
            ConvPf: $"{uid}-{TurbineSensorSuffix.ConvPf}",
            ConvSync: $"{uid}-{TurbineSensorSuffix.ConvSync}",
            ConvCool: $"{uid}-{TurbineSensorSuffix.ConvCool}",
            PadXfmr: $"{uid}-{TurbineSensorSuffix.PadXfmr}",
            GenPhases: $"{uid}-{TurbineSensorSuffix.GenPhases}",
            GenBrgDe: $"{uid}-{TurbineSensorSuffix.GenBrgDe}",
            GenBrgNde: $"{uid}-{TurbineSensorSuffix.GenBrgNde}",
            OilDebris: $"{uid}-{TurbineSensorSuffix.OilDebris}",
            OilFiltDp: $"{uid}-{TurbineSensorSuffix.OilFiltDp}",
            PitchAsym: $"{uid}-{TurbineSensorSuffix.PitchAsym}",
            PitchResv: $"{uid}-{TurbineSensorSuffix.PitchResv}",
            BldStrain: $"{uid}-{TurbineSensorSuffix.BldStrain}",
            LpsCnt: $"{uid}-{TurbineSensorSuffix.LpsCnt}",
            AviaLgt: $"{uid}-{TurbineSensorSuffix.AviaLgt}",
            AirFilt: $"{uid}-{TurbineSensorSuffix.AirFilt}",
            DampPos: $"{uid}-{TurbineSensorSuffix.DampPos}",
            HvacHrs: $"{uid}-{TurbineSensorSuffix.HvacHrs}",
            HvacRun: $"{uid}-{TurbineSensorSuffix.HvacRun}",
            IceDet: $"{uid}-{TurbineSensorSuffix.IceDet}",
            YawErr: $"{uid}-{TurbineSensorSuffix.YawErr}",
            ConvMvar: $"{uid}-{TurbineSensorSuffix.ConvMvar}",
            YawBatt: $"{uid}-{TurbineSensorSuffix.YawBatt}",
            YawBrkDep: $"{uid}-{TurbineSensorSuffix.YawBrkDep}",
            YawMotTmp: $"{uid}-{TurbineSensorSuffix.YawMotTmp}",
            GbxCflw: $"{uid}-{TurbineSensorSuffix.GbxCflw}",
            GbxCfan: $"{uid}-{TurbineSensorSuffix.GbxCfan}",
            ConvPbar: $"{uid}-{TurbineSensorSuffix.ConvPbar}",
            ConvPrun: $"{uid}-{TurbineSensorSuffix.ConvPrun}",
            CtopDt: $"{uid}-{TurbineSensorSuffix.CtopDt}",
            GbrgRtd: $"{uid}-{TurbineSensorSuffix.GbrgRtd}"));

    /// <summary>
    /// Cached lookup for constructing a canonical turbine sensor ID from a dynamic <see cref="TurbineSensorSuffix"/>.
    /// </summary>
    public static string ForSuffix(string turbineId, string suffix) =>
        DynamicSuffixCache.GetOrAdd(
            (turbineId.ToUpperInvariant(), suffix.ToUpperInvariant()),
            static key => $"{key.TurbineId}-{key.Suffix}");
}

/// <summary>
/// Canonical suffix constants for all 12 per-rack BESS Tier-4 sensor descriptors.
/// </summary>
public static class BessRackSensorSuffix
{
    public const string Volt = "VOLT";
    public const string Temp = "TEMP";
    public const string Stored = "STORED";
    public const string Cap = "CAP";
    public const string ChgA = "CHG-A";
    public const string DisA = "DIS-A";
    public const string InvTmp = "INV-TMP";
    public const string ChgrTmp = "CHGR-TMP";
    public const string CellHlth = "CELL-HLTH";
    public const string CellDv = "CELL-DV";
    public const string Cycles = "CYCLES";
    public const string CoolFlw = "COOL-FLW";
}

/// <summary>
/// Pre-allocated per-rack BESS Tier-4 sensor ID set cached once per RackId.
/// </summary>
public sealed record BessRackSensorIds(
    string RackId,
    string Volt,
    string Temp,
    string Stored,
    string Cap,
    string ChgA,
    string DisA,
    string InvTmp,
    string ChgrTmp,
    string CellHlth,
    string CellDv,
    string Cycles,
    string CoolFlw)
{
    private static readonly ConcurrentDictionary<string, BessRackSensorIds> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static BessRackSensorIds For(string rackId)
    {
        if (string.IsNullOrWhiteSpace(rackId))
        {
            throw new ArgumentException("BESS rack ID is required.", nameof(rackId));
        }

        string normalized = rackId.Trim().ToUpperInvariant();
        return Cache.GetOrAdd(normalized, static rid => new BessRackSensorIds(
            RackId: rid,
            Volt: $"{rid}-{BessRackSensorSuffix.Volt}",
            Temp: $"{rid}-{BessRackSensorSuffix.Temp}",
            Stored: $"{rid}-{BessRackSensorSuffix.Stored}",
            Cap: $"{rid}-{BessRackSensorSuffix.Cap}",
            ChgA: $"{rid}-{BessRackSensorSuffix.ChgA}",
            DisA: $"{rid}-{BessRackSensorSuffix.DisA}",
            InvTmp: $"{rid}-{BessRackSensorSuffix.InvTmp}",
            ChgrTmp: $"{rid}-{BessRackSensorSuffix.ChgrTmp}",
            CellHlth: $"{rid}-{BessRackSensorSuffix.CellHlth}",
            CellDv: $"{rid}-{BessRackSensorSuffix.CellDv}",
            Cycles: $"{rid}-{BessRackSensorSuffix.Cycles}",
            CoolFlw: $"{rid}-{BessRackSensorSuffix.CoolFlw}"));
    }
}

/// <summary>
/// Explicit non-sensor sentinel tokens permitted in catalog preset <c>otHierarchyMapping</c> fields.
/// </summary>
public static class OtCatalogSentinels
{
    public const string None = "NONE";
    public const string AllChildSensorsCommsLoss = "ALL_CHILD_SENSORS_COMMS_LOSS";
    public const string AllChildSensorsDegraded = "ALL_CHILD_SENSORS_DEGRADED";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        None,
        AllChildSensorsCommsLoss,
        AllChildSensorsDegraded
    };
}
