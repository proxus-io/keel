using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>
/// A [TimeSeries] or [TimeSeriesRollup]: the source telemetry class (SourceModule null = the declaring module) and member names, or the
/// rollup's relation end and series; the semantic id is expanded.
/// </summary>
internal sealed record TimeSeriesModel(string Name, string Caption, string? SourceModule, string? SourceClass, string? Value, string? Key,
    string? TagMember, string? Tag, string? Unit, int Interpolation, int Aggregate, SemanticIdModel? Semantic, string DefaultRange,
    string? RollupRelation, string? RollupSeries);

/// <summary>
/// <c>[TimeSeries(name, typeof(Source), member)]</c> and <c>[TimeSeriesRollup(name, relation, series)]</c> on an [Entity] class. Problems:
/// <list type="bullet">
/// <item>KEEL057 "Invalid time series": not on an [Entity]; the source is not a [Telemetry] class (or lives in an assembly without
/// [KeelModule]); the value member is not a numeric stored member of the source; <c>Key</c> missing or not a Guid member;
/// <c>TagMember</c>/<c>Tag</c> not set together, the tag member not a string or enum, the tag not a value of the enum; an empty or overlong
/// <c>Unit</c>; a <c>DefaultRange</c> that is not a preset;</item>
/// <item>KEEL058 "Invalid time series rollup": an invalid relation or series name, the same preset rule (the relation and the series are
/// checked on the composed model at startup);</item>
/// <item>KEEL059 "Duplicate time series name": a name that is not a C# identifier, declared twice, or used by a member, calculated member or
/// collection of the entity.</item>
/// </list>
/// An invalid <c>Semantic</c> id is the usual KEEL050/KEEL051.
/// </summary>
internal static class TimeSeriesParser
{
    private const int MaxUnitLength = 16;
    private static readonly string[] Ranges = ["15m", "1h", "24h", "7d", "30d"];

    public static EquatableArray<TimeSeriesModel> Parse(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members,
        List<CalculatedModel> calculated, List<CollectionModel> collections, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        var bound = type.FindAttributes(KnownNames.TimeSeriesAttribute).ToList();
        var rollups = type.FindAttributes(KnownNames.TimeSeriesRollupAttribute).ToList();
        if (bound.Count == 0 && rollups.Count == 0) return EquatableArray<TimeSeriesModel>.Empty;
        if (kind != ModelKind.Entity)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidTimeSeries, location, type.Name, "*",
                "[TimeSeries] and [TimeSeriesRollup] apply to [Entity] classes only"));
            return EquatableArray<TimeSeriesModel>.Empty;
        }
        var prefixes = SemanticParser.Prefixes(type.ContainingAssembly);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<TimeSeriesModel>();
        foreach (var a in bound.Concat(rollups))
        {
            var at = LocationInfo.From(a) ?? location;
            var name = a.GetConstructorString(0) ?? "";
            var rollup = rollups.Contains(a);
            void Report(string reason) => diagnostics.Add(DiagnosticInfo.Create(
                rollup ? KeelDiagnostics.InvalidTimeSeriesRollup : KeelDiagnostics.InvalidTimeSeries, at, type.Name, name, reason));
            if (NameError(name, names, members, calculated, collections) is { } nameError)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.DuplicateTimeSeriesName, at, type.Name, name, nameError));
                continue;
            }
            var errors = diagnostics.Count;
            var range = a.GetNamedString("DefaultRange") ?? "24h";
            if (Array.IndexOf(Ranges, range) < 0) Report($"DefaultRange '{range}' must be one of {string.Join(", ", Ranges)}");
            SemanticIdModel? semantic = null;
            if (a.GetNamedString("Semantic") is { } raw)
            {
                var parsed = SemanticIdSyntax.Classify(raw, prefixes);
                if (parsed.Ok) semantic = new SemanticIdModel(parsed.Value!, parsed.Scheme);
                else diagnostics.Add(parsed.UnknownPrefix is { } prefix
                    ? DiagnosticInfo.Create(KeelDiagnostics.UnknownVocabularyPrefix, at, raw, type.Name + "." + name, prefix)
                    : DiagnosticInfo.Create(KeelDiagnostics.InvalidSemanticId, at, raw, type.Name + "." + name, parsed.Error ?? "invalid"));
            }
            var aggregate = a.TryGetNamedArgument("Aggregate", out var agg) && agg.Value is { } av ? Convert.ToInt32(av, System.Globalization.CultureInfo.InvariantCulture) : 0;
            var caption = a.GetNamedString("Caption") ?? ToWords(name);

            if (rollup)
            {
                var relation = a.GetConstructorString(1) ?? "";
                var series = a.GetConstructorString(2) ?? "";
                if (!SyntaxFacts.IsValidIdentifier(relation)) Report($"relation '{relation}' must be a relation end name (a C# identifier)");
                if (!SyntaxFacts.IsValidIdentifier(series)) Report($"series '{series}' must be a series name (a C# identifier)");
                if (diagnostics.Count > errors) continue;
                result.Add(new TimeSeriesModel(name, caption, null, null, null, null, null, null, null, 0, aggregate, semantic, range, relation, series));
                continue;
            }

            var source = a.ConstructorArguments.Length > 1 ? a.ConstructorArguments[1].Value as INamedTypeSymbol : null;
            var valueName = a.GetConstructorString(2) ?? "";
            string? sourceModule = null;
            if (source is null || !source.HasAttribute(KnownNames.TelemetryAttribute))
            {
                Report($"source '{source?.FullName() ?? "null"}' is not a [Telemetry] class");
                continue;
            }
            if (!SymbolEqualityComparer.Default.Equals(source.ContainingAssembly, type.ContainingAssembly))
            {
                sourceModule = source.ContainingAssembly.GetModuleName();
                if (sourceModule is null) Report($"source '{source.FullName()}' is declared in an assembly without [assembly: KeelModule]");
            }
            var value = Kind(source, valueName);
            if (value is not (ClrKind.Int32 or ClrKind.Int64 or ClrKind.Decimal or ClrKind.Double))
                Report($"'{valueName}' is not a numeric (int, long, decimal, double) stored member of '{source.Name}'");
            var key = a.GetNamedString("Key");
            if (key is null) Report("Key (the source's Guid member holding the object id) is required");
            else if (Kind(source, key) != ClrKind.Guid) Report($"Key '{key}' is not a Guid member of '{source.Name}'");
            var tagMember = a.GetNamedString("TagMember");
            var tag = a.GetNamedString("Tag");
            if ((tagMember is null) != (tag is null)) Report("TagMember and Tag must be set together");
            else if (tagMember is not null)
            {
                var tagKind = Kind(source, tagMember);
                if (tagKind is not (ClrKind.String or ClrKind.Enum)) Report($"TagMember '{tagMember}' is not a string or enum member of '{source.Name}'");
                else if (tagKind == ClrKind.Enum && TypeHierarchy.FindMapped(source, tagMember)?.Type is INamedTypeSymbol e
                         && !e.GetMembers().OfType<IFieldSymbol>().Any(f => f.HasConstantValue && f.Name == tag))
                    Report($"Tag '{tag}' is not a value of '{source.Name}.{tagMember}'");
                else if (tag!.Length is 0 or > 200) Report("Tag must be 1..200 characters");
            }
            var unit = a.GetNamedString("Unit");
            if (unit is not null && (unit.Length is 0 or > MaxUnitLength || unit.Any(char.IsControl)))
                Report($"Unit must be 1..{MaxUnitLength} characters without control characters");
            var interpolation = a.TryGetNamedArgument("Interpolation", out var ip) && ip.Value is { } iv ? Convert.ToInt32(iv, System.Globalization.CultureInfo.InvariantCulture) : 0;
            if (diagnostics.Count > errors) continue;
            result.Add(new TimeSeriesModel(name, caption, sourceModule, source.Name, valueName, key, tagMember, tag, unit, interpolation, aggregate,
                semantic, range, null, null));
        }
        return result.ToEquatableArray();
    }

    private static string? NameError(string name, HashSet<string> names, List<MemberModel> members, List<CalculatedModel> calculated,
        List<CollectionModel> collections)
    {
        if (!SyntaxFacts.IsValidIdentifier(name)) return "must be a C# identifier";
        if (!names.Add(name)) return "is declared twice";
        if (members.Exists(m => m.Name == name) || calculated.Exists(c => c.Name == name) || collections.Exists(c => c.Name == name))
            return "is already a member or collection of the entity (series share the member namespace of permissions)";
        return null;
    }

    /// <summary>The kind of a stored member of <paramref name="source"/> (nullable value types unwrapped); null when absent.</summary>
    private static ClrKind? Kind(INamedTypeSymbol source, string name)
    {
        if (TypeHierarchy.FindMapped(source, name) is not { } p) return null;
        var type = p.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : p.Type;
        return MemberParser.TryGetKind(type, out var kind) ? kind : null;
    }

    private static readonly string[] AggregateNames = ["Avg", "Min", "Max", "Sum", "Count", "Last"];
    private static readonly string[] InterpolationNames = ["Linear", "Step", "None"];

    public static void Emit(SourceBuilder w, EntityModel model)
    {
        w.Line("Series =");
        w.Open("[");
        foreach (var s in model.Series)
        {
            var aggregate = s.Aggregate >= 0 && s.Aggregate < AggregateNames.Length ? AggregateNames[s.Aggregate] : "Avg";
            var interpolation = s.Interpolation >= 0 && s.Interpolation < InterpolationNames.Length ? InterpolationNames[s.Interpolation] : "Linear";
            var parts = new List<string>
            {
                $"Name = {Literal(s.Name)}", $"Caption = {Literal(s.Caption)}",
                $"Interpolation = global::Keel.SeriesInterpolation.{interpolation}", $"Aggregate = global::Keel.TrendAggregate.{aggregate}",
                $"DefaultRange = {Literal(s.DefaultRange)}",
            };
            if (s.SourceClass is not null)
            {
                parts.Add($"SourceEntityId = {Literal((s.SourceModule ?? model.Module) + "." + s.SourceClass)}");
                parts.Add($"ValueMember = {Literal(s.Value)}");
                parts.Add($"KeyMember = {Literal(s.Key)}");
                if (s.TagMember is not null) parts.Add($"TagMember = {Literal(s.TagMember)}, Tag = {Literal(s.Tag)}");
                if (s.Unit is not null) parts.Add($"Unit = {Literal(s.Unit)}");
            }
            if (s.RollupRelation is not null)
                parts.Add($"Rollup = new global::Keel.Metadata.TimeSeriesRollupDescriptor({Literal(s.RollupRelation)}, {Literal(s.RollupSeries)})");
            if (s.Semantic is { } id)
                parts.Add($"Semantic = {SemanticEmitter.Descriptor(new SemanticModel(new[] { id }.ToEquatableArray()))}");
            w.Line($"new global::Keel.Metadata.TimeSeriesDescriptor {{ {string.Join(", ", parts)} }},");
        }
        w.Close("],");
    }
}
