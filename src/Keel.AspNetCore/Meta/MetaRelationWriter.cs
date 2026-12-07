using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Graph;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// <c>relations</c> of an entity in <c>/api/meta</c>: the relation ends the caller may traverse from it (<see cref="GraphRules.CanTraverse"/>),
/// forward ends first, model order; omitted when none:
/// <code>
/// "relations":[{ "name","caption","relation" (relation id),"direction":"out|in","entityId" (the other end),"many":bool,
///   "transitive"?:true,"containment"?:true }]
/// </code>
/// Captions use the translation keys <c>relation:{relation id}</c> and <c>relation:{relation id}.inverse</c>.
/// </summary>
internal static class MetaRelationWriter
{
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, EffectivePermissions permissions, TextSource text)
    {
        if (e.Kind != EntityKind.Entity || !permissions.For(e).CanRead) return;
        var ends = GraphRules.Traversable(registry, permissions, e.Id).ToList();
        if (ends.Count == 0) return;
        w.WriteStartArray("relations");
        foreach (var end in ends)
        {
            w.WriteStartObject();
            w.WriteString("name", end.Name);
            w.WriteString("caption", Caption(text, end));
            w.WriteString("relation", end.Relation.Id);
            w.WriteString("direction", end.IsForward ? "out" : "in");
            w.WriteString("entityId", end.ToEntityId);
            w.WriteBoolean("many", !end.IsSingle);
            if (end.Relation.Transitive) w.WriteBoolean("transitive", true);
            if (end.Relation.Containment) w.WriteBoolean("containment", true);
            Semantic.MetaSemanticWriter.WriteRelationEnd(w, end);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>The caption of an end in the caller's locale.</summary>
    public static string Caption(TextSource text, RelationEnd end) =>
        text.Find("relation:" + end.Relation.Id + (end.IsForward ? "" : ".inverse")) ?? end.Caption;
}
