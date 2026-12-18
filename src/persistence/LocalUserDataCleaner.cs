namespace WindPark.Persistence;

public sealed record CleanStartResult(
    bool Succeeded,
    string TargetDirectory,
    int DeletedFiles,
    int DeletedDirectories,
    IReadOnlyList<string> SkippedWarnings);

/// <summary>
/// Developer utility powering <c>--clean-start</c> (BL-062): wipes locally persisted player-created files
/// under <c>%LOCALAPPDATA%\WindPark</c> before repositories or UI initialize, with strict directory containment.
/// </summary>
public static class LocalUserDataCleaner
{
    public static string GetDefaultUserDataRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindPark");

    public static CleanStartResult Purge(string? targetRootDirectory = null)
    {
        string rawTarget = string.IsNullOrWhiteSpace(targetRootDirectory)
            ? GetDefaultUserDataRoot()
            : targetRootDirectory;

        var warnings = new List<string>();
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(rawTarget).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex)
        {
            warnings.Add($"Rejected invalid path: {ex.Message}");
            return new CleanStartResult(false, rawTarget, 0, 0, warnings);
        }

        if (!IsSafeWindParkUserDataPath(fullPath))
        {
            warnings.Add($"Refused to purge unsafe directory '{fullPath}'. Target must be a non-root 'WindPark' local user-data folder.");
            return new CleanStartResult(false, fullPath, 0, 0, warnings);
        }

        int deletedFiles = 0;
        int deletedDirs = 0;

        if (Directory.Exists(fullPath))
        {
            foreach (string file in Directory.EnumerateFiles(fullPath, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    deletedFiles++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"Could not delete file '{Path.GetFileName(file)}': {ex.Message}");
                }
            }

            foreach (string dir in Directory.EnumerateDirectories(fullPath, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    int nestedFiles = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count();
                    Directory.Delete(dir, recursive: true);
                    deletedFiles += nestedFiles;
                    deletedDirs++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"Could not delete directory '{Path.GetFileName(dir)}': {ex.Message}");
                }
            }
        }

        try
        {
            Directory.CreateDirectory(fullPath);
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not recreate clean directory '{fullPath}': {ex.Message}");
            return new CleanStartResult(false, fullPath, deletedFiles, deletedDirs, warnings);
        }

        return new CleanStartResult(true, fullPath, deletedFiles, deletedDirs, warnings);
    }

    public static bool IsSafeWindParkUserDataPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        string trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? pathRoot = Path.GetPathRoot(trimmed)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(pathRoot) || string.Equals(trimmed, pathRoot, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? leafName = Path.GetFileName(trimmed);
        if (!string.Equals(leafName, "WindPark", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Guard against accidentally targeting a source repository root (contains WindPark.sln or .git).
        if (File.Exists(Path.Combine(trimmed, "WindPark.sln"))
            || Directory.Exists(Path.Combine(trimmed, ".git"))
            || Directory.Exists(Path.Combine(trimmed, "schemas")))
        {
            return false;
        }

        return true;
    }
}
