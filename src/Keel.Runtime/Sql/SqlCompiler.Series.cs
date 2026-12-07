using System.Text;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Security;
using Keel.Runtime.Telemetry;

namespace Keel.Runtime.Sql;

/// <summary>A validated series request: resolved fields, the bucket grid and the effective (grid-aligned) time range.</summary>
public sealed class SeriesPlan
{
    public required EntityDescriptor Entity { get; init; }
    public required EntityPermissions Permissions { get; init; }
    public required BucketPlan Buckets { get; init; }
    public required IReadOnlyList<(SeriesSpec Spec, ResolvedField Field, DataType Type)> Series { get; init; }
    public ResolvedField? Split { get; init; }
    public int Top { get; init; }
    public Keel.Criteria.CriteriaNode? Filter { get; init; }
}

public sealed partial class SqlCompiler
{
    /// <summary>Column names of the series statements (never written to clients as such).</summary>
    public const string SlotColumn = "$slot", OtherColumn = "$other", KeyColumn = "$key";

    /// <summary>
    /// Validates a series request against the caller's permissions: the entity must be readable telemetry, <c>from</c>/<c>to</c> set and
    /// within <see cref="SqlCompilerOptions.MaxTelemetryGroupRange"/>, every series field a readable member (unknown and unreadable fields
    /// share one 400, like grouped queries) of a numeric type (any type for <c>count</c>), the split member readable and groupable, the time
    /// zone known and the bucket allowed. Throws <see cref="KeelQueryException"/> / <see cref="KeelForbiddenException"/>.
    /// </summary>
    public SeriesPlan PlanSeries(EntityDescriptor entity, SeriesRequest request, EntityPermissions permissions)
    {
        if (entity.Kind != EntityKind.Telemetry) throw new KeelQueryException($"'{entity.Caption}' is not a telemetry entity.");
        RequireRead(permissions);
        if (request.From is not { } from || request.To is not { } to)
            throw new KeelQueryException("Telemetry queries require 'from' and 'to'.");
        if (to <= from) throw new KeelQueryException("'to' must be later than 'from'.");
        var max = Options.MaxTelemetryGroupRange;
        if (to - from > max) throw new KeelQueryException($"The time range exceeds the maximum of {max.TotalDays:0.##} days.");
        var zone = Export.ExportValues.FindZone(request.TimeZone) ?? throw new KeelQueryException("Unknown time zone in 'timeZone'.");
        if (request.Series.Count == 0) throw new KeelQueryException("'series' must name at least one member.");

        var series = new List<(SeriesSpec, ResolvedField, DataType)>();
        foreach (var spec in request.Series)
        {
            var f = Resolver.Resolve(entity, spec.Field, permissions, FieldUsage.Aggregate);
            var numeric = f.DataType is DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double;
            if (f.IsReference || (!numeric && spec.Function != TrendAggregate.Count))
                throw new KeelQueryException($"Aggregate '{SeriesBuckets.FunctionName(spec.Function)}' is not supported for field '{f.Path}'.");
            if (series.Exists(s => s.Item1.Label == spec.Label)) continue;
            var type = spec.Function switch
            {
                TrendAggregate.Count => DataType.Int64,
                TrendAggregate.Avg => Dialect.AggregateType(Keel.Query.AggregateFunction.Avg, f.DataType),
                TrendAggregate.Sum => Dialect.AggregateType(Keel.Query.AggregateFunction.Sum, f.DataType),
                _ => f.DataType,
            };
            series.Add((spec, f, type));
        }

        ResolvedField? split = null;
        if (request.SplitBy is { } splitBy)
        {
            split = Resolver.Resolve(entity, splitBy, permissions, FieldUsage.Group);
            if (split.IsReference || split.Root.Index == entity.TimeIndex
                || split.DataType is not (DataType.String or DataType.Enum or DataType.Guid or DataType.Int32 or DataType.Int64 or DataType.Boolean))
                throw new KeelQueryException($"Field '{split.Path}' cannot split a series.");
        }

        var bucket = request.Bucket is null or "auto" ? SeriesBuckets.Auto(to - from, request.Points) : request.Bucket;
        if (SeriesBuckets.IsBusiness(bucket) ? request.PerSite is not null && entity.BusinessZone is null : SeriesBuckets.Seconds(bucket) is null)
            throw new KeelQueryException($"Unknown bucket '{(bucket.Length > 16 ? bucket[..16] : bucket)}' (auto, {string.Join(", ", SeriesBuckets.Allowed.Select(a => a.Name))}"
                + (entity.BusinessZone is null ? ")." : ", productionDay, shift)."));
        var buckets = BucketPlan.For(request, bucket, from, to, zone);
        var top = Math.Clamp(request.Top, 1, SeriesRequest.MaxTop);
        if ((long)buckets.Count * series.Count * (split is null ? 1 : top + 1) > SeriesRequest.MaxValues)
            throw new KeelQueryException($"The series would exceed {SeriesRequest.MaxValues} values: use a wider bucket, fewer members or fewer split keys.");
        return new SeriesPlan
        {
            Entity = entity, Permissions = permissions, Buckets = buckets, Series = series, Split = split, Top = top, Filter = request.Filter,
        };
    }

    /// <summary>
    /// The split keys with the most rows: <c>SELECT key, count(*) .. WHERE tenant AND read AND range AND filter GROUP BY key
    /// ORDER BY count(*) DESC, key LIMIT top + 1</c> (one more than <see cref="SeriesPlan.Top"/>: more rows mean "others" exist). Unreadable
    /// rows never count, so a hidden object can neither be a key nor push a visible one out.
    /// </summary>
    public SqlCommandSpec BuildSeriesKeys(SeriesPlan plan, CriteriaContext context)
    {
        var split = plan.Split ?? throw new ArgumentException("The plan has no split member.", nameof(plan));
        var b = Begin(plan.Entity, plan.Permissions, context);
        var where = SeriesWhere(b, plan);
        var key = b.Expression(split);
        var sql = new StringBuilder("SELECT ").Append(key).Append(", count(*)").Append(b.From())
            .Append(" WHERE ").AppendJoin(" AND ", where)
            .Append(" GROUP BY ").Append(key)
            .Append(" ORDER BY count(*) DESC, ").Append(OrderItem(key, false, split.IsNullable))
            .Append(" LIMIT ").Append(plan.Top + 1)
            .Append(Dialect.SelectSuffix(b.HasJoins));
        return new SqlCommandSpec
        {
            Sql = sql.ToString(), Parameters = b.Parameters, Limit = plan.Top + 1,
            Columns = [new SqlColumn(KeyColumn, split.DataType, SqlColumnKind.GroupKey, split.Leaf), new SqlColumn("count", DataType.Int64, SqlColumnKind.Count, null)],
        };
    }

    /// <summary>
    /// The buckets: <c>SELECT slot[, other, key], count(*), agg.. WHERE tenant AND read AND range AND filter GROUP BY slot[, other, key]
    /// ORDER BY slot</c>. The slot is the bucket index on <see cref="SeriesPlan.Buckets"/>: <c>intDiv(ms - origin, width)</c> for fixed widths,
    /// <c>dateDiff('day', originDay, toDate32(time, zone))</c> for local days. With a split member, rows whose key is not one of
    /// <paramref name="keys"/> are aggregated into one "others" group per bucket (<c>other = true</c>, key NULL). ClickHouse only.
    /// </summary>
    public SqlCommandSpec BuildSeries(SeriesPlan plan, CriteriaContext context, IReadOnlyList<TypedValue>? keys = null)
    {
        if (Dialect is not ClickHouseDialect) throw new NotSupportedException("Series are compiled for ClickHouse only.");
        var b = Begin(plan.Entity, plan.Permissions, context);
        var where = SeriesWhere(b, plan);
        var time = b.Expression(TimeField(plan));
        var buckets = plan.Buckets;
        var slot = Slot(b, buckets, time);

        var columns = new List<SqlColumn> { new(SlotColumn, DataType.Int64, SqlColumnKind.GroupKey, null) };
        var select = new List<string> { slot + " AS __keel_slot" };
        var group = "__keel_slot";
        if (plan.Split is { } split)
        {
            var key = b.Expression(split);
            var inTop = InKeys(b, key, split, keys ?? []);
            select.Add("NOT (" + inTop + ") AS __keel_other");
            select.Add("if(__keel_other, NULL, " + key + ") AS __keel_key");
            columns.Add(new SqlColumn(OtherColumn, DataType.Boolean, SqlColumnKind.GroupKey, null));
            columns.Add(new SqlColumn(KeyColumn, split.DataType, SqlColumnKind.GroupKey, split.Leaf));
            group += ", __keel_other, __keel_key";
        }
        select.Add("count(*)");
        columns.Add(new SqlColumn("count", DataType.Int64, SqlColumnKind.Count, null));
        foreach (var (spec, f, type) in plan.Series)
        {
            var expr = b.Expression(f);
            select.Add(spec.Function switch
            {
                TrendAggregate.Avg => "avg(" + expr + ")",
                TrendAggregate.Min => "min(" + expr + ")",
                TrendAggregate.Max => "max(" + expr + ")",
                TrendAggregate.Sum => "sum(" + expr + ")",
                TrendAggregate.Count => "count(" + expr + ")",
                _ => "argMax(" + expr + ", " + time + ")",
            });
            columns.Add(new SqlColumn(spec.Label, type, SqlColumnKind.Aggregate, f.Leaf));
        }
        var limit = buckets.Count * (plan.Split is null ? 1 : plan.Top + 1) + 1;
        var sql = new StringBuilder("SELECT ").AppendJoin(", ", select).Append(b.From())
            .Append(" WHERE ").AppendJoin(" AND ", where)
            .Append(" GROUP BY ").Append(group)
            .Append(buckets.Kind >= BucketKind.Grid ? " HAVING __keel_slot >= 0 AND __keel_slot < " + buckets.Count : "")
            .Append(" ORDER BY __keel_slot")
            .Append(" LIMIT ").Append(limit)
            .Append(Dialect.SelectSuffix(b.HasJoins));
        return new SqlCommandSpec { Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, Limit = limit };
    }

    /// <summary>
    /// The bucket index of a row (ClickHouse): fixed widths <c>intDiv(ms - origin, width)</c>; local wall-clock widths the same over the
    /// local time (<c>ms + timeZoneOffset(toTimeZone(time, zone)) * 1000</c>); days <c>dateDiff('day', originDay, toDate32(time, zone))</c>,
    /// weeks that divided by 7 (the origin is a week start), months <c>toYear * 12 + toMonth - 1 - originMonth</c> of the local date.
    /// </summary>
    private static string Slot(SqlQueryBuilder b, BucketPlan buckets, string time)
    {
        string Zone() => b.Param(TypedValue.String(buckets.ZoneId), null);
        string LocalDate() => "toDate32(" + time + ", " + Zone() + ")";
        string Days() => "dateDiff('day', " + b.Param(TypedValue.Date(buckets.OriginDay), null) + ", " + LocalDate() + ")";
        string Width() => b.Param(TypedValue.Int64(buckets.WidthMs), null);
        return buckets.Kind switch
        {
            BucketKind.Day => Days(),
            BucketKind.Week => "intDiv(" + Days() + ", 7)",
            BucketKind.Month => "(toYear(" + LocalDate() + ") * 12 + toMonth(" + LocalDate() + ") - 1 - " + b.Param(TypedValue.Int64(buckets.OriginMonth), null) + ")",
            BucketKind.Grid => GridSlot(buckets, time),
            BucketKind.SiteDay => SiteDays(b, buckets, time),
            BucketKind.SiteShift => "if(indexOf([" + string.Join(", ", buckets.ShiftNames!.Select(n => b.Param(TypedValue.String(n), null))) + "], "
                + b.Column(SqlQueryBuilder.RootAlias, BusinessTimeColumns.Shift) + ") AS __keel_si = 0, -1, " + SiteDays(b, buckets, time) + " * "
                + buckets.ShiftNames!.Length + " + __keel_si - 1)",
            BucketKind.LocalFixed => "intDiv(toUnixTimestamp64Milli(" + time + ") + timeZoneOffset(toTimeZone(" + time + ", " + Zone() + ")) * 1000 - "
                + b.Param(TypedValue.Int64(buckets.OriginLocal), null) + ", " + Width() + ")",
            _ => "intDiv(toUnixTimestamp64Milli(" + time + ") - " + b.Param(TypedValue.Int64(buckets.Origin), null) + ", " + Width() + ")",
        };
    }

    /// <summary>Grid buckets: the first bucket ending after the row (<c>arrayFirstIndex</c> over the ends), -1 in a gap between shifts.</summary>
    private static string GridSlot(BucketPlan buckets, string time)
    {
        if (buckets.Count == 0) return "-1";
        static string Array(long[] values) => "[" + string.Join(", ", values.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";
        var ms = "toUnixTimestamp64Milli(" + time + ")";
        var k = "arrayFirstIndex(x -> x > " + ms + ", " + Array(buckets.Ends!) + ")";
        return "if(" + k + " AS __keel_k > 0 AND arrayElement(" + Array(buckets.Starts) + ", __keel_k) <= " + ms + ", __keel_k - 1, -1)";
    }

    /// <summary>Per-site days: the stored production date (rows stored without one: the local date in the organization zone).</summary>
    private static string SiteDays(SqlQueryBuilder b, BucketPlan buckets, string time) =>
        "dateDiff('day', " + b.Param(TypedValue.Date(buckets.OriginDay), null) + ", ifNull(" + b.Column(SqlQueryBuilder.RootAlias, BusinessTimeColumns.ProductionDate)
        + ", toDate32(" + time + ", " + b.Param(TypedValue.String(buckets.ZoneId), null) + ")))";

    /// <summary>tenant (p1), the read predicate (over true data), the grid's time range, then the client filter (user mode).</summary>
    private List<string> SeriesWhere(SqlQueryBuilder b, SeriesPlan plan)
    {
        var where = new List<string> { b.TenantPredicate() };
        if (b.PermissionCriteria(plan.Permissions.ReadPredicate) is { } read) where.Add(read);
        var time = TimeField(plan);
        var expr = b.Expression(time);
        where.Add(expr + " >= " + b.Param(TypedValue.DateTime(plan.Buckets.From), time.Leaf) + " AND " + expr + " < "
            + b.Param(TypedValue.DateTime(plan.Buckets.To), time.Leaf));
        if (plan.Filter is { } filter) where.Add(b.UserCriteria(filter));
        return where;
    }

    private ResolvedField TimeField(SeriesPlan plan) =>
        Resolver.Resolve(plan.Entity, plan.Entity.Members[plan.Entity.TimeIndex].Name, plan.Permissions, FieldUsage.Select);

    /// <summary><c>key IN (..)</c> over the non-null keys, <c>OR key IS NULL</c> when NULL is one of them; FALSE for no keys.</summary>
    private string InKeys(SqlQueryBuilder b, string key, ResolvedField split, IReadOnlyList<TypedValue> keys)
    {
        var parts = new List<string>();
        var values = keys.Where(k => !k.IsNull).ToList();
        if (values.Count > 0) parts.Add(key + " IN (" + string.Join(", ", values.Select(v => b.Param(v, split.Leaf))) + ")");
        if (keys.Any(k => k.IsNull)) parts.Add(key + " IS NULL");
        return parts.Count == 0 ? Dialect.Literal(false) : string.Join(" OR ", parts);
    }
}
