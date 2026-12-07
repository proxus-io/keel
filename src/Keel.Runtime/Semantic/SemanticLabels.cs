using System.Collections.Frozen;
using Keel.Metadata;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Semantic;

/// <summary>
/// Language-tagged labels for exports: English (<see cref="TranslationCatalog.FallbackLocale"/>) from its translation or the descriptor
/// literal, every other locale only where it has its own translation (never a fallback text tagged with the wrong language).
/// </summary>
public sealed class SemanticLabels
{
    private readonly TranslationCatalog _catalog;
    private readonly FrozenDictionary<string, FrozenSet<string>> _keys;

    public SemanticLabels(TranslationCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _keys = catalog.Locales.ToFrozenDictionary(l => l, l => catalog.KeysOf(l).ToFrozenSet(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    /// <summary>Built-in translations only (tests and tools without modules).</summary>
    public static SemanticLabels Default { get; } = new(TranslationCatalog.Default);

    /// <summary>The labels of a model: built-ins and every module's translations.</summary>
    public static SemanticLabels For(ModelRegistry registry) =>
        new(new TranslationCatalog(registry.Modules.SelectMany(m => m.Translations)));

    public IReadOnlyList<(string Language, string Text)> Entity(EntityDescriptor e) => Of(TextSource.Keys.Entity(e.Id), e.Caption);

    public IReadOnlyList<(string Language, string Text)> Member(MemberDescriptor m) => Of(TextSource.Keys.Member(m.Id), m.Caption);

    public IReadOnlyList<(string Language, string Text)> Collection(CollectionDescriptor c) => Of(TextSource.Keys.Collection(c.Id), c.Caption);

    public IReadOnlyList<(string Language, string Text)> Enum(MemberDescriptor m, EnumValue v) => Of(TextSource.Keys.Enum(m.Id, v.Name), v.Caption);

    /// <summary>Labels of a relation end (translation keys of <c>/api/meta</c> relations: <c>relation:{id}</c> / <c>relation:{id}.inverse</c>).</summary>
    public IReadOnlyList<(string Language, string Text)> Relation(RelationEnd end) =>
        Of("relation:" + end.Relation.Id + (end.IsForward ? "" : ".inverse"), end.Caption);

    private List<(string, string)> Of(string key, string literal)
    {
        var result = new List<(string, string)>(2);
        var fallback = TranslationCatalog.FallbackLocale;
        result.Add((fallback, Exact(fallback, key) ?? literal));
        foreach (var locale in _catalog.Locales)
            if (locale != fallback && Exact(locale, key) is { } text) result.Add((locale, text));
        return result;
    }

    private string? Exact(string locale, string key) =>
        _keys.TryGetValue(locale, out var keys) && keys.Contains(key) ? _catalog.For(locale).Find(key) : null;
}
