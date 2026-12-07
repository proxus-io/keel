namespace Keel.Metadata;

/// <summary>How many objects each side of a relation may have (seen from the source).</summary>
public enum RelationCardinality : byte
{
    /// <summary>A reference: each source object points at zero or one target; a target is pointed at by many sources.</summary>
    ManyToOne,
    /// <summary>Reserved for edges declared from the "one" side (the inverse end of a <see cref="ManyToOne"/> reports it).</summary>
    OneToMany,
    /// <summary>A many-to-many link table.</summary>
    ManyToMany,
}

/// <summary>Where the edges of a relation come from. Edges are always derived from existing structure, never stored twice.</summary>
public enum RelationStorage : byte
{
    /// <summary>A reference member (foreign key) of the source entity.</summary>
    Reference,
    /// <summary>The link table of a many-to-many collection of the source entity.</summary>
    Link,
    /// <summary>The parent reference of a tree entity (<see cref="HierarchyAttribute"/>): parent / children, transitive containment.</summary>
    Tree,
}

/// <summary>The direction an end of a relation is traversed in.</summary>
public enum RelationDirection : byte
{
    /// <summary>Source → target (e.g. Machine <c>partOf</c> Line).</summary>
    Forward,
    /// <summary>Target → source (e.g. Line <c>hasPart</c> Machine).</summary>
    Inverse,
}

/// <summary>
/// What the model declared about one relation (named arguments of <see cref="ReferenceAttribute{TTarget}"/> /
/// <see cref="ManyToManyAttribute{TTarget}"/>), generated only when something was declared. Null <see cref="Name"/> = the default name;
/// <c>""</c> = excluded (the reference or link is not a relation of the graph).
/// </summary>
public sealed class RelationDeclaration
{
    public string? Name { get; init; }
    public string? Inverse { get; init; }
    public string? Caption { get; init; }
    public string? InverseCaption { get; init; }
    public bool Transitive { get; init; }
    public bool Containment { get; init; }
    /// <summary>Semantic id of the forward end (<c>RelationSemantic</c>, CURIEs expanded by the generator).</summary>
    public SemanticDescriptor? Semantic { get; init; }
    /// <summary>Semantic id of the inverse end (<c>InverseSemantic</c>).</summary>
    public SemanticDescriptor? InverseSemantic { get; init; }

    /// <summary><c>Relation = ""</c>: not part of the graph.</summary>
    public bool Excluded => Name is { Length: 0 };
}

/// <summary>
/// A typed edge kind of the knowledge graph, derived from the model by <see cref="ModelRegistry"/> (never built by reflection): every
/// reference member, many-to-many collection and tree parent is a relation unless excluded (<c>Relation = ""</c>). Ends are addressed by
/// name per entity: <see cref="Name"/> on the source, <see cref="InverseName"/> on the target (unique per entity).
/// </summary>
public sealed class RelationDescriptor
{
    /// <summary>Stable id: <c>{SourceEntityId}.{Name}</c>.</summary>
    public required string Id { get; init; }
    /// <summary>Name of the forward end (on the source entity), e.g. <c>partOf</c>.</summary>
    public required string Name { get; init; }
    /// <summary>Name of the inverse end (on the target entity), e.g. <c>hasPart</c>.</summary>
    public required string InverseName { get; init; }
    public required string Caption { get; init; }
    public required string InverseCaption { get; init; }
    public required string SourceEntityId { get; init; }
    public required string TargetEntityId { get; init; }
    public required RelationCardinality Cardinality { get; init; }
    public required RelationStorage Storage { get; init; }
    /// <summary><see cref="RelationStorage.Reference"/> / <see cref="RelationStorage.Tree"/>: the source's reference member.</summary>
    public MemberDescriptor? Member { get; init; }
    /// <summary><see cref="RelationStorage.Link"/>: the source's many-to-many collection.</summary>
    public CollectionDescriptor? Collection { get; init; }
    /// <summary>The relation may be followed repeatedly (only self relations; trees always are).</summary>
    public bool Transitive { get; init; }
    /// <summary>The source is a part of the target (partOf-like).</summary>
    public bool Containment { get; init; }
    /// <summary>True when neither name was declared (derived from the member / collection name).</summary>
    public bool IsDefault { get; init; }
    /// <summary>Semantic id of the forward end (exports: the relation's <c>owl:ObjectProperty</c> IRI when it is an IRI); null = none.</summary>
    public SemanticDescriptor? Semantic { get; init; }
    /// <summary>Semantic id of the inverse end; null = none.</summary>
    public SemanticDescriptor? InverseSemantic { get; init; }

    public LinkTableDescriptor? Link => Collection?.Link;
    public bool IsSelf => string.Equals(SourceEntityId, TargetEntityId, StringComparison.Ordinal);

    /// <summary>The end of this relation in <paramref name="direction"/>.</summary>
    public RelationEnd End(RelationDirection direction) => new(this, direction);

    public override string ToString() => Id;
}

/// <summary>One traversable end of a relation as seen from <see cref="FromEntityId"/>.</summary>
public readonly record struct RelationEnd(RelationDescriptor Relation, RelationDirection Direction)
{
    public bool IsForward => Direction == RelationDirection.Forward;
    /// <summary>Name of the end on <see cref="FromEntityId"/> (unique there).</summary>
    public string Name => IsForward ? Relation.Name : Relation.InverseName;
    public string Caption => IsForward ? Relation.Caption : Relation.InverseCaption;
    /// <summary>Semantic id of this end, or null.</summary>
    public SemanticDescriptor? Semantic => IsForward ? Relation.Semantic : Relation.InverseSemantic;
    public string FromEntityId => IsForward ? Relation.SourceEntityId : Relation.TargetEntityId;
    public string ToEntityId => IsForward ? Relation.TargetEntityId : Relation.SourceEntityId;
    /// <summary>At most one neighbor per object (a reference followed forward).</summary>
    public bool IsSingle => IsForward && Relation.Cardinality == RelationCardinality.ManyToOne;
    public RelationEnd Reverse => new(Relation, IsForward ? RelationDirection.Inverse : RelationDirection.Forward);

    public override string ToString() => FromEntityId + "." + Name;
}
