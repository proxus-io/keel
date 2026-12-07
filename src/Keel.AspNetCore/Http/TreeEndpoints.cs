using Keel.Runtime;
using Keel.Runtime.Json;
using Keel.Runtime.Sql;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>GET /api/data/{entityId}/{id}/ancestors</c> (tree entities, <see cref="HierarchyAttribute"/>): the breadcrumb of a node as the
/// caller sees the tree, <c>{"items":[{key, display}, ..]}</c> from the topmost visible ancestor down to the parent. The walk stops at the
/// first ancestor the caller cannot read (that node is a root of the caller's visible tree), so no id or caption of an unreadable row is
/// returned; the display member is the key when it is unreadable (as in lookups). A missing or unreadable node is the same 404 as
/// <c>GET {id}</c>; an unreadable parent member is the same 400 as an unknown field. Tree levels and parent pickers use the list query
/// (<c>"tree":{"parent":..}</c>) and the lookup (<c>?excludeSubtree=</c>).
/// </summary>
internal static class TreeEndpoints
{
    public static async Task AncestorsAsync(KeelCall call)
    {
        var entity = DataEndpoints.RequireEntity(call);
        var id = call.ObjectId();
        var postgres = call.Runtime.Postgres;
        var spec = postgres.Compiler.BuildPathNodes(entity, id, call.Permissions.For(entity), call.Context);
        var rows = await postgres.ReadRowsAsync(spec, call.Context, call.Aborted);
        var chain = SqlCompiler.Breadcrumb(id, rows) ?? throw new KeelNotFoundException();
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var row in chain) RowPageWriter.WriteObject(w, spec.Columns, row);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }
}
