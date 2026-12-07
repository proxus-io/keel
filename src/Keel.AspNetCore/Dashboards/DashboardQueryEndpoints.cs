using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Dashboards.Query;
using Keel.Runtime.Time;

namespace Keel.AspNetCore.Dashboards;

/// <summary>
/// <c>POST /api/dashboards/query</c> (wire <c>DashboardQueryRequest</c> → <c>DashboardQueryResponse</c>): runs up to 64 widget queries AS THE
/// VIEWER through the regular query APIs (<see cref="DashboardQueryInvoker"/>) and answers column frames. The dashboard time is resolved
/// once (relative, period and ISO tokens in the anchor zone, <see cref="DashboardTimeResolver"/>), a widget may override it; variables are
/// substituted server-side and object ids are kept only when the viewer can read them (unreadable ids are dropped silently).
/// Every query has its own status — <c>ok</c>, <c>forbidden</c> (no detail) or <c>error</c> (code and message of the regular API) — and one
/// failing query never fails the batch. Queries run with bounded parallelism (<see cref="Parallelism"/>), each within
/// <see cref="QueryTimeout"/> and all within <see cref="RequestTimeout"/>; identical API calls of one batch run once.
/// </summary>
internal static class DashboardQueryEndpoints
{
    public const int Parallelism = 4;
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10), RequestTimeout = TimeSpan.FromSeconds(30);

    public static async Task QueryAsync(KeelCall call)
    {
        DashboardQueryRequest request;
        var cap = Math.Min(call.Runtime.Options.MaxRequestBodyBytes, DashboardQueryLimits.MaxBodyBytes);
        using (var body = await RequestBody.ReadJsonAsync(call.Http, cap))
        {
            try
            {
                request = DashboardQueryJson.Parse(body.WrittenMemory);
            }
            catch (JsonException)
            {
                throw new KeelQueryException("Malformed JSON body.");
            }
        }
        _ = call.Text; // resolve the caller's texts before the queries run in parallel
        var scope = await DashboardQueryScope.CreateAsync(call, request);
        var range = scope.Range;

        using var overall = CancellationTokenSource.CreateLinkedTokenSource(call.Aborted);
        overall.CancelAfter(RequestTimeout);
        var executor = new DashboardQueryExecutor(call, scope, overall.Token);
        using var gate = new SemaphoreSlim(Parallelism);
        var tasks = Enumerable.Range(0, request.Queries.Count).Select(async index =>
        {
            await gate.WaitAsync(call.Aborted);
            try
            {
                return await executor.RunAsync(index);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        var results = await Task.WhenAll(tasks);

        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartObject("time");
        w.WriteString("from", DashboardInnerCalls.Iso(range.From));
        w.WriteString("to", DashboardInnerCalls.Iso(range.To));
        w.WriteString("zone", range.Zone);
        w.WriteEndObject();
        w.WriteStartArray("results");
        foreach (var r in results) r.Write(w);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }
}

/// <summary>
/// What the queries of one request share, prepared before they run (sequentially, on the caller's context): the anchor (zone, week start,
/// work calendar) per zone spec, the dashboard range, and the variable values with object ids reduced to the readable ones.
/// </summary>
internal sealed class DashboardQueryScope
{
    private readonly Dictionary<string, (TimeAnchor Anchor, WorkCalendar Calendar)> _anchors = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Entity, string Param), List<string>> _readable = [];
    private IReadOnlyList<string> _this = [];

    private DashboardQueryScope(DashboardQueryRequest request) => Request = request;

    public DashboardQueryRequest Request { get; }
    public DashboardRange Range { get; private set; }
    /// <summary>Parsed widget queries by position (null where parsing failed; see <see cref="ParseErrors"/>).</summary>
    public WidgetQuery?[] Queries { get; private set; } = [];
    public string?[] ParseErrors { get; private set; } = [];
    /// <summary>The range of each query: its own time override, else <see cref="Range"/>.</summary>
    public DashboardRange[] Ranges { get; private set; } = [];
    /// <summary>The business time of the context object (business anchor of a context dashboard), when it has one.</summary>
    private BusinessTime.BusinessTimeOf? _contextTime;

    public static async Task<DashboardQueryScope> CreateAsync(KeelCall call, DashboardQueryRequest request)
    {
        var scope = new DashboardQueryScope(request);
        var registry = call.Runtime.Registry;
        if (request.Context is { } context && registry.Find(context.Entity) is { Kind: EntityKind.Entity } contextEntity
            && (await ReadableAsync(call, contextEntity, [context.Id])).Count == 1)
        {
            scope._this = [context.Id.ToString("D")];
            if (contextEntity.BusinessZone is not null && call.Runtime.UsesBusinessTime)
                scope._contextTime = await BusinessTimeEndpoints.ResolveAsync(call, contextEntity, context.Id);
        }
        scope.Range = await scope.ResolveAsync(call, request.Time);
        scope.Queries = new WidgetQuery?[request.Queries.Count];
        scope.ParseErrors = new string?[request.Queries.Count];
        scope.Ranges = new DashboardRange[request.Queries.Count];
        var usages = new HashSet<ParamUsage>();
        for (var i = 0; i < request.Queries.Count; i++)
        {
            try
            {
                var item = request.Queries[i];
                scope.Ranges[i] = item.Time is { } own
                    ? await scope.ResolveAsync(call, own with { Zone = own.Zone ?? request.Time.Zone }) : scope.Range;
                var q = WidgetQueryJson.Parse(item.Query);
                scope.Queries[i] = q;
                var entity = q.Entity is null ? null : registry.Find(q.Entity);
                if (q.Filter is { } filter && entity is not null) DashboardParams.CollectUsages(filter, entity, registry, usages);
                if (q.Ids?.Param is { } param && q.Entity is { } idsEntity) usages.Add(new ParamUsage(param, idsEntity));
            }
            catch (KeelQueryException ex)
            {
                scope.ParseErrors[i] = ex.Message;
            }
        }
        foreach (var usage in usages) await scope.CheckAsync(call, usage);
        return scope;
    }

    /// <summary>The values of a variable; with <paramref name="entity"/> only the ids of objects of that entity the viewer can read.</summary>
    public IReadOnlyList<string>? Values(string param, string? entity)
    {
        var raw = Raw(param);
        if (entity is null || raw is null || raw.Contains(DashboardQueryLimits.AllMarker)) return raw;
        return _readable.TryGetValue((entity, param), out var readable) ? readable : [];
    }

    private IReadOnlyList<string>? Raw(string param) =>
        param == DashboardQueryLimits.ThisVariable ? _this : Request.Variables.TryGetValue(param, out var v) ? v : null;

    private async Task CheckAsync(KeelCall call, ParamUsage usage)
    {
        if (_readable.ContainsKey((usage.Entity, usage.Param))) return;
        var raw = Raw(usage.Param) ?? [];
        var ids = raw.Select(v => Guid.TryParse(v, out var g) ? g : (Guid?)null).OfType<Guid>().Distinct().ToList();
        var readable = call.Runtime.Registry.Find(usage.Entity) is { Kind: EntityKind.Entity } entity && ids.Count > 0
            ? await ReadableAsync(call, entity, ids) : [];
        _readable[(usage.Entity, usage.Param)] = [.. ids.Where(readable.Contains).Select(g => g.ToString("D"))];
    }

    /// <summary>The ids among <paramref name="ids"/> the caller may read (tenant, read predicate); missing and hidden ids are absent.</summary>
    private static async Task<HashSet<Guid>> ReadableAsync(KeelCall call, EntityDescriptor entity, IReadOnlyList<Guid> ids)
    {
        var p = call.Permissions.For(entity);
        if (!p.CanRead || ids.Count == 0) return [];
        var postgres = call.Runtime.Postgres;
        var rows = await postgres.ReadRowsAsync(postgres.Compiler.BuildReadableKeys(entity, ids, p, call.Context), call.Context, call.Aborted);
        return [.. rows.Select(r => r[0].AsGuid)];
    }

    /// <summary>Resolves a dashboard or widget time (an unknown zone or token is 400).</summary>
    public async Task<DashboardRange> ResolveAsync(KeelCall call, DashboardTimeSpec time)
    {
        var key = time.Zone ?? "business";
        if (!_anchors.TryGetValue(key, out var anchor))
        {
            var snapshot = call.Context.Business ?? (call.Runtime.UsesBusinessTime ? await call.Runtime.BusinessTimeAsync(call.Context.TenantId, call.Aborted) : null);
            var calendar = snapshot?.Calendar(null) ?? WorkCalendar.None;
            anchor = key switch
            {
                "business" when _contextTime is { } of => (new TimeAnchor(of.Zone), of.Clock.Calendar),
                "business" or "tenant" => (new TimeAnchor(call.Time.TenantZone), calendar),
                "viewer" => (new TimeAnchor(call.ViewerZone, call.WeekStart), calendar),
                "utc" => (TimeAnchor.Utc, calendar),
                _ => (new TimeAnchor(KeelTimeZones.Find(key) ?? throw new KeelQueryException("Unknown time zone in 'zone'."), call.WeekStart), calendar),
            };
            _anchors[key] = anchor;
        }
        return DashboardTimeResolver.Resolve(time.From, time.To, call.Context.NowUtc, anchor.Anchor, anchor.Calendar);
    }
}
