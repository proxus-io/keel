using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace Keel.AspNetCore.Tests;

public static class Http
{
    public static Task<HttpResponseMessage> PostJson(this HttpClient client, string url, string json) =>
        client.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    public static Task<HttpResponseMessage> PatchJson(this HttpClient client, string url, string json) =>
        client.PatchAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    public static async Task<JsonElement> Json(this HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Asserts a problem-details response and returns its <c>detail</c>.</summary>
    public static async Task<string> Problem(this HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(text);
        Assert.Equal((int)expected, doc.RootElement.GetProperty("status").GetInt32());
        return doc.RootElement.GetProperty("detail").GetString()!;
    }

    public static string Q(this string s) => s.Replace('\'', '"');

    public static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);
}

/// <summary>Per-test data: a fresh tenant with a manager client, a category and products owned by the given users.</summary>
public sealed class Tenant(ApiFixture api)
{
    public Guid Id { get; } = Guid.CreateVersion7();
    public Guid ManagerId { get; } = Guid.CreateVersion7();
    public HttpClient Manager => api.Client(ManagerId, Id, SampleRoles.Manager);
    public HttpClient As(Guid user, params string[] roles) => api.Client(user, Id, roles);

    public async Task<Guid> CategoryAsync(string name)
    {
        var json = await (await Manager.PostJson($"/api/data/{Category.EntityId}", $$"""{"name":"{{name}}","code":"C"}""")).Json(HttpStatusCode.Created);
        return json.GetProperty("Id").GetGuid();
    }

    public async Task<Guid> ProductAsync(string name, Guid owner, decimal price = 10m, decimal cost = 4m, Guid? category = null)
    {
        var categoryJson = category is { } c ? $",\"categoryId\":\"{c}\"" : "";
        var body = $$"""{"name":"{{name}}","sku":"{{name}}-sku","price":{{price.ToString(CultureInfo.InvariantCulture)}},"cost":{{cost.ToString(CultureInfo.InvariantCulture)}},"ownerId":"{{owner}}"{{categoryJson}}}""";
        var json = await (await Manager.PostJson($"/api/data/{Product.EntityId}", body)).Json(HttpStatusCode.Created);
        return json.GetProperty("Id").GetGuid();
    }
}
