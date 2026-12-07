using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;
using static Keel.Data.Postgres.Schedules.PgScheduleStore;

namespace Keel.Data.Postgres.Schedules;

/// <summary>A file attached to a notification (a pending <c>keel.file</c> of the recipient, downloadable until it expires).</summary>
public sealed record NotificationFile(Guid Id, string FileName, long Size, string ContentType, DateTimeOffset ExpiresAt);

/// <summary>One notification center entry.</summary>
public sealed record NotificationEntry(Guid Id, Guid UserId, string Kind, string Title, string Body, Guid? ScheduleId, NotificationFile? File,
    string? LinkEntity, Guid? LinkId, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);

/// <summary>
/// Data access for <c>keel.notification</c>: the caller's own entries (owner policy), newest first. Inserts for other users happen in the
/// runner's system session with the owner-scope flag (<see cref="InsertCommands"/>). Entries older than the retention are removed when
/// their owner lists them.
/// </summary>
public sealed class PgNotificationStore(KeelPostgresDataSource dataSource)
{
    public const int MaxTake = 100;
    private const string Columns = "id, user_id, kind, title, body, schedule_id, file_id, file_name, file_size, file_type, file_expires_at, " +
        "link_entity, link_id, created_at, read_at";

    /// <summary>The caller's entries (keyset by <c>(created_at, id)</c> descending) and the unread count; old entries are purged first.</summary>
    public async Task<(List<NotificationEntry> Items, long Unread)> ListAsync(CriteriaContext ctx, int take, (DateTimeOffset, Guid)? before,
        bool unreadOnly, TimeSpan retention, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command("DELETE FROM keel.notification WHERE tenant_id = $1 AND user_id = $2 AND created_at < now() - make_interval(secs => $3)",
            ctx.TenantId, Uuid(ctx.UserId), new NpgsqlParameter<double> { TypedValue = retention.TotalSeconds, NpgsqlDbType = NpgsqlDbType.Double }));
        var list = Command($"SELECT {Columns} FROM keel.notification WHERE tenant_id = $1 AND user_id = $2 " +
            (unreadOnly ? "AND read_at IS NULL " : "") + (before is null ? "" : "AND (created_at, id) < ($4, $5) ") +
            "ORDER BY created_at DESC, id DESC LIMIT $3", ctx.TenantId, Uuid(ctx.UserId),
            new NpgsqlParameter<int> { TypedValue = Math.Clamp(take, 1, MaxTake + 1), NpgsqlDbType = NpgsqlDbType.Integer });
        if (before is { } b)
        {
            list.Parameters.Add(Time(b.Item1));
            list.Parameters.Add(Uuid(b.Item2));
        }
        batch.BatchCommands.Add(list);
        batch.BatchCommands.Add(Command("SELECT count(*) FROM keel.notification WHERE tenant_id = $1 AND user_id = $2 AND read_at IS NULL",
            ctx.TenantId, Uuid(ctx.UserId)));
        var items = new List<NotificationEntry>();
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct)) items.Add(Read(reader));
        await reader.NextResultAsync(ct);
        var unread = await reader.ReadAsync(ct) ? reader.GetInt64(0) : 0;
        return (items, unread);
    }

    /// <summary>Marks the caller's entries read (<paramref name="ids"/> null = all). Returns the number changed.</summary>
    public async Task<int> MarkReadAsync(CriteriaContext ctx, IReadOnlyCollection<Guid>? ids, CancellationToken ct = default)
    {
        if (ids is { Count: 0 }) return 0;
        var filter = ids is null ? "" : " AND id = ANY(string_to_array($3, ',')::uuid[])";
        return await ExecuteAsync(ctx, Command("UPDATE keel.notification SET read_at = now() WHERE tenant_id = $1 AND user_id = $2 AND read_at IS NULL" + filter,
            ctx.TenantId, ids is null ? [Uuid(ctx.UserId)] : [Uuid(ctx.UserId), Text(string.Join(',', ids))]), ct);
    }

    /// <summary>Deletes one of the caller's entries; false when there is none.</summary>
    public async Task<bool> DeleteAsync(CriteriaContext ctx, Guid id, CancellationToken ct = default) =>
        await ExecuteAsync(ctx, Command("DELETE FROM keel.notification WHERE tenant_id = $1 AND user_id = $2 AND id = $3", ctx.TenantId,
            Uuid(ctx.UserId), Uuid(id)), ct) > 0;

    /// <summary>The insert of an entry for <see cref="NotificationEntry.UserId"/> (run after the owner-scope command in a system session).</summary>
    public static NpgsqlBatchCommand Insert(Guid tenant, NotificationEntry n)
    {
        ArgumentNullException.ThrowIfNull(n);
        return Command($"INSERT INTO keel.notification (tenant_id, id, user_id, kind, title, body, schedule_id, file_id, file_name, file_size, file_type, " +
            "file_expires_at, link_entity, link_id) VALUES ($1, $2, $3, $4, left($5, 300), left($6, 20000), $7, $8, $9, $10, $11, $12, $13, $14) RETURNING id",
            tenant, Uuid(n.Id), Uuid(n.UserId), Text(n.Kind), Text(n.Title), Text(n.Body), NullableUuid(n.ScheduleId), NullableUuid(n.File?.Id),
            NullableText(n.File?.FileName), n.File is null ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bigint }
                : new NpgsqlParameter<long> { TypedValue = n.File.Size, NpgsqlDbType = NpgsqlDbType.Bigint },
            NullableText(n.File?.ContentType), Time(n.File?.ExpiresAt), NullableText(n.LinkEntity), NullableUuid(n.LinkId));
    }

    /// <summary>
    /// Writes the deliveries of a run in <paramref name="session"/>'s transaction (a system session of the tenant): the owner-scope flag, then
    /// the notification inserts and outbox rows (<see cref="Insert"/>, <see cref="OutboxCommand"/>). The caller audits and commits.
    /// </summary>
    public static async Task WriteAsync(KeelSession session, IReadOnlyList<NpgsqlBatchCommand> commands, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(commands);
        await session.RunFrameworkAsync(OwnerScopeCommand(), static _ => 0, ct);
        foreach (var command in commands) await session.RunFrameworkAsync(command, static _ => 0, ct);
    }

    /// <summary>The owner-scope flag of the session that inserts entries for several users.</summary>
    public static NpgsqlBatchCommand OwnerScopeCommand() => new("SELECT set_config('app.owner_scope', 'all', true)");

    /// <summary>A delayed or immediate outbox row of <paramref name="consumer"/> (the transaction's commit makes it deliverable).</summary>
    public static NpgsqlBatchCommand OutboxCommand(Guid tenant, Guid? user, string consumer, string topic, string payload) =>
        Command("INSERT INTO keel.outbox (tenant_id, consumer, topic, payload, user_id) VALUES ($1, $2, $3, $4, $5) RETURNING id", tenant,
            Text(consumer), Text(topic), Text(payload), NullableUuid(user));

    private async Task<int> ExecuteAsync(CriteriaContext ctx, NpgsqlBatchCommand command, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(command);
        await batch.ExecuteNonQueryAsync(ct);
        return command.RecordsAffected;
    }

    private static NotificationEntry Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5),
        r.IsDBNull(6) ? null : new NotificationFile(r.GetGuid(6), r.IsDBNull(7) ? "" : r.GetString(7), r.IsDBNull(8) ? 0 : r.GetInt64(8),
            r.IsDBNull(9) ? "application/octet-stream" : r.GetString(9), r.IsDBNull(10) ? DateTimeOffset.MinValue : r.GetFieldValue<DateTimeOffset>(10)),
        r.IsDBNull(11) ? null : r.GetString(11), r.IsDBNull(12) ? null : r.GetGuid(12), r.GetFieldValue<DateTimeOffset>(13),
        r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14));

    private static NpgsqlParameter NullableUuid(Guid? value) =>
        value is { } v ? Uuid(v) : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid };
}
