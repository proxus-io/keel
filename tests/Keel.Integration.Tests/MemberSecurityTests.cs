using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(2) Member deny: Sales and Viewer cannot see Product.Cost anywhere, and every attempt to use it is
/// indistinguishable from naming a field that does not exist.</summary>
public sealed class MemberSecurityTests(KeelStack stack)
{
    public static TheoryData<string> Roles => [SampleRoles.Sales, SampleRoles.Viewer];

    private HttpClient As(string role) => role == SampleRoles.Sales ? stack.Alice : stack.Victor;

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Cost_IsAbsentFromListGetAndLookup(string role)
    {
        var client = As(role);
        var rows = await client.AllRows(Product.EntityId);
        Assert.Equal(40, rows.Count);
        Assert.All(rows, r => Assert.False(r.TryGetProperty("Cost", out _)));
        Assert.All(rows, r => Assert.True(r.TryGetProperty("Price", out _)));

        var get = await (await client.GetAsync(DataUrl(Product.EntityId, rows[0].GetProperty("Id").GetGuid()))).Json();
        Assert.False(get.TryGetProperty("Cost", out _));
        var lookup = await (await client.GetAsync(LookupUrl(Product.EntityId))).Json();
        Assert.All(lookup.GetProperty("items").EnumerateArray(), i => Assert.Equal(["Id", "Name"], i.EnumerateObject().Select(p => p.Name)));

        // Sanity: the administrator does see it.
        Assert.All(await stack.Admin.AllRows(Product.EntityId), r => Assert.True(r.TryGetProperty("Cost", out _)));
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Cost_IsNotReadableInMeta(string role)
    {
        var meta = await (await As(role).GetAsync("/api/meta")).Json();
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        Assert.DoesNotContain("Cost", product.GetProperty("listView").GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
        var cost = product.GetProperty("members").EnumerateArray().SingleOrDefault(m => m.GetProperty("name").GetString() == "Cost");
        if (role == SampleRoles.Viewer)
        {
            Assert.Equal(JsonValueKind.Undefined, cost.ValueKind);    // neither readable nor writable ⇒ not described at all
        }
        else
        {
            // Sales may create products with a cost (no write deny), so the member is described — but never as readable.
            Assert.False(cost.GetProperty("canRead").GetBoolean());
            Assert.False(cost.GetProperty("filterable").GetBoolean() || cost.GetProperty("sortable").GetBoolean()
                         || cost.GetProperty("groupable").GetBoolean());
        }
    }

    [Theory]
    [InlineData("""{"filter":{"field":"#","op":"gt","value":1}}""")]
    [InlineData("""{"filter":{"or":[{"field":"Name","op":"eq","value":"x"},{"not":{"field":"#","op":"isNull"}}]}}""")]
    [InlineData("""{"filter":{"field":"#","op":"between","low":1,"high":2}}""")]
    [InlineData("""{"filter":{"field":"#","op":"in","values":[1,2]}}""")]
    [InlineData("""{"sort":[{"field":"#","desc":true}]}""")]
    [InlineData("""{"select":["Name","#"]}""")]
    [InlineData("""{"groupBy":"#"}""")]
    [InlineData("""{"aggregates":[{"field":"#","fn":"sum"}]}""")]
    [InlineData("""{"aggregates":[{"field":"#","fn":"max"}]}""")]
    [InlineData("""{"groupBy":"Status","aggregates":[{"field":"#","fn":"avg"}]}""")]
    public async Task Cost_InAnyQueryPosition_LooksExactlyLikeAnUnknownField(string template)
    {
        foreach (var client in new[] { stack.Alice, stack.Victor })
        {
            var unreadable = await (await client.PostJson(QueryUrl(Product.EntityId), template.Replace("#", "Cost"))).Problem(HttpStatusCode.BadRequest);
            var unknown = await (await client.PostJson(QueryUrl(Product.EntityId), template.Replace("#", "Margin"))).Problem(HttpStatusCode.BadRequest);
            Assert.Equal(string.Format(UnknownField, "Cost"), unreadable);
            Assert.Equal(string.Format(UnknownField, "Margin"), unknown);
        }
        // The administrator can use the field: the 400 above is the permission, not the request shape.
        var admin = await stack.Admin.PostJson(QueryUrl(Product.EntityId), template.Replace("#", "Cost"));
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
    }

    [Fact]
    public async Task Cost_ViaCamelCaseOrCaseVariants_IsStillUnknown()
    {
        foreach (var name in new[] { "cost", "COST", "Product.Cost", "Cost.Value" })
            Assert.Equal(string.Format(UnknownField, name),
                await (await stack.Alice.PostJson(QueryUrl(Product.EntityId), $$"""{"sort":[{"field":"{{name}}"}]}""")).Problem(HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Sales_WritesCostOnOwnProduct_ButNeverReadsItBack()
    {
        var t = new Tenant(stack);
        var alice = Guid.CreateVersion7();
        var sales = t.As(alice, SampleRoles.Sales);
        var created = await (await sales.PostJson(DataUrl(Product.EntityId),
            $$"""{"name":"Mine","sku":"M-1","price":10,"cost":7.25,"ownerId":"{{alice}}"}""")).Json(HttpStatusCode.Created);
        Assert.False(created.TryGetProperty("Cost", out _));
        var id = created.GetProperty("Id").GetGuid();
        var patched = await (await sales.PatchJson(DataUrl(Product.EntityId, id), """{"cost":8}""")).Json();
        Assert.False(patched.TryGetProperty("Cost", out _));
        Assert.Equal(8m, (await t.GetAsync(Product.EntityId, id)).GetProperty("Cost").GetDecimal());
    }
}
