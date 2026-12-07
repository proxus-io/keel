using Keel.Generators.Common;

namespace Keel.Generators.Modules;

/// <summary>
/// A valid <c>EntityLogic&lt;T&gt;</c> class: instantiated by the manifest with <c>new {TypeName}()</c>. For <c>InterfaceLogic&lt;T&gt;</c>,
/// <see cref="Target"/> is T's full name: before expansion <see cref="EntityId"/> is empty, after it the bound entity
/// (<c>new BoundLogic(new {TypeName}(), "{EntityId}")</c>). <c>GlobalLogic</c> classes carry <see cref="ControllerDiscovery.GlobalMarker"/>.
/// </summary>
internal sealed record LogicSource(string TypeName, string EntityId, string? Target = null, LocationInfo? Location = null);

internal sealed record LogicResult(LogicSource? Source, DiagnosticInfo? Diagnostic);

/// <summary>How the second parameter of an action method is supplied.</summary>
internal enum ActionParameterKind : byte { None, Parameters, Enum, String }

internal sealed record ActionChoiceModel(string Value, string Caption);

/// <summary>Symbol-free description of one [Action] method.</summary>
internal sealed record ActionModel
{
    public string Id { get; init; } = "";
    public string EntityId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Caption { get; init; } = "";
    public int Selection { get; init; }
    /// <summary>0 Simple, 1 Popup, 2 SingleChoice (Keel.Metadata.ActionKind).</summary>
    public int Kind { get; init; }
    public string? TargetCriteria { get; init; }
    public string? Confirmation { get; init; }
    public string? Category { get; init; }
    public string? Icon { get; init; }
    public int RequiredOperation { get; init; }
    public int Order { get; init; }
    /// <summary>global:: name of the EntityActions&lt;T&gt; class.</summary>
    public string ActionsType { get; init; } = "";
    /// <summary>global:: name of T.</summary>
    public string EntityType { get; init; } = "";
    public ActionParameterKind ParameterKind { get; init; }
    /// <summary>global:: name of the parameters object or enum.</summary>
    public string? ParameterType { get; init; }
    /// <summary>The enum's CLR name (informational, single choice with an enum).</summary>
    public string? ChoiceClrType { get; init; }
    public EquatableArray<ActionChoiceModel> Choices { get; init; } = EquatableArray<ActionChoiceModel>.Empty;
    /// <summary>The method returns Task (wrapped into a ValueTask) instead of ValueTask.</summary>
    public bool ReturnsTask { get; init; }
    /// <summary>An <c>AppActions</c> method: no entity, <c>AppActionContext</c>, id <c>{Module}.App.{Method}</c>.</summary>
    public bool IsApp { get; init; }
    /// <summary><c>InterfaceActions&lt;T&gt;</c>: T's full name. Set on the template and kept (as DeclaredFor) on every expansion.</summary>
    public string? Target { get; init; }
    /// <summary>Expanded interface actions: <c>{Module}.*.{Method}</c>.</summary>
    public string? Group { get; init; }
    /// <summary>Where the method is declared (diagnostics of the expansion).</summary>
    public LocationInfo? Location { get; init; }
}

internal sealed record ActionResult(ActionModel? Model, EquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>An [Entity] of the compilation with the interfaces it implements and its [EntityBase] bases (full names).</summary>
internal sealed record EntityTargets(string EntityId, string Name, EquatableArray<string> Targets);

/// <summary>Logic and actions after binding interface logic / actions to the implementing entities.</summary>
internal sealed record Expansion(EquatableArray<LogicSource> Logic, EquatableArray<string> GlobalLogic, EquatableArray<ActionModel> Actions,
    EquatableArray<ActionModel> AppActions, EquatableArray<DiagnosticInfo> Diagnostics);
