using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Audit;

namespace Keel.Tooling.Emit;

/// <summary>
/// OpenAPI 3.1 document of the generic Keel endpoints, written directly with <see cref="Utf8JsonWriter"/> (no Microsoft.OpenApi):
/// <c>GET /api/meta</c>; <c>GET /api/events</c> (SSE); per entity <c>POST /api/data/{id}/query</c>, <c>GET /api/data/{id}/lookup</c>, <c>POST /api/data/{id}</c>,
/// <c>GET|PATCH|DELETE /api/data/{id}/{key}</c>; per telemetry entity <c>POST /api/data/{id}/query</c>,
/// <c>POST /api/telemetry/{id}/query</c> and <c>POST /api/telemetry/{id}</c> (ingest); <c>GET /api/data/{id}/new</c> (defaults) and
/// <c>POST /api/actions/{actionId}</c>; <c>POST /api/data/{id}/export</c> (CSV/XLSX) per entity and <c>GET /api/data/{id}/{key}/history</c>
/// per audited entity (<see cref="AuditPolicy"/>); the view endpoints (<c>/api/views/report</c>, layers, variants). Each entity has row, page, create (and update) schemas; popup actions a parameters schema.
/// </summary>
public static partial class OpenApiEmitter
{
    public static string Emit(ModelRegistry registry, string title = "Keel API", string version = "1.0.0", AuditPolicy? audit = null)
    {
        audit ??= AuditPolicy.Default;
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            var names = new ModelNames(registry);
            w.WriteStartObject();
            w.WriteString("openapi", "3.1.0");
            w.WriteStartObject("info");
            w.WriteString("title", title);
            w.WriteString("version", version);
            w.WriteEndObject();
            w.WriteStartArray("security");
            w.WriteStartObject();
            w.WriteStartArray("bearer");
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            WritePaths(w, registry, names, audit);
            w.WriteStartObject("components");
            w.WriteStartObject("securitySchemes");
            w.WriteStartObject("bearer");
            w.WriteString("type", "http");
            w.WriteString("scheme", "bearer");
            w.WriteString("bearerFormat", "JWT");
            w.WriteEndObject();
            w.WriteEndObject();
            OpenApiSchemas.Write(w, registry, names);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static void WritePaths(Utf8JsonWriter w, ModelRegistry registry, ModelNames names, AuditPolicy audit)
    {
        w.WriteStartObject("paths");
        w.WriteStartObject("/api/meta");
        w.WriteStartObject("get");
        w.WriteString("operationId", "getMetadata");
        w.WriteString("summary", "Model metadata trimmed to the caller's permissions, with captions in the negotiated locale.");
        w.WriteStartArray("parameters");
        LocaleParameter(w);
        w.WriteEndArray();
        Responses(w, ("200", "ModelMetadata", "Metadata."), ("304", null, "Not modified (ETag)."));
        w.WriteEndObject();
        w.WriteEndObject();
        EventsPath(w);
        LiveSubscriptionsPath(w);
        SemanticContextPath(w);

        foreach (var e in registry.Entities.OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            var n = names.Entity(e);
            var tag = e.Module;
            void QueryPath(string path, string operationId)
            {
                w.WriteStartObject(path);
                w.WriteStartObject("post");
                Operation(w, operationId, $"Query {e.Caption} (rows with keyset paging, or groups).", tag);
                Body(w, "QueryRequest");
                w.WriteStartObject("responses");
                w.WriteStartObject("200");
                w.WriteString("description", "Rows (no groupBy/aggregates) or groups.");
                w.WriteStartObject("content");
                w.WriteStartObject("application/json");
                w.WriteStartObject("schema");
                w.WriteStartArray("oneOf");
                Ref(w, n + "Page");
                Ref(w, "GroupResult");
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                Problems(w);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            }

            QueryPath($"/api/data/{e.Id}/query", "query" + Id(e));

            if (e.Kind == EntityKind.Telemetry)
            {
                QueryPath($"/api/telemetry/{e.Id}/query", "queryTelemetry" + Id(e));
                SeriesPath(w, e, tag);
                w.WriteStartObject($"/api/telemetry/{e.Id}");
                w.WriteStartObject("post");
                Operation(w, "ingest" + Id(e), $"Append {e.Caption} rows (JSON array, at most 10000).", tag);
                w.WriteStartObject("requestBody");
                w.WriteBoolean("required", true);
                w.WriteStartObject("content");
                w.WriteStartObject("application/json");
                w.WriteStartObject("schema");
                w.WriteString("type", "array");
                w.WriteNumber("maxItems", 10000);
                w.WritePropertyName("items");
                Ref(w, n + "Create");
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                Responses(w, ("202", "IngestResult", "Accepted."));
                w.WriteEndObject();
                w.WriteEndObject();
                continue;
            }

            w.WriteStartObject($"/api/data/{e.Id}/lookup");
            w.WriteStartObject("get");
            Operation(w, "lookup" + Id(e), $"Lookup list of {e.Caption} (key + display member).", tag);
            w.WriteStartArray("parameters");
            Parameter(w, "search", "query", "string", required: false);
            Parameter(w, "take", "query", "integer", required: false);
            if (e.Hierarchy is not null) Parameter(w, "excludeSubtree", "query", "string", required: false, format: "uuid");
            w.WriteEndArray();
            Responses(w, ("200", "LookupResult", "Items."));
            w.WriteEndObject();
            w.WriteEndObject();

            foreach (var m in e.Members.Where(m => m.ReferenceEntityId is not null && registry.Find(m.ReferenceEntityId) is { Kind: EntityKind.Entity }))
                CandidatesPath(w, e, m, names.Entity(registry.Get(m.ReferenceEntityId!)) + "Page", tag);

            w.WriteStartObject($"/api/data/{e.Id}/new");
            w.WriteStartObject("get");
            Operation(w, "new" + Id(e), $"Defaults of a new {e.Caption} (entity logic OnCreated; nothing is stored).", tag);
            Responses(w, ("200", n, "The defaults."));
            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteStartObject($"/api/data/{e.Id}");
            w.WriteStartObject("post");
            Operation(w, "create" + Id(e), $"Create {e.Caption}.", tag);
            Body(w, n + "Create");
            Responses(w, ("201", n, "Created."), ("409", "ProblemDetails", "Key conflict."));
            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteStartObject($"/api/data/{e.Id}/{{id}}");
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            w.WriteStartObject("get");
            Operation(w, "get" + Id(e), $"Get {e.Caption} by key.", tag);
            ObjectGetResponses(w, n);
            w.WriteEndObject();
            w.WriteStartObject("patch");
            Operation(w, "update" + Id(e), $"Update {e.Caption} (present members only).", tag);
            Body(w, n + "Update");
            Responses(w, ("200", n, "The updated object."), ("409", "ProblemDetails", "Changed by another user (If-Match)."));
            w.WriteEndObject();
            w.WriteStartObject("delete");
            Operation(w, "delete" + Id(e), $"Delete {e.Caption}.", tag);
            Responses(w, ("204", null, "Deleted."), ("409", "ProblemDetails", "Changed by another user (If-Match)."));
            w.WriteEndObject();
            w.WriteEndObject();

            ExportPath(w, e, tag);
            if (audit.IsAudited(e)) HistoryPath(w, e, tag);
            foreach (var m in e.Members.Where(m => m.File is not null)) FileDownloadPath(w, e, m, tag);
            if (e.Attachments is not null) AttachmentPaths(w, e, tag);
            if (Keel.Runtime.Import.ImportRules.IsImportable(registry, e)) ImportEntityPaths(w, e, tag);
            if (Keel.Runtime.Bulk.BulkRules.IsBulkEditable(registry, e)) BulkEntityPath(w, e, tag);
            if (e.Hierarchy is not null) TreePath(w, e, tag);

            foreach (var c in e.Collections)
            {
                var element = registry.Get(c.ElementEntityId);
                var en = names.Entity(element);
                w.WriteStartObject($"/api/data/{e.Id}/{{id}}/collections/{c.Name}/query");
                w.WriteStartArray("parameters");
                Parameter(w, "id", "path", "string", required: true, format: "uuid");
                w.WriteEndArray();
                w.WriteStartObject("post");
                Operation(w, "query" + Id(e) + c.Name, $"Query the {c.Caption} of a {e.Caption} (readable {element.Caption} elements; rows or groups).", tag);
                Body(w, "QueryRequest");
                Responses(w, ("200", en + "Page", "Rows (or groups when groupBy/aggregates are given)."));
                w.WriteEndObject();
                w.WriteEndObject();
                if (!c.IsManyToMany) continue;
                foreach (var verb in new[] { "link", "unlink" })
                {
                    w.WriteStartObject($"/api/data/{e.Id}/{{id}}/collections/{c.Name}/{verb}");
                    w.WriteStartArray("parameters");
                    Parameter(w, "id", "path", "string", required: true, format: "uuid");
                    w.WriteEndArray();
                    w.WriteStartObject("post");
                    Operation(w, verb + Id(e) + c.Name, $"{(verb == "link" ? "Link" : "Unlink")} {element.Caption} objects {(verb == "link" ? "to" : "from")} a {e.Caption} (Write on the {e.Caption}, Read on every target).", tag);
                    Body(w, "LinkRequest");
                    Responses(w, ("200", "LinkResult", "Number of links added / removed."), ("409", "ProblemDetails", "Changed by another user (If-Match)."));
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
            }
        }
        if (registry.Actions.Count > 0 || registry.AppActions.Count > 0) ActionPath(w, registry);
        FilePaths(w);
        ImportPaths(w);
        ViewPaths(w);
        SecurityPaths(w);
        BrandingPaths(w);
        SettingsPaths(w);
        UserPaths(w);
        AlarmPaths(w);
        AiPaths(w);
        if (registry.Relations.Count > 0) GraphPaths(w);
        ObjectSetPaths(w);
        SchedulePaths(w);
        DashboardPaths(w);
        TimeSeriesPaths(w, registry);
        DashboardQueryPaths(w);
        BusinessTimePaths(w, registry);
        w.WriteEndObject();
    }

    /// <summary>View layers (tenant / role / user diffs), the admin report and saved list view variants.</summary>
    private static void ViewPaths(Utf8JsonWriter w)
    {
        const string tag = "Views";
        w.WriteStartObject("/api/views/report");
        w.WriteStartObject("get");
        Operation(w, "getViewReport", "Skipped view diff ops of the code layers and the tenant's layers (administrators).", tag);
        Responses(w, ("200", "ViewReport", "Issues."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/views/{viewId}/layers/{layer}");
        w.WriteStartArray("parameters");
        Parameter(w, "viewId", "path", "string", required: true);
        Parameter(w, "layer", "path", "string", required: true);
        Parameter(w, "role", "query", "string", required: false);
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "getViewLayer", "A stored view diff layer (tenant / role: administrators; user: the caller's own).", tag);
        Responses(w, ("200", "ViewLayer", "The layer."));
        w.WriteEndObject();
        w.WriteStartObject("put");
        Operation(w, "putViewLayer", "Replace a view diff layer (validated against the lower layers; If-Match version).", tag);
        Body(w, "ViewLayerRequest");
        Responses(w, ("200", "VersionResult", "Saved."), ("409", "ProblemDetails", "Changed by another user (If-Match)."));
        w.WriteEndObject();
        w.WriteStartObject("delete");
        Operation(w, "deleteViewLayer", "Reset a view to its lower layers.", tag);
        Responses(w, ("204", null, "Deleted."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/views/{viewId}/variants");
        w.WriteStartArray("parameters");
        Parameter(w, "viewId", "path", "string", required: true);
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "listViewVariants", "The caller's saved variants of a list view.", tag);
        Responses(w, ("200", "ViewVariantList", "Variants."));
        w.WriteEndObject();
        w.WriteStartObject("post");
        Operation(w, "createViewVariant", "Save a list view variant.", tag);
        Body(w, "ViewVariantRequest");
        Responses(w, ("201", "VersionResult", "Created."), ("409", "ProblemDetails", "Duplicate name."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/views/{viewId}/variants/{id}");
        w.WriteStartArray("parameters");
        Parameter(w, "viewId", "path", "string", required: true);
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("put");
        Operation(w, "updateViewVariant", "Update a saved variant (If-Match version).", tag);
        Body(w, "ViewVariantRequest");
        Responses(w, ("200", "VersionResult", "Saved."), ("409", "ProblemDetails", "Changed by another user or duplicate name."));
        w.WriteEndObject();
        w.WriteStartObject("delete");
        Operation(w, "deleteViewVariant", "Delete a saved variant.", tag);
        Responses(w, ("204", null, "Deleted."), ("409", "ProblemDetails", "Changed by another user (If-Match)."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void ActionPath(Utf8JsonWriter w, ModelRegistry registry)
    {
        w.WriteStartObject("/api/actions/{actionId}");
        w.WriteStartArray("parameters");
        w.WriteStartObject();
        w.WriteString("name", "actionId");
        w.WriteString("in", "path");
        w.WriteBoolean("required", true);
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteStartArray("enum");
        foreach (var a in registry.Actions.Concat(registry.AppActions).OrderBy(a => a.Id, StringComparer.Ordinal)) w.WriteStringValue(a.Id);
        w.WriteEndArray();
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndArray();
        w.WriteStartObject("post");
        Operation(w, "runAction", "Run a server action on the objects 'ids' (one transaction; 400 'errors' / 'invalidIds' on failure). App actions ({Module}.App.{Method}) take no ids and are denied unless a role allows them.", "Actions");
        Body(w, "ActionRequest");
        Responses(w, ("200", "ActionResult", "The action ran and its changes were committed."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static string Id(EntityDescriptor e) => new([.. e.Id.Where(char.IsLetterOrDigit)]);

    private static void Operation(Utf8JsonWriter w, string id, string summary, string tag)
    {
        w.WriteString("operationId", id);
        w.WriteString("summary", summary);
        w.WriteStartArray("tags");
        w.WriteStringValue(tag);
        w.WriteEndArray();
    }

    private static void Body(Utf8JsonWriter w, string schema)
    {
        w.WriteStartObject("requestBody");
        w.WriteBoolean("required", true);
        w.WriteStartObject("content");
        w.WriteStartObject("application/json");
        w.WritePropertyName("schema");
        Ref(w, schema);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>
    /// X-Keel-Locale: the UI locale the user chose. Every endpoint honours it (captions, messages, export headers); without it the
    /// locale claim, then Accept-Language, then Keel:I18n:DefaultLocale decide. Documented once on /api/meta.
    /// </summary>
    private static void LocaleParameter(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", "X-Keel-Locale");
        w.WriteString("in", "header");
        w.WriteBoolean("required", false);
        w.WriteString("description", "UI locale (BCP 47, e.g. tr or tr-TR); overrides the locale claim and Accept-Language on every endpoint.");
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteNumber("maxLength", 35);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void Parameter(Utf8JsonWriter w, string name, string location, string type, bool required, string? format = null)
    {
        w.WriteStartObject();
        w.WriteString("name", name);
        w.WriteString("in", location);
        w.WriteBoolean("required", required);
        w.WriteStartObject("schema");
        w.WriteString("type", type);
        if (format is not null) w.WriteString("format", format);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void Responses(Utf8JsonWriter w, params (string Status, string? Schema, string Description)[] responses)
    {
        w.WriteStartObject("responses");
        foreach (var (status, schema, description) in responses)
        {
            w.WriteStartObject(status);
            w.WriteString("description", description);
            if (schema is not null)
            {
                w.WriteStartObject("content");
                w.WriteStartObject(schema == "ProblemDetails" ? "application/problem+json" : "application/json");
                w.WritePropertyName("schema");
                Ref(w, schema);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        Problems(w);
        w.WriteEndObject();
    }

    private static void Problems(Utf8JsonWriter w)
    {
        foreach (var (status, text) in new[] { ("400", "Invalid request."), ("401", "Not authenticated."), ("403", "Not allowed."), ("404", "Not found or not readable.") })
        {
            w.WriteStartObject(status);
            w.WriteString("description", text);
            w.WriteStartObject("content");
            w.WriteStartObject("application/problem+json");
            w.WritePropertyName("schema");
            Ref(w, "ProblemDetails");
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        }
    }

    internal static void Ref(Utf8JsonWriter w, string schema)
    {
        w.WriteStartObject();
        w.WriteString("$ref", "#/components/schemas/" + schema);
        w.WriteEndObject();
    }
}
