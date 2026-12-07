using System.Text;

namespace Keel.Integration.Tests;

/// <summary><c>ui.sortOrder</c> on the real host: with <c>locale</c> lists and lookups sort text under the formatting locale's ICU
/// collation (keyset pages stay complete), with <c>codepoint</c> in Unicode code point order (the stack's app default).</summary>
public sealed class SortOrderTests(KeelStack stack)
{
    private static readonly string[] Names = ["Zeytin", "Çay", "cay", "Dere", "Irmak", "ılık", "İnci"];

    private static Task<HttpResponseMessage> Put(HttpClient client, string url, string json) =>
        client.PutAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    private static async Task<List<string>> PagedNamesAsync(HttpClient client)
    {
        var names = new List<string>();
        string? after = null;
        do
        {
            var cursor = after is null ? "" : $",\"after\":\"{after}\"";
            var page = await (await client.PostJson(Http.QueryUrl(Category.EntityId),
                $$"""{"select":["Name"],"sort":[{"field":"Name"}],"take":3{{cursor}}}""")).Json();
            names.AddRange(page.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Name").GetString()!));
            after = page.GetProperty("next").GetString();
        }
        while (after is not null);
        return names;
    }

    [Fact]
    public async Task Lists_and_lookups_sort_by_the_users_language_or_by_code_point()
    {
        var t = new Tenant(stack);
        foreach (var name in Names) await t.CategoryAsync(name);
        var client = t.Manager;

        Assert.Equal(["Dere", "Irmak", "Zeytin", "cay", "Çay", "İnci", "ılık"], await PagedNamesAsync(client));

        await (await Put(client, "/api/settings/user", """{"values":{"ui.sortOrder":"locale","ui.formatLocale":"tr-TR"}}""")).Json();
        Assert.Equal(["cay", "Çay", "Dere", "ılık", "Irmak", "İnci", "Zeytin"], await PagedNamesAsync(client));
        var lookup = await (await client.GetAsync(Http.LookupUrl(Category.EntityId))).Json();
        Assert.Equal(["cay", "Çay", "Dere", "ılık", "Irmak", "İnci", "Zeytin"],
            lookup.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("Name").GetString()));

        // A cursor of the Turkish order is rejected once the user switches back to code point order.
        var first = await (await client.PostJson(Http.QueryUrl(Category.EntityId), """{"select":["Name"],"sort":[{"field":"Name"}],"take":3}""")).Json();
        var next = first.GetProperty("next").GetString();
        await (await Put(client, "/api/settings/user", """{"values":{"ui.sortOrder":"codepoint"}}""")).Json();
        var stale = await client.PostJson(Http.QueryUrl(Category.EntityId),
            $$"""{"select":["Name"],"sort":[{"field":"Name"}],"take":3,"after":"{{next}}"}""");
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
    }
}
