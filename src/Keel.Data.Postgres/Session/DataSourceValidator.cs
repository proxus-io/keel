using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Evaluation;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;

namespace Keel.Data.Postgres;

/// <summary>
/// Data source criteria of reference members (<see cref="ReferenceAttribute{TTarget}.DataSourceCriteria"/>), enforced on every save: a
/// non-null reference must point to an object the caller may read that satisfies the criteria bound to the object's final values. It is
/// checked when the reference or one of its <c>this.</c> parameters is written by the caller (create: always; update: when changed or
/// supplied) — changes made only by entity logic are trusted, like everywhere else in the session. Targets that are new or changed in the
/// same unit of work are evaluated in memory on their pending values; all others with one <c>EXISTS</c> probe in the session transaction.
/// The error (<see cref="MessageCodes.DataSource"/>) is keyed by the reference member and never names the target object.
/// </summary>
internal static class DataSourceValidator
{
    public static async ValueTask ValidateAsync(KeelSession session, KeelSession.Work w, List<KeelSession.Work> work,
        Action<string, string, string> add, CancellationToken cancellationToken)
    {
        var entity = w.Entry.Entity;
        foreach (var m in entity.Members)
        {
            if (DataSourceCriteria.Of(m) is not { } criteria || w.Values[m.Index].IsNull) continue;
            if (!CallerWrote(w, m) && !m.DataSourceParameters.Any(p => entity.FindMember(p) is { } pm && CallerWrote(w, pm))) continue;
            var bound = DataSourceCriteria.Bind(criteria, entity, w.Values);
            if (await AllowedAsync(session, m, w.Values[m.Index].AsGuid, bound, work, cancellationToken)) continue;
            var text = session.Text;
            add(m.Name, text.Message(MessageCodes.DataSource, MessageCodes.Template(MessageCodes.DataSource), ("member", text.Member(m))),
                MessageCodes.DataSource);
        }
    }

    private static bool CallerWrote(KeelSession.Work w, MemberDescriptor m) => w.Write[m.Index] && !w.Trusted[m.Index];

    private static async ValueTask<bool> AllowedAsync(KeelSession session, MemberDescriptor member, Guid key, Criteria.CriteriaNode bound,
        List<KeelSession.Work> work, CancellationToken cancellationToken)
    {
        var registry = session.Executor.Compiler.Registry;
        var target = registry.Get(member.ReferenceEntityId!);
        var permissions = session.Permissions.For(target);
        try
        {
            var pending = work.Find(o => !o.IsDelete && ReferenceEquals(o.Entry.Entity, target) && o.Entry.Key == key);
            if (pending is not null) return permissions.CanRead && await MatchesPendingAsync(session, target, pending, bound, cancellationToken);
            var probe = session.Executor.Compiler.BuildDataSourceProbe(target, key, bound, permissions, session.Context);
            if (probe is null) return false;
            var rows = await session.ReadAsync(probe, cancellationToken);
            return rows.Count > 0 && rows[0][0].AsBoolean;
        }
        catch (KeelQueryException)
        {
            // A field of the criteria the caller may not read (or a parameter of an unsupported type): nothing can be shown as allowed.
            return false;
        }
    }

    /// <summary>The pending target values (new or changed in this unit of work), with reference paths read as trusted code (like rules);
    /// fields are resolved with the caller's permissions (user mode, like the SQL probe).</summary>
    private static async ValueTask<bool> MatchesPendingAsync(KeelSession session, EntityDescriptor target, KeelSession.Work pending,
        Criteria.CriteriaNode bound, CancellationToken cancellationToken)
    {
        var row = pending.Values.Select(v => v.ToObject()).ToArray();
        var references = new Dictionary<string, object?>(StringComparer.Ordinal);
        var permissions = session.Permissions.For(target);
        foreach (var path in CriteriaWalker.Fields(bound))
        {
            var field = session.Executor.Compiler.Resolver.Resolve(target, path, permissions, FieldUsage.Filter);
            if (!field.IsReference || references.ContainsKey(field.Path)) continue;
            references[field.Path] = row[field.Root.Index] is Guid k ? await session.ReadReferenceAsync(field, k, cancellationToken) : null;
        }
        var evaluator = new CriteriaEvaluator(session.Executor.Compiler.Registry, session.Context, (f, _) => references.GetValueOrDefault(f.Path));
        // The read scope of a pending object is enforced by its own write (insert / update scope checks).
        return evaluator.Matches(target, bound, row, permissions);
    }
}
