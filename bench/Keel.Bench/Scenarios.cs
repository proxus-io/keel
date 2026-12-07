using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Keel.Bench;

/// <summary>A caller of the API: a dev token for one user/role set in the benchmark tenant.</summary>
internal sealed record Caller(string Key, Guid User, string Token);

/// <summary>One benchmarked API call. <see cref="Build"/> gets the iteration index (rotates ids, devices, windows).</summary>
internal sealed record Scenario(string Name, Caller Caller, int Expected, Func<int, HttpRequestMessage> Build);

/// <summary>
/// The realistic API calls of stage C: product list/sort/filter/keyset/groups/lookup/get/patch/create per caller (admin and
/// SalesRep, whose object criteria <c>OwnerId = currentUserId</c> is ANDed into every statement) and three telemetry calls.
/// Setup reads what the calls need (visible ids, the page-49 cursor, category ids) through the API itself.
/// </summary>
internal sealed class Scenarios(HttpClient http, Guid tenant, DateTimeOffset telemetryEnd, int devices)
{
    public const string Product = "Inventory.Product";
    public const string Category = "Inventory.Category";
    public const string Reading = "Telemetry.SensorReading";
    private const string ContainsTerm = "bolt";       // ≈ 4.3 % of names (bench/sql/pg-bench-data.sql)
    private const string LookupTerm = "copper bolt";  // ≈ 0.33 % of names

    public async Task<List<Scenario>> ProductScenariosAsync(Caller c, bool ownsCreated)
    {
        var ids = new List<string>();
        using (var doc = await PostAsync(c, $"/api/data/{Product}/query", """{"take":1000,"select":["Id"],"sort":[{"field":"Price"}]}"""))
            foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray()) ids.Add(row.GetProperty("Id").GetString()!);
        if (ids.Count == 0) throw new InvalidOperationException($"{c.Key}: no visible products in tenant {tenant}. Run bench/load-data.sh.");

        string? cursor = null;
        for (var page = 1; page < 50; page++)
        {
            var body = cursor is null ? """{"take":100}""" : $$"""{"take":100,"after":"{{cursor}}"}""";
            using var doc = await PostAsync(c, $"/api/data/{Product}/query", body);
            cursor = doc.RootElement.GetProperty("next").GetString()
                ?? throw new InvalidOperationException($"{c.Key}: fewer than 50 pages of products.");
        }
        var page50 = $$"""{"take":100,"after":"{{cursor}}"}""";

        var categories = new List<string>();
        using (var doc = await GetAsync(c, $"/api/data/{Category}/lookup?take=50"))
            foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray()) categories.Add(item.GetProperty("Id").GetString()!);

        var owner = c.User.ToString("D");
        var query = $"/api/data/{Product}/query";
        return
        [
            new("list first page", c, 200, _ => Post(c, query, """{"take":100}""")),
            new("sort Price desc", c, 200, _ => Post(c, query, """{"take":100,"sort":[{"field":"Price","desc":true}]}""")),
            new("contains Name", c, 200, _ => Post(c, query,
                $$$"""{"take":100,"filter":{"field":"Name","op":"contains","value":"{{{ContainsTerm}}}"}}""")),
            new("keyset page 50", c, 200, _ => Post(c, query, page50)),
            new("group Status sum(Price)", c, 200, _ => Post(c, query,
                """{"groupBy":"Status","aggregates":[{"field":"Price","fn":"sum"}]}""")),
            new("lookup open", c, 200, _ => Get(c, $"/api/data/{Product}/lookup?take=20")),
            new("lookup search", c, 200, _ => Get(c, $"/api/data/{Product}/lookup?search={Uri.EscapeDataString(LookupTerm)}&take=20")),
            new("get by id", c, 200, i => Get(c, $"/api/data/{Product}/{ids[i % ids.Count]}")),
            new("patch", c, 200, i => Send(c, HttpMethod.Patch, $"/api/data/{Product}/{ids[(i * 7) % ids.Count]}",
                $$"""{"stock":{{i % 500}}}""")),
            new("create", c, 201, i => Post(c, $"/api/data/{Product}", CreateBody(i, categories[i % categories.Count], owner, ownsCreated))),
        ];
    }

    public List<Scenario> TelemetryScenarios(Caller c)
    {
        var path = $"/api/telemetry/{Reading}/query";
        string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return
        [
            // A device's hour, rotating over devices and over the last 30 days of the data set.
            new("tele 1h one device", c, 200, i =>
            {
                var to = telemetryEnd.AddHours(-(i % 720));
                return Post(c, path, $$$"""{"from":"{{{Iso(to.AddHours(-1))}}}","to":"{{{Iso(to)}}}","take":100,"filter":{"field":"DeviceId","op":"eq","value":"{{{DeviceId(i % devices)}}}"}}""");
            }),
            new("tele 24h all devices p1", c, 200, _ => Post(c, path,
                $$"""{"from":"{{Iso(telemetryEnd.AddDays(-1))}}","to":"{{Iso(telemetryEnd)}}","take":100}""")),
            new("tele 7d group Metric avg(Value)", c, 200, _ => Post(c, path,
                $$"""{"from":"{{Iso(telemetryEnd.AddDays(-7))}}","to":"{{Iso(telemetryEnd)}}","groupBy":"Metric","aggregates":[{"field":"Value","fn":"avg"}]}""")),
        ];
    }

    /// <summary>Device ids of bench/sql/ch-bench-data.sql: dddddddd-0000-4000-8000-&lt;n as 12 hex digits&gt;.</summary>
    public static string DeviceId(int n) => "dddddddd-0000-4000-8000-" + n.ToString("x12", CultureInfo.InvariantCulture);

    /// <summary>New products are marked by an "NEW-" SKU so bench/run-http.sh can delete them afterwards.</summary>
    private static string CreateBody(int i, string category, string owner, bool includeCost)
    {
        var cost = includeCost ? ",\"cost\":4.5" : "";
        return $$"""{"name":"Bench New Item {{i}}","sku":"NEW-{{i:D7}}","price":9.95{{cost}},"stock":10,"status":1,"categoryId":"{{category}}","ownerId":"{{owner}}"}""";
    }

    public static HttpRequestMessage Post(Caller c, string path, string json) => Send(c, HttpMethod.Post, path, json);

    public static HttpRequestMessage Get(Caller c, string path) => Send(c, HttpMethod.Get, path, null);

    public static HttpRequestMessage Send(Caller c, HttpMethod method, string path, string? json)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.Token);
        if (json is not null)
        {
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(json));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        return request;
    }

    private async Task<JsonDocument> PostAsync(Caller c, string path, string json) => await ReadAsync(Post(c, path, json));

    private async Task<JsonDocument> GetAsync(Caller c, string path) => await ReadAsync(Get(c, path));

    private async Task<JsonDocument> ReadAsync(HttpRequestMessage request)
    {
        using (request)
        using (var response = await http.SendAsync(request))
        {
            var body = await response.Content.ReadAsByteArrayAsync();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{request.Method} {request.RequestUri}: {(int)response.StatusCode} {Encoding.UTF8.GetString(body)}");
            return JsonDocument.Parse(body);
        }
    }
}
