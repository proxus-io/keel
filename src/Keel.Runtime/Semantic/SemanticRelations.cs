using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Graph;

namespace Keel.Runtime.Semantic;

/// <summary>
/// Relations of the knowledge graph in the semantic exports. Each relation end the scope may traverse (<see cref="GraphRules.CanTraverse"/>
/// for a role set, every end for <see cref="SemanticScope.System"/>) is an <c>owl:ObjectProperty</c> whose IRI is its semantic id
/// (<c>RelationSemantic</c> / <c>InverseSemantic</c>) when that is an IRI, else <c>{vocabulary}{FromEntity}.{endName}</c>; the two ends are
/// <c>owl:inverseOf</c> each other, transitive relations are <c>owl:TransitiveProperty</c>. Minted ends are fully described (labels,
/// domain, range); external IRIs are only typed and linked, like members. In the JSON-LD context each end is a term
/// (<c>{"@id": end IRI, "@type": "@id"}</c>) of its entity's type-scoped context, unless a member already uses that name.
/// </summary>
internal static class SemanticRelations
{
    /// <summary>The IRI of a relation end.</summary>
    public static string Iri(SemanticVocabulary vocabulary, RelationEnd end) =>
        end.Semantic?.Iri ?? vocabulary.VocabularyIri + end.FromEntityId + "." + end.Name;

    /// <summary>The relations the scope may describe (both entities readable and the edge traversable), model order.</summary>
    public static IEnumerable<RelationDescriptor> Visible(SemanticVocabulary vocabulary, SemanticScope scope) =>
        vocabulary.Registry.Relations.Where(r => scope.CanTraverse(vocabulary.Registry, r.End(RelationDirection.Forward)));

    public static void WriteTurtle(TurtleBuilder t, SemanticVocabulary vocabulary, SemanticLabels labels, SemanticScope scope)
    {
        foreach (var r in Visible(vocabulary, scope))
        {
            End(t, vocabulary, labels, r.End(RelationDirection.Forward));
            End(t, vocabulary, labels, r.End(RelationDirection.Inverse));
        }
    }

    private static void End(TurtleBuilder t, SemanticVocabulary vocabulary, SemanticLabels labels, RelationEnd end)
    {
        var registry = vocabulary.Registry;
        t.Subject(t.Iri(Iri(vocabulary, end)), "a", "owl:ObjectProperty");
        if (end.Relation.Transitive) t.Add("a", "owl:TransitiveProperty");
        if (end.Semantic?.Iri is null)
            t.AddAll("rdfs:label", labels.Relation(end).Select(l => TurtleBuilder.Literal(l.Text, l.Language)))
                .Add("rdfs:isDefinedBy", t.Iri(vocabulary.VocabularyIri))
                .Add("rdfs:domain", t.Iri(vocabulary.ClassIri(registry.Get(end.FromEntityId))))
                .Add("rdfs:range", t.Iri(vocabulary.ClassIri(registry.Get(end.ToEntityId))));
        t.Add("owl:inverseOf", t.Iri(Iri(vocabulary, end.Reverse)));
        SemanticExports.AddIds(t, end.Semantic, includePrimaryIri: false);
        t.End();
    }

    /// <summary>The relation terms of <paramref name="entity"/>'s type-scoped context.</summary>
    public static void WriteTerms(Utf8JsonWriter w, SemanticVocabulary vocabulary, SemanticScope scope, EntityDescriptor entity)
    {
        foreach (var end in vocabulary.Registry.RelationEndsOf(entity.Id))
        {
            if (!scope.CanTraverse(vocabulary.Registry, end) || entity.FindMember(end.Name) is not null) continue;
            w.WriteStartObject(end.Name);
            w.WriteString("@id", Iri(vocabulary, end));
            w.WriteString("@type", "@id");
            w.WriteEndObject();
        }
    }
}
