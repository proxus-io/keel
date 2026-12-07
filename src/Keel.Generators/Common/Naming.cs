using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Keel.Generators.Common;

/// <summary>Naming conventions shared by all Keel generators (and mirrored by the runtime/CLI).</summary>
internal static class Naming
{
    /// <summary><c>CategoryId</c> → <c>category_id</c>, <c>HTTPServer</c> → <c>http_server</c>.</summary>
    public static string ToSnakeCase(string name) => Split(name, '_', lower: true);

    /// <summary><c>StockMovement</c> → <c>Stock Movement</c>.</summary>
    public static string ToWords(string name) => Split(name, ' ', lower: false);

    /// <summary>Validates <c>^[a-z_][a-z0-9_]{0,62}$</c> (safe unquoted SQL identifier in PostgreSQL and ClickHouse).</summary>
    public static bool IsValidSqlIdentifier(string? value)
    {
        if (value is null || value.Length is 0 or > 63) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var ok = c is (>= 'a' and <= 'z') or '_' || (i > 0 && c is >= '0' and <= '9');
            if (!ok) return false;
        }
        return true;
    }

    public static bool IsValidCSharpIdentifier(string? value) => value is { Length: > 0 } && SyntaxFacts.IsValidIdentifier(value);

    /// <summary>Turns an assembly name into a valid C# namespace (each dotted segment sanitized).</summary>
    public static string ToNamespace(string? assemblyName)
    {
        if (string.IsNullOrEmpty(assemblyName)) return "KeelModule";
        var parts = assemblyName!.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            var sb = new StringBuilder(parts[i].Length + 1);
            foreach (var c in parts[i])
                sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
            var segment = sb.ToString();
            parts[i] = SyntaxFacts.GetKeywordKind(segment) != SyntaxKind.None ? "@" + segment : segment;
        }
        return string.Join(".", parts);
    }

    /// <summary>C# string literal (quoted, escaped).</summary>
    public static string Literal(string? value) =>
        value is null ? "null" : SymbolDisplay.FormatLiteral(value, quote: true);

    public static string Literal(bool value) => value ? "true" : "false";

    public static string Literal(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Literal(long value) => value.ToString(CultureInfo.InvariantCulture) + "L";

    public static string Literal(double value)
    {
        if (double.IsNaN(value)) return "double.NaN";
        if (double.IsPositiveInfinity(value)) return "double.PositiveInfinity";
        if (double.IsNegativeInfinity(value)) return "double.NegativeInfinity";
        return value.ToString("R", CultureInfo.InvariantCulture) + "d";
    }

    private static string Split(string name, char separator, bool lower)
    {
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c == '_')
            {
                if (sb.Length > 0 && sb[sb.Length - 1] != separator) sb.Append(separator);
                continue;
            }
            if (char.IsUpper(c) && i > 0 && sb.Length > 0 && sb[sb.Length - 1] != separator)
            {
                var prev = name[i - 1];
                var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower))
                    sb.Append(separator);
            }
            sb.Append(lower ? char.ToLowerInvariant(c) : c);
        }
        return sb.ToString();
    }
}
