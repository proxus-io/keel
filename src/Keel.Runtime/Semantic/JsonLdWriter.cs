using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Semantic;

/// <summary>
/// JSON-LD 1.1 output (Utf8JsonWriter, no reflection). The context maps every readable entity id to its class IRI with a type-scoped context
/// that maps its readable member names to property IRIs, so an ld+json object keeps the member names of the plain JSON API:
/// <code>
/// {"@context":{"@version":1.1,"rdf":"...",..,"keel":"urn:keel:vocab:","prefLabel":{"@id":"skos:prefLabel","@container":"@language"},
///   "Demo.Product":{"@id":"https://schema.org/Product","@context":{"Name":{"@id":"https://schema.org/name"},
///     "Price":{"@id":"...","@type":"xsd:decimal"},"CategoryId":{"@id":"...","@type":"@id"},"Status":{"@id":"..."}}}}}
/// </code>
/// References to readable targets are <c>"@type":"@id"</c> (objects write <c>{"@id": target IRI}</c>), enums are nodes
/// (<c>{"@id": concept IRI, "prefLabel": {"en": ..}}</c>), JSON members are <c>"@type":"@json"</c>. Only what <see cref="SemanticScope"/>
/// allows is written: an unreadable entity, member or reference target never appears.
/// </summary>
public static class JsonLdWriter
{
    public const string MediaType = "application/ld+json";
    public const string LabelTerm = "prefLabel";

    /// <summary><c>{"@context": {...}}</c> for every entity the scope can read.</summary>
    public static void WriteContextDocument(Utf8JsonWriter w, SemanticVocabulary vocabulary, SemanticScope scope)
    {
        w.WriteStartObject();
        w.WritePropertyName("@context");
        WriteContext(w, vocabulary, scope, scope.Entities(vocabulary.Registry));
        w.WriteEndObject();
    }

    /// <summary>The context object (a property value) for <paramref name="entities"/>.</summary>
    public static void WriteContext(Utf8JsonWriter w, SemanticVocabulary vocabulary, SemanticScope scope, IEnumerable<EntityDescriptor> entities)
    {
        w.WriteStartObject();
        w.WriteNumber("@version", 1.1m);
        foreach (var p in vocabulary.Prefixes) w.WriteString(p.Prefix, p.Iri);
        w.WriteString("keel", vocabulary.VocabularyIri);
        w.WriteStartObject(LabelTerm);
        w.WriteString("@id", SemanticVocabulary.Skos + "prefLabel");
        w.WriteString("@container", "@language");
        w.WriteEndObject();
        foreach (var e in entities)
        {
            if (!scope.CanRead(e)) continue;
            w.WriteStartObject(e.Id);
            w.WriteString("@id", vocabulary.ClassIri(e));
            w.WriteStartObject("@context");
            foreach (var m in scope.Members(e)) WriteTerm(w, vocabulary, scope, e, m);
            SemanticRelations.WriteTerms(w, vocabulary, scope, e);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static void WriteTerm(Utf8JsonWriter w, SemanticVocabulary vocabulary, SemanticScope scope, EntityDescriptor e, MemberDescriptor m)
    {
        w.WriteStartObject(m.Name);
        w.WriteString("@id", vocabulary.PropertyIri(m));
        if (m.ReferenceEntityId is not null)
        {
            if (scope.CanTraverse(e, m)) w.WriteString("@type", "@id");
        }
        else if (m.DataType == DataType.Json) w.WriteString("@type", "@json");
        else if (m.EnumValues.Count == 0 && m.DataType is not (DataType.String or DataType.Guid) && SemanticVocabulary.XsdType(m) is { } xsd)
            w.WriteString("@type", xsd);
        w.WriteEndObject();
    }

    /// <summary>
    /// One object as JSON-LD: <c>@context</c> (this entity only), <c>@id</c>, <c>@type</c> and the readable members of
    /// <paramref name="values"/> (nulls omitted). <paramref name="labels"/> gives enum labels per language.
    /// </summary>
    public static void WriteObject(Utf8JsonWriter w, SemanticVocabulary vocabulary, SemanticScope scope, SemanticLabels labels,
        EntityDescriptor entity, IReadOnlyList<TypedValue> values, string baseIri, Guid tenant, EffectivePermissions permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var key = entity.Key ?? throw new ArgumentException($"'{entity.Id}' has no key.", nameof(entity));
        w.WriteStartObject();
        w.WritePropertyName("@context");
        WriteContext(w, vocabulary, scope, [entity]);
        w.WriteString("@id", SemanticVocabulary.InstanceIri(baseIri, tenant, entity.Id, values[key.Index].AsGuid));
        w.WriteString("@type", entity.Id);
        foreach (var m in scope.Members(entity))
        {
            var value = values[m.Index];
            if (value.IsNull) continue;
            w.WritePropertyName(m.Name);
            if (m.ReferenceEntityId is { } target && scope.CanTraverse(entity, m) && value.Type == DataType.Guid)
            {
                w.WriteStartObject();
                w.WriteString("@id", SemanticVocabulary.InstanceIri(baseIri, tenant, target, value.AsGuid));
                w.WriteEndObject();
            }
            else if (m.EnumValues.Count > 0 && value.Type == DataType.Enum && Find(m, value.AsInt32) is { } enumValue)
            {
                w.WriteStartObject();
                w.WriteString("@id", vocabulary.ConceptIri(m, enumValue));
                w.WriteStartObject(LabelTerm);
                foreach (var (language, text) in labels.Enum(m, enumValue)) w.WriteString(language, text);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            else TypedValueJson.Write(w, value);
        }
        w.WriteEndObject();
    }

    private static EnumValue? Find(MemberDescriptor m, int value)
    {
        foreach (var v in m.EnumValues)
            if (v.Value == value) return v;
        return null;
    }
}
