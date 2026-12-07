using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// <c>[Member(Format = "..")]</c>: the display format of a numeric member. Problems are KEEL040 "Invalid member format":
/// <list type="number">
/// <item>a value other than <c>percent</c>, <c>currency</c> (row or organization currency) or <c>currency:XXX</c> (three upper-case
/// letters, an ISO 4217 code);</item>
/// <item>a member that is not int / long / decimal / double;</item>
/// <item>combined with <c>Unit</c> (the format already carries the sign).</item>
/// </list>
/// </summary>
internal static class MemberFormatParser
{
    public static void Validate(INamedTypeSymbol type, List<MemberModel> members, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        foreach (var m in members)
        {
            if (m.Format is not { } format) continue;
            string? reason = null;
            if (!IsValid(format))
                reason = $"'{format}' must be \"percent\", \"currency\" or \"currency:XXX\" (an ISO 4217 code such as EUR)";
            else if (m.Kind is not (ClrKind.Int32 or ClrKind.Int64 or ClrKind.Decimal or ClrKind.Double))
                reason = "only numeric members (int, long, decimal, double) have a display format";
            else if (m.Unit is not null)
                reason = "Format and Unit cannot be combined";
            if (reason is not null)
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidMemberFormat, location, type.Name, m.Name, reason));
        }
    }

    private static bool IsValid(string format)
    {
        if (format is "percent" or "currency") return true;
        const string prefix = "currency:";
        if (!format.StartsWith(prefix, StringComparison.Ordinal) || format.Length != prefix.Length + 3) return false;
        for (var i = prefix.Length; i < format.Length; i++)
            if (format[i] is < 'A' or > 'Z') return false;
        return true;
    }
}
