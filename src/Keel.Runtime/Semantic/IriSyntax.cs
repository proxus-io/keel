using System.Text;

namespace Keel.Runtime.Semantic;

/// <summary>
/// Absolute-IRI validation (RFC 3987, conservatively; mirrors the generator's <c>SemanticIdSyntax</c>) and the escaping rules of the
/// Turtle writers: IRIREF (<c>&lt;...&gt;</c> with UCHAR escapes) and STRING_LITERAL_QUOTE.
/// </summary>
public static class IriSyntax
{
    public const int MaxLength = 512;

    /// <summary>Null when <paramref name="iri"/> is an absolute IRI, else the reason.</summary>
    public static string? Error(string? iri)
    {
        if (iri is not { Length: > 0 and <= MaxLength }) return $"an IRI must be 1..{MaxLength} characters";
        var colon = iri.IndexOf(':');
        if (colon <= 0 || !char.IsAsciiLetter(iri[0])) return "an IRI must start with a scheme (e.g. https: or urn:)";
        for (var i = 1; i < colon; i++)
            if (!(char.IsAsciiLetterOrDigit(iri[i]) || iri[i] is '+' or '-' or '.')) return "the IRI scheme is invalid";
        for (var i = 0; i < iri.Length; i++)
        {
            var c = iri[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '{' or '}' or '|' or '\\' or '^' or '`')
                return $"the IRI contains the character '{(char.IsControl(c) ? '?' : c)}'";
            if (c == '%' && (i + 2 >= iri.Length || !char.IsAsciiHexDigit(iri[i + 1]) || !char.IsAsciiHexDigit(iri[i + 2])))
                return "'%' must be followed by two hex digits";
        }
        var scheme = iri[..colon].ToLowerInvariant();
        var rest = iri[(colon + 1)..];
        if (rest.Length == 0) return "the IRI has nothing after the scheme";
        if (scheme is "http" or "https" && (!rest.StartsWith("//", StringComparison.Ordinal) || rest.Length < 3 || rest[2] is '/' or '?' or '#'))
            return "an http(s) IRI needs a host";
        if (scheme == "urn" && rest.IndexOf(':') is var nss && (nss <= 0 || nss == rest.Length - 1))
            return "a URN needs a namespace and a name (urn:nid:nss)";
        return null;
    }

    /// <summary>Appends <c>&lt;iri&gt;</c>; characters IRIREF forbids are written as <c>\uXXXX</c> (validated IRIs never contain them).</summary>
    public static StringBuilder AppendIriRef(StringBuilder sb, string iri)
    {
        sb.Append('<');
        foreach (var c in iri)
        {
            if (c <= ' ' || c is '<' or '>' or '"' or '{' or '}' or '|' or '\\' or '^' or '`' || char.IsControl(c))
                sb.Append("\\u").Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            else sb.Append(c);
        }
        return sb.Append('>');
    }

    /// <summary>Appends a Turtle string literal <c>"..."</c> with ECHAR / UCHAR escapes (quotes, backslash, line breaks, controls).</summary>
    public static StringBuilder AppendString(StringBuilder sb, string text)
    {
        sb.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (char.IsControl(c)) sb.Append("\\u").Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"');
    }

    /// <summary>Is <paramref name="local"/> safe as the local part of a prefixed name (a conservative PN_LOCAL subset)?</summary>
    public static bool IsSimpleLocalName(string local) =>
        local.Length > 0 && char.IsAsciiLetterOrDigit(local[0]) && local[^1] != '.'
        && local.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');
}
