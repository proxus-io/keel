using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>A claimed outbox row.</summary>
public sealed record OutboxMessage(Guid TenantId, Guid Id, string Consumer, string Topic, string Payload, Guid? UserId, string? TraceParent,
    DateTimeOffset CreatedAt, int Attempts);

/// <summary>An outbox row as listed by <c>keel outbox list</c>.</summary>
public sealed record OutboxEntry(Guid TenantId, Guid Id, string Consumer, string Topic, int Attempts, bool Dead, DateTimeOffset CreatedAt,
    DateTimeOffset AvailableAt, string? LastError);

/// <summary>
/// Outbox operations on the dispatcher data source (role <c>keel_dispatcher</c>: its own policy sees every tenant's outbox rows, and it
/// can touch no other table). Claims lease rows (<c>FOR UPDATE SKIP LOCKED</c>, short transaction), so several nodes never deliver the
/// same row concurrently; completion and failure are fenced by the claimed attempt count.
/// </summary>
public sealed class PgOutboxStore(NpgsqlDataSource dataSource)
{
    public NpgsqlDataSource DataSource { get; } = dataSource;

    public async Task<List<OutboxMessage>> ClaimAsync(IReadOnlyList<string> consumers, int batchSize, TimeSpan lease, CancellationToken cancellationToken)
    {
        if (consumers.Count == 0) return [];
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        var names = string.Join(", ", consumers.Select((_, i) => "$" + (i + 3)));
        await using var command = new NpgsqlCommand(
            "WITH c AS (SELECT tenant_id, id FROM keel.outbox WHERE NOT dead AND available_at <= now() AND consumer IN (" + names + ") " +
            "ORDER BY available_at, id LIMIT $1 FOR UPDATE SKIP LOCKED) " +
            "UPDATE keel.outbox o SET available_at = now() + make_interval(secs => $2), attempts = o.attempts + 1 FROM c " +
            "WHERE o.tenant_id = c.tenant_id AND o.id = c.id " +
            "RETURNING o.tenant_id, o.id, o.consumer, o.topic, o.payload, o.user_id, o.trace_parent, o.created_at, o.attempts", connection);
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = batchSize, NpgsqlDbType = NpgsqlDbType.Integer });
        command.Parameters.Add(new NpgsqlParameter<double> { TypedValue = lease.TotalSeconds, NpgsqlDbType = NpgsqlDbType.Double });
        foreach (var c in consumers) command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = c, NpgsqlDbType = NpgsqlDbType.Text });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<OutboxMessage>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new OutboxMessage(reader.GetFieldValue<Guid>(0), reader.GetFieldValue<Guid>(1), reader.GetFieldValue<string>(2),
                reader.GetFieldValue<string>(3), reader.GetFieldValue<string>(4), reader.IsDBNull(5) ? null : reader.GetFieldValue<Guid>(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<string>(6), reader.GetFieldValue<DateTimeOffset>(7), reader.GetFieldValue<int>(8)));
        return result;
    }

    /// <summary>Deletes a delivered row; false when another claimer re-claimed it in the meantime (attempts fence).</summary>
    public async Task<bool> CompleteAsync(OutboxMessage m, CancellationToken cancellationToken)
    {
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var command = Fenced(connection, "DELETE FROM keel.outbox WHERE tenant_id = $1 AND id = $2 AND attempts = $3", m);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <summary>Records a failure: retry after <paramref name="retryAfter"/>, or dead-letter once <paramref name="maxAttempts"/> is reached.
    /// Returns true when the row is now dead.</summary>
    public async Task<bool> FailAsync(OutboxMessage m, string error, TimeSpan retryAfter, int maxAttempts, CancellationToken cancellationToken)
    {
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var command = Fenced(connection,
            "UPDATE keel.outbox SET available_at = now() + make_interval(secs => $4), last_error = left($5, 2000), dead = attempts >= $6 " +
            "WHERE tenant_id = $1 AND id = $2 AND attempts = $3 RETURNING dead", m);
        command.Parameters.Add(new NpgsqlParameter<double> { TypedValue = retryAfter.TotalSeconds, NpgsqlDbType = NpgsqlDbType.Double });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = error, NpgsqlDbType = NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = maxAttempts, NpgsqlDbType = NpgsqlDbType.Integer });
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    public async Task<List<OutboxEntry>> ListAsync(bool deadOnly, int take, CancellationToken cancellationToken)
    {
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT tenant_id, id, consumer, topic, attempts, dead, created_at, available_at, last_error FROM keel.outbox" +
            (deadOnly ? " WHERE dead" : "") + " ORDER BY created_at, id LIMIT $1", connection);
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Clamp(take, 1, 10_000), NpgsqlDbType = NpgsqlDbType.Integer });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<OutboxEntry>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new OutboxEntry(reader.GetFieldValue<Guid>(0), reader.GetFieldValue<Guid>(1), reader.GetFieldValue<string>(2),
                reader.GetFieldValue<string>(3), reader.GetFieldValue<int>(4), reader.GetFieldValue<bool>(5), reader.GetFieldValue<DateTimeOffset>(6),
                reader.GetFieldValue<DateTimeOffset>(7), reader.IsDBNull(8) ? null : reader.GetFieldValue<string>(8)));
        return result;
    }

    /// <summary>Makes dead rows deliverable again (<c>dead = false, attempts = 0</c>): one row by id, or every dead row of a consumer.</summary>
    public async Task<int> RetryAsync(Guid? id, string? consumer, CancellationToken cancellationToken)
    {
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("UPDATE keel.outbox SET dead = false, attempts = 0, available_at = now() WHERE dead AND " +
            (id is not null ? "id = $1" : "consumer = $1"), connection);
        command.Parameters.Add(id is { } g ? new NpgsqlParameter<Guid> { TypedValue = g, NpgsqlDbType = NpgsqlDbType.Uuid }
            : new NpgsqlParameter<string> { TypedValue = consumer ?? "", NpgsqlDbType = NpgsqlDbType.Text });
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Removes every row of a consumer (e.g. a handler removed in a later deploy: its rows are never claimed).</summary>
    public async Task<int> PurgeAsync(string consumer, CancellationToken cancellationToken)
    {
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("DELETE FROM keel.outbox WHERE consumer = $1", connection);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = consumer, NpgsqlDbType = NpgsqlDbType.Text });
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static NpgsqlCommand Fenced(NpgsqlConnection connection, string sql, OutboxMessage m)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = m.TenantId, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = m.Id, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = m.Attempts, NpgsqlDbType = NpgsqlDbType.Integer });
        return command;
    }

    /// <summary>Backoff after <paramref name="attempts"/> failures: min(2^attempts s, 1 h) ± 20 % jitter.</summary>
    public static TimeSpan Backoff(int attempts, double jitter01)
    {
        var seconds = Math.Min(Math.Pow(2, Math.Clamp(attempts, 0, 30)), 3600);
        return TimeSpan.FromSeconds(seconds * (0.8 + 0.4 * Math.Clamp(jitter01, 0, 1)));
    }
}
