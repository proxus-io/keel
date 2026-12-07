using System.Globalization;
using System.Text;

namespace Keel.Runtime.Semantic;

/// <summary>
/// A tiny Turtle text writer (no RDF library): <c>@prefix</c> lines, IRIs (prefixed names for the declared prefixes when the local part is
/// simple, else <c>&lt;...&gt;</c>), escaped literals with language tags or datatypes, and subject blocks
/// (<c>s p o ; p o .</c>). Output is deterministic: callers write in model order.
/// </summary>
public sealed class TurtleBuilder
{
    private readonly StringBuilder _sb = new();
    private readonly List<(string Prefix, string Iri)> _prefixes = [];
    private bool _inSubject;

    public TurtleBuilder(IEnumerable<(string Prefix, string Iri)> prefixes, string? header = null)
    {
        if (header is not null)
            foreach (var line in header.Split('\n')) _sb.Append("# ").Append(line.TrimEnd('\r')).Append('\n');
        foreach (var (prefix, iri) in prefixes)
        {
            _prefixes.Add((prefix, iri));
            _sb.Append("@prefix ").Append(prefix).Append(": ");
            IriSyntax.AppendIriRef(_sb, iri).Append(" .\n");
        }
        _sb.Append('\n');
    }

    /// <summary>The IRI as a prefixed name when a declared prefix covers it with a simple local part, else <c>&lt;iri&gt;</c>.</summary>
    public string Iri(string iri)
    {
        foreach (var (prefix, ns) in _prefixes)
            if (iri.Length > ns.Length && iri.StartsWith(ns, StringComparison.Ordinal) && IriSyntax.IsSimpleLocalName(iri[ns.Length..]))
                return prefix + ":" + iri[ns.Length..];
        return IriSyntax.AppendIriRef(new StringBuilder(), iri).ToString();
    }

    public static string Literal(string text, string? language = null)
    {
        var sb = IriSyntax.AppendString(new StringBuilder(), text);
        if (language is not null) sb.Append('@').Append(language);
        return sb.ToString();
    }

    public string Typed(string lexical, string datatypeIri) => Literal(lexical) + "^^" + Iri(datatypeIri);

    public static string Integer(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Starts <c>subject p o</c>; following <see cref="Add"/> calls append <c> ;\n    p o</c>; <see cref="End"/> closes with <c> .</c>.</summary>
    public TurtleBuilder Subject(string subject, string predicate, string obj)
    {
        End();
        _sb.Append(subject).Append(' ').Append(predicate).Append(' ').Append(obj);
        _inSubject = true;
        return this;
    }

    public TurtleBuilder Add(string predicate, string obj)
    {
        if (!_inSubject) throw new InvalidOperationException("Add without Subject.");
        _sb.Append(" ;\n    ").Append(predicate).Append(' ').Append(obj);
        return this;
    }

    /// <summary>Adds one triple per object (nothing when empty).</summary>
    public TurtleBuilder AddAll(string predicate, IEnumerable<string> objects)
    {
        foreach (var o in objects) Add(predicate, o);
        return this;
    }

    public TurtleBuilder End()
    {
        if (_inSubject) _sb.Append(" .\n\n");
        _inSubject = false;
        return this;
    }

    public TurtleBuilder Comment(string text)
    {
        End();
        _sb.Append("# ").Append(text.Replace('\n', ' ').Replace('\r', ' ')).Append('\n');
        return this;
    }

    /// <summary>A blank node property list <c>[ p o ; p o ]</c> written inline (for SHACL property shapes).</summary>
    public static string BlankNode(IEnumerable<(string Predicate, string Object)> pairs)
    {
        var sb = new StringBuilder("[\n");
        var first = true;
        foreach (var (p, o) in pairs)
        {
            if (!first) sb.Append(" ;\n");
            sb.Append("        ").Append(p).Append(' ').Append(o);
            first = false;
        }
        return sb.Append("\n    ]").ToString();
    }

    /// <summary>An RDF collection <c>( a b c )</c>.</summary>
    public static string List(IEnumerable<string> items) => "( " + string.Join(" ", items) + " )";

    public override string ToString()
    {
        End();
        return _sb.ToString();
    }
}
