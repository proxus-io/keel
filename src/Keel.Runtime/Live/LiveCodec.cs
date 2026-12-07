using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Live;

/// <summary>
/// The internal NOTIFY payload of a <see cref="LiveBatch"/> (never sent to clients), written and read with
/// <see cref="Utf8JsonWriter"/> / <see cref="Utf8JsonReader"/> (no serializer, no reflection):
/// <c>{"v":1,"t":"&lt;tenant&gt;","a":"&lt;actor&gt;","g":[{"e":"Inventory.Product","o":"u","i":["…"],"r":[812345],"m":[3,5]},{"e":…,"o":"l","i":["…"],"c":"Tags"}]}</c>.
/// <see cref="Encode"/> splits a batch into payloads of at most <c>maxBytes</c> UTF-8 bytes (PostgreSQL's NOTIFY limit is 8000);
/// a group that does not fit alone is split by ids, and a single id that still does not fit becomes entity-wide.
/// <see cref="Decode"/> is strict: anything malformed is null.
/// </summary>
public static class LiveCodec
{
    public const int Version = 1;
    public const int DefaultMaxBytes = 7900;

    /// <summary>The payloads of <paramref name="batch"/>, each at most <paramref name="maxBytes"/> UTF-8 bytes.</summary>
    public static List<string> Encode(LiveBatch batch, int maxBytes = DefaultMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var groups = new List<byte[]>();
        foreach (var g in batch.Groups) Fit(g, groups, maxBytes - Envelope(batch, []).Length);
        var payloads = new List<string>();
        var current = new List<byte[]>();
        var size = Envelope(batch, []).Length;
        foreach (var g in groups)
        {
            var extra = g.Length + (current.Count > 0 ? 1 : 0);
            if (current.Count > 0 && size + extra > maxBytes)
            {
                payloads.Add(Encoding.UTF8.GetString(Envelope(batch, current)));
                current.Clear();
                size = Envelope(batch, []).Length;
                extra = g.Length;
            }
            current.Add(g);
            size += extra;
        }
        if (current.Count > 0) payloads.Add(Encoding.UTF8.GetString(Envelope(batch, current)));
        return payloads;
    }

    private static void Fit(LiveGroup g, List<byte[]> into, int budget)
    {
        var bytes = Group(g);
        if (bytes.Length <= budget) { into.Add(bytes); return; }
        if (g.Ids is not { Count: > 1 } ids)
        {
            into.Add(Group(g with { Ids = null, Versions = null }));
            return;
        }
        var half = ids.Count / 2;
        Fit(g with { Ids = [.. ids.Take(half)], Versions = g.Versions is { } v ? [.. v.Take(half)] : null }, into, budget);
        Fit(g with { Ids = [.. ids.Skip(half)], Versions = g.Versions is { } w ? [.. w.Skip(half)] : null }, into, budget);
    }

    private static byte[] Envelope(LiveBatch batch, List<byte[]> groups)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("v", Version);
            w.WriteString("t", batch.TenantId);
            w.WriteString("a", batch.ActorId);
            w.WriteStartArray("g");
            foreach (var g in groups) w.WriteRawValue(g, skipInputValidation: true);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] Group(LiveGroup g)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("e", g.EntityId);
            w.WriteString("o", OpCode(g.Op));
            if (g.Ids is { } ids)
            {
                w.WriteStartArray("i");
                foreach (var id in ids) w.WriteStringValue(id);
                w.WriteEndArray();
            }
            if (g.Ids is not null && g.Versions is { } versions)
            {
                w.WriteStartArray("r");
                foreach (var v in versions) w.WriteNumberValue(v);
                w.WriteEndArray();
            }
            if (g.Members.Count > 0)
            {
                w.WriteStartArray("m");
                foreach (var m in g.Members) w.WriteNumberValue(m);
                w.WriteEndArray();
            }
            if (g.Collection is { } c) w.WriteString("c", c);
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static string OpCode(LiveOp op) => op switch
    {
        LiveOp.Create => "c",
        LiveOp.Update => "u",
        LiveOp.Delete => "d",
        _ => "l",
    };

    /// <summary>The batch of a payload; null when it is malformed, of another version, or carries unknown fields.</summary>
    public static LiveBatch? Decode(string? payload)
    {
        if (string.IsNullOrEmpty(payload) || payload.Length > 64 * 1024) return null;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(payload), new JsonReaderOptions { MaxDepth = 8 });
            var batch = ReadBatch(ref reader);
            return reader.Read() ? null : batch; // trailing content
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static LiveBatch? ReadBatch(ref Utf8JsonReader r)
    {
        if (!r.Read() || r.TokenType != JsonTokenType.StartObject) return null;
        int? version = null;
        Guid? tenant = null, actor = null;
        List<LiveGroup>? groups = null;
        while (r.Read() && r.TokenType == JsonTokenType.PropertyName)
        {
            var name = r.GetString();
            if (!r.Read()) return null;
            switch (name)
            {
                case "v": version = r.GetInt32(); break;
                case "t": tenant = r.GetGuid(); break;
                case "a": actor = r.GetGuid(); break;
                case "g":
                    if (r.TokenType != JsonTokenType.StartArray) return null;
                    groups = [];
                    while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                    {
                        if (ReadGroup(ref r) is not { } g) return null;
                        groups.Add(g);
                    }
                    break;
                default: return null;
            }
        }
        if (r.TokenType != JsonTokenType.EndObject || version != Version || tenant is not { } t || t == Guid.Empty || actor is not { } a
            || groups is null) return null;
        return new LiveBatch(t, a, groups);
    }

    private static LiveGroup? ReadGroup(ref Utf8JsonReader r)
    {
        if (r.TokenType != JsonTokenType.StartObject) return null;
        string? entity = null, collection = null;
        LiveOp? op = null;
        List<Guid>? ids = null;
        List<long>? versions = null;
        List<int> members = [];
        while (r.Read() && r.TokenType == JsonTokenType.PropertyName)
        {
            var name = r.GetString();
            if (!r.Read()) return null;
            switch (name)
            {
                case "e": entity = r.GetString(); break;
                case "c": collection = r.GetString(); break;
                case "o":
                    op = r.GetString() switch { "c" => LiveOp.Create, "u" => LiveOp.Update, "d" => LiveOp.Delete, "l" => LiveOp.Link, _ => null };
                    if (op is null) return null;
                    break;
                case "i":
                    if (r.TokenType != JsonTokenType.StartArray) return null;
                    ids = [];
                    while (r.Read() && r.TokenType != JsonTokenType.EndArray) ids.Add(r.GetGuid());
                    break;
                case "r":
                    if (r.TokenType != JsonTokenType.StartArray) return null;
                    versions = [];
                    while (r.Read() && r.TokenType != JsonTokenType.EndArray) versions.Add(r.GetInt64());
                    break;
                case "m":
                    if (r.TokenType != JsonTokenType.StartArray) return null;
                    while (r.Read() && r.TokenType != JsonTokenType.EndArray) members.Add(r.GetInt32());
                    break;
                default: return null;
            }
        }
        if (r.TokenType != JsonTokenType.EndObject || entity is not { Length: > 0 } || op is not { } o) return null;
        if (versions is not null && (ids is null || versions.Count != ids.Count)) return null;
        if (o == LiveOp.Link && collection is null) return null;
        return new LiveGroup(entity, o, ids, versions, members, collection);
    }
}
