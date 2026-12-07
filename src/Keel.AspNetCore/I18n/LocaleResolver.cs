using System.Globalization;
using System.Security.Claims;
using Keel.Runtime.I18n;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.I18n;

/// <summary>
/// The locale of a call, in order: the <c>X-Keel-Locale</c> header (the UI's language switcher), the user's locale claim
/// (<see cref="KeelOptions.LocaleClaim"/>), <c>Accept-Language</c> (q-sorted, at most 10 entries; exact match, then language) and
/// finally <see cref="TranslationCatalog.DefaultLocale"/>. Only supported locales are ever returned.
/// </summary>
public static class LocaleResolver
{
    public const string Header = "X-Keel-Locale";
    private const int MaxAcceptLanguageEntries = 10;

    public static string Resolve(HttpRequest request, ClaimsPrincipal? user, TranslationCatalog catalog, string localeClaim)
    {
        if (request.Headers[Header] is { Count: > 0 } header && catalog.Match(header.ToString()) is { } fromHeader) return fromHeader;
        if (user?.FindFirst(localeClaim)?.Value is { } claim && catalog.Match(claim) is { } fromClaim) return fromClaim;
        if (request.Headers.AcceptLanguage is { Count: > 0 } accept && FromAcceptLanguage(accept.ToString(), catalog) is { } fromAccept) return fromAccept;
        return catalog.DefaultLocale;
    }

    /// <summary>The best supported locale of an <c>Accept-Language</c> value (handwritten parser; <c>*</c> and q=0 entries are ignored).</summary>
    public static string? FromAcceptLanguage(string value, TranslationCatalog catalog)
    {
        var entries = new List<(string Tag, double Q, int Order)>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (entries.Count == MaxAcceptLanguageEntries) break;
            var semi = part.IndexOf(';');
            var tag = (semi < 0 ? part : part[..semi]).Trim();
            var q = 1.0;
            if (semi >= 0)
            {
                var param = part[(semi + 1)..].Trim();
                if (!param.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                    || !double.TryParse(param[2..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out q)) continue;
            }
            if (tag.Length == 0 || tag == "*" || q <= 0) continue;
            entries.Add((tag, q, entries.Count));
        }
        foreach (var (tag, _, _) in entries.OrderByDescending(e => e.Q).ThenBy(e => e.Order))
            if (catalog.Match(tag) is { } match) return match;
        return null;
    }
}
