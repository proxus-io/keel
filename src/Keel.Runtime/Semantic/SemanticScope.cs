using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Semantic;

/// <summary>
/// What a semantic export may contain: <see cref="System"/> (CLI, schema only: every entity and member) or one role set
/// (<see cref="For"/>: readable entities and members only, reference ranges only to readable targets — like <c>/api/meta</c>).
/// </summary>
public sealed class SemanticScope
{
    private readonly EffectivePermissions? _permissions;

    private SemanticScope(EffectivePermissions? permissions) => _permissions = permissions;

    /// <summary>Everything (schema exports of <c>keel emit</c>; never used for a caller).</summary>
    public static SemanticScope System { get; } = new(null);

    public static SemanticScope For(EffectivePermissions permissions) => new(permissions ?? throw new ArgumentNullException(nameof(permissions)));

    public bool CanRead(EntityDescriptor e) =>
        e.Kind != EntityKind.Parameters && (_permissions is null || _permissions.For(e).CanRead);

    public bool CanRead(EntityDescriptor e, MemberDescriptor m) =>
        CanRead(e) && (_permissions is null || _permissions.For(e).CanReadMember(m.Index));

    /// <summary>May the export say that <paramref name="m"/> points to objects of its target entity?</summary>
    public bool CanTraverse(EntityDescriptor e, MemberDescriptor m) =>
        m.ReferenceEntityId is { } target && CanRead(e, m) && (_permissions is null || _permissions.For(target).CanRead);

    /// <summary>May the export describe collection <paramref name="c"/> of <paramref name="e"/> (owner and element readable)?</summary>
    public bool CanRead(EntityDescriptor e, CollectionDescriptor c) =>
        CanRead(e) && (_permissions is null || _permissions.CanReadCollection(c) && _permissions.For(c.ElementEntityId).CanRead);

    /// <summary>May the export describe relation end <paramref name="end"/> (both entities readable, the edge traversable — graph rules)?</summary>
    public bool CanTraverse(ModelRegistry registry, RelationEnd end) =>
        registry.Find(end.FromEntityId) is { } from && registry.Find(end.ToEntityId) is { } to && CanRead(from) && CanRead(to)
        && (_permissions is null || Graph.GraphRules.CanTraverse(_permissions, end));

    /// <summary>Readable entities (stored and telemetry), model order.</summary>
    public IEnumerable<EntityDescriptor> Entities(ModelRegistry registry) => registry.Entities.Where(CanRead);

    /// <summary>Readable members of <paramref name="e"/> except the key (the key is the object's IRI), member order.</summary>
    public IEnumerable<MemberDescriptor> Members(EntityDescriptor e) => e.Members.Where(m => !m.IsKey && CanRead(e, m));
}
