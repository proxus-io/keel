using System.Globalization;
using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>A parameter of a displayed predicate probe: its placeholder, type and where its value comes from — never the value.</summary>
/// <param name="Source"><c>tenant</c>, <c>variable:currentUserId</c>, <c>variable:currentTenantId</c>, <c>variable:now</c>,
/// <c>variable:today</c> or <c>constant</c> (a criteria constant from code).</param>
public sealed record ProbeParameter(string Name, DataType DataType, string Source);

/// <summary>The SQL a permission predicate compiles to (for display only: never executed) and its labelled parameters.</summary>
public sealed record PredicateProbe(string Sql, IReadOnlyList<ProbeParameter> Parameters);

public sealed partial class SqlCompiler
{
    /// <summary>Sentinel values of <see cref="BuildPredicateProbe"/>: they only label parameters and never reach a database.</summary>
    public static readonly Guid ProbeTenant = new("00000000-0000-0000-0000-000000000001"), ProbeUser = new("00000000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset ProbeNow = new(2000, 1, 1, 12, 34, 56, TimeSpan.Zero);

    /// <summary>
    /// <c>SELECT t."id" FROM schema.table AS t [joins] WHERE t."tenant_id" = $1 AND (&lt;predicate&gt;)</c>: what
    /// <paramref name="predicate"/> (a permission predicate of <paramref name="permissions"/>, variables unresolved) compiles to, with the
    /// same trusted reference joins the API uses for permission predicates (no target read predicate: true data). Compiled with sentinel
    /// values (<see cref="ProbeTenant"/>, <see cref="ProbeUser"/>, a fixed "now") so the result depends on the model and role set only;
    /// each parameter is labelled by its source and its value is dropped. Display only — never execute it.
    /// </summary>
    public PredicateProbe BuildPredicateProbe(EntityDescriptor entity, CriteriaNode predicate, EntityPermissions permissions)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' has no key.");
        var b = Begin(entity, permissions, new CriteriaContext(ProbeUser, ProbeTenant, ProbeNow));
        var where = new List<string> { b.TenantPredicate() };
        if (b.PermissionCriteria(predicate) is { } compiled) where.Add("(" + compiled + ")");
        var sql = new StringBuilder("SELECT ").Append(b.Column(SqlQueryBuilder.RootAlias, key)).Append(b.From())
            .Append(" WHERE ").AppendJoin(" AND ", where).ToString();
        var parameters = b.Parameters.Select(p => new ProbeParameter("$" + p.Ordinal.ToString(CultureInfo.InvariantCulture), p.DataType,
            Source(p))).ToList();
        return new PredicateProbe(sql, parameters);
    }

    private static string Source(SqlParameterSpec p)
    {
        var v = p.Value;
        if (v.IsNull) return "constant";
        return v.Type switch
        {
            DataType.Guid when v.AsGuid == ProbeTenant => p.Ordinal == 1 ? "tenant" : "variable:currentTenantId",
            DataType.Guid when v.AsGuid == ProbeUser => "variable:currentUserId",
            DataType.DateTime when v.AsDateTime == ProbeNow => "variable:now",
            DataType.DateTime when v.AsDateTime == new DateTimeOffset(ProbeNow.UtcDateTime.Date, TimeSpan.Zero) => "variable:today",
            DataType.Date when v.AsDate == DateOnly.FromDateTime(ProbeNow.UtcDateTime) => "variable:today",
            _ => "constant",
        };
    }
}
