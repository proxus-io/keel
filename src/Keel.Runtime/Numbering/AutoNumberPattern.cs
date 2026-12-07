using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Keel.Metadata;

namespace Keel.Runtime.Numbering;

/// <summary>
/// A parsed <see cref="AutoNumberAttribute"/> pattern (the grammar the generator checks with KEEL032): literal text, <c>{{</c> and
/// <c>}}</c> for braces, the date tokens <c>{yyyy}</c> <c>{yy}</c> <c>{MM}</c> <c>{dd}</c>, and counters <c>{0…}</c> (1–18 zeros =
/// the minimum width; larger numbers simply get more digits). Immutable and thread-safe.
/// </summary>
public sealed class AutoNumberPattern
{
    private enum Kind : byte { Literal, Year4, Year2, Month, Day, Counter }

    private readonly record struct Token(Kind Kind, string? Text, int Width);

    private static readonly ConditionalWeakTable<AutoNumberDescriptor, Compiled> Cache = [];
    private readonly Token[] _tokens;

    private AutoNumberPattern(string text, Token[] tokens)
    {
        Text = text;
        _tokens = tokens;
        CounterCount = tokens.Count(t => t.Kind == Kind.Counter);
    }

    public string Text { get; }
    public int CounterCount { get; }

    /// <summary>Parses <paramref name="pattern"/>; <see cref="FormatException"/> with the reason when it is malformed.</summary>
    public static AutoNumberPattern Parse(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (pattern.Length > 200) throw new FormatException("The pattern is longer than 200 characters.");
        var tokens = new List<Token>();
        var literal = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (char.IsControl(c) || char.IsSurrogate(c)) throw new FormatException("The pattern contains a control or surrogate character.");
            if (c == '}')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '}') { literal.Append('}'); i++; continue; }
                throw new FormatException("Unmatched '}' (write '}}' for a literal brace).");
            }
            if (c != '{') { literal.Append(c); continue; }
            if (i + 1 < pattern.Length && pattern[i + 1] == '{') { literal.Append('{'); i++; continue; }
            var end = pattern.IndexOf('}', i + 1);
            if (end < 0) throw new FormatException("Unterminated '{' (write '{{' for a literal brace).");
            var token = pattern[(i + 1)..end];
            i = end;
            if (literal.Length > 0) { tokens.Add(new Token(Kind.Literal, literal.ToString(), 0)); literal.Clear(); }
            tokens.Add(token switch
            {
                "yyyy" => new Token(Kind.Year4, null, 4),
                "yy" => new Token(Kind.Year2, null, 2),
                "MM" => new Token(Kind.Month, null, 2),
                "dd" => new Token(Kind.Day, null, 2),
                _ when token.Length is > 0 and <= 18 && token.AsSpan().IndexOfAnyExcept('0') < 0 => new Token(Kind.Counter, null, token.Length),
                _ => throw new FormatException($"Unknown token '{{{token}}}'."),
            });
        }
        if (literal.Length > 0) tokens.Add(new Token(Kind.Literal, literal.ToString(), 0));
        return new AutoNumberPattern(pattern, [.. tokens]);
    }

    /// <summary>The text for <paramref name="counter"/> at the local date <paramref name="date"/> (every counter token gets the value).</summary>
    public string Format(long counter, DateOnly date) => Render(counter, date, includeCounters: true);

    /// <summary>The pattern rendered without its counters: the default counter scope (<c>PO-{yyyy}-{0000}</c> ⇒ <c>PO-2026-</c>).</summary>
    public string RenderScope(DateOnly date) => Render(0, date, includeCounters: false);

    private string Render(long counter, DateOnly date, bool includeCounters)
    {
        var sb = new StringBuilder(Text.Length + 8);
        var inv = CultureInfo.InvariantCulture;
        foreach (var t in _tokens)
        {
            switch (t.Kind)
            {
                case Kind.Literal: sb.Append(t.Text); break;
                case Kind.Year4: sb.Append(date.Year.ToString("D4", inv)); break;
                case Kind.Year2: sb.Append((date.Year % 100).ToString("D2", inv)); break;
                case Kind.Month: sb.Append(date.Month.ToString("D2", inv)); break;
                case Kind.Day: sb.Append(date.Day.ToString("D2", inv)); break;
                case Kind.Counter when includeCounters: sb.Append(counter.ToString("D" + t.Width.ToString(inv), inv)); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>The compiled numbering of a member (cached per descriptor).</summary>
    public static Compiled For(AutoNumberDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return Cache.GetValue(descriptor, static d => new Compiled(d));
    }

    /// <summary>The member's pattern (null for integer members) and its scope template.</summary>
    public sealed class Compiled
    {
        private readonly AutoNumberPattern? _pattern;
        private readonly AutoNumberPattern? _scope;

        internal Compiled(AutoNumberDescriptor d)
        {
            _pattern = d.Pattern is null ? null : Parse(d.Pattern);
            if (_pattern is { CounterCount: not 1 })
                throw new InvalidOperationException($"Auto-number pattern '{d.Pattern}' must contain exactly one counter token.");
            _scope = d.Scope is null ? null : Parse(d.Scope);
            if (_scope is { CounterCount: > 0 })
                throw new InvalidOperationException($"Auto-number scope '{d.Scope}' cannot contain a counter token.");
        }

        /// <summary>The counter scope at <paramref name="date"/>: the explicit scope, else the pattern without its counter, else "".</summary>
        public string Scope(DateOnly date) => _scope?.RenderScope(date) ?? _pattern?.RenderScope(date) ?? "";

        /// <summary>The value to store: the formatted text for patterns, the counter itself for integer members.</summary>
        public object Value(long counter, DateOnly date) => _pattern is null ? counter : _pattern.Format(counter, date);
    }
}
