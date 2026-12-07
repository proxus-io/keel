using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Runtime.Live;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Telemetry;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Live;

/// <summary>
/// <c>PUT /api/live/subscriptions</c> <c>{"connection","items":[…]}</c> → <c>{"accepted":[keys],"rejected":[{"key","reason"}]}</c>: replaces the
/// live telemetry subscriptions of one of the caller's own event streams on this node (another user's or an unknown connection is the
/// same 404). Each item is compiled as the caller:
/// <list type="bullet">
/// <item>a [Telemetry] entity with numeric <c>fields</c> (and optional <c>splitBy</c> member, <c>filter</c>): the type and every named
/// member must be readable; the filter is validated in user mode;</item>
/// <item>an entity with [TimeSeries] properties with <c>ids</c> and series names in <c>fields</c> (default: every readable series): the
/// series must be readable (<see cref="SeriesAccess"/>; rollups are not live) and only the readable ids are kept (none ⇒ rejected);</item>
/// <item>the caller's row-level read predicate of the source telemetry must be evaluable in memory (no reference paths, relations, object
/// sets): otherwise the item is rejected, because no value could be shown safely.</item>
/// </list>
/// Rejected items carry a reason; unreadable and unknown names give the same reason (no oracle). At most
/// <c>Keel:Live:MaxTelemetrySubscriptions</c> items are accepted per connection.
/// </summary>
public static class TelemetrySubscriptions
{
    public static async Task PutAsync(KeelCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var runtime = call.Runtime;
        if (!runtime.Options.Live.IsActive) throw new KeelNotFoundException("Unknown endpoint.");
        using var body = await call.ReadBodyAsync();
        var request = TelemetrySubscriptionRequest.Parse(body.WrittenSpan);
        var connection = runtime.Live.FindConnection(request.Connection);
        if (connection is null || connection.TenantId != call.User.TenantId || connection.UserId != call.User.UserId
            || connection.IsViewAs != (call.ViewAs is not null) || connection.LimitUserId != (call.ViewAs?.Admin ?? call.User.UserId))
            throw new KeelNotFoundException("Unknown event stream (connections are per node: reconnect and subscribe again).");
        var accepted = new List<TelemetryInterest>();
        var rejected = new List<(string Key, string Reason)>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in request.Items)
        {
            if (!keys.Add(item.Key)) { rejected.Add((item.Key, "Duplicate key.")); continue; }
            if (accepted.Count >= runtime.Options.Live.MaxTelemetrySubscriptions)
            {
                rejected.Add((item.Key, $"At most {runtime.Options.Live.MaxTelemetrySubscriptions} live subscriptions per connection."));
                continue;
            }
            var ids = item.Ids is { Count: > 0 } requested && runtime.Registry.Find(item.Entity) is { Kind: EntityKind.Entity } owner
                && call.Permissions.For(owner).CanRead
                ? await ReadableAsync(call, owner, requested)
                : null;
            var (interest, reason) = Compile(connection, item, runtime.Registry, call.Permissions, call.Context, ids);
            if (interest is null) rejected.Add((item.Key, reason!));
            else accepted.Add(interest);
        }
        runtime.Live.Telemetry.Replace(connection, accepted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("accepted");
        foreach (var a in accepted) w.WriteStringValue(a.Key);
        w.WriteEndArray();
        w.WriteStartArray("rejected");
        foreach (var (key, reason) in rejected)
        {
            w.WriteStartObject();
            w.WriteString("key", key);
            w.WriteString("reason", reason);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http, StatusCodes.Status200OK);
    }

    private static async Task<HashSet<Guid>> ReadableAsync(KeelCall call, EntityDescriptor entity, IReadOnlyList<Guid> ids)
    {
        var postgres = call.Runtime.Postgres;
        var rows = await postgres.ReadRowsAsync(postgres.Compiler.BuildReadableKeys(entity, [.. ids.Distinct()], call.Permissions.For(entity), call.Context),
            call.Context, call.Aborted);
        return [.. rows.Select(r => r[0].AsGuid)];
    }

    /// <summary>Compiles one item for the caller; (null, reason) when it is rejected. <paramref name="readableIds"/> are the caller's
    /// readable objects among the item's ids (object series only).</summary>
    public static (TelemetryInterest? Interest, string? Reason) Compile(LiveSubscription connection, TelemetrySubscriptionItem item,
        ModelRegistry registry, EffectivePermissions permissions, CriteriaContext context, IReadOnlySet<Guid>? readableIds)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(context);
        const string unknown = "Unknown or unreadable entity.";
        if (registry.Find(item.Entity) is not { } entity || !permissions.For(entity).CanRead) return (null, unknown);
        var (matchers, reason) = entity.Kind == EntityKind.Telemetry
            ? ForTelemetry(entity, item, registry, permissions, context)
            : entity.Series.Count > 0 ? ForSeries(entity, item, registry, permissions, context, readableIds)
            : (null, $"'{entity.Id}' is neither telemetry nor has time series.");
        if (matchers is null) return (null, reason);
        var mode = item.Window ? TelemetryLiveMode.Window : TelemetryLiveMode.Last;
        return (new TelemetryInterest(connection, item.Key, item.Signature, mode, item.MaxHz, matchers, context) { Permissions = permissions }, null);
    }

    private static (List<TelemetryMatcher>?, string?) ForTelemetry(EntityDescriptor entity, TelemetrySubscriptionItem item,
        ModelRegistry registry, EffectivePermissions permissions, CriteriaContext context)
    {
        var p = permissions.For(entity);
        if (item.Ids is not null) return (null, "'ids' apply to objects with time series, not to telemetry.");
        if (item.Fields.Count == 0) return (null, "'fields' is required for telemetry.");
        var outputs = new List<(int, string)>();
        foreach (var name in item.Fields.Distinct(StringComparer.Ordinal))
        {
            if (entity.FindMember(name) is not { } m || !p.CanReadMember(m.Index) || m.Index == entity.TimeIndex)
                return (null, $"Unknown or unreadable field '{Short(name)}'.");
            if (!TelemetryMatcher.IsNumeric(m.DataType)) return (null, $"Field '{m.Name}' is not numeric.");
            outputs.Add((m.Index, m.Name));
        }
        var split = -1;
        if (item.SplitBy is { } splitBy)
        {
            if (entity.FindMember(splitBy) is not { } s || !p.CanReadMember(s.Index) || s.Index == entity.TimeIndex || s.DataType == DataType.Json)
                return (null, $"Unknown or unreadable split-by member '{Short(splitBy)}'.");
            split = s.Index;
        }
        var (permission, permissionOk) = Permission(entity, p, registry, context);
        if (!permissionOk)
            return (null, $"Row-level permissions on '{entity.Id}' cannot be evaluated live.");
        CriteriaNode? filter = null;
        if (item.Filter is { } json)
        {
            try
            {
                filter = CriteriaJson.Parse(json);
                Probe(registry, context, entity, filter, p);
            }
            catch (Exception ex) when (ex is KeelQueryException or JsonException or FormatException)
            {
                return (null, ex is KeelQueryException ? "Filter: " + ex.Message : "Malformed filter.");
            }
        }
        return ([new TelemetryMatcher { Source = entity, Permission = permission, Filter = filter, FilterPermissions = p, Outputs = outputs, Split = split }], null);
    }

    private static (List<TelemetryMatcher>?, string?) ForSeries(EntityDescriptor entity, TelemetrySubscriptionItem item, ModelRegistry registry,
        EffectivePermissions permissions, CriteriaContext context, IReadOnlySet<Guid>? readableIds)
    {
        if (item.Filter is not null || item.SplitBy is not null) return (null, "'filter' and 'splitBy' apply to telemetry, not to object series.");
        if (item.Ids is not { Count: > 0 }) return (null, "'ids' is required for object series.");
        if (readableIds is not { Count: > 0 }) return (null, "None of the objects is readable.");
        var names = item.Fields.Count > 0
            ? item.Fields.Distinct(StringComparer.Ordinal).ToList()
            : [.. SeriesAccess.Readable(registry, permissions, entity).Where(s => !s.IsRollup).Select(s => s.Name)];
        if (names.Count == 0) return (null, "No readable series.");
        var matchers = new List<TelemetryMatcher>();
        foreach (var name in names)
        {
            if (entity.FindSeries(name) is not { } series || !SeriesAccess.CanRead(registry, permissions, entity, series))
                return (null, $"Unknown series '{Short(name)}'.");
            if (series.IsRollup || registry.SourceOf(series) is not { } source) return (null, $"Rollup series '{series.Name}' are not live.");
            var p = permissions.For(source.Entity);
            var (permission, ok) = Permission(source.Entity, p, registry, context);
            if (!ok)
                return (null, $"Row-level permissions on '{source.Entity.Id}' cannot be evaluated live.");
            var tag = default(TypedValue);
            if (source.TagMember is { } tagMember)
            {
                if (series.Tag is not { } text) return (null, $"Series '{series.Name}' has no tag.");
                tag = tagMember.DataType == DataType.Enum
                    ? tagMember.EnumValues.FirstOrDefault(e => e.Name == text) is { } e ? TypedValue.Enum((int)e.Value) : TypedValue.Null(DataType.Enum)
                    : TypedValue.String(text);
            }
            matchers.Add(new TelemetryMatcher
            {
                Source = source.Entity, Permission = permission, Outputs = [(source.Value.Index, series.Name)], Split = source.Key.Index,
                Ids = readableIds, TagIndex = source.TagMember?.Index ?? -1, Tag = tag,
            });
        }
        return (matchers, null);
    }

    /// <summary>The read predicate to evaluate per row (null when every row is readable) and whether it is evaluable in memory.</summary>
    private static (CriteriaNode? Predicate, bool Ok) Permission(EntityDescriptor entity, EntityPermissions p, ModelRegistry registry, CriteriaContext context)
    {
        if (p.ReadPredicate is ConstantNode { Value: true }) return (null, true);
        try
        {
            Probe(registry, context, entity, p.ReadPredicate, null);
            return (p.ReadPredicate, true);
        }
        catch (KeelQueryException)
        {
            return (null, false);
        }
    }

    /// <summary>Evaluates <paramref name="node"/> on an all-NULL row: the evaluator validates every operand (no short-circuit), so a
    /// predicate it cannot decide in memory throws here instead of at delivery time.</summary>
    private static void Probe(ModelRegistry registry, CriteriaContext context, EntityDescriptor entity, CriteriaNode node, EntityPermissions? p) =>
        new CriteriaEvaluator(registry, context).Evaluate(entity, node, new object?[entity.Members.Count], p);

    private static string Short(string name) => name.Length > 64 ? name[..64] : name;
}
