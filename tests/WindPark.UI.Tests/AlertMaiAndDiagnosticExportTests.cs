using System.IO;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Persistence;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class AlertMaiAndDiagnosticExportTests
{
    private static SimulationSessionHost CreateNebraskaSession()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        var orch = new SimulationOrchestrator(51500UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
    }

    private static ScadaAlarmCardModel MakeCard(
        bool isLoto,
        AlarmEntityLinkKind sourceKind,
        string? sensorId)
    {
        var palette = ScadaAlarmPalette.Resolve(AlarmSeverity.WARNING, isLoto);
        return new ScadaAlarmCardModel(
            EventId: "evt-1",
            AlarmCode: "TEST-201",
            Severity: AlarmSeverity.WARNING,
            IsLoto: isLoto,
            SeverityLabel: "WARN",
            ShortTimeDisplay: "00:01",
            LongTimeDisplay: "D1 00:01",
            AssetDisplay: "TUR-001",
            AssetLinkKind: AlarmEntityLinkKind.ASSET,
            ControllerModuleId: "TUR-001-PLC",
            IsControllerClickable: true,
            SourceDisplay: sensorId ?? "Source",
            SourceLinkKind: sourceKind,
            SourceLinkEntityId: sensorId,
            ReadingDisplay: null,
            Summary: "Test card",
            DebugLineDisplay: string.Empty,
            Palette: palette);
    }

    [Fact]
    public async Task ScadaAlertMaiResolver_ResolvesNumericThresholds_AndSuppressesLotoOrNonSensorCards()
    {
        await using var session = CreateNebraskaSession();
        var snap = session.CurrentSnapshot;
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);

        // LOTO and non-sensor cards always return null.
        Assert.Null(ScadaAlertMaiResolver.TryResolve(MakeCard(isLoto: true, AlarmEntityLinkKind.SENSOR, allSensors[0].SensorId), snap));
        Assert.Null(ScadaAlertMaiResolver.TryResolve(MakeCard(isLoto: false, AlarmEntityLinkKind.ASSET, "TUR-001"), snap));
        Assert.Null(ScadaAlertMaiResolver.TryResolve(MakeCard(isLoto: false, AlarmEntityLinkKind.SENSOR, "NONEXISTENT-SENSOR"), snap));

        var upper = allSensors.FirstOrDefault(s =>
            s.HealthLevel != ScadaSensorHealthLevel.COMMS_LOSS
            && s.ThresholdMode == SensorThresholdMode.UPPER_BOUND
            && double.IsFinite(s.WarningThreshold)
            && double.IsFinite(s.CriticalThreshold));
        Assert.NotNull(upper);
        var upperMai = ScadaAlertMaiResolver.TryResolve(MakeCard(false, AlarmEntityLinkKind.SENSOR, upper!.SensorId), snap);
        Assert.NotNull(upperMai);
        Assert.True(upperMai!.MaxValue > upperMai.MinValue);
        Assert.InRange(upperMai.WarnThreshold, upperMai.MinValue, upperMai.MaxValue);
        Assert.InRange(upperMai.CritThreshold, upperMai.MinValue, upperMai.MaxValue);
        Assert.True(upperMai.Label.Length is > 0 and <= 10);

        var lower = allSensors.FirstOrDefault(s =>
            s.HealthLevel != ScadaSensorHealthLevel.COMMS_LOSS
            && s.ThresholdMode == SensorThresholdMode.LOWER_BOUND
            && double.IsFinite(s.WarningThreshold)
            && double.IsFinite(s.CriticalThreshold));
        if (lower is not null)
        {
            var lowerMai = ScadaAlertMaiResolver.TryResolve(MakeCard(false, AlarmEntityLinkKind.SENSOR, lower.SensorId), snap);
            Assert.NotNull(lowerMai);
            Assert.True(lowerMai!.MaxValue > lowerMai.MinValue);
        }

        // Discrete status sensor returns null.
        var discrete = allSensors.FirstOrDefault(s => s.ThresholdMode == SensorThresholdMode.DISCRETE_STATUS);
        if (discrete is not null)
        {
            Assert.Null(ScadaAlertMaiResolver.TryResolve(MakeCard(false, AlarmEntityLinkKind.SENSOR, discrete.SensorId), snap));
        }
    }

    [Fact]
    public async Task DiagnosticExportHelper_BuildsStandbyAndLiveMetadata_AndExportsWithInjectedDependencies()
    {
        Assert.False(string.IsNullOrWhiteSpace(DiagnosticExportHelper.ResolveAppVersion()));
        Assert.False(string.IsNullOrWhiteSpace(DiagnosticExportHelper.ResolveDisplaySummary()));

        // Standby session strips map/seed/tick/slot metadata.
        var standby = new StandbySimulationSessionHost();
        var standbyMeta = DiagnosticExportHelper.BuildSessionMetadata(standby);
        Assert.Null(standbyMeta.ActiveMapId);
        Assert.Null(standbyMeta.MasterSeed);
        Assert.Null(standbyMeta.CurrentTick);
        Assert.Null(standbyMeta.ActiveSaveSlotId);

        // Live session populates metadata and invokes exporter + reveal overrides cleanly.
        await using var live = CreateNebraskaSession();
        var liveMeta = DiagnosticExportHelper.BuildSessionMetadata(live);
        Assert.Equal("nebraska-great-plains", liveMeta.ActiveMapId);
        Assert.Equal(51500UL, liveMeta.MasterSeed);

        string tempRoot = Path.Combine(Path.GetTempPath(), "windpark-diag-helper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            DiagnosticBundleOptions? capturedOpts = null;
            string? revealedPath = null;
            string fakeZip = Path.Combine(tempRoot, "bundle.zip");

            var result = DiagnosticExportHelper.ExportOfflineBundle(
                session: live,
                includeActiveSaveSlot: true,
                userDataRootOverride: tempRoot,
                outputDirectoryOverride: tempRoot,
                exporterOverride: opts =>
                {
                    capturedOpts = opts;
                    return new DiagnosticBundleResult(true, fakeZip, 1, 0, "ok");
                },
                revealFileOverride: path => revealedPath = path);

            Assert.True(result.Succeeded);
            Assert.NotNull(capturedOpts);
            Assert.False(capturedOpts!.IncludeActiveSaveSlot); // no ActiveSaveSlotId on live session
            Assert.Equal(fakeZip, revealedPath);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp cleanup */ }
        }
    }
}
