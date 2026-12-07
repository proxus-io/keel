using Keel.Tooling.Emit;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Tests;

/// <summary>The emitted OpenAPI document (Keel.Tooling) and the mapped endpoints (Keel.AspNetCore) describe the same API.</summary>
public sealed class OpenApiContractTests(ApiFixture api)
{
    [Fact]
    public void EveryDocumentedOperation_IsMapped()
    {
        var mapped = api.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(m => m + " " + e.RoutePattern.RawText))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(OpenApiEmitter.Emit(ApiFixture.Registry, "t", "1"));
        var documented = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in doc.RootElement.GetProperty("paths").EnumerateObject())
        {
            var segments = path.Name.Split('/');
            if (segments.Length > 3 && segments[2] is "data" or "telemetry") segments[3] = "{entityId}";
            if (segments.Length > 6 && segments[5] == "collections") segments[6] = "{name}";   // one documented path per collection
            if (segments.Length > 6 && segments[5] == "files") segments[6] = "{member}";       // one documented path per file member
            if (segments.Length == 6 && segments[4] == "candidates") segments[5] = "{member}"; // one documented path per reference member
            var template = string.Join('/', segments);
            foreach (var operation in path.Value.EnumerateObject().Where(o => o.Name is "get" or "post" or "put" or "patch" or "delete"))
                documented.Add(operation.Name.ToUpperInvariant() + " " + template);
        }
        Assert.Empty(documented.Except(mapped));
        Assert.Empty(mapped.Where(m => m.Contains("/api/", StringComparison.Ordinal)).Except(documented));
    }
}
