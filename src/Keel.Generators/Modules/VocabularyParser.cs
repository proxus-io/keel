using Keel.Generators.Common;
using Keel.Generators.Entities;
using Microsoft.CodeAnalysis;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Modules;

/// <summary>Result of <see cref="VocabularyParser.Read"/>: the valid declarations (declaration order) and the problems (KEEL053).</summary>
internal sealed record VocabularyResult(EquatableArray<VocabularyModel> Prefixes, EquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>
/// <c>[assembly: KeelVocabulary(prefix, iri)]</c> of a module: validated once per compilation (KEEL053) and emitted as the manifest's
/// <c>Vocabularies</c> override (a second part of the partial manifest class).
/// </summary>
internal static class VocabularyParser
{
    public static VocabularyResult Read(Compilation compilation)
    {
        var prefixes = new List<VocabularyModel>();
        var diagnostics = new List<DiagnosticInfo>();
        foreach (var a in compilation.Assembly.FindAttributes(KnownNames.KeelVocabularyAttribute))
        {
            var (prefix, iri) = (a.GetConstructorString(0), a.GetConstructorString(1));
            var why = SemanticIdSyntax.VocabularyError(prefix, iri)
                ?? (prefixes.Exists(p => p.Prefix == prefix) ? $"prefix '{prefix}' is declared more than once" : null);
            if (why is not null)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidSemanticDeclaration, LocationInfo.From(a), "assembly", why));
                continue;
            }
            prefixes.Add(new VocabularyModel(prefix!, iri!));
        }
        return new VocabularyResult(prefixes.ToEquatableArray(), diagnostics.ToEquatableArray());
    }

    public static void Output(SourceProductionContext spc, VocabularyResult result, ModuleInfo module)
    {
        foreach (var d in result.Diagnostics) spc.ReportDiagnostic(d.ToDiagnostic());
        if (result.Prefixes.IsEmpty || module.Name is null || !IsValidCSharpIdentifier(module.Name)) return;
        var w = new SourceBuilder().Header();
        w.Line($"namespace {module.RootNamespace};").Line();
        w.Line($"partial class {module.ManifestClassName}");
        w.Open();
        w.Line("public override global::System.Collections.Generic.IReadOnlyList<global::Keel.Metadata.VocabularyPrefix> Vocabularies { get; } =");
        w.Open("[");
        foreach (var p in result.Prefixes) w.Line($"new({Literal(p.Prefix)}, {Literal(p.Iri)}),");
        w.Close("];");
        w.Close();
        spc.AddSource(module.ManifestClassName + ".Vocabulary.g.cs", w.ToString());
    }
}
