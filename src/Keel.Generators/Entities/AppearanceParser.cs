using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// [Appearance] rules of an entity (class-level first, then property-level in member order). Checked at build time (KEEL025): entity
/// kind, a unique identifier name, criteria over the entity's own persistent members (the client evaluates them on row/form values),
/// targets, colors and at least one effect.
/// </summary>
internal static class AppearanceParser
{
    public static List<AppearanceModel> Parse(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, List<CalculatedModel> calculated,
        List<CollectionModel> collections, List<DiagnosticInfo> diagnostics)
    {
        var result = new List<AppearanceModel>();
        var sources = type.FindAttributes(KnownNames.AppearanceAttribute).Select(a => (Attribute: a, Property: (string?)null)).ToList();
        foreach (var p in TypeHierarchy.Properties(type, static _ => true))
            if (SymbolEqualityComparer.Default.Equals(p.ContainingType, type))
                sources.AddRange(p.FindAttributes(KnownNames.AppearanceAttribute).Select(a => (Attribute: a, Property: (string?)p.Name)));
        foreach (var (a, property) in sources)
        {
            var name = a.GetConstructorString(0) ?? "";
            var location = LocationInfo.From(a) ?? LocationInfo.From(type);
            void Fail(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAppearance, location, name, type.Name, reason));
            if (kind != ModelKind.Entity) { Fail("appearance rules are supported on [Entity] classes only"); continue; }
            if (!Naming.IsValidCSharpIdentifier(name)) { Fail("the name must be a C# identifier"); continue; }
            if (result.Any(r => r.Name == name)) { Fail("the name is already used by another rule of the entity"); continue; }
            var criteria = a.GetNamedString("Criteria");
            if (criteria is not null
                && CriteriaCheck.Validate(criteria, path => path.IndexOf('.') < 0 && members.Any(m => m.Name == path)) is { } error)
            {
                Fail(error + " (appearance criteria may use the entity's own persistent members only)");
                continue;
            }
            var targetText = a.GetNamedString("TargetItems");
            var targets = targetText is null
                ? [property ?? "*"]
                : targetText.Split(';').Select(t => t.Trim()).Where(t => t.Length > 0).Distinct().ToList();
            var unknown = targets.FirstOrDefault(t => t != "*" && !members.Any(m => m.Name == t) && !calculated.Any(c => c.Name == t)
                && !collections.Any(c => c.Name == t));
            if (targets.Count == 0) { Fail("TargetItems names no item"); continue; }
            if (unknown is not null) { Fail($"target '{unknown}' is not a member, calculated member or collection"); continue; }
            var context = a.TryGetNamedArgument("Context", out var c) && c.Value is byte b ? b : 3;
            if (context is < 1 or > 3) { Fail("Context must be ListView, DetailView or Any"); continue; }
            bool? Flag(string arg) => a.TryGetNamedArgument(arg, out var v) && v.Value is bool flag ? flag : null;
            var backColor = a.GetNamedString("BackColor");
            var fontColor = a.GetNamedString("FontColor");
            if ((backColor is not null && !IsColor(backColor)) || (fontColor is not null && !IsColor(fontColor)))
            {
                Fail("colors must be a theme token such as 'red.1' / 'red.light' or a #hex value");
                continue;
            }
            var model = new AppearanceModel
            {
                Name = name,
                Criteria = criteria,
                Targets = targets.ToEquatableArray(),
                Context = context,
                Priority = a.GetNamedInt("Priority", 0),
                Visible = Flag("Visible"),
                Enabled = Flag("Enabled"),
                BackColor = backColor,
                FontColor = fontColor,
                Bold = Flag("Bold"),
                Italic = Flag("Italic"),
                Strikethrough = Flag("Strikethrough"),
            };
            if (model.Visible is null && model.Enabled is null && model.BackColor is null && model.FontColor is null && model.Bold is null
                && model.Italic is null && model.Strikethrough is null)
            {
                Fail("set at least one effect (Visible, Enabled, BackColor, FontColor, Bold, Italic, Strikethrough)");
                continue;
            }
            result.Add(model);
        }
        return result;
    }

    /// <summary><c>#rgb</c> … <c>#rrggbbaa</c>, or a lower-case token with an optional shade (<c>red</c>, <c>red.1</c>) or the
    /// theme-aware <c>light</c> variant (<c>red.light</c>: readable in light and dark color schemes).</summary>
    private static bool IsColor(string value)
    {
        if (value.Length > 0 && value[0] == '#')
            return value.Length is >= 4 and <= 9 && value.Skip(1).All(Uri.IsHexDigit);
        var dot = value.IndexOf('.');
        var word = dot < 0 ? value : value.Substring(0, dot);
        if (word.Length == 0 || !word.All(ch => ch is >= 'a' and <= 'z')) return false;
        return dot < 0 || (value.Length == dot + 2 && char.IsDigit(value[dot + 1])) || value.Substring(dot + 1) == "light";
    }
}
