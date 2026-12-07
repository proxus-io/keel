using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keel.Runtime.Json;

namespace Keel.Runtime.Import;

/// <summary>One mapped file column: the member it writes (null = not imported) and, for references, the match mode.</summary>
public sealed record ImportColumnMapping(int Index, string? Member, string? Match);

/// <summary>
/// The mapping and value options of a preview (strict, hand-written JSON; unknown keys and wrong types are 400):
/// <c>{"columns":[{"index":0,"member":"Code"},{"index":2,"member":"CategoryId","match":"display"},{"index":3,"member":null}],
/// "options":{"numberFormat":"comma|dot","dateFormat":"dmy|mdy|ymd","timeZone":"Europe/Istanbul","emptyCells":"keep|clear","trim":true}}</c>.
/// Server-side validation against the model and the caller's permissions happens in the import plan.
/// </summary>
public sealed record ImportMappingRequest
{
    public const int MaxColumns = 16_384;
    public IReadOnlyList<ImportColumnMapping> Columns { get; init; } = [];
    public string? NumberFormat { get; init; }
    public string? DateFormat { get; init; }
    public string? TimeZone { get; init; }
    public string? EmptyCells { get; init; }
    public bool Trim { get; init; } = true;

    public static ImportMappingRequest Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 8 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        var columns = new List<ImportColumnMapping>();
        var result = new ImportMappingRequest();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = Property(ref reader, "$", seen);
            JsonReading.Next(ref reader, "$." + name);
            switch (name)
            {
                case "columns":
                    JsonReading.Expect(ref reader, JsonTokenType.StartArray, "$.columns", "an array");
                    while (true)
                    {
                        JsonReading.Next(ref reader, "$.columns");
                        if (reader.TokenType == JsonTokenType.EndArray) break;
                        if (columns.Count >= MaxColumns) throw new CriteriaFormatException("Too many columns.", "$.columns");
                        columns.Add(Column(ref reader, $"$.columns[{columns.Count}]"));
                    }
                    break;
                case "options":
                    result = Options(ref reader, result);
                    break;
                default:
                    throw new CriteriaFormatException($"Unknown property '{Clip(name)}'.", "$");
            }
        }
        JsonReading.End(ref reader);
        return result with { Columns = columns };
    }

    private static ImportColumnMapping Column(ref Utf8JsonReader reader, string path)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "an object");
        int? index = null;
        string? member = null, match = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = Property(ref reader, path, seen);
            JsonReading.Next(ref reader, path + "." + name);
            switch (name)
            {
                case "index":
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var i) || i < 0)
                        throw new CriteriaFormatException("Expected a column index.", path + ".index");
                    index = i;
                    break;
                case "member": member = NullableString(ref reader, path + ".member"); break;
                case "match": match = NullableString(ref reader, path + ".match"); break;
                default: throw new CriteriaFormatException($"Unknown property '{Clip(name)}'.", path);
            }
        }
        return new ImportColumnMapping(index ?? throw new CriteriaFormatException("'index' is required.", path), member, match);
    }

    private static ImportMappingRequest Options(ref Utf8JsonReader reader, ImportMappingRequest result)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$.options", "an object");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, "$.options");
            if (reader.TokenType == JsonTokenType.EndObject) return result;
            var name = Property(ref reader, "$.options", seen);
            var path = "$.options." + name;
            JsonReading.Next(ref reader, path);
            result = name switch
            {
                "numberFormat" => result with { NumberFormat = NullableString(ref reader, path) },
                "dateFormat" => result with { DateFormat = NullableString(ref reader, path) },
                "timeZone" => result with { TimeZone = NullableString(ref reader, path) },
                "emptyCells" => result with { EmptyCells = NullableString(ref reader, path) },
                "trim" => result with { Trim = reader.TokenType switch
                {
                    JsonTokenType.True => true,
                    JsonTokenType.False => false,
                    _ => throw new CriteriaFormatException("Expected a boolean.", path),
                } },
                _ => throw new CriteriaFormatException($"Unknown property '{Clip(name)}'.", "$.options"),
            };
        }
    }

    /// <summary>Canonical invariant JSON in the request shape (mapped columns by index; resolved option values): part of the preview hash,
    /// and stored with the preview so the commit rebuilds the same plan (<see cref="Parse"/> round-trips it).</summary>
    public string Canonical(NumberFormat numbers, DateOrder dates, string timeZone, bool clearEmpty)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("columns");
            foreach (var c in Columns.Where(c => c.Member is not null).OrderBy(c => c.Index))
            {
                w.WriteStartObject();
                w.WriteNumber("index", c.Index);
                w.WriteString("member", c.Member);
                if (c.Match is not null) w.WriteString("match", c.Match);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartObject("options");
            w.WriteString("numberFormat", CellParser.Name(numbers));
            w.WriteString("dateFormat", CellParser.Name(dates));
            w.WriteString("timeZone", timeZone);
            w.WriteString("emptyCells", clearEmpty ? "clear" : "keep");
            w.WriteBoolean("trim", Trim);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>SHA-256 (hex) of file hash ‖ entity id ‖ parse settings ‖ canonical mapping: commit must present the previewed hash.</summary>
    public static string Hash(byte[] fileSha256, string entityId, string parse, string canonical)
    {
        var bytes = new List<byte>(fileSha256);
        foreach (var part in new[] { entityId, parse, canonical })
        {
            bytes.Add(0);
            bytes.AddRange(Encoding.UTF8.GetBytes(part));
        }
        return Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray()));
    }

    internal static string Property(ref Utf8JsonReader reader, string path, HashSet<string> seen)
    {
        JsonReading.Expect(ref reader, JsonTokenType.PropertyName, path, "a property");
        var name = JsonReading.ReadPropertyName(ref reader, path);
        if (!seen.Add(name)) throw new CriteriaFormatException($"Duplicate property '{Clip(name)}'.", path);
        return name;
    }

    internal static string? NullableString(ref Utf8JsonReader reader, string path) =>
        reader.TokenType == JsonTokenType.Null ? null : JsonReading.ReadString(ref reader, path);

    internal static string Clip(string s) => s.Length > 64 ? s[..64] : s;
}

/// <summary>Parse settings of an import file (<c>POST /imports/{id}/inspect</c>, stored with the job): <c>{"sheet","headerRow","delimiter","encoding"}</c>.</summary>
public sealed record ImportParseSettings(int Sheet = 0, int HeaderRow = 1, string? Delimiter = null, string? Encoding = null)
{
    public static ImportParseSettings Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        var result = new ImportParseSettings();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = ImportMappingRequest.Property(ref reader, "$", seen);
            JsonReading.Next(ref reader, "$." + name);
            result = name switch
            {
                "sheet" => result with { Sheet = Int(ref reader, "$.sheet", 0, 49) },
                "headerRow" => result with { HeaderRow = Int(ref reader, "$.headerRow", 1, 1000) },
                "delimiter" => result with { Delimiter = ImportMappingRequest.NullableString(ref reader, "$.delimiter") },
                "encoding" => result with { Encoding = ImportMappingRequest.NullableString(ref reader, "$.encoding") },
                _ => throw new CriteriaFormatException($"Unknown property '{ImportMappingRequest.Clip(name)}'.", "$"),
            };
        }
        JsonReading.End(ref reader);
        if (result.Delimiter is not null && ImportFormat.ParseDelimiter(result.Delimiter) is null)
            throw new CriteriaFormatException("'delimiter' must be comma, semicolon, tab or pipe.", "$.delimiter");
        if (result.Encoding is not null && ImportFormat.GetEncoding(result.Encoding) is null)
            throw new CriteriaFormatException("Unknown encoding.", "$.encoding");
        return result;
    }

    /// <summary>The stored JSON form (also part of the preview hash).</summary>
    public string ToJson()
    {
        var sb = new StringBuilder("{\"sheet\":").Append(Sheet.ToString(CultureInfo.InvariantCulture))
            .Append(",\"headerRow\":").Append(HeaderRow.ToString(CultureInfo.InvariantCulture));
        if (Delimiter is not null) sb.Append(",\"delimiter\":\"").Append(ImportFormat.DelimiterName(ImportFormat.ParseDelimiter(Delimiter) ?? ',')).Append('"');
        if (Encoding is not null) sb.Append(",\"encoding\":\"").Append(Encoding.ToLowerInvariant()).Append('"');
        return sb.Append('}').ToString();
    }

    private static int Int(ref Utf8JsonReader reader, string path, int min, int max)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var v) || v < min || v > max)
            throw new CriteriaFormatException($"Expected an integer between {min} and {max}.", path);
        return v;
    }
}

/// <summary>Commit body: <c>{"mode":"validOnly|allOrNothing","hash":"…","reason":"…"}</c>.</summary>
public sealed record ImportCommitRequest(bool AllOrNothing, string Hash, string? Reason)
{
    public static ImportCommitRequest Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        string? mode = null, hash = null, reason = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = ImportMappingRequest.Property(ref reader, "$", seen);
            JsonReading.Next(ref reader, "$." + name);
            switch (name)
            {
                case "mode": mode = ImportMappingRequest.NullableString(ref reader, "$.mode"); break;
                case "hash": hash = ImportMappingRequest.NullableString(ref reader, "$.hash"); break;
                case "reason": reason = ImportMappingRequest.NullableString(ref reader, "$.reason"); break;
                default: throw new CriteriaFormatException($"Unknown property '{ImportMappingRequest.Clip(name)}'.", "$");
            }
        }
        JsonReading.End(ref reader);
        if (mode is not ("validOnly" or "allOrNothing")) throw new CriteriaFormatException("'mode' must be 'validOnly' or 'allOrNothing'.", "$.mode");
        if (hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigitLower))
            throw new CriteriaFormatException("'hash' must be the preview hash.", "$.hash");
        if (reason is not null)
        {
            reason = new string([.. reason.Where(c => !char.IsControl(c))]).Trim();
            if (reason.Length > 500) throw new CriteriaFormatException("'reason' exceeds 500 characters.", "$.reason");
            if (reason.Length == 0) reason = null;
        }
        return new ImportCommitRequest(mode == "allOrNothing", hash, reason);
    }
}
