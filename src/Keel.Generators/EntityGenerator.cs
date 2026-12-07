using Keel.Generators.Common;
using Keel.Generators.Entities;
using Microsoft.CodeAnalysis;

namespace Keel.Generators;

/// <summary>
/// Emits, for every partial [Entity]/[Telemetry]/[ParametersObject] class, a partial implementing <c>Keel.Data.IKeelEntity&lt;T&gt;</c>:
/// the static <c>EntityDescriptor Descriptor</c>, <c>Read</c>/<c>Write</c> accessors, <c>EntityId</c> and <c>Fields</c> constants.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class EntityGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var (entities, telemetry, parameters) = EntityPipeline.Create(context);
        Register(context, entities, TrackingNames.EntityModels);
        Register(context, telemetry, TrackingNames.TelemetryModels);
        Register(context, parameters, TrackingNames.ParametersModels);
    }

    private static void Register(IncrementalGeneratorInitializationContext context, IncrementalValuesProvider<EntityResult> results, string trackingName)
    {
        var models = EntityPipeline.Models(results, trackingName);
        context.RegisterSourceOutput(models, static (spc, model) =>
            spc.AddSource(model.FullName + ".g.cs", EntityEmitter.Emit(model)));

        var diagnostics = results.SelectMany(static (r, _) => r.Diagnostics);
        context.RegisterSourceOutput(diagnostics, static (spc, diagnostic) => spc.ReportDiagnostic(diagnostic.ToDiagnostic()));
    }
}
