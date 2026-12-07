using System.Text.Json;
using Keel.Metadata;

namespace Keel.AspNetCore.Semantic;

/// <summary>
/// The <c>semantic</c> / <c>quantity</c> blocks of <c>GET /api/meta</c> (additive; written only where declared, and for members and enum
/// values only when the caller can read the member):
/// <c>"semantic":{"id":"https://schema.org/Product","scheme":"iri","also":[{"id":"0173-1#02-AAO677#002","scheme":"irdi"}]}</c>,
/// <c>"quantity":{"kind":"http://qudt.org/vocab/quantitykind/Temperature","unit":"http://qudt.org/vocab/unit/DEG_C","ucum":"Cel"}</c>.
/// </summary>
internal static class MetaSemanticWriter
{
    public static void WriteEntity(Utf8JsonWriter w, EntityDescriptor e)
    {
        if (e.Semantic is { } semantic) Write(w, semantic);
    }

    public static void WriteMember(Utf8JsonWriter w, MemberDescriptor m, bool canRead)
    {
        if (!canRead) return;
        if (m.Semantic is { } semantic) Write(w, semantic);
        if (m.Quantity is not { } q) return;
        w.WriteStartObject("quantity");
        if (q.QuantityKind is { } kind) w.WriteString("kind", kind);
        if (q.UnitIri is { } unit) w.WriteString("unit", unit);
        if (q.Ucum is { } ucum) w.WriteString("ucum", ucum);
        w.WriteEndObject();
    }

    /// <summary>The semantic id of a relation end (only called for ends the caller may traverse).</summary>
    public static void WriteRelationEnd(Utf8JsonWriter w, RelationEnd end)
    {
        if (end.Semantic is { } semantic) Write(w, semantic);
    }

    public static void WriteEnumValue(Utf8JsonWriter w, EnumValue v, bool canRead)
    {
        if (canRead && v.Semantic is { } semantic) Write(w, semantic);
    }

    internal static void Write(Utf8JsonWriter w, SemanticDescriptor semantic)
    {
        w.WriteStartObject("semantic");
        WriteId(w, semantic.Primary);
        if (semantic.Also.Count > 0)
        {
            w.WriteStartArray("also");
            foreach (var id in semantic.Also)
            {
                w.WriteStartObject();
                WriteId(w, id);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void WriteId(Utf8JsonWriter w, SemanticIdDescriptor id)
    {
        w.WriteString("id", id.Value);
        w.WriteString("scheme", SchemeName(id.Scheme));
    }

    public static string SchemeName(SemanticScheme scheme) => scheme switch
    {
        SemanticScheme.Iri => "iri",
        SemanticScheme.Irdi => "irdi",
        SemanticScheme.OpcUaNodeId => "opcua",
        SemanticScheme.Qudt => "qudt",
        _ => "other",
    };
}
