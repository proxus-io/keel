using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>
/// Stable type names for emitted artifacts (TypeScript, OpenAPI): the entity class name, prefixed with the module name only
/// when two modules declare the same class name; enum names from the member's CLR type (same collision rule).
/// </summary>
public sealed class ModelNames
{
    private readonly Dictionary<string, string> _entities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _enums = new(StringComparer.Ordinal);

    public ModelNames(ModelRegistry registry)
    {
        var all = registry.Entities.Concat(registry.ParametersObjects).ToList();
        foreach (var group in all.GroupBy(e => e.Name, StringComparer.Ordinal))
            foreach (var e in group)
                _entities[e.Id] = group.Count() > 1 ? e.Module + e.Name : e.Name;

        var enums = all.SelectMany(e => e.Members.Where(m => m.DataType == DataType.Enum).Select(m => (e, m)))
            .Select(x => (Key: EnumKey(x.e, x.m), x.e, x.m))
            .DistinctBy(x => x.Key, StringComparer.Ordinal)
            .ToList();
        foreach (var group in enums.GroupBy(x => SimpleName(x.Key), StringComparer.Ordinal))
            foreach (var x in group)
                _enums[x.Key] = group.Count() > 1 ? x.e.Module + SimpleName(x.Key) : SimpleName(x.Key);
        Enums = [.. enums.OrderBy(x => _enums[x.Key], StringComparer.Ordinal).Select(x => (_enums[x.Key], x.m))];
    }

    /// <summary>Distinct enums (name, a representative member carrying the values), ordered by name.</summary>
    public IReadOnlyList<(string Name, MemberDescriptor Member)> Enums { get; }

    public string Entity(EntityDescriptor e) => _entities[e.Id];

    public string Enum(EntityDescriptor e, MemberDescriptor m) => _enums[EnumKey(e, m)];

    /// <summary>The CLR enum type (without nullable marker); falls back to <c>{Entity}{Member}</c>.</summary>
    private static string EnumKey(EntityDescriptor e, MemberDescriptor m) =>
        m.ClrType is { Length: > 0 } clr ? clr.TrimEnd('?').Replace("global::", "", StringComparison.Ordinal) : e.Id + m.Name;

    private static string SimpleName(string key)
    {
        var dot = key.LastIndexOf('.');
        var name = dot >= 0 ? key[(dot + 1)..] : key;
        return new string([.. name.Where(char.IsLetterOrDigit)]);
    }
}
