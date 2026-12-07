using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Keel.Security;
using Npgsql;

namespace Keel.Data.Postgres;

/// <summary>
/// Typed repository for server-side code (no member/object security: callers are trusted code), always scoped to the
/// context's tenant: explicit <c>tenant_id</c> predicates plus RLS through the transaction-local <c>app.tenant_id</c>.
/// Materializes through the generated <see cref="IKeelEntity{TSelf}.Read"/>/<see cref="Keel.Data.IKeelEntityObject.Write"/> — no reflection.
/// Writes here are NOT audited and write no outbox events (a trusted raw path); use a <see cref="KeelSession"/> for audited changes.
/// </summary>
public sealed class KeelRepository<T> where T : class, IKeelEntity<T>
{
    private readonly string _table;
    private readonly string _columns;
    private readonly MemberDescriptor _key;

    public KeelRepository(KeelPostgresDataSource dataSource, SqlCompiler compiler)
    {
        if (compiler.Dialect is not PostgresDialect)
            throw new ArgumentException("The compiler must use the PostgreSQL dialect.", nameof(compiler));
        _key = Entity.Key ?? throw new NotSupportedException($"'{Entity.Id}' has no key (telemetry is not stored in PostgreSQL).");
        DataSource = dataSource;
        Compiler = compiler;
        ISqlDialect d = PostgresDialect.Instance;
        _table = d.Table(Entity);
        _columns = string.Join(", ", Entity.Members.Select(m => d.Quote(m.Column)));
    }

    public static EntityDescriptor Entity => T.Descriptor;
    public KeelPostgresDataSource DataSource { get; }
    public SqlCompiler Compiler { get; }

    public async Task<T?> GetAsync(CriteriaContext context, Guid id, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {_columns} FROM {_table} WHERE \"tenant_id\" = $1 AND {Q(_key.Column)} = $2";
        var list = await ReadAsync(context, sql, [Uuid(context.TenantId), Uuid(id)], cancellationToken);
        return list.Count == 0 ? null : list[0];
    }

    /// <summary>Inserts every member; a <see cref="Guid.Empty"/> key is left to the database default (<c>uuidv7()</c>).
    /// Returns the stored object.</summary>
    public async Task<T> InsertAsync(CriteriaContext context, T entity, CancellationToken cancellationToken = default)
    {
        var sink = new PostgresValueSink(Entity);
        entity.Write(sink);
        var names = new List<string> { "\"tenant_id\"" };
        var values = new List<string> { "$1" };
        var parameters = new List<NpgsqlParameter> { Uuid(context.TenantId) };
        foreach (var m in Entity.Members)
        {
            var p = sink.Parameters[m.Index] ?? throw new InvalidOperationException($"Member '{m.Id}' was not written.");
            if (m.IsKey && p is NpgsqlParameter<Guid> { TypedValue: var k } && k == Guid.Empty) continue;
            names.Add(Q(m.Column));
            parameters.Add(p);
            values.Add("$" + parameters.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        var sql = $"INSERT INTO {_table} ({string.Join(", ", names)}) VALUES ({string.Join(", ", values)}) RETURNING {_columns}";
        return (await ReadAsync(context, sql, parameters, cancellationToken))[0];
    }

    /// <summary>Updates every non-key member of the object with the entity's key. Returns the stored object, or null when not found.</summary>
    public async Task<T?> UpdateAsync(CriteriaContext context, T entity, CancellationToken cancellationToken = default)
    {
        var sink = new PostgresValueSink(Entity);
        entity.Write(sink);
        var keyParameter = sink.Parameters[_key.Index]!;
        var parameters = new List<NpgsqlParameter> { Uuid(context.TenantId), keyParameter };
        var set = new StringBuilder();
        foreach (var m in Entity.Members)
        {
            if (m.IsKey) continue;
            parameters.Add(sink.Parameters[m.Index] ?? throw new InvalidOperationException($"Member '{m.Id}' was not written."));
            if (set.Length > 0) set.Append(", ");
            set.Append(Q(m.Column)).Append(" = $").Append(parameters.Count);
        }
        var sql = $"UPDATE {_table} SET {set} WHERE \"tenant_id\" = $1 AND {Q(_key.Column)} = $2 RETURNING {_columns}";
        var list = await ReadAsync(context, sql, parameters, cancellationToken);
        return list.Count == 0 ? null : list[0];
    }

    public async Task<bool> DeleteAsync(CriteriaContext context, Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(DataSource.ContextCommand(context));
        var delete = new NpgsqlBatchCommand($"DELETE FROM {_table} WHERE \"tenant_id\" = $1 AND {Q(_key.Column)} = $2");
        delete.Parameters.Add(Uuid(context.TenantId));
        delete.Parameters.Add(Uuid(id));
        batch.BatchCommands.Add(delete);
        await batch.ExecuteNonQueryAsync(cancellationToken);
        return delete.RecordsAffected > 0;
    }

    /// <summary>Criteria query compiled by <see cref="SqlCompiler"/> in system mode (tenant predicate still applies).
    /// Fields must exist and be filterable/sortable; <paramref name="take"/> is clamped to [1, 1000].</summary>
    public async Task<IReadOnlyList<T>> QueryAsync(CriteriaContext context, CriteriaNode? filter = null,
        IReadOnlyList<SortSpec>? sort = null, int take = 100, CancellationToken cancellationToken = default)
    {
        var request = new QueryRequest
        {
            Filter = filter,
            Sort = sort ?? [],
            Select = [.. Entity.Members.Select(m => m.Name)],
            Take = take,
        };
        var spec = Compiler.BuildRows(Entity, request, SystemFor(Compiler.Registry).For(Entity), context);
        var ordinals = new int[Entity.Members.Count];
        for (var i = 0; i < spec.Columns.Count; i++)
            if (spec.Columns[i] is { Kind: SqlColumnKind.Member, IsInternal: false, Member: { } m }) ordinals[m.Index] = i;
        var parameters = spec.Parameters.Select(p => PgValues.Parameter(p.Value)).ToList();
        var rows = await ReadAsync(context, spec.Sql, parameters, cancellationToken, ordinals);
        return rows.Count > spec.Page!.Take ? rows[..spec.Page.Take] : rows;
    }

    private async Task<List<T>> ReadAsync(CriteriaContext context, string sql, List<NpgsqlParameter> parameters,
        CancellationToken cancellationToken, int[]? ordinals = null)
    {
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(DataSource.ContextCommand(context));
        var command = new NpgsqlBatchCommand(sql);
        foreach (var p in parameters) command.Parameters.Add(p);
        batch.BatchCommands.Add(command);
        var result = new List<T>();
        try
        {
            await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
            await reader.NextResultAsync(cancellationToken);
            var source = new DataReaderValueSource(reader, ordinals ?? Identity);
            while (await reader.ReadAsync(cancellationToken)) result.Add(T.Read(source));
        }
        catch (PostgresException ex) when (PgErrors.Map(ex) is { } mapped)
        {
            throw mapped;
        }
        return result;
    }

    private static readonly int[] Identity = [.. Enumerable.Range(0, Entity.Members.Count)];

    private static string Q(string identifier) => PostgresDialect.Instance.Quote(identifier);

    private static NpgsqlParameter<Guid> Uuid(Guid value) => new() { TypedValue = value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid };

    private static EffectivePermissions SystemFor(ModelRegistry registry) => SystemPermissions.For(registry);
}
