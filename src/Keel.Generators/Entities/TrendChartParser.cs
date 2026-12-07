using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>
/// <c>[TrendChart(name, members..)]</c> (telemetry charts) and <c>[Member(Unit = "..")]</c>. Problems are KEEL038 "Invalid trend chart":
/// <list type="number">
/// <item>the attribute on a class that is not [Telemetry];</item>
/// <item>the name is not a C# identifier, or two charts share it;</item>
/// <item>no members, an unknown or repeated member, or a member that is not int / long / decimal / double;</item>
/// <item><c>SplitBy</c> is unknown, the time member, or not string / enum / Guid / int / long / bool;</item>
/// <item><c>Scope</c> and <c>ScopeEntity</c> not set together, <c>Scope</c> not a Guid member, <c>ScopeEntity</c> not an [Entity] class
/// (or declared in an assembly without [KeelModule]);</item>
/// <item><c>DefaultRange</c> not one of 15m, 1h, 24h, 7d, 30d;</item>
/// <item>a <c>Unit</c> that is empty, longer than 16 characters or contains control characters (any entity).</item>
/// </list>
/// </summary>
internal static class TrendChartParser
{
    private const int MaxUnitLength = 16;
    private static readonly string[] Ranges = ["15m", "1h", "24h", "7d", "30d"];

    public static EquatableArray<TrendChartModel> Parse(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, int timeIndex,
        LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        void Report(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidTrendChart, location, type.Name, reason));
        foreach (var m in members)
        {
            if (m.Unit is not { } unit) continue;
            if (unit.Length is 0 or > MaxUnitLength || unit.Any(char.IsControl))
                Report($"the Unit of member '{m.Name}' must be 1..{MaxUnitLength} characters without control characters");
        }
        var attributes = type.FindAttributes(KnownNames.TrendChartAttribute).ToList();
        if (attributes.Count == 0) return EquatableArray<TrendChartModel>.Empty;
        if (kind != ModelKind.Telemetry)
        {
            Report("[TrendChart] applies to [Telemetry] classes only");
            return EquatableArray<TrendChartModel>.Empty;
        }

        var charts = new List<TrendChartModel>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in attributes)
        {
            var name = a.GetConstructorString(0) ?? "";
            if (!SyntaxFacts.IsValidIdentifier(name)) { Report($"chart name '{name}' must be a C# identifier"); continue; }
            if (!names.Add(name)) { Report($"chart '{name}' is declared twice"); continue; }
            var errors = diagnostics.Count;

            var plotted = new List<int>();
            var memberNames = a.ConstructorArguments.Length > 1 && a.ConstructorArguments[1].Kind == TypedConstantKind.Array
                ? a.ConstructorArguments[1].Values.Select(v => v.Value as string ?? "").ToList()
                : [];
            if (memberNames.Count == 0) Report($"chart '{name}' plots no members");
            foreach (var memberName in memberNames)
            {
                var i = members.FindIndex(m => m.Name == memberName);
                if (i < 0) Report($"chart '{name}': '{memberName}' is not a stored member");
                else if (plotted.Contains(i)) Report($"chart '{name}': member '{memberName}' is listed twice");
                else if (members[i].Kind is not (ClrKind.Int32 or ClrKind.Int64 or ClrKind.Decimal or ClrKind.Double))
                    Report($"chart '{name}': member '{memberName}' is not numeric (int, long, decimal or double)");
                else plotted.Add(i);
            }

            var splitBy = -1;
            if (a.GetNamedString("SplitBy") is { } split)
            {
                splitBy = members.FindIndex(m => m.Name == split);
                if (splitBy < 0 || splitBy == timeIndex)
                    Report($"chart '{name}': SplitBy '{split}' is not a stored member other than the time member");
                else if (members[splitBy].Kind is not (ClrKind.String or ClrKind.Enum or ClrKind.Guid or ClrKind.Int32 or ClrKind.Int64 or ClrKind.Boolean))
                    Report($"chart '{name}': SplitBy '{split}' must be a string, enum, Guid, int, long or bool member");
            }

            var scope = -1;
            string? scopeModule = null, scopeClass = null;
            var scopeName = a.GetNamedString("Scope");
            var scopeType = a.TryGetNamedArgument("ScopeEntity", out var st) ? st.Value as INamedTypeSymbol : null;
            if ((scopeName is null) != (scopeType is null))
                Report($"chart '{name}': Scope and ScopeEntity must be set together");
            else if (scopeName is not null && scopeType is not null)
            {
                scope = members.FindIndex(m => m.Name == scopeName);
                if (scope < 0 || members[scope].Kind != ClrKind.Guid)
                    Report($"chart '{name}': Scope '{scopeName}' must be a Guid member");
                if (!scopeType.HasAttribute(KnownNames.EntityAttribute))
                    Report($"chart '{name}': ScopeEntity '{scopeType.FullName()}' is not an [Entity] class");
                else if (SymbolEqualityComparer.Default.Equals(scopeType.ContainingAssembly, type.ContainingAssembly))
                    scopeClass = scopeType.Name;
                else if (scopeType.ContainingAssembly.GetModuleName() is { } module)
                    (scopeModule, scopeClass) = (module, scopeType.Name);
                else
                    Report($"chart '{name}': ScopeEntity '{scopeType.FullName()}' is declared in an assembly without [assembly: KeelModule]");
            }

            var range = a.GetNamedString("DefaultRange") ?? "24h";
            if (Array.IndexOf(Ranges, range) < 0) Report($"chart '{name}': DefaultRange '{range}' must be one of {string.Join(", ", Ranges)}");

            if (diagnostics.Count > errors) continue;
            var aggregate = a.TryGetNamedArgument("Aggregate", out var agg) && agg.Value is { } v ? Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture) : 0;
            charts.Add(new TrendChartModel(name, a.GetNamedString("Caption") ?? ToWords(name), plotted.ToEquatableArray(), aggregate,
                a.GetNamedBool("Envelope", true), splitBy, scope, scopeModule, scopeClass, range));
        }
        return charts.ToEquatableArray();
    }

    private static readonly string[] AggregateNames = ["Avg", "Min", "Max", "Sum", "Count", "Last"];

    public static void Emit(SourceBuilder w, EntityModel model)
    {
        w.Line("TrendCharts =");
        w.Open("[");
        foreach (var c in model.TrendCharts)
        {
            var aggregate = c.Aggregate >= 0 && c.Aggregate < AggregateNames.Length ? AggregateNames[c.Aggregate] : "Avg";
            var scope = c.ScopeClass is null ? "null" : Literal((c.ScopeModule ?? model.Module) + "." + c.ScopeClass);
            w.Line($"new global::Keel.Metadata.TrendChartDescriptor {{ Name = {Literal(c.Name)}, Caption = {Literal(c.Caption)}, " +
                $"Members = [{string.Join(", ", c.Members.Select(Literal))}], Aggregate = global::Keel.TrendAggregate.{aggregate}, " +
                $"Envelope = {Literal(c.Envelope)}, SplitBy = {Literal(c.SplitBy)}, Scope = {Literal(c.Scope)}, ScopeEntityId = {scope}, " +
                $"DefaultRange = {Literal(c.DefaultRange)} }},");
        }
        w.Close("],");
    }
}
