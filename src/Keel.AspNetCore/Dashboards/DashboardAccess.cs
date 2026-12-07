using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Criteria;
using Keel.Data.Postgres.Dashboards;
using Keel.Runtime;
using Keel.Runtime.Dashboards;
using Keel.Runtime.I18n;
using Keel.Runtime.Views;

namespace Keel.AspNetCore.Dashboards;

/// <summary>
/// Who may do what with runtime dashboards, and their wire form (<c>DashboardSummary</c> / <c>DashboardRecord</c> of
/// <c>web/packages/keel-react/src/dashboards/model/wire.ts</c>):
/// <list type="bullet">
/// <item>create: not under view-as, and <c>Keel.$dashboards</c> (<see cref="KeelDashboardOptions.RequireCapability"/>; a deny always wins);</item>
/// <item>share beyond personal: <see cref="Keel.Runtime.Security.EffectivePermissions.CanShareDashboards"/> (organization-settings editors or
/// <c>AllowShareDashboards</c>);</item>
/// <item>edit: the build capability AND (the owner, an editor role of a shared dashboard, or an organization-settings editor for shared ones);
/// only the owner and organization-settings editors change the sharing.</item>
/// </list>
/// </summary>
internal static class DashboardAccess
{
    /// <summary>The RLS context of the caller: under view-as without the viewed user (no personal dashboards), the viewed roles.</summary>
    public static DashboardReader Reader(KeelCall call) =>
        new(call.ViewAs is null ? call.Context : call.Context with { UserId = Guid.Empty }, Roles(call), call.Permissions.CanEditTenantSettings);

    /// <summary>The caller's role names known to the security model.</summary>
    public static IReadOnlyList<string> Roles(KeelCall call) => [.. call.User.Roles.Where(r => call.Runtime.Security.FindRole(r) is not null)];

    public static bool CanCreate(KeelCall call) =>
        call.ViewAs is null && call.Permissions.CanBuildDashboards(call.Runtime.Options.Dashboards.RequireCapability);

    public static bool CanShare(KeelCall call) => CanCreate(call) && call.Permissions.CanShareDashboards;

    public static bool IsMine(KeelCall call, DashboardRow row) => call.ViewAs is null && row.OwnerId == call.User.UserId;

    public static bool CanEdit(KeelCall call, DashboardRow row) =>
        CanCreate(call) && (IsMine(call, row) || (row.Scope != 1 && (call.Permissions.CanEditTenantSettings || row.EditRoles.Any(call.User.Roles.Contains))));

    public static bool CanChangeSharing(KeelCall call, DashboardRow row) => IsMine(call, row) || (row.Scope != 1 && call.Permissions.CanEditTenantSettings);

    public static DashboardSharing Sharing(DashboardRow row) => new(DashboardSharing.Name(row.Scope), row.ViewRoles, row.EditRoles);

    public static KeelForbiddenException Forbidden(string message) => new(message);

    /// <summary>Loads the object sets named by the document's criteria into the call context (unknown sets leave their widgets invalid).</summary>
    public static async Task UseObjectSetsAsync(KeelCall call, DashboardDocument doc)
    {
        var nodes = DashboardValidator.Criteria(doc).ToList();
        if (nodes.Count == 0) return;
        try
        {
            await call.UseObjectSetsAsync(new GroupNode(GroupOperator.And, nodes));
        }
        catch (KeelQueryException)
        {
            // An unknown or unreadable set: the widgets using it fail validation / are hidden.
        }
    }

    /// <summary>The widgets the caller may not see.</summary>
    public static async Task<HashSet<string>> HiddenAsync(KeelCall call, DashboardDocument doc)
    {
        await UseObjectSetsAsync(call, doc);
        return new DashboardValidator(call.Runtime.Registry, call.Permissions, call.Context).Hidden(doc);
    }

    public static string Title(KeelCall call, DashboardRow row)
    {
        if (row.TitleJson is { } json)
        {
            try
            {
                return DashboardJson.ParseLocal(json).Resolve(call.Locale);
            }
            catch (KeelQueryException)
            {
                // Fall back to the stored default title.
            }
        }
        return row.Title;
    }

    /// <summary>A runtime dashboard as <c>DashboardSummary</c> (without the closing brace when <paramref name="open"/>).</summary>
    public static void WriteSummary(Utf8JsonWriter w, KeelCall call, DashboardRow row, bool open = false)
    {
        w.WriteStartObject();
        w.WriteString("id", row.Id);
        w.WriteString("kind", "runtime");
        w.WriteString("title", Title(call, row));
        w.WriteString("folder", row.Folder);
        w.WriteStartArray("tags");
        foreach (var t in row.Tags) w.WriteStringValue(t);
        w.WriteEndArray();
        DashboardJson.WriteSharing(w, "sharing", Sharing(row));
        w.WriteString("ownerName", row.OwnerName);
        w.WriteString("updatedAt", row.UpdatedAt);
        w.WriteNumber("version", row.Version);
        w.WriteBoolean("canEdit", CanEdit(call, row));
        w.WriteBoolean("mine", IsMine(call, row));
        if (row.ContextEntity is { } context) w.WriteString("contextEntity", context);
        if (!open) w.WriteEndObject();
    }

    /// <summary>A code dashboard as <c>DashboardSummary</c> (kind <c>code</c>, never editable).</summary>
    public static void WriteCode(Utf8JsonWriter w, KeelCall call, DashboardDefinition d)
    {
        w.WriteStartObject();
        w.WriteString("id", d.Id);
        w.WriteString("kind", "code");
        w.WriteString("title", call.Text.Find(TextSource.Keys.Dashboard(d.Id)) ?? d.Caption);
        w.WriteString("folder", "");
        w.WriteStartArray("tags");
        w.WriteEndArray();
        DashboardJson.WriteSharing(w, "sharing", new DashboardSharing("tenant", [], []));
        w.WriteBoolean("canEdit", false);
        w.WriteBoolean("mine", false);
        w.WriteEndObject();
    }

    /// <summary>A <c>DashboardRecord</c>: the summary, the document (hidden widgets as <c>{"type"}</c> stubs) and <c>hiddenElements</c>.</summary>
    public static async Task SendRecordAsync(KeelCall call, DashboardRow row, DashboardDocument doc, int status)
    {
        var hidden = await HiddenAsync(call, doc);
        await using var response = new JsonResponse();
        var w = response.Writer;
        WriteSummary(w, call, row, open: true);
        w.WritePropertyName("doc");
        DashboardJson.Write(w, doc, hidden);
        w.WriteStartArray("hiddenElements");
        foreach (var (id, _) in doc.Elements)
            if (hidden.Contains(id)) w.WriteStringValue(id);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        call.Http.Response.Headers.ETag = "\"" + row.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";
        await response.SendAsync(call.Http, status);
    }

    /// <summary>The stored document of a row (a document the server can no longer read is a 500, never silently dropped).</summary>
    public static DashboardDocument Document(string json) => DashboardJson.Parse(json);
}
