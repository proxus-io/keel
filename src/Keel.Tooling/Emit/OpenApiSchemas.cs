using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;

namespace Keel.Tooling.Emit;

/// <summary>JSON Schema 2020-12 components of the Keel OpenAPI document (generic wire contracts and per-entity schemas).</summary>
internal static class OpenApiSchemas
{
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, ModelNames names)
    {
        w.WriteStartObject("schemas");
        Generic(w);
        foreach (var e in registry.Entities.OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            var n = names.Entity(e);
            Row(w, registry, names, e, n);
            w.WriteStartObject(n + "Page");
            w.WriteString("type", "object");
            Required(w, "rows", "next");
            w.WriteStartObject("properties");
            w.WriteStartObject("rows");
            w.WriteString("type", "array");
            w.WritePropertyName("items");
            OpenApiEmitter.Ref(w, n);
            w.WriteEndObject();
            Nullable(w, "next", "string");
            w.WriteEndObject();
            w.WriteEndObject();
            Payload(w, registry, names, e, n + "Create", create: true);
            if (e.Kind == EntityKind.Entity) Payload(w, registry, names, e, n + "Update", create: false);
        }
        foreach (var p in registry.ParametersObjects.OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            w.WriteStartObject(names.Entity(p));
            w.WriteString("type", "object");
            w.WriteString("description", p.Caption + " (action parameters; members not sent keep their defaults).");
            w.WriteBoolean("additionalProperties", false);
            w.WriteStartObject("properties");
            foreach (var m in p.Members) Member(w, names, p, m, m.Name, m.IsNullable);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static void Row(Utf8JsonWriter w, ModelRegistry registry, ModelNames names, EntityDescriptor e, string name)
    {
        w.WriteStartObject(name);
        w.WriteString("type", "object");
        w.WriteString("description", e.Caption + " (members the caller cannot read are omitted).");
        if (e.Key is { } key) Required(w, key.Name);
        w.WriteStartObject("properties");
        foreach (var m in e.Members)
        {
            Member(w, names, e, m, m.Name, m.IsNullable);
            if (m.ReferenceEntityId is { } targetId)
            {
                var target = registry.Get(targetId);
                Member(w, names, target, target.Display, FieldResolver.ReferenceName(m) + "." + target.Display.Name, nullable: true);
            }
        }
        if (e.Kind == EntityKind.Entity)
        {
            foreach (var (property, what) in new[] { (SqlCompiler.CanWriteColumn, "update"), (SqlCompiler.CanDeleteColumn, "delete") })
            {
                w.WriteStartObject(property);
                w.WriteString("type", "boolean");
                w.WriteString("description", $"Get by key only: whether the caller may {what} this object (object-level permissions).");
                w.WriteEndObject();
            }
            foreach (var c in e.Calculated)
            {
                w.WriteStartObject(c.Name);
                w.WriteString("title", c.Caption);
                w.WriteBoolean("readOnly", true);
                w.WriteString("description", "Calculated (not stored): get by key, /new and write results; omitted unless all of "
                    + string.Join(", ", c.DependsOn) + " are readable.");
                w.WriteEndObject();
            }
            Raw(w, SqlCompiler.VersionColumn, """{"type":"string","description":"Row version (get by key and write results): send it back as If-Match on PATCH / DELETE / single-object actions / link / unlink; a mismatch is 409 with code 'concurrency'."}""");
            if (e.Collections.Count > 0)
                Raw(w, "$counts", """{"type":"object","additionalProperties":{"type":"integer"},"description":"Get by key only: number of readable elements per collection (collections whose element entity the caller can read)."}""");
            if (registry.ActionsOf(e.Id).Any())
                Raw(w, "$actions", """{"type":"array","items":{"type":"string"},"description":"Get by key only: ids of the actions the caller may run on this object."}""");
        }
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>Create/update payloads with the same rules as the server's body reader (see TypeScriptEmitter).</summary>
    private static void Payload(Utf8JsonWriter w, ModelRegistry registry, ModelNames names, EntityDescriptor e, string name, bool create)
    {
        var members = e.Members.Where(m => create ? !m.ReadOnly || m.IsKey : !m.ReadOnly && !m.IsKey).ToList();
        w.WriteStartObject(name);
        w.WriteString("type", "object");
        w.WriteBoolean("additionalProperties", false);
        if (create)
        {
            // Entities with entity logic: OnCreated may supply non-[Required] members (the server validates the object on commit).
            var hasLogic = registry.LogicOf(e.Id).Count > 0;
            var required = members.Where(m => !m.IsKey && !m.IsNullable && (m.IsRequired || (!hasLogic && m.DataType is DataType.String
                or DataType.Guid or DataType.DateTime or DataType.Date or DataType.Json))).Select(m => m.Name).ToArray();
            if (required.Length > 0) Required(w, required);
        }
        w.WriteStartObject("properties");
        foreach (var m in members) Member(w, names, e, m, m.Name, m.IsNullable);
        foreach (var c in e.Collections.Where(c => c.IsAggregated))
            Raw(w, c.Name, $$"""{"type":"array","maxItems":1000,"items":{"type":"object"},"description":"Aggregated '{{c.Caption}}' ({{c.ElementEntityId}}), saved with this object: new elements without Id, changed elements {Id, ..members}, deleted elements {Id, \"$delete\": true}. Errors are keyed '{{c.Name}}[i].Member'."}""");
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void Member(Utf8JsonWriter w, ModelNames names, EntityDescriptor e, MemberDescriptor m, string property, bool nullable)
    {
        w.WriteStartObject(property);
        var (type, format) = m.DataType switch
        {
            DataType.String => ("string", null),
            DataType.Int32 => ("integer", "int32"),
            DataType.Int64 => ("integer", "int64"),
            DataType.Decimal => ("number", "decimal"),
            DataType.Double => ("number", "double"),
            DataType.Boolean => ("boolean", null),
            DataType.Guid => ("string", "uuid"),
            DataType.DateTime => ("string", "date-time"),
            DataType.Date => ("string", "date"),
            DataType.Enum => ("integer", "int32"),
            _ => ((string?)null, (string?)null),
        };
        if (type is not null)
        {
            if (nullable)
            {
                w.WriteStartArray("type");
                w.WriteStringValue(type);
                w.WriteStringValue("null");
                w.WriteEndArray();
            }
            else
            {
                w.WriteString("type", type);
            }
            if (format is not null) w.WriteString("format", format);
        }
        w.WriteString("title", m.Caption);
        if (m.MaxLength is { } max) w.WriteNumber("maxLength", max);
        if (m.RangeMin is { } min) w.WriteNumber("minimum", min);
        if (m.RangeMax is { } rmax) w.WriteNumber("maximum", rmax);
        if (m.ReadOnly) w.WriteBoolean("readOnly", true);
        if (m.DataType == DataType.Enum)
        {
            w.WriteStartArray("enum");
            foreach (var v in m.EnumValues) w.WriteNumberValue(v.Value);
            if (nullable) w.WriteNullValue();
            w.WriteEndArray();
            w.WriteString("x-enum-name", names.Enum(e, m));
            w.WriteStartArray("x-enum-varnames");
            foreach (var v in m.EnumValues) w.WriteStringValue(v.Name);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void Generic(Utf8JsonWriter w)
    {
        Raw(w, "ProblemDetails", """{"type":"object","properties":{"type":{"type":"string"},"title":{"type":"string"},"status":{"type":"integer"},"detail":{"type":"string"},"instance":{"type":"string"},"errors":{"type":"object","description":"Validation errors: member name → messages; \"\" = object-level.","additionalProperties":{"type":"array","items":{"type":"string"}}},"invalidIds":{"type":"array","items":{"type":"string","format":"uuid"},"description":"Actions: targets failing the TargetCriteria."},"code":{"type":"string","description":"Stable message code (e.g. keel.validation.required); texts are translated, codes are not."},"errorCodes":{"type":"object","description":"Validation: member name → message codes, parallel to errors.","additionalProperties":{"type":"array","items":{"type":"string"}}}}}""");
        Raw(w, "ActionRequest", """{"type":"object","additionalProperties":false,"properties":{"ids":{"type":"array","maxItems":1000,"items":{"type":"string","format":"uuid"}},"parameters":{"type":"object","description":"Popup: the parameters object; single choice: {\"value\": choice}."},"reason":{"type":["string","null"],"maxLength":500,"description":"Audit reason of the action (wins over the reason header); required for state machine transitions with requireReason."}}}""");
        Raw(w, "ActionResult", """{"type":"object","required":["refresh","affected"],"properties":{"message":{"type":["string","null"]},"refresh":{"type":"boolean"},"affected":{"type":"integer"},"navigateTo":{"type":["object","null"],"properties":{"entityId":{"type":"string"},"id":{"type":"string","format":"uuid"}}}}}""");
        Raw(w, "ModelMetadata", """{"type":"object","description":"Model metadata (see keel.model.g.json), trimmed to the caller's permissions.","additionalProperties":true}""");
        Raw(w, "Operand", """{"type":["string","number","boolean","null"]}""");
        Raw(w, "Variable", """{"type":"object","required":["var"],"additionalProperties":false,"properties":{"var":{"enum":["currentUserId","currentTenantId","now","today"]}}}""");
        Raw(w, "Criteria", """
            {"oneOf":[
              {"type":"object","required":["and"],"additionalProperties":false,"properties":{"and":{"type":"array","items":{"$ref":"#/components/schemas/Criteria"}}}},
              {"type":"object","required":["or"],"additionalProperties":false,"properties":{"or":{"type":"array","items":{"$ref":"#/components/schemas/Criteria"}}}},
              {"type":"object","required":["not"],"additionalProperties":false,"properties":{"not":{"$ref":"#/components/schemas/Criteria"}}},
              {"type":"object","required":["const"],"additionalProperties":false,"properties":{"const":{"type":"boolean"}}},
              {"type":"object","required":["field","op"],"additionalProperties":false,"properties":{
                "field":{"type":"string","description":"Member name or one reference hop (\"Category.Name\")."},
                "op":{"enum":["eq","ne","lt","le","gt","ge","contains","startsWith","endsWith","in","between","isNull","isNotNull"]},
                "value":{"$ref":"#/components/schemas/Operand"},
                "var":{"enum":["currentUserId","currentTenantId","now","today"]},
                "values":{"type":"array","maxItems":1000,"items":{"oneOf":[{"$ref":"#/components/schemas/Operand"},{"$ref":"#/components/schemas/Variable"}]}},
                "low":{"oneOf":[{"$ref":"#/components/schemas/Operand"},{"$ref":"#/components/schemas/Variable"}]},
                "high":{"oneOf":[{"$ref":"#/components/schemas/Operand"},{"$ref":"#/components/schemas/Variable"}]}}},
              {"type":"object","required":["op"],"additionalProperties":false,"description":"Tree entities: the row (or the object of a reference 'field') relative to node 'value' or to every node matching 'where'.","properties":{
                "field":{"type":"string","description":"Optional reference member to a tree entity; absent = the row itself."},
                "op":{"enum":["isDescendantOf","isAncestorOf","isChildOf"]},
                "value":{"type":"string","format":"uuid"},
                "where":{"$ref":"#/components/schemas/Criteria"},
                "orSelf":{"type":"boolean"}}},
              {"type":"object","required":["relation","op"],"additionalProperties":false,"description":"Relations: some ('any') or no ('none') related object the caller may read matches 'where' (criteria of the related entity). At most 2 relation nodes nested.","properties":{
                "relation":{"type":"string","description":"Relation end name on the row's entity (meta 'relations')."},
                "op":{"enum":["any","none"]},
                "where":{"$ref":"#/components/schemas/Criteria"},
                "depth":{"type":"integer","minimum":1,"maximum":2,"description":"2 only for transitive (self) relations."}}},
              {"type":"object","required":["field","op","period"],"additionalProperties":false,"description":"Relative calendar period, resolved per request into half-open local days in the anchor zone (the caller's viewer zone; system sessions: the organization's) with the caller's week start. 'days' is required exactly for lastNDays (includes today) and nextNDays (from tomorrow).","properties":{
                "field":{"type":"string","description":"A date or date-time member (or one reference hop)."},
                "op":{"const":"inPeriod"},
                "period":{"enum":["today","yesterday","tomorrow","thisWeek","lastWeek","nextWeek","thisMonth","lastMonth","thisQuarter","lastQuarter","thisYear","lastYear","lastNDays","nextNDays","thisShift","lastShift","productionDay","lastProductionDay"]},
                "days":{"type":"integer","minimum":1,"maximum":3660}}},
              {"type":"object","required":["inSet"],"additionalProperties":false,"description":"Named object set (/api/object-sets), resolved and evaluated with the caller's permissions; only in the top-level and / or / not structure.","properties":{
                "inSet":{"type":"string","maxLength":80}}}
            ]}
            """);
        Raw(w, "QueryRequest", """
            {"type":"object","additionalProperties":false,"properties":{
              "filter":{"$ref":"#/components/schemas/Criteria"},
              "sort":{"type":"array","maxItems":16,"items":{"type":"object","required":["field"],"additionalProperties":false,"properties":{"field":{"type":"string"},"desc":{"type":"boolean"}}}},
              "select":{"type":"array","maxItems":256,"items":{"type":"string"}},
              "groupBy":{"type":"string"},
              "aggregates":{"type":"array","maxItems":32,"items":{"type":"object","required":["field","fn"],"additionalProperties":false,"properties":{"field":{"type":"string"},"fn":{"enum":["count","sum","min","max","avg"]}}}},
              "take":{"type":"integer","minimum":1,"maximum":1000,"default":100},
              "after":{"type":"string","description":"Opaque keyset cursor ('next' of the previous page)."},
              "from":{"type":"string","format":"date-time","description":"Telemetry: inclusive lower time bound (required)."},
              "to":{"type":"string","format":"date-time","description":"Telemetry: exclusive upper time bound (required)."},
              "tree":{"type":"object","additionalProperties":false,"description":"Tree entities: one level (children of 'parent', or the visible roots); rows carry '$hasChildren'.","properties":{"parent":{"type":["string","null"],"format":"uuid"}}},
              "timeZone":{"type":"string","maxLength":64,"description":"Anchor zone (IANA) of relative dates in 'filter' (today, inPeriod) for this request; default the caller's viewer zone. Pins the zone: wins over zoneMode."},
              "zoneMode":{"type":"string","enum":["business","viewer","tenant","utc"],"description":"Entities with a business zone: business (default) cuts relative dates per row in the row's site zone and calendar; viewer / tenant / utc anchor them in one zone."}}}
            """);
        Raw(w, "GroupResult", """
            {"type":"object","required":["groups","truncated"],"properties":{
              "groups":{"type":"array","items":{"type":"object","required":["count","aggregates"],"properties":{
                "key":{},"count":{"type":"integer","format":"int64"},"aggregates":{"type":"object","additionalProperties":{}}}}},
              "truncated":{"type":"boolean"}}}
            """);
        Raw(w, "LookupResult", """{"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"type":"object","additionalProperties":{}}},"next":{"type":["string","null"]}}}""");
        Raw(w, "CandidatesRequest", """{"type":"object","additionalProperties":false,"properties":{"this":{"type":"object","maxProperties":32,"additionalProperties":{"type":["string","number","boolean","null"]},"description":"Current values of the data source parameters (meta dataSource.dependsOn)."},"query":{"$ref":"#/components/schemas/QueryRequest"}}}""");
        Raw(w, "IngestResult", """{"type":"object","required":["rows"],"properties":{"rows":{"type":"integer"}}}""");
        Raw(w, "LinkRequest", """{"type":"object","additionalProperties":false,"required":["ids"],"properties":{"ids":{"type":"array","minItems":1,"maxItems":1000,"uniqueItems":true,"items":{"type":"string","format":"uuid"}}}}""");
        Raw(w, "UploadedFile", """{"type":"object","required":["id","fileName","contentType","size","sha256"],"properties":{"id":{"type":"string","format":"uuid","description":"Save it in the [File] member to attach the file."},"fileName":{"type":"string"},"contentType":{"type":"string","description":"Sniffed from the file's bytes."},"size":{"type":"integer","format":"int64"},"sha256":{"type":"string","description":"Hex SHA-256 of the bytes."}}}""");
        Raw(w, "AttachmentItem", """{"type":"object","required":["id","fileName","contentType","size","sha256","createdAt","createdBy"],"properties":{"id":{"type":"string","format":"uuid"},"fileName":{"type":"string"},"contentType":{"type":"string","description":"Sniffed from the file's bytes."},"size":{"type":"integer","format":"int64"},"sha256":{"type":"string"},"createdAt":{"type":"string","format":"date-time"},"createdBy":{"type":"object","required":["id","name"],"properties":{"id":{"type":"string","format":"uuid"},"name":{"type":"string"}}}}}""");
        Raw(w, "AttachmentList", """{"type":"object","required":["items","canChange","maxBytes","maxCount","accept"],"properties":{"items":{"type":"array","items":{"$ref":"#/components/schemas/AttachmentItem"}},"canChange":{"type":"boolean","description":"The caller may add / remove attachments of this object."},"maxBytes":{"type":"integer","format":"int64"},"maxCount":{"type":"integer"},"accept":{"type":"array","items":{"type":"string"}}}}""");
        Raw(w, "HistoryResult", """{"type":"object","required":["entries","references","next"],"properties":{"entries":{"type":"array","items":{"$ref":"#/components/schemas/HistoryEntry"}},"references":{"type":"object","description":"Captions of referenced and linked objects the caller can read: entity id → (key → display).","additionalProperties":{"type":"object","additionalProperties":{"type":["string","null"]}}},"next":{"type":["string","null"],"description":"Cursor of the next (older) page: pass as 'before'."}}}""");
        Raw(w, "HistoryEntry", """{"type":"object","required":["id","at","op","user","entityId","objectId","changes"],"properties":{"id":{"type":"string","format":"uuid"},"at":{"type":"string","format":"date-time"},"op":{"type":"string","enum":["create","update","delete","link","unlink","action"]},"user":{"type":"object","properties":{"id":{"type":"string","format":"uuid"},"name":{"type":"string"}}},"reason":{"type":["string","null"]},"traceId":{"type":["string","null"]},"action":{"type":["string","null"]},"entityId":{"type":"string","description":"The entity of the changed object (the object itself or one of its aggregated parts)."},"objectId":{"type":"string","format":"uuid"},"changes":{"type":"array","items":{"type":"object","properties":{"member":{"type":"string"},"old":{},"new":{},"masked":{"type":"boolean","description":"Sensitive member: the value is hidden."},"collection":{"type":"string"},"ids":{"type":"array","items":{"type":"string","format":"uuid"}}}}}}}""");
        Raw(w, "LinkResult", """{"type":"object","required":["affected"],"properties":{"affected":{"type":"integer"}}}""");
        Raw(w, "ViewOp", """{"type":"object","required":["op"],"properties":{"op":{"type":"string","enum":["insertAfter","insertFirst","move","remove","replace","setProp"]},"id":{"type":"string"},"anchor":{"type":"string"},"parent":{"type":["string","null"]},"after":{"type":["string","null"]},"node":{"type":"object"},"prop":{"type":"string"},"value":{}}}""");
        Raw(w, "ViewLayerRequest", """{"type":"object","additionalProperties":false,"required":["ops"],"properties":{"ops":{"type":"array","maxItems":500,"items":{"$ref":"#/components/schemas/ViewOp"}}}}""");
        Raw(w, "ViewLayer", """{"type":"object","required":["viewId","layer","scope","ops","version"],"properties":{"viewId":{"type":"string"},"layer":{"type":"string","enum":["tenant","role","user"]},"scope":{"type":"string"},"ops":{"type":"array","items":{"$ref":"#/components/schemas/ViewOp"}},"version":{"type":"integer"}}}""");
        Raw(w, "VersionResult", """{"type":"object","required":["version"],"properties":{"id":{"type":"string","format":"uuid"},"version":{"type":"integer"}}}""");
        Raw(w, "ViewVariantRequest", """{"type":"object","additionalProperties":false,"required":["name","state"],"properties":{"name":{"type":"string","minLength":1,"maxLength":100},"isDefault":{"type":"boolean"},"state":{"type":"object","required":["v"],"properties":{"v":{"const":1},"filter":{},"search":{"type":"string"},"sort":{"type":"array","items":{"type":"object","properties":{"field":{"type":"string"},"desc":{"type":"boolean"}}}},"groupBy":{"type":["string","null"]},"columns":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string"},"visible":{"type":"boolean"},"width":{"type":"integer","minimum":40,"maximum":1000},"pin":{"enum":["left","right"]}}}},"columnFilters":{"type":"object"},"advancedFilter":{"type":"object"},"totals":{"type":"array","maxItems":32,"items":{"type":"object","required":["field","fn"],"properties":{"field":{"type":"string"},"fn":{"enum":["count","sum","min","max","avg"]}}}}}}}}""");
        Raw(w, "ViewVariant", """{"type":"object","required":["id","name","isDefault","state","version"],"properties":{"id":{"type":"string","format":"uuid"},"name":{"type":"string"},"isDefault":{"type":"boolean"},"state":{"type":"object"},"version":{"type":"integer"}}}""");
        Raw(w, "ViewVariantList", """{"type":"array","items":{"$ref":"#/components/schemas/ViewVariant"}}""");
        Raw(w, "ViewReport", """{"type":"object","required":["issues"],"properties":{"issues":{"type":"array","items":{"type":"object","properties":{"layer":{"type":"string"},"scope":{"type":"string"},"viewId":{"type":"string"},"opIndex":{"type":"integer"},"op":{"type":"string"},"code":{"type":"string"},"message":{"type":"string"}}}}}}""");
        OpenApiEmitter.SecuritySchemas(w);
        OpenApiEmitter.BrandingSchemas(w);
        OpenApiEmitter.AlarmSchemas(w);
        OpenApiEmitter.ImportSchemas(w);
        OpenApiEmitter.BulkSchemas(w);
        OpenApiEmitter.SeriesSchemas(w);
        OpenApiEmitter.SettingsSchemas(w);
        OpenApiEmitter.UserSchemas(w);
        OpenApiEmitter.LiveSchemas(w);
        OpenApiEmitter.AiSchemas(w);
        OpenApiEmitter.GraphSchemas(w);
        OpenApiEmitter.ObjectSetSchemas(w);
        OpenApiEmitter.ScheduleSchemas(w);
        OpenApiEmitter.DashboardSchemas(w);
        OpenApiEmitter.TimeSeriesSchemas(w);
        OpenApiEmitter.DashboardQuerySchemas(w);
        OpenApiEmitter.BusinessTimeSchemas(w);
    }

    private static void Raw(Utf8JsonWriter w, string name, string json)
    {
        w.WritePropertyName(name);
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.WriteTo(w);
    }

    private static void Required(Utf8JsonWriter w, params string[] names)
    {
        w.WriteStartArray("required");
        foreach (var n in names) w.WriteStringValue(n);
        w.WriteEndArray();
    }

    private static void Nullable(Utf8JsonWriter w, string property, string type)
    {
        w.WriteStartObject(property);
        w.WriteStartArray("type");
        w.WriteStringValue(type);
        w.WriteStringValue("null");
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
