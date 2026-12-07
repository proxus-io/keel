using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// [Semantic] on an entity class, its mapped members and the fields of their enum types, and the unit semantics of [Member]
/// (<c>QuantityKind</c>, <c>UnitIri</c>, <c>Ucum</c>). Problems:
/// <list type="bullet">
/// <item>KEEL050: an id that is not an IRI, CURIE, IRDI or OPC UA NodeId; a unit IRI / quantity kind that is not an IRI;</item>
/// <item>KEEL051: a CURIE with an undeclared prefix;</item>
/// <item>KEEL052: one id twice in a declaration, two members (or two values of one enum) with the same id;</item>
/// <item>KEEL053: [Semantic] on a parameters object or a non-stored property, unit semantics on a non-numeric member, an invalid UCUM code,
/// an invalid <c>[assembly: KeelVocabulary]</c> (reported by <see cref="VocabularyParser"/>).</item>
/// </list>
/// </summary>
internal static class SemanticParser
{
    /// <summary>Built-in prefixes plus the valid <c>[assembly: KeelVocabulary]</c> declarations of <paramref name="assembly"/>.</summary>
    public static Dictionary<string, string> Prefixes(IAssemblySymbol assembly)
    {
        var prefixes = new Dictionary<string, string>(SemanticIdSyntax.BuiltIn, StringComparer.Ordinal);
        foreach (var a in assembly.FindAttributes(KnownNames.KeelVocabularyAttribute))
        {
            var (prefix, iri) = (a.GetConstructorString(0), a.GetConstructorString(1));
            if (SemanticIdSyntax.VocabularyError(prefix, iri) is null && !prefixes.ContainsKey(prefix!)) prefixes[prefix!] = iri!;
        }
        return prefixes;
    }

    /// <summary>Sets <see cref="MemberModel.Semantic"/>, <see cref="MemberModel.Quantity"/> and enum value semantics in
    /// <paramref name="members"/>; returns the class's own [Semantic] (null when absent or invalid).</summary>
    public static SemanticModel? Apply(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, LocationInfo? location,
        List<DiagnosticInfo> diagnostics)
    {
        var owner = type.Name;
        var properties = TypeHierarchy.Mapped(type);
        foreach (var p in type.GetMembers().OfType<IPropertySymbol>())
            if (!MemberParser.IsMapped(p) && p.HasAttribute(KnownNames.SemanticAttribute))
                Invalid(LocationInfo.From(p), $"[Semantic] applies to stored get/set properties, not to '{p.Name}'");
        if (kind == ModelKind.Parameters)
        {
            if (type.HasAttribute(KnownNames.SemanticAttribute) || properties.Any(p => p.HasAttribute(KnownNames.SemanticAttribute)))
                Invalid(location, "[Semantic] applies to [Entity] and [Telemetry] classes, not to parameters objects");
            return null;
        }

        var prefixes = Prefixes(type.ContainingAssembly);
        var classAttribute = type.FindAttribute(KnownNames.SemanticAttribute);
        var entity = classAttribute is null ? null : Parse(classAttribute, owner, prefixes, location, diagnostics);
        var used = new Dictionary<string, string>(StringComparer.Ordinal);
        var enums = new Dictionary<string, EquatableArray<EnumValueModel>>(StringComparer.Ordinal);
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (properties.Find(p => p.Name == m.Name) is not { } property) continue;
            var display = owner + "." + m.Name;
            var memberLocation = LocationInfo.From(property) ?? location;
            var attribute = property.FindAttribute(KnownNames.SemanticAttribute);
            var semantic = attribute is null ? null : Parse(attribute, display, prefixes, memberLocation, diagnostics);
            if (semantic is not null)
                foreach (var id in semantic.Ids)
                {
                    if (used.TryGetValue(id.Value, out var other))
                        diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.DuplicateSemanticId, memberLocation, id.Value, owner,
                            $"members '{other}' and '{m.Name}'"));
                    else used[id.Value] = m.Name;
                }
            var quantity = ParseQuantity(property, m, display, prefixes, memberLocation, diagnostics);
            var values = m.EnumValues;
            if (m.Kind == ClrKind.Enum && !m.EnumValues.IsEmpty && EnumType(property) is { } enumType)
            {
                if (!enums.TryGetValue(m.TypeName, out values))
                    enums[m.TypeName] = values = EnumValues(enumType, m.EnumValues, prefixes, memberLocation, diagnostics);
            }
            members[i] = m with { Semantic = semantic, Quantity = quantity, EnumValues = values };
        }
        return entity;

        void Invalid(LocationInfo? at, string why) =>
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidSemanticDeclaration, at ?? location, owner, why));
    }

    private static INamedTypeSymbol? EnumType(IPropertySymbol p) =>
        (p.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : p.Type) as INamedTypeSymbol;

    private static EquatableArray<EnumValueModel> EnumValues(INamedTypeSymbol enumType, EquatableArray<EnumValueModel> values,
        Dictionary<string, string> prefixes, LocationInfo? fallback, List<DiagnosticInfo> diagnostics)
    {
        var used = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<EnumValueModel>(values.Count);
        foreach (var v in values)
        {
            var field = enumType.GetMembers(v.Name).OfType<IFieldSymbol>().FirstOrDefault();
            var attribute = field?.FindAttribute(KnownNames.SemanticAttribute);
            if (attribute is null)
            {
                result.Add(v);
                continue;
            }
            var at = LocationInfo.From(attribute) ?? fallback;
            var semantic = Parse(attribute, enumType.Name + "." + v.Name, prefixes, at, diagnostics);
            if (semantic is not null)
            {
                if (used.TryGetValue(semantic.Ids[0].Value, out var other))
                    diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.DuplicateSemanticId, at, semantic.Ids[0].Value, enumType.Name,
                        $"values '{other}' and '{v.Name}'"));
                else used[semantic.Ids[0].Value] = v.Name;
            }
            result.Add(v with { Semantic = semantic });
        }
        return result.ToEquatableArray();
    }

    /// <summary>One [Semantic]: every id classified (KEEL050/051) and distinct (KEEL052); null on any problem.</summary>
    private static SemanticModel? Parse(AttributeData attribute, string display, IReadOnlyDictionary<string, string> prefixes,
        LocationInfo? fallback, List<DiagnosticInfo> diagnostics)
    {
        var at = LocationInfo.From(attribute) ?? fallback;
        var raw = new List<string?> { attribute.GetConstructorString(0) };
        raw.AddRange(attribute.GetNamedStringArray("Also"));
        var ids = new List<SemanticIdModel>();
        var ok = true;
        foreach (var r in raw)
        {
            if (Classify(r, display, prefixes, at, diagnostics) is not { } id)
            {
                ok = false;
                continue;
            }
            if (ids.Exists(x => x.Value == id.Value))
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.DuplicateSemanticId, at, id.Value, display, "listed twice in one [Semantic]"));
                ok = false;
                continue;
            }
            ids.Add(id);
        }
        return ok ? new SemanticModel(ids.ToEquatableArray()) : null;
    }

    private static SemanticIdModel? Classify(string? raw, string display, IReadOnlyDictionary<string, string> prefixes, LocationInfo? at,
        List<DiagnosticInfo> diagnostics)
    {
        var parsed = SemanticIdSyntax.Classify(raw, prefixes);
        if (parsed.Ok) return new SemanticIdModel(parsed.Value!, parsed.Scheme);
        diagnostics.Add(parsed.UnknownPrefix is { } prefix
            ? DiagnosticInfo.Create(KeelDiagnostics.UnknownVocabularyPrefix, at, raw ?? "", display, prefix)
            : DiagnosticInfo.Create(KeelDiagnostics.InvalidSemanticId, at, raw ?? "", display, parsed.Error ?? "invalid"));
        return null;
    }

    /// <summary>[Member(QuantityKind, UnitIri, Ucum)]: numeric members only; the IRIs must be IRIs (or CURIEs of IRIs).</summary>
    private static QuantityModel? ParseQuantity(IPropertySymbol p, MemberModel m, string display, IReadOnlyDictionary<string, string> prefixes,
        LocationInfo? at, List<DiagnosticInfo> diagnostics)
    {
        var member = p.FindAttribute(KnownNames.MemberAttribute);
        if (member is null) return null;
        var (kind, unit, ucum) = (member.GetNamedString("QuantityKind"), member.GetNamedString("UnitIri"), member.GetNamedString("Ucum"));
        if (kind is null && unit is null && ucum is null) return null;
        if (m.Kind is not (ClrKind.Int32 or ClrKind.Int64 or ClrKind.Decimal or ClrKind.Double))
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidSemanticDeclaration, at, display,
                "QuantityKind, UnitIri and Ucum apply to numeric members (int, long, decimal, double)"));
            return null;
        }
        if (ucum is not null && !SemanticIdSyntax.IsUcum(ucum))
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidSemanticDeclaration, at, display,
                $"Ucum '{ucum}' must be 1..32 printable ASCII characters without spaces"));
            return null;
        }
        var ok = true;
        string? Iri(string? raw)
        {
            if (raw is null) return null;
            if (Classify(raw, display, prefixes, at, diagnostics) is not { } id)
            {
                ok = false;
                return null;
            }
            if (id.Scheme is SemanticSchemes.Iri or SemanticSchemes.Qudt) return id.Value;
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidSemanticId, at, raw, display, "a unit or quantity kind must be an IRI or CURIE"));
            ok = false;
            return null;
        }
        var quantity = new QuantityModel(Iri(kind), Iri(unit), ucum);
        return ok ? quantity : null;
    }
}
