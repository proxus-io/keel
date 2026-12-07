using Keel.Metadata;
using Keel.Runtime.Data;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Numbering;
using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

public sealed partial class KeelSession
{
    private const string NumberingStatement = "keel numbering";

    /// <summary>One number to assign: the object, its member and the counter scope.</summary>
    private readonly record struct NumberRequest(SessionEntry Entry, MemberDescriptor Member, string Scope);

    /// <summary>
    /// Assigns the <see cref="AutoNumberAttribute"/> members that are due and still empty (null, "" or 0): new objects for
    /// <see cref="AutoNumberWhen.OnCreate"/>, objects whose granted transition (<see cref="AllowTransition"/>) ends at its target state for
    /// <see cref="AutoNumberWhen.OnTransition"/>. A value already set by trusted logic or a system session is kept. Runs after the logic
    /// rounds and before validation, so [Unique], [RuleCriteria] and EntityLogic.Validate see the number.
    /// <para>One counter row per (tenant, entity, member, scope) in <c>keel.number_sequence</c> is incremented by the number of objects
    /// that need it, with a row-locking upsert in this transaction: concurrent commits of the same scope wait for each other (so the
    /// numbers are unique and gapless) and a rollback leaves the counter unchanged. Counters are locked in a fixed order to avoid
    /// deadlocks between commits that number several scopes. The values are trusted (granted) like a transition's state.</para>
    /// </summary>
    private async ValueTask AssignNumbersAsync(CancellationToken cancellationToken)
    {
        List<NumberRequest>? requests = null;
        DateOnly? date = null;
        foreach (var e in _entries)
        {
            if (e.Discarded || e.State == SessionObjectState.Deleted || !HasAutoNumbers(e.Entity)) continue;
            TypedValue[]? current = null;
            foreach (var m in e.Entity.Members)
            {
                if (m.AutoNumber is not { } auto) continue;
                current ??= e.Current();
                if (!IsDue(e, auto, current) || !AutoNumberRules.IsUnassigned(current[m.Index].ToObject())) continue;
                date ??= Executor.Numbering.LocalDate(Context.TenantId, Now, Context.Time.TenantZone);
                (requests ??= []).Add(new NumberRequest(e, m, AutoNumberPattern.For(auto).Scope(date.Value)));
            }
        }
        if (requests is null) return;

        var counters = requests.GroupBy(r => (Entity: r.Entry.Entity.Id, Member: r.Member.Name, r.Scope))
            .OrderBy(g => g.Key.Entity, StringComparer.Ordinal).ThenBy(g => g.Key.Member, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Scope, StringComparer.Ordinal).ToList();
        var last = await IncrementAsync(counters.Select(g => (g.Key.Entity, g.Key.Member, g.Key.Scope, g.Count())).ToList(), cancellationToken);

        var assigned = new HashSet<SessionEntry>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < counters.Count; i++)
        {
            var next = last[i] - counters[i].Count() + 1;
            foreach (var r in counters[i])
            {
                var value = AutoNumberPattern.For(r.Member.AutoNumber!).Value(next++, date!.Value);
                r.Member.AutoNumber!.Assign(r.Entry.Object, value);
                assigned.Add(r.Entry);
            }
        }
        // Grant the stored values: the members are not writable for the caller, the numbering owns them.
        foreach (var e in assigned)
        {
            var current = e.Current();
            e.Granted ??= new TypedValue?[e.Entity.Members.Count];
            foreach (var r in requests)
                if (ReferenceEquals(r.Entry, e)) e.Granted[r.Member.Index] = current[r.Member.Index];
        }
    }

    private static bool HasAutoNumbers(EntityDescriptor entity)
    {
        foreach (var m in entity.Members)
            if (m.AutoNumber is not null) return true;
        return false;
    }

    private static bool IsDue(SessionEntry e, AutoNumberDescriptor auto, TypedValue[] current) => auto.When switch
    {
        AutoNumberWhen.OnCreate => e.State == SessionObjectState.New,
        AutoNumberWhen.OnTransition => e.GrantedTransition is { } t && string.Equals(t.Name, auto.Transition, StringComparison.Ordinal)
            && current[t.Machine.MemberIndex].Equals(TypedValue.Enum(checked((int)t.To))),
        _ => false,
    };

    /// <summary>Increments each counter by its count (inserting it at the count) and returns the new last values, in order.</summary>
    private async ValueTask<long[]> IncrementAsync(List<(string Entity, string Member, string Scope, int Count)> counters,
        CancellationToken cancellationToken)
    {
        var (connection, transaction) = await BeginAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var c in counters)
        {
            var command = new NpgsqlBatchCommand(
                "INSERT INTO keel.number_sequence AS s (tenant_id, entity_id, member, scope, last_value) VALUES ($1, $2, $3, $4, $5) " +
                "ON CONFLICT (tenant_id, entity_id, member, scope) DO UPDATE SET last_value = s.last_value + EXCLUDED.last_value, " +
                "updated_at = now() RETURNING s.last_value");
            command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = Context.TenantId, NpgsqlDbType = NpgsqlDbType.Uuid });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = c.Entity, NpgsqlDbType = NpgsqlDbType.Text });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = c.Member, NpgsqlDbType = NpgsqlDbType.Text });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = c.Scope, NpgsqlDbType = NpgsqlDbType.Text });
            command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = c.Count, NpgsqlDbType = NpgsqlDbType.Bigint });
            batch.BatchCommands.Add(command);
        }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var span = KeelInstrumentation.StartStatement(PostgresExecutor.Db, NumberingStatement);
        try
        {
            var last = new long[counters.Count];
            await using (var reader = await batch.ExecuteReaderAsync(cancellationToken))
            {
                for (var i = 0; i < last.Length; i++)
                {
                    if (i > 0 && !await reader.NextResultAsync(cancellationToken))
                        throw new InvalidOperationException("The numbering upsert returned fewer results than counters.");
                    if (!await reader.ReadAsync(cancellationToken))
                        throw new InvalidOperationException("The numbering upsert returned no row.");
                    last[i] = reader.GetInt64(0);
                }
            }
            KeelInstrumentation.EndStatement(span, PostgresExecutor.Db, NumberingStatement, started, counters.Count);
            return last;
        }
        catch (Exception ex)
        {
            KeelInstrumentation.EndStatement(span, PostgresExecutor.Db, NumberingStatement, started, error: ex);
            throw;
        }
    }
}
