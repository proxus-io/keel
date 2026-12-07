using Keel.Generators.Common;

namespace Keel.Generators.Entities;

/// <summary>One semantic id: expanded value and <see cref="SemanticSchemes"/> number.</summary>
internal sealed record SemanticIdModel(string Value, int Scheme);

/// <summary>[Semantic]: the primary id first, then the supplemental ids (never empty).</summary>
internal sealed record SemanticModel(EquatableArray<SemanticIdModel> Ids);

/// <summary>Unit semantics of [Member] (IRIs expanded).</summary>
internal sealed record QuantityModel(string? QuantityKind, string? UnitIri, string? Ucum);

/// <summary>A [assembly: KeelVocabulary] declaration.</summary>
internal sealed record VocabularyModel(string Prefix, string Iri);
