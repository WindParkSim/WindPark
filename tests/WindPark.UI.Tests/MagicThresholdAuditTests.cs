using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.UI.Rendering;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-158 CI guardrail tests ensuring mimics, one-lines, and ViewModels never drift back to
/// hardcoded magic thresholds, share a single Aux/Switchyard flow evaluator, mask Tier-3 COMMS_LOSS,
/// and reuse cached static layers in SwitchyardOneLineRenderer.
/// </summary>
[Collection("WpfUi")]
public sealed partial class MagicThresholdAuditTests
{
    [GeneratedRegex(
        @"\b(?:GearboxOilLevelPct|OilDebrisPpm|LubeFilterDeltaPBar|GearboxVibrationMmS|NacelleAmbientTempC|PitchReservePct|StatorWindingTempC|BrakePadWearPct|YawBackupBatterySocPct|CableTwistTurns|YawBrakePadDepthMm|YawMotorTempC|BessSocPct|MainXfmrTopOilTempC)\s*\)?\s*(?:<=|>=|<|>)\s*(?!0(?:\.0+)?\b|\d+\.0?[fF]?\s*;?\s*//\s*allow-magic)\d+(?:\.\d+)?",
        RegexOptions.Compiled)]
    private static partial Regex HardcodedSensorThresholdRegex();

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate WindPark.sln from test base directory.");
    }

    [Fact]
    public void RenderingAndViewModels_ContainZeroHardcodedSensorThresholds()
    {
        string root = LocateRepoRoot();
        string[] scanDirs =
        [
            Path.Combine(root, "src", "ui", "Rendering"),
            Path.Combine(root, "src", "ui", "ViewModels")
        ];

        var violations = new List<string>();
        foreach (string dir in scanDirs)
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                        || line.Contains("allow-magic", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (HardcodedSensorThresholdRegex().IsMatch(line))
                    {
                        string rel = Path.GetRelativePath(root, file);
                        violations.Add($"{rel}:{i + 1}: {line.Trim()}");
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Hardcoded numeric comparisons against sensor-backed telemetry detected (use *SensorDescriptors.* constants or evaluated Tier-4 severities):\n"
            + string.Join("\n", violations));
    }

    [Fact]
    public void AuxSwitchyardFlowEvaluator_MatchesSwitchyardOneLine_AndMasksCommsLoss()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var baseSnap = ScadaSnapshotProjector.Project(world, [], [], null);
        var snap = baseSnap with
        {
            SystemHealth =
            [
                new("UPS-001-PLC", EngineId.PLANT_BESS_GRID, SupervisionHealthState.ONLINE, 0, 1, 0, null),
                new("ATS-001-PLC", EngineId.PLANT_BESS_GRID, SupervisionHealthState.ONLINE, 0, 1, 0, null),
                new("GEN-001-RTU-AUX", EngineId.PLANT_BESS_GRID, SupervisionHealthState.ONLINE, 0, 1, 0, null),
                new("TUR-001-PLC-CONV", EngineId.TURBINE_SUBSYSTEMS, SupervisionHealthState.ONLINE, 0, 1, 0, null)
            ]
        };

        var shared = AuxSwitchyardFlowEvaluator.Evaluate(snap);
        var oneLine = SwitchyardOneLineRenderer.ComputeFlowState(snap);

        Assert.Equal(shared.AnyBuilt, oneLine.AnyBuilt);
        Assert.Equal(shared.SubLive, oneLine.SubLive);
        Assert.Equal(shared.AuxBusLive, oneLine.AuxBusLive);
        Assert.Equal(shared.GridToAtsFlow, oneLine.GridToAtsFlow);
        Assert.Equal(shared.DieselToAtsFlow, oneLine.DieselToAtsFlow);
        Assert.Equal(shared.BessToAtsFlow, oneLine.BessToAtsFlow);
        Assert.Equal(shared.UpsToAtsFlow, oneLine.UpsToAtsFlow);

        // Inject Tier-3 COMMS_LOSS on UPS-001-PLC, ATS-001-PLC, GEN-001-RTU-AUX, and TUR-001-PLC-CONV
        var degradedHealth = snap.SystemHealth
            .Select(h => h.ModuleId is "UPS-001-PLC" or "ATS-001-PLC" or "GEN-001-RTU-AUX" or "TUR-001-PLC-CONV"
                ? h with { HealthState = SupervisionHealthState.COMMS_LOSS }
                : h)
            .ToList();
        var degradedSnap = snap with { SystemHealth = degradedHealth };

        var degradedFlow = AuxSwitchyardFlowEvaluator.Evaluate(degradedSnap);
        Assert.True(degradedFlow.UpsCommsLoss);
        Assert.True(degradedFlow.AtsCommsLoss);
        Assert.True(degradedFlow.GenCommsLoss);

        var t0 = degradedSnap.TurbineFleet.Turbines[0];
        var mimicModel = TurbineMimicModel.FromSnapshot(t0, bundle.TurbineModels[t0.ModelId], degradedSnap);
        Assert.True(mimicModel.ConverterCommsLoss);
        Assert.Equal("---", mimicModel.ActivePowerText);

        var sev = ScadaSensorStatusBuilder.EvaluateSingleSensorSeverity(degradedSnap, "TUR-001-CONV-TMP", out bool isCommsLoss);
        Assert.True(isCommsLoss);
        Assert.Equal(SensorThresholdSeverity.COMMS_LOSS, sev);

        // Verify SwitchyardOneLineRenderer caches static/anim layers across unchanged renders
        Exception? staEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var canvas = new Canvas();
                var renderer = new SwitchyardOneLineRenderer();
                renderer.Render(canvas, snap, static _ => { });
                Assert.Equal(2, canvas.Children.Count);
                var firstStatic = canvas.Children[0];
                var firstAnim = canvas.Children[1];

                renderer.Render(canvas, snap, static _ => { });
                Assert.Same(firstStatic, canvas.Children[0]);
                Assert.Same(firstAnim, canvas.Children[1]);
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staEx);
    }
}
