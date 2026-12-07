using Keel.Metadata;

namespace Keel.Runtime.Semantic;

/// <summary>
/// The Turtle schema of a model: an <c>owl:Ontology</c> for the vocabulary, <c>rdfs:Class</c> per entity, <c>rdf:Property</c> per member and
/// collection. Terms Keel mints (no IRI semantic id) are fully described (labels per language, <c>rdfs:domain</c> / <c>rdfs:range</c>, unit
/// semantics, <c>owl:inverseOf</c> for one-to-many collections) and relations are <c>owl:ObjectProperty</c> pairs (<see cref="SemanticRelations"/>); terms that ARE an external IRI (e.g. <c>schema:name</c>) are only typed
/// and linked (<c>skos:exactMatch</c>, <c>dcterms:identifier</c>) — Keel never redefines someone else's vocabulary (a second
/// <c>rdfs:domain</c> on <c>schema:name</c> would mean "every named thing is a Product").
/// </summary>
public static class RdfSchemaWriter
{
    public static string Write(SemanticVocabulary vocabulary, SemanticLabels labels, SemanticScope? scope = null)
    {
        scope ??= SemanticScope.System;
        var t = SemanticExports.Builder(vocabulary);
        t.Subject(t.Iri(vocabulary.VocabularyIri), "a", "owl:Ontology")
            .Add("rdfs:label", TurtleBuilder.Literal("Keel model vocabulary", "en"));
        t.End();
        var entities = scope.Entities(vocabulary.Registry).ToList();
        foreach (var e in entities)
        {
            t.Subject(t.Iri(vocabulary.ClassIri(e)), "a", "rdfs:Class");
            if (e.Semantic?.Iri is null)
                t.AddAll("rdfs:label", labels.Entity(e).Select(l => TurtleBuilder.Literal(l.Text, l.Language)))
                    .Add("rdfs:isDefinedBy", t.Iri(vocabulary.VocabularyIri));
            SemanticExports.AddIds(t, e.Semantic, includePrimaryIri: false);
            t.End();
        }
        foreach (var e in entities)
        {
            foreach (var m in scope.Members(e)) Property(t, vocabulary, labels, scope, e, m);
            foreach (var c in e.Collections.Where(c => scope.CanRead(e, c))) Collection(t, vocabulary, labels, e, c);
        }
        SemanticRelations.WriteTurtle(t, vocabulary, labels, scope);
        return t.ToString();
    }

    private static void Property(TurtleBuilder t, SemanticVocabulary vocabulary, SemanticLabels labels, SemanticScope scope, EntityDescriptor e,
        MemberDescriptor m)
    {
        t.Subject(t.Iri(vocabulary.PropertyIri(m)), "a", "rdf:Property");
        if (m.Semantic?.Iri is null)
        {
            t.AddAll("rdfs:label", labels.Member(m).Select(l => TurtleBuilder.Literal(l.Text, l.Language)))
                .Add("rdfs:isDefinedBy", t.Iri(vocabulary.VocabularyIri))
                .Add("rdfs:domain", t.Iri(vocabulary.ClassIri(e)));
            if (Range(t, vocabulary, scope, e, m) is { } range) t.Add("rdfs:range", range);
            if (m.Quantity is { } q)
            {
                if (q.UnitIri is { } unit) t.Add("qudt:hasUnit", t.Iri(unit));
                if (q.QuantityKind is { } kind) t.Add("qudt:hasQuantityKind", t.Iri(kind));
                if (q.Ucum is { } ucum) t.Add("qudt:ucumCode", TurtleBuilder.Literal(ucum));
            }
            if (m.Unit is { } symbol) t.Add("qudt:symbol", TurtleBuilder.Literal(symbol));
        }
        SemanticExports.AddIds(t, m.Semantic, includePrimaryIri: false);
        t.End();
    }

    private static string? Range(TurtleBuilder t, SemanticVocabulary vocabulary, SemanticScope scope, EntityDescriptor e, MemberDescriptor m)
    {
        if (m.ReferenceEntityId is { } target)
            return scope.CanTraverse(e, m) && vocabulary.Registry.Find(target) is { } te ? t.Iri(vocabulary.ClassIri(te)) : null;
        if (m.EnumValues.Count > 0) return "skos:Concept";
        if (m.DataType == DataType.Json) return "rdf:JSON";
        return SemanticVocabulary.XsdType(m) is { } xsd ? t.Iri(xsd) : null;
    }

    private static void Collection(TurtleBuilder t, SemanticVocabulary vocabulary, SemanticLabels labels, EntityDescriptor owner,
        CollectionDescriptor c)
    {
        if (vocabulary.Registry.Find(c.ElementEntityId) is not { } element) return;
        t.Subject(t.Iri(vocabulary.CollectionIri(c)), "a", "rdf:Property")
            .AddAll("rdfs:label", labels.Collection(c).Select(l => TurtleBuilder.Literal(l.Text, l.Language)))
            .Add("rdfs:isDefinedBy", t.Iri(vocabulary.VocabularyIri))
            .Add("rdfs:domain", t.Iri(vocabulary.ClassIri(owner)))
            .Add("rdfs:range", t.Iri(vocabulary.ClassIri(element)));
        if (!c.IsManyToMany && c.InverseMember is { } inverse && element.FindMember(inverse) is { } reference)
            t.Add("owl:inverseOf", t.Iri(vocabulary.PropertyIri(reference)));
        t.End();
    }
}
