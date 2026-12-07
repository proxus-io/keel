using Keel.Generators.Common;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Modules;

internal static class ModuleEmitter
{
    public static string Emit(ManifestModel model)
    {
        var fullName = $"global::{model.Namespace}.{model.ClassName}";
        var w = new SourceBuilder().Header();
        w.Line($"[assembly: global::Keel.KeelModuleManifest(typeof({fullName}))]").Line();
        w.Line($"namespace {model.Namespace};").Line();
        w.Line($"/// <summary>Generated manifest of the Keel module '{model.Name}'.</summary>");
        w.Line($"public sealed partial class {model.ClassName} : global::Keel.Modules.KeelModuleManifest");
        w.Open();
        w.Line($"public const string ModuleName = {Literal(model.Name)};");
        w.Line();
        w.Line("private global::Keel.Security.RoleDefinition[]? _roles;");
        w.Line();
        w.Line("public override string Name => ModuleName;");
        w.Line();
        w.Line($"public override global::System.Collections.Generic.IReadOnlyList<string> DependsOn {{ get; }} = [{string.Join(", ", model.DependsOn.Select(d => Literal(d)))}];");
        w.Line();
        const string entitiesProperty = "public override global::System.Collections.Generic.IReadOnlyList<global::Keel.Metadata.EntityDescriptor> Entities { get; } =";
        if (model.Entities.IsEmpty)
        {
            w.Line(entitiesProperty + " [];");
        }
        else
        {
            w.Line(entitiesProperty);
            w.Open("[");
            foreach (var entity in model.Entities) w.Line($"global::{entity}.Descriptor,");
            w.Close("];");
        }
        w.Line();
        w.Line("public override global::System.Collections.Generic.IEnumerable<global::Keel.Security.RoleDefinition> Roles =>");
        if (model.Roles.IsEmpty)
        {
            w.Line("    _roles ??= [];");
        }
        else
        {
            w.Line("    _roles ??=");
            w.Line("    [");
            foreach (var role in model.Roles) w.Line($"        .. {role.TypeName}.{role.MethodName}(),");
            w.Line("    ];");
        }
        ActionEmitter.EmitLogic(w, model);
        if (!model.Translations.IsEmpty)
        {
            w.Line();
            w.Line("public override global::System.Collections.Generic.IReadOnlyList<global::Keel.I18n.TranslationSet> Translations { get; } =");
            w.Open("[");
            foreach (var set in model.Translations)
            {
                w.Line($"new({Literal(set.Locale)},");
                w.Open("[");
                foreach (var e in set.Entries) w.Line($"new({Literal(e.Key)}, {Literal(e.Text)}),");
                w.Close("]),");
            }
            w.Close("];");
        }
        w.Close();
        return w.ToString();
    }
}
