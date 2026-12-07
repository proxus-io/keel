namespace Keel.Metadata;

public enum CollectionKind : byte
{
    /// <summary>One-to-many association: elements reference the owner through <see cref="CollectionDescriptor.InverseMember"/>.</summary>
    OneToMany,
    /// <summary>One-to-many whose elements are parts of the owner (saved and deleted with it).</summary>
    Aggregated,
    /// <summary>Many-to-many association through a link table (<see cref="CollectionDescriptor.Link"/>).</summary>
    ManyToMany,
}

/// <summary>The hidden link table of a many-to-many collection: <c>(tenant_id, owner column, target column)</c>, all keys.</summary>
public sealed class LinkTableDescriptor
{
    /// <summary>Unquoted, already-validated schema name (the owner's schema).</summary>
    public required string Schema { get; init; }
    /// <summary>Unquoted, already-validated table name.</summary>
    public required string Table { get; init; }
    /// <summary>Column holding the owner's key (e.g. <c>product_id</c>).</summary>
    public required string OwnerColumn { get; init; }
    /// <summary>Column holding the target's key (e.g. <c>tag_id</c>).</summary>
    public required string TargetColumn { get; init; }
}

/// <summary>Compile-time generated description of a collection (<see cref="CollectionAttribute{TElement}"/>,
/// <see cref="ManyToManyAttribute{TTarget}"/>). Never built by reflection.</summary>
public sealed class CollectionDescriptor
{
    /// <summary>Stable id: <c>{Module}.{Entity}.{Name}</c>.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Caption { get; init; }
    public required CollectionKind Kind { get; init; }
    /// <summary>Entity id of the element (child or many-to-many target).</summary>
    public required string ElementEntityId { get; init; }
    /// <summary>One-to-many / aggregated: the element's reference member pointing at the owner (e.g. <c>ProductId</c>).</summary>
    public string? InverseMember { get; init; }
    /// <summary>Many-to-many: the link table.</summary>
    public LinkTableDescriptor? Link { get; init; }
    public int Order { get; init; }
    /// <summary>Many-to-many: the declared relation (<c>[ManyToMany&lt;T&gt;(Relation = ..)]</c>); null = the default relation.</summary>
    public RelationDeclaration? Relation { get; init; }

    public bool IsManyToMany => Kind == CollectionKind.ManyToMany;
    public bool IsAggregated => Kind == CollectionKind.Aggregated;

    public override string ToString() => Id;
}

/// <summary>Untyped handle of a generated collection (<c>Product.Collections.Movements</c>).</summary>
public class CollectionHandle(string ownerEntityId, string name, string elementEntityId, CollectionKind kind, string? inverseMember)
{
    public string OwnerEntityId { get; } = ownerEntityId;
    public string Name { get; } = name;
    public string ElementEntityId { get; } = elementEntityId;
    public CollectionKind Kind { get; } = kind;
    /// <summary>The element's reference member pointing at the owner; null for many-to-many.</summary>
    public string? InverseMember { get; } = inverseMember;
    /// <summary>Stable id: <c>{Module}.{Entity}.{Name}</c>.</summary>
    public string Id => OwnerEntityId + "." + Name;

    public override string ToString() => Id;
}

/// <summary>Typed handle of a generated collection: <c>session.LoadCollectionAsync(product, Product.Collections.Movements)</c>.</summary>
public sealed class CollectionHandle<TOwner, TElement>(string ownerEntityId, string name, string elementEntityId, CollectionKind kind,
    string? inverseMember) : CollectionHandle(ownerEntityId, name, elementEntityId, kind, inverseMember)
    where TOwner : class
    where TElement : class;
