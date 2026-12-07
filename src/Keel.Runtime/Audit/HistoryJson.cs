using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Audit;

/// <summary>
/// Wire format of <c>GET /api/data/{entityId}/{id}/history</c>:
/// <c>{"entries":[{"id","at","op","user":{"id","name"},"reason","traceId","action","entityId","objectId","changes":[
/// {"member","old"?,"new"?} | {"member","masked":true} | {"collection","ids"} | {"attachment":name,"added":bool}]}],"references":{entityId:{id:display|null}},"next"}</c>.
/// Link ids not readable by the caller are left out; <c>references</c> holds readable objects only (display null when the display
/// member is unreadable).
/// </summary>
public static class HistoryJson
{
    public static string OpName(AuditOp op) => op switch
    {
        AuditOp.Create => "create",
        AuditOp.Update => "update",
        AuditOp.Delete => "delete",
        AuditOp.Link => "link",
        AuditOp.Unlink => "unlink",
        _ => "action",
    };

    public static void Write(Utf8JsonWriter w, IReadOnlyList<HistoryEntry> entries,
        IReadOnlyDictionary<string, Dictionary<Guid, string?>> references, string? next)
    {
        w.WriteStartObject();
        w.WriteStartArray("entries");
        foreach (var e in entries)
        {
            var r = e.Record;
            w.WriteStartObject();
            w.WriteString("id", r.Id);
            w.WriteString("at", AuditHash.FormatAt(r.At));
            w.WriteString("op", OpName(r.Op));
            w.WriteStartObject("user");
            w.WriteString("id", r.UserId);
            w.WriteString("name", r.UserName);
            w.WriteEndObject();
            if (r.Reason is null) w.WriteNull("reason"); else w.WriteString("reason", r.Reason);
            if (r.TraceId is null) w.WriteNull("traceId"); else w.WriteString("traceId", r.TraceId);
            if (r.Channel is not null) w.WriteString("channel", r.Channel);
            if (e.ActionId is null) w.WriteNull("action"); else w.WriteString("action", e.ActionId);
            w.WriteString("entityId", e.Entity.Id);
            w.WriteString("objectId", r.ObjectId);
            w.WriteStartArray("changes");
            foreach (var c in e.Changes)
            {
                w.WriteStartObject();
                if (c.Attachment is { } attachment)
                {
                    w.WriteString("attachment", attachment);
                    w.WriteBoolean("added", c.AttachmentAdded);
                }
                else if (c.Collection is { } collection)
                {
                    w.WriteString("collection", collection.Name);
                    w.WriteStartArray("ids");
                    references.TryGetValue(collection.ElementEntityId, out var readable);
                    foreach (var id in c.Ids)
                        if (readable is not null && readable.ContainsKey(id)) w.WriteStringValue(id);
                    w.WriteEndArray();
                }
                else
                {
                    w.WriteString("member", c.Member!.Name);
                    if (c.Masked) w.WriteBoolean("masked", true);
                    if (c.HasOld) { w.WritePropertyName("old"); w.WriteRawValue(c.Old!); }
                    if (c.HasNew) { w.WritePropertyName("new"); w.WriteRawValue(c.New!); }
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartObject("references");
        foreach (var (entityId, map) in references.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (map.Count == 0) continue;
            w.WriteStartObject(entityId);
            foreach (var (id, display) in map)
            {
                if (display is null) w.WriteNull(id.ToString("D")); else w.WriteString(id.ToString("D"), display);
            }
            w.WriteEndObject();
        }
        w.WriteEndObject();
        if (next is null) w.WriteNull("next"); else w.WriteString("next", next);
        w.WriteEndObject();
    }

    /// <summary>The paging cursor after <paramref name="last"/>: base64url of <c>{atTicks}|{blockSeq}|{blockPos}</c> (unsigned: tampering
    /// only moves the position; tenant and object predicates still apply).</summary>
    public static string Cursor(AuditRecord last) =>
        Base64Url.EncodeToString(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"{last.At.UtcTicks}|{last.BlockSeq}|{last.BlockPos}")));

    public static bool TryParseCursor(string? text, out (DateTimeOffset At, long BlockSeq, int BlockPos) cursor)
    {
        cursor = default;
        if (text is not { Length: > 0 and <= 128 }) return false;
        try
        {
            var parts = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(text)).Split('|');
            if (parts.Length != 3 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seq)
                || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var pos)
                || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
                return false;
            cursor = (new DateTimeOffset(ticks, TimeSpan.Zero), seq, pos);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
