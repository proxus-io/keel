namespace Keel;

/// <summary>What deleting a referenced object does to the objects that reference it (<see cref="ReferenceAttribute{TTarget}.OnDelete"/>).</summary>
public enum DeleteBehavior : byte
{
    /// <summary>The delete fails (400) while referencing objects exist. The message names the referencing type only, never an object.</summary>
    Restrict,
    /// <summary>The reference of every referencing object is set to null (the member must be nullable). The caller must be allowed to
    /// write each of them (403 and full rollback otherwise); their entity logic runs.</summary>
    SetNull,
    /// <summary>Every referencing object is deleted too (recursively). The caller must be allowed to delete each of them (403 and full
    /// rollback otherwise); their OnDeleting logic runs and may veto.</summary>
    Cascade,
}

/// <summary>
/// Declares a one-to-many collection on the parent (XAF association): the objects of <typeparamref name="TElement"/> whose
/// <c>[Reference&lt;Parent&gt;]</c> member <see cref="Inverse"/> points at this object.
/// <code>
/// [Entity]
/// [Collection&lt;StockMovement&gt;(nameof(StockMovement.ProductId), Name = "Movements")]
/// public sealed partial class Product { ... }
/// </code>
/// The declaration is class-level on purpose: entities stay plain snapshot objects (no lazy-loading collection properties, no proxies,
/// no hidden N+1 queries). The generator validates the inverse reference at build time and emits <c>Product.Collections.Movements</c>,
/// a typed handle for <c>session.LoadCollectionAsync(product, Product.Collections.Movements)</c>, criteria and role helpers. Stable id:
/// <c>{Module}.{Entity}.{Name}</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class CollectionAttribute<TElement>(string inverse) : Attribute where TElement : class
{
    /// <summary>Name of the element's <c>[Reference&lt;Parent&gt;]</c> member (e.g. <c>nameof(StockMovement.ProductId)</c>).</summary>
    public string Inverse { get; } = inverse;
    /// <summary>Collection name (criteria, API, UI). Default: the plural of the element class name.</summary>
    public string? Name { get; set; }
    public string? Caption { get; set; }
    /// <summary>
    /// XAF <c>[Aggregated]</c>: the elements are parts of the parent. They are created, changed and deleted together with the parent in
    /// one request and one transaction (<c>"Lines": [..]</c> in the parent's POST/PATCH body) and deleted with it (the inverse reference
    /// must be <c>OnDelete = DeleteBehavior.Cascade</c>). Element permissions still apply: they are not inherited from the parent (see
    /// <c>RoleBuilder.AllowAggregated</c>).
    /// </summary>
    public bool Aggregated { get; set; }
    /// <summary>Display order among the collections of the parent's detail view.</summary>
    public int Order { get; set; } = int.MaxValue;
}

/// <summary>
/// Declares a many-to-many collection (XAF many-to-many association) between this entity and <typeparamref name="TTarget"/>. The
/// generator emits a hidden link table <c>{schema}.{owner}_{target}</c> (<c>tenant_id</c>, owner and target keys, composite primary key,
/// foreign keys with ON DELETE CASCADE, row-level security) that <c>keel migrate diff</c> creates. Links are changed with
/// <c>POST .../collections/{Name}/link</c> / <c>unlink</c> (Write on this object, Read on every target). Declared on one side only.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class ManyToManyAttribute<TTarget> : Attribute where TTarget : class
{
    /// <summary>Collection name. Default: the plural of the target class name.</summary>
    public string? Name { get; set; }
    public string? Caption { get; set; }
    /// <summary>Link table name. Default: <c>{owner table}_{target table}</c> (snake_case).</summary>
    public string? Table { get; set; }
    public int Order { get; set; } = int.MaxValue;
    /// <summary>Knowledge-graph relation name (forward end, e.g. <c>documentedBy</c>). Default: the collection name in camelCase;
    /// <c>""</c> excludes the link from the graph (KEEL046).</summary>
    public string? Relation { get; set; }
    /// <summary>Name of the inverse end on the target (e.g. <c>documents</c>). Default: the plural of the owner class (KEEL047).</summary>
    public string? Inverse { get; set; }
    /// <summary>Caption of the forward end (default: the collection caption).</summary>
    public string? RelationCaption { get; set; }
    /// <summary>Caption of the inverse end.</summary>
    public string? InverseCaption { get; set; }
    /// <summary>Semantic id of the forward end (IRI, CURIE, IRDI or OPC UA NodeId, like <see cref="SemanticAttribute"/>; KEEL050/KEEL051),
    /// e.g. <c>"schema:isPartOf"</c>: the relation's IRI in Turtle / JSON-LD exports (<c>owl:ObjectProperty</c>).</summary>
    public string? RelationSemantic { get; set; }
    /// <summary>Semantic id of the inverse end, e.g. <c>"schema:hasPart"</c> (<c>owl:inverseOf</c> the forward end).</summary>
    public string? InverseSemantic { get; set; }
    /// <summary>The relation may be followed repeatedly (self links only, KEEL048).</summary>
    public bool Transitive { get; set; }
}
