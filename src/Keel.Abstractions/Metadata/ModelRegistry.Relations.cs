using System.Collections.Frozen;

namespace Keel.Metadata;

/// <summary>
/// The relations of the knowledge graph, derived once from the composed model: every reference member (tree parents as
/// <see cref="RelationStorage.Tree"/>) and every many-to-many collection, unless declared with <c>Relation = ""</c>. End names are unique
/// per entity: a declared name that collides is a startup error (the generator reports what it can see, KEEL047); a default name that
/// collides gets a <c>By{Member}</c> suffix (then a number).
/// </summary>
public sealed partial class ModelRegistry
{
    private FrozenDictionary<string, RelationDescriptor> _relations = FrozenDictionary<string, RelationDescriptor>.Empty;
    private FrozenDictionary<string, RelationEnd[]> _ends = FrozenDictionary<string, RelationEnd[]>.Empty;

    /// <summary>Every relation of the model (model order: entities, then members, then collections).</summary>
    public IReadOnlyList<RelationDescriptor> Relations { get; private set; } = [];

    /// <summary>The relation with id <c>{SourceEntityId}.{Name}</c>, or null.</summary>
    public RelationDescriptor? FindRelation(string id) => _relations.TryGetValue(id, out var r) ? r : null;

    /// <summary>Both ends of every relation touching <paramref name="entityId"/> (forward ends first, then inverse ends; model order).</summary>
    public IReadOnlyList<RelationEnd> RelationEndsOf(string entityId) => _ends.TryGetValue(entityId, out var e) ? e : [];

    /// <summary>Relations whose source is <paramref name="entityId"/>.</summary>
    public IEnumerable<RelationDescriptor> RelationsFrom(string entityId) =>
        RelationEndsOf(entityId).Where(e => e.IsForward).Select(e => e.Relation);

    /// <summary>Relations whose target is <paramref name="entityId"/>.</summary>
    public IEnumerable<RelationDescriptor> RelationsTo(string entityId) =>
        RelationEndsOf(entityId).Where(e => !e.IsForward).Select(e => e.Relation);

    /// <summary>The end named <paramref name="name"/> on <paramref name="entityId"/> (ordinal), or null.</summary>
    public RelationEnd? FindRelationEnd(string entityId, string name)
    {
        foreach (var end in RelationEndsOf(entityId))
            if (string.Equals(end.Name, name, StringComparison.Ordinal)) return end;
        return null;
    }

    private void BuildRelations()
    {
        var pending = new List<Pending>();
        foreach (var e in Entities)
        {
            if (e.Kind != EntityKind.Entity) continue;
            foreach (var m in e.Members)
            {
                if (m.ReferenceEntityId is not { } target || m.Relation is { Excluded: true }) continue;
                var tree = e.Hierarchy is not null && ReferenceEquals(e.HierarchyParent, m);
                var inverseCollection = Find(target)!.Collections.FirstOrDefault(c =>
                    c.ElementEntityId == e.Id && string.Equals(c.InverseMember, m.Name, StringComparison.Ordinal));
                var d = m.Relation;
                var baseName = tree ? "parent" : Camel(m.Name.Length > 2 && m.Name.EndsWith("Id", StringComparison.Ordinal) ? m.Name[..^2] : m.Name);
                var inverse = tree ? "children" : inverseCollection is not null ? Camel(inverseCollection.Name) : Camel(Plural(e.Name));
                pending.Add(new Pending(e, target, d?.Name ?? baseName, d?.Name is not null, d?.Inverse ?? inverse, d?.Inverse is not null,
                    Pascal(baseName), d?.Caption ?? (tree ? "Parent" : m.Caption),
                    d?.InverseCaption ?? (tree ? "Children" : inverseCollection?.Caption ?? $"{e.Caption} (via {m.Caption})"),
                    RelationCardinality.ManyToOne, tree ? RelationStorage.Tree : RelationStorage.Reference, m, null,
                    tree || d?.Transitive == true, tree || d?.Containment == true, d?.Name is null && d?.Inverse is null, d?.Semantic, d?.InverseSemantic));
            }
            foreach (var c in e.Collections)
            {
                if (!c.IsManyToMany || c.Relation is { Excluded: true }) continue;
                var d = c.Relation;
                pending.Add(new Pending(e, c.ElementEntityId, d?.Name ?? Camel(c.Name), d?.Name is not null, d?.Inverse ?? Camel(Plural(e.Name)),
                    d?.Inverse is not null, c.Name, d?.Caption ?? c.Caption, d?.InverseCaption ?? $"{e.Caption} (via {c.Caption})",
                    RelationCardinality.ManyToMany, RelationStorage.Link, null, c, d?.Transitive == true, false,
                    d?.Name is null && d?.Inverse is null, d?.Semantic, d?.InverseSemantic));
            }
        }

        // Declared names claim their slots first; defaults then take what is left.
        var used = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> Slots(string entity) => used.TryGetValue(entity, out var s) ? s : used[entity] = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var p in pending)
        {
            if (p.NameDeclared && !Slots(p.Source.Id).Add(p.Name))
                errors.Add($"Relation name '{p.Name}' is used twice on '{p.Source.Id}'.");
            if (p.InverseDeclared && !Slots(p.Target).Add(p.Inverse))
                errors.Add($"Relation name '{p.Inverse}' (inverse of '{p.Source.Id}.{p.Name}') is used twice on '{p.Target}'.");
            if (p.Transitive && p.Source.Id != p.Target)
                errors.Add($"Relation '{p.Source.Id}.{p.Name}' is transitive but connects '{p.Source.Id}' to '{p.Target}'.");
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));

        var relations = new List<RelationDescriptor>(pending.Count);
        foreach (var p in pending)
        {
            var name = p.NameDeclared ? p.Name : Claim(Slots(p.Source.Id), p.Name, p.Suffix);
            var inverse = p.InverseDeclared ? p.Inverse : Claim(Slots(p.Target), p.Inverse, p.Suffix);
            relations.Add(new RelationDescriptor
            {
                Id = p.Source.Id + "." + name,
                Name = name,
                InverseName = inverse,
                Caption = p.Caption,
                InverseCaption = p.InverseCaption,
                SourceEntityId = p.Source.Id,
                TargetEntityId = p.Target,
                Cardinality = p.Cardinality,
                Storage = p.Storage,
                Member = p.Member,
                Collection = p.Collection,
                Transitive = p.Transitive,
                Containment = p.Containment,
                IsDefault = p.IsDefault,
                Semantic = p.Semantic,
                InverseSemantic = p.InverseSemantic,
            });
        }
        Relations = relations;
        _relations = relations.ToFrozenDictionary(r => r.Id, StringComparer.Ordinal);
        _ends = relations.Select(r => r.End(RelationDirection.Forward))
            .Concat(relations.Select(r => r.End(RelationDirection.Inverse)))
            .GroupBy(e => e.FromEntityId, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
    }

    private static string Claim(HashSet<string> slots, string name, string suffix)
    {
        if (slots.Add(name)) return name;
        var candidate = name + "By" + suffix;
        for (var i = 2; !slots.Add(candidate); i++) candidate = name + "By" + suffix + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return candidate;
    }

    private sealed record Pending(EntityDescriptor Source, string Target, string Name, bool NameDeclared, string Inverse, bool InverseDeclared,
        string Suffix, string Caption, string InverseCaption, RelationCardinality Cardinality, RelationStorage Storage, MemberDescriptor? Member,
        CollectionDescriptor? Collection, bool Transitive, bool Containment, bool IsDefault, SemanticDescriptor? Semantic,
        SemanticDescriptor? InverseSemantic);

    private static string Camel(string name) => name.Length == 0 || char.IsLower(name[0]) ? name : char.ToLowerInvariant(name[0]) + name[1..];
    private static string Pascal(string name) => name.Length == 0 || char.IsUpper(name[0]) ? name : char.ToUpperInvariant(name[0]) + name[1..];

    /// <summary>Simple English plural (same rule as the generator's collection names).</summary>
    internal static string Plural(string name)
    {
        if (name.Length > 1 && name.EndsWith('y') && "aeiou".IndexOf(name[^2]) < 0) return name[..^1] + "ies";
        if (name.EndsWith('s') || name.EndsWith('x') || name.EndsWith("ch", StringComparison.Ordinal) || name.EndsWith("sh", StringComparison.Ordinal))
            return name + "es";
        return name + "s";
    }
}
