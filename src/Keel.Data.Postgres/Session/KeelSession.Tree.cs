using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>
/// Materialized paths of tree entities (<see cref="HierarchyAttribute"/>), maintained in the commit transaction right after each insert
/// or parent change (before the write's scope re-check, so object criteria with tree operators see the new position):
/// <list type="bullet">
/// <item>The path is <c>parent.path || hex(id) || '/'</c> (a root: <c>'/' || hex(id) || '/'</c>). A row whose path already matches is
/// left alone (no lock).</item>
/// <item>Otherwise a transaction-level advisory lock per (entity, tenant) serializes structural changes (a move takes it before its row
/// is written), and the state is re-read after
/// it (READ COMMITTED: the latest committed moves are visible). Two concurrent moves can therefore never build a cycle together, and an
/// insert under a node that another transaction is moving gets the moved path.</item>
/// <item>Cycles (the new parent is the node or lies in its subtree) and the depth limit (the deepest node of the moved subtree) fail
/// validation with <see cref="MessageCodes.TreeCycle"/> / <see cref="MessageCodes.TreeDepth"/> on the parent member.</item>
/// <item>A move rewrites the path prefix of the whole subtree with one range UPDATE. Paths are not model members: no audit, no live
/// event, no row version change for the descendants.</item>
/// </list>
/// Writes through the raw <see cref="KeelRepository"/> bypass this (the path stays empty until the next session write of the row).
/// </summary>
public sealed partial class KeelSession
{
    private const string TreeStatement = "keel tree";

    /// <summary>The <c>afterWrite</c> hook of a tree entity's insert, or of an update that writes the parent member; null otherwise.</summary>
    private Func<TypedValue[], ValueTask>? TreeHook(Work w, NpgsqlConnection connection, NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (w.Entry.Entity.Hierarchy is not { } h || (!w.IsNew && !w.Write[h.ParentIndex])) return null;
        var key = w.Values[w.Entry.Entity.KeyIndex].AsGuid; // the stored key (what the INSERT wrote)
        return _ => MaintainTreeAsync(connection, transaction, w.Entry, key, cancellationToken);
    }

    /// <summary>
    /// A move (an update of the parent member) takes the tree lock before its row is written: concurrent moves then never hold row locks
    /// while waiting for the tree lock (two opposite moves would otherwise deadlock on each other's foreign-key share locks).
    /// </summary>
    private async ValueTask TreeMoveLockAsync(Work w, NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        if (w.Entry.Entity.Hierarchy is { } h && !w.IsNew && w.Write[h.ParentIndex])
            await TreeLockAsync(connection, transaction, w.Entry.Entity, cancellationToken);
    }

    private ValueTask<long> TreeLockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, EntityDescriptor entity,
        CancellationToken cancellationToken) =>
        TreeCommandAsync(connection, transaction, "SELECT pg_advisory_xact_lock(hashtextextended($1, 0))",
            [PText("keel.tree:" + entity.Id + ":" + Context.TenantId.ToString("N"))], cancellationToken);

    private async ValueTask MaintainTreeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SessionEntry entry, Guid id,
        CancellationToken cancellationToken)
    {
        var entity = entry.Entity;
        var hierarchy = entity.Hierarchy!;
        var state = await ReadTreeStateAsync(connection, transaction, entity, id, cancellationToken);
        if (state.Current == Expected(state, id)) return;

        await TreeLockAsync(connection, transaction, entity, cancellationToken);
        state = await ReadTreeStateAsync(connection, transaction, entity, id, cancellationToken);
        var expected = Expected(state, id);
        if (state.Current == expected) return;
        if (state.ParentPath is { Length: 0 })
            throw new InvalidOperationException($"The tree path of the parent of '{entity.Id}' {id} is not maintained " +
                "(rows written outside a session); re-run the tree path backfill of the migration.");
        var segment = Segment(id);
        if (state.Parent is { } parentId
            && (parentId == id || state.ParentPath is null || state.ParentPath.Contains("/" + segment, StringComparison.Ordinal)))
        {
            // A missing parent path means the parent row is not visible here: the reference check reports missing parents first.
            if (state.ParentPath is null) throw KeelQueryException.MissingReference();
            TreeError(entry, MessageCodes.TreeCycle, ("entity", Text.Entity(entity)));
        }

        var height = 0;
        var table = ((ISqlDialect)PostgresDialect.Instance).Table(entity);
        const string path = "\"" + HierarchyDescriptor.PathColumn + "\"";
        if (state.Current.Length > 0)
        {
            var max = await TreeCommandAsync(connection, transaction,
                $"SELECT coalesce(max(length({path})), 0) FROM {table} WHERE tenant_id = $1 AND {path} >= $2 AND {path} < $3",
                [PUuid(Context.TenantId), PText(state.Current), PText(Upper(state.Current))], cancellationToken);
            height = (int)((max - state.Current.Length) / HierarchyDescriptor.SegmentLength);
        }
        var depth = expected.Length / HierarchyDescriptor.SegmentLength;
        if (depth + height > hierarchy.MaxDepth)
            TreeError(entry, MessageCodes.TreeDepth, ("entity", Text.Entity(entity)), ("max", hierarchy.MaxDepth.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var key = PostgresDialect.Instance.Quote(entity.Key!.Column);
        if (state.Current.Length == 0)
            await TreeCommandAsync(connection, transaction, $"UPDATE {table} SET {path} = $2 WHERE tenant_id = $1 AND {key} = $3",
                [PUuid(Context.TenantId), PText(expected), PUuid(id)], cancellationToken);
        else
            await TreeCommandAsync(connection, transaction,
                $"UPDATE {table} SET {path} = $2 || substr({path}, $4) WHERE tenant_id = $1 AND {path} >= $3 AND {path} < $5",
                [PUuid(Context.TenantId), PText(expected), PText(state.Current), PInt(state.Current.Length + 1), PText(Upper(state.Current))],
                cancellationToken);
    }

    private readonly record struct TreeState(string Current, Guid? Parent, string? ParentPath);

    /// <summary>The node's stored path, its (new) parent and the parent's path, read in the transaction as the system (true data).</summary>
    private async ValueTask<TreeState> ReadTreeStateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, EntityDescriptor entity,
        Guid id, CancellationToken cancellationToken)
    {
        var table = ((ISqlDialect)PostgresDialect.Instance).Table(entity);
        var key = PostgresDialect.Instance.Quote(entity.Key!.Column);
        var parent = PostgresDialect.Instance.Quote(entity.HierarchyParent!.Column);
        const string path = "\"" + HierarchyDescriptor.PathColumn + "\"";
        var sql = $"SELECT t.{path}, t.{parent}, p.{path} FROM {table} AS t LEFT JOIN {table} AS p ON p.tenant_id = t.tenant_id " +
                  $"AND p.{key} = t.{parent} WHERE t.tenant_id = $1 AND t.{key} = $2";
        await using var batch = new NpgsqlBatch(connection, transaction);
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(PUuid(Context.TenantId));
        command.Parameters.Add(PUuid(id));
        batch.BatchCommands.Add(command);
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new KeelNotFoundException();
        return new TreeState(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    private static string Expected(TreeState state, Guid id) =>
        (state.Parent is null ? "/" : state.ParentPath ?? "") + Segment(id);

    /// <summary><c>{32 lowercase hex digits}/</c>.</summary>
    internal static string Segment(Guid id) => id.ToString("N") + "/";

    /// <summary>Exclusive upper bound of a subtree range: the path with its last '/' replaced by '0' (the next code point).</summary>
    internal static string Upper(string path) => path[..^1] + "0";

    private void TreeError(SessionEntry entry, string code, params ReadOnlySpan<(string Name, string Value)> args)
    {
        var member = entry.Entity.HierarchyParent!.Name;
        var key = entry.ErrorPath is { } p ? p + "." + member : member;
        var message = Text.Message(code, MessageCodes.Template(code), args);
        throw new KeelValidationException(new Dictionary<string, string[]> { [key] = [message] },
            new Dictionary<string, string[]> { [key] = [code] });
    }

    private async ValueTask<long> TreeCommandAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        NpgsqlParameter[] parameters, CancellationToken cancellationToken)
    {
        await using var batch = new NpgsqlBatch(connection, transaction);
        var command = new NpgsqlBatchCommand(sql);
        foreach (var p in parameters) command.Parameters.Add(p);
        batch.BatchCommands.Add(command);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var span = KeelInstrumentation.StartStatement(PostgresExecutor.Db, TreeStatement);
        try
        {
            var result = await batch.ExecuteScalarAsync(cancellationToken);
            KeelInstrumentation.EndStatement(span, PostgresExecutor.Db, TreeStatement, started, 1);
            return result switch { long l => l, int i => i, _ => 0 };
        }
        catch (Exception ex)
        {
            KeelInstrumentation.EndStatement(span, PostgresExecutor.Db, TreeStatement, started, error: ex);
            throw;
        }
    }

    private static NpgsqlParameter PUuid(Guid value) => new NpgsqlParameter<Guid> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Uuid };
    private static NpgsqlParameter PText(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Text };
    private static NpgsqlParameter PInt(int value) => new NpgsqlParameter<int> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Integer };
}
