using System.Text.Json;

namespace Keel.Runtime.Dashboards.Query;

/// <summary>Type of a frame field (wire <c>FrameField.type</c>).</summary>
public enum FrameFieldType : byte { Time, Number, String, Boolean, Id }

/// <summary>
/// One column of a <see cref="DataFrame"/> (wire <c>FrameField</c>). <see cref="Values"/> hold <c>double</c>, <c>long</c> (time: epoch ms),
/// <c>string</c>, <c>bool</c> or null.
/// </summary>
public sealed class FrameField(string name, FrameFieldType type)
{
    public string Name { get; } = name;
    public FrameFieldType Type { get; set; } = type;
    public string? Caption { get; init; }
    public string? Entity { get; init; }
    public string? Member { get; init; }
    public string? Series { get; init; }
    public string? Unit { get; init; }
    public List<object?> Values { get; } = [];
}

/// <summary>A column-oriented result (wire <c>DataFrame</c>): time series have the time field first.</summary>
public sealed class DataFrame
{
    public List<FrameField> Fields { get; } = [];
    /// <summary>Previous-period values for stat compare, by field name.</summary>
    public Dictionary<string, double?>? Previous { get; set; }
    public string? Live { get; set; }
    /// <summary>The source answered a limited part (row limit, top keys, alarm page).</summary>
    public bool Truncated { get; set; }

    public FrameField Add(FrameField field)
    {
        Fields.Add(field);
        return field;
    }

    public void Write(Utf8JsonWriter w)
    {
        ArgumentNullException.ThrowIfNull(w);
        w.WriteStartObject();
        w.WriteStartArray("fields");
        foreach (var f in Fields)
        {
            w.WriteStartObject();
            w.WriteString("name", f.Name);
            w.WriteString("type", f.Type switch
            {
                FrameFieldType.Time => "time",
                FrameFieldType.Number => "number",
                FrameFieldType.Boolean => "boolean",
                FrameFieldType.Id => "id",
                _ => "string",
            });
            if (f.Caption is { } caption) w.WriteString("caption", caption);
            if (f.Entity is { } entity) w.WriteString("entity", entity);
            if (f.Member is { } member) w.WriteString("member", member);
            if (f.Series is { } series) w.WriteString("series", series);
            if (f.Unit is { } unit) w.WriteString("unit", unit);
            w.WriteStartArray("values");
            foreach (var v in f.Values) WriteValue(w, v);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (Previous is { } previous)
        {
            w.WriteStartObject("previous");
            foreach (var (name, value) in previous)
            {
                if (value is { } v && double.IsFinite(v)) w.WriteNumber(name, v);
                else w.WriteNull(name);
            }
            w.WriteEndObject();
        }
        if (Live is { } live) w.WriteString("live", live);
        w.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null: w.WriteNullValue(); break;
            case double d when double.IsFinite(d): w.WriteNumberValue(d); break;
            case double: w.WriteNullValue(); break;
            case long l: w.WriteNumberValue(l); break;
            case int i: w.WriteNumberValue(i); break;
            case decimal m: w.WriteNumberValue(m); break;
            case bool b: w.WriteBooleanValue(b); break;
            case string s: w.WriteStringValue(s); break;
            default: w.WriteNullValue(); break;
        }
    }
}

/// <summary>The outcome of one widget query (wire <c>QueryResult</c>).</summary>
public sealed record DashboardQueryResult(string Widget, string Ref, string Status, DataFrame? Frame = null, string? Code = null,
    string? Message = null)
{
    public const string Ok = "ok", Forbidden = "forbidden", Error = "error";

    public static DashboardQueryResult Success(string widget, string reference, DataFrame frame) => new(widget, reference, Ok, frame);

    public static DashboardQueryResult Deny(string widget, string reference) => new(widget, reference, Forbidden);

    public static DashboardQueryResult Fail(string widget, string reference, string code, string message) =>
        new(widget, reference, Error, null, code, message);

    public void Write(Utf8JsonWriter w)
    {
        ArgumentNullException.ThrowIfNull(w);
        w.WriteStartObject();
        w.WriteString("widget", Widget);
        w.WriteString("ref", Ref);
        w.WriteString("status", Status);
        if (Status == Ok && Frame is not null)
        {
            w.WritePropertyName("frame");
            Frame.Write(w);
            if (Frame.Truncated) w.WriteBoolean("truncated", true);
        }
        else if (Status == Error)
        {
            w.WriteString("code", Code ?? "error");
            w.WriteString("message", Message ?? "");
        }
        w.WriteEndObject();
    }
}
