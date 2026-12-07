using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Alarms;

/// <summary>
/// The audit <c>changes</c> of alarm transitions (entity <c>Keel.Alarm</c>, object id = alarm id), in the format of the audit log:
/// <c>[{"m":"state","o":"active","n":"acknowledged"},{"m":"comment","n":"…"}]</c>; a raise is a create with the rule, scope and value.
/// </summary>
public static class AlarmAudit
{
    public static string Raised(string ruleId, string scopeEntityId, Guid scopeId, AlarmSeverity severity, double? value) => Write(w =>
    {
        Member(w, "rule", null, ruleId);
        Member(w, "scopeEntity", null, scopeEntityId);
        Member(w, "scope", null, scopeId.ToString("D"));
        Member(w, "severity", null, AlarmNames.Severity(severity));
        Member(w, "state", null, AlarmNames.State(AlarmState.Active));
        if (value is { } v && double.IsFinite(v))
        {
            w.WriteStartObject();
            w.WriteString("m", "value");
            w.WriteNumber("n", v);
            w.WriteEndObject();
        }
    });

    public static string State(AlarmState before, AlarmState after, string? comment = null) => Write(w =>
    {
        if (before != after) Member(w, "state", AlarmNames.State(before), AlarmNames.State(after));
        if (comment is not null) Member(w, "comment", null, comment);
    });

    public static string Shelved(DateTimeOffset? before, DateTimeOffset? after, string? comment) => Write(w =>
    {
        Member(w, "shelvedUntil", Iso(before), Iso(after));
        if (comment is not null) Member(w, "comment", null, comment);
    });

    public static string Comment(string comment) => Write(w => Member(w, "comment", null, comment));

    private static string? Iso(DateTimeOffset? t) => t?.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private static void Member(Utf8JsonWriter w, string name, string? before, string? after)
    {
        w.WriteStartObject();
        w.WriteString("m", name);
        if (before is not null) w.WriteString("o", before);
        if (after is null) w.WriteNull("n"); else w.WriteString("n", after);
        w.WriteEndObject();
    }

    private static string Write(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            write(w);
            w.WriteEndArray();
        }
        var text = Encoding.UTF8.GetString(buffer.WrittenSpan);
        return text == "[]" ? "[{\"m\":\"state\"}]" : text;
    }
}
