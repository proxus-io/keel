using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Tree entities ([Hierarchy]): the breadcrumb path.</summary>
public static partial class OpenApiEmitter
{
    private static void TreePath(Utf8JsonWriter w, EntityDescriptor e, string tag)
    {
        w.WriteStartObject($"/api/data/{e.Id}/{{id}}/ancestors");
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "ancestors" + Id(e),
            $"Breadcrumb of a {e.Caption}: its readable ancestors (key + display), topmost first, ending at the first unreadable one.", tag);
        Responses(w, ("200", "LookupResult", "Ancestors, root side first."));
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
