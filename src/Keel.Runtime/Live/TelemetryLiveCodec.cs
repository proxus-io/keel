using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Query;

namespace Keel.Runtime.Live;

/// <summary>Accepted telemetry rows of one ingest (or one relayed second) in one tenant: full-width rows indexed by member index.</summary>
public sealed record TelemetryLiveRows(Guid TenantId, EntityDescriptor Entity, IReadOnlyList<TypedValue[]> Rows);

/// <summary>A decoded telemetry relay notification (<see cref="TelemetryLiveCodec"/>).</summary>
public abstract record TelemetryRelayMessage(Guid Node);

/// <summary>Rows another node ingested.</summary>
public sealed record TelemetryRelayRows(Guid Node, TelemetryLiveRows Rows) : TelemetryRelayMessage(Node);

/// <summary>Rows another node could not relay (too many for its notifications): subscribers backfill from <paramref name="From"/>.</summary>
public sealed record TelemetryRelayGap(Guid Node, Guid TenantId, string EntityId, long From) : TelemetryRelayMessage(Node);

/// <summary>The (tenant, telemetry entity) pairs another node has live subscribers for.</summary>
public sealed record TelemetryRelayInterest(Guid Node, IReadOnlyList<(Guid TenantId, string EntityId)> Keys) : TelemetryRelayMessage(Node);

/// <summary>
/// The internal NOTIFY payloads of the live telemetry relay (never sent to clients; written and read with <see cref="Utf8JsonWriter"/> /
/// <see cref="Utf8JsonReader"/>, no reflection). Rows: <c>{"v":1,"k":"r","n":node,"t":tenant,"e":entity,"m":[member indexes],"r":[[…],…]}</c>
/// (values per member type: numbers, strings, GUIDs, booleans, epoch ms for times, ISO dates; JSON members are never sent). Gap:
/// <c>{"v":1,"k":"g","n","t","e","f":ms}</c>. Interest: <c>{"v":1,"k":"i","n","x":[["tenant","entity"],…]}</c>. Every payload is at most
/// <c>maxBytes</c> UTF-8 bytes (PostgreSQL's NOTIFY limit is 8000): rows are split over at most <c>maxPayloads</c> payloads, beyond that
/// the caller sends a gap instead. <see cref="Decode"/> is strict: anything malformed (or naming an unknown entity) is null.
/// </summary>
public static class TelemetryLiveCodec
{
    public const int Version = 1;

    /// <summary>The row payloads of <paramref name="rows"/>, or null when they need more than <paramref name="maxPayloads"/> payloads
    /// (or a single row does not fit): send <see cref="EncodeGap"/> instead.</summary>
    public static List<string>? EncodeRows(Guid node, TelemetryLiveRows rows, int maxBytes = LiveCodec.DefaultMaxBytes, int maxPayloads = 4)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var members = rows.Entity.Members.Where(m => m.DataType != DataType.Json).Select(m => m.Index).ToArray();
        var head = Head(node, rows, members);
        var payloads = new List<string>();
        var current = new List<byte[]>();
        var size = head.Length + 3; // "]}" plus a separator
        foreach (var row in rows.Rows)
        {
            var bytes = Row(rows.Entity, row, members);
            if (head.Length + bytes.Length + 3 > maxBytes) return null;
            if (current.Count > 0 && size + bytes.Length + 1 > maxBytes)
            {
                if (payloads.Count + 1 >= maxPayloads) return null;
                payloads.Add(Join(head, current));
                current.Clear();
                size = head.Length + 3;
            }
            current.Add(bytes);
            size += bytes.Length + 1;
        }
        if (current.Count > 0) payloads.Add(Join(head, current));
        return payloads;
    }

    public static string EncodeGap(Guid node, Guid tenant, string entityId, long from) => Write(w =>
    {
        Envelope(w, node, "g");
        w.WriteString("t", tenant);
        w.WriteString("e", entityId);
        w.WriteNumber("f", from);
    });

    /// <summary>Interest payloads (each at most <paramref name="maxBytes"/>); an empty key set yields one empty interest.</summary>
    public static List<string> EncodeInterest(Guid node, IReadOnlyCollection<(Guid TenantId, string EntityId)> keys, int maxBytes = LiveCodec.DefaultMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var payloads = new List<string>();
        var batch = new List<(Guid, string)>();
        var size = 64;
        foreach (var key in keys)
        {
            var extra = 44 + Encoding.UTF8.GetByteCount(key.EntityId) + 8;
            if (batch.Count > 0 && size + extra > maxBytes)
            {
                payloads.Add(Interest(node, batch));
                batch.Clear();
                size = 64;
            }
            batch.Add(key);
            size += extra;
        }
        if (batch.Count > 0 || payloads.Count == 0) payloads.Add(Interest(node, batch));
        return payloads;
    }

    private static string Interest(Guid node, List<(Guid TenantId, string EntityId)> keys) => Write(w =>
    {
        Envelope(w, node, "i");
        w.WriteStartArray("x");
        foreach (var (tenant, entity) in keys)
        {
            w.WriteStartArray();
            w.WriteStringValue(tenant);
            w.WriteStringValue(entity);
            w.WriteEndArray();
        }
        w.WriteEndArray();
    });

    private static void Envelope(Utf8JsonWriter w, Guid node, string kind)
    {
        w.WriteNumber("v", Version);
        w.WriteString("k", kind);
        w.WriteString("n", node);
    }

    private static string Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static byte[] Head(Guid node, TelemetryLiveRows rows, int[] members)
    {
        // {"v":1,"k":"r","n":…,"t":…,"e":…,"m":[…],"r":[   — closed by Join.
        var text = Write(w =>
        {
            Envelope(w, node, "r");
            w.WriteString("t", rows.TenantId);
            w.WriteString("e", rows.Entity.Id);
            w.WriteStartArray("m");
            foreach (var m in members) w.WriteNumberValue(m);
            w.WriteEndArray();
        });
        return Encoding.UTF8.GetBytes(text[..^1] + ",\"r\":[");
    }

    private static string Join(byte[] head, List<byte[]> rows)
    {
        var buffer = new ArrayBufferWriter<byte>(head.Length + rows.Sum(r => r.Length + 1) + 2);
        buffer.Write(head);
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0) buffer.Write(","u8);
            buffer.Write(rows[i]);
        }
        buffer.Write("]}"u8);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static byte[] Row(EntityDescriptor entity, TypedValue[] row, int[] members)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var index in members)
            {
                var v = row[index];
                if (v.IsNull) { w.WriteNullValue(); continue; }
                switch (entity.Members[index].DataType)
                {
                    case DataType.String: w.WriteStringValue(v.AsString); break;
                    case DataType.Int32 or DataType.Enum: w.WriteNumberValue(v.AsInt32); break;
                    case DataType.Int64: w.WriteNumberValue(v.AsInt64); break;
                    case DataType.Decimal: w.WriteNumberValue(v.AsDecimal); break;
                    case DataType.Double: if (double.IsFinite(v.AsDouble)) w.WriteNumberValue(v.AsDouble); else w.WriteNullValue(); break;
                    case DataType.Boolean: w.WriteBooleanValue(v.AsBoolean); break;
                    case DataType.Guid: w.WriteStringValue(v.AsGuid); break;
                    case DataType.DateTime: w.WriteNumberValue(v.AsDateTime.ToUnixTimeMilliseconds()); break;
                    case DataType.Date: w.WriteStringValue(v.AsDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)); break;
                    default: w.WriteNullValue(); break;
                }
            }
            w.WriteEndArray();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The message of a payload; null when it is malformed, of another version, or names an unknown or non-telemetry entity.</summary>
    public static TelemetryRelayMessage? Decode(string? payload, ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (string.IsNullOrEmpty(payload) || payload.Length > 64 * 1024) return null;
        try
        {
            using var doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 6 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || v.GetInt32() != Version
                || !root.TryGetProperty("n", out var n) || !root.TryGetProperty("k", out var k)) return null;
            var node = n.GetGuid();
            switch (k.GetString())
            {
                case "i":
                    var keys = new List<(Guid, string)>();
                    foreach (var pair in root.GetProperty("x").EnumerateArray())
                    {
                        if (pair.GetArrayLength() != 2) return null;
                        keys.Add((pair[0].GetGuid(), pair[1].GetString() ?? throw new FormatException()));
                    }
                    return new TelemetryRelayInterest(node, keys);
                case "g":
                    return new TelemetryRelayGap(node, Tenant(root), root.GetProperty("e").GetString() ?? throw new FormatException(),
                        root.GetProperty("f").GetInt64());
                case "r":
                    if (registry.Find(root.GetProperty("e").GetString() ?? "") is not { Kind: EntityKind.Telemetry } entity) return null;
                    return new TelemetryRelayRows(node, new TelemetryLiveRows(Tenant(root), entity, ReadRows(root, entity)));
                default:
                    return null;
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException
            or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static Guid Tenant(JsonElement root) =>
        root.GetProperty("t").GetGuid() is var t && t != Guid.Empty ? t : throw new FormatException("Empty tenant.");

    private static List<TypedValue[]> ReadRows(JsonElement root, EntityDescriptor entity)
    {
        var members = root.GetProperty("m").EnumerateArray().Select(m => entity.Members[m.GetInt32()]).ToArray();
        var rows = new List<TypedValue[]>();
        foreach (var r in root.GetProperty("r").EnumerateArray())
        {
            if (r.GetArrayLength() != members.Length) throw new FormatException("Row width.");
            var row = new TypedValue[entity.Members.Count];
            for (var i = 0; i < row.Length; i++) row[i] = TypedValue.Null(entity.Members[i].DataType);
            for (var i = 0; i < members.Length; i++) row[members[i].Index] = Value(members[i].DataType, r[i]);
            rows.Add(row);
        }
        return rows;
    }

    private static TypedValue Value(DataType type, JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Null) return TypedValue.Null(type);
        return type switch
        {
            DataType.String => TypedValue.String(e.GetString()!),
            DataType.Int32 => TypedValue.Int32(e.GetInt32()),
            DataType.Enum => TypedValue.Enum(e.GetInt32()),
            DataType.Int64 => TypedValue.Int64(e.GetInt64()),
            DataType.Decimal => TypedValue.Decimal(e.GetDecimal()),
            DataType.Double => TypedValue.Double(e.GetDouble()),
            DataType.Boolean => TypedValue.Boolean(e.GetBoolean()),
            DataType.Guid => TypedValue.Guid(e.GetGuid()),
            DataType.DateTime => TypedValue.DateTime(DateTimeOffset.FromUnixTimeMilliseconds(e.GetInt64())),
            DataType.Date => TypedValue.Date(DateOnly.ParseExact(e.GetString()!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
            _ => TypedValue.Null(type),
        };
    }
}
