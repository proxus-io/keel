using System.Globalization;
using System.Text;

namespace Keel.Integration.Tests;

public static class Http
{
    public const string UnknownField = "Unknown or inaccessible field '{0}'.";

    public static string DataUrl(string entity, Guid? id = null) => $"/api/data/{entity}" + (id is { } g ? "/" + g : "");
    public static string QueryUrl(string entity) => $"/api/data/{entity}/query";
    public static string LookupUrl(string entity, string? search = null, int take = 50) =>
        $"/api/data/{entity}/lookup?take={take}" + (search is null ? "" : "&search=" + Uri.EscapeDataString(search));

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

    /// <summary>Asserts a problem-details response with <paramref name="expected"/> status and returns its <c>detail</c>.</summary>
    public static async Task<string> Problem(this HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(text);
        Assert.Equal((int)expected, doc.RootElement.GetProperty("status").GetInt32());
        return doc.RootElement.GetProperty("detail").GetString()!;
    }

    /// <summary>All rows of a (non-grouped) query, following <c>next</c> cursors.</summary>
    public static async Task<List<JsonElement>> AllRows(this HttpClient client, string entity, string body = "{}")
    {
        var rows = new List<JsonElement>();
        string? next = null;
        do
        {
            var request = next is null ? body : WithAfter(body, next);
            var page = await (await client.PostJson(QueryUrl(entity), request)).Json();
            rows.AddRange(page.GetProperty("rows").EnumerateArray());
            next = page.GetProperty("next").ValueKind == JsonValueKind.String ? page.GetProperty("next").GetString() : null;
        } while (next is not null);
        return rows;
    }

    /// <summary>Adds <c>"after":cursor</c> to a JSON object request body.</summary>
    public static string WithAfter(string body, string cursor)
    {
        var trimmed = body.Trim();
        var head = trimmed[..trimmed.LastIndexOf('}')].TrimEnd();
        return head + (head.EndsWith('{') ? "" : ",") + $"\"after\":\"{cursor}\"}}";
    }

    public static async Task<HashSet<Guid>> Ids(this HttpClient client, string entity, string body = "{}") =>
        [.. (await client.AllRows(entity, body)).Select(r => r.GetProperty("Id").GetGuid())];

    public static List<JsonElement> Groups(this JsonElement result) => [.. result.GetProperty("groups").EnumerateArray()];

    public static string Inv(decimal d) => d.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A fresh tenant (no seeded data) with a manager and helpers to create categories and products through the API.</summary>
public sealed class Tenant(KeelStack stack)
{
    public Guid Id { get; } = Guid.CreateVersion7();
    public Guid ManagerId { get; } = Guid.CreateVersion7();
    public HttpClient Manager => stack.Client(ManagerId, Id, SampleRoles.Manager);
    public HttpClient As(Guid user, params string[] roles) => stack.Client(user, Id, roles);

    public async Task<Guid> CategoryAsync(string name, string? code = null)
    {
        var codeJson = code is null ? "" : $",\"code\":\"{code}\"";
        var json = await (await Manager.PostJson(Http.DataUrl(Category.EntityId), $$"""{"name":"{{name}}"{{codeJson}}}""")).Json(HttpStatusCode.Created);
        return json.GetProperty("Id").GetGuid();
    }

    public async Task<Guid> ProductAsync(string name, Guid owner, decimal price = 10m, decimal cost = 4m, Guid? category = null, int stock = 0)
    {
        var categoryJson = category is { } c ? $",\"categoryId\":\"{c}\"" : "";
        var body = $$"""{"name":"{{name}}","sku":"{{name}}-sku","price":{{Http.Inv(price)}},"cost":{{Http.Inv(cost)}},"stock":{{stock}},"ownerId":"{{owner}}"{{categoryJson}}}""";
        var json = await (await Manager.PostJson(Http.DataUrl(Product.EntityId), body)).Json(HttpStatusCode.Created);
        return json.GetProperty("Id").GetGuid();
    }

    public async Task<JsonElement> GetAsync(string entity, Guid id) => await (await Manager.GetAsync(Http.DataUrl(entity, id))).Json();
}
