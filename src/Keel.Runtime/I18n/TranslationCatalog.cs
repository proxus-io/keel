using System.Collections.Concurrent;
using System.Collections.Frozen;
using Keel.I18n;

namespace Keel.Runtime.I18n;

/// <summary>
/// All translations of a host, built once at startup: framework built-ins (<see cref="BuiltInTranslations"/>) &lt; modules (in the
/// given order, normally dependency order) &lt; host overrides — a later layer wins per key. <see cref="For"/> resolves a requested
/// locale to the best supported one (exact, then language) and returns its <see cref="TextSource"/> with the fallback chain
/// <c>tr-TR</c> → <c>tr</c> → <see cref="DefaultLocale"/> → descriptor literal.
/// </summary>
public sealed class TranslationCatalog
{
    /// <summary>The language of descriptor literals and message templates; always supported.</summary>
    public const string FallbackLocale = "en";

    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _locales;
    private readonly ConcurrentDictionary<string, TextSource> _sources = new(StringComparer.Ordinal);

    public TranslationCatalog(IEnumerable<TranslationSet> layers, string defaultLocale = FallbackLocale)
    {
        var merged = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var set in BuiltInTranslations.All.Concat(layers))
        {
            var locale = Normalize(set.Locale) ?? throw new ArgumentException($"Invalid locale '{set.Locale}'.", nameof(layers));
            if (!merged.TryGetValue(locale, out var texts)) merged[locale] = texts = new(StringComparer.Ordinal);
            foreach (var e in set.Entries) texts[e.Key] = e.Text;
        }
        DefaultLocale = Normalize(defaultLocale) ?? throw new ArgumentException($"Invalid default locale '{defaultLocale}'.", nameof(defaultLocale));
        merged.TryAdd(FallbackLocale, []);
        merged.TryAdd(DefaultLocale, []);
        _locales = merged.ToFrozenDictionary(kv => kv.Key, kv => kv.Value.ToFrozenDictionary(StringComparer.Ordinal), StringComparer.Ordinal);
        Locales = [.. _locales.Keys.Order(StringComparer.Ordinal)];
    }

    /// <summary>Built-ins only (tests and tools).</summary>
    public static TranslationCatalog Default { get; } = new([]);

    /// <summary>Supported locales, ordinal order (always includes <see cref="FallbackLocale"/> and <see cref="DefaultLocale"/>).</summary>
    public IReadOnlyList<string> Locales { get; }

    public string DefaultLocale { get; }

    /// <summary>The keys of one locale (exact; no fallback), for startup validation and tests.</summary>
    public IEnumerable<string> KeysOf(string locale) => _locales.TryGetValue(locale, out var d) ? d.Keys : [];

    /// <summary>The supported locale for a BCP 47 tag: exact (<c>tr-TR</c>), else its language (<c>tr</c>); null when unsupported.</summary>
    public string? Match(string? tag)
    {
        if (Normalize(tag) is not { } locale) return null;
        if (_locales.ContainsKey(locale)) return locale;
        var dash = locale.IndexOf('-');
        return dash > 0 && _locales.ContainsKey(locale[..dash]) ? locale[..dash] : null;
    }

    /// <summary>The text source of <paramref name="locale"/> (matched with <see cref="Match"/>; unsupported ⇒ the default locale).</summary>
    public TextSource For(string? locale)
    {
        var resolved = Match(locale) ?? DefaultLocale;
        return _sources.GetOrAdd(resolved, static (l, self) => self.Create(l), this);
    }

    private TextSource Create(string locale)
    {
        var chain = new List<FrozenDictionary<string, string>>(3);
        void Add(string l)
        {
            if (_locales.TryGetValue(l, out var d) && !chain.Contains(d)) chain.Add(d);
        }
        Add(locale);
        var dash = locale.IndexOf('-');
        if (dash > 0) Add(locale[..dash]);
        Add(DefaultLocale);
        Add(FallbackLocale);
        return new TextSource(locale, [.. chain]);
    }

    /// <summary>
    /// <c>tr</c>, <c>tr-TR</c> (also from <c>TR_tr</c>, <c>tr-tr</c>); null unless the tag is a 2–3 letter language with an optional
    /// 2-letter region (scripts, variants and private use are not supported).
    /// </summary>
    public static string? Normalize(string? tag)
    {
        if (tag is null) return null;
        var s = tag.Trim().Replace('_', '-');
        var dash = s.IndexOf('-');
        var language = dash < 0 ? s : s[..dash];
        var region = dash < 0 ? null : s[(dash + 1)..];
        if (language.Length is < 2 or > 3 || !language.All(char.IsAsciiLetter)) return null;
        if (region is not null && (region.Length != 2 || !region.All(char.IsAsciiLetter))) return null;
        return region is null ? language.ToLowerInvariant() : language.ToLowerInvariant() + "-" + region.ToUpperInvariant();
    }
}
