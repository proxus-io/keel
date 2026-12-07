using System.Text.Json;
using Keel.Criteria;
using Keel.Runtime;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Npgsql;

namespace Keel.Data.Postgres;

public sealed partial class PostgresExecutor
{
    /// <summary>
    /// Runs an INSERT .. RETURNING in an explicit transaction, in one batch with the tenant setting and the
    /// <see cref="SqlCommandSpec.ReferenceCheck"/>. Order of outcomes: integrity errors (409 duplicate key, 400 missing reference via
    /// the foreign key), then a supplied reference the caller cannot read (the same 400), then the object scope: every
    /// <see cref="SqlCommandSpec.ScopeChecks"/> predicate is evaluated on the RETURNING row with <see cref="CriteriaEvaluator"/>
    /// (reference paths read in the same transaction as the system: true data) and a violation rolls back with 403.
    /// Writes the stored object (readable members only). Not audited and no outbox events (a raw path; the API uses KeelSession).
    /// </summary>
    public async Task WriteInsertAsync(SqlCommandSpec spec, EntityPermissions permissions, CriteriaContext context, Utf8JsonWriter writer,
        CancellationToken cancellationToken = default)
    {
        var row = await MutateAsync(spec, permissions, context, "The new object is outside your permitted scope.", cancellationToken)
            ?? throw new InvalidOperationException("INSERT .. RETURNING produced no row.");
        RowPageWriter.WriteObject(writer, spec.Columns, row);
    }

    /// <summary>
    /// Runs an UPDATE .. RETURNING in an explicit transaction (with the tenant setting and <see cref="SqlCommandSpec.ReferenceCheck"/>
    /// in the same batch), then re-evaluates the caller's write and read predicates (<see cref="SqlCommandSpec.ScopeChecks"/>) on the NEW row
    /// with <see cref="CriteriaEvaluator"/> (reference paths are read inside the same transaction as the system, like the trusted SQL
    /// join of permission predicates). Zero rows ⇒ 404; a supplied reference that is missing or unreadable ⇒ the same 400; leaving
    /// the write scope ⇒ rollback + 403. Only non-internal (readable) columns are written.
    /// </summary>
    public async Task WriteUpdateAsync(SqlCommandSpec spec, EntityPermissions permissions, CriteriaContext context, Utf8JsonWriter writer,
        CancellationToken cancellationToken = default)
    {
        var row = await MutateAsync(spec, permissions, context, "The change would move the object outside your write permissions.",
            cancellationToken) ?? throw new KeelNotFoundException();
        RowPageWriter.WriteObject(writer, spec.Columns, row);
    }

    /// <summary>Shared INSERT/UPDATE pipeline; returns the RETURNING row (null: no row, already rolled back).</summary>
    private async Task<TypedValue[]?> MutateAsync(SqlCommandSpec spec, EntityPermissions permissions, CriteriaContext context,
        string scopeMessage, CancellationToken cancellationToken)
    {
        CheckTenant(spec, context);
        if (spec.ReferenceCheck is { } check) CheckTenant(check, context);
        if (spec.Columns.Count == 0)
            throw new InvalidOperationException("Mutations must RETURN the stored row.");
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        TypedValue[]? row = null;
        var referencesOk = true;
        await using (var batch = new NpgsqlBatch(connection, transaction))
        {
            batch.BatchCommands.Add(DataSource.ContextCommand(context));
            if (spec.ReferenceCheck is { } referenceCheck) batch.BatchCommands.Add(PgValues.Command(referenceCheck));
            batch.BatchCommands.Add(PgValues.Command(spec));
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var activity = KeelInstrumentation.StartStatement(Db, spec.Sql);
            try
            {
                await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
                await reader.NextResultAsync(cancellationToken);
                if (spec.ReferenceCheck is not null)
                {
                    referencesOk = await reader.ReadAsync(cancellationToken) && reader.GetBoolean(0);
                    await reader.NextResultAsync(cancellationToken);
                }
                if (await reader.ReadAsync(cancellationToken))
                {
                    row = new TypedValue[spec.Columns.Count];
                    PgValues.ReadRow(reader, spec.Columns, row);
                }
                KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, row is null ? 0 : 1);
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
        if (row is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }
        if (!referencesOk)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw KeelQueryException.MissingReference();
        }
        foreach (var predicate in spec.ScopeChecks)
        {
            if (await SatisfiesAsync(connection, transaction, spec, row, predicate, permissions, context, cancellationToken)) continue;
            await transaction.RollbackAsync(cancellationToken);
            throw new KeelForbiddenException(scopeMessage);
        }
        await transaction.CommitAsync(cancellationToken);
        return row;
    }

    /// <summary>Runs a DELETE; zero affected rows ⇒ <see cref="KeelNotFoundException"/> (missing, unreadable or not deletable).</summary>
    public async Task DeleteAsync(SqlCommandSpec spec, CriteriaContext context, CancellationToken cancellationToken = default)
    {
        CheckTenant(spec, context);
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(DataSource.ContextCommand(context));
        var delete = PgValues.Command(spec);
        batch.BatchCommands.Add(delete);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var activity = KeelInstrumentation.StartStatement(Db, spec.Sql);
        try
        {
            await batch.ExecuteNonQueryAsync(cancellationToken);
            KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, delete.RecordsAffected);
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
        if (delete.RecordsAffected == 0) throw new KeelNotFoundException();
    }

    /// <summary>
    /// Evaluates a permission predicate (system mode) on a RETURNING row; reference paths are read in the transaction as the system
    /// (true data, like the trusted joins of the SQL guards): a NULL reference value means a NULL foreign key, never "unreadable".
    /// </summary>
    private async Task<bool> SatisfiesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SqlCommandSpec spec,
        TypedValue[] row, CriteriaNode predicate, EntityPermissions permissions, CriteriaContext context, CancellationToken cancellationToken)
    {
        if (predicate is ConstantNode c) return c.Value;
        var entity = permissions.Entity;
        var values = new object?[entity.Members.Count];
        for (var i = 0; i < spec.Columns.Count; i++)
            if (spec.Columns[i] is { Kind: SqlColumnKind.Member, Member: { } m }) values[m.Index] = row[i].ToObject();

        var references = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var path in CriteriaWalker.Fields(predicate))
        {
            var field = Compiler.Resolver.Resolve(entity, path, null, FieldUsage.Filter);
            if (!field.IsReference || references.ContainsKey(field.Path)) continue;
            references[field.Path] = values[field.Root.Index] is Guid key
                ? await ReadReferenceAsSystemAsync(connection, transaction, field, key, context, cancellationToken)
                : null;
        }
        var evaluator = new CriteriaEvaluator(Compiler.Registry, context, (f, _) => references.GetValueOrDefault(f.Path));
        return evaluator.Matches(entity, predicate, values);
    }

    /// <summary>Target member value of a referenced object as <paramref name="permissions"/> may see it (null when missing or unreadable).</summary>
    private async Task<object?> ReadReferenceAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ResolvedField field,
        Guid key, EntityPermissions permissions, CriteriaContext context, CancellationToken cancellationToken)
    {
        var target = field.Target!;
        var targetPermissions = permissions.Owner.For(target);
        if (!targetPermissions.CanRead) return null;
        var spec = Compiler.BuildGetById(target, key, targetPermissions, context);
        var column = -1;
        for (var i = 0; i < spec.Columns.Count; i++)
            if (spec.Columns[i] is { Kind: SqlColumnKind.Member } c && ReferenceEquals(c.Member, field.TargetMember)) column = i;
        if (column < 0) return null; // the target member is not readable: fail closed
        await using var command = new NpgsqlCommand(spec.Sql, connection, transaction);
        foreach (var p in spec.Parameters) command.Parameters.Add(PgValues.Parameter(p.Value));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return PgValues.Read(reader, column, spec.Columns[column].DataType).ToObject();
    }
}

/// <summary>409: the object conflicts with an existing one (duplicate key).</summary>
public sealed class KeelConflictException(string message) : KeelException(409, message);

/// <summary>Maps integrity violations caused by client data to client errors; everything else stays a server error.</summary>
public static class PgErrors
{
    /// <summary>Message of a [Unique] index violation that slipped past the pre-check (concurrent insert): no values, no other tenants.</summary>
    public const string UniqueMessage = "Another object with the same unique values already exists.";

    public static KeelException? Map(PostgresException ex) => ex.SqlState switch
    {
        // [Unique] keys are indexes named uq_*: a validation problem; any other unique violation is the primary key (409).
        PostgresErrorCodes.UniqueViolation when ex.ConstraintName?.StartsWith("uq_", StringComparison.Ordinal) == true =>
            new KeelValidationException("", UniqueMessage),
        PostgresErrorCodes.UniqueViolation => new KeelConflictException("An object with the same key already exists."),
        PostgresErrorCodes.ForeignKeyViolation => KeelQueryException.MissingReference(),
        PostgresErrorCodes.CheckViolation => new KeelQueryException("A value is outside the allowed range."),
        PostgresErrorCodes.NotNullViolation => new KeelQueryException("A required value is missing."),
        PostgresErrorCodes.StringDataRightTruncation => new KeelQueryException("A value is too long."),
        PostgresErrorCodes.NumericValueOutOfRange => new KeelQueryException("A numeric value is out of range."),
        // Defense in depth: client text is validated at the boundary (KeelText.IsStorable), but text the server cannot encode
        // (U+0000, characters outside the database encoding) must never surface as a 500.
        PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter =>
            new KeelQueryException(Keel.Runtime.Text.KeelText.NotStorableMessage),
        // statement_timeout (Keel:Database:StatementTimeout). A cancellation requested through a CancellationToken surfaces as an
        // OperationCanceledException from Npgsql instead, so this is the server-side timeout.
        PostgresErrorCodes.QueryCanceled => new KeelTimeoutException(ex),
        _ => null,
    };

    /// <summary>
    /// True for a statement cancelled by <c>statement_timeout</c> (57014) or an expired client-side command timeout, wherever it
    /// surfaces (also outside the mapped call sites, e.g. while streaming rows); the host maps it to <see cref="KeelTimeoutException"/>.
    /// </summary>
    public static bool IsTimeout(Exception ex) => ex switch
    {
        PostgresException { SqlState: PostgresErrorCodes.QueryCanceled } => true,
        NpgsqlException { InnerException: TimeoutException } => true,
        _ => false,
    };
}
