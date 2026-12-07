using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Keel.AspNetCore.Import;

/// <summary>Row status characters of an import report (one per data row, file order).</summary>
internal static class RowStatus
{
    public const char New = 'n';
    public const char Update = 'u';
    public const char Unchanged = 'c';
    public const char Error = 'e';
    public const char Skipped = 's';
    public const char Failed = 'f';

    public static string Name(char c) => c switch
    {
        New => "new",
        Update => "update",
        Unchanged => "unchanged",
        Error => "error",
        Skipped => "skipped",
        Failed => "failed",
        _ => "unknown",
    };

    public static char? Parse(string? name) => name switch
    {
        "new" => New,
        "update" => Update,
        "unchanged" => Unchanged,
        "error" => Error,
        "skipped" => Skipped,
        "failed" => Failed,
        _ => null,
    };

    /// <summary>Rows that go into the errors file.</summary>
    public static bool IsProblem(char c) => c is Error or Skipped or Failed;
}

/// <summary>Messages of one row: column index (<c>""</c> = row-level) → translated messages, and the parallel message codes.</summary>
internal sealed class RowMessages
{
    public SortedDictionary<string, List<string>> Messages { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, List<string>> Codes { get; } = new(StringComparer.Ordinal);

    public void Add(string column, string message, string? code)
    {
        if (!Messages.TryGetValue(column, out var list)) Messages[column] = list = [];
        if (list.Count >= 20 || list.Contains(message)) return;
        list.Add(message);
        if (!Codes.TryGetValue(column, out var codes)) Codes[column] = codes = [];
        codes.Add(code ?? "");
    }

    public static string Column(int? index) => index is { } i ? i.ToString(CultureInfo.InvariantCulture) : "";
}

/// <summary>A non-blocking finding: a code, its column (null = file-level), how many rows and the translated message.</summary>
internal sealed record ImportWarning(string Code, int? Column, int Rows, string Message);

/// <summary>A mapped column of the report (for the rows endpoint).</summary>
internal sealed record ReportColumn(int Index, string Member);

/// <summary>
/// The report of a preview or commit (stored in <c>keel.import.report</c>): one status character per data row, messages per row and
/// column (translated once, in <see cref="Locale"/>), the <c>$version</c> of every update target at preview (commit expects it), warnings
/// and the mapped columns. Row values are never stored, except a user's own cell texts inside messages (never for Sensitive members).
/// </summary>
internal sealed class ImportReport
{
    public string Locale { get; set; } = "en";
    public char[] Status { get; set; } = [];
    public SortedDictionary<int, RowMessages> Errors { get; } = [];
    public Dictionary<string, long> Versions { get; } = new(StringComparer.Ordinal);
    public List<ImportWarning> Warnings { get; } = [];
    public List<ReportColumn> Columns { get; } = [];
    /// <summary>The canonical mapping of the preview (request shape; the commit rebuilds its plan from it).</summary>
    public string? Mapping { get; set; }

    public RowMessages For(int row)
    {
        if (!Errors.TryGetValue(row, out var m)) Errors[row] = m = new RowMessages();
        return m;
    }

    public int Count(char status)
    {
        var n = 0;
        foreach (var c in Status) if (c == status) n++;
        return n;
    }

    public void WriteSummary(Utf8JsonWriter w)
    {
        w.WriteStartObject("summary");
        w.WriteNumber("total", Status.Length);
        foreach (var c in new[] { RowStatus.New, RowStatus.Update, RowStatus.Unchanged, RowStatus.Error, RowStatus.Skipped, RowStatus.Failed })
            w.WriteNumber(RowStatus.Name(c), Count(c));
        w.WriteEndObject();
    }

    public void WriteWarnings(Utf8JsonWriter w)
    {
        w.WriteStartArray("warnings");
        foreach (var x in Warnings)
        {
            w.WriteStartObject();
            w.WriteString("code", x.Code);
            if (x.Column is { } c) w.WriteNumber("column", c);
            w.WriteNumber("rows", x.Rows);
            w.WriteString("message", x.Message);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            WriteSummary(w);
            w.WriteString("status", new string(Status));
            WriteMap(w, "errors", m => m.Messages);
            WriteMap(w, "codes", m => m.Codes);
            w.WriteStartObject("versions");
            foreach (var (k, v) in Versions) w.WriteString(k, v.ToString(CultureInfo.InvariantCulture));
            w.WriteEndObject();
            WriteWarnings(w);
            w.WriteStartArray("columns");
            foreach (var c in Columns)
            {
                w.WriteStartObject();
                w.WriteNumber("index", c.Index);
                w.WriteString("member", c.Member);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteString("locale", Locale);
            if (Mapping is not null)
            {
                w.WritePropertyName("mapping");
                w.WriteRawValue(Mapping);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private void WriteMap(Utf8JsonWriter w, string name, Func<RowMessages, SortedDictionary<string, List<string>>> select)
    {
        w.WriteStartObject(name);
        foreach (var (row, messages) in Errors)
        {
            w.WriteStartObject(row.ToString(CultureInfo.InvariantCulture));
            foreach (var (column, list) in select(messages))
            {
                w.WriteStartArray(column);
                foreach (var s in list) w.WriteStringValue(s);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    /// <summary>Reads a stored report (<see cref="JsonDocument"/>: no serializer, AOT-safe).</summary>
    public static ImportReport Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var r = new ImportReport
        {
            Locale = root.TryGetProperty("locale", out var l) ? l.GetString() ?? "en" : "en",
            Status = root.TryGetProperty("status", out var s) ? (s.GetString() ?? "").ToCharArray() : [],
            Mapping = root.TryGetProperty("mapping", out var mapping) ? mapping.GetRawText() : null,
        };
        if (root.TryGetProperty("errors", out var errors)) ReadMap(r, errors, codes: false);
        if (root.TryGetProperty("codes", out var codes)) ReadMap(r, codes, codes: true);
        if (root.TryGetProperty("versions", out var versions))
            foreach (var p in versions.EnumerateObject())
                if (long.TryParse(p.Value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var v)) r.Versions[p.Name] = v;
        if (root.TryGetProperty("warnings", out var warnings))
            foreach (var x in warnings.EnumerateArray())
                r.Warnings.Add(new ImportWarning(x.GetProperty("code").GetString() ?? "", x.TryGetProperty("column", out var c) ? c.GetInt32() : null,
                    x.GetProperty("rows").GetInt32(), x.GetProperty("message").GetString() ?? ""));
        if (root.TryGetProperty("columns", out var columns))
            foreach (var x in columns.EnumerateArray())
                r.Columns.Add(new ReportColumn(x.GetProperty("index").GetInt32(), x.GetProperty("member").GetString() ?? ""));
        return r;
    }

    private static void ReadMap(ImportReport r, JsonElement map, bool codes)
    {
        foreach (var row in map.EnumerateObject())
        {
            if (!int.TryParse(row.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) continue;
            var target = r.For(number);
            var dict = codes ? target.Codes : target.Messages;
            foreach (var column in row.Value.EnumerateObject())
                dict[column.Name] = [.. column.Value.EnumerateArray().Select(e => e.GetString() ?? "")];
        }
    }
}

/// <summary>Counts of a commit (<c>keel.import.result</c>): <c>{"status","mode","created","updated","unchanged","failed","skipped","committed"}</c>.</summary>
internal sealed record ImportResult(string Status, string Mode, int Created, int Updated, int Unchanged, int Failed, int Skipped, int Committed)
{
    public void Write(Utf8JsonWriter w)
    {
        w.WriteString("status", Status);
        w.WriteString("mode", Mode);
        w.WriteNumber("created", Created);
        w.WriteNumber("updated", Updated);
        w.WriteNumber("unchanged", Unchanged);
        w.WriteNumber("failed", Failed);
        w.WriteNumber("skipped", Skipped);
        w.WriteNumber("committed", Committed);
    }

    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            Write(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
