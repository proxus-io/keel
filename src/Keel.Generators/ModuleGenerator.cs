using Keel.Generators.Common;
using Keel.Generators.Entities;
using Keel.Generators.Modules;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Keel.Generators;

/// <summary>
/// For an assembly with <c>[assembly: KeelModule("Name")]</c>, emits <c>{Name}ModuleManifest</c> (all entity descriptors
/// of the assembly + roles from [KeelRoles] methods + parameters objects, entity logic and actions) and <c>[assembly: KeelModuleManifest(typeof(...))]</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ModuleGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var module = context.CompilationProvider
            .Select(static (compilation, _) => ModuleParser.Read(compilation))
            .WithTrackingName(TrackingNames.ModuleInfo);

        var (entities, telemetry, parameters) = EntityPipeline.Create(context);
        var entityNames = EntityPipeline.Models(entities, TrackingNames.EntityModels).Select(static (m, _) => m.FullName).Collect()
            .Combine(EntityPipeline.Models(telemetry, TrackingNames.TelemetryModels).Select(static (m, _) => m.FullName).Collect())
            .Select(static (pair, _) => pair.Left.Concat(pair.Right).OrderBy(n => n, StringComparer.Ordinal).ToEquatableArray())
            .WithTrackingName(TrackingNames.EntityRefs);

        var parameterNames = EntityPipeline.Models(parameters, TrackingNames.ParametersModels).Select(static (m, _) => m.FullName).Collect()
            .Select(static (all, _) => all.OrderBy(n => n, StringComparer.Ordinal).ToEquatableArray());

        var logic = context.SyntaxProvider
            .CreateSyntaxProvider(static (node, _) => LogicDiscovery.IsCandidateClass(node), static (ctx, ct) => LogicDiscovery.ParseLogic(ctx, ct))
            .Where(static r => r is not null)
            .Select(static (r, _) => r!)
            .WithTrackingName(TrackingNames.Logic);
        context.RegisterSourceOutput(logic.Where(static r => r.Diagnostic is not null),
            static (spc, r) => spc.ReportDiagnostic(r.Diagnostic!.ToDiagnostic()));
        var logicSources = logic.Where(static r => r.Source is not null).Select(static (r, _) => r.Source!).Collect()
            .Select(static (all, _) => all.Distinct().OrderBy(l => l.TypeName, StringComparer.Ordinal).ToEquatableArray());

        var views = context.SyntaxProvider
            .CreateSyntaxProvider(static (node, _) => LogicDiscovery.IsCandidateClass(node), static (ctx, ct) => LogicDiscovery.ParseViews(ctx, ct))
            .Where(static r => r is not null)
            .Select(static (r, _) => r!)
            .WithTrackingName(TrackingNames.Views);
        context.RegisterSourceOutput(views.Where(static r => r.Diagnostic is not null),
            static (spc, r) => spc.ReportDiagnostic(r.Diagnostic!.ToDiagnostic()));
        var viewSources = views.Where(static r => r.Source is not null).Select(static (r, _) => r.Source!).Collect()
            .Select(static (all, _) => all.Distinct().OrderBy(l => l.TypeName, StringComparer.Ordinal).ToEquatableArray());

        var machines = context.SyntaxProvider
            .CreateSyntaxProvider(static (node, _) => LogicDiscovery.IsCandidateClass(node), static (ctx, ct) => LogicDiscovery.ParseStateMachines(ctx, ct))
            .Where(static r => r is not null)
            .Select(static (r, _) => r!)
            .WithTrackingName(TrackingNames.StateMachines);
        context.RegisterSourceOutput(machines.Where(static r => r.Diagnostic is not null),
            static (spc, r) => spc.ReportDiagnostic(r.Diagnostic!.ToDiagnostic()));
        var machineSources = machines.Where(static r => r.Source is not null).Select(static (r, _) => r.Source!).Collect()
            .Select(static (all, _) => all.Distinct().OrderBy(l => l.TypeName, StringComparer.Ordinal).ToEquatableArray());

        var actions = context.SyntaxProvider
            .ForAttributeWithMetadataName(KnownNames.ActionAttribute,
                static (node, _) => node is MethodDeclarationSyntax,
                static (ctx, ct) => LogicDiscovery.ParseAction(ctx, ct))
            .WithTrackingName(TrackingNames.Actions);
        context.RegisterSourceOutput(actions.SelectMany(static (r, _) => r.Diagnostics),
            static (spc, d) => spc.ReportDiagnostic(d.ToDiagnostic()));
        var actionModels = actions.Where(static r => r.Model is not null).Select(static (r, _) => r.Model!).Collect()
            .Select(static (all, _) => all.OrderBy(a => a.Id, StringComparer.Ordinal).ToEquatableArray());

        var shared = context.SyntaxProvider
            .CreateSyntaxProvider(static (node, _) => LogicDiscovery.IsCandidateClass(node), static (ctx, ct) => ControllerDiscovery.ParseShared(ctx, ct))
            .Where(static r => r is not null)
            .Select(static (r, _) => r!)
            .WithTrackingName(TrackingNames.SharedLogic);
        context.RegisterSourceOutput(shared.Where(static r => r.Diagnostic is not null),
            static (spc, r) => spc.ReportDiagnostic(r.Diagnostic!.ToDiagnostic()));
        var sharedSources = shared.Where(static r => r.Source is not null).Select(static (r, _) => r.Source!).Collect()
            .Select(static (all, _) => all.Distinct().OrderBy(l => l.TypeName, StringComparer.Ordinal).ToEquatableArray());
        var entityTargets = context.SyntaxProvider
            .ForAttributeWithMetadataName(KnownNames.EntityAttribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => ControllerDiscovery.ParseTargets(ctx, ct))
            .Where(static t => t is not null)
            .Select(static (t, _) => t!)
            .Collect()
            .Select(static (all, _) => all.Distinct().OrderBy(t => t.EntityId, StringComparer.Ordinal).ToEquatableArray())
            .WithTrackingName(TrackingNames.EntityTargets);
        var expansion = module.Select(static (m, _) => m.Name).Combine(sharedSources).Combine(actionModels).Combine(entityTargets)
            .Select(static (pair, _) => ControllerDiscovery.Expand(pair.Left.Left.Left, pair.Left.Left.Right, pair.Left.Right, pair.Right))
            .WithTrackingName(TrackingNames.Expansion);
        context.RegisterSourceOutput(expansion.SelectMany(static (e, _) => e.Diagnostics),
            static (spc, d) => spc.ReportDiagnostic(d.ToDiagnostic()));

        var roles = context.SyntaxProvider
            .ForAttributeWithMetadataName(KnownNames.KeelRolesAttribute,
                static (node, _) => node is MethodDeclarationSyntax,
                static (ctx, ct) => ModuleParser.ParseRoles(ctx, ct))
            .WithTrackingName(TrackingNames.Roles);

        context.RegisterSourceOutput(roles.Where(static r => r.Diagnostic is not null),
            static (spc, r) => spc.ReportDiagnostic(r.Diagnostic!.ToDiagnostic()));

        var roleSources = roles
            .Where(static r => r.Source is not null)
            .Select(static (r, _) => r.Source!)
            .Collect()
            .Select(static (all, _) => all.OrderBy(r => r.TypeName, StringComparer.Ordinal)
                .ThenBy(r => r.MethodName, StringComparer.Ordinal).ToEquatableArray());

        var translations = context.AdditionalTextsProvider
            .Where(static t => TranslationParser.IsTranslationFile(t.Path))
            .Select(static (t, ct) => TranslationParser.Parse(t.Path, t.GetText(ct)?.ToString()))
            .WithTrackingName(TrackingNames.Translations);
        context.RegisterSourceOutput(translations.Where(static r => r.Diagnostic is not null),
            static (spc, r) => spc.ReportDiagnostic(r.Diagnostic!.ToDiagnostic()));
        var translationModels = translations.Where(static r => r.Model is not null).Select(static (r, _) => r.Model!).Collect()
            .Select(static (all, _) => all.OrderBy(t => t.Locale, StringComparer.Ordinal).ToEquatableArray());

        var logicParts = parameterNames.Combine(logicSources).Combine(expansion).Combine(viewSources).Combine(translationModels)
            .Combine(machineSources)
            .Select(static (pair, _) => new LogicParts(pair.Left.Left.Left.Left.Left, pair.Left.Left.Left.Left.Right, pair.Left.Left.Left.Right,
                pair.Left.Left.Right, pair.Left.Right, pair.Right));
        var manifest = module.Combine(entityNames).Combine(roleSources).Combine(logicParts)
            .Select(static (pair, _) => Build(pair.Left.Left.Left, pair.Left.Left.Right, pair.Left.Right, pair.Right))
            .WithTrackingName(TrackingNames.Manifest);

        var vocabulary = context.CompilationProvider.Select(static (compilation, _) => VocabularyParser.Read(compilation));
        context.RegisterSourceOutput(vocabulary.Combine(module), static (spc, pair) => VocabularyParser.Output(spc, pair.Left, pair.Right));

        context.RegisterSourceOutput(manifest, static (spc, result) =>
        {
            if (result.Diagnostic is { } diagnostic) spc.ReportDiagnostic(diagnostic.ToDiagnostic());
            if (result.Model is { } model) spc.AddSource(model.ClassName + ".g.cs", ModuleEmitter.Emit(model));
        });
    }

    private static ManifestResult Build(ModuleInfo module, EquatableArray<string> entities, EquatableArray<RoleSource> roles, LogicParts logic)
    {
        if (module.Name is null) return new(null, null);
        if (!Naming.IsValidCSharpIdentifier(module.Name))
            return new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidIdentifier, module.Location, "Module name", module.Name));
        var expansion = logic.Expansion;
        return new(new ManifestModel(module.Name, module.RootNamespace, module.DependsOn, entities, roles,
            logic.ParametersObjects, logic.Logic.Concat(expansion.Logic).ToEquatableArray(), expansion.Actions, logic.Views, logic.Translations, logic.StateMachines)
        {
            GlobalLogic = expansion.GlobalLogic,
            AppActions = expansion.AppActions,
        }, null);
    }

    private sealed record LogicParts(EquatableArray<string> ParametersObjects, EquatableArray<LogicSource> Logic, Expansion Expansion,
        EquatableArray<LogicSource> Views, EquatableArray<TranslationFileModel> Translations, EquatableArray<LogicSource> StateMachines);

    private sealed record ManifestResult(ManifestModel? Model, DiagnosticInfo? Diagnostic);
}
