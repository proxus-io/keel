namespace Keel.Metadata;

/// <summary>The form of a <see cref="SemanticIdDescriptor"/> (detected by the generator).</summary>
public enum SemanticScheme
{
    /// <summary>An absolute IRI (CURIEs are expanded at build time).</summary>
    Iri,
    /// <summary>An International Registration Data Identifier (ISO 29002-5), e.g. ECLASS <c>0173-1#02-AAO677#002</c>.</summary>
    Irdi,
    /// <summary>An OPC UA NodeId in its string form (<c>nsu=...;i=...</c>, <c>ns=2;s=...</c>).</summary>
    OpcUaNodeId,
    /// <summary>An IRI in the QUDT namespace (<c>http://qudt.org/...</c>).</summary>
    Qudt,
    /// <summary>Anything else (hand-built descriptors only; the generator rejects unknown forms).</summary>
    Other,
}

/// <summary>One semantic id: its value (IRIs always expanded, never a CURIE) and scheme.</summary>
public sealed record SemanticIdDescriptor(string Value, SemanticScheme Scheme)
{
    /// <summary>Is <see cref="Value"/> an absolute IRI (usable as an RDF node)?</summary>
    public bool IsIri => Scheme is SemanticScheme.Iri or SemanticScheme.Qudt;
}

/// <summary>
/// The semantic identity of a model element (<see cref="SemanticAttribute"/>): an entity, a member, an enum value — and, later, a relation.
/// </summary>
public sealed class SemanticDescriptor
{
    public required SemanticIdDescriptor Primary { get; init; }
    /// <summary>Supplemental ids (<see cref="SemanticAttribute.Also"/>), in declaration order.</summary>
    public IReadOnlyList<SemanticIdDescriptor> Also { get; init; } = [];

    /// <summary>The primary id when it is an IRI (then it is the element's RDF IRI), else null.</summary>
    public string? Iri => Primary.IsIri ? Primary.Value : null;

    /// <summary>Primary first, then <see cref="Also"/>.</summary>
    public IEnumerable<SemanticIdDescriptor> All
    {
        get
        {
            yield return Primary;
            foreach (var a in Also) yield return a;
        }
    }
}

/// <summary>
/// Unit semantics of a numeric member (<see cref="MemberAttribute.QuantityKind"/>, <see cref="MemberAttribute.UnitIri"/>,
/// <see cref="MemberAttribute.Ucum"/>), next to the display symbol <see cref="MemberDescriptor.Unit"/>. IRIs are expanded.
/// </summary>
public sealed class QuantityDescriptor
{
    /// <summary>QUDT quantity kind IRI, e.g. <c>http://qudt.org/vocab/quantitykind/Temperature</c>.</summary>
    public string? QuantityKind { get; init; }
    /// <summary>Unit IRI (normally QUDT), e.g. <c>http://qudt.org/vocab/unit/DEG_C</c>.</summary>
    public string? UnitIri { get; init; }
    /// <summary>UCUM code (case sensitive), e.g. <c>Cel</c>.</summary>
    public string? Ucum { get; init; }
}

/// <summary>A vocabulary prefix of a module (<see cref="KeelVocabularyAttribute"/>).</summary>
public sealed record VocabularyPrefix(string Prefix, string Iri);

public sealed partial class MemberDescriptor
{
    /// <summary><see cref="SemanticAttribute"/> of the member; null = none.</summary>
    public SemanticDescriptor? Semantic { get; init; }
    /// <summary>Unit semantics (quantity kind, unit IRI, UCUM code); null = none.</summary>
    public QuantityDescriptor? Quantity { get; init; }
}

public sealed partial class EntityDescriptor
{
    /// <summary><see cref="SemanticAttribute"/> of the entity class; null = none.</summary>
    public SemanticDescriptor? Semantic { get; init; }
}

public sealed partial record EnumValue
{
    /// <summary><see cref="SemanticAttribute"/> of the enum field; null = none.</summary>
    public SemanticDescriptor? Semantic { get; init; }
}
