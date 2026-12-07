using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Stage-D review findings through the HTTP API: object denies must not hide objects whose deny field is NULL, and GET by id
/// reports the caller's per-object write/delete capability so the UI does not offer edits that Save would reject.
/// </summary>
public sealed class ReviewFixTests(KeelStack stack)
{
    [Fact]
    public async Task Object_deny_hides_only_the_objects_it_is_true_for_not_those_with_a_null_field()
    {
        var t = new Tenant(stack);
        var tools = await t.CategoryAsync("Tools", TestRoles.PublicCategoryCode);
        var other = await t.CategoryAsync("Other", "OTH");
        var none = await t.ProductAsync("p-none", t.ManagerId);
        var inOther = await t.ProductAsync("p-other", t.ManagerId, category: other);
        var inTools = await t.ProductAsync("p-tools", t.ManagerId, category: tools);
        var client = t.As(Guid.CreateVersion7(), TestRoles.NoToolsProducts);

        var visible = await client.Ids(Product.EntityId);
        Assert.True(visible.SetEquals([none, inOther]), string.Join(", ", visible)); // before the fix: only inOther
        await (await client.GetAsync(DataUrl(Product.EntityId, none))).Json();
        await (await client.GetAsync(DataUrl(Product.EntityId, inTools))).Problem(HttpStatusCode.NotFound);
        // Counts and groups use the same predicate.
        var groups = await (await client.PostJson(QueryUrl(Product.EntityId), """{"groupBy":"CategoryId"}""")).Json();
        Assert.Equal(2, groups.Groups().Sum(g => g.GetProperty("count").GetInt64()));
    }

    [Fact]
    public async Task Get_by_id_reports_per_object_write_and_delete_capability()
    {
        var t = new Tenant(stack);
        var me = Guid.CreateVersion7();
        var mine = await t.ProductAsync("cap-mine", me);
        var foreign = await t.ProductAsync("cap-foreign", t.ManagerId);
        var sales = t.As(me, SampleRoles.Sales); // type-level Read, Write only on own products, no Delete

        var own = await (await sales.GetAsync(DataUrl(Product.EntityId, mine))).Json();
        Assert.True(own.GetProperty("$canWrite").GetBoolean());
        Assert.False(own.GetProperty("$canDelete").GetBoolean());
        var theirs = await (await sales.GetAsync(DataUrl(Product.EntityId, foreign))).Json();
        Assert.False(theirs.GetProperty("$canWrite").GetBoolean()); // the UI renders it read-only; a PATCH would be 404
        await (await sales.PatchJson(DataUrl(Product.EntityId, foreign), """{"name":"x"}""")).Problem(HttpStatusCode.NotFound);

        var manager = await t.GetAsync(Product.EntityId, foreign);
        Assert.True(manager.GetProperty("$canWrite").GetBoolean());
        Assert.True(manager.GetProperty("$canDelete").GetBoolean());
    }
}
