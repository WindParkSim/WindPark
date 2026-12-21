using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Persistence;

namespace WindPark.UI.Helpers;

/// <summary>
/// Shared UI coordinator for offline diagnostic bundle export (BL-091).
/// Gathers player-safe session/display metadata, exports a PII-scrubbed ZIP via
/// <see cref="DiagnosticBundleExporter"/>, and reveals the output file in Explorer
/// with strict path validation and zero outbound network calls.
/// </summary>
public static class DiagnosticExportHelper
{
    public static string ResolveAppVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(DiagnosticExportHelper).Assembly;
        string? infoVer = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            return infoVer;
        }

        return assembly.GetName().Version?.ToString() ?? "0.0.0-dev";
    }

    public static string ResolveDisplaySummary()
    {
        try
        {
            double width = SystemParameters.PrimaryScreenWidth;
            double height = SystemParameters.PrimaryScreenHeight;
            return $"{width:F0}x{height:F0} logical px";
        }
        catch
        {
            return "unavailable";
        }
    }

    public static DiagnosticSessionMetadata BuildSessionMetadata(ISimulationSessionHost? session)
    {
        bool hasLiveSession = session is not null && !session.IsStandbyMode;
        return new DiagnosticSessionMetadata(
            AppVersion: ResolveAppVersion(),
            ActiveMapId: hasLiveSession ? session!.MapId : null,
            ActiveMapTitle: hasLiveSession ? session!.EffectivePlantName : null,
            MasterSeed: hasLiveSession ? session!.MasterSeed : null,
            CurrentTick: hasLiveSession ? session!.CurrentSnapshot.Tick : null,
            ActiveSaveSlotId: hasLiveSession ? session!.ActiveSaveSlotId : null,
            DisplaySummary: ResolveDisplaySummary());
    }

    public static DiagnosticBundleResult ExportOfflineBundle(
        ISimulationSessionHost? session,
        bool includeActiveSaveSlot,
        string? userDataRootOverride = null,
        string? outputDirectoryOverride = null,
        Func<DiagnosticBundleOptions, DiagnosticBundleResult>? exporterOverride = null,
        Action<string>? revealFileOverride = null)
    {
        string userDataRoot = string.IsNullOrWhiteSpace(userDataRootOverride)
            ? LocalUserDataCleaner.GetDefaultUserDataRoot()
            : userDataRootOverride;

        var metadata = BuildSessionMetadata(session);
        var options = new DiagnosticBundleOptions(
            UserDataRoot: userDataRoot,
            SessionMetadata: metadata,
            IncludeActiveSaveSlot: includeActiveSaveSlot && !string.IsNullOrWhiteSpace(metadata.ActiveSaveSlotId),
            OutputDirectory: outputDirectoryOverride);

        DiagnosticLogger.Default.LogInfo(
            "DIAGNOSTICS",
            $"Exporting offline diagnostic bundle (includeActiveSaveSlot={options.IncludeActiveSaveSlot}).");

        var result = exporterOverride is not null
            ? exporterOverride(options)
            : DiagnosticBundleExporter.ExportBundle(options);

        if (result.Succeeded && !string.IsNullOrWhiteSpace(result.ZipFilePath))
        {
            if (revealFileOverride is not null)
            {
                revealFileOverride(result.ZipFilePath);
            }
            else
            {
                TryRevealInExplorer(result.ZipFilePath, userDataRoot);
            }
        }

        return result;
    }

    public static void TryRevealInExplorer(string zipFilePath, string? expectedRoot = null)
    {
        try
        {
            string fullPath = Path.GetFullPath(zipFilePath);
            if (!File.Exists(fullPath))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(expectedRoot)
                && !DiagnosticSanitizer.IsPathContainedWithin(expectedRoot, fullPath))
            {
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = false
            };
            psi.ArgumentList.Add($"/select,{fullPath}");
            Process.Start(psi);
        }
        catch
        {
            // Never fail diagnostic export if Explorer shell launch is unavailable.
        }
    }
}
