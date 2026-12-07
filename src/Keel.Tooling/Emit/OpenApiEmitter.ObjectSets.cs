using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Named object sets: <c>/api/object-sets</c> (CRUD), <c>/{name}/rows</c> and <c>/{name}/count</c>; the <c>inSet</c> criteria node.</summary>
public static partial class OpenApiEmitter
{
    private static void ObjectSetPaths(Utf8JsonWriter w)
    {
        const string tag = "ObjectSets";
        const string security = " Every set is evaluated with the CALLER's permissions (never its creator's): a shared set yields fewer rows to a weaker caller; a set the caller cannot see or evaluate is unknown.";
        w.WriteStartObject("/api/object-sets");
        w.WriteStartObject("get");
        Operation(w, "listObjectSets", "The object sets the caller may see and evaluate: code sets of the modules, the tenant's shared sets and the caller's personal sets; 'entity' keeps those yielding objects of that entity." + security, tag);
        w.WriteStartArray("parameters");
        Parameter(w, "entity", "query", "string", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "ObjectSetList", "The sets and whether the caller may share sets with the tenant."));
        w.WriteEndObject();
        w.WriteStartObject("post");
        Operation(w, "createObjectSet", "Saves a set: personal ('scope':'user', default) or shared ('tenant': organization-settings capability, else 403 keel.forbidden.objectSets). Criteria, traversal and sort are validated with the caller's permissions; a duplicate name is 409. Audited as Keel.ObjectSet.", tag);
        Body(w, "ObjectSetInput");
        Responses(w, ("201", "ObjectSetVersion", "Created."), ("403", "ProblemDetails", "Sharing not allowed."), ("409", "ProblemDetails", "Name already used."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/object-sets/{name}");
        w.WriteStartObject("get");
        Operation(w, "getObjectSet", "One set by name (personal over shared over code); 404 when unknown or not evaluable for the caller." + security, tag);
        w.WriteStartArray("parameters");
        Parameter(w, "name", "path", "string", required: true);
        w.WriteEndArray();
        Responses(w, ("200", "ObjectSet", "The set."), ("404", "ProblemDetails", "Unknown or inaccessible object set."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/object-sets/{id}");
        foreach (var method in new[] { "put", "delete" })
        {
            w.WriteStartObject(method);
            Operation(w, method == "put" ? "updateObjectSet" : "deleteObjectSet",
                (method == "put" ? "Replaces caption, criteria, traversal and sort of a stored set (name, entity and scope never change)." : "Deletes a stored set.")
                + " Personal sets by their owner (another user's is 404), shared sets with the organization-settings capability. If-Match: \"version\" ⇒ 409 when stale. Audited.", tag);
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            if (method == "put") Body(w, "ObjectSetInput");
            if (method == "put") Responses(w, ("200", "ObjectSetVersion", "Saved."), ("404", "ProblemDetails", "Not found."), ("409", "ProblemDetails", "Changed since that version."));
            else Responses(w, ("204", null, "Deleted."), ("404", "ProblemDetails", "Not found."), ("409", "ProblemDetails", "Changed since that version."));
            w.WriteEndObject();
        }
        w.WriteEndObject();

        w.WriteStartObject("/api/object-sets/{name}/rows");
        w.WriteStartObject("post");
        Operation(w, "objectSetRows", "The objects of a set through the list query path (filter ANDed, select, sort — default the set's —, keyset paging, groupBy / aggregates)." + security, tag);
        w.WriteStartArray("parameters");
        Parameter(w, "name", "path", "string", required: true);
        w.WriteEndArray();
        Body(w, "QueryRequest");
        Responses(w, ("200", null, "Rows (or groups), like POST /api/data/{entityId}/query."), ("404", "ProblemDetails", "Unknown or inaccessible object set."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/object-sets/{name}/count");
        w.WriteStartObject("get");
        Operation(w, "objectSetCount", "The number of objects of a set the caller may read." + security, tag);
        w.WriteStartArray("parameters");
        Parameter(w, "name", "path", "string", required: true);
        w.WriteEndArray();
        Responses(w, ("200", "ObjectSetCount", "The count."), ("404", "ProblemDetails", "Unknown or inaccessible object set."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void ObjectSetSchemas(Utf8JsonWriter w)
    {
        const string body = "\"criteria\":{\"oneOf\":[{\"$ref\":\"#/components/schemas/Criteria\"},{\"type\":\"null\"}]},\"traverse\":{\"type\":\"array\",\"maxItems\":2,\"items\":{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"relation\"],\"properties\":{\"relation\":{\"type\":\"string\",\"description\":\"Relation end name (meta 'relations').\"},\"direction\":{\"enum\":[\"out\",\"in\"]}}}},\"sort\":{\"type\":\"array\",\"maxItems\":4,\"items\":{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"field\"],\"properties\":{\"field\":{\"type\":\"string\"},\"desc\":{\"type\":\"boolean\"}}}},\"captions\":{\"type\":\"object\",\"maxProperties\":8,\"additionalProperties\":{\"type\":\"string\",\"maxLength\":200}}";
        Schema(w, "ObjectSetInput", "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"name\":{\"type\":\"string\",\"pattern\":\"^[A-Za-z][A-Za-z0-9_.-]{0,79}$\"},\"caption\":{\"type\":\"string\",\"maxLength\":200},\"entity\":{\"type\":\"string\"},\"scope\":{\"enum\":[\"user\",\"tenant\"]}," + body + "}}");
        Schema(w, "ObjectSet", "{\"type\":\"object\",\"required\":[\"name\",\"caption\",\"entity\",\"targetEntity\",\"scope\",\"canEdit\",\"version\"],\"properties\":{\"id\":{\"type\":[\"string\",\"null\"],\"format\":\"uuid\"},\"name\":{\"type\":\"string\"},\"caption\":{\"type\":\"string\"},\"defaultCaption\":{\"type\":\"string\"},\"entity\":{\"type\":\"string\",\"description\":\"Entity the criteria applies to.\"},\"targetEntity\":{\"type\":\"string\",\"description\":\"Entity of the set's objects.\"},\"targetCaption\":{\"type\":\"string\"},\"scope\":{\"enum\":[\"code\",\"tenant\",\"user\"]},\"ownerId\":{\"type\":[\"string\",\"null\"],\"format\":\"uuid\"},\"ownerName\":{\"type\":[\"string\",\"null\"]},\"mine\":{\"type\":\"boolean\"},\"canEdit\":{\"type\":\"boolean\"},\"createdAt\":{\"type\":[\"string\",\"null\"],\"format\":\"date-time\"},\"updatedAt\":{\"type\":[\"string\",\"null\"],\"format\":\"date-time\"},\"version\":{\"type\":\"integer\"}," + body + "}}");
        Schema(w, "ObjectSetList", """{"type":"object","required":["sets","canShare"],"properties":{"sets":{"type":"array","items":{"$ref":"#/components/schemas/ObjectSet"}},"canShare":{"type":"boolean"}}}""");
        Schema(w, "ObjectSetVersion", """{"type":"object","required":["id","name","version"],"properties":{"id":{"type":"string","format":"uuid"},"name":{"type":"string"},"version":{"type":"integer"}}}""");
        Schema(w, "ObjectSetCount", """{"type":"object","required":["count"],"properties":{"count":{"type":"integer"}}}""");
    }
}
