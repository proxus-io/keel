using System.Globalization;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>
/// Monthly partitions of <c>keel.audit_log</c> (owner connection). Run by <c>keel migrate apply</c> (current and next month), by the
/// host's <c>AuditPartitionMaintainer</c> (when <c>ConnectionStrings:KeelOwner</c> is configured) and by <c>keel audit partitions</c>.
/// </summary>
public static class AuditPartitions
{
    private const string Parent = "keel.audit_log";
    private const string Default = "keel.audit_log_default";

    /// <summary>Partition table name of the month containing <paramref name="month"/> (<c>audit_log_yyyyMM</c>).</summary>
    public static string NameOf(DateOnly month) => "audit_log_" + month.ToString("yyyyMM", CultureInfo.InvariantCulture);

    /// <inheritdoc cref="EnsureAsync(NpgsqlConnection, DateTimeOffset, int, CancellationToken)"/>
    public static async Task<List<string>> EnsureAsync(NpgsqlDataSource owner, DateTimeOffset now, int ahead, CancellationToken cancellationToken = default)
    {
        await using var connection = await owner.OpenConnectionAsync(cancellationToken);
        return await EnsureAsync(connection, now, ahead, cancellationToken);
    }

    /// <summary>
    /// Creates <c>keel.audit_log_yyyymm</c> for the month of <paramref name="now"/> and the next <paramref name="ahead"/> months.
    /// Rows of a month that already landed in the DEFAULT partition are moved into the new partition in one transaction (a fresh table
    /// receives them, then it is attached; the hashed bytes are unchanged, so audit chains stay valid). Returns one line per month
    /// (<c>exists</c>, <c>created</c> or <c>created (n row(s) moved from the default partition)</c>). Without <c>keel.audit_log</c>
    /// (audit tables not migrated yet) returns an empty list.
    /// </summary>
    public static async Task<List<string>> EnsureAsync(NpgsqlConnection connection, DateTimeOffset now, int ahead, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ahead);
        var lines = new List<string>();
        if (!await ExistsAsync(connection, Parent, cancellationToken)) return lines;
        var month = new DateOnly(now.UtcDateTime.Year, now.UtcDateTime.Month, 1);
        for (var i = 0; i <= ahead; i++, month = month.AddMonths(1))
        {
            var name = NameOf(month);
            if (await ExistsAsync(connection, "keel." + name, cancellationToken)) { lines.Add($"{name}: exists"); continue; }
            var moved = await CreateAsync(connection, name, month, cancellationToken);
            lines.Add(moved == 0 ? $"{name}: created" : $"{name}: created ({moved} row(s) moved from the default partition)");
        }
        return lines;
    }

    private static async Task<long> CreateAsync(NpgsqlConnection connection, string name, DateOnly month, CancellationToken cancellationToken)
    {
        var from = month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " 00:00:00+00";
        var to = month.AddMonths(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " 00:00:00+00";
        var table = $"keel.\"{name}\"";
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Serializes concurrent maintainers (two hosts, or a host and the CLI) and blocks audit inserts for the duration of the move.
        await Exec($"LOCK TABLE {Parent} IN SHARE ROW EXCLUSIVE MODE");
        if (await ExistsAsync(connection, "keel." + name, cancellationToken, transaction)) { await transaction.CommitAsync(cancellationToken); return 0; }
        long moved = 0;
        if (await ExistsAsync(connection, Default, cancellationToken, transaction))
        {
            // The partitions have no RLS of their own (the parent's FORCE RLS applies only through the parent), so the owner sees every
            // tenant's rows in the default partition and may insert into the new table directly.
            await Exec($"CREATE TABLE {table} (LIKE {Parent} INCLUDING DEFAULTS INCLUDING CONSTRAINTS)");
            await using (var move = new NpgsqlCommand(
                $"WITH m AS (DELETE FROM {Default} WHERE \"at\" >= $1 AND \"at\" < $2 RETURNING *) INSERT INTO {table} SELECT * FROM m",
                connection, transaction))
            {
                move.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = month.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), NpgsqlDbType = NpgsqlDbType.TimestampTz });
                move.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = month.AddMonths(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), NpgsqlDbType = NpgsqlDbType.TimestampTz });
                moved = await move.ExecuteNonQueryAsync(cancellationToken);
            }
            await Exec($"ALTER TABLE {Parent} ATTACH PARTITION {table} FOR VALUES FROM ('{from}') TO ('{to}')");
        }
        else
        {
            await Exec($"CREATE TABLE {table} PARTITION OF {Parent} FOR VALUES FROM ('{from}') TO ('{to}')");
        }
        await transaction.CommitAsync(cancellationToken);
        return moved;

        async Task Exec(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string qualifiedName, CancellationToken cancellationToken,
        NpgsqlTransaction? transaction = null)
    {
        await using var exists = new NpgsqlCommand("SELECT to_regclass($1) IS NOT NULL", connection, transaction);
        exists.Parameters.Add(new NpgsqlParameter<string> { TypedValue = qualifiedName, NpgsqlDbType = NpgsqlDbType.Text });
        return await exists.ExecuteScalarAsync(cancellationToken) is true;
    }
}
