using System.Globalization;
using System.Text;

namespace WindPark.Persistence;

public sealed record DiagnosticSessionMetadata(
    string AppVersion,
    string? ActiveMapId = null,
    string? ActiveMapTitle = null,
    ulong? MasterSeed = null,
    long? CurrentTick = null,
    string? ActiveSaveSlotId = null,
    string? DisplaySummary = null);

/// <summary>
/// Thread-safe, bounded rolling file logger and crash report writer (BL-091).
/// Stores at most <see cref="DefaultMaxRollingFiles"/> rolling session logs (1 MB each)
/// plus up to <see cref="DefaultMaxCrashFiles"/> sanitized crash reports under
/// <c>%LOCALAPPDATA%\WindPark\logs\</c>. Strictly offline with zero network calls.
/// </summary>
public sealed class DiagnosticLogger
{
    public const int DefaultMaxRollingFiles = 5;
    public const long DefaultMaxFileBytes = 1024 * 1024; // 1 MB per rolling file
    public const int DefaultMaxCrashFiles = 10;
    public const string ActiveLogFileName = "windpark-session.log";

    private static readonly Lazy<DiagnosticLogger> DefaultInstance = new(() =>
    {
        string root = LocalUserDataCleaner.GetDefaultUserDataRoot();
        string logsDir = DiagnosticSanitizer.ResolveContainedChildPath(root, "logs");
        return new DiagnosticLogger(logsDir);
    });

    public static DiagnosticLogger Default => DefaultInstance.Value;

    private readonly object _sync = new();
    private readonly string _logsDirectory;
    private readonly int _maxRollingFiles;
    private readonly long _maxFileBytes;
    private readonly int _maxCrashFiles;
    private readonly string? _userProfileOverride;
    private readonly string? _userNameOverride;
    private readonly string? _machineNameOverride;

    public DiagnosticLogger(
        string logsDirectory,
        int maxRollingFiles = DefaultMaxRollingFiles,
        long maxFileBytes = DefaultMaxFileBytes,
        int maxCrashFiles = DefaultMaxCrashFiles,
        string? userProfileOverride = null,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(logsDirectory))
        {
            throw new ArgumentException("Logs directory is required.", nameof(logsDirectory));
        }

        _logsDirectory = Path.GetFullPath(logsDirectory);
        _maxRollingFiles = Math.Clamp(maxRollingFiles, 1, 20);
        _maxFileBytes = Math.Max(4096, maxFileBytes);
        _maxCrashFiles = Math.Clamp(maxCrashFiles, 1, 50);
        _userProfileOverride = userProfileOverride;
        _userNameOverride = userNameOverride;
        _machineNameOverride = machineNameOverride;
    }

    public string LogsDirectory => _logsDirectory;
    public int MaxRollingFiles => _maxRollingFiles;
    public long MaxFileBytes => _maxFileBytes;

    public void LogInfo(string category, string message) => WriteEntry("INFO", category, message, null);

    public void LogWarning(string category, string message) => WriteEntry("WARN", category, message, null);

    public void LogError(string category, string message, Exception? exception = null) =>
        WriteEntry("ERROR", category, message, exception);

    public string? WriteCrashReport(
        string source,
        Exception exception,
        DiagnosticSessionMetadata? sessionMetadata = null)
    {
        if (exception is null)
        {
            return null;
        }

        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(_logsDirectory);

                string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                string fileName = $"crash-{stamp}.log";
                string fullPath = DiagnosticSanitizer.ResolveContainedChildPath(_logsDirectory, fileName);

                var sb = new StringBuilder();
                sb.AppendLine("======================================================================");
                sb.AppendLine("  WindPark Offline Crash Report (PII & Local Paths Sanitized)");
                sb.AppendLine("======================================================================");
                sb.AppendLine($"Timestamp (UTC) : {DateTimeOffset.UtcNow:O}");
                sb.AppendLine($"Crash Source    : {Sanitize(source)}");
                sb.AppendLine($"App Version     : {Sanitize(sessionMetadata?.AppVersion ?? "unknown")}");
                sb.AppendLine($"OS              : {Sanitize(System.Runtime.InteropServices.RuntimeInformation.OSDescription)}");
                sb.AppendLine($"Architecture    : {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
                sb.AppendLine($".NET Runtime    : {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");

                if (sessionMetadata is not null)
                {
                    if (!string.IsNullOrWhiteSpace(sessionMetadata.ActiveMapId))
                    {
                        sb.AppendLine($"Active Map      : {Sanitize(sessionMetadata.ActiveMapId)} ({Sanitize(sessionMetadata.ActiveMapTitle ?? string.Empty)})");
                    }
                    if (sessionMetadata.MasterSeed.HasValue)
                    {
                        sb.AppendLine($"World Seed      : {sessionMetadata.MasterSeed.Value}");
                    }
                    if (sessionMetadata.CurrentTick.HasValue)
                    {
                        sb.AppendLine($"Simulation Tick : {sessionMetadata.CurrentTick.Value}");
                    }
                    if (!string.IsNullOrWhiteSpace(sessionMetadata.DisplaySummary))
                    {
                        sb.AppendLine($"Display         : {Sanitize(sessionMetadata.DisplaySummary)}");
                    }
                }

                sb.AppendLine();
                sb.AppendLine("--- Exception Details ---");
                sb.AppendLine(Sanitize(exception.ToString()));
                sb.AppendLine();
                sb.AppendLine("--- How to Report This Crash ---");
                sb.AppendLine($"GitHub Issues   : {DiagnosticSanitizer.IssuesUrl}");
                sb.AppendLine($"Email (no GitHub): {DiagnosticSanitizer.MaintainersEmail}");

                File.WriteAllText(fullPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                PruneOldCrashFilesLocked();

                WriteEntryLocked("CRASH", source, $"Unhandled {exception.GetType().Name}: {exception.Message} (saved {fileName})", null);
                return fullPath;
            }
        }
        catch
        {
            // Never throw from an unhandled-exception crash writer.
            return null;
        }
    }

    private void WriteEntry(string level, string category, string message, Exception? exception)
    {
        try
        {
            lock (_sync)
            {
                WriteEntryLocked(level, category, message, exception);
            }
        }
        catch
        {
            // Diagnostic logging must never disrupt simulation or UI execution.
        }
    }

    private void WriteEntryLocked(string level, string category, string message, Exception? exception)
    {
        Directory.CreateDirectory(_logsDirectory);
        string activePath = DiagnosticSanitizer.ResolveContainedChildPath(_logsDirectory, ActiveLogFileName);

        string safeCategory = Sanitize(string.IsNullOrWhiteSpace(category) ? "GENERAL" : category).Replace('\r', ' ').Replace('\n', ' ');
        string safeMessage = Sanitize(message).Replace('\r', ' ').Replace('\n', ' ');

        var sb = new StringBuilder();
        sb.Append(DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        sb.Append(" [").Append(level).Append("] [").Append(safeCategory).Append("] ");
        sb.AppendLine(safeMessage);

        if (exception is not null)
        {
            sb.AppendLine(Sanitize(exception.ToString()));
        }

        string payload = sb.ToString();
        long incomingBytes = Encoding.UTF8.GetByteCount(payload);

        if (File.Exists(activePath))
        {
            var info = new FileInfo(activePath);
            if (info.Length + incomingBytes > _maxFileBytes)
            {
                RotateRollingLogsLocked(activePath);
            }
        }

        File.AppendAllText(activePath, payload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private void RotateRollingLogsLocked(string activePath)
    {
        // Delete oldest rolled file if at capacity.
        int maxArchiveIndex = _maxRollingFiles - 1;
        if (maxArchiveIndex <= 0)
        {
            if (File.Exists(activePath))
            {
                File.Delete(activePath);
            }
            return;
        }

        string oldestPath = DiagnosticSanitizer.ResolveContainedChildPath(_logsDirectory, $"windpark-session.{maxArchiveIndex}.log");
        if (File.Exists(oldestPath))
        {
            File.Delete(oldestPath);
        }

        for (int i = maxArchiveIndex - 1; i >= 1; i--)
        {
            string src = DiagnosticSanitizer.ResolveContainedChildPath(_logsDirectory, $"windpark-session.{i}.log");
            string dst = DiagnosticSanitizer.ResolveContainedChildPath(_logsDirectory, $"windpark-session.{i + 1}.log");
            if (File.Exists(src))
            {
                File.Move(src, dst, overwrite: true);
            }
        }

        string firstRoll = DiagnosticSanitizer.ResolveContainedChildPath(_logsDirectory, "windpark-session.1.log");
        if (File.Exists(activePath))
        {
            File.Move(activePath, firstRoll, overwrite: true);
        }
    }

    private void PruneOldCrashFilesLocked()
    {
        var crashFiles = Directory.EnumerateFiles(_logsDirectory, "crash-*.log", SearchOption.TopDirectoryOnly)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (int i = _maxCrashFiles; i < crashFiles.Count; i++)
        {
            try
            {
                crashFiles[i].Delete();
            }
            catch
            {
                // Ignore best-effort cleanup failure.
            }
        }
    }

    private string Sanitize(string? text) =>
        DiagnosticSanitizer.SanitizeText(text, _userProfileOverride, _userNameOverride, _machineNameOverride);
}
