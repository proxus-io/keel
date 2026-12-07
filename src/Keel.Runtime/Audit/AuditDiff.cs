using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Json;
using Keel.Runtime.Query;

namespace Keel.Runtime.Audit;

/// <summary>Audit operations (<c>keel.audit_log.op</c>).</summary>
public enum AuditOp : short { Create = 1, Update = 2, Delete = 3, Link = 4, Unlink = 5, Action = 6 }

/// <summary>
/// The <c>changes</c> text of an audit row: a compact JSON array, a pure function of the before/after snapshots and the generated
/// member flags (no reflection):
/// <list type="bullet">
/// <item>create: <c>{"m":"Price","n":12.5}</c> per audited member with a non-null value;</item>
/// <item>update: <c>{"m":"Price","o":10,"n":12.5}</c> per audited member whose value changed (null when nothing changed: no row);</item>
/// <item>delete: <c>{"m":"Price","o":10}</c> per audited non-null member (a full before image);</item>
/// <item><see cref="MemberAudit.ChangeOnly"/> (<c>[Sensitive]</c>): <c>{"m":"Secret","s":1}</c>, never a value; <see cref="MemberAudit.None"/>: omitted;</item>
/// <item>link / unlink: <c>{"c":"Tags","ids":[..]}</c>; attachments (link / unlink rows): <c>{"att":"add","id","name","size"}</c>; action: <c>{"a":"Inventory.Product.AdjustPrice"}</c> (parameters are never stored).</item>
/// </list>
/// The key is the row's object id and never part of the changes. Values use the API representation (<see cref="TypedValueJson"/>).
/// </summary>
public static class AuditDiff
{
    public static string? Changes(EntityDescriptor entity, AuditOp op, IReadOnlyList<TypedValue>? before, IReadOnlyList<TypedValue>? after)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        var any = false;
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var m in entity.Members)
            {
                if (m.IsKey || m.Audit == MemberAudit.None) continue;
                var o = before is null ? default : before[m.Index];
                var n = after is null ? default : after[m.Index];
                switch (op)
                {
                    case AuditOp.Create when !n.IsNull && n.Type == m.DataType:
                        Write(w, m, o, n, old: false, @new: true);
                        any = true;
                        break;
                    case AuditOp.Delete when !o.IsNull && o.Type == m.DataType:
                        Write(w, m, o, n, old: true, @new: false);
                        any = true;
                        break;
                    case AuditOp.Update when !Same(o, n):
                        Write(w, m, o, n, old: true, @new: true);
                        any = true;
                        break;
                }
            }
            w.WriteEndArray();
        }
        return any || op == AuditOp.Create || op == AuditOp.Delete ? Encoding.UTF8.GetString(buffer.WrittenSpan) : null;
    }

    /// <summary><c>[{"c":"Tags","ids":[..]}]</c> of a link / unlink.</summary>
    public static string Links(string collection, IReadOnlyList<Guid> ids)
    {
        var buffer = new ArrayBufferWriter<byte>(64 + ids.Count * 40);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteString("c", collection);
            w.WriteStartArray("ids");
            foreach (var id in ids) w.WriteStringValue(id);
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary><c>[{"att":"add|remove","id","name","size"}]</c> of an attachment added to / removed from the object.</summary>
    public static string Attachment(bool added, Guid id, string fileName, long size)
    {
        var buffer = new ArrayBufferWriter<byte>(160);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteString("att", added ? "add" : "remove");
            w.WriteString("id", id);
            w.WriteString("name", fileName);
            w.WriteNumber("size", size);
            w.WriteEndObject();
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary><c>[{"a":"Module.Entity.Action"}]</c> of an action run.</summary>
    public static string Action(string actionId)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteString("a", actionId);
            w.WriteEndObject();
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static bool Same(TypedValue a, TypedValue b) => a.Equals(b);

    private static void Write(Utf8JsonWriter w, MemberDescriptor m, TypedValue o, TypedValue n, bool old, bool @new)
    {
        w.WriteStartObject();
        w.WriteString("m", m.Name);
        if (m.Audit == MemberAudit.ChangeOnly)
        {
            w.WriteNumber("s", 1);
        }
        else
        {
            if (old) { w.WritePropertyName("o"); WriteValue(w, o); }
            if (@new) { w.WritePropertyName("n"); WriteValue(w, n); }
        }
        w.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter w, TypedValue v)
    {
        if (v.Type == DataType.Json && !v.IsNull) w.WriteStringValue(v.AsString); // raw JSON is stored as text: canonical bytes
        else TypedValueJson.Write(w, v);
    }
}
