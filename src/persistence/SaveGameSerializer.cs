using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WindPark.Contracts.Domains;

namespace WindPark.Persistence;

public static class SaveGameSerializer
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters =
        {
            new TurbineLockoutReasonJsonConverter(),
            new SensorHistoryDictionaryJsonConverter(),
            new JsonStringEnumConverter()
        }
    };

    private static readonly JsonWriterOptions FastWriterOptions = new()
    {
        Indented = false,
        SkipValidation = true
    };

    public static string Serialize(SaveGameDocument document) =>
        JsonSerializer.Serialize(document, JsonOptions);

    public static void SerializeToStream(Stream utf8Stream, SaveGameDocument document)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        using var writer = new Utf8JsonWriter(utf8Stream, FastWriterOptions);
        JsonSerializer.Serialize(writer, document, JsonOptions);
    }

    public static long MeasureSerializedUtf8Bytes(SaveGameDocument document)
    {
        using var counter = new CountingWriteStream();
        SerializeToStream(counter, document);
        return counter.BytesWritten;
    }

    public static SaveGameDocument Deserialize(string json)
    {
        var root = JsonNode.Parse(json)
            ?? throw new InvalidDataException("Save file JSON deserialized to null.");
        SaveGameMigrator.PreMigrateRawJsonNode(root);
        var raw = root.Deserialize<SaveGameDocument>(JsonOptions)
            ?? throw new InvalidDataException("Save file JSON deserialized to null.");
        return SaveGameMigrator.MigrateToCurrent(raw);
    }

    public static SaveGameDocument Deserialize(Stream utf8Json)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        var root = JsonNode.Parse(utf8Json)
            ?? throw new InvalidDataException("Save file JSON deserialized to null.");
        SaveGameMigrator.PreMigrateRawJsonNode(root);
        var raw = root.Deserialize<SaveGameDocument>(JsonOptions)
            ?? throw new InvalidDataException("Save file JSON deserialized to null.");
        return SaveGameMigrator.MigrateToCurrent(raw);
    }

    private sealed class CountingWriteStream : Stream
    {
        public long BytesWritten { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;
        public override long Position
        {
            get => BytesWritten;
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => BytesWritten += count;
        public override void Write(ReadOnlySpan<byte> buffer) => BytesWritten += buffer.Length;
    }
}

/// <summary>
/// Serializes per-sensor history buffers as compact parallel arrays ({"t":[...],"d":[...],"m":[...],"v":[...]})
/// while accepting both legacy object-array saves and future BL-094 metadata keys on read.
/// </summary>
internal sealed class SensorHistoryDictionaryJsonConverter
    : JsonConverter<IReadOnlyDictionary<string, List<SensorHistoryPoint>>>
{
    // Matches SensorHistoryStore.MaxSamplesPerSensor without adding an Adapters dependency to Persistence.
    private const int MaxPointsPerSensor = 64;
    private static readonly JsonEncodedText TickKey = JsonEncodedText.Encode("t");
    private static readonly JsonEncodedText DayKey = JsonEncodedText.Encode("d");
    private static readonly JsonEncodedText MinuteKey = JsonEncodedText.Encode("m");
    private static readonly JsonEncodedText ValueKey = JsonEncodedText.Encode("v");

    public override IReadOnlyDictionary<string, List<SensorHistoryPoint>> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return new Dictionary<string, List<SensorHistoryPoint>>(StringComparer.OrdinalIgnoreCase);
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException($"Expected StartObject for sensorHistory, got {reader.TokenType}.");
        }

        var result = new Dictionary<string, List<SensorHistoryPoint>>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return result;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException($"Expected PropertyName in sensorHistory, got {reader.TokenType}.");
            }

            string sensorId = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                throw new JsonException("Unexpected end of JSON while reading sensorHistory value.");
            }

            List<SensorHistoryPoint> points = reader.TokenType switch
            {
                JsonTokenType.Null => new List<SensorHistoryPoint>(),
                JsonTokenType.StartArray => ReadLegacyObjectArray(ref reader),
                JsonTokenType.StartObject => ReadCompactParallelArrays(ref reader),
                _ => throw new JsonException($"Expected StartArray or StartObject for sensorHistory['{sensorId}'], got {reader.TokenType}.")
            };

            if (!string.IsNullOrEmpty(sensorId))
            {
                result[sensorId] = points;
            }
        }

        throw new JsonException("Unexpected end of JSON in sensorHistory.");
    }

    public override void Write(
        Utf8JsonWriter writer,
        IReadOnlyDictionary<string, List<SensorHistoryPoint>> value,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var kv in value)
        {
            writer.WritePropertyName(kv.Key);
            writer.WriteStartObject();

            var list = kv.Value;
            int count = list?.Count ?? 0;

            writer.WritePropertyName(TickKey);
            writer.WriteStartArray();
            for (int i = 0; i < count; i++)
            {
                writer.WriteNumberValue(list![i].Tick);
            }
            writer.WriteEndArray();

            writer.WritePropertyName(DayKey);
            writer.WriteStartArray();
            for (int i = 0; i < count; i++)
            {
                writer.WriteNumberValue(list![i].DayNumber);
            }
            writer.WriteEndArray();

            writer.WritePropertyName(MinuteKey);
            writer.WriteStartArray();
            for (int i = 0; i < count; i++)
            {
                writer.WriteNumberValue(list![i].MinuteOfDay);
            }
            writer.WriteEndArray();

            writer.WritePropertyName(ValueKey);
            writer.WriteStartArray();
            for (int i = 0; i < count; i++)
            {
                float v = list![i].Value;
                if (float.IsFinite(v))
                {
                    writer.WriteNumberValue(v);
                }
                else
                {
                    writer.WriteNullValue();
                }
            }
            writer.WriteEndArray();

            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }

    private static List<SensorHistoryPoint> ReadLegacyObjectArray(ref Utf8JsonReader reader)
    {
        var points = new List<SensorHistoryPoint>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                return TrimTrailing(points);
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException($"Expected StartObject in legacy sensorHistory array, got {reader.TokenType}.");
            }

            long tick = 0;
            int day = 1;
            int minute = 0;
            float val = 0f;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw new JsonException($"Expected PropertyName in legacy sensorHistory point, got {reader.TokenType}.");
                }

                string prop = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    throw new JsonException("Unexpected end of JSON in legacy sensorHistory point.");
                }

                if (string.Equals(prop, "tick", StringComparison.OrdinalIgnoreCase))
                {
                    tick = ReadInt64Value(ref reader);
                }
                else if (string.Equals(prop, "dayNumber", StringComparison.OrdinalIgnoreCase))
                {
                    day = Math.Max(1, ReadInt32Value(ref reader));
                }
                else if (string.Equals(prop, "minuteOfDay", StringComparison.OrdinalIgnoreCase))
                {
                    minute = Math.Clamp(ReadInt32Value(ref reader), 0, 1439);
                }
                else if (string.Equals(prop, "value", StringComparison.OrdinalIgnoreCase))
                {
                    val = ReadNullableFloatValue(ref reader);
                }
                else
                {
                    reader.Skip();
                }
            }

            points.Add(new SensorHistoryPoint(tick, day, minute, val));
        }

        throw new JsonException("Unexpected end of JSON in legacy sensorHistory array.");
    }

    private static List<SensorHistoryPoint> ReadCompactParallelArrays(ref Utf8JsonReader reader)
    {
        List<long>? ticks = null;
        List<int>? days = null;
        List<int>? mins = null;
        List<float>? vals = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                if (ticks is null || days is null || mins is null || vals is null)
                {
                    return new List<SensorHistoryPoint>();
                }

                int count = Math.Min(Math.Min(ticks.Count, days.Count), Math.Min(mins.Count, vals.Count));
                int start = Math.Max(0, count - MaxPointsPerSensor);
                var result = new List<SensorHistoryPoint>(count - start);
                for (int i = start; i < count; i++)
                {
                    result.Add(new SensorHistoryPoint(
                        ticks[i],
                        Math.Max(1, days[i]),
                        Math.Clamp(mins[i], 0, 1439),
                        float.IsFinite(vals[i]) ? vals[i] : float.NaN));
                }
                return result;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException($"Expected PropertyName in compact sensorHistory object, got {reader.TokenType}.");
            }

            string prop = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                throw new JsonException("Unexpected end of JSON in compact sensorHistory object.");
            }

            if (prop == "t")
            {
                ticks = ReadInt64Array(ref reader);
            }
            else if (prop == "d")
            {
                days = ReadInt32Array(ref reader);
            }
            else if (prop == "m")
            {
                mins = ReadInt32Array(ref reader);
            }
            else if (prop == "v")
            {
                vals = ReadFloatArray(ref reader);
            }
            else
            {
                // Ignore unknown forward-compatibility keys (e.g., future BL-094 per-sensor sampling interval "i").
                reader.Skip();
            }
        }

        throw new JsonException("Unexpected end of JSON in compact sensorHistory object.");
    }

    private static List<long> ReadInt64Array(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null) return new List<long>();
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException($"Expected StartArray for compact sensorHistory 't', got {reader.TokenType}.");
        }
        var list = new List<long>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray) return list;
            list.Add(ReadInt64Value(ref reader));
        }
        throw new JsonException("Unexpected end of JSON in compact sensorHistory 't' array.");
    }

    private static List<int> ReadInt32Array(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null) return new List<int>();
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException($"Expected StartArray for compact sensorHistory int array, got {reader.TokenType}.");
        }
        var list = new List<int>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray) return list;
            list.Add(ReadInt32Value(ref reader));
        }
        throw new JsonException("Unexpected end of JSON in compact sensorHistory int array.");
    }

    private static List<float> ReadFloatArray(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null) return new List<float>();
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException($"Expected StartArray for compact sensorHistory 'v', got {reader.TokenType}.");
        }
        var list = new List<float>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray) return list;
            list.Add(ReadNullableFloatValue(ref reader));
        }
        throw new JsonException("Unexpected end of JSON in compact sensorHistory 'v' array.");
    }

    private static long ReadInt64Value(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out long v)
            ? v
            : throw new JsonException($"Expected Int64 number in sensorHistory, got {reader.TokenType}.");

    private static int ReadInt32Value(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int v)
            ? v
            : throw new JsonException($"Expected Int32 number in sensorHistory, got {reader.TokenType}.");

    private static float ReadNullableFloatValue(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return float.NaN;
        }
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetSingle(out float v))
        {
            return float.IsFinite(v) ? v : float.NaN;
        }
        throw new JsonException($"Expected Single number or null in sensorHistory, got {reader.TokenType}.");
    }

    private static List<SensorHistoryPoint> TrimTrailing(List<SensorHistoryPoint> points)
    {
        if (points.Count <= MaxPointsPerSensor)
        {
            return points;
        }
        return points.GetRange(points.Count - MaxPointsPerSensor, MaxPointsPerSensor);
    }
}
