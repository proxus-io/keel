using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Keel.Generators.Entities;

/// <summary>
/// Shared incremental pipeline for [Entity], [Telemetry] and [ParametersObject] classes. The transform yields symbol-free
/// <see cref="ParsedEntity"/> values; the module name (from the assembly's [KeelModule]) is combined equatably.
/// </summary>
internal static class EntityPipeline
{
    public static (IncrementalValuesProvider<EntityResult> Entities, IncrementalValuesProvider<EntityResult> Telemetry,
        IncrementalValuesProvider<EntityResult> Parameters) Create(IncrementalGeneratorInitializationContext context)
    {
        var module = context.CompilationProvider
            .Select(static (compilation, _) => compilation.Assembly.GetModuleName())
            .WithTrackingName(TrackingNames.ModuleName);

        var entities = context.SyntaxProvider
            .ForAttributeWithMetadataName(KnownNames.EntityAttribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => EntityParser.Parse(ctx, telemetry: false, ct))
            .WithTrackingName(TrackingNames.ParsedEntities)
            .Combine(module)
            .Select(static (pair, _) => Resolve(pair.Left, pair.Right))
            .WithTrackingName(TrackingNames.ResolvedEntities);

        var telemetry = context.SyntaxProvider
            .ForAttributeWithMetadataName(KnownNames.TelemetryAttribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => EntityParser.Parse(ctx, telemetry: true, ct))
            .WithTrackingName(TrackingNames.ParsedTelemetry)
            .Combine(module)
            .Select(static (pair, _) => Resolve(pair.Left, pair.Right))
            .WithTrackingName(TrackingNames.ResolvedTelemetry);

        var parameters = context.SyntaxProvider
            .ForAttributeWithMetadataName(KnownNames.ParametersObjectAttribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => EntityParser.Parse(ctx, ModelKind.Parameters, ct))
            .WithTrackingName(TrackingNames.ParsedParameters)
            .Combine(module)
            .Select(static (pair, _) => Resolve(pair.Left, pair.Right))
            .WithTrackingName(TrackingNames.ResolvedParameters);

        return (entities, telemetry, parameters);
    }

    public static IncrementalValuesProvider<EntityModel> Models(IncrementalValuesProvider<EntityResult> results, string trackingName) =>
        results
            .Where(static r => r.Model is not null)
            .Select(static (r, _) => r.Model!)
            .WithTrackingName(trackingName);

    private static EntityResult Resolve(ParsedEntity parsed, string? module)
    {
        if (parsed.Model is not { } model) return new(null, parsed.Diagnostics);
        if (module is null)
        {
            return new(null, new EquatableArray<DiagnosticInfo>(
                [DiagnosticInfo.Create(KeelDiagnostics.MissingModule, parsed.Location, model.ClassName)]));
        }
        var schema = model.SchemaOverride ?? Naming.ToSnakeCase(module);
        if (!Naming.IsValidSqlIdentifier(schema))
        {
            return new(null, new EquatableArray<DiagnosticInfo>(
                [DiagnosticInfo.Create(KeelDiagnostics.InvalidIdentifier, parsed.Location, "Schema name", schema)]));
        }
        return new(model with { Module = module, Schema = schema }, EquatableArray<DiagnosticInfo>.Empty);
    }
}
