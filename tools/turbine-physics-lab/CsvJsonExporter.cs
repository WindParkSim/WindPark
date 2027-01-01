using System.Globalization;
using System.Text;
using System.Text.Json;

namespace WindPark.TurbinePhysicsLab;

public static class CsvJsonExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static void Export(string outDir, LabSummaryDocument summary)
    {
        Directory.CreateDirectory(outDir);
        string tracesDir = Path.Combine(outDir, "traces");
        Directory.CreateDirectory(tracesDir);

        File.WriteAllText(
            Path.Combine(outDir, "summary.json"),
            JsonSerializer.Serialize(summary, JsonOptions),
            new UTF8Encoding(false));

        var sb = new StringBuilder(16_384);
        sb.AppendLine("modelId,ratedPowerMw,rotorDiameterM,archetype,scenarioId,source,initialRpm,peakRpm,finalRpm,initialPitchDeg,finalPitchDeg,stopTimeSec,stopTimeTicks,startupSyncSec,startupSyncTicks,peakBrakeDiscTempC,brakePadWearDeltaPct,maxPitchJumpPerTick,maxRpmJumpPerTick,initialKeMj,brakeEnergyMj,unfeatheredFrom88,decelBeforeFeather,failedInvariants");

        foreach (var run in summary.Runs)
        {
            AppendSummaryRow(sb, run, run.ReferenceTrace, "reference");
            if (run.LiveEngineTrace is not null)
            {
                AppendSummaryRow(sb, run, run.LiveEngineTrace, "live");
            }

            WriteTraceCsv(
                Path.Combine(tracesDir, $"{run.ModelId}__{run.ScenarioId}__reference.csv"),
                run.ReferenceTrace.Samples);
            if (run.LiveEngineTrace is not null)
            {
                WriteTraceCsv(
                    Path.Combine(tracesDir, $"{run.ModelId}__{run.ScenarioId}__live.csv"),
                    run.LiveEngineTrace.Samples);
            }
        }

        File.WriteAllText(Path.Combine(outDir, "summary.csv"), sb.ToString(), new UTF8Encoding(false));
    }

    private static void AppendSummaryRow(StringBuilder sb, ScenarioRunBundle run, TraceResult trace, string sourceKey)
    {
        var m = trace.Metrics;
        string failed = string.Join(";", trace.Invariants.Where(i => !i.Passed).Select(i => i.Name));
        sb.AppendFormat(
            CultureInfo.InvariantCulture,
            "{0},{1:F2},{2:F1},{3},{4},{5},{6:F2},{7:F2},{8:F2},{9:F1},{10:F1},{11:F1},{12:F2},{13:F1},{14:F2},{15:F1},{16:F2},{17:F1},{18:F2},{19:F2},{20:F2},{21},{22},\"{23}\"",
            run.ModelId, run.RatedPowerMw, run.RotorDiameterM, run.Archetype, run.ScenarioId, sourceKey,
            m.InitialRpm, m.PeakRpm, m.FinalRpm, m.InitialPitchDeg, m.FinalPitchDeg,
            m.StopTimeSec, m.StopTimeTicks, m.StartupSyncTimeSec, m.StartupSyncTimeTicks,
            m.PeakBrakeDiscTempC, m.BrakePadWearDeltaPct, m.MaxPitchJumpDegPerTick, m.MaxRpmJumpPerTick,
            m.InitialKineticEnergyMj, m.BrakeEnergyDissipatedMj, m.UnfeatheredFrom88Deg, m.DeceleratedBeforeFeather,
            failed);
        sb.AppendLine();
    }

    private static void WriteTraceCsv(string path, IReadOnlyList<TimeSeriesSample> samples)
    {
        var sb = new StringBuilder(samples.Count * 96);
        sb.AppendLine("timeSec,simTick,windMps,pitchDeg,rotorRpm,genRpm,activeMw,aeroTorqueKnm,genTorqueKnm,brakeTorqueKnm,frictionTorqueKnm,brakeDiscTempC,brakePadWearPct,holdingBrake,breakerClosed,mode");
        foreach (var s in samples)
        {
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0:F2},{1:F3},{2:F2},{3:F2},{4:F3},{5:F1},{6:F3},{7:F2},{8:F2},{9:F2},{10:F2},{11:F2},{12:F3},{13},{14},{15}",
                s.TimeSec, s.SimulatedTick, s.WindMps, s.PitchDeg, s.RotorRpm, s.GeneratorRpm, s.ActiveMw,
                s.AeroTorqueKnm, s.GenTorqueKnm, s.BrakeTorqueKnm, s.FrictionTorqueKnm,
                s.BrakeDiscTempC, s.BrakePadWearPct, s.HoldingBrakeEngaged, s.BreakerClosed, s.ModeLabel);
            sb.AppendLine();
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}
