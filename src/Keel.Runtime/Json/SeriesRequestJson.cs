using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Telemetry;

namespace Keel.Runtime.Json;

/// <summary>
/// Handwritten reader/writer for <see cref="SeriesRequest"/> (camelCase):
/// <c>{"from":"..","to":"..","bucket":"auto"|"1h","points":300,"series":[{"field":"Temperature","fn":"avg"}],"splitBy":"MachineId",
/// "top":8,"filter":{..},"timeZone":"Europe/Istanbul"}</c>. Unknown or duplicate properties are rejected; criteria and string limits of
/// <see cref="JsonLimits"/> apply; numbers outside their ranges are 400s.
/// </summary>
public static class SeriesRequestJson
{
    public static SeriesRequest Parse(string json) => Parse(Encoding.UTF8.GetBytes(json));

    public static SeriesRequest Parse(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, JsonLimits.ReaderOptions);
        const string root = "$";
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, root, "a series object");
        DateTimeOffset? from = null, to = null;
        string? bucket = null, splitBy = null, timeZone = null, zoneMode = null;
        DayOfWeek? weekStart = null;
        int points = SeriesRequest.DefaultPoints, top = SeriesRequest.DefaultTop;
        List<SeriesSpec> series = [];
        Keel.Criteria.CriteriaNode? filter = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, root);
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, root);
            var path = "$." + name;
            if (!seen.Add(name)) throw new CriteriaFormatException($"Duplicate property '{Short(name)}'.", root);
            JsonReading.Next(ref reader, path);
            var isNull = reader.TokenType == JsonTokenType.Null;
            switch (name)
            {
                case "from": from = isNull ? null : ReadDateTime(ref reader, path); break;
                case "to": to = isNull ? null : ReadDateTime(ref reader, path); break;
                case "bucket": bucket = isNull ? null : JsonReading.ReadString(ref reader, path); break;
                case "points": points = ReadInt(ref reader, path, SeriesRequest.MinPoints, SeriesRequest.MaxBuckets); break;
                case "top": top = ReadInt(ref reader, path, 1, SeriesRequest.MaxTop); break;
                case "splitBy": splitBy = isNull ? null : JsonReading.ReadString(ref reader, path); break;
                case "timeZone": timeZone = isNull ? null : JsonReading.ReadString(ref reader, path); break;
                case "weekStart":
                    weekStart = isNull ? null : JsonReading.ReadString(ref reader, path) switch
                    {
                        Time.WeekStarts.Monday => DayOfWeek.Monday,
                        Time.WeekStarts.Sunday => DayOfWeek.Sunday,
                        Time.WeekStarts.Saturday => DayOfWeek.Saturday,
                        _ => throw new CriteriaFormatException("Expected 'mon', 'sun' or 'sat'.", path),
                    };
                    break;
                case "zoneMode":
                    zoneMode = isNull ? null : JsonReading.ReadString(ref reader, path);
                    if (zoneMode is not (null or SeriesZoneModes.Business or SeriesZoneModes.Viewer or SeriesZoneModes.Tenant or SeriesZoneModes.Utc))
                        throw new CriteriaFormatException("'zoneMode' must be business, viewer, tenant or utc.", path);
                    break;
                case "filter": filter = isNull ? null : CriteriaJson.Read(ref reader, path); break;
                case "series": series = ReadSeries(ref reader, path); break;
                default: throw new CriteriaFormatException($"Unknown property '{Short(name)}'.", root);
            }
        }
        JsonReading.End(ref reader);
        return new SeriesRequest
        {
            From = from, To = to, Bucket = bucket, Points = points, Series = series, SplitBy = splitBy, Top = top, Filter = filter,
            TimeZone = timeZone, WeekStart = weekStart, ZoneMode = zoneMode,
        };
    }

    private static string Short(string name) => name.Length > 64 ? name[..64] : name;

    private static int ReadInt(ref Utf8JsonReader reader, string path, int min, int max)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var value) || value < min || value > max)
            throw new CriteriaFormatException($"Expected an integer between {min} and {max}.", path);
        return value;
    }

    private static DateTimeOffset ReadDateTime(ref Utf8JsonReader reader, string path)
    {
        var text = JsonReading.ReadString(ref reader, path);
        return OperandConverter.TryParseDateTime(text, out var value) ? value : throw new CriteriaFormatException("Expected an ISO-8601 date-time.", path);
    }

    private static List<SeriesSpec> ReadSeries(ref Utf8JsonReader reader, string path)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array");
        var list = new List<SeriesSpec>();
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return list;
            if (list.Count == SeriesRequest.MaxSeries) throw new CriteriaFormatException($"Array exceeds {SeriesRequest.MaxSeries} items.", path);
            var item = $"{path}[{list.Count}]";
            JsonReading.Expect(ref reader, JsonTokenType.StartObject, item, "an object");
            string? field = null;
            TrendAggregate? fn = null;
            while (true)
            {
                JsonReading.Next(ref reader, item);
                if (reader.TokenType == JsonTokenType.EndObject) break;
                var name = JsonReading.ReadPropertyName(ref reader, item);
                JsonReading.Next(ref reader, item + "." + name);
                switch (name)
                {
                    case "field" when field is null: field = JsonReading.ReadString(ref reader, item + ".field"); break;
                    case "fn" when fn is null: fn = ParseFunction(JsonReading.ReadString(ref reader, item + ".fn"), item + ".fn"); break;
                    case "field" or "fn": throw new CriteriaFormatException($"Duplicate property '{name}'.", item);
                    default: throw new CriteriaFormatException($"Unknown property '{Short(name)}'.", item);
                }
            }
            list.Add(new SeriesSpec(field ?? throw new CriteriaFormatException("Missing 'field'.", item),
                fn ?? throw new CriteriaFormatException("Missing 'fn'.", item)));
        }
    }

    public static TrendAggregate ParseFunction(string text, string path) => text switch
    {
        "avg" => TrendAggregate.Avg,
        "min" => TrendAggregate.Min,
        "max" => TrendAggregate.Max,
        "sum" => TrendAggregate.Sum,
        "count" => TrendAggregate.Count,
        "last" => TrendAggregate.Last,
        _ => throw new CriteriaFormatException("Unknown aggregate function (avg, min, max, sum, count, last).", path),
    };

    public static string ToJson(SeriesRequest request)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            if (request.From is { } from) w.WriteString("from", from.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            if (request.To is { } to) w.WriteString("to", to.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            if (request.Bucket is { } bucket) w.WriteString("bucket", bucket);
            w.WriteNumber("points", request.Points);
            w.WriteStartArray("series");
            foreach (var s in request.Series)
            {
                w.WriteStartObject();
                w.WriteString("field", s.Field);
                w.WriteString("fn", SeriesBuckets.FunctionName(s.Function));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (request.SplitBy is { } split) w.WriteString("splitBy", split);
            w.WriteNumber("top", request.Top);
            if (request.Filter is { } filter)
            {
                w.WritePropertyName("filter");
                CriteriaJson.Write(w, filter);
            }
            if (request.TimeZone is { } tz) w.WriteString("timeZone", tz);
            if (request.ZoneMode is { } mode) w.WriteString("zoneMode", mode);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
