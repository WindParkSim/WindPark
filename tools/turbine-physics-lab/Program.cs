using System.Globalization;
using WindPark.Core.Presets;

namespace WindPark.TurbinePhysicsLab;

internal static class Program
{
    private static int Main(string[] args)
    {
        string modelsArg = "all";
        string scenariosArg = "all";
        string outDir = Path.Combine(Environment.CurrentDirectory, "artifacts", "turbine-physics-lab");
        bool compareLive = false;
        double dtSec = ReferenceAeroThermalSolver.DefaultDtSec;
        double timeScale = ReferenceAeroThermalSolver.DefaultScadaTimeDilation;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--models" when i + 1 < args.Length:
                    modelsArg = args[++i];
                    break;
                case "--scenarios" when i + 1 < args.Length:
                    scenariosArg = args[++i];
                    break;
                case "--out" when i + 1 < args.Length:
                    outDir = args[++i];
                    break;
                case "--compare-live":
                    compareLive = true;
                    break;
                case "--dt" when i + 1 < args.Length:
                    dtSec = double.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--time-scale" when i + 1 < args.Length:
                    timeScale = double.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--help" or "-h":
                    Console.WriteLine("Usage: WindPark.TurbinePhysicsLab [--models all|<csv>] [--scenarios all|<csv>] [--out <dir>] [--compare-live] [--dt <sec>] [--time-scale <factor>]");
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    return 2;
            }
        }

        string dataDir = MapPresetLoader.LocateDataDirectory();
        var (allTurbines, _, _) = MapPresetLoader.LoadSharedCatalogs(dataDir);

        var selectedModels = string.Equals(modelsArg.Trim(), "all", StringComparison.OrdinalIgnoreCase)
            ? allTurbines.Values.OrderBy(t => t.RatedPowerMw).ThenBy(t => t.RotorDiameterM).ToList()
            : modelsArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(id => allTurbines.TryGetValue(id, out var p)
                    ? p
                    : throw new ArgumentException($"Unknown modelId '{id}'."))
                .ToList();

        var selectedScenarios = ScenarioCatalog.Select(scenariosArg);
        LiveEngineComparisonHarness? liveHarness = compareLive ? new LiveEngineComparisonHarness(dataDir, allTurbines) : null;

        Console.WriteLine($"WindPark Turbine Physics Lab: {selectedModels.Count} models x {selectedScenarios.Count} scenarios (dt={dtSec}s, dilation={timeScale}x, compareLive={compareLive})");

        var runs = new List<ScenarioRunBundle>(selectedModels.Count * selectedScenarios.Count);
        int refFailures = 0;
        int liveFailures = 0;

        foreach (var model in selectedModels)
        {
            foreach (var scenario in selectedScenarios)
            {
                var refTrace = ReferenceAeroThermalSolver.Run(model, scenario, dtSec, timeScale);
                var liveTrace = liveHarness?.Run(model, scenario, timeScale);

                refFailures += refTrace.Invariants.Count(i => !i.Passed);
                if (liveTrace is not null)
                {
                    liveFailures += liveTrace.Invariants.Count(i => !i.Passed);
                }

                runs.Add(new ScenarioRunBundle(
                    ModelId: model.ModelId,
                    DisplayName: model.DisplayName,
                    RatedPowerMw: model.RatedPowerMw,
                    RotorDiameterM: model.RotorDiameterM,
                    Archetype: model.Archetype,
                    RotorPhysics: model.EffectiveRotorPhysics,
                    ScenarioId: scenario.ScenarioId,
                    ScenarioName: scenario.DisplayName,
                    ScenarioDescription: scenario.Description,
                    PrimaryMetricNote: scenario.PrimaryMetricNote,
                    ReferenceTrace: refTrace,
                    LiveEngineTrace: liveTrace));
            }
        }

        var summary = new LabSummaryDocument(
            GeneratedUtc: DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ReferenceDtSec: dtSec,
            ScadaTimeDilation: timeScale,
            ModelCount: selectedModels.Count,
            ScenarioCount: selectedScenarios.Count,
            Runs: runs);

        CsvJsonExporter.Export(outDir, summary);
        HtmlReportGenerator.WriteReport(outDir, summary);

        Console.WriteLine($"Generated: {Path.Combine(outDir, "index.html")}");
        Console.WriteLine($"Generated: {Path.Combine(outDir, "summary.csv")}");
        Console.WriteLine($"Reference invariant failures: {refFailures} | Live engine invariant failures: {liveFailures}");
        return refFailures > 0 ? 1 : 0;
    }
}
