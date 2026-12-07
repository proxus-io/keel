using Keel.AspNetCore.Meta;
using Keel.Data.Postgres.Views;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Views;
using Keel.Views;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// View diff layers stored in the database: <c>GET|PUT|DELETE /api/views/{viewId}/layers/{layer}?role=</c> (<c>tenant</c> and <c>role</c>
/// need an administrative role; <c>user</c> is the caller's own layer) and the admin report <c>GET /api/views/report</c>. A PUT is
/// validated against the current lower layers (400 lists every failing op), so nobody can save a broken diff; a user layer is
/// validated against the caller's trimmed view, and an unreadable member gives the same "Unknown item" message as an unknown one.
/// Layers only rearrange and relabel: access is always decided by the trimmer and the query pipeline.
/// </summary>
internal static class ViewEndpoints
{
    /// <summary>The view of the <c>{viewId}</c> route value; unknown views and views of entities the caller cannot see are 404 alike.</summary>
    internal static (ViewDefinition View, EntityDescriptor Entity) View(KeelCall call)
    {
        var id = call.Http.Request.RouteValues["viewId"] as string;
        if (id is not { Length: > 0 and <= 256 } || call.Runtime.Views.Find(id) is not { } view
            || call.Runtime.Registry.Find(view.EntityId) is not { } entity)
            throw new KeelNotFoundException("Unknown view.");
        var p = call.Permissions.For(entity);
        if (!p.CanRead && !(view.Kind == ViewKind.Detail && p.CanCreate)) throw new KeelNotFoundException("Unknown view.");
        call.Describe(Keel.Runtime.Diagnostics.KeelInstrumentation.EntityTag, entity.Id);
        return (view, entity);
    }

    private static (short Layer, string Scope) Layer(KeelCall call)
    {
        var name = call.Http.Request.RouteValues["layer"] as string;
        string? role = call.Http.Request.Query["role"];
        switch (name)
        {
            case "user":
                if (!call.Runtime.Options.AllowUserViewLayers) throw new KeelForbiddenException("User view layers are disabled.");
                return (PgViewStore.UserLayer, call.Context.UserId.ToString("D"));
            case "tenant":
                RequireAdmin(call);
                return (PgViewStore.TenantLayer, "");
            case "role":
                RequireAdmin(call);
                if (role is null || !call.Runtime.Security.RoleNames.Contains(role, StringComparer.Ordinal))
                    throw new KeelQueryException("'role' must name a known role.");
                return (PgViewStore.RoleLayer, role);
            default:
                throw new KeelQueryException("Unknown layer: expected 'tenant', 'role' or 'user'.");
        }
    }

    private static void RequireAdmin(KeelCall call)
    {
        if (!call.Permissions.IsAdministrative) throw new KeelForbiddenException("Only administrators can change tenant and role views.");
    }

    private static ViewLayerCache Cache(KeelCall call)
    {
        if (!call.Runtime.Options.DatabaseViewLayers) throw new KeelNotFoundException("Database view layers are disabled.");
        return call.Runtime.ViewLayers;
    }

    public static async Task GetLayerAsync(KeelCall call)
    {
        var (view, _) = View(call);
        var (layer, scope) = Layer(call);
        var row = await Cache(call).Store.GetLayerAsync(call.Context, layer, scope, view.Id, call.Aborted)
            ?? throw new KeelNotFoundException("No such layer.");
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteString("viewId", row.ViewId);
        w.WriteString("layer", ViewLayerCache.LayerName(row.Layer));
        w.WriteString("scope", row.Scope);
        w.WritePropertyName("ops");
        ViewDiffJson.WriteOps(w, ViewDiffJson.ParseOps(row.OpsJson));
        w.WriteNumber("version", row.Version);
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        call.Http.Response.Headers.ETag = $"\"{row.Version}\"";
        await response.SendAsync(call.Http);
    }

    public static async Task PutLayerAsync(KeelCall call)
    {
        var (view, entity) = View(call);
        var (layer, scope) = Layer(call);
        var cache = Cache(call);
        var expected = call.IfMatchVersion();
        IReadOnlyList<ViewOp> ops;
        using (var body = await call.ReadBodyAsync()) ops = ViewDiffJson.ParseOps(body.WrittenSpan, wrapped: true);
        await ValidateAsync(call, cache, view, entity, layer, ops);
        var version = await cache.Store.UpsertLayerAsync(call.Context, layer, scope, view.Id, ViewDiffJson.ToJson(ops), expected, call.Aborted)
            ?? throw new KeelConcurrencyException();
        cache.Invalidate(call.Context.TenantId, layer == PgViewStore.UserLayer ? call.Context.UserId : null);
        await using var response = new JsonResponse();
        response.Writer.WriteStartObject();
        response.Writer.WriteNumber("version", version);
        response.Writer.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task DeleteLayerAsync(KeelCall call)
    {
        var (view, _) = View(call);
        var (layer, scope) = Layer(call);
        var cache = Cache(call);
        if (!await cache.Store.DeleteLayerAsync(call.Context, layer, scope, view.Id, call.Aborted)) throw new KeelNotFoundException("No such layer.");
        cache.Invalidate(call.Context.TenantId, layer == PgViewStore.UserLayer ? call.Context.UserId : null);
        DataEndpoints.NoStore(call.Http);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>
    /// Applies <paramref name="ops"/> to the view as the lower layers currently make it (code → tenant → role; for a user layer also the
    /// caller's role layers, then trimmed for the caller). Every skipped op is a 400 (<c>errors["ops[i]"]</c>).
    /// </summary>
    private static async Task ValidateAsync(KeelCall call, ViewLayerCache cache, ViewDefinition view, EntityDescriptor entity, short layer,
        IReadOnlyList<ViewOp> ops)
    {
        var runtime = call.Runtime;
        var lower = layer == PgViewStore.TenantLayer ? [] : await cache.Store.LoadTenantLayersAsync(call.Context, call.Aborted);
        var roles = call.Permissions.Roles.ToHashSet(StringComparer.Ordinal);
        var applicable = lower.Where(r => r.ViewId == view.Id && (r.Layer == PgViewStore.TenantLayer
            || (layer == PgViewStore.UserLayer && r.Layer == PgViewStore.RoleLayer && roles.Contains(r.Scope))))
            .OrderBy(r => r.Layer).ThenBy(r => r.Scope, StringComparer.Ordinal).ToList();
        var baseView = applicable.Count == 0 ? view : LayeredViews.Build(runtime, applicable, "").Find(view.Id) ?? view;
        var user = layer == PgViewStore.UserLayer;
        if (user) baseView = ViewTrimmer.Trim(runtime.Registry, entity, baseView, call.Permissions);

        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(int index, string message)
        {
            var key = index < 0 ? "ops" : $"ops[{index}]";
            if (!errors.TryGetValue(key, out var list)) errors[key] = list = [];
            list.Add(message);
        }
        var merged = ViewMerger.Apply(entity, baseView, ops, (i, _, code, message) =>
        {
            if (code != ViewMergeCodes.Remapped) Add(i, message);
        });
        if (user)
        {
            // Nodes the ops inserted that the caller cannot read: the same message as for a member that does not exist.
            var kept = ViewTrimmer.Trim(runtime.Registry, entity, merged, call.Permissions).Root.Descendants().Select(n => n.Id)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var lost in merged.Root.Descendants().Where(n => n.Reference is not null && !kept.Contains(n.Id)))
                Add(IndexOfInsert(ops, lost.Id), ViewRules.UnknownItem(lost.Id));
        }
        if (errors.Count > 0) throw new KeelValidationException(errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal));
    }

    private static int IndexOfInsert(IReadOnlyList<ViewOp> ops, string id)
    {
        for (var i = 0; i < ops.Count; i++)
        {
            var node = ops[i] switch { InsertAfterOp a => a.Node, InsertFirstOp f => f.Node, ReplaceOp r => r.Node, _ => null };
            if (node is not null && node.Descendants().Any(n => n.Id == id)) return i;
        }
        return -1;
    }

    /// <summary><c>GET /api/views/report</c> (administrators): skipped ops of the code layers and of the tenant's database layers.</summary>
    public static async Task ReportAsync(KeelCall call)
    {
        RequireAdmin(call);
        var runtime = call.Runtime;
        var issues = new List<ViewMergeIssue>(runtime.Views.CodeIssues);
        if (runtime.Options.DatabaseViewLayers)
        {
            var rows = await runtime.ViewLayers.TenantRowsAsync(call.Context, call.Aborted);
            var tenant = rows.Where(r => r.Layer == PgViewStore.TenantLayer).ToList();
            issues.AddRange(LayeredViews.Build(runtime, tenant, "").Issues);
            // Each role layer is checked on top of the tenant layer only (role layers of different roles never stack in one report).
            foreach (var role in rows.Where(r => r.Layer == PgViewStore.RoleLayer).GroupBy(r => r.Scope, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
                issues.AddRange(LayeredViews.Build(runtime, [.. tenant, .. role], "").Issues.Where(i => i.Layer == "role"));
        }
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("issues");
        foreach (var i in issues)
        {
            w.WriteStartObject();
            w.WriteString("layer", i.Layer);
            w.WriteString("scope", i.Scope);
            w.WriteString("viewId", i.ViewId);
            w.WriteNumber("opIndex", i.OpIndex);
            w.WriteString("op", i.Op);
            w.WriteString("code", i.Code);
            w.WriteString("message", i.Message);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }
}
