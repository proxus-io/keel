namespace Keel.Generators.Common;

/// <summary>Scheme numbers of <c>Keel.Metadata.SemanticScheme</c>.</summary>
internal static class SemanticSchemes
{
    public const int Iri = 0, Irdi = 1, OpcUaNodeId = 2, Qudt = 3;

    public static string Name(int scheme) => scheme switch
    {
        Irdi => "Irdi",
        OpcUaNodeId => "OpcUaNodeId",
        Qudt => "Qudt",
        _ => "Iri",
    };
}

/// <summary>Result of <see cref="SemanticIdSyntax.Classify"/>: the expanded value and scheme, or an error (Prefix set = unknown prefix).</summary>
internal readonly struct SemanticIdParse
{
    public string? Value { get; init; }
    public int Scheme { get; init; }
    public string? Error { get; init; }
    public string? UnknownPrefix { get; init; }
    public bool Ok => Value is not null;
}

/// <summary>
/// Detects and validates the form of a semantic id (IRI, CURIE, IRDI, OPC UA NodeId) and expands CURIEs. Mirrors the runtime's
/// <c>IriSyntax</c> (the generator never loads Keel assemblies).
/// </summary>
internal static class SemanticIdSyntax
{
    public const int MaxLength = 512;

    /// <summary>Built-in prefixes (always available, never redefinable).</summary>
    public static readonly Dictionary<string, string> BuiltIn = new(StringComparer.Ordinal)
    {
        ["rdf"] = "http://www.w3.org/1999/02/22-rdf-syntax-ns#",
        ["rdfs"] = "http://www.w3.org/2000/01/rdf-schema#",
        ["xsd"] = "http://www.w3.org/2001/XMLSchema#",
        ["owl"] = "http://www.w3.org/2002/07/owl#",
        ["sh"] = "http://www.w3.org/ns/shacl#",
        ["skos"] = "http://www.w3.org/2004/02/skos/core#",
        ["dcterms"] = "http://purl.org/dc/terms/",
        ["schema"] = "https://schema.org/",
        ["qudt"] = "http://qudt.org/schema/qudt/",
        ["unit"] = "http://qudt.org/vocab/unit/",
        ["quantitykind"] = "http://qudt.org/vocab/quantitykind/",
    };

    /// <summary>IRI schemes accepted without a declared prefix (and never usable as prefixes).</summary>
    public static readonly HashSet<string> IriSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "urn", "tag", "mailto", "ftp", "file", "did", "data", "ark",
    };

    public static SemanticIdParse Classify(string? raw, IReadOnlyDictionary<string, string> prefixes)
    {
        if (raw is not { Length: > 0 } s) return Fail("it is empty");
        if (s.Length > MaxLength) return Fail($"it is longer than {MaxLength} characters");
        if (s.Any(char.IsControl) || s.Trim().Length != s.Length) return Fail("it contains control characters or leading/trailing whitespace");
        if (IsOpcUaNodeId(s)) return new SemanticIdParse { Value = s, Scheme = SemanticSchemes.OpcUaNodeId };
        if (s.Any(char.IsWhiteSpace)) return Fail("it contains whitespace");
        if (IsIrdi(s)) return new SemanticIdParse { Value = s, Scheme = SemanticSchemes.Irdi };
        var colon = s.IndexOf(':');
        if (colon <= 0) return Fail("it is not an IRI, CURIE, IRDI (e.g. 0173-1#02-AAO677#002) or OPC UA NodeId (e.g. ns=2;s=Pump)");
        var prefix = s.Substring(0, colon);
        var rest = s.Substring(colon + 1);
        string expanded;
        if (prefixes.TryGetValue(prefix, out var ns) && !rest.StartsWith("//", StringComparison.Ordinal))
        {
            if (rest.Length == 0) return Fail($"the CURIE has no local name after '{prefix}:'");
            expanded = ns + rest;
        }
        else if (IriSchemes.Contains(prefix) || rest.StartsWith("//", StringComparison.Ordinal))
        {
            expanded = s;
        }
        else
        {
            return new SemanticIdParse { Error = "unknown prefix", UnknownPrefix = prefix };
        }
        if (IriError(expanded) is { } error) return Fail(error);
        return new SemanticIdParse { Value = expanded, Scheme = IsQudt(expanded) ? SemanticSchemes.Qudt : SemanticSchemes.Iri };

        static SemanticIdParse Fail(string why) => new() { Error = why };
    }

    public static bool IsQudt(string iri) =>
        iri.StartsWith("http://qudt.org/", StringComparison.Ordinal) || iri.StartsWith("https://qudt.org/", StringComparison.Ordinal);

    /// <summary>Null when <paramref name="iri"/> is an absolute IRI (RFC 3987, conservatively), else the reason.</summary>
    public static string? IriError(string iri)
    {
        if (iri.Length is 0 or > MaxLength) return $"an IRI must be 1..{MaxLength} characters";
        var colon = iri.IndexOf(':');
        if (colon <= 0 || !IsAsciiLetter(iri[0])) return "an IRI must start with a scheme (e.g. https:)";
        for (var i = 1; i < colon; i++)
        {
            var c = iri[i];
            if (!(IsAsciiLetter(c) || c is >= '0' and <= '9' || c is '+' or '-' or '.')) return "the IRI scheme is invalid";
        }
        for (var i = 0; i < iri.Length; i++)
        {
            var c = iri[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '{' or '}' or '|' or '\\' or '^' or '`')
                return $"the IRI contains the character '{c}' (escape it as %XX)";
            if (c == '%' && (i + 2 >= iri.Length || !IsHex(iri[i + 1]) || !IsHex(iri[i + 2])))
                return "'%' must be followed by two hex digits";
        }
        var scheme = iri.Substring(0, colon).ToLowerInvariant();
        var rest = iri.Substring(colon + 1);
        if (scheme is "http" or "https" && (!rest.StartsWith("//", StringComparison.Ordinal) || rest.Length < 3 || rest[2] is '/' or '?' or '#'))
            return "an http(s) IRI needs a host (https://host/...)";
        if (scheme == "urn" && rest.IndexOf(':') is var nss && (nss <= 0 || nss == rest.Length - 1))
            return "a URN needs a namespace and a name (urn:nid:nss)";
        if (rest.Length == 0) return "the IRI has nothing after the scheme";
        return null;
    }

    /// <summary>OPC UA NodeId string form: optional <c>nsu=&lt;uri&gt;;</c> or <c>ns=&lt;n&gt;;</c>, then <c>i=</c>, <c>s=</c>, <c>g=</c> or <c>b=</c>.</summary>
    public static bool IsOpcUaNodeId(string s)
    {
        var body = s;
        if (s.StartsWith("nsu=", StringComparison.Ordinal) || s.StartsWith("ns=", StringComparison.Ordinal))
        {
            var semi = s.IndexOf(';');
            if (semi < 0) return false;
            var ns = s.Substring(0, semi);
            if (ns.StartsWith("ns=", StringComparison.Ordinal) && !AllDigits(ns.Substring(3))) return false;
            if (ns.StartsWith("nsu=", StringComparison.Ordinal) && ns.Length == 4) return false;
            body = s.Substring(semi + 1);
        }
        if (body.Length < 3 || body[1] != '=') return false;
        var id = body.Substring(2);
        return body[0] switch
        {
            'i' => AllDigits(id),
            's' => id.Length > 0,
            'g' => id.Length == 36 && id.All(c => IsHex(c) || c == '-'),
            'b' => id.All(c => IsAsciiLetter(c) || c is >= '0' and <= '9' or '+' or '/' or '='),
            _ => false,
        };
    }

    /// <summary>IRDI: <c>RAI#DI#VI</c>; the registration authority starts with four digits (<c>0173-1</c>, <c>0112/2///61360_4</c>).</summary>
    public static bool IsIrdi(string s)
    {
        var parts = s.Split('#');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0)) return false;
        if (parts[0].Length < 4 || !AllDigits(parts[0].Substring(0, 4))) return false;
        static bool Token(string p, bool slash) => p.All(c => IsAsciiLetter(c) || c is >= '0' and <= '9' or '-' or '_' or '.' || slash && c == '/');
        return Token(parts[0], slash: true) && Token(parts[1], slash: false) && Token(parts[2], slash: false);
    }

    /// <summary>Null when <paramref name="prefix"/>/<paramref name="iri"/> is a valid vocabulary declaration, else the reason.</summary>
    public static string? VocabularyError(string? prefix, string? iri)
    {
        if (prefix is not { Length: > 0 and <= 32 } p || !IsAsciiLetter(p[0])
            || !p.All(c => IsAsciiLetter(c) || c is >= '0' and <= '9' or '-' or '_'))
            return $"prefix '{prefix}' must be 1..32 characters: a letter, then letters, digits, '-' or '_'";
        if (BuiltIn.ContainsKey(p)) return $"prefix '{p}' is built in and cannot be redefined";
        if (IriSchemes.Contains(p)) return $"prefix '{p}' is an IRI scheme";
        if (iri is null) return $"the IRI of prefix '{p}' is missing";
        if (IriError(iri) is { } error) return $"the IRI of prefix '{p}' is invalid: {error}";
        if (!(iri.EndsWith("/", StringComparison.Ordinal) || iri.EndsWith("#", StringComparison.Ordinal) || iri.EndsWith(":", StringComparison.Ordinal)))
            return $"the IRI of prefix '{p}' must end with '/', '#' or ':'";
        return null;
    }

    /// <summary>A UCUM code: 1..32 printable ASCII characters without spaces.</summary>
    public static bool IsUcum(string? code) => code is { Length: > 0 and <= 32 } && code.All(c => c is > ' ' and < (char)127);

    private static bool AllDigits(string s) => s.Length > 0 && s.All(c => c is >= '0' and <= '9');
    private static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
}
