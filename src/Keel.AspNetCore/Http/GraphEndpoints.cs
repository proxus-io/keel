using System.Text.Json;
using Keel.Runtime;
using Keel.Runtime.Graph;

namespace Keel.AspNetCore.Http;

/// <summary>
/// The knowledge-graph endpoints (read-only, allowed under view-as), all through <see cref="GraphEngine"/> — per-hop security, an unreadable
/// object is absent and not traversed:
/// <list type="bullet">
/// <item><c>POST /api/graph/neighbors</c> <c>{"entity","id","relations"?,"direction"?,"limit"?}</c>: the direct neighbors of one object;</item>
/// <item><c>POST /api/graph/expand</c> <c>{.., "depth"?:1..4 (2), "maxNodes"?}</c>: everything reachable within <c>depth</c> hops;</item>
/// <item><c>POST /api/graph/path</c> <c>{"entity","id","toEntity","toId","maxLength"?:1..6 (4),"relations"?}</c>: a shortest path.</item>
/// </list>
/// The seed (and target) must be readable (else the same 404 as <c>GET {id}</c>); an unknown or untraversable relation name is 400. Answer:
/// <c>{"nodes":[{"entity","id","label","depth"}],"edges":[{"relation","from","to"}],"truncated":[{"entity","id","relation","omitted"}],
/// "limitReached":bool,"found"?:bool}</c> (edges in the relation's forward direction; <c>"compact":true</c> uses <c>e</c>/<c>r</c>, drops depth).
/// A request is bounded by the limits and by <see cref="Timeout"/> (503 when exceeded).
/// </summary>
internal static class GraphEndpoints
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public static Task NeighborsAsync(KeelCall call) =>
        RunAsync(call, (engine, r, ct) => engine.NeighborsAsync(r.Entity, r.Id, r.Filter, ct));

    public static Task ExpandAsync(KeelCall call) =>
        RunAsync(call, (engine, r, ct) => engine.ExpandAsync(r.Entity, r.Id, r.Depth, r.Filter, ct));

    public static Task PathAsync(KeelCall call) =>
        RunAsync(call, (engine, r, ct) =>
        {
            if (r.ToEntity is null || r.ToId is null) throw new KeelQueryException("'toEntity' and 'toId' are required.");
            return engine.PathAsync(r.Entity, r.Id, r.ToEntity, r.ToId.Value, r.MaxLength, r.Filter, ct);
        });

    private static async Task RunAsync(KeelCall call, Func<GraphEngine, GraphRequest, CancellationToken, Task<GraphResult>> run)
    {
        GraphRequest request;
        using (var body = await call.ReadBodyAsync()) request = GraphRequest.Parse(body.WrittenSpan);
        if (call.Runtime.Registry.Find(request.Entity) is { } entity) call.Describe(Keel.Runtime.Diagnostics.KeelInstrumentation.EntityTag, entity.Id);
        var postgres = call.Runtime.Postgres;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(call.Aborted);
        deadline.CancelAfter(Timeout);
        var engine = new GraphEngine(postgres.Compiler, call.Permissions, call.Context,
            (spec, ct) => postgres.ReadRowsAsync(spec, call.Context, ct), request.Limits);
        GraphResult result;
        try
        {
            result = await run(engine, request, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !call.Aborted.IsCancellationRequested)
        {
            throw new KeelTimeoutException();
        }
        await using var response = new JsonResponse();
        Write(response.Writer, result, request.Compact);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    internal static void Write(Utf8JsonWriter w, GraphResult result, bool compact)
    {
        w.WriteStartObject();
        w.WriteStartArray("nodes");
        foreach (var n in result.Nodes)
        {
            w.WriteStartObject();
            w.WriteString(compact ? "e" : "entity", n.Entity);
            w.WriteString("id", n.Id);
            if (n.Label is { } label) w.WriteString("label", label);
            else if (!compact) w.WriteNull("label");
            if (!compact) w.WriteNumber("depth", n.Depth);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("edges");
        foreach (var e in result.Edges)
        {
            w.WriteStartObject();
            w.WriteString(compact ? "r" : "relation", e.Relation);
            w.WriteString("from", e.From);
            w.WriteString("to", e.To);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("truncated");
        foreach (var t in result.Truncated)
        {
            w.WriteStartObject();
            if (!compact) w.WriteString("entity", t.Entity);
            w.WriteString("id", t.Id);
            w.WriteString(compact ? "r" : "relation", t.Relation);
            w.WriteNumber("omitted", t.Omitted);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteBoolean("limitReached", result.LimitReached);
        if (result.Found is { } found) w.WriteBoolean("found", found);
        w.WriteEndObject();
    }
}
