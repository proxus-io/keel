using Keel.Metadata;
using Keel.Runtime.Graph;
using Keel.Runtime.Security;

namespace Keel.Runtime.Ai;

/// <summary>A relation end a natural-language filter may follow: the related entity's offered fields and (first level only) its own ends.</summary>
public sealed record AiFilterRelation(RelationEnd End, EntityDescriptor Target, IReadOnlyList<AiFilterField> Fields, IReadOnlyList<AiFilterRelation> Relations);

/// <summary>
/// The relation ends offered to the model for one entity and caller: exactly the ends the filter builder's "Related…" condition offers
/// (<see cref="GraphRules.Traversable"/>, the <c>relations</c> of <c>/api/meta</c>), each with the related entity's
/// <see cref="AiFilterFields"/> and one more level of ends. Bounded so the prompt stays small: at most <see cref="MaxRelations"/> ends with
/// <see cref="MaxFields"/> fields each, and <see cref="MaxNestedRelations"/> second-level ends with <see cref="MaxNestedFields"/> fields.
/// </summary>
public static class AiFilterRelations
{
    public const int MaxRelations = 12;
    public const int MaxFields = 30;
    public const int MaxNestedRelations = 6;
    public const int MaxNestedFields = 12;

    public static IReadOnlyList<AiFilterRelation> For(ModelRegistry registry, EntityDescriptor entity, EffectivePermissions permissions) =>
        Ends(registry, entity, permissions, MaxRelations, MaxFields, nested: true);

    private static List<AiFilterRelation> Ends(ModelRegistry registry, EntityDescriptor entity, EffectivePermissions permissions, int maxEnds,
        int maxFields, bool nested)
    {
        var list = new List<AiFilterRelation>();
        if (entity.Kind != EntityKind.Entity || !permissions.For(entity).CanRead) return list;
        foreach (var end in GraphRules.Traversable(registry, permissions, entity.Id))
        {
            if (list.Count == maxEnds) break;
            if (registry.Find(end.ToEntityId) is not { Kind: EntityKind.Entity } target) continue;
            var fields = AiFilterFields.For(registry, target, permissions);
            var trimmed = fields.Count <= maxFields ? fields : [.. Prefer(fields, target).Take(maxFields)];
            IReadOnlyList<AiFilterRelation> inner = nested ? Ends(registry, target, permissions, MaxNestedRelations, MaxNestedFields, nested: false) : [];
            list.Add(new AiFilterRelation(end, target, trimmed, inner));
        }
        return list;
    }

    /// <summary>The display member first (what users name objects by), then the rest in name order.</summary>
    private static IEnumerable<AiFilterField> Prefer(IReadOnlyList<AiFilterField> fields, EntityDescriptor target) =>
        fields.Where(f => ReferenceEquals(f.Member, target.Display)).Concat(fields.Where(f => !ReferenceEquals(f.Member, target.Display)));

    /// <summary>The offered end named <paramref name="name"/>, or null.</summary>
    public static AiFilterRelation? Find(IReadOnlyList<AiFilterRelation> relations, string name) =>
        relations.FirstOrDefault(r => string.Equals(r.End.Name, name, StringComparison.Ordinal));
}
