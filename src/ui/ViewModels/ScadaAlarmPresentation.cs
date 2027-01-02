using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public enum AlarmEntityLinkKind
{
    NONE,
    ASSET,
    CONTROLLER,
    SENSOR,
    WORK_ORDER
}

public sealed record AlarmEntityLinkRequest(
    AlarmEntityLinkKind Kind,
    string EntityId,
    string? ParentAssetId = null);

/// <summary>
/// Unified presentation model backing Long (L2 + H1) and Info (I2) SCADA alarm cards across
/// MainWindow Alarms History, MainWindow Info Drawer, SensorDetailWindow, and TurbineDetailWindow.
/// </summary>
public sealed record ScadaAlarmCardModel(
    string EventId,
    string AlarmCode,
    AlarmSeverity Severity,
    bool IsLoto,
    string SeverityLabel,
    string ShortTimeDisplay,
    string LongTimeDisplay,
    string AssetDisplay,
    AlarmEntityLinkKind AssetLinkKind,
    string? ControllerModuleId,
    bool IsControllerClickable,
    string SourceDisplay,
    AlarmEntityLinkKind SourceLinkKind,
    string? SourceLinkEntityId,
    string? ReadingDisplay,
    string Summary,
    string DebugLineDisplay,
    ScadaAlarmTierPalette Palette,
    ICommand? ReactivateCommand = null)
{
    public Brush AccentBrush => Palette.UnreadBorder;
    public Brush BadgeBackgroundBrush => Palette.BadgeBackground;
    public Brush CodeForegroundBrush => Palette.UnreadCodeForeground;
    public Brush InfoHeaderBackgroundBrush => Palette.InfoHeaderBackground;

    public Brush SourceBrush => SourceLinkKind is AlarmEntityLinkKind.SENSOR or AlarmEntityLinkKind.WORK_ORDER
        ? ScadaAlarmPalette.SensorLinkBrush
        : ScadaAlarmPalette.PlainSourceBrush;

    public bool IsAssetClickable => AssetLinkKind == AlarmEntityLinkKind.ASSET;
    public bool IsSourceClickable => SourceLinkKind is AlarmEntityLinkKind.SENSOR or AlarmEntityLinkKind.WORK_ORDER;
    public Visibility AssetLinkVisibility => IsAssetClickable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AssetPlainVisibility => IsAssetClickable ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ControllerLinkVisibility => IsControllerClickable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ControllerPlainVisibility => IsControllerClickable ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SourceLinkVisibility => IsSourceClickable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SourcePlainVisibility => IsSourceClickable ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ReadingVisibility => string.IsNullOrWhiteSpace(ReadingDisplay) ? Visibility.Collapsed : Visibility.Visible;
    public string AssetLinkToolTip => AssetDisplay.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
        ? $"Open Turbine Details for {AssetDisplay}"
        : $"Open BESS & Switchyard Console for {AssetDisplay}";
    public string ControllerLinkToolTip => $"Open Sensors Matrix filtered to {ControllerModuleId}";
    public string SourceLinkToolTip => SourceLinkKind switch
    {
        AlarmEntityLinkKind.SENSOR => $"Open Sensor Details for {SourceLinkEntityId}",
        AlarmEntityLinkKind.WORK_ORDER => $"Open Work Order Details for {SourceLinkEntityId}",
        _ => string.Empty
    };
}

/// <summary>
/// Canonical formatter & entity classifier for BL-093 SCADA alarm cards (T2 timestamps,
/// Option P1 clickable entity classification, and -debug-ui metadata gating).
/// </summary>
public static class ScadaAlarmPresentation
{
    private static readonly Regex ConsoleAssetRegex = new(
        @"^(?:TUR|BES|SUB|FDR|GEN)-\d{3}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TrackedControllerRegex = new(
        @"^(?:TUR|BES|SUB|FDR|GEN|MET|CLV|FNC|GAT|ADM)-\d{3}-[A-Z0-9-]+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex WorkOrderIdRegex = new(
        @"^WO-\d{4,}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex EmbeddedWorkOrderRegex = new(
        @"\b(WO-\d{4,})\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CanonicalSensorIdRegex = new(
        @"^(?:TUR|SUB|BES|GEN|MET|CLV|FNC|GAT|ADM|FDR|UPS)-\d{3}-[A-Z0-9-]+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> TurbineControllerSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "-IO-DRVT", "-PLC-PTCH", "-IO-GENR", "-IO-BRAK",
        "-PLC-YAWN", "-IO-NENV", "-PLC-CONV", "-RTU-CMS"
    };

    private static readonly HashSet<string> KnownPlantControllerIds = new(StringComparer.OrdinalIgnoreCase)
    {
        WeatherControllerIds.Adm1IdsGw, WeatherControllerIds.Adm1PacsPnl,
        PlantControllerIds.BesPlcBms, PlantControllerIds.BesPlcPcs, PlantControllerIds.BesRtuSafe,
        WeatherControllerIds.Clv1Rtu,
        PlantControllerIds.Fdr1Ied, PlantControllerIds.Fdr2Ied,
        PlantControllerIds.FeederIed("FDR-003"), PlantControllerIds.FeederIed("FDR-004"),
        PlantControllerIds.FeederIed("FDR-005"), PlantControllerIds.FeederIed("FDR-006"),
        PlantControllerIds.FeederIed("FDR-007"), PlantControllerIds.FeederIed("FDR-008"),
        WeatherControllerIds.Fnc1PidsPnl, WeatherControllerIds.Fnc2PidsPnl, WeatherControllerIds.Gat1PacsPnl,
        PlantControllerIds.GenRtuAux, PlantControllerIds.UpsPlc, PlantControllerIds.AtsPlc,
        WeatherControllerIds.Met1Rtu, WeatherControllerIds.Met2Rtu,
        PlantControllerIds.SubIdsGw, PlantControllerIds.SubIedPoi, PlantControllerIds.SubRtuAux, PlantControllerIds.SubRtuXfmr
    };

    /// <summary>
    /// Computes deterministic simulation (DayNumber, MinuteOfDay) for any historical EventEnvelope tick
    /// using the current snapshot clock (1 tick = 1 simulated minute), preserving full save-file compatibility.
    /// </summary>
    public static (int DayNumber, int MinuteOfDay) ResolveEventClock(
        long eventTick,
        long snapshotTick,
        int snapshotDayNumber,
        int snapshotMinuteOfDay)
    {
        long currentTotalMinutes = ((long)Math.Max(1, snapshotDayNumber) - 1L) * 1440L
            + Math.Clamp(snapshotMinuteOfDay, 0, 1439);
        long deltaTicks = Math.Max(0L, snapshotTick - eventTick);
        long eventTotalMinutes = Math.Max(0L, currentTotalMinutes - deltaTicks);
        int day = 1 + (int)(eventTotalMinutes / 1440L);
        int minuteOfDay = (int)(eventTotalMinutes % 1440L);
        return (day, minuteOfDay);
    }

    public static string FormatShortTimestamp(int dayNumber, int minuteOfDay)
    {
        int d = Math.Max(1, dayNumber);
        int m = Math.Clamp(minuteOfDay, 0, 1439);
        return $"D{d:D2} {m / 60:D2}:{m % 60:D2}";
    }

    public static string FormatLongTimestamp(int dayNumber, int minuteOfDay)
    {
        int d = Math.Max(1, dayNumber);
        int m = Math.Clamp(minuteOfDay, 0, 1439);
        return $"Day {d:D2} {m / 60:D2}:{m % 60:D2}";
    }

    public static bool IsConsoleBackedAsset(string? assetId) =>
        !string.IsNullOrWhiteSpace(assetId) && ConsoleAssetRegex.IsMatch(assetId.Trim());

    public static bool IsTrackedControllerId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string trimmed = id.Trim().ToUpperInvariant();
        if (KnownPlantControllerIds.Contains(trimmed)) return true;
        if (trimmed.StartsWith("TUR-", StringComparison.Ordinal) && trimmed.Length > 7)
        {
            string suffix = trimmed[7..];
            if (TurbineControllerSuffixes.Contains(suffix)) return true;
        }
        return ControllerModuleCatalog.ResolveByModuleId(trimmed) is not null;
    }

    public static bool IsWorkOrderId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && WorkOrderIdRegex.IsMatch(id.Trim());

    public static bool IsClickableSensorId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string trimmed = id.Trim().ToUpperInvariant();
        if (IsTrackedControllerId(trimmed)) return false;
        return CanonicalSensorIdRegex.IsMatch(trimmed);
    }

    public static string NormalizeAssetDisplay(string? targetEntityId)
    {
        if (string.IsNullOrWhiteSpace(targetEntityId)) return "PLANT";
        string trimmed = targetEntityId.Trim().ToUpperInvariant();
        return trimmed is "PLANT-WIDE" or "PLANT_WIDE" ? "PLANT" : trimmed;
    }

    public static ScadaAlarmCardModel FromEventEnvelope(
        EventEnvelope ev,
        ScadaSnapshot snapshot,
        ICommand? reactivateCommand = null,
        MessageCatalog? messageCatalog = null)
    {
        var catalog = messageCatalog ?? MessageCatalog.Default;
        string renderedSummary = catalog.FormatSummary(ev);
        var (day, min) = ResolveEventClock(
            ev.LastUpdatedTick ?? ev.Tick,
            snapshot.Tick,
            snapshot.WeatherSite.DayNumber,
            snapshot.WeatherSite.MinuteOfDay);

        string code = string.IsNullOrWhiteSpace(ev.AlarmCode) ? "EVT-000" : ev.AlarmCode.Trim().ToUpperInvariant();
        bool isLoto = (ev.Alert?.IsLoto ?? false) || ScadaAlarmPalette.ResolveIsLoto(ev.Severity, code, ev.Metadata);
        var palette = ScadaAlarmPalette.Resolve(ev.Severity, isLoto);
        string asset = NormalizeAssetDisplay(ev.TargetEntityId);

        // Resolve canonical sensor / controller / work order / command links and metadata
        string? explicitSensorId = ev.Alert?.SensorId ?? GetMeta(ev.Metadata, "sensorId");
        string? workOrderId = GetMeta(ev.Metadata, "workOrderId");
        string? commandSource = GetMeta(ev.Metadata, "commandSource");
        for (int i = 0; i < ev.Links.Length; i++)
        {
            var lnk = ev.Links[i];
            if (lnk.Kind == EventEntityLinkKind.SENSOR && string.IsNullOrWhiteSpace(explicitSensorId))
            {
                explicitSensorId = lnk.EntityId;
            }
            else if (lnk.Kind == EventEntityLinkKind.WORK_ORDER && string.IsNullOrWhiteSpace(workOrderId))
            {
                workOrderId = lnk.EntityId;
            }
        }

        if (!string.IsNullOrWhiteSpace(explicitSensorId))
        {
            explicitSensorId = ScadaSensorStatusBuilder.NormalizeSensorId(explicitSensorId);
        }
        else if (string.IsNullOrWhiteSpace(workOrderId) && string.IsNullOrWhiteSpace(commandSource))
        {
            var resolvedIds = SensorAlertHistoryStore.ResolveSensorIdsForEvent(ev);
            if (resolvedIds.Count > 0 && IsClickableSensorId(resolvedIds[0]))
            {
                explicitSensorId = resolvedIds[0];
            }
        }

        if (string.IsNullOrWhiteSpace(workOrderId) && !string.IsNullOrWhiteSpace(renderedSummary))
        {
            var m = EmbeddedWorkOrderRegex.Match(renderedSummary);
            if (m.Success)
            {
                workOrderId = m.Groups[1].Value.ToUpperInvariant();
            }
        }
        else if (!string.IsNullOrWhiteSpace(workOrderId))
        {
            workOrderId = workOrderId.Trim().ToUpperInvariant();
        }
        string? controllerId = ev.Alert?.ControllerModuleId ?? GetMeta(ev.Metadata, "controllerModuleId");
        if (string.IsNullOrWhiteSpace(controllerId))
        {
            for (int i = 0; i < ev.Links.Length; i++)
            {
                if (ev.Links[i].Kind == EventEntityLinkKind.CONTROLLER)
                {
                    controllerId = ev.Links[i].EntityId;
                    break;
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(controllerId))
        {
            controllerId = controllerId.Trim().ToUpperInvariant();
        }
        else if (!string.IsNullOrWhiteSpace(explicitSensorId))
        {
            var match = ScadaSensorStatusBuilder.FindSensorById(snapshot, explicitSensorId);
            if (match is not null && !string.IsNullOrWhiteSpace(match.ControllerModuleId))
            {
                controllerId = match.ControllerModuleId.ToUpperInvariant();
            }
        }

        // Priority for Source slot: verified Sensor ID -> Work Order ID -> CMD: <COMMAND> -> plain sensorSource
        string sourceDisplay;
        AlarmEntityLinkKind sourceLinkKind;
        string? sourceLinkId = null;

        if (!string.IsNullOrWhiteSpace(explicitSensorId) && IsClickableSensorId(explicitSensorId))
        {
            sourceDisplay = explicitSensorId.ToUpperInvariant();
            sourceLinkKind = AlarmEntityLinkKind.SENSOR;
            sourceLinkId = sourceDisplay;
        }
        else if (!string.IsNullOrWhiteSpace(workOrderId) && IsWorkOrderId(workOrderId))
        {
            sourceDisplay = workOrderId;
            sourceLinkKind = AlarmEntityLinkKind.WORK_ORDER;
            sourceLinkId = workOrderId;
        }
        else if (!string.IsNullOrWhiteSpace(commandSource))
        {
            string cmd = commandSource.Trim();
            sourceDisplay = cmd.StartsWith("CMD:", StringComparison.OrdinalIgnoreCase) ? cmd : $"CMD: {cmd}";
            sourceLinkKind = AlarmEntityLinkKind.NONE;
        }
        else
        {
            string fallback = GetMeta(ev.Metadata, "sensorSource") ?? FormatFallbackSource(ev.SourceEngine);
            if (IsWorkOrderId(fallback))
            {
                sourceDisplay = fallback.ToUpperInvariant();
                sourceLinkKind = AlarmEntityLinkKind.WORK_ORDER;
                sourceLinkId = sourceDisplay;
            }
            else if (IsClickableSensorId(fallback))
            {
                sourceDisplay = fallback.ToUpperInvariant();
                sourceLinkKind = AlarmEntityLinkKind.SENSOR;
                sourceLinkId = sourceDisplay;
            }
            else
            {
                sourceDisplay = fallback;
                sourceLinkKind = AlarmEntityLinkKind.NONE;
            }
        }

        string? readingDisplay = GetMeta(ev.Metadata, "readingDisplay");
        if (string.IsNullOrWhiteSpace(readingDisplay) && sourceLinkKind == AlarmEntityLinkKind.SENSOR && sourceLinkId is not null)
        {
            var sensorSnap = ScadaSensorStatusBuilder.FindSensorById(snapshot, sourceLinkId);
            if (sensorSnap is not null && !string.IsNullOrWhiteSpace(sensorSnap.CurrentValueDisplay))
            {
                readingDisplay = sensorSnap.CurrentValueDisplay;
            }
        }

        string debugLine = BuildDebugLine(ev);

        return new ScadaAlarmCardModel(
            EventId: ev.EventId,
            AlarmCode: code,
            Severity: ev.Severity,
            IsLoto: isLoto,
            SeverityLabel: palette.DisplayTierLabel,
            ShortTimeDisplay: FormatShortTimestamp(day, min),
            LongTimeDisplay: FormatLongTimestamp(day, min),
            AssetDisplay: asset,
            AssetLinkKind: IsConsoleBackedAsset(asset) ? AlarmEntityLinkKind.ASSET : AlarmEntityLinkKind.NONE,
            ControllerModuleId: string.IsNullOrWhiteSpace(controllerId) ? "N/A (Non-Sensor)" : controllerId,
            IsControllerClickable: IsTrackedControllerId(controllerId),
            SourceDisplay: sourceDisplay,
            SourceLinkKind: sourceLinkKind,
            SourceLinkEntityId: sourceLinkId,
            ReadingDisplay: readingDisplay,
            Summary: renderedSummary,
            DebugLineDisplay: debugLine,
            Palette: palette,
            ReactivateCommand: reactivateCommand);
    }

    public static ScadaAlarmCardModel FromSensorAlertRecord(
        SensorAlertRecord record,
        string sensorId,
        string hostEntityId,
        string? controllerModuleId)
    {
        string code = string.IsNullOrWhiteSpace(record.AlarmCode) ? "EVT-000" : record.AlarmCode.Trim().ToUpperInvariant();
        bool isLoto = record.IsLoto || ScadaAlarmPalette.ResolveIsLoto(record.Severity, code);
        var palette = ScadaAlarmPalette.Resolve(record.Severity, isLoto);
        string asset = NormalizeAssetDisplay(string.IsNullOrWhiteSpace(record.HostEntityId) ? hostEntityId : record.HostEntityId);
        string ctrl = !string.IsNullOrWhiteSpace(record.ControllerModuleId)
            ? record.ControllerModuleId.Trim().ToUpperInvariant()
            : (string.IsNullOrWhiteSpace(controllerModuleId) ? "N/A (Non-Sensor)" : controllerModuleId.Trim().ToUpperInvariant());

        string sourceDisplay;
        AlarmEntityLinkKind sourceLinkKind;
        string? sourceLinkId = null;

        if (!string.IsNullOrWhiteSpace(record.WorkOrderId) && IsWorkOrderId(record.WorkOrderId))
        {
            sourceDisplay = record.WorkOrderId.Trim().ToUpperInvariant();
            sourceLinkKind = AlarmEntityLinkKind.WORK_ORDER;
            sourceLinkId = sourceDisplay;
        }
        else if (IsClickableSensorId(sensorId))
        {
            sourceDisplay = sensorId.Trim().ToUpperInvariant();
            sourceLinkKind = AlarmEntityLinkKind.SENSOR;
            sourceLinkId = sourceDisplay;
        }
        else
        {
            sourceDisplay = string.IsNullOrWhiteSpace(record.SensorSource) ? "SCADA Monitor" : record.SensorSource;
            sourceLinkKind = AlarmEntityLinkKind.NONE;
        }

        return new ScadaAlarmCardModel(
            EventId: record.EventId,
            AlarmCode: code,
            Severity: record.Severity,
            IsLoto: isLoto,
            SeverityLabel: palette.DisplayTierLabel,
            ShortTimeDisplay: FormatShortTimestamp(record.DayNumber, record.MinuteOfDay),
            LongTimeDisplay: FormatLongTimestamp(record.DayNumber, record.MinuteOfDay),
            AssetDisplay: asset,
            AssetLinkKind: IsConsoleBackedAsset(asset) ? AlarmEntityLinkKind.ASSET : AlarmEntityLinkKind.NONE,
            ControllerModuleId: ctrl,
            IsControllerClickable: IsTrackedControllerId(ctrl),
            SourceDisplay: sourceDisplay,
            SourceLinkKind: sourceLinkKind,
            SourceLinkEntityId: sourceLinkId,
            ReadingDisplay: record.ReadingDisplay,
            Summary: record.Summary,
            DebugLineDisplay: $"[-debug-ui] Tick T+{record.Tick:D4} • Source: {record.SensorSource}",
            Palette: palette,
            ReactivateCommand: null);
    }

    private static string? GetMeta(IReadOnlyDictionary<string, string>? metadata, string key)
    {
        if (metadata is null) return null;
        return metadata.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
            ? val.Trim()
            : null;
    }

    private static string FormatFallbackSource(EngineId engine) => engine switch
    {
        EngineId.WEATHER_SITE => "Site Weather & Security",
        EngineId.TURBINE_SUBSYSTEMS => "Turbine Control PLC",
        EngineId.PLANT_BESS_GRID => "Plant Power Controller",
        EngineId.WORK_FLEET_EMERGENCY => "Operations Dispatch",
        _ => "SCADA Supervision"
    };

    private static string BuildDebugLine(EventEnvelope ev)
    {
        var extra = ev.Metadata?
            .Where(kv => !kv.Key.StartsWith("chaos", StringComparison.OrdinalIgnoreCase))
            .Select(kv => $"{kv.Key}={kv.Value}")
            .ToList();
        string meta = extra is { Count: > 0 } ? string.Join(" • ", extra) : "None";
        return $"[-debug-ui] {ev.SourceEngine} / {ev.EventType} • T+{ev.Tick:D4} • {meta}";
    }
}
