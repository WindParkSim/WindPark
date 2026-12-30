using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WindPark.Persistence;

public sealed record DiagnosticBundleOptions(
    string UserDataRoot,
    DiagnosticSessionMetadata SessionMetadata,
    bool IncludeActiveSaveSlot = false,
    string? OutputDirectory = null,
    string? UserProfileOverride = null,
    string? UserNameOverride = null,
    string? MachineNameOverride = null);

public sealed record DiagnosticBundleResult(
    bool Succeeded,
    string? ZipFilePath,
    int IncludedFileCount,
    long ZipSizeBytes,
    string SummaryMessage,
    string? ErrorMessage = null);

/// <summary>
/// Exports a single self-contained, PII-scrubbed offline <c>.zip</c> diagnostic bundle
/// for playtester bug and crash reporting (BL-091). Zero network calls.
/// </summary>
public static class DiagnosticBundleExporter
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static DiagnosticBundleResult ExportBundle(DiagnosticBundleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.SessionMetadata);

        string userDataRoot;
        try
        {
            userDataRoot = Path.GetFullPath(options.UserDataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex)
        {
            return Fail($"Invalid user data directory: {ex.Message}");
        }

        if (!LocalUserDataCleaner.IsSafeWindParkUserDataPath(userDataRoot))
        {
            return Fail($"Refused to read from unsafe directory '{userDataRoot}'. Directory must be a contained 'WindPark' local user-data folder.");
        }

        string outputDir;
        try
        {
            outputDir = string.IsNullOrWhiteSpace(options.OutputDirectory)
                ? DiagnosticSanitizer.ResolveContainedChildPath(userDataRoot, "diagnostics")
                : Path.GetFullPath(options.OutputDirectory);
        }
        catch (Exception ex)
        {
            return Fail($"Invalid diagnostic export directory: {ex.Message}");
        }

        string stagingDir = Path.Combine(Path.GetTempPath(), $"windpark-diag-stage-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(outputDir);
            Directory.CreateDirectory(stagingDir);

            int includedCount = 0;
            bool activeSaveIncluded = false;

            // 1. Optional active save slot (opt-in only; staged first so manifest accurately reflects actual inclusion)
            if (options.IncludeActiveSaveSlot && !string.IsNullOrWhiteSpace(options.SessionMetadata.ActiveSaveSlotId))
            {
                string slotId = SaveSlotRepository.NormalizeSlotId(options.SessionMetadata.ActiveSaveSlotId);
                if (SaveSlotRepository.IsSafeSlotId(slotId))
                {
                    string savesDir = DiagnosticSanitizer.ResolveContainedChildPath(userDataRoot, "saves");
                    string saveFileName = $"{slotId}{SaveSlotRepository.SaveFileExtension}";
                    string candidateSavePath = DiagnosticSanitizer.ResolveContainedChildPath(savesDir, saveFileName);
                    if (!File.Exists(candidateSavePath))
                    {
                        string legacyFileName = $"{slotId}.json";
                        string legacyPath = DiagnosticSanitizer.ResolveContainedChildPath(savesDir, legacyFileName);
                        if (File.Exists(legacyPath))
                        {
                            saveFileName = legacyFileName;
                            candidateSavePath = legacyPath;
                        }
                    }
                    if (File.Exists(candidateSavePath) && DiagnosticSanitizer.IsPathContainedWithin(savesDir, candidateSavePath))
                    {
                        string stagedSavesDir = DiagnosticSanitizer.ResolveContainedChildPath(stagingDir, "saves");
                        Directory.CreateDirectory(stagedSavesDir);
                        string rawSave = File.ReadAllText(candidateSavePath, Encoding.UTF8);
                        // Preserve save JSON structure while scrubbing any local user profile paths.
                        string scrubbedSave = ScrubSavePathsOnly(rawSave, options);
                        File.WriteAllText(
                            DiagnosticSanitizer.ResolveContainedChildPath(stagedSavesDir, saveFileName),
                            scrubbedSave,
                            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        includedCount++;
                        activeSaveIncluded = true;
                    }
                }
            }

            // 2. README explaining bundle contents and reporting paths
            string readmeText = BuildBundleReadme(options, activeSaveIncluded);
            File.WriteAllText(
                DiagnosticSanitizer.ResolveContainedChildPath(stagingDir, "README-DIAGNOSTICS.txt"),
                readmeText,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            includedCount++;

            // 3. Non-PII system and session metadata
            string systemInfoJson = BuildSystemInfoJson(options, activeSaveIncluded);
            File.WriteAllText(
                DiagnosticSanitizer.ResolveContainedChildPath(stagingDir, "system-info.json"),
                systemInfoJson,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            includedCount++;

            // 4. Sanitized rolling session logs and crash dumps
            string sourceLogsDir = DiagnosticSanitizer.ResolveContainedChildPath(userDataRoot, "logs");
            if (Directory.Exists(sourceLogsDir))
            {
                string stagedLogsDir = DiagnosticSanitizer.ResolveContainedChildPath(stagingDir, "logs");
                Directory.CreateDirectory(stagedLogsDir);

                foreach (string logFile in Directory.EnumerateFiles(sourceLogsDir, "*.log", SearchOption.TopDirectoryOnly))
                {
                    if (!DiagnosticSanitizer.IsPathContainedWithin(sourceLogsDir, logFile))
                    {
                        continue;
                    }

                    string fileName = Path.GetFileName(logFile);
                    string raw = File.ReadAllText(logFile, Encoding.UTF8);
                    string scrubbed = Sanitize(raw, options);
                    string dest = DiagnosticSanitizer.ResolveContainedChildPath(stagedLogsDir, fileName);
                    File.WriteAllText(dest, scrubbed, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    includedCount++;
                }
            }

            // 5. Sanitized user-settings.json (if present)
            string settingsPath = DiagnosticSanitizer.ResolveContainedChildPath(userDataRoot, "user-settings.json");
            if (File.Exists(settingsPath))
            {
                string rawSettings = File.ReadAllText(settingsPath, Encoding.UTF8);
                string scrubbedSettings = Sanitize(rawSettings, options);
                File.WriteAllText(
                    DiagnosticSanitizer.ResolveContainedChildPath(stagingDir, "user-settings.json"),
                    scrubbedSettings,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                includedCount++;
            }

            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string zipName = $"WindPark-Diagnostics-{stamp}.zip";
            string zipPath = DiagnosticSanitizer.ResolveContainedChildPath(outputDir, zipName);
            if (File.Exists(zipPath))
            {
                zipName = $"WindPark-Diagnostics-{stamp}-{Guid.NewGuid().ToString("N")[..6]}.zip";
                zipPath = DiagnosticSanitizer.ResolveContainedChildPath(outputDir, zipName);
            }

            ZipFile.CreateFromDirectory(stagingDir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            long zipSize = new FileInfo(zipPath).Length;

            string summary = $"Diagnostic bundle exported ({zipName}, {includedCount} files). Attach at {DiagnosticSanitizer.IssuesUrl} or email {DiagnosticSanitizer.MaintainersEmail}.";
            return new DiagnosticBundleResult(
                Succeeded: true,
                ZipFilePath: zipPath,
                IncludedFileCount: includedCount,
                ZipSizeBytes: zipSize,
                SummaryMessage: summary);
        }
        catch (Exception ex)
        {
            return Fail($"Failed to export diagnostic bundle: {Sanitize(ex.Message, options)}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingDir))
                {
                    Directory.Delete(stagingDir, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup failures.
            }
        }
    }

    private static string BuildBundleReadme(DiagnosticBundleOptions options, bool activeSaveIncluded)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WindPark Offline Diagnostic Bundle");
        sb.AppendLine("==================================");
        sb.AppendLine($"Exported (UTC)      : {DateTimeOffset.UtcNow:O}");
        sb.AppendLine($"App Version         : {Sanitize(options.SessionMetadata.AppVersion, options)}");
        sb.AppendLine($"Active Save Included: {(activeSaveIncluded ? "Yes (opt-in)" : "No")}");
        sb.AppendLine();
        sb.AppendLine("Privacy Notice:");
        sb.AppendLine("- Created 100% offline. WindPark never uploads logs or telemetry automatically.");
        sb.AppendLine("- Local Windows profile paths (C:\\Users\\<name>), usernames, and machine names");
        sb.AppendLine("  were automatically scrubbed before packaging.");
        sb.AppendLine();
        sb.AppendLine("How to Submit a Bug Report:");
        sb.AppendLine($"- Primary (GitHub Issues): {DiagnosticSanitizer.IssuesUrl}");
        sb.AppendLine("  Open a new issue and drag-and-drop this ZIP file into the description.");
        sb.AppendLine($"- Alternative (Email): {DiagnosticSanitizer.MaintainersEmail}");
        sb.AppendLine("  If you do not have a GitHub account, email this ZIP file and a brief note");
        sb.AppendLine("  describing what happened directly to the maintainers.");
        return sb.ToString();
    }

    private static string BuildSystemInfoJson(DiagnosticBundleOptions options, bool activeSaveIncluded)
    {
        var meta = options.SessionMetadata;
        var payload = new
        {
            exportedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            appVersion = Sanitize(meta.AppVersion, options),
            osDescription = Sanitize(RuntimeInformation.OSDescription, options),
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            dotnetRuntime = RuntimeInformation.FrameworkDescription,
            displaySummary = Sanitize(meta.DisplaySummary ?? "unavailable", options),
            activeMapId = Sanitize(meta.ActiveMapId ?? string.Empty, options),
            activeMapTitle = Sanitize(meta.ActiveMapTitle ?? string.Empty, options),
            masterSeed = meta.MasterSeed,
            currentTick = meta.CurrentTick,
            activeSaveSlotIncluded = activeSaveIncluded
        };

        return JsonSerializer.Serialize(payload, PrettyJson);
    }

    private static string Sanitize(string text, DiagnosticBundleOptions options) =>
        DiagnosticSanitizer.SanitizeText(text, options.UserProfileOverride, options.UserNameOverride, options.MachineNameOverride);

    private static string ScrubSavePathsOnly(string rawSaveJson, DiagnosticBundleOptions options)
    {
        // Save files legitimately contain full simulation world state; scrub only PII paths/identifiers without corrupting JSON structure.
        string text = rawSaveJson;
        string userProfile = options.UserProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            string normalizedBackslash = userProfile.TrimEnd('\\', '/');
            string normalizedSlash = normalizedBackslash.Replace('\\', '/');
            text = text.Replace(normalizedBackslash.Replace("\\", "\\\\"), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(normalizedBackslash, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(normalizedSlash, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }

    private static DiagnosticBundleResult Fail(string error) =>
        new(
            Succeeded: false,
            ZipFilePath: null,
            IncludedFileCount: 0,
            ZipSizeBytes: 0,
            SummaryMessage: error,
            ErrorMessage: error);
}
