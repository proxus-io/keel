using System.Reflection;
using System.Text.RegularExpressions;
using Keel;
using Keel.Criteria;
using Keel.Logic;
using Keel.Security;
using Keel.Views;

namespace DemoCenter.Tests;

/// <summary>
/// The framework surface a demo should cover, as stable ids: <c>attr:</c> public attributes of Keel.Abstractions, <c>role:</c> /
/// <c>view:</c> / <c>sm:</c> builder methods, <c>crit:</c> criteria factories, <c>logic:</c> EntityLogic hooks and <c>readme:</c>
/// README headings. A new item fails <see cref="CatalogTests"/> until a feature covers it or uncovered.json lists it.
/// </summary>
public static partial class FrameworkSurface
{
    private static readonly HashSet<string> Plumbing = ["Build", "ToString", "Equals", "GetHashCode", "GetType", "Configure"];

    public static IReadOnlyList<string> Items()
    {
        var items = new SortedSet<string>(StringComparer.Ordinal);
        var asm = typeof(EntityAttribute).Assembly;
        foreach (var t in asm.GetExportedTypes().Where(t => typeof(Attribute).IsAssignableFrom(t) && !t.IsAbstract))
            items.Add("attr:" + Regex.Replace(t.Name, @"(Attribute)?(`\d+)?$", ""));
        AddMethods(items, "role", typeof(RoleBuilder));
        foreach (var t in new[] { typeof(ViewsBuilder), typeof(DetailBuilder), typeof(TabsBuilder), typeof(ListBuilder) }) AddMethods(items, "view", t);
        AddMethods(items, "sm", typeof(StateMachineBuilder<,>));
        AddMethods(items, "sm", typeof(TransitionBuilder));
        foreach (var m in typeof(Crit).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => !m.IsSpecialName)) items.Add("crit:" + m.Name);
        foreach (var m in typeof(EntityLogic<>).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                     .Where(m => m.IsVirtual && !m.IsSpecialName && !Plumbing.Contains(m.Name)))
            items.Add("logic:" + m.Name);
        foreach (var slug in ReadmeSlugs()) items.Add("readme:" + slug);
        return [.. items];
    }

    private static void AddMethods(SortedSet<string> items, string prefix, Type type)
    {
        foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                     .Where(m => !m.IsSpecialName && !Plumbing.Contains(m.Name)))
            items.Add(prefix + ":" + m.Name);
    }

    /// <summary>GitHub slugs of the README's ## and ### headings.</summary>
    public static IReadOnlyList<string> ReadmeSlugs() =>
        File.ReadLines(Catalog.Repo("README.md"))
            .Select(l => HeadingPattern().Match(l))
            .Where(m => m.Success)
            .Select(m => Slug(m.Groups[1].Value))
            .ToList();

    public static string Slug(string heading) =>
        NotSlug().Replace(heading.Trim().ToLowerInvariant(), "").Replace(' ', '-');

    [GeneratedRegex(@"^#{2,3}\s+(.+?)\s*$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"[^a-z0-9 \-]")]
    private static partial Regex NotSlug();
}
