using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Reference members: lookup candidates under the member's data source criteria.</summary>
public static partial class OpenApiEmitter
{
    private static void CandidatesPath(Utf8JsonWriter w, EntityDescriptor e, MemberDescriptor m, string pageSchema, string tag)
    {
        w.WriteStartObject($"/api/data/{e.Id}/candidates/{m.Name}");
        w.WriteStartObject("post");
        Operation(w, "candidates" + Id(e) + m.Name,
            $"Objects {e.Caption}.{m.Name} may reference (rows of the target; the data source criteria bound to 'this' values is applied).", tag);
        Body(w, "CandidatesRequest");
        Responses(w, ("200", pageSchema, "Rows of the target entity (keyset paging)."));
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
