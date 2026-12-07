using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Views;

namespace Keel.Runtime.ObjectSets;

/// <summary>Where an object set comes from: a module (read-only), the tenant (shared) or one user (personal).</summary>
public enum ObjectSetKind : byte { Code, Tenant, User }

/// <summary>
/// A named, reusable object set: the objects of <see cref="EntityId"/> matching <see cref="Criteria"/> (null = every readable one),
/// optionally followed along <see cref="Traverse"/> (at most <see cref="ObjectSetRules.MaxSteps"/> relation ends) to
/// <see cref="TargetEntityId"/>, with a default <see cref="Sort"/>. The definition carries no permissions: it is always evaluated with the
/// caller's (<see cref="ObjectSetResolver"/>).
/// </summary>
public sealed record ObjectSetDefinition
{
    /// <summary>Row id of a stored set; null for code sets.</summary>
    public Guid? Id { get; init; }
    public required string Name { get; init; }
    public required ObjectSetKind Kind { get; init; }
    /// <summary>The entity the criteria applies to.</summary>
    public required string EntityId { get; init; }
    /// <summary>The entity of the set's objects (= <see cref="EntityId"/> without traversal).</summary>
    public required string TargetEntityId { get; init; }
    public CriteriaNode? Criteria { get; init; }
    public IReadOnlyList<ObjectSetStep> Traverse { get; init; } = [];
    public IReadOnlyList<SortSpec> Sort { get; init; } = [];
    /// <summary>Default caption (stored sets: as entered; code sets: as declared, translated by key <c>objectSet:{Name}</c>).</summary>
    public required string Caption { get; init; }
    /// <summary>Per-locale captions of a stored set (e.g. <c>tr</c>).</summary>
    public IReadOnlyDictionary<string, string> Captions { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public Guid? OwnerId { get; init; }
    public string? OwnerName { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public long Version { get; init; }

    /// <summary>The caption in <paramref name="locale"/>: a stored translation, else the default caption.</summary>
    public string CaptionFor(string locale) => Captions.TryGetValue(locale, out var c) ? c : Caption;

    public static string KindName(ObjectSetKind kind) => kind switch
    {
        ObjectSetKind.Code => "code",
        ObjectSetKind.Tenant => "tenant",
        _ => "user",
    };
}

/// <summary>A set resolved for one caller: its definition, the final entity and the criteria on that entity (traversal and nested sets
/// expanded; no <see cref="InSetNode"/> left), already validated with the caller's permissions.</summary>
public sealed record ResolvedObjectSet(ObjectSetDefinition Definition, EntityDescriptor Target, CriteriaNode Expansion);

/// <summary>The sets a request's filter references, resolved for its caller (<see cref="Query.CriteriaContext.Sets"/>).</summary>
public sealed class ResolvedObjectSets(IReadOnlyDictionary<string, ResolvedObjectSet> sets)
{
    public IReadOnlyDictionary<string, ResolvedObjectSet> Sets { get; } = sets;

    /// <summary>The set named <paramref name="name"/> when it was resolved and yields objects of <paramref name="entity"/>.</summary>
    public ResolvedObjectSet? Find(string name, EntityDescriptor entity) =>
        Sets.TryGetValue(name, out var s) && ReferenceEquals(s.Target, entity) ? s : null;
}
