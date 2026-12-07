using Keel.Metadata;
using Keel.Runtime.Semantic;

namespace Keel.Tooling;

/// <summary>
/// <c>keel emit jsonld-context|shacl|skos|ttl &lt;file&gt;</c>: schema-only linked-data exports of the compiled model (system scope: every
/// entity and member; no data, no database access). The vocabulary IRI is <c>Keel:Semantic:VocabularyIri</c> (default
/// <c>urn:keel:vocab:</c>); labels come from the built-in and module translations.
/// </summary>
public static partial class KeelCommands
{
    public const string SemanticVocabularyIriKey = "Keel:Semantic:VocabularyIri";

    private static void EmitSemantic(string kind, string file, ModelRegistry registry, IKeelSettings settings, TextWriter output)
    {
        var iri = settings[SemanticVocabularyIriKey] is { Length: > 0 } configured ? configured : SemanticVocabulary.DefaultVocabularyIri;
        if (SemanticVocabulary.VocabularyIriError(iri) is { } error)
            throw new CommandException($"'{SemanticVocabularyIriKey}' ({iri}) is invalid: {error}.");
        var vocabulary = new SemanticVocabulary(registry, iri);
        var labels = SemanticLabels.For(registry);
        var content = kind switch
        {
            "jsonld-context" => SemanticExports.JsonLdContext(vocabulary),
            "shacl" => SemanticExports.Shacl(vocabulary, labels),
            "skos" => SemanticExports.Skos(vocabulary, labels),
            "ttl" => RdfSchemaWriter.Write(vocabulary, labels),
            _ => throw new CommandException("Unknown semantic export: " + kind),
        };
        Write(file, content, output);
    }
}
