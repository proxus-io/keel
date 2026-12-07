using Keel.Criteria;
using Keel.Runtime;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Npgsql;

namespace Keel.Data.Postgres;

/// <summary>Statement execution on a caller-owned connection and transaction (used by <see cref="KeelSession"/>).</summary>
public sealed partial class PostgresExecutor
{
    /// <summary>Reads every row of <paramref name="spec"/> in the transaction.</summary>
    internal static async Task<List<TypedValue[]>> ReadAllAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        SqlCommandSpec spec, CancellationToken cancellationToken)
    {
        await using var command = Command(connection, transaction, spec);
        var rows = new List<TypedValue[]>();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var activity = KeelInstrumentation.StartStatement(Db, spec.Sql);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new TypedValue[spec.Columns.Count];
                PgValues.ReadRow(reader, spec.Columns, row);
                rows.Add(row);
            }
        }
        catch (PostgresException ex) when (PgErrors.Map(ex) is { } mapped)
        {
            KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, error: mapped);
            throw mapped;
        }
        catch (Exception ex)
        {
            KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, error: ex);
            throw;
        }
        KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, rows.Count);
        return rows;
    }

    /// <summary>Runs a statement without result rows; returns the affected row count.</summary>
    internal static async Task<int> ExecuteNonQueryAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SqlCommandSpec spec,
        CancellationToken cancellationToken)
    {
        await using var command = Command(connection, transaction, spec);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var activity = KeelInstrumentation.StartStatement(Db, spec.Sql);
        try
        {
            var affected = await command.ExecuteNonQueryAsync(cancellationToken);
            KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, affected);
            return affected;
        }
        catch (PostgresException ex) when (PgErrors.Map(ex) is { } mapped)
        {
            KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, error: mapped);
            throw mapped;
        }
        catch (Exception ex)
        {
            KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, error: ex);
            throw;
        }
    }

    /// <summary>
    /// The mutation pipeline of <see cref="MutateAsync"/> inside a caller-owned transaction (no commit / rollback here): reference
    /// check, statement, then the object scope re-check on the RETURNING row. Null: no row (UPDATE outside the guard ⇒ 404).
    /// </summary>
    /// <remarks><paramref name="afterWrite"/> runs on the RETURNING row before the scope re-check (tree path maintenance): scope checks
    /// with tree criteria are evaluated in SQL on the stored row (<see cref="SqlCompiler.BuildSatisfies"/>), after the path is current.</remarks>
    internal async Task<TypedValue[]?> ExecuteMutationAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SqlCommandSpec spec,
        EntityPermissions permissions, CriteriaContext context, string scopeMessage, CancellationToken cancellationToken,
        Func<TypedValue[], ValueTask>? afterWrite = null)
    {
        CheckTenant(spec, context);
        if (spec.ReferenceCheck is { } check)
        {
            CheckTenant(check, context);
            var ok = await ReadAllAsync(connection, transaction, check, cancellationToken);
            if (ok.Count == 0 || ok[0][0].IsNull || !ok[0][0].AsBoolean) throw KeelQueryException.MissingReference();
        }
        var rows = await ReadAllAsync(connection, transaction, spec, cancellationToken);
        if (rows.Count == 0) return null;
        var row = rows[0];
        if (afterWrite is not null) await afterWrite(row);
        foreach (var predicate in spec.ScopeChecks)
        {
            var ok = TreeCriteria.Contains(predicate)
                ? await SatisfiesInSqlAsync(connection, transaction, spec, row, predicate, permissions, context, cancellationToken)
                : await SatisfiesAsync(connection, transaction, spec, row, predicate, permissions, context, cancellationToken);
            if (!ok) throw new KeelForbiddenException(scopeMessage);
        }
        return row;
    }

    /// <summary>A permission predicate with tree criteria, evaluated in SQL on the stored row (system mode, in the transaction).</summary>
    private async Task<bool> SatisfiesInSqlAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SqlCommandSpec spec,
        TypedValue[] row, CriteriaNode predicate, EntityPermissions permissions, CriteriaContext context, CancellationToken cancellationToken)
    {
        var entity = permissions.Entity;
        var key = -1;
        for (var i = 0; i < spec.Columns.Count; i++)
            if (spec.Columns[i] is { Kind: SqlColumnKind.Member, Member.IsKey: true } c && ReferenceEquals(c.Member, entity.Key)) key = i;
        if (key < 0) return false; // fail closed
        var check = Compiler.BuildSatisfies(entity, row[key].AsGuid, predicate, context);
        var result = await ReadAllAsync(connection, transaction, check, cancellationToken);
        return result.Count == 1 && !result[0][0].IsNull && result[0][0].AsBoolean;
    }

    /// <summary>A referenced object's member value as trusted code sees it (system read in the transaction; null when missing).</summary>
    internal Task<object?> ReadReferenceAsSystemAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ResolvedField field, Guid key,
        CriteriaContext context, CancellationToken cancellationToken) =>
        ReadReferenceAsync(connection, transaction, field, key, SystemPermissions.For(Compiler.Registry).For(field.Entity), context, cancellationToken);

    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, SqlCommandSpec spec)
    {
        var command = new NpgsqlCommand(spec.Sql, connection, transaction);
        foreach (var p in spec.Parameters) command.Parameters.Add(PgValues.Parameter(p.Value));
        return command;
    }
}
