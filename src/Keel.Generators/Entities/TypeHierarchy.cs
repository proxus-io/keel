using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// Property lookup over a model class and its [EntityBase] chain. Base members come first (root base → declaring class);
/// a property re-declared further down (override or <c>new</c>) keeps the base position but uses the most-derived symbol.
/// </summary>
internal static class TypeHierarchy
{
    /// <summary>The chain from the root base (excluding <see cref="object"/>) down to <paramref name="type"/>.</summary>
    public static List<INamedTypeSymbol> Chain(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var t = type; t is not null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
            chain.Insert(0, t);
        return chain;
    }

    /// <summary>All properties of the chain matching <paramref name="filter"/> (base first, most-derived symbol wins).</summary>
    public static List<IPropertySymbol> Properties(INamedTypeSymbol type, Func<IPropertySymbol, bool> filter)
    {
        var result = new List<IPropertySymbol>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in Chain(type))
        {
            foreach (var symbol in t.GetMembers())
            {
                if (symbol is not IPropertySymbol p || p.IsStatic || p.IsIndexer || p.IsImplicitlyDeclared) continue;
                if (positions.TryGetValue(p.Name, out var at))
                {
                    // Re-declared: an excluded re-declaration (e.g. made get-only) hides the base member.
                    result[at] = p;
                    continue;
                }
                positions[p.Name] = result.Count;
                result.Add(p);
            }
        }
        return result.Where(filter).ToList();
    }

    /// <summary>The mapped (public get/set) properties of the chain.</summary>
    public static List<IPropertySymbol> Mapped(INamedTypeSymbol type) => Properties(type, MemberParser.IsMapped);

    /// <summary>A mapped property by name, searching the [EntityBase] chain.</summary>
    public static IPropertySymbol? FindMapped(INamedTypeSymbol type, string name)
    {
        for (var t = type; t is not null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
        {
            foreach (var symbol in t.GetMembers(name))
                if (symbol is IPropertySymbol p) return MemberParser.IsMapped(p) ? p : null;
        }
        return null;
    }

    /// <summary>
    /// Null when every base of <paramref name="type"/> is <see cref="object"/> or [EntityBase]; otherwise the offending base and
    /// the reason (KEEL024).
    /// </summary>
    public static (INamedTypeSymbol Base, string Reason)? UnsupportedBase(INamedTypeSymbol type)
    {
        for (var b = type.BaseType; b is not null && b.SpecialType != SpecialType.System_Object; b = b.BaseType)
        {
            if (b.HasAttribute(KnownNames.EntityBaseAttribute)) continue;
            var reason = b.HasAttribute(KnownNames.EntityAttribute) || b.HasAttribute(KnownNames.TelemetryAttribute)
                ? "is itself a model class: entity-to-entity inheritance (table per type) is not supported; move the shared members to an [EntityBase] class"
                : "is not marked [EntityBase]: its properties would not be mapped. Mark the base class [EntityBase] (mapped superclass) or remove the inheritance";
            return (b, reason);
        }
        return null;
    }
}
