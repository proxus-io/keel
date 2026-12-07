using System.Text.Json;

namespace Keel.Events;

/// <summary>Well-known outbox topics.</summary>
public static class KeelTopics
{
    /// <summary>Ids of objects created / updated / deleted by a commit (one event per entity and operation); also routable as
    /// <c>entity.changed/{EntityId}</c>.</summary>
    public const string EntityChanged = "entity.changed";
    /// <summary>The audit rows of a commit (all <c>keel.audit_log</c> columns, hashes as hex).</summary>
    public const string Audit = "audit";

    public static string EntityChangedOf(string entityId) => EntityChanged + "/" + entityId;
}

/// <summary>One delivered outbox event. <see cref="Attempt"/> starts at 1.</summary>
public sealed record KeelEvent(Guid Id, string Topic, Guid TenantId, Guid? UserId, DateTimeOffset CreatedAt, int Attempt,
    ReadOnlyMemory<byte> Payload, string? TraceParent)
{
    /// <summary>The payload of an <see cref="KeelTopics.EntityChanged"/> event.</summary>
    public EntityChanged AsEntityChanged() => EntityChanged.Parse(Payload.Span);
}

/// <summary>
/// Payload of <see cref="KeelTopics.EntityChanged"/>: <c>{"entityId","op":"create|update|delete","ids":[..]}</c> — ids only, never
/// values: consumers re-read through a secured (or system) session.
/// </summary>
public sealed record EntityChanged(string EntityId, string Op, IReadOnlyList<Guid> Ids)
{
    /// <summary>Parses the payload with <see cref="Utf8JsonReader"/> (no reflection). Throws <see cref="JsonException"/> when malformed.</summary>
    public static EntityChanged Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        string? entityId = null, op = null;
        var ids = new List<Guid>();
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected an object.");
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString();
            reader.Read();
            switch (name)
            {
                case "entityId": entityId = reader.GetString(); break;
                case "op": op = reader.GetString(); break;
                case "ids":
                    if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("'ids' must be an array.");
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) ids.Add(reader.GetGuid());
                    break;
                default: reader.Skip(); break;
            }
        }
        return new EntityChanged(entityId ?? throw new JsonException("Missing 'entityId'."), op ?? throw new JsonException("Missing 'op'."), ids);
    }

    /// <summary>The canonical payload bytes.</summary>
    public byte[] ToJson()
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(64 + Ids.Count * 40);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("entityId", EntityId);
            w.WriteString("op", Op);
            w.WriteStartArray("ids");
            foreach (var id in Ids) w.WriteStringValue(id);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }
}
