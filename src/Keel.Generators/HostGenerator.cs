using Keel.Generators.Common;
using Keel.Generators.Hosting;
using Microsoft.CodeAnalysis;

namespace Keel.Generators;

/// <summary>
/// For an assembly with <c>[assembly: KeelHost]</c>, emits <c>Keel.Generated.KeelModules.All</c>: one instance of every
/// referenced module manifest, topologically ordered by DependsOn.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class HostGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var host = context.CompilationProvider
            .Select(static (compilation, ct) => HostModelBuilder.Build(compilation, ct))
            .WithTrackingName(TrackingNames.Host);

        context.RegisterSourceOutput(host, static (spc, model) =>
        {
            if (model is null) return;
            foreach (var diagnostic in model.Diagnostics) spc.ReportDiagnostic(diagnostic.ToDiagnostic());
            spc.AddSource("Keel.Generated.KeelModules.g.cs", HostEmitter.Emit(model));
        });
    }
}
