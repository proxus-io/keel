using Keel.Runtime.Query;
using Keel.Runtime.Sql;

namespace Keel.Data.Postgres;

/// <summary>A forward-only reader over a statement's rows (exports): dispose it to end the statement and release the connection.</summary>
public sealed class RowReader : IAsyncDisposable
{
    private readonly IAsyncDisposable _scope;
    private readonly Func<CancellationToken, ValueTask<bool>> _read;
    private readonly Npgsql.NpgsqlDataReader _reader;

    internal RowReader(IAsyncDisposable scope, Npgsql.NpgsqlDataReader reader, Func<CancellationToken, ValueTask<bool>> read, IReadOnlyList<SqlColumn> columns)
    {
        _scope = scope;
        _reader = reader;
        _read = read;
        Columns = columns;
    }

    public IReadOnlyList<SqlColumn> Columns { get; }

    /// <summary>Reads the next row into <paramref name="row"/> (one value per column); false at the end.</summary>
    public async ValueTask<bool> ReadAsync(TypedValue[] row, CancellationToken cancellationToken)
    {
        if (!await _read(cancellationToken)) return false;
        PgValues.ReadRow(_reader, Columns, row);
        return true;
    }

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}

public sealed partial class PostgresExecutor
{
    /// <summary>
    /// Opens a streamed read of <paramref name="spec"/> with its own transaction-local <paramref name="statementTimeout"/> (exports run
    /// longer than requests); the statement has executed when this returns, so errors surface before a response starts.
    /// </summary>
    public async Task<RowReader> OpenRowsAsync(SqlCommandSpec spec, CriteriaContext context, TimeSpan statementTimeout,
        CancellationToken cancellationToken = default)
    {
        var scope = await ReadAsync(spec, context, cancellationToken, statementTimeout);
        return new RowReader(scope, scope.Reader, scope.ReadAsync, spec.Columns);
    }
}
