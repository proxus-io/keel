using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Graph;
using Keel.Runtime.Json;
using Keel.Runtime.Telemetry;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Time-series properties of objects (<see cref="TimeSeriesAttribute"/>; read-only, allowed under view-as):
/// <list type="bullet">
/// <item><c>POST /api/data/{entityId}/{id}/series/query</c> — the body of a telemetry series request (<c>from</c>, <c>to</c>, <c>bucket</c>,
/// <c>points</c>, <c>timeZone</c>, <c>series:[{field: series name, fn}]</c>; no split or filter), answered in the same shape
/// (<see cref="ObjectSeriesResult"/>);</item>
/// <item><c>POST /api/series/latest</c> <c>{"entity","ids":[..≤200],"series"?:[names],"within"?:"15m|1h|24h|7d|30d"}</c> — the newest
/// reading per object and series (<see cref="LatestSeriesResult"/>; duplicate ids are answered once). The latest-value list columns
/// use it for the rendered rows of a page.</item>
/// </list>
/// The object(s) must be readable (else 404 for one object; absent items for a batch), every series readable (<see cref="SeriesAccess"/>;
/// unknown and denied are the same 400), and the readings are read through the telemetry compiler under the caller's tenant and the
/// source's read predicate, each statement limited by <c>Keel:Database:StatementTimeout</c>, the whole request by <see cref="Timeout"/>.
/// </summary>
internal static class SeriesEndpoints
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static async Task QueryAsync(KeelCall call)
    {
        var entity = call.Entity();
        var id = call.ObjectId();
        if (entity.Kind != EntityKind.Entity || entity.Series.Count == 0) throw new KeelNotFoundException();
        SeriesRequest request;
        using (var body = await call.ReadBodyAsync()) request = SeriesRequestJson.Parse(body.WrittenSpan);
        using var deadline = Deadline(call);
        var result = await RunAsync(call, async ct =>
        {
            if ((await ReadableAsync(call, entity, [id], ct)).Count == 0) throw new KeelNotFoundException();
            var of = entity.BusinessZone is not null && call.Runtime.UsesBusinessTime ? await BusinessTimeEndpoints.ResolveAsync(call, entity, id) : null;
            request = await SeriesZones.ObjectAsync(call, request, of);
            var query = new ObjectSeriesQuery(call.Runtime.Registry, call.Permissions, call.Runtime.ClickHouse.Compiler.Options.MaxTelemetryGroupRange);
            return await query.RunAsync(entity, id, request, (end, from, c) => RelatedAsync(call, entity, end, from, c),
                (source, inner, c) => call.Runtime.ClickHouse.ReadSeriesAsync(
                    call.Runtime.ClickHouse.Compiler.PlanSeries(source, inner, call.Permissions.For(source)), call.Context,
                    call.Runtime.Options.StatementTimeout, c), ct);
        }, deadline);
        await using var response = new JsonResponse();
        result.Write(response.Writer);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task LatestAsync(KeelCall call)
    {
        LatestSeriesRequest request;
        using (var body = await call.ReadBodyAsync()) request = LatestSeriesRequest.Parse(body.WrittenSpan);
        if (call.Runtime.Registry.Find(request.Entity) is not { Kind: EntityKind.Entity } entity || !call.Permissions.For(entity).CanRead)
            throw new KeelNotFoundException("Unknown entity.");
        call.Describe(Keel.Runtime.Diagnostics.KeelInstrumentation.EntityTag, entity.Id);
        var clickHouse = call.Runtime.ClickHouse;
        var query = new LatestSeriesQuery(call.Runtime.Registry, call.Permissions, clickHouse.Compiler, call.Context);
        var series = query.Select(entity, request.Series);
        using var deadline = Deadline(call);
        var result = await RunAsync(call, async ct =>
        {
            var readable = await ReadableAsync(call, entity, request.Ids, ct);
            var ids = request.Ids.Distinct().Where(readable.Contains).ToList();
            var to = call.Runtime.Time.GetUtcNow();
            return await query.RunAsync(ids, series, to - request.Within, to,
                (spec, c) => clickHouse.ReadRowsAsync(spec, call.Context, call.Runtime.Options.StatementTimeout, c), ct);
        }, deadline);
        await using var response = new JsonResponse();
        result.Write(response.Writer);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    private static CancellationTokenSource Deadline(KeelCall call)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(call.Aborted);
        deadline.CancelAfter(Timeout);
        return deadline;
    }

    private static async Task<T> RunAsync<T>(KeelCall call, Func<CancellationToken, Task<T>> run, CancellationTokenSource deadline)
    {
        try
        {
            return await run(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !call.Aborted.IsCancellationRequested)
        {
            throw new KeelTimeoutException();
        }
    }

    /// <summary>The ids among <paramref name="ids"/> the caller may read (tenant, read predicate); missing and hidden ids are absent.</summary>
    private static async Task<HashSet<Guid>> ReadableAsync(KeelCall call, EntityDescriptor entity, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var p = call.Permissions.For(entity);
        if (!p.CanRead || ids.Count == 0) return [];
        var postgres = call.Runtime.Postgres;
        var rows = await postgres.ReadRowsAsync(postgres.Compiler.BuildReadableKeys(entity, [.. ids.Distinct()], p, call.Context), call.Context, ct);
        return [.. rows.Select(r => r[0].AsGuid)];
    }

    /// <summary>The objects related to <paramref name="id"/> through <paramref name="end"/> as the caller sees them (graph engine, per-hop security).</summary>
    private static async Task<(IReadOnlyList<Guid> Ids, bool Truncated)> RelatedAsync(KeelCall call, EntityDescriptor entity, RelationEnd end,
        Guid id, CancellationToken ct)
    {
        var postgres = call.Runtime.Postgres;
        var engine = new GraphEngine(postgres.Compiler, call.Permissions, call.Context,
            (spec, c) => postgres.ReadRowsAsync(spec, call.Context, c), GraphLimits.Default);
        var filter = new GraphFilter(new HashSet<string>(StringComparer.Ordinal) { end.Name }, end.IsForward ? GraphDirection.Out : GraphDirection.In);
        var graph = await engine.NeighborsAsync(entity.Id, id, filter, ct);
        var ids = graph.Nodes.Where(n => n.Depth == 1 && n.Entity == end.ToEntityId).Select(n => n.Id).ToList();
        return (ids, graph.LimitReached || graph.Truncated.Count > 0);
    }
}

/// <summary>Body of <c>POST /api/series/latest</c>, validated at the boundary (unknown properties, wrong types, too many ids are 400).</summary>
internal sealed record LatestSeriesRequest
{
    public string Entity { get; init; } = "";
    public IReadOnlyList<Guid> Ids { get; init; } = [];
    public IReadOnlyList<string>? Series { get; init; }
    public TimeSpan Within { get; init; } = TimeSpan.FromHours(24);

    private static readonly (string Name, TimeSpan Span)[] Windows =
    [
        ("15m", TimeSpan.FromMinutes(15)), ("1h", TimeSpan.FromHours(1)), ("24h", TimeSpan.FromHours(24)), ("7d", TimeSpan.FromDays(7)),
        ("30d", TimeSpan.FromDays(30)),
    ];

    public static LatestSeriesRequest Parse(ReadOnlySpan<byte> json)
    {
        if (json.IsEmpty) throw new KeelQueryException("Send a JSON body.");
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new KeelQueryException("The body must be a JSON object.");
        var r = new LatestSeriesRequest();
        string? entity = null;
        List<Guid>? ids = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString() ?? "";
            if (!seen.Add(name)) throw new KeelQueryException("Duplicate property.");
            reader.Read();
            switch (name)
            {
                case "entity":
                    entity = reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: > 0 and <= 256 } e
                        ? e : throw new KeelQueryException("'entity' must be an entity id.");
                    break;
                case "ids":
                    ids = [];
                    if (reader.TokenType != JsonTokenType.StartArray) throw new KeelQueryException("'ids' must be an array of GUIDs.");
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (reader.TokenType != JsonTokenType.String || !reader.TryGetGuid(out var g)) throw new KeelQueryException("'ids' must be an array of GUIDs.");
                        if (ids.Count == LatestSeriesQuery.MaxIds) throw new KeelQueryException($"At most {LatestSeriesQuery.MaxIds} ids.");
                        ids.Add(g);
                    }
                    break;
                case "series":
                    if (reader.TokenType == JsonTokenType.Null) break;
                    if (reader.TokenType != JsonTokenType.StartArray) throw new KeelQueryException("'series' must be an array of names.");
                    var names = new List<string>();
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { Length: > 0 and <= 128 } s)
                            throw new KeelQueryException("'series' must be an array of names.");
                        if (names.Count == SeriesRequest.MaxSeries) throw new KeelQueryException($"At most {SeriesRequest.MaxSeries} series.");
                        names.Add(s);
                    }
                    r = r with { Series = names };
                    break;
                case "within":
                    var w = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                    var match = Array.FindIndex(Windows, x => x.Name == w);
                    if (match < 0) throw new KeelQueryException("'within' must be one of 15m, 1h, 24h, 7d, 30d.");
                    r = r with { Within = Windows[match].Span };
                    break;
                default:
                    throw new KeelQueryException($"Unknown property '{(name.Length > 64 ? name[..64] : name)}'.");
            }
        }
        if (entity is null || ids is null) throw new KeelQueryException("'entity' and 'ids' are required.");
        return r with { Entity = entity, Ids = ids };
    }
}
