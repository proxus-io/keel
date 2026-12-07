using System.Text;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;
using Keel.Runtime.Text;

namespace Keel.Runtime.Import;

/// <summary>A file column's suggested target: a member (null = not imported) and, for references, how cells match.</summary>
public sealed record HeaderMatch(int Index, string Header, MemberDescriptor? Member, ReferenceMatch? Match, bool ErrorsColumn, bool Duplicate);

/// <summary>
/// Suggests a member per file column by exact normalized equality (no fuzzy matching): trim, fold (<c>İ</c>, <c>I</c>, <c>ı</c> ⇒
/// <c>i</c>), drop whitespace and <c>_ - . : ( ) *</c>. Candidates, in priority order: the member name, its caption in the request
/// locale, the descriptor caption, its caption in every other catalog locale; for references also the reference name (<c>Category</c>
/// for <c>CategoryId</c>) and the lookup path forms (<c>Category.Name</c>, translated <c>Kategori.Ad</c>). The key matches
/// <c>Id</c> and its captions. The first column that maps to a member wins; later ones stay unmapped (<see cref="HeaderMatch.Duplicate"/>).
/// The translated "Errors" column of Keel's errors file is recognized and ignored. Keel's own exports and templates therefore map
/// completely in every locale.
/// </summary>
public static class HeaderMatcher
{
    public static IReadOnlyList<HeaderMatch> Match(IReadOnlyList<string> headers, IReadOnlyList<MemberDescriptor> candidates, ModelRegistry registry,
        TranslationCatalog catalog, TextSource text, Func<MemberDescriptor, IReadOnlyList<ReferenceMatch>> matchModes)
    {
        var locales = catalog.Locales.Select(catalog.For).ToList();
        var errors = new HashSet<string>(StringComparer.Ordinal) { Normalize(ImportMessageCodes.English[ImportMessageCodes.ErrorsColumn]),
            Normalize(ImportMessageCodes.Turkish[ImportMessageCodes.ErrorsColumn]) };
        foreach (var l in locales)
            if (l.Find(TextSource.Keys.Message(ImportMessageCodes.ErrorsColumn)) is { } e) errors.Add(Normalize(e));
        // Candidate keys in priority order; a key belongs to the first member that claims it.
        var lookup = new Dictionary<string, (MemberDescriptor Member, ReferenceMatch? Match)>(StringComparer.Ordinal);
        void Add(string? name, MemberDescriptor m, ReferenceMatch? match)
        {
            if (name is null) return;
            var key = Normalize(name);
            if (key.Length > 0) lookup.TryAdd(key, (m, match));
        }
        foreach (var pass in new[] { 0, 1, 2, 3 })
        {
            foreach (var m in candidates)
            {
                var modes = m.ReferenceEntityId is null ? [] : matchModes(m);
                var preferred = modes.Count > 0 ? modes[0] : (ReferenceMatch?)null;
                switch (pass)
                {
                    case 0:
                        Add(m.Name, m, preferred);
                        if (m.IsKey) Add("Id", m, null);
                        break;
                    case 1:
                        Add(text.Member(m), m, preferred);
                        Add(m.Caption, m, preferred);
                        break;
                    case 2:
                        foreach (var l in locales) Add(l.Member(m), m, preferred);
                        break;
                    case 3 when m.ReferenceEntityId is { } targetId && registry.Find(targetId) is { } target:
                        Add(FieldResolver.ReferenceName(m), m, preferred);
                        foreach (var mode in modes)
                        {
                            if (ImportRules.MatchMember(target, mode) is not { } leaf) continue;
                            Add(FieldResolver.ReferenceName(m) + "." + leaf.Name, m, mode);
                            foreach (var l in locales.Prepend(text)) Add(l.Member(m) + "." + l.Member(leaf), m, mode);
                        }
                        break;
                }
            }
        }
        var used = new HashSet<MemberDescriptor>(ReferenceEqualityComparer.Instance);
        var result = new List<HeaderMatch>(headers.Count);
        for (var i = 0; i < headers.Count; i++)
        {
            var key = Normalize(headers[i]);
            if (errors.Contains(key)) { result.Add(new HeaderMatch(i, headers[i], null, null, true, false)); continue; }
            if (!lookup.TryGetValue(key, out var hit)) { result.Add(new HeaderMatch(i, headers[i], null, null, false, false)); continue; }
            var duplicate = !used.Add(hit.Member);
            result.Add(duplicate ? new HeaderMatch(i, headers[i], null, null, false, true) : new HeaderMatch(i, headers[i], hit.Member, hit.Match, false, false));
        }
        return result;
    }

    /// <summary>Trimmed, folded, without whitespace and <c>_ - . : ( ) *</c>.</summary>
    public static string Normalize(string header)
    {
        var folded = KeelText.Fold(header.Trim());
        var sb = new StringBuilder(folded.Length);
        foreach (var c in folded)
        {
            if (char.IsWhiteSpace(c) || c is '_' or '-' or '.' or ':' or '(' or ')' or '*') continue;
            sb.Append(c == 'ı' ? 'i' : c);
        }
        return sb.ToString();
    }
}
