using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// [AutoNumber] on a member (KEEL032 pattern, KEEL033 member). Mirrors the runtime grammar of <c>Keel.Runtime.Numbering.AutoNumberPattern</c>:
/// literals, <c>{{</c>/<c>}}</c>, date tokens <c>{yyyy} {yy} {MM} {dd}</c> and one counter <c>{0…}</c> (1–18 zeros).
/// </summary>
internal static class AutoNumberParser
{
    public const int MaxPatternLength = 200;
    private const int MaxCounterWidth = 18;

    public readonly record struct Result(string? Pattern, string? Scope, int When, string? Transition);

    /// <summary>Parses the member's [AutoNumber]; null when absent or invalid (<paramref name="ok"/> false when diagnostics were added).</summary>
    public static Result? Parse(IPropertySymbol p, ClrKind kind, bool isNullable, bool isReference, bool isFile, bool isKey, string className,
        ModelKind modelKind, int? maxLength, LocationInfo? location, List<DiagnosticInfo> diagnostics, out bool ok)
    {
        ok = true;
        var a = p.FindAttribute(KnownNames.AutoNumberAttribute);
        if (a is null) return null;
        var pattern = a.GetConstructorString(0);
        var scope = a.GetNamedString("Scope");
        var when = a.GetNamedInt("When", 0);
        var transition = a.GetNamedString("Transition");

        string? member = null;
        if (modelKind != ModelKind.Entity) member = "[AutoNumber] applies to stored [Entity] members only";
        else if (isReference) member = "a reference cannot be auto-numbered (the value is a document number, not a foreign key)";
        else if (isKey) member = "the key cannot be auto-numbered (keys are uuidv7; number a separate member)";
        else if (isFile) member = "a [File] member cannot be auto-numbered";
        else if (kind is not (ClrKind.String or ClrKind.Int32 or ClrKind.Int64)) member = "the member must be string, int or long (or their nullable forms)";
        else if (when is not (0 or 1)) member = $"When = {when} is not an AutoNumberWhen value";
        else if (when == 1 && string.IsNullOrEmpty(transition)) member = "When = AutoNumberWhen.OnTransition needs Transition = \"<transition name>\"";
        else if (when == 0 && transition is not null) member = "Transition is only used with When = AutoNumberWhen.OnTransition";
        else if (transition is not null && !Naming.IsValidCSharpIdentifier(transition)) member = $"Transition '{transition}' is not an identifier";
        else if (when == 1 && !isNullable) member = "an OnTransition member must be nullable (string?, int?, long?): it stays null until the transition";
        if (member is not null)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAutoNumberMember, location, className, p.Name, member));
            ok = false;
            return null;
        }

        var why = kind == ClrKind.String ? CheckStringPattern(pattern, maxLength) : pattern is null ? null
            : "integer members take no pattern (the value is the counter; use Scope for resets)";
        if (why is null && scope is not null) why = CheckScope(scope);
        if (why is not null)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAutoNumberPattern, location, className, p.Name, why));
            ok = false;
            return null;
        }
        return new Result(pattern, scope, when, transition);
    }

    private static string? CheckStringPattern(string? pattern, int? maxLength)
    {
        if (string.IsNullOrEmpty(pattern)) return "string members need a pattern with a counter, e.g. [AutoNumber(\"PO-{yyyy}-{0000}\")]";
        var error = Scan(pattern!, out var counters, out var minLength);
        if (error is not null) return error;
        if (counters != 1) return counters == 0 ? "the pattern has no counter token ({0}, {0000}, ...)" : "the pattern has more than one counter token";
        if (maxLength is { } max && minLength > max)
            return $"the shortest number is {minLength} characters, longer than the member's maximum length {max}";
        return null;
    }

    private static string? CheckScope(string scope)
    {
        var error = Scan(scope, out var counters, out _);
        if (error is not null) return "Scope: " + error;
        return counters > 0 ? "Scope cannot contain a counter token" : null;
    }

    /// <summary>Tokenizes <paramref name="text"/>; returns an error or null, the number of counters and the shortest formatted length.</summary>
    internal static string? Scan(string text, out int counters, out int minLength)
    {
        counters = 0;
        minLength = 0;
        if (text.Length > MaxPatternLength) return $"it is longer than {MaxPatternLength} characters";
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsControl(c) || char.IsSurrogate(c)) return "it contains a control or surrogate character";
            if (c == '}')
            {
                if (i + 1 < text.Length && text[i + 1] == '}') { i++; minLength++; continue; }
                return "unmatched '}' (write '}}' for a literal brace)";
            }
            if (c != '{') { minLength++; continue; }
            if (i + 1 < text.Length && text[i + 1] == '{') { i++; minLength++; continue; }
            var end = text.IndexOf('}', i + 1);
            if (end < 0) return "unterminated '{' (write '{{' for a literal brace)";
            var token = text.Substring(i + 1, end - i - 1);
            i = end;
            switch (token)
            {
                case "yyyy": minLength += 4; continue;
                case "yy" or "MM" or "dd": minLength += 2; continue;
            }
            if (token.Length > 0 && token.Length <= MaxCounterWidth && token.All(ch => ch == '0'))
            {
                counters++;
                minLength += token.Length;
                continue;
            }
            return $"unknown token '{{{token}}}' (supported: {{yyyy}}, {{yy}}, {{MM}}, {{dd}}, a counter {{0}}..{{000000000000000000}})";
        }
        return null;
    }
}
