using System.Globalization;
using System.Text.Json;
using WindPark.Contracts.Domains;

namespace WindPark.Persistence;

/// <summary>
/// Manages local versioned save slots (dynamic growing list: slot-1, slot-2, ...) under
/// %LOCALAPPDATA%\WindPark\saves\ (or an injected root directory for deterministic headless tests)
/// using atomic write-and-replace and strict path-traversal containment.
/// </summary>
public sealed class SaveSlotRepository
{
    public const string SaveFileExtension = ".save.json";

    private readonly string _savesDirectory;
    private readonly object _ioLock = new();

    public SaveSlotRepository(string? savesDirectory = null)
    {
        _savesDirectory = string.IsNullOrWhiteSpace(savesDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindPark", "saves")
            : savesDirectory;
    }

    public string SavesDirectory => _savesDirectory;

    public static string NormalizeSlotId(string slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId)) return "slot-1";
        string trimmed = slotId.Trim().ToLowerInvariant();
        if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out int bareNumber) && bareNumber > 0)
        {
            return $"slot-{bareNumber}";
        }
        if (trimmed.StartsWith("slot-", StringComparison.Ordinal)
            && int.TryParse(trimmed[5..], NumberStyles.None, CultureInfo.InvariantCulture, out int prefixedNumber)
            && prefixedNumber > 0)
        {
            return $"slot-{prefixedNumber}";
        }
        return trimmed;
    }

    public static bool TryParseSlotNumber(string slotId, out int slotNumber)
    {
        slotNumber = 0;
        if (string.IsNullOrWhiteSpace(slotId)) return false;
        string normalized = NormalizeSlotId(slotId);
        return normalized.StartsWith("slot-", StringComparison.Ordinal)
            && int.TryParse(normalized[5..], NumberStyles.None, CultureInfo.InvariantCulture, out slotNumber)
            && slotNumber > 0;
    }

    public static bool IsSafeSlotId(string slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId) || slotId.Length > 64)
        {
            return false;
        }

        foreach (char c in slotId)
        {
            bool allowed = (c >= 'a' && c <= 'z')
                || (c >= '0' && c <= '9')
                || c == '-'
                || c == '_';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    public string GetSlotFilePath(string slotId)
    {
        string normalized = NormalizeSlotId(slotId);
        if (!IsSafeSlotId(normalized))
        {
            throw new ArgumentException(
                $"Invalid save slot identifier '{slotId}'. Only ASCII letters, digits, hyphens, and underscores are allowed.",
                nameof(slotId));
        }

        string rootFull = Path.GetFullPath(_savesDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidateFull = Path.GetFullPath(Path.Combine(rootFull, $"{normalized}{SaveFileExtension}"));
        string expectedPrefix = rootFull + Path.DirectorySeparatorChar;
        if (!candidateFull.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Save slot path '{candidateFull}' escapes the configured saves directory.",
                nameof(slotId));
        }

        return candidateFull;
    }

    /// <summary>
    /// Discovers all valid occupied save files in the saves directory (sorted most recently saved first)
    /// and always appends exactly 1 trailing empty slot (slot-1 when empty, slot-{max+1} when saves exist).
    /// </summary>
    public IReadOnlyList<SaveSlotMetadata> ListAllSlots()
    {
        var occupied = new List<(SaveSlotMetadata Meta, DateTimeOffset SavedAt)>();
        int maxSlotNumber = 0;

        lock (_ioLock)
        {
            if (Directory.Exists(_savesDirectory))
            {
                foreach (string filePath in Directory.EnumerateFiles(_savesDirectory, $"*{SaveFileExtension}", SearchOption.TopDirectoryOnly))
                {
                    string fileName = Path.GetFileName(filePath);
                    if (string.IsNullOrWhiteSpace(fileName)
                        || !fileName.EndsWith(SaveFileExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string rawSlotId = fileName[..^SaveFileExtension.Length];
                    string slotId = NormalizeSlotId(rawSlotId);
                    if (!IsSafeSlotId(slotId))
                    {
                        continue;
                    }

                    // Verify strict path containment before reading.
                    string validatedPath;
                    try
                    {
                        validatedPath = GetSlotFilePath(slotId);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }

                    if (!File.Exists(validatedPath))
                    {
                        continue;
                    }

                    int slotNumber = TryParseSlotNumber(slotId, out int parsedNum) ? parsedNum : 0;
                    if (slotNumber > maxSlotNumber)
                    {
                        maxSlotNumber = slotNumber;
                    }

                    try
                    {
                        int effectiveSlotNum = slotNumber > 0 ? slotNumber : maxSlotNumber + 1;
                        byte[] rawBytes = File.ReadAllBytes(validatedPath);
                        if (!TryReadCurrentSlotMetadataFast(rawBytes, slotId, effectiveSlotNum, out var meta))
                        {
                            using var ms = new MemoryStream(rawBytes, writable: false);
                            var doc = SaveGameSerializer.Deserialize(ms);
                            meta = ExtractMetadata(slotId, effectiveSlotNum, doc);
                        }
                        var savedAt = DateTimeOffset.TryParse(meta.SavedAtIso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
                            ? dto
                            : DateTimeOffset.MinValue;
                        occupied.Add((meta, savedAt));
                    }
                    catch (Exception ex)
                    {
                        // Gracefully skip corrupted/unreadable files rather than crashing startup, while recording a diagnostic trace.
                        DiagnosticLogger.Default.LogWarning("SAVE", $"Skipping unreadable save slot '{slotId}': {ex.Message}");
                    }
                }
            }
        }

        var result = occupied
            .OrderByDescending(static x => x.SavedAt)
            .ThenBy(static x => x.Meta.SlotNumber)
            .ThenBy(static x => x.Meta.SlotId, StringComparer.OrdinalIgnoreCase)
            .Select(static x => x.Meta)
            .ToList();

        int nextSlotNumber = maxSlotNumber + 1;
        result.Add(CreateBlankSlotMetadata($"slot-{nextSlotNumber}", nextSlotNumber));
        return result;
    }

    public string AllocateNextSlotId()
    {
        var slots = ListAllSlots();
        var emptySlot = slots.LastOrDefault(static s => !s.IsOccupied);
        return emptySlot?.SlotId ?? "slot-1";
    }

    public void SaveSlot(string slotId, SaveGameDocument document)
    {
        string normalized = NormalizeSlotId(slotId);
        var normalizedDoc = document with
        {
            SchemaVersion = SaveGameMigrator.CurrentSchemaVersion,
            SaveId = normalized,
            SavedAtIso = string.IsNullOrWhiteSpace(document.SavedAtIso)
                ? DateTimeOffset.UtcNow.ToString("O")
                : document.SavedAtIso
        };

        lock (_ioLock)
        {
            Directory.CreateDirectory(_savesDirectory);
            string targetPath = GetSlotFilePath(normalized);
            string tempPath = $"{targetPath}.tmp.{Guid.NewGuid():N}";
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65536))
                {
                    SaveGameSerializer.SerializeToStream(fs, normalizedDoc);
                }
                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Best-effort orphan temp-file cleanup.
                }
                throw;
            }
        }
    }

    public SaveGameDocument? LoadSlot(string slotId)
    {
        string normalized = NormalizeSlotId(slotId);
        lock (_ioLock)
        {
            string path = GetSlotFilePath(normalized);
            if (!File.Exists(path))
            {
                return null;
            }

            using var fs = File.OpenRead(path);
            return SaveGameSerializer.Deserialize(fs);
        }
    }

    public bool DeleteSlot(string slotId)
    {
        string normalized = NormalizeSlotId(slotId);
        lock (_ioLock)
        {
            string path = GetSlotFilePath(normalized);
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
    }

    public static SaveSlotMetadata ExtractMetadata(string slotId, int slotNumber, SaveGameDocument doc)
    {
        var turbines = doc.State.TurbineFleet.Turbines;
        int total = turbines.Count;
        int avail = turbines.Count(static t =>
            t.OperationalState is not TurbineOperationalState.FAULT_TRIP
            and not TurbineOperationalState.LOTO_MAINTENANCE);
        double availPct = total > 0 ? Math.Round((avail / (double)total) * 100.0, 1) : 0.0;

        string displayTitle = !string.IsNullOrWhiteSpace(doc.CustomPlantName)
            ? doc.CustomPlantName.Trim()
            : (string.IsNullOrWhiteSpace(doc.MapTitle) ? doc.MapId : doc.MapTitle);

        return new SaveSlotMetadata(
            SlotId: slotId,
            SlotNumber: slotNumber,
            IsOccupied: true,
            MapId: doc.MapId,
            MapTitle: displayTitle,
            SavedAtIso: doc.SavedAtIso,
            DayNumber: Math.Max(1, doc.State.WeatherSite.DayNumber),
            MinuteOfDay: Math.Clamp(doc.State.WeatherSite.MinuteOfDay, 0, 1439),
            CurrentTick: doc.CurrentTick,
            CashBalanceUsd: doc.State.PlantBessGrid.CashBalanceUsd,
            PlantAvailabilityPct: availPct,
            TurbineCount: total,
            CustomPlantName: doc.CustomPlantName);
    }

    private static bool TryReadCurrentSlotMetadataFast(
        ReadOnlySpan<byte> utf8Json,
        string slotId,
        int slotNumber,
        out SaveSlotMetadata metadata)
    {
        metadata = null!;
        var reader = new Utf8JsonReader(utf8Json);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        bool isCurrentSchema = false;
        string? mapId = null;
        string? mapTitle = null;
        string? customPlantName = null;
        string? savedAtIso = null;
        long currentTick = 0;
        bool sawCurrentTick = false;
        bool sawState = false;
        bool sawWeather = false;
        bool sawPlant = false;
        bool sawFleet = false;
        int dayNumber = 1;
        int minuteOfDay = 0;
        double cashBalanceUsd = 0.0;
        int turbineCount = 0;
        int availableTurbines = 0;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            if (reader.ValueTextEquals("schemaVersion"u8))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.String) return false;
                if (!reader.ValueTextEquals("0.8.0"u8))
                {
                    return false;
                }
                isCurrentSchema = true;
            }
            else if (reader.ValueTextEquals("mapId"u8))
            {
                if (!reader.Read()) return false;
                mapId = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (reader.ValueTextEquals("mapTitle"u8))
            {
                if (!reader.Read()) return false;
                mapTitle = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (reader.ValueTextEquals("customPlantName"u8))
            {
                if (!reader.Read()) return false;
                customPlantName = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (reader.ValueTextEquals("savedAtIso"u8))
            {
                if (!reader.Read()) return false;
                savedAtIso = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            else if (reader.ValueTextEquals("currentTick"u8))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out currentTick))
                {
                    return false;
                }
                sawCurrentTick = true;
            }
            else if (reader.ValueTextEquals("state"u8))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    return false;
                }
                sawState = true;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName) return false;
                    if (reader.ValueTextEquals("weatherSite"u8))
                    {
                        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
                        sawWeather = true;
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                        {
                            if (reader.TokenType != JsonTokenType.PropertyName) return false;
                            if (reader.ValueTextEquals("dayNumber"u8))
                            {
                                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out dayNumber)) return false;
                            }
                            else if (reader.ValueTextEquals("minuteOfDay"u8))
                            {
                                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out minuteOfDay)) return false;
                            }
                            else
                            {
                                if (!reader.Read()) return false;
                                reader.Skip();
                            }
                        }
                    }
                    else if (reader.ValueTextEquals("plantBessGrid"u8))
                    {
                        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
                        sawPlant = true;
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                        {
                            if (reader.TokenType != JsonTokenType.PropertyName) return false;
                            if (reader.ValueTextEquals("cashBalanceUsd"u8))
                            {
                                if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out cashBalanceUsd)) return false;
                            }
                            else
                            {
                                if (!reader.Read()) return false;
                                reader.Skip();
                            }
                        }
                    }
                    else if (reader.ValueTextEquals("turbineFleet"u8))
                    {
                        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                        {
                            if (reader.TokenType != JsonTokenType.PropertyName) return false;
                            if (reader.ValueTextEquals("turbines"u8))
                            {
                                if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return false;
                                sawFleet = true;
                                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                                {
                                    if (reader.TokenType != JsonTokenType.StartObject) return false;
                                    turbineCount++;
                                    bool isAvail = true;
                                    while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                                    {
                                        if (reader.TokenType != JsonTokenType.PropertyName) return false;
                                        if (reader.ValueTextEquals("operationalState"u8))
                                        {
                                            if (!reader.Read()) return false;
                                            if (reader.TokenType == JsonTokenType.String
                                                && (reader.ValueTextEquals("FAULT_TRIP"u8) || reader.ValueTextEquals("LOTO_MAINTENANCE"u8)))
                                            {
                                                isAvail = false;
                                            }
                                            else if (reader.TokenType == JsonTokenType.Number
                                                && reader.TryGetInt32(out int opNum)
                                                && (opNum == (int)TurbineOperationalState.FAULT_TRIP || opNum == (int)TurbineOperationalState.LOTO_MAINTENANCE))
                                            {
                                                isAvail = false;
                                            }
                                        }
                                        else
                                        {
                                            if (!reader.Read()) return false;
                                            reader.Skip();
                                        }
                                    }
                                    if (isAvail)
                                    {
                                        availableTurbines++;
                                    }
                                }
                            }
                            else
                            {
                                if (!reader.Read()) return false;
                                reader.Skip();
                            }
                        }
                    }
                    else
                    {
                        if (!reader.Read()) return false;
                        reader.Skip();
                    }
                }
            }
            else
            {
                if (!reader.Read()) return false;
                reader.Skip();
            }
        }

        // Ensure no trailing garbage tokens after root object and all required sections were present.
        if (reader.Read()
            || !isCurrentSchema
            || !sawCurrentTick
            || !sawState
            || !sawWeather
            || !sawPlant
            || !sawFleet
            || string.IsNullOrWhiteSpace(mapId))
        {
            return false;
        }

        double availPct = turbineCount > 0 ? Math.Round((availableTurbines / (double)turbineCount) * 100.0, 1) : 0.0;
        string displayTitle = !string.IsNullOrWhiteSpace(customPlantName)
            ? customPlantName.Trim()
            : (string.IsNullOrWhiteSpace(mapTitle) ? mapId : mapTitle);

        metadata = new SaveSlotMetadata(
            SlotId: slotId,
            SlotNumber: slotNumber,
            IsOccupied: true,
            MapId: mapId,
            MapTitle: displayTitle,
            SavedAtIso: savedAtIso ?? string.Empty,
            DayNumber: Math.Max(1, dayNumber),
            MinuteOfDay: Math.Clamp(minuteOfDay, 0, 1439),
            CurrentTick: currentTick,
            CashBalanceUsd: cashBalanceUsd,
            PlantAvailabilityPct: availPct,
            TurbineCount: turbineCount,
            CustomPlantName: customPlantName);
        return true;
    }

    private static SaveSlotMetadata CreateBlankSlotMetadata(string slotId, int slotNumber) =>
        new(
            SlotId: slotId,
            SlotNumber: slotNumber,
            IsOccupied: false,
            MapId: string.Empty,
            MapTitle: "New Wind Power Plant",
            SavedAtIso: string.Empty,
            DayNumber: 0,
            MinuteOfDay: 0,
            CurrentTick: 0,
            CashBalanceUsd: 0.0,
            PlantAvailabilityPct: 0.0,
            TurbineCount: 0);
}
