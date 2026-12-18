using System.IO;

namespace WindPark.UI.Audio;

public sealed record ResolvedAudioAsset(
    ScadaAudioSoundId SoundId,
    string FilePath,
    ScadaAudioSourceKind SourceKind);

/// <summary>
/// Distribution-safe 3-tier audio asset resolver:
///   Tier 1 (Highest): %LOCALAPPDATA%\WindPark\audio\{soundId}.wav     (User-uploaded/custom overrides; survives updates)
///   Tier 2:           &lt;AppDir&gt;\data\audio\{soundId}.wav              (Shipped / distributed audio pack overrides)
///   Tier 3 (Fallback):%LOCALAPPDATA%\WindPark\audio-cache\v1-{id}.wav (Built-in procedural PCM synthesis cache)
/// </summary>
public sealed class ScadaAudioAssetResolver
{
    private readonly string _userAudioDirectory;
    private readonly string _packAudioDirectory;
    private readonly string _synthCacheDirectory;
    private readonly object _cacheLock = new();

    public ScadaAudioAssetResolver(
        string? userAudioDirectory = null,
        string? packAudioDirectory = null,
        string? synthCacheDirectory = null)
    {
        string localRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindPark");

        _userAudioDirectory = string.IsNullOrWhiteSpace(userAudioDirectory)
            ? Path.Combine(localRoot, "audio")
            : userAudioDirectory;

        _packAudioDirectory = string.IsNullOrWhiteSpace(packAudioDirectory)
            ? LocatePackAudioDirectory()
            : packAudioDirectory;

        _synthCacheDirectory = string.IsNullOrWhiteSpace(synthCacheDirectory)
            ? Path.Combine(localRoot, "audio-cache")
            : synthCacheDirectory;
    }

    public string UserAudioDirectory => _userAudioDirectory;
    public string PackAudioDirectory => _packAudioDirectory;
    public string SynthCacheDirectory => _synthCacheDirectory;

    public ResolvedAudioAsset Resolve(ScadaAudioSoundId soundId)
    {
        var def = ScadaAudioCatalog.Get(soundId);

        // Tier 1: User Custom Override (%LOCALAPPDATA%\WindPark\audio\<soundId>.wav)
        string userPath = Path.Combine(_userAudioDirectory, def.WavFileName);
        if (File.Exists(userPath) && ScadaPcmToneSynthesizer.TryValidateWavFile(userPath, out _))
        {
            return new ResolvedAudioAsset(soundId, userPath, ScadaAudioSourceKind.USER_WAV);
        }

        // Tier 2: Distributed / Shipped Audio Pack (<InstallDir>\data\audio\<soundId>.wav)
        if (!string.IsNullOrWhiteSpace(_packAudioDirectory))
        {
            string packPath = Path.Combine(_packAudioDirectory, def.WavFileName);
            if (File.Exists(packPath) && ScadaPcmToneSynthesizer.TryValidateWavFile(packPath, out _))
            {
                return new ResolvedAudioAsset(soundId, packPath, ScadaAudioSourceKind.PACK_WAV);
            }
        }

        // Tier 3: Built-In Procedural PCM Cache (%LOCALAPPDATA%\WindPark\audio-cache\v1-<soundId>.wav)
        string cachePath = EnsureSynthCached(def);
        return new ResolvedAudioAsset(soundId, cachePath, ScadaAudioSourceKind.BUILTIN_SYNTH);
    }

    public bool TryInstallUserWav(ScadaAudioSoundId soundId, string sourceFilePath, out string message)
    {
        if (!ScadaPcmToneSynthesizer.TryValidateWavFile(sourceFilePath, out string validationError))
        {
            message = validationError;
            return false;
        }

        var def = ScadaAudioCatalog.Get(soundId);
        try
        {
            Directory.CreateDirectory(_userAudioDirectory);
            string destPath = Path.Combine(_userAudioDirectory, def.WavFileName);
            string tempPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
            File.Copy(sourceFilePath, tempPath, overwrite: true);
            File.Move(tempPath, destPath, overwrite: true);
            message = $"Installed custom WAV for {def.DisplayName} ({def.WavFileName}).";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Failed to save custom WAV: {ex.Message}";
            return false;
        }
    }

    public bool RemoveUserWav(ScadaAudioSoundId soundId, out string message)
    {
        var def = ScadaAudioCatalog.Get(soundId);
        string userPath = Path.Combine(_userAudioDirectory, def.WavFileName);
        if (!File.Exists(userPath))
        {
            message = $"No user custom WAV override found for {def.DisplayName}.";
            return false;
        }

        try
        {
            File.Delete(userPath);
            message = $"Reverted {def.DisplayName} to default audio.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Unable to remove custom WAV: {ex.Message}";
            return false;
        }
    }

    public int ExportBuiltInWavs(string? targetDirectory = null)
    {
        string dest = string.IsNullOrWhiteSpace(targetDirectory)
            ? Path.Combine(_userAudioDirectory, "exported-defaults")
            : targetDirectory;
        return ScadaPcmToneSynthesizer.ExportAllBuiltInWavs(dest);
    }

    public string EnsureUserAudioDirectoryExists()
    {
        Directory.CreateDirectory(_userAudioDirectory);
        return _userAudioDirectory;
    }

    private string EnsureSynthCached(ScadaAudioSoundDefinition def)
    {
        string cacheFile = Path.Combine(_synthCacheDirectory, $"{ScadaPcmToneSynthesizer.SynthCacheVersion}-{def.WavFileName}");
        lock (_cacheLock)
        {
            if (File.Exists(cacheFile) && new FileInfo(cacheFile).Length >= 44)
            {
                return cacheFile;
            }

            Directory.CreateDirectory(_synthCacheDirectory);
            byte[] wavBytes = ScadaPcmToneSynthesizer.SynthesizeWavBytes(def.SoundId);
            string tempFile = $"{cacheFile}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tempFile, wavBytes);
            File.Move(tempFile, cacheFile, overwrite: true);
            return cacheFile;
        }
    }

    private static string LocatePackAudioDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "data", "audio");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            string dataRoot = Path.Combine(dir.FullName, "data");
            if (Directory.Exists(dataRoot))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        return Path.Combine(AppContext.BaseDirectory, "data", "audio");
    }
}
