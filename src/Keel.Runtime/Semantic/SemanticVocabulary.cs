using Keel.Metadata;

namespace Keel.Runtime.Semantic;

/// <summary>
/// The IRIs of a model (one rule set for the JSON-LD context, ld+json objects, SHACL, SKOS and Turtle, so they always agree):
/// <list type="bullet">
/// <item>class of an entity: its IRI <see cref="SemanticAttribute"/> primary id, else <c>{vocabulary}{EntityId}</c>;</item>
/// <item>property of a member: its IRI primary id, else <c>{vocabulary}{MemberId}</c> (<c>Module.Entity.Member</c>);</item>
/// <item>property of a collection: <c>{vocabulary}{CollectionId}</c>;</item>
/// <item>SKOS concept scheme of an enum: <c>{vocabulary}{EnumType}</c>; concept of a value: <c>{scheme}.{Value}</c> (always minted; semantic
/// ids of the value are <c>skos:exactMatch</c> / <c>dcterms:identifier</c>);</item>
/// <item>an object: <c>{base IRI with {tenant}}{EntityId}/{id}</c> (<see cref="InstanceIri"/>).</item>
/// </list>
/// </summary>
public sealed class SemanticVocabulary
{
    public const string DefaultVocabularyIri = "urn:keel:vocab:";
    public const string DefaultBaseIri = "urn:keel:{tenant}:";
    public const string TenantPlaceholder = "{tenant}";

    /// <summary>Prefixes every export declares (Turtle <c>@prefix</c>, JSON-LD context terms).</summary>
    public static readonly IReadOnlyList<VocabularyPrefix> BuiltIn =
    [
        new("rdf", "http://www.w3.org/1999/02/22-rdf-syntax-ns#"),
        new("rdfs", "http://www.w3.org/2000/01/rdf-schema#"),
        new("xsd", "http://www.w3.org/2001/XMLSchema#"),
        new("owl", "http://www.w3.org/2002/07/owl#"),
        new("sh", "http://www.w3.org/ns/shacl#"),
        new("skos", "http://www.w3.org/2004/02/skos/core#"),
        new("dcterms", "http://purl.org/dc/terms/"),
        new("schema", "https://schema.org/"),
        new("qudt", "http://qudt.org/schema/qudt/"),
        new("unit", "http://qudt.org/vocab/unit/"),
        new("quantitykind", "http://qudt.org/vocab/quantitykind/"),
    ];

    public SemanticVocabulary(ModelRegistry registry, string vocabularyIri = DefaultVocabularyIri)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (IriSyntax.Error(vocabularyIri) is { } error) throw new ArgumentException($"Vocabulary IRI '{vocabularyIri}': {error}.", nameof(vocabularyIri));
        Registry = registry;
        VocabularyIri = vocabularyIri;
        var prefixes = new List<VocabularyPrefix>(BuiltIn);
        foreach (var p in registry.Modules.SelectMany(m => m.Vocabularies))
            if (!prefixes.Exists(x => x.Prefix == p.Prefix) && p.Prefix != "keel") prefixes.Add(p);
        Prefixes = prefixes;
        var enums = new List<EnumScheme>();
        foreach (var e in registry.Entities)
            foreach (var m in e.Members.Where(m => m.EnumValues.Count > 0))
            {
                var key = EnumKey(m);
                if (enums.Find(x => x.Key == key) is { } existing) existing.Members.Add((e, m));
                else enums.Add(new EnumScheme(key, vocabularyIri + key, [(e, m)]));
            }
        Enums = enums;
    }

    public ModelRegistry Registry { get; }
    public string VocabularyIri { get; }
    /// <summary>Built-in prefixes, then the modules' <see cref="VocabularyPrefix"/> declarations (first declaration of a prefix wins).</summary>
    public IReadOnlyList<VocabularyPrefix> Prefixes { get; }
    /// <summary>The enums of stored members (one scheme per enum type), model order.</summary>
    public IReadOnlyList<EnumScheme> Enums { get; }

    public string ClassIri(EntityDescriptor e) => e.Semantic?.Iri ?? VocabularyIri + e.Id;

    public string PropertyIri(MemberDescriptor m) => m.Semantic?.Iri ?? VocabularyIri + m.Id;

    public string CollectionIri(CollectionDescriptor c) => VocabularyIri + c.Id;

    public EnumScheme SchemeOf(MemberDescriptor m)
    {
        var key = EnumKey(m);
        return Enums.FirstOrDefault(s => s.Key == key) ?? new EnumScheme(key, VocabularyIri + key, []);
    }

    public string ConceptIri(MemberDescriptor m, EnumValue v) => SchemeOf(m).Iri + "." + v.Name;

    /// <summary>The enum type of a member (<see cref="MemberDescriptor.ClrType"/> without <c>?</c>), else the member id.</summary>
    public static string EnumKey(MemberDescriptor m) =>
        m.ClrType is { Length: > 0 } clr && !clr.Contains('<') ? clr.TrimEnd('?').Replace("global::", "", StringComparison.Ordinal) : m.Id;

    /// <summary>The IRI of one object: <paramref name="baseIri"/> with <c>{tenant}</c> replaced, then <c>{EntityId}/{id}</c>.</summary>
    public static string InstanceIri(string baseIri, Guid tenant, string entityId, Guid id) =>
        baseIri.Replace(TenantPlaceholder, tenant.ToString("D"), StringComparison.Ordinal) + entityId + "/" + id.ToString("D");

    /// <summary>Null when <paramref name="baseIri"/> is a valid per-tenant base IRI, else the reason: it must contain <c>{tenant}</c>
    /// exactly once (objects of two tenants never share an IRI), be an absolute IRI once filled in and end with ':', '/' or '#'.</summary>
    public static string? BaseIriError(string? baseIri)
    {
        if (baseIri is not { Length: > 0 and <= 200 }) return "it must be 1..200 characters";
        var first = baseIri.IndexOf(TenantPlaceholder, StringComparison.Ordinal);
        if (first < 0 || baseIri.IndexOf(TenantPlaceholder, first + 1, StringComparison.Ordinal) >= 0)
            return "it must contain {tenant} exactly once";
        var filled = baseIri.Replace(TenantPlaceholder, Guid.Empty.ToString("D"), StringComparison.Ordinal);
        if (IriSyntax.Error(filled + "x") is { } error) return error;
        return baseIri[^1] is ':' or '/' or '#' ? null : "it must end with ':', '/' or '#'";
    }

    /// <summary>Null when <paramref name="iri"/> is a valid vocabulary IRI (absolute, ends with ':', '/' or '#'), else the reason.</summary>
    public static string? VocabularyIriError(string? iri)
    {
        if (iri is null) return "it is missing";
        if (IriSyntax.Error(iri + "x") is { } error) return error;
        return iri[^1] is ':' or '/' or '#' ? null : "it must end with ':', '/' or '#'";
    }

    /// <summary>The XSD datatype IRI of a scalar member, null for references and enums (nodes) and JSON.</summary>
    public static string? XsdType(MemberDescriptor m) => m.ReferenceEntityId is not null ? null : m.DataType switch
    {
        DataType.String or DataType.Guid => Xsd + "string",
        DataType.Int32 => Xsd + "int",
        DataType.Int64 => Xsd + "long",
        DataType.Decimal => Xsd + "decimal",
        DataType.Double => Xsd + "double",
        DataType.Boolean => Xsd + "boolean",
        DataType.DateTime => Xsd + "dateTime",
        DataType.Date => Xsd + "date",
        _ => null,
    };

    public const string Xsd = "http://www.w3.org/2001/XMLSchema#";
    public const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    public const string Rdfs = "http://www.w3.org/2000/01/rdf-schema#";
    public const string Skos = "http://www.w3.org/2004/02/skos/core#";
    public const string Sh = "http://www.w3.org/ns/shacl#";
    public const string Owl = "http://www.w3.org/2002/07/owl#";
    public const string Dcterms = "http://purl.org/dc/terms/";
    public const string Qudt = "http://qudt.org/schema/qudt/";
}

/// <summary>One enum type of the model: its key (CLR type), scheme IRI and the members using it (model order).</summary>
public sealed record EnumScheme(string Key, string Iri, List<(EntityDescriptor Entity, MemberDescriptor Member)> Members)
{
    /// <summary>The enum's values (from the first member).</summary>
    public IReadOnlyList<EnumValue> Values => Members.Count > 0 ? Members[0].Member.EnumValues : [];

    /// <summary>The simple type name (<c>ProductStatus</c>).</summary>
    public string Name => Key[(Key.LastIndexOf('.') + 1)..];
}
