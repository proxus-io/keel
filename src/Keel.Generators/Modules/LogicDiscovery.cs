using Keel.Generators.Common;
using Keel.Generators.Entities;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Keel.Generators.Modules;

/// <summary>
/// Finds <c>EntityLogic&lt;T&gt;</c> classes and <c>[Action]</c> methods of <c>EntityActions&lt;T&gt;</c> classes (symbol-free
/// results). Both are registered in the module manifest: no reflection or DI scanning at runtime.
/// </summary>
internal static class LogicDiscovery
{
    public static bool IsCandidateClass(SyntaxNode node) => node is ClassDeclarationSyntax { BaseList: not null };

    /// <summary>Null when the class does not derive from EntityLogic&lt;T&gt;.</summary>
    public static LogicResult? ParseLogic(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, ct) is not INamedTypeSymbol type) return null;
        var entity = GenericBaseArgument(type, KnownNames.EntityLogicDefinition);
        if (entity is null) return null;
        // Partial classes: handle the class once, at its first declaration carrying a base list.
        var first = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(ct)).OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.BaseList is not null);
        if (first is not null && first != ctx.Node) return null;

        var location = LocationInfo.From(type);
        if (ClassError(type, entity) is { } reason)
            return new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidLogic, location, type.Name, reason));
        return new(new LogicSource(type.GlobalName(), EntityId(entity)!), null);
    }

    /// <summary>Entity id marker of <c>Dashboard</c> classes in the views pipeline (they belong to no entity).</summary>
    public const string DashboardMarker = "$dashboard";

    /// <summary>Null when the class derives neither from EntityViews&lt;T&gt; nor from Dashboard (marked <see cref="DashboardMarker"/>).</summary>
    public static LogicResult? ParseViews(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, ct) is not INamedTypeSymbol type) return null;
        var entity = GenericBaseArgument(type, KnownNames.EntityViewsDefinition);
        if (entity is null) return ParseDashboard(ctx, type, ct);
        var first = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(ct)).OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.BaseList is not null);
        if (first is not null && first != ctx.Node) return null;

        var location = LocationInfo.From(type);
        if (ClassError(type, entity) is { } reason)
            return new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidEntityViews, location, type.Name, reason));
        return new(new LogicSource(type.GlobalName(), EntityId(entity)!), null);
    }

    private static LogicResult? ParseDashboard(GeneratorSyntaxContext ctx, INamedTypeSymbol type, CancellationToken ct)
    {
        var derives = false;
        for (var b = type.BaseType; b is not null && !derives; b = b.BaseType)
            derives = b.ToDisplayString() == KnownNames.DashboardDefinition;
        if (!derives) return null;
        var first = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(ct)).OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.BaseList is not null);
        if (first is not null && first != ctx.Node) return null;
        var location = LocationInfo.From(type);
        string? reason = null;
        if (type.IsAbstract || type.IsStatic) reason = "the class must not be abstract or static";
        else if (type.IsGenericType) reason = "the class must not be generic";
        else if (!IsReachable(type)) reason = "the class must be public or internal (and not nested in a generic or private type)";
        else if (!type.InstanceConstructors.Any(c => c.Parameters.Length == 0
                     && c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            reason = "the class needs a public or internal parameterless constructor";
        return reason is not null
            ? new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidEntityViews, location, type.Name, reason))
            : new(new LogicSource(type.GlobalName(), DashboardMarker), null);
    }

    /// <summary>Null when the class does not derive from EntityStateMachine&lt;T, TState&gt;.</summary>
    public static LogicResult? ParseStateMachines(GeneratorSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, ct) is not INamedTypeSymbol type) return null;
        var entity = GenericBaseArgument(type, KnownNames.EntityStateMachineDefinition);
        if (entity is null) return null;
        var first = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax(ct)).OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.BaseList is not null);
        if (first is not null && first != ctx.Node) return null;

        var location = LocationInfo.From(type);
        if (ClassError(type, entity) is { } reason)
            return new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidStateMachine, location, type.Name, reason));
        return new(new LogicSource(type.GlobalName(), EntityId(entity)!), null);
    }

    public static ActionResult ParseAction(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.TargetSymbol is not IMethodSymbol method) return new(null, EquatableArray<DiagnosticInfo>.Empty);
        var display = method.ContainingType.Name + "." + method.Name;
        var location = LocationInfo.From(method);
        var diagnostics = new List<DiagnosticInfo>();
        void Fail(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAction, location, display, reason));
        ActionResult Done() => new(null, diagnostics.ToEquatableArray());

        var type = method.ContainingType;
        var entity = GenericBaseArgument(type, KnownNames.EntityActionsDefinition);
        var target = entity is null ? GenericBaseArgument(type, KnownNames.InterfaceActionsDefinition) : null;
        var isApp = entity is null && target is null && ControllerDiscovery.DerivesFrom(type, KnownNames.AppActions);
        var appModule = isApp ? type.ContainingAssembly.GetModuleName() : null;
        void FailApp(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAppAction, location, display, reason));
        if (entity is null && target is null && !isApp)
        {
            Fail("its class must derive from EntityActions<T>, InterfaceActions<T> or AppActions");
            return Done();
        }
        if (entity is not null && ClassError(type, entity) is { } classError) { Fail(classError); return Done(); }
        if (entity is null && ShapeError(type) is { } shapeError) { Fail(shapeError); return Done(); }
        if (target is not null && ControllerDiscovery.TargetError(target) is { } targetError)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidInterfaceTarget, location, type.Name, target.ToDisplayString(), targetError));
            return Done();
        }
        if (isApp && appModule is null) { FailApp("the assembly has no [assembly: KeelModule]"); return Done(); }
        if (method.IsStatic || method.IsGenericMethod || method.IsAbstract
            || method.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
        {
            Fail("it must be a public or internal, non-static, non-generic method");
            return Done();
        }
        var returnName = method.ReturnType.ToDisplayString();
        var returnsTask = returnName == "System.Threading.Tasks.Task";
        if (!returnsTask && returnName != "System.Threading.Tasks.ValueTask") { Fail("it must return ValueTask or Task"); return Done(); }
        var subject = entity ?? target;
        var contextName = subject is null ? "AppActionContext" : $"ActionContext<{subject.Name}>";
        if (method.Parameters.Length is 0 or > 2
            || !IsContext(method.Parameters[0].Type, subject)
            || method.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            Fail($"its signature must be ({contextName} context) or ({contextName} context, P parameter)");
            return Done();
        }

        var attribute = ctx.Attributes[0];
        var choices = attribute.TryGetNamedArgument("Choices", out var c) && c.Kind == TypedConstantKind.Array && !c.IsNull
            ? c.Values.Select(v => v.Value as string).ToList()
            : null;
        var kind = 0;
        var parameterKind = ActionParameterKind.None;
        string? parameterType = null, choiceClrType = null;
        var choiceModels = new List<ActionChoiceModel>();
        if (method.Parameters.Length == 2)
        {
            var p = method.Parameters[1].Type;
            if (p is INamedTypeSymbol named && named.HasAttribute(KnownNames.ParametersObjectAttribute))
            {
                kind = 1;
                parameterKind = ActionParameterKind.Parameters;
                parameterType = named.GlobalName();
                if (choices is not null) Fail("Choices apply to single-choice actions (an enum or string parameter) only");
            }
            else if (p is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                kind = 2;
                parameterKind = ActionParameterKind.Enum;
                parameterType = enumType.GlobalName();
                choiceClrType = enumType.FullName();
                if (choices is not null) Fail("Choices cannot be combined with an enum parameter (the enum values are the choices)");
                choiceModels.AddRange(MemberParser.ParseEnumValues(enumType).Select(e => new ActionChoiceModel(e.Name, e.Caption)));
                if (choiceModels.Count == 0) Fail($"the enum '{enumType.Name}' has no values");
            }
            else if (p.SpecialType == SpecialType.System_String)
            {
                kind = 2;
                parameterKind = ActionParameterKind.String;
                if (choices is null || choices.Count == 0 || choices.Any(x => string.IsNullOrEmpty(x)) || choices.Distinct().Count() != choices.Count)
                    Fail("a string parameter requires distinct, non-empty Choices");
                else
                    choiceModels.AddRange(choices.Select(x => new ActionChoiceModel(x!, x!)));
            }
            else
            {
                Fail($"parameter type '{p.ToDisplayString()}' must be a [ParametersObject] class, an enum or string (with Choices)");
            }
        }
        else if (choices is not null)
        {
            Fail("Choices require a second (string) parameter");
        }

        var selection = attribute.TryGetNamedArgument("Selection", out var s) && s.Value is byte sb ? sb : 1;
        var operation = attribute.TryGetNamedArgument("RequiredOperation", out var o) && o.Value is byte ob ? ob : 2;
        if (operation is not (1 or 2)) Fail("RequiredOperation must be Operations.Read or Operations.Write");
        var targetCriteria = attribute.GetNamedString("TargetCriteria");
        if (isApp)
        {
            if (attribute.TryGetNamedArgument("Selection", out _) && selection != 0) FailApp("app actions have no targets (omit Selection or use Selection.None)");
            if (targetCriteria is not null) FailApp("app actions have no targets, so TargetCriteria does not apply");
            if (attribute.TryGetNamedArgument("RequiredOperation", out _)) FailApp("RequiredOperation does not apply: app actions are denied unless a role allows them (AllowAction)");
            selection = 0;
        }
        else if (targetCriteria is not null)
        {
            if (selection == 0) Fail("TargetCriteria requires targets (Selection is None)");
            else if (CriteriaCheck.Validate(targetCriteria, LogicParser.FieldsOf(subject!)) is { } error)
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidCriteria, LocationInfo.From(attribute) ?? location,
                    "TargetCriteria", display, error));
        }
        if (diagnostics.Count > 0) return Done();

        var entityId = entity is null ? "" : EntityId(entity)!;
        return new(new ActionModel
        {
            Id = isApp ? appModule + ".App." + method.Name : entity is null ? "" : entityId + "." + method.Name,
            EntityId = entityId,
            IsApp = isApp,
            Target = target?.FullName(),
            Location = location,
            Name = method.Name,
            Caption = attribute.GetNamedString("Caption") ?? Naming.ToWords(method.Name),
            Selection = selection,
            Kind = kind,
            TargetCriteria = targetCriteria,
            Confirmation = attribute.GetNamedString("Confirmation"),
            Category = attribute.GetNamedString("Category"),
            Icon = attribute.GetNamedString("Icon"),
            RequiredOperation = operation,
            Order = attribute.GetNamedInt("Order", 0),
            ActionsType = type.GlobalName(),
            EntityType = subject?.GlobalName() ?? "",
            ParameterKind = parameterKind,
            ParameterType = parameterType,
            ChoiceClrType = choiceClrType,
            Choices = choiceModels.ToEquatableArray(),
            ReturnsTask = returnsTask,
        }, EquatableArray<DiagnosticInfo>.Empty);
    }

    /// <summary>T of the first base class whose definition is <paramref name="definition"/>.</summary>
    internal static INamedTypeSymbol? GenericBaseArgument(INamedTypeSymbol type, string definition)
    {
        for (var b = type.BaseType; b is not null; b = b.BaseType)
            if (b.IsGenericType && b.OriginalDefinition.ToDisplayString() == definition)
                return b.TypeArguments[0] as INamedTypeSymbol;
        return null;
    }

    /// <summary>The first parameter: <c>ActionContext&lt;subject&gt;</c>, or <c>AppActionContext</c> when there is no subject.</summary>
    private static bool IsContext(ITypeSymbol type, INamedTypeSymbol? subject) => subject is null
        ? type.ToDisplayString() == KnownNames.AppActionContext
        : type is INamedTypeSymbol { IsGenericType: true } contextType
          && contextType.OriginalDefinition.ToDisplayString() == KnownNames.ActionContextDefinition
          && SymbolEqualityComparer.Default.Equals(contextType.TypeArguments[0], subject);

    /// <summary>Requirements of every generated-instantiated class (logic, actions, views).</summary>
    internal static string? ShapeError(INamedTypeSymbol type)
    {
        if (type.IsAbstract || type.IsStatic) return "the class must not be abstract or static";
        if (type.IsGenericType) return "the class must not be generic";
        if (!IsReachable(type)) return "the class must be public or internal (and not nested in a generic or private type)";
        if (!type.InstanceConstructors.Any(c => c.Parameters.Length == 0
                && c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            return "the class needs a public or internal parameterless constructor";
        return null;
    }

    /// <summary>Shared requirements of logic and actions classes.</summary>
    private static string? ClassError(INamedTypeSymbol type, INamedTypeSymbol entity)
    {
        if (ShapeError(type) is { } shape) return shape;
        if (!entity.HasAttribute(KnownNames.EntityAttribute)) return $"'{entity.Name}' is not an [Entity] class";
        if (EntityId(entity) is null) return $"the assembly of '{entity.Name}' has no [assembly: KeelModule]";
        return null;
    }

    internal static string? EntityId(INamedTypeSymbol entity) =>
        entity.ContainingAssembly.GetModuleName() is { } module ? module + "." + entity.Name : null;

    private static bool IsReachable(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.ContainingType)
        {
            if (type.ContainingType is not null && type.ContainingType.IsGenericType) return false;
            if (type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                return false;
        }
        return true;
    }
}
