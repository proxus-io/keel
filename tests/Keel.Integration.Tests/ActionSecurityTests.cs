using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Server actions (<c>POST /api/actions/{id}</c>): permissions (CanExecute, deny wins, trimming in meta and <c>$actions</c>), target
/// loading through the caller's read/write predicates and the tenant, TargetCriteria, strict bodies and parameters, atomicity.
/// </summary>
public sealed class ActionSecurityTests(KeelStack stack)
{
    private const string Activate = "Inventory.Product.Activate";
    private const string Discontinue = "Inventory.Product.Discontinue";
    private const string AdjustPrice = "Inventory.Product.AdjustPrice";
    private const string SetStatus = "Inventory.Product.SetStatus";
    private const int Draft = 0, Active = 1, Discontinued = 2;

    private static string Url(string action) => "/api/actions/" + action;
    private static string Ids(params Guid[] ids) => "[" + string.Join(",", ids.Select(i => $"\"{i}\"")) + "]";
    private static Task<HttpResponseMessage> Run(HttpClient client, string action, string body) => client.PostJson(Url(action), body);
    private static Task<HttpResponseMessage> Run(HttpClient client, string action, Guid[] ids, string? parameters = null) =>
        client.PostJson(Url(action), $$"""{"ids":{{Ids(ids)}}{{(parameters is null ? "" : ",\"parameters\":" + parameters)}}}""");

    private static async Task<int> Status(Tenant t, Guid id) => (await t.GetAsync(Product.EntityId, id)).GetProperty("Status").GetInt32();

    [Fact]
    public async Task Activate_RunsOnEverySelectedObject_InOneCommit()
    {
        var t = new Tenant(stack);
        var a = await t.ProductAsync("A1", t.ManagerId);
        var b = await t.ProductAsync("A2", t.ManagerId);
        Assert.Equal(Draft, await Status(t, a)); // ProductLogic.OnCreated

        var result = await (await Run(t.Manager, Activate, [a, b])).Json();
        Assert.Equal("2 products activated.", result.GetProperty("message").GetString());
        Assert.Equal((true, 2), (result.GetProperty("refresh").GetBoolean(), result.GetProperty("affected").GetInt32()));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("navigateTo").ValueKind);
        Assert.Equal((Active, Active), (await Status(t, a), await Status(t, b)));
    }

    [Fact]
    public async Task TargetCriteria_Failure_Is400WithInvalidIds_AndNothingChanges()
    {
        var t = new Tenant(stack);
        var draft = await t.ProductAsync("T1", t.ManagerId);
        var active = await t.ProductAsync("T2", t.ManagerId);
        await (await Run(t.Manager, Activate, [active])).Json();

        var response = await Run(t.Manager, Activate, [draft, active]);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var invalid = JsonDocument.Parse(text).RootElement.GetProperty("invalidIds");
        Assert.Equal([active], invalid.EnumerateArray().Select(e => e.GetGuid()));
        Assert.Equal(Draft, await Status(t, draft));
    }

    [Fact]
    public async Task Targets_OfOtherTenants_UnreadableOrUnwritable_Are404_Indistinguishable()
    {
        var t = new Tenant(stack);
        var mine = await t.ProductAsync("Own", t.ManagerId);
        var other = new Tenant(stack);
        var foreign = await other.ProductAsync("Foreign", other.ManagerId);

        Assert.Equal("Not found.", await (await Run(t.Manager, Activate, [foreign])).Problem(HttpStatusCode.NotFound));
        Assert.Equal("Not found.", await (await Run(t.Manager, Activate, [mine, foreign])).Problem(HttpStatusCode.NotFound));
        Assert.Equal("Not found.", await (await Run(t.Manager, Activate, [Guid.CreateVersion7()])).Problem(HttpStatusCode.NotFound));
        Assert.Equal(Draft, await Status(t, mine));
        Assert.Equal(Draft, await Status(other, foreign));

        // Sales sees and writes own products only: a colleague's product is "not found", exactly like a missing one.
        var alice = Guid.CreateVersion7();
        var salesClient = t.As(alice, SampleRoles.Sales);
        var hers = await t.ProductAsync("Hers", alice);
        Assert.Equal("Not found.", await (await Run(salesClient, Activate, [mine])).Problem(HttpStatusCode.NotFound));
        await (await Run(salesClient, Activate, [hers])).Json();
        Assert.Equal(Active, await Status(t, hers));

        // Write actions need writable targets: a readable but not writable object is "not found" too.
        var noDiscontinued = t.As(Guid.CreateVersion7(), TestRoles.NoDiscontinued);
        await (await Run(t.Manager, SetStatus, [mine], """{"value":"Discontinued"}""")).Json();
        Assert.Equal("Not found.", await (await Run(noDiscontinued, SetStatus, [mine], """{"value":"Active"}""")).Problem(HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task DenyAction_Wins_AndIsTrimmedFromMetaAndActions()
    {
        var t = new Tenant(stack);
        var alice = Guid.CreateVersion7();
        var sales = t.As(alice, SampleRoles.Sales);
        var hers = await t.ProductAsync("Deny", alice, price: 10m, cost: 4m);

        Assert.Equal("Running 'Adjust price' is not allowed.",
            await (await Run(sales, AdjustPrice, [hers], """{"percent":10}""")).Problem(HttpStatusCode.Forbidden));
        Assert.Equal(10m, (await t.GetAsync(Product.EntityId, hers)).GetProperty("Price").GetDecimal());

        var meta = await (await sales.GetAsync("/api/meta")).Json();
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        var ids = product.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()).ToList();
        Assert.Equal([Activate, Discontinue, SetStatus], ids);
        Assert.DoesNotContain("targetCriteria", product.GetProperty("actions").GetRawText(), StringComparison.OrdinalIgnoreCase);

        var row = await (await sales.GetAsync(DataUrl(Product.EntityId, hers))).Json();
        Assert.Equal([Activate, Discontinue, SetStatus], row.GetProperty("$actions").EnumerateArray().Select(a => a.GetString()));
        var managerRow = await t.GetAsync(Product.EntityId, hers);
        Assert.Equal([Activate, Discontinue, AdjustPrice, SetStatus], managerRow.GetProperty("$actions").EnumerateArray().Select(a => a.GetString()));

        // A role that cannot write products cannot run write actions (and does not see them).
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        Assert.Equal("Running 'Activate' is not allowed.", await (await Run(viewer, Activate, [hers])).Problem(HttpStatusCode.Forbidden));
        var viewerRow = await (await viewer.GetAsync(DataUrl(Product.EntityId, hers))).Json();
        Assert.Empty(viewerRow.GetProperty("$actions").EnumerateArray());
    }

    [Fact]
    public async Task Actions_TargetCriteria_IsReflectedIn_DollarActions()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Flags", t.ManagerId);
        await (await Run(t.Manager, Activate, [id])).Json();
        var row = await t.GetAsync(Product.EntityId, id);
        Assert.Equal([Discontinue, AdjustPrice, SetStatus], row.GetProperty("$actions").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public async Task AllowAction_GrantsNoDataAccess()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Allow", t.ManagerId);
        var activator = t.As(Guid.CreateVersion7(), TestRoles.Activator);
        await (await activator.GetAsync(DataUrl(Product.EntityId, id))).Json();     // readable
        Assert.Equal("Not found.", await (await Run(activator, Activate, [id])).Problem(HttpStatusCode.NotFound));
        Assert.Equal(Draft, await Status(t, id));
    }

    [Fact]
    public async Task Popup_Parameters_AreValidated_AndCannotMassAssign()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Popup", t.ManagerId, price: 100m, cost: 10m);

        var result = await (await Run(t.Manager, AdjustPrice, [id], """{"percent":12.5,"reason":"inflation"}""")).Json();
        Assert.Equal("Prices of 1 product(s) changed by 12.5 %.", result.GetProperty("message").GetString());
        Assert.Equal(112.5m, (await t.GetAsync(Product.EntityId, id)).GetProperty("Price").GetDecimal());

        await (await Run(t.Manager, AdjustPrice, [id])).Json(); // defaults: +10 %
        Assert.Equal(123.75m, (await t.GetAsync(Product.EntityId, id)).GetProperty("Price").GetDecimal());

        var invalid = await Run(t.Manager, AdjustPrice, [id], """{"percent":900}""");
        var problem = await invalid.Json(HttpStatusCode.BadRequest);
        Assert.Equal("Field 'Percent' must be between -90 and 500.", problem.GetProperty("errors").GetProperty("Percent")[0].GetString());

        foreach (var name in new[] { "price", "tenantId", "Id" })
            Assert.Equal($"Unknown parameter '{name}'.", await (await Run(t.Manager, AdjustPrice, [id], $$"""{"{{name}}":1}""")).Problem(HttpStatusCode.BadRequest));
        Assert.Equal(123.75m, (await t.GetAsync(Product.EntityId, id)).GetProperty("Price").GetDecimal());
    }

    [Fact]
    public async Task Validation_OfActionChanges_RollsBackEveryTarget()
    {
        var t = new Tenant(stack);
        var safe = await t.ProductAsync("Safe", t.ManagerId, price: 100m, cost: 10m);
        var tight = await t.ProductAsync("Tight", t.ManagerId, price: 100m, cost: 95m);
        var problem = await (await Run(t.Manager, AdjustPrice, [safe, tight], """{"percent":-50}""")).Json(HttpStatusCode.BadRequest);
        // The second object's error is object-level, prefixed with the entity caption.
        Assert.Contains("must not be below the cost", problem.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(100m, (await t.GetAsync(Product.EntityId, safe)).GetProperty("Price").GetDecimal());
        Assert.Equal(100m, (await t.GetAsync(Product.EntityId, tight)).GetProperty("Price").GetDecimal());
    }

    [Fact]
    public async Task ActionCode_ChangesAreNotTrusted_ForMemberWrites()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Clerk", t.ManagerId, price: 100m, cost: 10m);
        var clerk = t.As(Guid.CreateVersion7(), TestRoles.Clerk);
        // The clerk may not write Price; changing it in action code is the caller's change, not logic's.
        Assert.Equal("Field 'Price' is not writable.",
            await (await Run(clerk, AdjustPrice, [id], """{"percent":10}""")).Problem(HttpStatusCode.Forbidden));
        Assert.Equal(100m, (await t.GetAsync(Product.EntityId, id)).GetProperty("Price").GetDecimal());
    }

    [Fact]
    public async Task SingleChoice_AcceptsOnlyListedValues()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Choice", t.ManagerId);
        await (await Run(t.Manager, SetStatus, [id], """{"value":"Discontinued"}""")).Json();
        Assert.Equal(Discontinued, await Status(t, id));

        foreach (var parameters in new[] { """{"value":"Deleted"}""", """{"value":2}""", "{}" })
            Assert.True((await (await Run(t.Manager, SetStatus, [id], parameters)).Json(HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("value", out _));
        Assert.Equal("Unknown parameter 'status'.", await (await Run(t.Manager, SetStatus, [id], """{"status":"Active"}""")).Problem(HttpStatusCode.BadRequest));
    }

    [Theory]
    [InlineData("""{"ids":[]}""", "This action needs at least one target object.")]
    [InlineData("""{"ids":"x"}""", "'ids' must be an array of GUIDs.")]
    [InlineData("""{"ids":["not-a-guid"]}""", "'ids' must be an array of GUIDs.")]
    [InlineData("""{"ids":["0198a000-0000-7000-8000-000000000001","0198a000-0000-7000-8000-000000000001"]}""", "'ids' contains duplicates.")]
    [InlineData("""{"ids":["0198a000-0000-7000-8000-000000000001"],"tenantId":"x"}""", "Unknown property 'tenantId': the body accepts 'ids', 'parameters' and 'reason'.")]
    [InlineData("""{"ids":["0198a000-0000-7000-8000-000000000001"],"ids":[]}""", "Duplicate property 'ids'.")]
    [InlineData("""{"ids":["0198a000-0000-7000-8000-000000000001"],"parameters":{"x":1}}""", "This action takes no parameters.")]
    [InlineData("[]", "The body must be a JSON object.")]
    [InlineData("{", "Malformed JSON body.")]
    public async Task Body_IsStrict(string body, string detail) =>
        Assert.Equal(detail, await (await Run(stack.Admin, Activate, body)).Problem(HttpStatusCode.BadRequest));

    [Fact]
    public async Task Selection_AndUnknownActions_AreChecked()
    {
        var two = $$"""{"ids":{{Ids(Guid.CreateVersion7(), Guid.CreateVersion7())}}}""";
        Assert.Equal("This action needs exactly one target object.", await (await Run(stack.Admin, Discontinue, two)).Problem(HttpStatusCode.BadRequest));
        Assert.Equal("Unknown action.", await (await Run(stack.Admin, "Inventory.Product.Nope", "{}")).Problem(HttpStatusCode.NotFound));
        Assert.Equal("Unknown action.", await (await Run(stack.Admin, "Inventory.Product.OnSaving", "{}")).Problem(HttpStatusCode.NotFound));
        // An action of an entity the caller cannot read does not exist for them.
        Assert.Equal("Unknown action.", await (await Run(stack.Tina, Activate, two)).Problem(HttpStatusCode.NotFound));
        Assert.Equal(HttpStatusCode.Unauthorized, (await stack.Anonymous().PostJson(Url(Activate), two)).StatusCode);
    }
}
