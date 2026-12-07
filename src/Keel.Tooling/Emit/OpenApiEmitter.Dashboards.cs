using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Runtime (user-built) dashboards: storage, sharing and history (<c>/api/dashboards</c>; the batch query is documented separately).</summary>
public static partial class OpenApiEmitter
{
    private static void DashboardPaths(Utf8JsonWriter w)
    {
        const string tag = "Dashboards";
        const string rules = " Documents are validated with the AUTHOR's permissions when saved; every widget query runs as the VIEWER, and widgets the viewer cannot read come back as {\"type\"} stubs listed in hiddenElements. 404 unless Keel:Dashboards:Enabled; writes are refused under view-as and audited as Keel.Dashboard.";

        w.WriteStartObject("/api/dashboards");
        w.WriteStartObject("get");
        Operation(w, "listDashboards", "The runtime dashboards the caller may see (own personal ones, role-scoped ones of the caller's roles, tenant-wide ones; organization-settings editors see every shared one) and the code dashboards with a widget the caller may read (kind 'code', canEdit false). Under view-as: the viewed roles' shared dashboards only." + rules, tag);
        Responses(w, ("200", "DashboardList", "The dashboards with canCreate (Keel.$dashboards) and canShare (Keel.$dashboards.share or organization settings)."));
        w.WriteEndObject();
        w.WriteStartObject("post");
        Operation(w, "createDashboard", "Creates a dashboard owned by the caller (sharing beyond personal needs canShare). At most Keel:Dashboards:MaxPerUser personal and MaxShared shared dashboards." + rules, tag);
        Body(w, "DashboardSave");
        Responses(w, ("201", "DashboardRecord", "Created (Location, ETag = version)."), ("400", "ProblemDetails", "Invalid document (errors by JSON path, e.g. $.doc.elements.w1.queries[0].entity)."), ("403", "ProblemDetails", "No Keel.$dashboards capability or sharing not allowed."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/dashboards/from-code/{code}");
        w.WriteStartObject("post");
        Operation(w, "dashboardFromCode", "A personal editable copy of a code dashboard ('Module.Name'), converted to the v1 document with the widgets the caller may see (kpi → stat, chart → bar / pie, list → list, trend → timeseries, text → markdown)." + rules, tag);
        w.WriteStartArray("parameters");
        Parameter(w, "code", "path", "string", required: true);
        w.WriteEndArray();
        Responses(w, ("201", "DashboardRecord", "Created."), ("404", "ProblemDetails", "Unknown or inaccessible code dashboard."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/dashboards/{id}");
        foreach (var method in new[] { "get", "put", "delete" })
        {
            w.WriteStartObject(method);
            Operation(w, method + "Dashboard", method switch
            {
                "get" => "One visible dashboard with its document (ETag = version).",
                "put" => "Replaces the document (and, for the owner or an organization-settings editor, the sharing; omitted = unchanged). If-Match: \"version\" ⇒ 409 when stale. Editors are the owner, the edit roles of a shared dashboard and organization-settings editors; widgets an editor cannot read are kept as stored. Appends a version (the last 100 are kept).",
                _ => "Deletes the dashboard and its history (owner or organization-settings editor; If-Match).",
            } + rules, tag);
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            if (method == "put") Body(w, "DashboardSave");
            if (method == "delete") Responses(w, ("204", null, "Deleted."), ("404", "ProblemDetails", "Not found."), ("409", "ProblemDetails", "Changed since that version."));
            else Responses(w, ("200", "DashboardRecord", "The dashboard."), ("404", "ProblemDetails", "Not found or not visible."), ("409", "ProblemDetails", "Changed since that version."));
            w.WriteEndObject();
        }
        w.WriteEndObject();

        w.WriteStartObject("/api/dashboards/{id}/versions");
        w.WriteStartObject("get");
        Operation(w, "dashboardVersions", "The history of a visible dashboard, newest first.", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        Responses(w, ("200", "DashboardVersionList", "The versions."), ("404", "ProblemDetails", "Not found."));
        w.WriteEndObject();
        w.WriteEndObject();

        foreach (var (path, method, id, summary, status) in new[]
        {
            ("/api/dashboards/{id}/versions/{version}", "get", "dashboardVersion", "One version as a read-only record.", "200"),
            ("/api/dashboards/{id}/restore/{version}", "post", "restoreDashboard", "Appends a new version whose document is a copy of {version} (sharing unchanged). If-Match: the current version.", "200"),
        })
        {
            w.WriteStartObject(path);
            w.WriteStartObject(method);
            Operation(w, id, summary + rules, tag);
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            Parameter(w, "version", "path", "integer", required: true);
            w.WriteEndArray();
            Responses(w, (status, "DashboardRecord", "The dashboard."), ("404", "ProblemDetails", "Not found."), ("409", "ProblemDetails", "Changed since that version."));
            w.WriteEndObject();
            w.WriteEndObject();
        }

        w.WriteStartObject("/api/dashboards/{id}/duplicate");
        w.WriteStartObject("post");
        Operation(w, "duplicateDashboard", "A personal copy of a visible dashboard (optional body {\"title\"}) without the widgets and object variables the caller cannot read." + rules, tag);
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        Responses(w, ("201", "DashboardRecord", "Created."), ("404", "ProblemDetails", "Not found."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void DashboardSchemas(Utf8JsonWriter w)
    {
        Schema(w, "DashboardSharing", """{"type":"object","required":["scope"],"additionalProperties":false,"properties":{"scope":{"enum":["personal","roles","tenant"]},"roles":{"type":"array","maxItems":50,"items":{"type":"string"},"description":"Roles that may view (scope roles)."},"editors":{"type":"object","additionalProperties":false,"properties":{"roles":{"type":"array","maxItems":50,"items":{"type":"string"}}}}}}""");
        Schema(w, "DashboardDocument", """{"type":"object","required":["schema","title","time","elements","layout"],"description":"A keel.dashboard/v1 document (web/packages/keel-react/src/dashboards/model/doc.ts). Strict: unknown properties are errors; widget options are any JSON object of at most 16 KB. At most 200 elements and 64 KB; 24-column grid.","properties":{"schema":{"const":"keel.dashboard/v1"},"title":{},"description":{},"tags":{"type":"array","maxItems":20,"items":{"type":"string"}},"folder":{"type":"string","maxLength":200},"time":{"type":"object"},"variables":{"type":"array","maxItems":32,"items":{"type":"object"}},"elements":{"type":"object","maxProperties":200},"layout":{"type":"object"},"context":{"type":"object"},"links":{"type":"array"},"kiosk":{"type":"object"}}}""");
        Schema(w, "DashboardSave", """{"type":"object","additionalProperties":false,"required":["doc"],"properties":{"doc":{"$ref":"#/components/schemas/DashboardDocument"},"sharing":{"$ref":"#/components/schemas/DashboardSharing"},"message":{"type":"string","maxLength":500}}}""");
        const string summary = "\"id\":{\"type\":\"string\",\"description\":\"A uuid (runtime) or Module.Name (code).\"},\"kind\":{\"enum\":[\"runtime\",\"code\"]},\"title\":{\"type\":\"string\"},\"folder\":{\"type\":\"string\"},\"tags\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}},\"sharing\":{\"$ref\":\"#/components/schemas/DashboardSharing\"},\"ownerName\":{\"type\":\"string\"},\"updatedAt\":{\"type\":\"string\",\"format\":\"date-time\"},\"version\":{\"type\":\"integer\"},\"canEdit\":{\"type\":\"boolean\"},\"mine\":{\"type\":\"boolean\"},\"contextEntity\":{\"type\":\"string\"}";
        Schema(w, "DashboardSummary", "{\"type\":\"object\",\"required\":[\"id\",\"kind\",\"title\",\"folder\",\"tags\",\"sharing\",\"canEdit\",\"mine\"],\"properties\":{" + summary + "}}");
        Schema(w, "DashboardRecord", "{\"type\":\"object\",\"required\":[\"id\",\"kind\",\"title\",\"folder\",\"tags\",\"sharing\",\"canEdit\",\"mine\",\"doc\",\"hiddenElements\"],\"properties\":{" + summary +
            ",\"doc\":{\"$ref\":\"#/components/schemas/DashboardDocument\"},\"hiddenElements\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"Widgets the viewer cannot read (rendered as a 'no access' stub).\"}}}");
        Schema(w, "DashboardList", """{"type":"object","required":["items","canCreate","canShare"],"properties":{"items":{"type":"array","items":{"$ref":"#/components/schemas/DashboardSummary"}},"canCreate":{"type":"boolean"},"canShare":{"type":"boolean"}}}""");
        Schema(w, "DashboardVersionList", """{"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"type":"object","required":["version","updatedAt","updatedBy"],"properties":{"version":{"type":"integer"},"updatedAt":{"type":"string","format":"date-time"},"updatedBy":{"type":"string"},"message":{"type":["string","null"]}}}}}}""");
    }
}
