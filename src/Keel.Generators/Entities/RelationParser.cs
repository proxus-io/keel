using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>Declared knowledge-graph relation of a reference member or a many-to-many collection (null fields = defaults).</summary>
internal sealed record RelationModel(string? Name, string? Inverse, string? Caption, string? InverseCaption, bool Transitive, bool Containment,
    string? RawSemantic = null, string? RawInverseSemantic = null)
{
    /// <summary>The classified (expanded) <c>RelationSemantic</c> / <c>InverseSemantic</c>, set by <see cref="RelationParser.Validate"/>.</summary>
    public SemanticIdModel? Semantic { get; init; }
    public SemanticIdModel? InverseSemantic { get; init; }

    public bool Excluded => Name is { Length: 0 };
}

/// <summary>
/// Relation declarations (<c>[Reference&lt;T&gt;(Relation = "partOf", Inverse = "hasPart")]</c>, <c>[ManyToMany&lt;T&gt;(Relation = ..)]</c>).
/// Problems:
/// <list type="bullet">
/// <item>KEEL046: a name that is not 1–64 letters, digits or underscores starting with a letter;</item>
/// <item>KEEL047: a name declared twice on one entity (forward names of this class; inverse names this class declares on one target;
/// on a self relation both live on this class). Collisions across classes are reported at startup by the model registry;</item>
/// <item>KEEL048: <c>Transitive</c> on a relation that does not connect the class to itself;</item>
/// <item>KEEL049: other arguments together with <c>Relation = ""</c> (excluded), or a self relation whose inverse equals its name.</item>
/// <item>KEEL050 / KEEL051: <c>RelationSemantic</c> / <c>InverseSemantic</c> that is not a semantic id, or a CURIE with an unknown prefix.</item>
/// </list>
/// </summary>
internal static class RelationParser
{
    private const int MaxNameLength = 64;

    /// <summary>The relation arguments of the member's [Reference&lt;T&gt;]; null when none was given.</summary>
    public static RelationModel? ForReference(IPropertySymbol p)
    {
        foreach (var a in p.GetAttributes())
            if (a.AttributeClass is { IsGenericType: true } c && c.OriginalDefinition.ToDisplayString() == KnownNames.ReferenceAttributeDefinition)
                return Read(a);
        return null;
    }

    /// <summary>The relation arguments of a [Reference&lt;T&gt;] / [ManyToMany&lt;T&gt;]; null when none was given.</summary>
    public static RelationModel? Read(AttributeData a)
    {
        var name = a.GetNamedString("Relation");
        var inverse = a.GetNamedString("Inverse");
        var caption = a.GetNamedString("RelationCaption");
        var inverseCaption = a.GetNamedString("InverseCaption");
        var transitive = a.GetNamedBool("Transitive", false);
        var containment = a.GetNamedBool("Containment", false);
        var semantic = a.GetNamedString("RelationSemantic");
        var inverseSemantic = a.GetNamedString("InverseSemantic");
        return name is null && inverse is null && caption is null && inverseCaption is null && !transitive && !containment
            && semantic is null && inverseSemantic is null
            ? null
            : new RelationModel(name, inverse, caption, inverseCaption, transitive, containment, semantic, inverseSemantic);
    }

    public static void Validate(INamedTypeSymbol type, List<MemberModel> members, List<CollectionModel> collections, int hierarchyParent,
        LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        var local = new Dictionary<string, string>(StringComparer.Ordinal);
        var inverse = new Dictionary<(string Target, string Name), string>();
        Dictionary<string, string>? prefixes = null;
        RelationModel? Classified(string source, RelationModel? r)
        {
            if (r is null || r.Excluded || (r.RawSemantic is null && r.RawInverseSemantic is null)) return r;
            prefixes ??= SemanticParser.Prefixes(type.ContainingAssembly);
            SemanticIdModel? Id(string? raw)
            {
                if (raw is null) return null;
                var parsed = SemanticIdSyntax.Classify(raw, prefixes);
                if (parsed.Ok) return new SemanticIdModel(parsed.Value!, parsed.Scheme);
                diagnostics.Add(parsed.UnknownPrefix is { } prefix
                    ? DiagnosticInfo.Create(KeelDiagnostics.UnknownVocabularyPrefix, location, raw, type.Name + "." + source, prefix)
                    : DiagnosticInfo.Create(KeelDiagnostics.InvalidSemanticId, location, raw, type.Name + "." + source, parsed.Error ?? "invalid"));
                return null;
            }
            return r with { Semantic = Id(r.RawSemantic), InverseSemantic = Id(r.RawInverseSemantic) };
        }
        void Check(string source, string target, bool self, RelationModel? r)
        {
            if (r is null) return;
            void Fail(string why) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidRelation, location, type.Name, source, why));
            if (r.Excluded)
            {
                if (r.Inverse is not null || r.Caption is not null || r.InverseCaption is not null || r.Transitive || r.Containment
                    || r.RawSemantic is not null || r.RawInverseSemantic is not null)
                    Fail("Relation = \"\" excludes it from the graph; remove Inverse, captions, semantic ids, Transitive and Containment");
                return;
            }
            foreach (var n in new[] { r.Name, r.Inverse })
                if (n is not null && !IsValidName(n))
                    diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidRelationName, location, type.Name, source, n));
            if (r.Transitive && !self)
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidTransitiveRelation, location, type.Name, source, target));
            if (self && r.Name is not null && r.Name == r.Inverse) Fail($"a relation of '{type.Name}' to itself needs different names for its two ends");
            // Names living on this class: forward names, plus the inverse names of relations to itself.
            foreach (var n in new[] { r.Name, self ? r.Inverse : null })
            {
                if (n is null) continue;
                if (local.TryGetValue(n, out var other))
                    diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.DuplicateRelationName, location, type.Name, n, other + " and " + source));
                else local[n] = source;
            }
            if (!self && r.Inverse is { } inv)
            {
                if (inverse.TryGetValue((target, inv), out var other))
                    diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.DuplicateRelationName, location, target, inv, other + " and " + source));
                else inverse[(target, inv)] = source;
            }
        }

        for (var i = 0; i < members.Count; i++)
            if (members[i].IsReference) members[i] = members[i] with { Relation = Classified(members[i].Name, members[i].Relation) };
        for (var i = 0; i < collections.Count; i++)
            if (collections[i].Kind == 2) collections[i] = collections[i] with { Relation = Classified(collections[i].Name, collections[i].Relation) };
        foreach (var m in members)
        {
            if (!m.IsReference) continue;
            var self = m.ReferenceModule is null && m.ReferenceClass == type.Name;
            if (m.Relation is { Excluded: true } && m.Index == hierarchyParent)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidRelation, location, type.Name, m.Name,
                    "the parent of a [Hierarchy] is always the tree relation; it cannot be excluded"));
                continue;
            }
            Check(m.Name, (m.ReferenceModule is null ? "" : m.ReferenceModule + ".") + m.ReferenceClass, self, m.Relation);
        }
        foreach (var c in collections)
        {
            if (c.Kind != 2) continue;
            Check(c.Name, (c.ElementModule is null ? "" : c.ElementModule + ".") + c.ElementClass, c.ElementModule is null && c.ElementClass == type.Name,
                c.Relation);
        }
    }

    /// <summary>1–64 ASCII letters, digits or underscores, starting with a letter.</summary>
    public static bool IsValidName(string name)
    {
        if (name.Length is 0 or > MaxNameLength || !IsAsciiLetter(name[0])) return false;
        foreach (var ch in name)
            if (!IsAsciiLetter(ch) && ch is not (>= '0' and <= '9') && ch != '_') return false;
        return true;
    }

    private static bool IsAsciiLetter(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    /// <summary><c>Relation = new RelationDeclaration { .. },</c> inside a member / collection descriptor initializer.</summary>
    public static void Emit(SourceBuilder w, RelationModel? r)
    {
        if (r is null) return;
        var parts = new List<string>();
        if (r.Name is not null) parts.Add("Name = " + Literal(r.Name));
        if (r.Inverse is not null) parts.Add("Inverse = " + Literal(r.Inverse));
        if (r.Caption is not null) parts.Add("Caption = " + Literal(r.Caption));
        if (r.InverseCaption is not null) parts.Add("InverseCaption = " + Literal(r.InverseCaption));
        if (r.Transitive) parts.Add("Transitive = true");
        if (r.Containment) parts.Add("Containment = true");
        if (r.Semantic is { } semantic) parts.Add("Semantic = " + SemanticEmitter.Descriptor(new SemanticModel(new[] { semantic }.ToEquatableArray())));
        if (r.InverseSemantic is { } inverseSemantic)
            parts.Add("InverseSemantic = " + SemanticEmitter.Descriptor(new SemanticModel(new[] { inverseSemantic }.ToEquatableArray())));
        w.Line("Relation = new global::Keel.Metadata.RelationDeclaration { " + string.Join(", ", parts) + " },");
    }
}
