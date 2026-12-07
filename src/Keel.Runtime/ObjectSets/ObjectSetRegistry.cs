using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Query;
using Keel.Security;
using Keel.Views;

namespace Keel.Runtime.ObjectSets;

/// <summary>
/// The code-declared object sets of every module (<see cref="ViewsBuilder.ObjectSet"/> in an <see cref="EntityViews{T}"/> class), id
/// <c>{Module}.{Name}</c>, validated once at startup in system mode (entity, relation ends, fields, nested code sets, sort). Problems are
/// developer errors: one <see cref="InvalidOperationException"/> lists all of them. Callers still evaluate them with their own permissions.
/// </summary>
public sealed class ObjectSetRegistry
{
    private readonly Dictionary<string, ObjectSetDefinition> _byName;

    private ObjectSetRegistry(List<ObjectSetDefinition> sets)
    {
        Sets = sets;
        _byName = sets.ToDictionary(s => s.Name, StringComparer.Ordinal);
    }

    public static ObjectSetRegistry Empty { get; } = new([]);

    /// <summary>Every code set, in module and declaration order.</summary>
    public IReadOnlyList<ObjectSetDefinition> Sets { get; }

    public ObjectSetDefinition? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>The code sets among <paramref name="names"/> (the code part of an <see cref="ObjectSetLoader"/>).</summary>
    public IEnumerable<ObjectSetDefinition> Named(IEnumerable<string> names) => names.Select(Find).OfType<ObjectSetDefinition>();

    public static ObjectSetRegistry Build(ModelRegistry registry)
    {
        var errors = new List<string>();
        var sets = new List<ObjectSetDefinition>();
        foreach (var module in registry.Modules)
        {
            foreach (var fluent in module.Views)
            {
                if (registry.Find(fluent.EntityId) is not { Kind: EntityKind.Entity } entity) continue; // reported by the view registry
                var builder = new ViewsBuilder();
                fluent.Configure(builder);
                foreach (var spec in builder.ObjectSets)
                {
                    var name = module.Name + "." + spec.Name;
                    void Error(string message) => errors.Add($"Object set '{name}': {message}");
                    if (ObjectSetRules.NameError(name) is { } nameError) Error(nameError);
                    if (sets.Exists(s => s.Name == name)) Error("declared twice.");
                    var caption = spec.Caption ?? ViewIds.Words(spec.Name);
                    if (ObjectSetRules.CaptionError(caption) is { } captionError) Error(captionError);
                    if (ObjectSetRules.Target(registry, entity, spec.Traverse) is not { } target)
                    {
                        Error($"the traversal from '{entity.Id}' names an unknown relation end, the wrong direction or more than {ObjectSetRules.MaxSteps} steps.");
                        continue;
                    }
                    if (spec.Sort.Count > ObjectSetRules.MaxSort) Error($"at most {ObjectSetRules.MaxSort} sort members.");
                    sets.Add(new ObjectSetDefinition
                    {
                        Name = name,
                        Kind = ObjectSetKind.Code,
                        EntityId = entity.Id,
                        TargetEntityId = target.Id,
                        Criteria = spec.Criteria,
                        Traverse = spec.Traverse,
                        Sort = [.. spec.Sort.Select(s => new SortSpec(s.Member, s.Descending))],
                        Caption = caption,
                    });
                }
            }
        }
        var result = new ObjectSetRegistry(sets);
        var resolver = new FieldResolver(registry);
        var context = CriteriaContext.For(new CurrentUser(Guid.Empty, Guid.Empty, "system", []), DateTimeOffset.UnixEpoch);
        ObjectSetLoader loader = (names, _) => new([.. result.Named(names)]);
        foreach (var set in sets)
        {
            try
            {
                // Code sets complete synchronously (the loader never awaits).
                var (target, expansion) = ObjectSetResolver.ExpandAsync(set, loader, registry).AsTask().GetAwaiter().GetResult();
                CriteriaWalker.Validate(resolver, target, expansion, null, context);
                foreach (var s in set.Sort) resolver.Resolve(target, s.Field, null, FieldUsage.Sort);
            }
            catch (KeelQueryException ex)
            {
                errors.Add($"Object set '{set.Name}': {ex.Message}");
            }
        }
        if (errors.Count > 0)
            throw new InvalidOperationException("Keel: invalid object sets:" + Environment.NewLine + string.Join(Environment.NewLine, errors));
        return result;
    }
}
