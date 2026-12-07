using Keel.Runtime.Semantic;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Semantic;

/// <summary>
/// Linked-data settings (<c>Keel:Semantic:*</c>), validated at startup (a bad value stops the host):
/// <list type="bullet">
/// <item><c>Enabled</c> (true) — serve <c>GET /api/semantic/context</c> and <c>Accept: application/ld+json</c> on <c>GET /api/data/{entity}/{id}</c>
/// (false: the context is 404 and objects are always plain JSON).</item>
/// <item><c>BaseIri</c> (<c>urn:keel:{tenant}:</c>) — per-tenant base of object IRIs (<c>{BaseIri}{EntityId}/{id}</c>); must contain
/// <c>{tenant}</c> exactly once and end with ':', '/' or '#'.</item>
/// <item><c>VocabularyIri</c> (<c>urn:keel:vocab:</c>) — namespace of the classes / properties Keel mints for elements without an IRI
/// <see cref="SemanticAttribute"/>; tenant independent (the schema is the same for every tenant).</item>
/// </list>
/// </summary>
public sealed class KeelSemanticOptions
{
    public bool Enabled { get; set; } = true;
    public string BaseIri { get; set; } = SemanticVocabulary.DefaultBaseIri;
    public string VocabularyIri { get; set; } = SemanticVocabulary.DefaultVocabularyIri;

    public KeelSemanticOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        if (section["BaseIri"] is { Length: > 0 } baseIri) BaseIri = baseIri;
        if (section["VocabularyIri"] is { Length: > 0 } vocabulary) VocabularyIri = vocabulary;
        Validate();
        return this;
    }

    /// <summary>Throws <see cref="InvalidOperationException"/> for an invalid <see cref="BaseIri"/> or <see cref="VocabularyIri"/>.</summary>
    public void Validate()
    {
        if (SemanticVocabulary.BaseIriError(BaseIri) is { } baseError)
            throw new InvalidOperationException($"Keel:Semantic:BaseIri '{BaseIri}' is invalid: {baseError}.");
        if (SemanticVocabulary.VocabularyIriError(VocabularyIri) is { } vocabularyError)
            throw new InvalidOperationException($"Keel:Semantic:VocabularyIri '{VocabularyIri}' is invalid: {vocabularyError}.");
    }
}
