using Keel.AspNetCore;
using Keel.Metadata;
using Keel.Runtime.Semantic;

namespace DemoCenter.Host;

/// <summary>
/// Demo page of feature <c>model.semantics</c>: <c>GET /api/demo/semantic/{shacl|skos|ttl}</c> returns the same schema exports as
/// <c>keel emit shacl|skos|ttl</c> (system scope, schema only, no data) as <c>text/turtle</c>, built once. Development only (mapped by
/// <see cref="DemoEndpoints"/>), authenticated like the API; the per-caller JSON-LD comes from the real <c>/api/semantic/context</c> and
/// <c>Accept: application/ld+json</c> endpoints.
/// </summary>
internal static class DemoSemanticEndpoints
{
    public static void Map(WebApplication app)
    {
        var registry = app.Services.GetRequiredService<ModelRegistry>();
        var vocabulary = new SemanticVocabulary(registry, app.Services.GetRequiredService<KeelOptions>().Semantic.VocabularyIri);
        var labels = SemanticLabels.For(registry);
        var exports = new Lazy<IReadOnlyDictionary<string, string>>(() => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["shacl"] = SemanticExports.Shacl(vocabulary, labels),
            ["skos"] = SemanticExports.Skos(vocabulary, labels),
            ["ttl"] = RdfSchemaWriter.Write(vocabulary, labels),
        });
        app.MapGet("/api/demo/semantic/{kind}", async http =>
        {
            if (http.Request.RouteValues["kind"] is not string kind || !exports.Value.TryGetValue(kind, out var text))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            http.Response.ContentType = "text/turtle; charset=utf-8";
            http.Response.Headers.CacheControl = "no-store";
            await http.Response.WriteAsync(text, http.RequestAborted);
        }).RequireAuthorization();
    }
}
