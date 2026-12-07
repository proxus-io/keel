using Keel.AspNetCore.Http;
using Keel.Data.Postgres.Dashboards;
using Keel.Runtime;
using Keel.Runtime.Dashboards;
using Keel.Runtime.Views;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Keel.AspNetCore.Dashboards;

/// <summary>
/// Runtime (user-built) dashboards, <c>/api/dashboards</c> (the "storage" block of <c>dashboards/model/wire.ts</c>; 404 unless
/// <see cref="KeelRuntime.DashboardsActive"/>):
/// <c>GET dashboards</c> (<c>{items, canCreate, canShare}</c>: the runtime dashboards the caller may see — RLS decides — and the code dashboards
/// with a widget the caller may see), <c>POST dashboards</c> (201), <c>GET|PUT|DELETE dashboards/{id}</c> (<c>ETag</c> / <c>If-Match</c> =
/// version, 409 when stale), <c>GET dashboards/{id}/versions[/{v}]</c>, <c>POST dashboards/{id}/restore/{v}</c>, <c>POST dashboards/{id}/duplicate</c>
/// and <c>POST dashboards/from-code/{module.name}</c> (personal editable copies; see <see cref="DashboardEndpoints"/> partials).
/// Documents are validated with the AUTHOR's permissions at save (<see cref="DashboardValidator"/>); readers get the layout with the widgets
/// they cannot read as stubs (<c>hiddenElements</c>). Writes are audited (<c>Keel.Dashboard</c>) and refused under view-as; reads under
/// view-as list the viewed roles' shared dashboards only.
/// </summary>
internal static partial class DashboardEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/dashboards", KeelHandler.Wrap("dashboards", ListAsync));
        api.MapPost("/dashboards", KeelHandler.Wrap("dashboard.create", CreateAsync));
        api.MapPost("/dashboards/from-code/{code}", KeelHandler.Wrap("dashboard.fromCode", FromCodeAsync));
        api.MapGet("/dashboards/{id}", KeelHandler.Wrap("dashboard.get", GetAsync));
        api.MapPut("/dashboards/{id}", KeelHandler.Wrap("dashboard.update", UpdateAsync));
        api.MapDelete("/dashboards/{id}", KeelHandler.Wrap("dashboard.delete", DeleteAsync));
        api.MapGet("/dashboards/{id}/versions", KeelHandler.Wrap("dashboard.versions", VersionsAsync));
        api.MapGet("/dashboards/{id}/versions/{version}", KeelHandler.Wrap("dashboard.version", VersionAsync));
        api.MapPost("/dashboards/{id}/restore/{version}", KeelHandler.Wrap("dashboard.restore", RestoreAsync));
        api.MapPost("/dashboards/{id}/duplicate", KeelHandler.Wrap("dashboard.duplicate", DuplicateAsync));
    }

    private static void RequireActive(KeelCall call)
    {
        if (!call.Runtime.DashboardsActive) throw new KeelNotFoundException();
    }

    private static void RequireWritable(KeelCall call)
    {
        RequireActive(call);
        if (call.ViewAs is not null) throw ViewAsGate.ReadOnly();
        if (!DashboardAccess.CanCreate(call)) throw DashboardAccess.Forbidden("You may not build dashboards.");
    }

    public static async Task ListAsync(KeelCall call)
    {
        RequireActive(call);
        var rows = await call.Runtime.DashboardStore.ListAsync(DashboardAccess.Reader(call), call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var row in rows) DashboardAccess.WriteSummary(w, call, row);
        foreach (var d in call.Runtime.Views.Dashboards)
            if (DashboardRegistry.Visible(call.Runtime.Registry, d, call.Permissions, call.Context).Count > 0) DashboardAccess.WriteCode(w, call, d);
        w.WriteEndArray();
        w.WriteBoolean("canCreate", DashboardAccess.CanCreate(call));
        w.WriteBoolean("canShare", DashboardAccess.CanShare(call));
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task GetAsync(KeelCall call)
    {
        RequireActive(call);
        var row = await LoadAsync(call);
        await DashboardAccess.SendRecordAsync(call, row, DashboardAccess.Document(row.DocJson!), StatusCodes.Status200OK);
    }

    public static async Task CreateAsync(KeelCall call)
    {
        RequireWritable(call);
        var request = await ReadAsync(call);
        var doc = request.Doc ?? throw new KeelValidationException("doc", "'doc' is required.");
        var sharing = Sharing(call, request.Sharing ?? DashboardSharing.Personal, null);
        await ValidateAsync(call, doc, null);
        await CheckLimitAsync(call, sharing.Code != 1);
        var id = await WriteAsync(call, null, null, Write(doc, sharing, request.Message));
        await SendCreatedAsync(call, id);
    }

    public static async Task UpdateAsync(KeelCall call)
    {
        RequireWritable(call);
        var expected = call.IfMatchVersion();
        var current = await LoadAsync(call);
        if (!DashboardAccess.CanEdit(call, current)) throw DashboardAccess.Forbidden("You may not edit this dashboard.");
        var request = await ReadAsync(call);
        var doc = request.Doc ?? throw new KeelValidationException("doc", "'doc' is required.");
        var stored = DashboardAccess.Document(current.DocJson!);
        // Widgets the editor cannot read are kept as stored (the editor saw stubs); removing them is allowed.
        var hidden = await DashboardAccess.HiddenAsync(call, stored);
        hidden.IntersectWith(doc.Elements.Select(e => e.Key));
        if (hidden.Count > 0)
            doc = doc with { Elements = [.. doc.Elements.Select(e => hidden.Contains(e.Key) ? new KeyValuePair<string, DashboardWidget>(e.Key, stored.Find(e.Key)!) : e)] };
        var sharing = Sharing(call, request.Sharing, current);
        await ValidateAsync(call, doc, hidden);
        if (sharing.Code != 1 && current.Scope == 1) await CheckLimitAsync(call, shared: true);
        await WriteAsync(call, current.Id, expected, Write(doc, sharing, request.Message));
        await SendCurrentAsync(call, current.Id, StatusCodes.Status200OK);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        RequireWritable(call);
        var expected = call.IfMatchVersion();
        var current = await LoadAsync(call);
        if (!DashboardAccess.CanEdit(call, current) || !DashboardAccess.CanChangeSharing(call, current))
            throw DashboardAccess.Forbidden("Only the owner or an organization administrator may delete this dashboard.");
        await using (var session = call.OpenSession())
        {
            await PgDashboardStore.DeleteAsync(session, current.Id, expected, call.Permissions.CanEditTenantSettings, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        DataEndpoints.NoStore(call.Http);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>The visible dashboard of the <c>{id}</c> route (404 when missing or not visible to the caller).</summary>
    private static async Task<DashboardRow> LoadAsync(KeelCall call, Guid? id = null) =>
        await call.Runtime.DashboardStore.GetAsync(DashboardAccess.Reader(call), id ?? call.ObjectId(), call.Aborted) ?? throw new KeelNotFoundException();

    private static async Task<DashboardRequest> ReadAsync(KeelCall call)
    {
        using var body = await RequestBody.ReadJsonAsync(call.Http, DashboardRules.MaxDocumentBytes * 2 + 8192);
        return DashboardJson.ParseRequest(body.WrittenSpan);
    }

    /// <summary>
    /// The sharing to store: the requested one (roles must be known role names), or the current one when none is sent. Sharing beyond personal
    /// needs <c>canShare</c>; changing the sharing of an existing dashboard is for its owner and organization-settings editors.
    /// </summary>
    private static DashboardSharing Sharing(KeelCall call, DashboardSharing? requested, DashboardRow? current)
    {
        if (requested is null) return current is null ? DashboardSharing.Personal : DashboardAccess.Sharing(current);
        var normalized = requested.Code == 1
            ? DashboardSharing.Personal
            : requested with
            {
                Roles = requested.Code == 2 ? [.. requested.Roles.Distinct(StringComparer.Ordinal)] : [],
                EditorRoles = [.. requested.EditorRoles.Distinct(StringComparer.Ordinal)],
            };
        foreach (var role in normalized.Roles.Concat(normalized.EditorRoles))
            if (call.Runtime.Security.FindRole(role) is null || role.Contains(',', StringComparison.Ordinal))
                throw new KeelValidationException("sharing", $"Unknown role '{(role.Length > 64 ? role[..64] : role)}'.");
        if (normalized.Code == 2 && normalized.Roles.Count == 0) throw new KeelValidationException("sharing.roles", "Name at least one role.");
        if (current is not null && SameSharing(normalized, DashboardAccess.Sharing(current))) return normalized;
        if (current is not null && !DashboardAccess.CanChangeSharing(call, current))
            throw DashboardAccess.Forbidden("Only the owner or an organization administrator may change the sharing.");
        if (normalized.Code != 1 && !DashboardAccess.CanShare(call)) throw DashboardAccess.Forbidden("You may not share dashboards.");
        return normalized;
    }

    private static bool SameSharing(DashboardSharing a, DashboardSharing b) =>
        a.Code == b.Code && a.Roles.Order(StringComparer.Ordinal).SequenceEqual(b.Roles.Order(StringComparer.Ordinal))
        && a.EditorRoles.Order(StringComparer.Ordinal).SequenceEqual(b.EditorRoles.Order(StringComparer.Ordinal));

    /// <summary>Structure and limits, then the model with the author's permissions (elements in <paramref name="skip"/> were kept as stored).</summary>
    internal static async Task ValidateAsync(KeelCall call, DashboardDocument doc, IReadOnlySet<string>? skip)
    {
        DashboardRules.Check(doc);
        await DashboardAccess.UseObjectSetsAsync(call, doc);
        new DashboardValidator(call.Runtime.Registry, call.Permissions, call.Context).Validate(doc, skip);
    }

    internal static async Task CheckLimitAsync(KeelCall call, bool shared)
    {
        var options = call.Runtime.Options.Dashboards;
        var max = shared ? options.MaxShared : options.MaxPerUser;
        if (await call.Runtime.DashboardStore.CountAsync(DashboardAccess.Reader(call), shared, call.Aborted) >= max)
            throw new KeelQueryException(shared ? $"The organization has {max} shared dashboards (the maximum)." : $"You have {max} personal dashboards (the maximum).");
    }

    internal static DashboardWrite Write(DashboardDocument doc, DashboardSharing sharing, string? message)
    {
        var title = doc.Title.Default.Trim();
        return new DashboardWrite(sharing.Code, sharing.Roles, sharing.EditorRoles, title.Length > DashboardRules.MaxTitle ? title[..DashboardRules.MaxTitle] : title,
            (doc.Folder ?? "").Trim(), [.. (doc.Tags ?? []).Select(t => t.Trim())], doc.ContextEntity, DashboardJson.ToJson(doc), message);
    }

    /// <summary>Creates (<paramref name="id"/> null) or updates a dashboard in one audited transaction; returns its id.</summary>
    internal static async Task<Guid> WriteAsync(KeelCall call, Guid? id, long? expected, DashboardWrite write)
    {
        var admin = call.Permissions.CanEditTenantSettings;
        await using var session = call.OpenSession();
        Guid result;
        if (id is { } existing)
        {
            await PgDashboardStore.UpdateAsync(session, existing, write, expected, admin, call.Aborted);
            result = existing;
        }
        else result = (await PgDashboardStore.CreateAsync(session, write, admin, call.Aborted)).Id;
        await session.CommitAsync(call.Aborted);
        return result;
    }

    internal static async Task SendCreatedAsync(KeelCall call, Guid id)
    {
        call.Http.Response.Headers.Location = $"{call.Http.Request.PathBase}/api/dashboards/{id:D}";
        await SendCurrentAsync(call, id, StatusCodes.Status201Created);
    }

    internal static async Task SendCurrentAsync(KeelCall call, Guid id, int status)
    {
        var row = await LoadAsync(call, id);
        await DashboardAccess.SendRecordAsync(call, row, DashboardAccess.Document(row.DocJson!), status);
    }
}
