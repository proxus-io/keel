using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Alarms;

/// <summary>One alarm transition for the real-time stream (never values or texts: clients refetch through the secured API).</summary>
public sealed record AlarmChange(Guid TenantId, Guid AlarmId, string RuleId, AlarmEventKind Kind, AlarmSeverity Severity, Guid ActorId);

/// <summary>
/// The internal NOTIFY payload of alarm transitions (never sent to clients), on the live channel next to <c>LiveCodec</c> batches:
/// <c>{"alarm":1,"t":"&lt;tenant&gt;","a":"&lt;actor&gt;","c":[{"i":"&lt;alarm&gt;","r":"&lt;rule&gt;","k":0,"s":2},…]}</c>. Payloads stay below
/// PostgreSQL's 8000-byte NOTIFY limit (split into chunks). <see cref="Decode"/> is strict: anything malformed is null.
/// </summary>
public static class AlarmLiveCodec
{
    public const int MaxBytes = 7900;
    private const string Marker = "{\"alarm\":1,";

    /// <summary>Is <paramref name="payload"/> an alarm payload (cheap prefix test before <see cref="Decode"/>)?</summary>
    public static bool IsAlarmPayload(string payload) => payload.StartsWith(Marker, StringComparison.Ordinal);

    /// <summary>The payloads of <paramref name="changes"/> (one tenant and actor per payload).</summary>
    public static List<string> Encode(IReadOnlyList<AlarmChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var payloads = new List<string>();
        foreach (var group in changes.GroupBy(c => (c.TenantId, c.ActorId)))
        {
            var chunk = new List<AlarmChange>();
            foreach (var c in group)
            {
                chunk.Add(c);
                if (Write(group.Key.TenantId, group.Key.ActorId, chunk).Length <= MaxBytes) continue;
                chunk.RemoveAt(chunk.Count - 1);
                if (chunk.Count > 0) payloads.Add(Encoding.UTF8.GetString(Write(group.Key.TenantId, group.Key.ActorId, chunk)));
                chunk = [c];
            }
            if (chunk.Count > 0) payloads.Add(Encoding.UTF8.GetString(Write(group.Key.TenantId, group.Key.ActorId, chunk)));
        }
        return payloads;
    }

    private static byte[] Write(Guid tenant, Guid actor, List<AlarmChange> changes)
    {
        var buffer = new ArrayBufferWriter<byte>(128 + changes.Count * 96);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("alarm", 1);
            w.WriteString("t", tenant);
            w.WriteString("a", actor);
            w.WriteStartArray("c");
            foreach (var c in changes)
            {
                w.WriteStartObject();
                w.WriteString("i", c.AlarmId);
                w.WriteString("r", c.RuleId);
                w.WriteNumber("k", (int)c.Kind);
                w.WriteNumber("s", (int)c.Severity);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    public static List<AlarmChange>? Decode(string payload)
    {
        if (payload is null || !IsAlarmPayload(payload) || payload.Length > MaxBytes * 2) return null;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(payload), new JsonReaderOptions { MaxDepth = 4 });
            Guid? tenant = null, actor = null;
            var raw = new List<(Guid Id, string Rule, int Kind, int Severity)>();
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                reader.Read();
                switch (name)
                {
                    case "alarm": if (reader.GetInt32() != 1) return null; break;
                    case "t": tenant = reader.GetGuid(); break;
                    case "a": actor = reader.GetGuid(); break;
                    case "c":
                        if (reader.TokenType != JsonTokenType.StartArray) return null;
                        while (reader.Read() && reader.TokenType == JsonTokenType.StartObject)
                        {
                            Guid? id = null;
                            string? rule = null;
                            int kind = -1, severity = -1;
                            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                            {
                                var p = reader.GetString();
                                reader.Read();
                                switch (p)
                                {
                                    case "i": id = reader.GetGuid(); break;
                                    case "r": rule = reader.GetString(); break;
                                    case "k": kind = reader.GetInt32(); break;
                                    case "s": severity = reader.GetInt32(); break;
                                    default: return null;
                                }
                            }
                            if (id is null || rule is not { Length: > 0 and <= 512 } || kind is < 0 or > 7 || severity is < 0 or > 2) return null;
                            raw.Add((id.Value, rule, kind, severity));
                        }
                        break;
                    default: return null;
                }
            }
            if (tenant is not { } t || actor is not { } a) return null;
            return [.. raw.Select(r => new AlarmChange(t, r.Id, r.Rule, (AlarmEventKind)r.Kind, (AlarmSeverity)r.Severity, a))];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
