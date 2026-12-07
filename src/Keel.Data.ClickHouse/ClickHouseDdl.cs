using System.Globalization;
using System.Text;
using Keel.Metadata;
using Keel.Runtime.Sql;

namespace Keel.Data.ClickHouse;

/// <summary>
/// MergeTree DDL for <see cref="EntityKind.Telemetry"/> entities (database = the entity's schema):
/// <c>tenant_id UUID</c> first, typed members (Nullable / LowCardinality as declared), codecs (DoubleDelta for the time member,
/// Gorilla for Float64, ZSTD everywhere), <c>PARTITION BY toYYYYMM(time)</c>, <c>ORDER BY (tenant_id, dimensions.., time)</c>,
/// optional TTL, the derived business-time columns of an entity with a business zone (<see cref="TelemetryBusinessTime"/>), and a non-replicated deduplication window so retried blocks (same token) are stored once.
/// </summary>
public static class ClickHouseDdl
{
    public const int DeduplicationWindow = 1000;

    private static ISqlDialect D => ClickHouseDialect.Instance;

    /// <summary>Quoted <c>`database`.`table`</c> of a telemetry entity.</summary>
    public static string TableName(EntityDescriptor e) => D.Table(e);

    /// <summary>One statement per element (the HTTP interface runs a single statement per request).</summary>
    public static IReadOnlyList<string> Statements(ModelRegistry registry)
    {
        var telemetry = registry.Entities.Where(e => e.Kind == EntityKind.Telemetry).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        var statements = new List<string>();
        foreach (var database in telemetry.Select(e => e.Schema).Distinct().Order(StringComparer.Ordinal))
            statements.Add($"CREATE DATABASE IF NOT EXISTS {D.Quote(database)}");
        statements.AddRange(telemetry.Select(CreateTable));
        // Tables created before their entity had a business zone gain the derived columns (idempotent).
        foreach (var e in telemetry.Where(e => e.BusinessZone is not null))
            foreach (var (name, type) in TelemetryBusinessTime.DerivedColumns)
                statements.Add($"ALTER TABLE {D.Table(e)} ADD COLUMN IF NOT EXISTS {D.Quote(name)} {type}");
        return statements;
    }

    /// <summary>The script form (statements separated by <c>;</c>).</summary>
    public static string Generate(ModelRegistry registry) => string.Concat(Statements(registry).Select(s => s + ";\n\n"));

    public static string CreateTable(EntityDescriptor e)
    {
        if (e.Kind != EntityKind.Telemetry || e.TimeIndex < 0)
            throw new ArgumentException($"'{e.Id}' is not a telemetry entity.", nameof(e));
        var time = e.Members[e.TimeIndex];
        var sb = new StringBuilder("CREATE TABLE IF NOT EXISTS ").Append(D.Table(e)).Append("\n(\n");
        sb.Append("    ").Append(D.Quote("tenant_id")).Append(" UUID");
        foreach (var m in e.Members)
            sb.Append(",\n    ").Append(D.Quote(m.Column)).Append(' ').Append(D.ColumnType(m)).Append(' ').Append(Codec(m, m.Index == e.TimeIndex));
        if (e.BusinessZone is not null)
            foreach (var (name, type) in TelemetryBusinessTime.DerivedColumns)
                sb.Append(",\n    ").Append(D.Quote(name)).Append(' ').Append(type);
        sb.Append("\n)\nENGINE = MergeTree\n");
        sb.Append("PARTITION BY toYYYYMM(").Append(D.Quote(time.Column)).Append(")\n");
        sb.Append("ORDER BY (").Append(D.Quote("tenant_id"));
        foreach (var i in e.OrderBy) sb.Append(", ").Append(D.Quote(e.Members[i].Column));
        sb.Append(')');
        if (e.TtlDays > 0)
            sb.Append("\nTTL toDateTime(").Append(D.Quote(time.Column)).Append(") + INTERVAL ")
                .Append(e.TtlDays.ToString(CultureInfo.InvariantCulture)).Append(" DAY DELETE");
        sb.Append("\nSETTINGS non_replicated_deduplication_window = ").Append(DeduplicationWindow.ToString(CultureInfo.InvariantCulture));
        if (e.OrderBy.Any(i => e.Members[i].IsNullable)) sb.Append(", allow_nullable_key = 1");
        return sb.ToString();
    }

    private static string Codec(MemberDescriptor m, bool isTime) => isTime
        ? "CODEC(DoubleDelta, ZSTD(1))"
        : m.DataType == DataType.Double ? "CODEC(Gorilla, ZSTD(1))" : "CODEC(ZSTD(1))";
}
