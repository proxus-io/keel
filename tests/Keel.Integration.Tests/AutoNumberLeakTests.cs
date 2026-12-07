using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// [AutoNumber] over HTTP on the real host: <c>PurchaseOrder.Number</c> (<c>PO-{yyyy}-{0000}</c>, on create) and <c>ReceiptNumber</c>
/// (<c>GR-{yy}{MM}-{0000}</c>, on the Receive transition). The number is returned by the create, audited, searchable and sortable; no
/// role can set or override it (403 <c>keel.forbidden.autoNumber</c>); the meta marks it read-only; each tenant counts on its own.
/// </summary>
public sealed class AutoNumberLeakTests(KeelStack stack)
{
    private const string Machine = "Inventory.PurchaseOrder.StateMachine.Status";
    private static readonly string Year = DateTime.UtcNow.Year.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<Guid> SupplierAsync(Tenant t) =>
        (await (await t.Manager.PostJson(DataUrl(Supplier.EntityId), $$"""{"name":"S{{Guid.NewGuid():N}}"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();

    private static async Task<JsonElement> CreateAsync(Tenant t, Guid supplier, int lines = 0)
    {
        var items = new List<string>();
        for (var i = 0; i < lines; i++)
            items.Add($$"""{"ProductId":"{{await t.ProductAsync("p" + Guid.NewGuid().ToString("N")[..8], t.ManagerId)}}","Quantity":1,"UnitPrice":2}""");
        return await (await t.Manager.PostJson(DataUrl(PurchaseOrder.EntityId),
            $$"""{"SupplierId":"{{supplier}}","Lines":[{{string.Join(",", items)}}]}""")).Json(HttpStatusCode.Created);
    }

    private static async Task<JsonElement> MemberMeta(HttpClient client, string member) =>
        (await (await client.GetAsync("/api/meta")).Json()).GetProperty("entities").EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == PurchaseOrder.EntityId)
            .GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == member);

    [Fact]
    public async Task Create_ReturnsTheNextNumber_PerTenant_AndAuditsIt()
    {
        var (a, b) = (new Tenant(stack), new Tenant(stack));
        var supplierA = await SupplierAsync(a);
        var first = await CreateAsync(a, supplierA);
        Assert.Equal($"PO-{Year}-0001", first.GetProperty("Number").GetString());
        Assert.Equal($"PO-{Year}-0002", (await CreateAsync(a, supplierA)).GetProperty("Number").GetString());
        Assert.Equal($"PO-{Year}-0001", (await CreateAsync(b, await SupplierAsync(b))).GetProperty("Number").GetString());

        // PurchaseOrder is [Audited]: the create entry records the assigned number.
        var id = first.GetProperty("Id").GetGuid();
        var entries = (await (await a.Manager.GetAsync($"/api/data/{PurchaseOrder.EntityId}/{id}/history")).Json()).GetProperty("entries");
        var create = entries.EnumerateArray().Single(e => e.GetProperty("op").GetString() == "create");
        var number = create.GetProperty("changes").EnumerateArray().Single(c => c.TryGetProperty("member", out var m) && m.GetString() == "Number");
        Assert.Equal($"PO-{Year}-0001", number.GetProperty("new").GetString());
    }

    [Fact]
    public async Task NoRole_CanSetOrOverrideTheNumber()
    {
        var t = new Tenant(stack);
        var supplier = await SupplierAsync(t);
        var order = (await CreateAsync(t, supplier)).GetProperty("Id").GetGuid();
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        foreach (var client in new[] { t.Manager, admin })
        {
            foreach (var body in new[] { $$"""{"Number":"PO-{{Year}}-0999","SupplierId":"{{supplier}}"}""", $$"""{"SupplierId":"{{supplier}}","ReceiptNumber":"GR-1"}""" })
            {
                var created = await (await client.PostJson(DataUrl(PurchaseOrder.EntityId), body)).Json(HttpStatusCode.Forbidden);
                Assert.Equal("keel.forbidden.autoNumber", created.GetProperty("code").GetString());
            }
            var patched = await (await client.PatchJson(DataUrl(PurchaseOrder.EntityId, order), """{"number":"PO-HACK"}""")).Json(HttpStatusCode.Forbidden);
            Assert.Equal("keel.forbidden.autoNumber", patched.GetProperty("code").GetString());
        }
        Assert.Equal($"PO-{Year}-0001", (await t.GetAsync(PurchaseOrder.EntityId, order)).GetProperty("Number").GetString());
        // The rejected requests consumed no number.
        Assert.Equal($"PO-{Year}-0002", (await CreateAsync(t, supplier)).GetProperty("Number").GetString());
    }

    [Fact]
    public async Task Meta_MarksTheMembersReadOnlyAndAuto_AndNewHasNoNumber()
    {
        var t = new Tenant(stack);
        foreach (var client in new[] { t.Manager, t.As(Guid.CreateVersion7(), SampleRoles.Administrator) })
        {
            var number = await MemberMeta(client, PurchaseOrder.Fields.Number);
            Assert.Equal((true, true, false, false, "PO-{yyyy}-{0000}", "onCreate"),
                (number.GetProperty("readOnly").GetBoolean(), number.GetProperty("canRead").GetBoolean(), number.GetProperty("canWrite").GetBoolean(),
                    number.GetProperty("canCreate").GetBoolean(), number.GetProperty("autoNumber").GetProperty("pattern").GetString(),
                    number.GetProperty("autoNumber").GetProperty("when").GetString()));
            var receipt = (await MemberMeta(client, "ReceiptNumber")).GetProperty("autoNumber");
            Assert.Equal(("onTransition", "Receive"), (receipt.GetProperty("when").GetString(), receipt.GetProperty("transition").GetString()));
        }
        var fresh = await (await t.Manager.GetAsync(DataUrl(PurchaseOrder.EntityId) + "/new")).Json();
        Assert.Equal("", fresh.GetProperty("Number").GetString());
    }

    [Fact]
    public async Task Receive_NumbersTheReceipt_InTheTransitionCommit()
    {
        var t = new Tenant(stack);
        var order = (await CreateAsync(t, await SupplierAsync(t), lines: 1)).GetProperty("Id").GetGuid();
        await (await t.Manager.PostJson($"/api/actions/{Machine}.Order", $$"""{"ids":["{{order}}"]}""")).Json();
        Assert.Equal(JsonValueKind.Null, (await t.GetAsync(PurchaseOrder.EntityId, order)).GetProperty("ReceiptNumber").ValueKind);
        await (await t.Manager.PostJson($"/api/actions/{Machine}.Receive", $$"""{"ids":["{{order}}"]}""")).Json();
        var now = DateTime.UtcNow;
        Assert.Equal($"GR-{now:yyMM}-0001", (await t.GetAsync(PurchaseOrder.EntityId, order)).GetProperty("ReceiptNumber").GetString());
    }

    [Fact]
    public async Task Number_IsSearchableAndSortable()
    {
        var t = new Tenant(stack);
        var supplier = await SupplierAsync(t);
        for (var i = 0; i < 3; i++) await CreateAsync(t, supplier);
        var sorted = await (await t.Manager.PostJson(QueryUrl(PurchaseOrder.EntityId),
            """{"select":["Number"],"sort":[{"field":"Number","desc":true}]}""")).Json();
        Assert.Equal([$"PO-{Year}-0003", $"PO-{Year}-0002", $"PO-{Year}-0001"],
            sorted.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Number").GetString()));
        var found = await (await t.Manager.PostJson(QueryUrl(PurchaseOrder.EntityId),
            """{"select":["Number"],"filter":{"field":"Number","op":"contains","value":"-0002"}}""")).Json();
        Assert.Equal([$"PO-{Year}-0002"], found.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Number").GetString()));
    }
}
