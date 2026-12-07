using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// The <c>"kanbans"</c> of an entity in <c>/api/meta</c>, trimmed for the caller: a board is written only when the entity and its grouping
/// member are readable; unreadable card members are removed. Whether a card may move is not decided here: the client offers moves from the
/// transitions in <c>actions</c> (state members) or the member's <c>canWrite</c>, and the server checks every move again.
/// <code>"kanbans":[{"name","caption","member":"Status","cardMembers":["Priority"],"wipLimits":{"InProgress":3},"default":bool}]</code>
/// </summary>
internal static class MetaKanbanWriter
{
    public static void Write(Utf8JsonWriter w, EntityDescriptor e, EntityPermissions p, TextSource text)
    {
        if (e.Kind != EntityKind.Entity || e.Kanbans.Count == 0 || !p.CanRead) return;
        var boards = e.Kanbans.Where(k => p.CanReadMember(k.Member)).ToList();
        if (boards.Count == 0) return;
        w.WriteStartArray("kanbans");
        foreach (var k in boards)
        {
            var member = e.Members[k.Member];
            w.WriteStartObject();
            w.WriteString("name", k.Name);
            w.WriteString("caption", text.Kanban(e, k));
            w.WriteString("member", member.Name);
            w.WriteStartArray("cardMembers");
            foreach (var i in k.CardMembers.Where(p.CanReadMember)) w.WriteStringValue(e.Members[i].Name);
            w.WriteEndArray();
            w.WriteStartObject("wipLimits");
            foreach (var l in k.WipLimits)
                if (member.EnumValues.FirstOrDefault(v => v.Value == l.Value) is { } value) w.WriteNumber(value.Name, l.Limit);
            w.WriteEndObject();
            w.WriteBoolean("default", k.Default);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
