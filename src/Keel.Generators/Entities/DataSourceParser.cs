using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// <c>[Reference&lt;T&gt;(DataSourceCriteria = "..")]</c>: the candidates of a reference (dependent / cascading lookups). Problems are KEEL043
/// "Invalid reference data source":
/// <list type="number">
/// <item>declared on a member of a class that is not a stored [Entity] (telemetry, parameters objects);</item>
/// <item>malformed criteria, an unknown field of the <b>target</b> entity (a member name or one reference hop such as <c>Country.Code</c>),
/// an unknown operator or variable;</item>
/// <item>a <c>{"var":"this.X"}</c> parameter where X is not a persistent member of the declaring entity, is the reference itself or is a
/// JSON member;</item>
/// <item>collection criteria (any/all/count) — data source criteria are compiled for single objects too.</item>
/// </list>
/// Valid members get their parameter list (<see cref="MemberModel.DataSourceParameters"/>).
/// </summary>
internal static class DataSourceParser
{
    public static void Parse(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (m.DataSourceCriteria is not { } criteria) continue;
            var property = TypeHierarchy.FindMapped(type, m.Name);
            var at = (property is null ? null : LocationInfo.From(property)) ?? location;
            void Fail(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidDataSource, at, type.Name, m.Name, reason));
            if (kind != ModelKind.Entity)
            {
                Fail("data source criteria apply to references of stored [Entity] classes only");
                continue;
            }
            if (property is null || MemberParser.ReferenceTarget(property) is not { } target)
                continue; // the reference itself is reported by the member parser
            var parameters = new List<string>();
            var badParameter = (string?)null;
            bool ResolveThis(string name)
            {
                var holder = members.Find(x => x.Name == name);
                if (holder is null || holder.Name == m.Name || holder.Kind == ClrKind.Json)
                {
                    badParameter ??= name;
                    return false;
                }
                if (!parameters.Contains(name)) parameters.Add(name);
                return true;
            }
            if (CriteriaCheck.Validate(criteria, LogicParser.FieldsOf(target), ResolveThis) is { } error)
            {
                Fail(badParameter is not null
                    ? $"'this.{badParameter}' is not a persistent member of '{type.Name}' other than '{m.Name}' (JSON members cannot be parameters)"
                    : error + $" (fields are members of the target '{target.Name}'; parameters are written {{\"var\":\"this.Member\"}})");
                continue;
            }
            members[i] = m with { DataSourceParameters = parameters.ToEquatableArray() };
        }
    }
}
