using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.ObjectSets;

/// <summary>
/// Loads the visible definitions named <c>names</c> for the current caller: its own personal sets, the tenant's shared sets and the code
/// sets (several kinds may share a name; <see cref="ObjectSetResolver"/> picks by precedence). Never another user's personal sets.
/// </summary>
public delegate ValueTask<IReadOnlyList<ObjectSetDefinition>> ObjectSetLoader(IReadOnlyCollection<string> names, CancellationToken cancellationToken);

/// <summary>
/// Resolves object sets for ONE caller, on every request (no cross-user cache): a set is looked up by name among the sets the caller may
/// see (a filter or a personal set prefers personal → shared → code; a shared set's references see shared → code; a code set's code only),
/// nested sets (<see cref="InSetNode.MaxNesting"/> levels, no cycles, <see cref="InSetNode.MaxSets"/> distinct sets) are substituted, the
/// traversal is expanded into secured relation criteria (<see cref="ObjectSetRules.Expand"/>), and the result is validated with the
/// CALLER's permissions in user mode. Any failure — unknown, another user's, an unreadable entity, member or relation — is the same
/// <see cref="ObjectSetRules.Inaccessible"/> error, so a set name is no oracle for what the caller cannot read; a shared set never runs
/// with its creator's permissions.
/// </summary>
public static class ObjectSetResolver
{
    /// <summary>The sets referenced by <paramref name="filter"/> (top-level <c>inSet</c> nodes), resolved for the caller; null when none.</summary>
    public static async ValueTask<ResolvedObjectSets?> ResolveAsync(CriteriaNode? filter, ObjectSetLoader loader, FieldResolver resolver,
        EffectivePermissions permissions, CriteriaContext context, CancellationToken cancellationToken = default)
    {
        var names = ObjectSetRules.References(filter);
        if (names.Count == 0) return null;
        var resolution = new Resolution(loader, resolver.Registry, cancellationToken);
        await resolution.LoadAsync(names);
        var map = new Dictionary<string, ResolvedObjectSet>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var definition = resolution.Pick(name, ObjectSetKind.User) ?? throw ObjectSetRules.Inaccessible(name);
            map[name] = await resolution.ResolveAsync(definition, resolver, permissions, context);
        }
        return new ResolvedObjectSets(map);
    }

    /// <summary>
    /// One definition resolved and validated for the caller (rows / count / listing; <paramref name="explain"/> for the save checks of the
    /// caller's own input: the real reason instead of the uniform error — still only about what the caller may see).
    /// </summary>
    public static async ValueTask<ResolvedObjectSet> ResolveAsync(ObjectSetDefinition definition, ObjectSetLoader loader, FieldResolver resolver,
        EffectivePermissions permissions, CriteriaContext context, CancellationToken cancellationToken = default, bool explain = false) =>
        await new Resolution(loader, resolver.Registry, cancellationToken) { Explain = explain }.ResolveAsync(definition, resolver, permissions, context);

    /// <summary>
    /// The expansion of <paramref name="definition"/> without permissions (system mode: existence only), for code sets at startup. Throws
    /// <see cref="KeelQueryException"/> with the reason.
    /// </summary>
    public static async ValueTask<(EntityDescriptor Target, CriteriaNode Expansion)> ExpandAsync(ObjectSetDefinition definition,
        ObjectSetLoader loader, ModelRegistry registry, CancellationToken cancellationToken = default)
    {
        var resolution = new Resolution(loader, registry, cancellationToken) { Explain = true };
        var expansion = await resolution.ExpandAsync(definition, []);
        return (registry.Find(definition.TargetEntityId)!, expansion);
    }

    private sealed class Resolution(ObjectSetLoader loader, ModelRegistry registry, CancellationToken cancellationToken)
    {
        private readonly Dictionary<string, List<ObjectSetDefinition>> _loaded = new(StringComparer.Ordinal);

        /// <summary>Startup diagnostics: real reasons instead of the uniform error.</summary>
        public bool Explain { get; init; }

        public async ValueTask LoadAsync(IReadOnlyList<string> names)
        {
            var missing = names.Where(n => !_loaded.ContainsKey(n)).ToList();
            if (missing.Count == 0) return;
            if (_loaded.Count + missing.Count > InSetNode.MaxSets)
                throw new KeelQueryException($"A filter may reach at most {InSetNode.MaxSets} object sets.");
            foreach (var name in missing) _loaded[name] = [];
            if (missing.Any(n => ObjectSetRules.NameError(n) is not null)) throw ObjectSetRules.Inaccessible(missing.First(n => ObjectSetRules.NameError(n) is not null));
            foreach (var d in await loader(missing, cancellationToken))
                if (_loaded.TryGetValue(d.Name, out var list)) list.Add(d);
        }

        /// <summary>The definition a reference from a set of kind <paramref name="from"/> (a filter counts as <see cref="ObjectSetKind.User"/>) means.</summary>
        public ObjectSetDefinition? Pick(string name, ObjectSetKind from)
        {
            if (!_loaded.TryGetValue(name, out var candidates)) return null;
            ObjectSetKind[] order = from switch
            {
                ObjectSetKind.User => [ObjectSetKind.User, ObjectSetKind.Tenant, ObjectSetKind.Code],
                ObjectSetKind.Tenant => [ObjectSetKind.Tenant, ObjectSetKind.Code],
                _ => [ObjectSetKind.Code],
            };
            foreach (var kind in order)
                if (candidates.FirstOrDefault(c => c.Kind == kind) is { } found) return found;
            return null;
        }

        public async ValueTask<ResolvedObjectSet> ResolveAsync(ObjectSetDefinition definition, FieldResolver resolver,
            EffectivePermissions permissions, CriteriaContext context)
        {
            try
            {
                var expansion = await ExpandAsync(definition, []);
                if (registry.Find(definition.TargetEntityId) is not { Kind: EntityKind.Entity } target || !permissions.For(target).CanRead)
                    throw ObjectSetRules.Inaccessible(definition.Name);
                CriteriaWalker.Validate(resolver, target, expansion, permissions.For(target), context);
                return new ResolvedObjectSet(definition, target, expansion);
            }
            catch (KeelQueryException) when (!Explain)
            {
                throw ObjectSetRules.Inaccessible(definition.Name);
            }
        }

        public async ValueTask<CriteriaNode> ExpandAsync(ObjectSetDefinition definition, List<ObjectSetDefinition> path)
        {
            if (path.Exists(p => Same(p, definition)))
                throw Fail(definition, $"Object set '{definition.Name}' references itself.");
            if (path.Count >= InSetNode.MaxNesting)
                throw Fail(definition, $"Object sets may reference other sets at most {InSetNode.MaxNesting} levels deep.");
            if (registry.Find(definition.EntityId) is not { Kind: EntityKind.Entity } source)
                throw Fail(definition, $"Unknown entity '{definition.EntityId}'.");
            var ends = ObjectSetRules.Ends(registry, source, definition.Traverse)
                ?? throw Fail(definition, "The traversal names an unknown relation end, the wrong direction or too many steps.");
            var final = ends.Count == 0 ? source : registry.Find(ends[^1].ToEntityId)!;
            if (!string.Equals(final.Id, definition.TargetEntityId, StringComparison.Ordinal))
                throw Fail(definition, "The traversal no longer leads to the set's entity.");
            var criteria = definition.Criteria;
            var inner = ObjectSetRules.References(criteria);
            if (inner.Count > 0)
            {
                await LoadAsync(inner);
                var expansions = new Dictionary<string, CriteriaNode>(StringComparer.Ordinal);
                path.Add(definition);
                foreach (var name in inner)
                {
                    var nested = Pick(name, definition.Kind) ?? throw Fail(definition, $"Unknown object set '{name}'.");
                    if (!string.Equals(nested.TargetEntityId, source.Id, StringComparison.Ordinal))
                        throw Fail(definition, $"Object set '{name}' does not yield objects of '{source.Id}'.");
                    expansions[name] = await ExpandAsync(nested, path);
                }
                path.RemoveAt(path.Count - 1);
                criteria = ObjectSetRules.Substitute(criteria!, n => expansions[n]);
            }
            return ObjectSetRules.Expand(ends, criteria);
        }

        private KeelQueryException Fail(ObjectSetDefinition definition, string reason) =>
            Explain ? new KeelQueryException(reason) : ObjectSetRules.Inaccessible(definition.Name);

        private static bool Same(ObjectSetDefinition a, ObjectSetDefinition b) =>
            a.Kind == b.Kind && string.Equals(a.Name, b.Name, StringComparison.Ordinal) && a.OwnerId == b.OwnerId;
    }
}
