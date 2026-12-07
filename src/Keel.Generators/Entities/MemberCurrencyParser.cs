using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// <c>[Currency(nameof(Code))]</c> and <c>[Member(ConvertUnits = true)]</c>. Problems:
/// <list type="bullet">
/// <item>KEEL078: the named member does not exist on the entity or is not a <c>string</c>;</item>
/// <item>KEEL079: <c>[Currency]</c> on a member that is not decimal / double / int / long, or combined with <c>Unit</c>, <c>percent</c>
/// or a fixed <c>currency:XXX</c> (a valid one implies <c>Format = "currency"</c>);</item>
/// <item>KEEL080: <c>ConvertUnits</c> without a UCUM code the display conversion table knows (<see cref="Convertible"/>), or combined
/// with a format.</item>
/// </list>
/// </summary>
internal static class MemberCurrencyParser
{
    /// <summary>UCUM codes with an imperial display unit (mirrors <c>unitConversion.ts</c> in keel-react).</summary>
    public static readonly string[] Convertible =
        ["mm", "cm", "m", "km", "g", "kg", "Cel", "bar", "mbar", "kPa", "Pa", "L", "l", "mL", "ml", "m3", "L/min", "l/min", "m3/h"];

    public static void Apply(INamedTypeSymbol type, List<MemberModel> members, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (m.ConvertUnits)
            {
                string? why = null;
                if (m.Quantity?.Ucum is not { } ucum) why = "set Ucum to the member's unit (e.g. Ucum = \"Cel\")";
                else if (Array.IndexOf(Convertible, ucum) < 0) why = $"'{ucum}' has no display conversion (supported: {string.Join(", ", Convertible)})";
                else if (m.Format is not null || m.CurrencyMember is not null) why = "a formatted (percent or currency) member is not converted";
                if (why is not null) diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidUnitConversion, location, type.Name, m.Name, why));
            }
            if (m.CurrencyMember is not { } name) continue;
            var target = members.Find(t => t.Name == name);
            if (target is null || target.Kind != ClrKind.String)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidCurrencyMember, location, type.Name, m.Name,
                    target is null ? $"'{name}' is not a member of {type.Name}" : $"'{name}' must be a string member (an ISO 4217 code)"));
                continue;
            }
            string? reason = null;
            if (m.Kind is not (ClrKind.Int32 or ClrKind.Int64 or ClrKind.Decimal or ClrKind.Double))
                reason = "only numeric members (decimal, double, int, long) carry a currency";
            else if (m.Unit is not null) reason = "a money member has no Unit";
            else if (m.Format is not null and not "currency") reason = $"Format '{m.Format}' conflicts with the row currency (omit it or use \"currency\")";
            if (reason is not null)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidCurrencyTarget, location, type.Name, m.Name, reason));
                continue;
            }
            members[i] = m with { Format = "currency" };
        }
    }
}
