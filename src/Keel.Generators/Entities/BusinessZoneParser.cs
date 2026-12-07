using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>The business-zone path of an entity. Source: 0 Declared, 1 Self, 2 Containment, 3 Scope (telemetry). ZoneModule / ScopeModule
/// null = the declaring module.</summary>
internal sealed record BusinessZoneModel(string Path, int Source, EquatableArray<string> Steps, string? ZoneModule, string ZoneClass,
    string ZoneMember, string? ScopeMember, string? ScopeModule, string? ScopeClass);

/// <summary>
/// <c>[BusinessZone]</c>, <c>[TimeZone]</c> members and containment derivation (symbols only; walks referenced entity classes):
/// <list type="bullet">
/// <item>KEEL071 invalid path: empty or more than 6 hops, a segment that is not a reference (or Guid scope member) of the current entity,
/// an unknown last member, a target that is not an [Entity], the attribute on a parameters object, or Path on telemetry.</item>
/// <item>KEEL072 not a zone: the last member has no [TimeZone]; a telemetry ScopeEntity without a business zone.</item>
/// <item>KEEL073 cycle: a declared path or a containment chain that returns to an entity it already passed.</item>
/// <item>KEEL074 ambiguous: two [TimeZone] members without a declaration, or containment references reaching different zone entities
/// at the same distance.</item>
/// </list>
/// </summary>
internal static class BusinessZoneParser
{
    public const int MaxHops = 6;

    private sealed record Found(List<string> Steps, List<string> Names, INamedTypeSymbol ZoneType, string ZoneMember, int Source);

    public static BusinessZoneModel? Parse(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, LocationInfo? location,
        List<DiagnosticInfo> diagnostics)
    {
        var attribute = type.FindAttribute(KnownNames.BusinessZoneAttribute);
        void Report(DiagnosticDescriptor d, string reason) => diagnostics.Add(DiagnosticInfo.Create(d, location, type.Name, reason));
        if (kind == ModelKind.Parameters)
        {
            if (attribute is not null) Report(KeelDiagnostics.InvalidBusinessZonePath, "[BusinessZone] applies to entities and telemetry");
            return null;
        }
        if (kind == ModelKind.Telemetry)
            return attribute is null ? null : Scope(type, attribute, members, Report);
        if (attribute is not null && (attribute.GetNamedString("Scope") is not null || attribute.TryGetNamedArgument("ScopeEntity", out _)))
        {
            Report(KeelDiagnostics.InvalidBusinessZonePath, "Scope and ScopeEntity apply to [Telemetry] classes; entities declare a path");
            return null;
        }
        var found = Resolve(type, Report);
        return found is null ? null : Model(type, found);
    }

    /// <summary>The zone of <paramref name="type"/> without reporting (alarm checks, telemetry scope); null when it has none or is invalid.</summary>
    internal static (INamedTypeSymbol Type, string Member)? ZoneOf(INamedTypeSymbol type)
    {
        var found = Resolve(type, null);
        return found is null ? null : (found.ZoneType, found.ZoneMember);
    }

    /// <summary>Calendar and shift names: a letter, then letters, digits, <c>_</c> or <c>-</c>; 1–64 characters.</summary>
    internal static bool IsCalendarName(string? name) =>
        name is { Length: > 0 and <= 64 } && char.IsLetter(name[0]) && name.All(c => (c < 128 && char.IsLetterOrDigit(c)) || c is '_' or '-');

    private static BusinessZoneModel Model(INamedTypeSymbol type, Found f)
    {
        var (module, cls) = ModuleOf(type, f.ZoneType);
        var path = f.Names.Count == 0 ? f.ZoneMember : string.Join(".", f.Names) + "." + f.ZoneMember;
        return new BusinessZoneModel(path, f.Source, f.Steps.ToEquatableArray(), module, cls, f.ZoneMember, null, null, null);
    }

    private static BusinessZoneModel? Scope(INamedTypeSymbol type, AttributeData attribute, List<MemberModel> members,
        Action<DiagnosticDescriptor, string> report)
    {
        var scope = attribute.GetNamedString("Scope");
        var scopeType = attribute.TryGetNamedArgument("ScopeEntity", out var st) ? st.Value as INamedTypeSymbol : null;
        if (attribute.GetConstructorString(0) is not null || scope is null || scopeType is null)
        {
            report(KeelDiagnostics.InvalidBusinessZonePath,
                "telemetry declares [BusinessZone(Scope = nameof(MachineId), ScopeEntity = typeof(Machine))] (no path)");
            return null;
        }
        var member = members.Find(m => m.Name == scope);
        if (member is null || member.Kind != ClrKind.Guid)
        {
            report(KeelDiagnostics.InvalidBusinessZonePath, $"Scope '{scope}' must be a Guid member");
            return null;
        }
        if (!scopeType.HasAttribute(KnownNames.EntityAttribute))
        {
            report(KeelDiagnostics.InvalidBusinessZonePath, $"ScopeEntity '{scopeType.Name}' is not an [Entity] class");
            return null;
        }
        if (ZoneOf(scopeType) is not { } zone)
        {
            report(KeelDiagnostics.NotATimeZone, $"ScopeEntity '{scopeType.Name}' has no business zone (no [TimeZone] member, path or containment)");
            return null;
        }
        var (zoneModule, zoneClass) = ModuleOf(type, zone.Type);
        var (scopeModule, scopeClass) = ModuleOf(type, scopeType);
        var name = scope.Length > 2 && scope.EndsWith("Id", StringComparison.Ordinal) ? scope.Substring(0, scope.Length - 2) : scope;
        return new BusinessZoneModel(name, 3, EquatableArray<string>.Empty, zoneModule, zoneClass, zone.Member, scope, scopeModule, scopeClass);
    }

    /// <summary>Declared path, own [TimeZone] member, or containment; <paramref name="report"/> null = silent.</summary>
    private static Found? Resolve(INamedTypeSymbol type, Action<DiagnosticDescriptor, string>? report)
    {
        var attribute = type.FindAttribute(KnownNames.BusinessZoneAttribute);
        if (attribute?.GetConstructorString(0) is { } path) return Declared(type, path, report);
        if (attribute is not null)
        {
            report?.Invoke(KeelDiagnostics.InvalidBusinessZonePath, "the path is empty");
            return null;
        }
        var own = ZoneMembers(type);
        if (own.Count > 1)
        {
            report?.Invoke(KeelDiagnostics.AmbiguousBusinessZone, $"members {string.Join(" and ", own)} are both [TimeZone]");
            return null;
        }
        if (own.Count == 1) return new Found([], [], type, own[0], 1);
        return Containment(type, report);
    }

    private static Found? Declared(INamedTypeSymbol type, string path, Action<DiagnosticDescriptor, string>? report)
    {
        var segments = path.Split('.');
        if (path.Length == 0 || segments.Any(s => s.Length == 0) || segments.Length - 1 > MaxHops)
        {
            report?.Invoke(KeelDiagnostics.InvalidBusinessZonePath, $"path '{path}' must be 1 to {MaxHops} reference names and a [TimeZone] member");
            return null;
        }
        var current = type;
        var visited = new List<INamedTypeSymbol> { type };
        var steps = new List<string>();
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var reference = FindReference(current, segments[i]);
            if (reference is null)
            {
                report?.Invoke(KeelDiagnostics.InvalidBusinessZonePath, $"'{segments[i]}' in '{path}' is not a [Reference<T>] of '{current.Name}'");
                return null;
            }
            var target = MemberParser.ReferenceTarget(reference)!;
            if (visited.Any(v => SymbolEqualityComparer.Default.Equals(v, target)))
            {
                report?.Invoke(KeelDiagnostics.BusinessZoneCycle, $"path '{path}' returns to '{target.Name}'");
                return null;
            }
            visited.Add(target);
            steps.Add(reference.Name);
            current = target;
        }
        var last = segments[segments.Length - 1];
        var member = TypeHierarchy.FindMapped(current, last);
        if (member is null)
        {
            report?.Invoke(KeelDiagnostics.InvalidBusinessZonePath, $"'{last}' is not a member of '{current.Name}'");
            return null;
        }
        if (!member.HasAttribute(KnownNames.TimeZoneAttribute))
        {
            report?.Invoke(KeelDiagnostics.NotATimeZone, $"'{current.Name}.{last}' is not a [TimeZone] member");
            return null;
        }
        return new Found(steps, [.. segments.Take(segments.Length - 1).Select(StripId)], current, last, 0);
    }

    /// <summary>Breadth-first over containment references: the nearest entity with a zone (own member or declared path) wins.</summary>
    private static Found? Containment(INamedTypeSymbol type, Action<DiagnosticDescriptor, string>? report)
    {
        var frontier = new List<(INamedTypeSymbol Type, List<string> Steps, List<string> Names)> { (type, [], []) };
        var visited = new List<INamedTypeSymbol> { type };
        for (var depth = 1; depth <= MaxHops && frontier.Count > 0; depth++)
        {
            var next = new List<(INamedTypeSymbol, List<string>, List<string>)>();
            var hits = new List<Found>();
            foreach (var (current, steps, names) in frontier)
            {
                foreach (var p in TypeHierarchy.Mapped(current))
                {
                    if (!IsContainment(p) || MemberParser.ReferenceTarget(p) is not { } target) continue;
                    if (SymbolEqualityComparer.Default.Equals(target, current)) continue; // a tree parent: same entity, no zone of its own
                    if (SymbolEqualityComparer.Default.Equals(target, type))
                    {
                        report?.Invoke(KeelDiagnostics.BusinessZoneCycle, $"containment references lead back to '{type.Name}' through '{current.Name}.{p.Name}'");
                        return null;
                    }
                    if (visited.Any(v => SymbolEqualityComparer.Default.Equals(v, target))) continue;
                    visited.Add(target);
                    List<string> s = [.. steps, p.Name], n = [.. names, StripId(p.Name)];
                    var zone = ZoneMembers(target);
                    var declared = target.FindAttribute(KnownNames.BusinessZoneAttribute)?.GetConstructorString(0);
                    if (zone.Count == 1 && declared is null) hits.Add(new Found(s, n, target, zone[0], 2));
                    else if (declared is not null && Declared(target, declared, null) is { } d && s.Count + d.Steps.Count <= MaxHops)
                        hits.Add(new Found([.. s, .. d.Steps], [.. n, .. d.Names], d.ZoneType, d.ZoneMember, 2));
                    else next.Add((target, s, n));
                }
            }
            if (hits.Count > 1 && hits.Skip(1).Any(h => !SymbolEqualityComparer.Default.Equals(h.ZoneType, hits[0].ZoneType)))
            {
                report?.Invoke(KeelDiagnostics.AmbiguousBusinessZone,
                    $"containment reaches {string.Join(" and ", hits.Select(h => h.ZoneType.Name + " (" + string.Join(".", h.Names) + ")"))}");
                return null;
            }
            if (hits.Count > 0) return hits[0];
            frontier = next;
        }
        return null;
    }

    private static List<string> ZoneMembers(INamedTypeSymbol type) =>
        [.. TypeHierarchy.Mapped(type).Where(p => p.HasAttribute(KnownNames.TimeZoneAttribute)).Select(p => p.Name)];

    private static IPropertySymbol? FindReference(INamedTypeSymbol type, string name)
    {
        foreach (var candidate in new[] { name, name + "Id" })
            if (TypeHierarchy.FindMapped(type, candidate) is { } p && MemberParser.ReferenceTarget(p) is { } target
                && target.HasAttribute(KnownNames.EntityAttribute))
                return p;
        return null;
    }

    private static bool IsContainment(IPropertySymbol p)
    {
        foreach (var a in p.GetAttributes())
            if (a.AttributeClass is { IsGenericType: true } c && c.OriginalDefinition.ToDisplayString() == KnownNames.ReferenceAttributeDefinition)
                return a.GetNamedBool("Containment", false);
        return false;
    }

    private static string StripId(string name) =>
        name.Length > 2 && name.EndsWith("Id", StringComparison.Ordinal) ? name.Substring(0, name.Length - 2) : name;

    private static (string? Module, string Class) ModuleOf(INamedTypeSymbol owner, INamedTypeSymbol target) =>
        SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, owner.ContainingAssembly)
            ? (null, target.Name)
            : (target.ContainingAssembly.GetModuleName() ?? "", target.Name);

    public static void Emit(SourceBuilder w, EntityModel model, BusinessZoneModel z)
    {
        var sources = new[] { "Declared", "Self", "Containment", "Scope" };
        var zoneId = (z.ZoneModule ?? model.Module) + "." + z.ZoneClass;
        var scope = z.ScopeClass is null ? "" : $", ScopeMember = {Literal(z.ScopeMember)}, ScopeEntityId = {Literal((z.ScopeModule ?? model.Module) + "." + z.ScopeClass)}";
        w.Line($"BusinessZone = new global::Keel.Metadata.BusinessZoneDescriptor {{ Path = {Literal(z.Path)}, " +
            $"Source = global::Keel.Metadata.BusinessZoneSource.{sources[z.Source]}, Steps = [{string.Join(", ", z.Steps.Select(s => Literal(s)))}], " +
            $"ZoneEntityId = {Literal(zoneId)}, ZoneMember = {Literal(z.ZoneMember)}{scope} }},");
    }
}
