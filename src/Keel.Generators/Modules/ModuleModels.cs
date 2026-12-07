using Keel.Generators.Common;

namespace Keel.Generators.Modules;

/// <summary>A valid [KeelRoles] method: <c>{TypeName}.{MethodName}()</c>.</summary>
internal sealed record RoleSource(string TypeName, string MethodName);

internal sealed record RoleSourceResult(RoleSource? Source, DiagnosticInfo? Diagnostic);

/// <summary>Everything needed to emit <c>{Name}ModuleManifest</c>.</summary>
internal sealed record ManifestModel(
    string Name,
    string Namespace,
    EquatableArray<string> DependsOn,
    EquatableArray<string> Entities,
    EquatableArray<RoleSource> Roles,
    EquatableArray<string> ParametersObjects,
    EquatableArray<LogicSource> Logic,
    EquatableArray<ActionModel> Actions,
    EquatableArray<LogicSource> Views,
    EquatableArray<TranslationFileModel> Translations,
    EquatableArray<LogicSource> StateMachines)
{
    public string ClassName => Name + "ModuleManifest";
    /// <summary>global:: names of the module's GlobalLogic classes.</summary>
    public EquatableArray<string> GlobalLogic { get; init; } = EquatableArray<string>.Empty;
    /// <summary>The module's AppActions methods.</summary>
    public EquatableArray<ActionModel> AppActions { get; init; } = EquatableArray<ActionModel>.Empty;
}
