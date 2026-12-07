using System.Buffers;
using System.Globalization;
using System.Text;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Keel.Runtime.Time;

namespace Keel.Data.ClickHouse;

/// <summary>Options of <see cref="TelemetryBusinessTime.DeriveAsync"/>.</summary>
public sealed record TelemetryDeriveOptions
{
    /// <summary>False (backfill): only rows never derived (<c>production_date IS NULL</c>). True (re-derive): every row in the range,
    /// overwriting the frozen history with today's zones and calendars.</summary>
    public bool Rederive { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
}

/// <summary>What <see cref="TelemetryBusinessTime.DeriveAsync"/> did: rows matched, scope objects, mutations run.</summary>
public sealed record TelemetryDeriveResult(long Rows, int Objects, int Mutations);

/// <summary>
/// Business time of telemetry with a business zone (README "Business time zones and work calendars"): every row stores
/// <c>business_zone</c>, <c>work_calendar</c>, <c>production_date</c> (Date32) and <c>shift</c>, derived at ingest from the scope object's
/// zone and calendar. History is frozen: changing a site's zone or calendar does not move stored rows. Rows written without derivation
/// (typed writers, seeders, rows ingested before the entity had a zone) keep <c>production_date</c> NULL until <see cref="DeriveAsync"/>
/// (<c>keel telemetry derive</c>) fills them; with <see cref="TelemetryDeriveOptions.Rederive"/> it recomputes a range.
/// </summary>
public static class TelemetryBusinessTime
{
    /// <summary>Production days and shifts are computed in C# (the same <see cref="BusinessClock"/> as everywhere) per window of this
    /// many days, and applied as one <c>ALTER TABLE .. UPDATE</c> with boundary arrays per (zone, calendar) group.</summary>
    public const int WindowDays = 92;
    public const int MaxIdsPerMutation = 1000;
    public const int MaxObjects = 100_000;

    /// <summary>The derived columns (name, ClickHouse type with default) after the member columns.</summary>
    public static readonly IReadOnlyList<(string Name, string Type)> DerivedColumns =
    [
        (BusinessTimeColumns.Zone, "LowCardinality(String) DEFAULT '' CODEC(ZSTD(1))"),
        (BusinessTimeColumns.Calendar, "LowCardinality(String) DEFAULT '' CODEC(ZSTD(1))"),
        (BusinessTimeColumns.ProductionDate, "Nullable(Date32) DEFAULT NULL CODEC(ZSTD(1))"),
        (BusinessTimeColumns.Shift, "LowCardinality(String) DEFAULT '' CODEC(ZSTD(1))"),
    ];

    private static ISqlDialect D => ClickHouseDialect.Instance;

    /// <summary>Insert columns: tenant, members, then the derived columns.</summary>
    public static IEnumerable<string> Columns(EntityDescriptor entity) =>
        [.. RowBinarySink.Columns(entity), .. DerivedColumns.Select(c => D.Quote(c.Name))];

    /// <summary>Index of the scope member (the object the zone comes from), or -1.</summary>
    public static int ScopeIndex(EntityDescriptor entity) =>
        entity.BusinessZone?.ScopeMember is { } name && entity.FindMember(name) is { DataType: DataType.Guid } m ? m.Index : -1;

    /// <summary>Distinct scope ids of parsed rows (NULL ⇒ <see cref="Guid.Empty"/>: the organization zone).</summary>
    public static IReadOnlyCollection<Guid> ScopeIds(EntityDescriptor entity, IEnumerable<TypedValue[]> rows)
    {
        var index = ScopeIndex(entity);
        return rows.Select(r => index < 0 || r[index].IsNull ? Guid.Empty : r[index].AsGuid).ToHashSet();
    }

    /// <summary>Writes the derived columns of one row (RowBinary). No stamp or no time: underived (empty, NULL date).</summary>
    public static void WriteDerived(IBufferWriter<byte> output, BusinessStamp? stamp, DateTimeOffset? time)
    {
        if (stamp is null || time is null)
        {
            RowBinary.WriteString(output, "");
            RowBinary.WriteString(output, "");
            RowBinary.WriteByte(output, 1);
            RowBinary.WriteString(output, "");
            return;
        }
        var (date, shift) = stamp.Derive(time.Value);
        RowBinary.WriteString(output, stamp.Zone);
        RowBinary.WriteString(output, stamp.Calendar);
        RowBinary.WriteByte(output, 0);
        RowBinary.WriteDate32(output, date);
        RowBinary.WriteString(output, shift);
    }

    /// <summary>
    /// Backfill (or re-derive) the business-time columns of <paramref name="tenant"/>'s rows: lists the scope objects with rows to derive,
    /// resolves their stamps, and runs one synchronous mutation per (zone, calendar) group, window and id chunk. Idempotent: a backfill
    /// only touches rows whose <c>production_date</c> is NULL, so running it again changes nothing. Needs a ClickHouse user allowed to
    /// <c>ALTER TABLE .. UPDATE</c> (the admin user of <c>keel ch apply</c>).
    /// </summary>
    public static async Task<TelemetryDeriveResult> DeriveAsync(ClickHouseClient client, EntityDescriptor entity, Guid tenant,
        BusinessStampResolver resolve, TelemetryDeriveOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(options);
        if (entity.Kind != EntityKind.Telemetry || entity.BusinessZone is null || ScopeIndex(entity) < 0)
            throw new KeelQueryException($"'{entity.Id}' is not telemetry with a business zone.");
        var table = ClickHouseDdl.TableName(entity);
        var scope = D.Quote(entity.Members[ScopeIndex(entity)].Column);
        var time = D.Quote(entity.Members[entity.TimeIndex].Column);
        var filter = Filter(tenant, time, options);
        var text = await client.QueryScalarAsync(
            $"SELECT toString(ifNull({scope}, toUUID('{Guid.Empty}'))), toUnixTimestamp64Milli(min({time})), toUnixTimestamp64Milli(max({time})), count() " +
            $"FROM {table} WHERE {filter} GROUP BY 1 ORDER BY 1 LIMIT {MaxObjects + 1}", ct);
        var objects = new List<(Guid Id, long Min, long Max, long Rows)>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split('\t');
            objects.Add((Guid.Parse(f[0], CultureInfo.InvariantCulture), long.Parse(f[1], CultureInfo.InvariantCulture),
                long.Parse(f[2], CultureInfo.InvariantCulture), long.Parse(f[3], CultureInfo.InvariantCulture)));
        }
        if (objects.Count > MaxObjects) throw new KeelQueryException($"More than {MaxObjects} objects; derive a narrower time range.");
        if (objects.Count == 0) return new TelemetryDeriveResult(0, 0, 0);
        var stamps = await resolve([.. objects.Select(o => o.Id)], ct);
        var mutations = 0;
        foreach (var group in objects.Where(o => stamps.ContainsKey(o.Id)).GroupBy(o => (stamps[o.Id].Zone, stamps[o.Id].Calendar)))
        {
            var stamp = stamps[group.First().Id];
            var first = DateTimeOffset.FromUnixTimeMilliseconds(group.Min(o => o.Min));
            var last = DateTimeOffset.FromUnixTimeMilliseconds(group.Max(o => o.Max)).AddMilliseconds(1);
            var ids = group.Select(o => o.Id).ToList();
            for (var from = first; from < last; from = from.AddDays(WindowDays))
            {
                var to = from.AddDays(WindowDays) < last ? from.AddDays(WindowDays) : last;
                var set = SetClause(stamp, time, from, to);
                for (var i = 0; i < ids.Count; i += MaxIdsPerMutation)
                {
                    var list = string.Join(", ", ids.Skip(i).Take(MaxIdsPerMutation).Select(id => $"toUUID('{id:D}')"));
                    var sql = $"ALTER TABLE {table} UPDATE {set} WHERE {filter} AND ifNull({scope}, toUUID('{Guid.Empty}')) IN ({list}) " +
                              $"AND {time} >= {Instant(from)} AND {time} < {Instant(to)}";
                    await client.ExecuteAsync(sql, new Dictionary<string, string> { ["mutations_sync"] = "2" }, ct);
                    mutations++;
                }
            }
        }
        return new TelemetryDeriveResult(objects.Sum(o => o.Rows), objects.Count, mutations);
    }

    private static string Filter(Guid tenant, string time, TelemetryDeriveOptions options)
    {
        var sb = new StringBuilder($"tenant_id = toUUID('{tenant:D}')");
        if (!options.Rederive) sb.Append(" AND ").Append(D.Quote(BusinessTimeColumns.ProductionDate)).Append(" IS NULL");
        if (options.From is { } f) sb.Append(" AND ").Append(time).Append(" >= ").Append(Instant(f));
        if (options.To is { } t) sb.Append(" AND ").Append(time).Append(" < ").Append(Instant(t));
        return sb.ToString();
    }

    /// <summary><c>business_zone = .., work_calendar = .., production_date = dates[first day end &gt; t], shift = ..</c> for one window.</summary>
    private static string SetClause(BusinessStamp stamp, string time, DateTimeOffset from, DateTimeOffset to)
    {
        var clock = stamp.Clock;
        var ms = $"toUnixTimestamp64Milli({time})";
        var dates = new List<string>();
        var ends = new List<string>();
        for (var day = clock.ProductionDate(from); ; day = day.AddDays(1))
        {
            var (_, end) = clock.ProductionDay(day);
            dates.Add($"toDate32('{day:yyyy-MM-dd}')");
            ends.Add(end.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            if (end >= to) break;
        }
        var sb = new StringBuilder()
            .Append(D.Quote(BusinessTimeColumns.Zone)).Append(" = ").Append(Literal(stamp.Zone)).Append(", ")
            .Append(D.Quote(BusinessTimeColumns.Calendar)).Append(" = ").Append(Literal(stamp.Calendar)).Append(", ")
            .Append(D.Quote(BusinessTimeColumns.ProductionDate)).Append(" = arrayElement([").AppendJoin(", ", dates)
            .Append("], arrayFirstIndex(x -> x > ").Append(ms).Append(", [").AppendJoin(", ", ends).Append("])), ")
            .Append(D.Quote(BusinessTimeColumns.Shift)).Append(" = ");
        var shifts = clock.ShiftsBetween(from, to, BusinessClock.MaxShifts, out _);
        if (shifts.Count == 0) return sb.Append("''").ToString();
        var starts = string.Join(", ", shifts.Select(s => s.Start.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        var shiftEnds = string.Join(", ", shifts.Select(s => s.End.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        var names = string.Join(", ", shifts.Select(s => Literal(s.Name)));
        var index = $"arrayFirstIndex(x -> x > {ms}, [{shiftEnds}])";
        return sb.Append($"if({index} > 0 AND arrayElement([{starts}], {index}) <= {ms}, arrayElement([{names}], {index}), '')").ToString();
    }

    private static string Instant(DateTimeOffset value) =>
        $"fromUnixTimestamp64Milli(toInt64({value.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}), 'UTC')";

    private static string Literal(string value) => "'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";
}
