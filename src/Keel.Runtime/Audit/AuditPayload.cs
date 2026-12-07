using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Audit;

/// <summary>
/// Payload of the <c>audit</c> outbox topic: <c>{"rows":[{"tenantId","id","at","userId","userName","op","entityId","objectId",
/// "rootEntityId","rootId","changes","reason","traceId","channel"?,"rowHash"}]}</c> (row hash as lowercase hex). Block numbers and chain hashes are
/// assigned by the database under the head lock and are not part of the payload; verification always runs against PostgreSQL.
/// </summary>
public static class AuditPayload
{
    public static string Write(IEnumerable<(AuditRow Row, byte[] Hash)> rows)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("rows");
            foreach (var (r, hash) in rows)
            {
                w.WriteStartObject();
                w.WriteString("tenantId", r.TenantId);
                w.WriteString("id", r.Id);
                w.WriteString("at", AuditHash.FormatAt(r.At));
                w.WriteString("userId", r.UserId);
                w.WriteString("userName", r.UserName);
                w.WriteNumber("op", (short)r.Op);
                w.WriteString("entityId", r.EntityId);
                w.WriteString("objectId", r.ObjectId);
                if (r.RootEntityId is null) w.WriteNull("rootEntityId"); else w.WriteString("rootEntityId", r.RootEntityId);
                if (r.RootId is { } root) w.WriteString("rootId", root); else w.WriteNull("rootId");
                w.WriteString("changes", r.Changes);
                if (r.Reason is null) w.WriteNull("reason"); else w.WriteString("reason", r.Reason);
                if (r.TraceId is null) w.WriteNull("traceId"); else w.WriteString("traceId", r.TraceId);
                if (r.Channel is not null) w.WriteString("channel", r.Channel);
                w.WriteString("rowHash", Convert.ToHexStringLower(hash));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Parses a payload (JsonDocument: reflection-free).</summary>
    public static List<(AuditRow Row, byte[] Hash)> Read(ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray());
        var result = new List<(AuditRow, byte[])>();
        foreach (var r in doc.RootElement.GetProperty("rows").EnumerateArray())
        {
            string? S(string name) => r.GetProperty(name).ValueKind == JsonValueKind.Null ? null : r.GetProperty(name).GetString();
            var row = new AuditRow(r.GetProperty("tenantId").GetGuid(), r.GetProperty("id").GetGuid(),
                DateTimeOffset.Parse(r.GetProperty("at").GetString()!, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal),
                r.GetProperty("userId").GetGuid(), r.GetProperty("userName").GetString()!, (AuditOp)r.GetProperty("op").GetInt16(),
                r.GetProperty("entityId").GetString()!, r.GetProperty("objectId").GetGuid(), S("rootEntityId"),
                r.GetProperty("rootId").ValueKind == JsonValueKind.Null ? null : r.GetProperty("rootId").GetGuid(),
                r.GetProperty("changes").GetString()!, S("reason"), S("traceId"),
                r.TryGetProperty("channel", out var channel) && channel.ValueKind == JsonValueKind.String ? channel.GetString() : null);
            result.Add((row, Convert.FromHexString(r.GetProperty("rowHash").GetString()!)));
        }
        return result;
    }
}
