using System.Diagnostics;
using Keel.Data.Postgres;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>The per-transaction statement timeout (<c>SET LOCAL statement_timeout</c> in the context command) and its error mapping.</summary>
public sealed class StatementTimeoutTests(PostgresFixture pg)
{
    [Fact]
    public async Task ContextCommand_SetsTransactionLocalStatementTimeout_AndCancelsASlowStatement()
    {
        await using var source = new KeelPostgresDataSource(pg.AppConnectionString(), statementTimeout: TimeSpan.FromMilliseconds(300));
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await source.OpenConnectionAsync(ct);

        await using (var batch = new NpgsqlBatch(connection))
        {
            batch.BatchCommands.Add(source.ContextCommand(NewContext()));
            batch.BatchCommands.Add(new NpgsqlBatchCommand("SELECT current_setting('statement_timeout')"));
            await using var reader = await batch.ExecuteReaderAsync(ct);
            await reader.NextResultAsync(ct);
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal("300ms", reader.GetString(0));
        }

        var watch = Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var batch = new NpgsqlBatch(connection);
            batch.BatchCommands.Add(source.ContextCommand(NewContext()));
            batch.BatchCommands.Add(new NpgsqlBatchCommand("SELECT pg_sleep(5)"));
            await batch.ExecuteNonQueryAsync(ct);
        });
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"took {watch.Elapsed}");
        Assert.Equal(PostgresErrorCodes.QueryCanceled, error.SqlState);
        Assert.True(PgErrors.IsTimeout(error));
        var mapped = Assert.IsType<KeelTimeoutException>(PgErrors.Map(error));
        Assert.Equal(503, mapped.StatusCode);
        Assert.Equal(KeelTimeoutException.DefaultMessage, mapped.Message);

        // Transaction-local: the pooled connection is back to the server default afterwards.
        await using var check = new NpgsqlCommand("SELECT current_setting('statement_timeout')", connection);
        Assert.Equal("0", (string?)await check.ExecuteScalarAsync(ct));
    }

    [Fact]
    public void ClientCommandTimeout_IsRaisedAboveTheStatementTimeout()
    {
        using var source = new KeelPostgresDataSource(pg.AppConnectionString() + ";Command Timeout=10", statementTimeout: TimeSpan.FromSeconds(30));
        Assert.Equal(35, new NpgsqlConnectionStringBuilder(source.DataSource.ConnectionString).CommandTimeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => new KeelPostgresDataSource(pg.AppConnectionString(), statementTimeout: TimeSpan.FromSeconds(-1)));
    }
}
