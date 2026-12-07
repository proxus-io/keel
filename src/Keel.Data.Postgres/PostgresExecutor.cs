using System.Text.Json;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Npgsql;

namespace Keel.Data.Postgres;

/// <summary>Outcome of a streamed row query.</summary>
public readonly record struct RowsResult(int Count, string? Next);

/// <summary>
/// Executes statements compiled by a PostgreSQL <see cref="SqlCompiler"/> for one request context and streams the results
/// straight from <see cref="NpgsqlDataReader"/> into a <see cref="Utf8JsonWriter"/> (typed getters, no boxing).
/// Every execution is one <see cref="NpgsqlBatch"/> whose first statement sets the transaction-local tenant and user
/// (<see cref="KeelPostgresDataSource.TenantCommand"/>): reads run in the batch's implicit transaction (one round trip),
/// mutations in an explicit transaction. Every command must carry the context's tenant as parameter <c>p1</c>.
/// </summary>
public sealed partial class PostgresExecutor
{
    private const int FlushThreshold = 32 * 1024;

    public PostgresExecutor(KeelPostgresDataSource dataSource, SqlCompiler compiler)
    {
        if (compiler.Dialect is not PostgresDialect)
            throw new ArgumentException("The compiler must use the PostgreSQL dialect.", nameof(compiler));
        DataSource = dataSource;
        Compiler = compiler;
    }

    public KeelPostgresDataSource DataSource { get; }
    public SqlCompiler Compiler { get; }

    /// <summary>Audit trail and outbox written by every <see cref="KeelSession"/> commit (default: none).</summary>
    public CommitJournal Journal { get; init; } = CommitJournal.None;

    /// <summary>Time zone of <see cref="AutoNumberAttribute"/> date tokens and scopes (default: UTC).</summary>
    public Keel.Runtime.Numbering.AutoNumberOptions Numbering { get; init; } = Keel.Runtime.Numbering.AutoNumberOptions.Default;

    /// <summary>The anchor of system sessions of a tenant (its <c>time.zone</c>, Monday weeks); must be fast and must not block on the
    /// database (a cache). Null = UTC.</summary>
    public Func<Guid, Keel.Runtime.Time.TimeAnchor>? SystemTime { get; init; }

    /// <summary>Called with the tenant after a commit wrote an entity with a <c>[TimeZone]</c> or <c>[WorkCalendar]</c> member (the
    /// business-time snapshot cache drops the tenant). Must not throw.</summary>
    public Action<Guid>? BusinessTimeChanged { get; set; }

    /// <summary>The anchor of a user's sessions opened without one (work on the user's behalf outside a request: the user's zone, else the
    /// last device zone, else the organization's); must not block on the database. Null = UTC.</summary>
    public Func<Guid, Guid, Keel.Runtime.Time.TimeAnchor>? UserTime { get; init; }

    /// <summary>Compiles and streams a list query (optionally of one owner's collection: <paramref name="scope"/>): rows (<see cref="WriteRowsAsync"/>) or groups (<see cref="WriteGroupsAsync"/>).</summary>
    public async Task QueryAsync(EntityDescriptor entity, QueryRequest request, EntityPermissions permissions, CriteriaContext context,
        Utf8JsonWriter writer, CancellationToken cancellationToken = default, CollectionScope? scope = null)
    {
        if (request.GroupBy is not null || request.Aggregates.Count > 0)
            await WriteGroupsAsync(Compiler.BuildGroups(entity, request, permissions, context, scope), context, writer, cancellationToken);
        else
        {
            var result = await WriteRowsAsync(Compiler.BuildRows(entity, request, permissions, context, scope), context, writer, cancellationToken);
            if (KeelInstrumentation.QueryRows.Enabled)
                KeelInstrumentation.QueryRows.Record(result.Count, new(KeelInstrumentation.EntityTag, entity.Id), new(KeelInstrumentation.DbSystemTag, Db));
        }
    }

    /// <summary>Streams <c>{"rows":[..],"next":..}</c>; reads at most <see cref="SqlCommandSpec.Limit"/> rows.</summary>
    public async Task<RowsResult> WriteRowsAsync(SqlCommandSpec spec, CriteriaContext context, Utf8JsonWriter writer,
        CancellationToken cancellationToken = default)
    {
        await using var scope = await ReadAsync(spec, context, cancellationToken);
        var page = new RowPageWriter(spec, writer);
        var row = new TypedValue[spec.Columns.Count];
        while (await scope.ReadAsync(cancellationToken))
        {
            PgValues.ReadRow(scope.Reader, spec.Columns, row);
            if (!page.Add(row)) break;
            if (writer.BytesPending > FlushThreshold) await writer.FlushAsync(cancellationToken);
        }
        var next = page.Complete();
        return new RowsResult(page.Count, next);
    }

    /// <summary>Streams <c>{"groups":[..],"truncated":bool}</c>.</summary>
    public async Task<bool> WriteGroupsAsync(SqlCommandSpec spec, CriteriaContext context, Utf8JsonWriter writer,
        CancellationToken cancellationToken = default)
    {
        await using var scope = await ReadAsync(spec, context, cancellationToken);
        var groups = new GroupResultWriter(spec, writer);
        var row = new TypedValue[spec.Columns.Count];
        while (await scope.ReadAsync(cancellationToken))
        {
            PgValues.ReadRow(scope.Reader, spec.Columns, row);
            if (!groups.Add(row)) break;
            if (writer.BytesPending > FlushThreshold) await writer.FlushAsync(cancellationToken);
        }
        return groups.Complete();
    }

    /// <summary>Writes the object of a get-by-id statement; throws <see cref="KeelNotFoundException"/> (missing or unreadable).</summary>
    public async Task WriteObjectAsync(SqlCommandSpec spec, CriteriaContext context, Utf8JsonWriter writer,
        CancellationToken cancellationToken = default)
    {
        await using var scope = await ReadAsync(spec, context, cancellationToken);
        if (!await scope.ReadAsync(cancellationToken)) throw new KeelNotFoundException();
        var row = new TypedValue[spec.Columns.Count];
        PgValues.ReadRow(scope.Reader, spec.Columns, row);
        RowPageWriter.WriteObject(writer, spec.Columns, row);
    }

    /// <summary>Streams a lookup as <c>{"items":[{key, display}],"next":null}</c>.</summary>
    public async Task<int> WriteLookupAsync(SqlCommandSpec spec, CriteriaContext context, Utf8JsonWriter writer,
        CancellationToken cancellationToken = default)
    {
        await using var scope = await ReadAsync(spec, context, cancellationToken);
        var items = new RowPageWriter(spec, writer, "items");
        var row = new TypedValue[spec.Columns.Count];
        while (await scope.ReadAsync(cancellationToken))
        {
            PgValues.ReadRow(scope.Reader, spec.Columns, row);
            items.Add(row);
        }
        items.Complete();
        return items.Count;
    }

    /// <summary>Reads all rows of a statement as typed values (server-side use; <see cref="SqlCommandSpec.Limit"/> bounds the result).</summary>
    public async Task<List<TypedValue[]>> ReadRowsAsync(SqlCommandSpec spec, CriteriaContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = await ReadAsync(spec, context, cancellationToken);
        var rows = new List<TypedValue[]>();
        while (await scope.ReadAsync(cancellationToken))
        {
            var row = new TypedValue[spec.Columns.Count];
            PgValues.ReadRow(scope.Reader, spec.Columns, row);
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Opens a connection and runs [tenant, statement] as one batch; the reader is positioned on the statement's result.</summary>
    private async Task<ReadScope> ReadAsync(SqlCommandSpec spec, CriteriaContext context, CancellationToken cancellationToken,
        TimeSpan? statementTimeout = null)
    {
        CheckTenant(spec, context);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var activity = KeelInstrumentation.StartStatement(Db, spec.Sql);
        NpgsqlConnection? connection = null;
        NpgsqlBatch? batch = null;
        try
        {
            connection = await DataSource.OpenConnectionAsync(cancellationToken);
            batch = new NpgsqlBatch(connection);
            batch.BatchCommands.Add(statementTimeout is { } timeout
                ? KeelPostgresDataSource.TenantCommand(context, timeout) : DataSource.ContextCommand(context));
            batch.BatchCommands.Add(PgValues.Command(spec));
            NpgsqlDataReader reader;
            try
            {
                reader = await batch.ExecuteReaderAsync(cancellationToken);
                await reader.NextResultAsync(cancellationToken);
            }
            catch (PostgresException ex) when (PgErrors.Map(ex) is { } mapped)
            {
                throw mapped;
            }
            return new ReadScope(connection, batch, reader, activity, spec.Sql, started);
        }
        catch (Exception ex)
        {
            KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, error: ex);
            if (batch is not null) await batch.DisposeAsync();
            if (connection is not null) await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Defense in depth: the compiled statement must be bound to the request's tenant (parameter p1).</summary>
    internal static void CheckTenant(SqlCommandSpec spec, CriteriaContext context)
    {
        if (spec.Parameters.Count == 0 || spec.Parameters[0] is not { DataType: DataType.Guid } p || p.Value.IsNull
            || p.Value.AsGuid != context.TenantId)
            throw new InvalidOperationException("The statement is not bound to the request tenant.");
    }

    /// <summary><c>db.system</c> of this executor's spans and metrics.</summary>
    internal const string Db = "postgresql";

    /// <summary>The open reader of one statement; disposing it ends the statement's span (with the rows read).</summary>
    private sealed class ReadScope(NpgsqlConnection connection, NpgsqlBatch batch, NpgsqlDataReader reader,
        System.Diagnostics.Activity? activity, string sql, long started) : IAsyncDisposable
    {
        public NpgsqlDataReader Reader { get; } = reader;
        private int _rows;

        /// <summary>Advances the reader, counting rows for the span.</summary>
        public async ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
        {
            if (!await Reader.ReadAsync(cancellationToken)) return false;
            _rows++;
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            KeelInstrumentation.EndStatement(activity, Db, sql, started, _rows);
            await Reader.DisposeAsync();
            await batch.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
