using Keel.Runtime.Query;
using Npgsql;

namespace Keel.Data.Postgres;

/// <summary>
/// The application's PostgreSQL data source, built with <see cref="NpgsqlSlimDataSourceBuilder"/> (AOT/trim-safe: only the
/// type mappings Keel needs, plus TLS and System.Text.Json types). Connect as the application role <c>keel_app</c>
/// (NOSUPERUSER, NOBYPASSRLS, not the table owner) so row-level security is always enforced. Every connection runs with session
/// <c>TimeZone=UTC</c> (startup parameter), so <c>now()</c>, <c>CURRENT_DATE</c> and timestamptz text never depend on the server's or
/// role's configured zone; local days are always cut by Keel in an explicit zone.
/// </summary>
public sealed class KeelPostgresDataSource : IAsyncDisposable, IDisposable
{
    /// <param name="connectionString">The application role's connection string.</param>
    /// <param name="configure">Extra data source configuration.</param>
    /// <param name="statementTimeout">
    /// Server-side limit of every statement of a Keel transaction (<c>SET LOCAL statement_timeout</c>, see <see cref="TenantCommand"/>);
    /// <see cref="TimeSpan.Zero"/> (default) = the server's setting. When set, the client-side command timeout is raised to at least the
    /// statement timeout + 5 s so the server cancels first (a clean <c>57014 query_canceled</c> instead of a broken connection).
    /// </param>
    public KeelPostgresDataSource(string connectionString, Action<NpgsqlSlimDataSourceBuilder>? configure = null, TimeSpan statementTimeout = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentOutOfRangeException.ThrowIfLessThan(statementTimeout, TimeSpan.Zero);
        var builder = new NpgsqlSlimDataSourceBuilder(connectionString);
        builder.ConnectionStringBuilder.Timezone = "UTC";
        StatementTimeout = statementTimeout;
        if (statementTimeout > TimeSpan.Zero)
        {
            var client = (int)Math.Ceiling(statementTimeout.TotalSeconds) + 5;
            if (builder.ConnectionStringBuilder.CommandTimeout is > 0 and var current && current < client)
                builder.ConnectionStringBuilder.CommandTimeout = client;
        }
        builder.EnableTransportSecurity();
        builder.EnableJsonTypes();
        configure?.Invoke(builder);
        DataSource = builder.Build();
    }

    public NpgsqlDataSource DataSource { get; }

    /// <summary>Per-transaction statement timeout (<see cref="TimeSpan.Zero"/> = the server's setting).</summary>
    public TimeSpan StatementTimeout { get; }

    public ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default) =>
        DataSource.OpenConnectionAsync(cancellationToken);

    /// <summary>
    /// The first statement of every Keel transaction: transaction-local <c>app.tenant_id</c> / <c>app.user_id</c>
    /// (<c>set_config(.., true)</c>, PgBouncer transaction-pooling safe). RLS policies read <c>app.tenant_id</c>. A positive
    /// <paramref name="statementTimeout"/> also sets the transaction-local <c>statement_timeout</c> (= <c>SET LOCAL</c>), which applies to
    /// every following statement of the transaction / batch.
    /// </summary>
    public static NpgsqlBatchCommand TenantCommand(CriteriaContext context, TimeSpan statementTimeout = default)
    {
        var timeout = statementTimeout > TimeSpan.Zero;
        var command = new NpgsqlBatchCommand(timeout
            ? "SELECT set_config('app.tenant_id', $1, true), set_config('app.user_id', $2, true), set_config('statement_timeout', $3, true)"
            : "SELECT set_config('app.tenant_id', $1, true), set_config('app.user_id', $2, true)");
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = context.TenantId.ToString("D") });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = context.UserId.ToString("D") });
        if (timeout)
        {
            var ms = (long)Math.Ceiling(statementTimeout.TotalMilliseconds);
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = ms.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }
        return command;
    }

    /// <summary><see cref="TenantCommand(CriteriaContext, TimeSpan)"/> with this data source's <see cref="StatementTimeout"/>.</summary>
    public NpgsqlBatchCommand ContextCommand(CriteriaContext context) => TenantCommand(context, StatementTimeout);

    public void Dispose() => DataSource.Dispose();
    public ValueTask DisposeAsync() => DataSource.DisposeAsync();
}
