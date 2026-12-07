using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Keel.Generators.Modules;

/// <summary>
/// XAF-style controllers that are not written for one entity: <c>GlobalLogic</c> classes (every entity; registered as is),
/// <c>InterfaceLogic&lt;T&gt;</c> classes and <c>InterfaceActions&lt;T&gt;</c> methods (bound at compile time to every [Entity] of the module
/// that implements the interface / derives from the [EntityBase] class T) and <c>AppActions</c> methods (no entity). The expansion uses
/// only symbol-free models (<see cref="EntityTargets"/>), so the runtime never scans types.
/// </summary>
internal static class ControllerDiscovery
{
    /// <summary>Entity id marker of <c>GlobalLogic</c> classes in the shared logic pipeline.</summary>
    public const string GlobalMarker = "$global";

    public static bool DerivesFrom(INamedTypeSymbol type, string fullName)
    {
        for (var b = type.BaseType; b is not null; b = b.BaseType)
            if (b.ToDisplayString() == fullName) return true;
        return false;
    }

    /// <summary>Null when the class derives neither from GlobalLogic nor from InterfaceLogic&lt;T&gt;.</summary>
    public static LogicResult? ParseShared(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, ct) is not INamedTypeSymbol type) return null;
        var target = LogicDiscovery.GenericBaseArgument(type, KnownNames.InterfaceLogicDefinition);
        var global = target is null && DerivesFrom(type, KnownNames.GlobalLogic);
        if (target is null && !global) return null;
        // Only module assemblies register logic; elsewhere (hosts, tests) such classes are registered by hand, if at all.
        if (type.ContainingAssembly.GetModuleName() is null) return null;
        var first = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(ct)).OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.BaseList is not null);
        if (first is not null && first != ctx.Node) return null;

        var location = LocationInfo.From(type);
        if (LogicDiscovery.ShapeError(type) is { } reason)
            return new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidLogic, location, type.Name, reason));
        if (global) return new(new LogicSource(type.GlobalName(), GlobalMarker), null);
        if (TargetError(target!) is { } targetError)
            return new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidInterfaceTarget, location, type.Name, target!.ToDisplayString(), targetError));
        return new(new LogicSource(type.GlobalName(), "", target!.FullName(), location), null);
    }

    /// <summary>Why <paramref name="target"/> cannot be the T of InterfaceLogic / InterfaceActions (KEEL065), or null.</summary>
    public static string? TargetError(INamedTypeSymbol target)
    {
        if (target.HasAttribute(KnownNames.EntityAttribute))
            return "it is an [Entity]: use EntityLogic<T> / EntityActions<T> for one entity";
        if (target.TypeKind == TypeKind.Interface) return null;
        if (target.TypeKind == TypeKind.Class && target.HasAttribute(KnownNames.EntityBaseAttribute)) return null;
        return "T must be an interface or an [EntityBase] class implemented by [Entity] classes";
    }

    /// <summary>The interfaces and [EntityBase] bases of an [Entity] (null when the assembly has no module).</summary>
    public static EntityTargets? ParseTargets(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol type || LogicDiscovery.EntityId(type) is not { } id) return null;
        var targets = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var i in type.AllInterfaces) targets.Add(i.FullName());
        for (var b = type.BaseType; b is not null && b.SpecialType != SpecialType.System_Object; b = b.BaseType)
            if (b.HasAttribute(KnownNames.EntityBaseAttribute)) targets.Add(b.FullName());
        ct.ThrowIfCancellationRequested();
        return new EntityTargets(id, type.Name, targets.ToEquatableArray());
    }

    /// <summary>
    /// Binds interface logic to its implementing entities (<c>new BoundLogic(..)</c> per entity) and expands interface action templates to
    /// <c>{Module}.{Entity}.{Method}</c> with group <c>{Module}.*.{Method}</c>. KEEL064: a target nobody implements; KEEL066: an
    /// expanded id that collides with another action of the entity; KEEL067: app actions next to an entity named <c>App</c>.
    /// </summary>
    public static Expansion Expand(string? module, EquatableArray<LogicSource> shared, EquatableArray<ActionModel> actions,
        EquatableArray<EntityTargets> entities)
    {
        var diagnostics = new List<DiagnosticInfo>();
        var logic = new List<LogicSource>();
        var global = shared.Where(l => l.EntityId == GlobalMarker).Select(l => l.TypeName).ToList();
        List<EntityTargets> Implementing(string target) => entities.Where(e => e.Targets.Contains(target)).OrderBy(e => e.EntityId, StringComparer.Ordinal).ToList();

        foreach (var l in shared.Where(l => l.Target is not null))
        {
            var bound = Implementing(l.Target!);
            if (bound.Count == 0)
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.NoImplementingEntity, l.Location, Short(l.TypeName), l.Target!));
            logic.AddRange(bound.Select(e => l with { EntityId = e.EntityId }));
        }

        var expanded = new List<ActionModel>();
        foreach (var a in actions.Where(a => !a.IsApp))
        {
            if (a.Target is null) { expanded.Add(a); continue; }
            var bound = Implementing(a.Target);
            if (bound.Count == 0)
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.NoImplementingEntity, a.Location, Short(a.ActionsType) + "." + a.Name, a.Target));
            foreach (var e in bound)
                expanded.Add(a with
                {
                    Id = e.EntityId + "." + a.Name,
                    EntityId = e.EntityId,
                    Group = module is null ? null : module + ".*." + a.Name,
                });
        }
        foreach (var g in expanded.GroupBy(a => a.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            var sources = string.Join(", ", g.Select(a => Short(a.ActionsType)).Distinct());
            foreach (var a in g.Where(a => a.Target is not null))
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.AmbiguousExpandedAction, a.Location, g.Key, Short(a.ActionsType), sources));
        }

        var app = actions.Where(a => a.IsApp).ToList();
        if (app.Count > 0 && entities.Any(e => e.Name == "App"))
            foreach (var a in app)
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAppAction, a.Location, a.Id,
                    "the module has an entity named 'App', whose action ids would share the prefix '{Module}.App.'"));

        // Locations served the diagnostics only: dropped so that moving code does not re-emit the manifest.
        return new Expansion(
            logic.Select(l => l with { Location = null }).OrderBy(l => l.TypeName, StringComparer.Ordinal)
                .ThenBy(l => l.EntityId, StringComparer.Ordinal).ToEquatableArray(),
            global.OrderBy(n => n, StringComparer.Ordinal).ToEquatableArray(),
            expanded.Select(a => a with { Location = null }).OrderBy(a => a.Id, StringComparer.Ordinal).ToEquatableArray(),
            app.Select(a => a with { Location = null }).OrderBy(a => a.Id, StringComparer.Ordinal).ToEquatableArray(),
            diagnostics.ToEquatableArray());
    }

    private static string Short(string globalName)
    {
        var dot = globalName.LastIndexOf('.');
        return dot < 0 ? globalName.Replace("global::", "") : globalName.Substring(dot + 1);
    }
}
