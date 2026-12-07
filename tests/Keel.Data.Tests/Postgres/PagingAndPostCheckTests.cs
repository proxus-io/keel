using System.Text.Json;
using Keel.Data.Postgres;
using Keel.Runtime.Data;
using Npgsql;
using static Keel.Data.Tests.Postgres.ExecutorTests;

namespace Keel.Data.Tests.Postgres;

public sealed class PagingAndPostCheckTests(PostgresFixture pg)
{
    private static readonly EntityDescriptor Probe = AllTypes.Descriptor;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Keyset_pages_are_complete_and_non_overlapping_with_null_sort_values(bool descending)
    {
        var ctx = NewContext();
        var expected = await SeedAsync(ctx, 1000);
        // ORDER BY maybe_count ASC|DESC NULLS LAST, id ASC (uuid order = byte order = hex string order).
        var order = expected
            .OrderBy(r => r.Value is null ? 1 : 0)
            .ThenBy(r => descending ? -(r.Value ?? 0) : r.Value ?? 0)
            .ThenBy(r => r.Id.ToString("N"), StringComparer.Ordinal)
            .Select(r => r.Id).ToList();

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var request = new QueryRequest
            {
                Sort = [new SortSpec(AllTypes.Fields.MaybeCount, descending)],
                Select = [AllTypes.Fields.Id, AllTypes.Fields.MaybeCount],
                Take = 37,
                After = cursor,
            };
            using var doc = await Json(w => pg.Executor.QueryAsync(Probe, request, Admin(Probe), ctx, w));
            var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToList();
            Assert.InRange(rows.Count, 1, 37);
            Assert.All(rows, r => Assert.Equal(2, r.EnumerateObject().Count())); // only the selected members
            seen.AddRange(rows.Select(r => r.GetProperty("Id").GetGuid()));
            cursor = doc.RootElement.GetProperty("next").GetString();
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(28, pages); // ceil(1000 / 37)
        Assert.Equal(1000, seen.Distinct().Count());
        Assert.Equal(order, seen);
    }

    /// <summary>Bulk insert in one batch: 1/7 of the rows have NULL sort values, the rest many duplicates.</summary>
    private async Task<List<(Guid Id, int? Value)>> SeedAsync(CriteriaContext ctx, int count)
    {
        var rows = Enumerable.Range(0, count).Select(i => (Id: Guid.NewGuid(), Value: i % 7 == 0 ? (int?)null : i * 37 % 101)).ToList();
        await using var connection = await pg.App.OpenConnectionAsync();
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(ctx));
        foreach (var (id, value) in rows)
        {
            var insert = new NpgsqlBatchCommand("""
                INSERT INTO probe.all_types (tenant_id, id, name, count, maybe_count, big, amount, ratio, flag, token, at, utc, day, shade, data)
                VALUES ($1, $2, 'seed', 0, $3, 0, 0, 0, false, $2, now(), now(), CURRENT_DATE, 1, '{}')
                """);
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = ctx.TenantId });
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
            insert.Parameters.Add(value is { } v ? new NpgsqlParameter<int> { TypedValue = v } : PgValues.Null(DataType.Int32));
            batch.BatchCommands.Add(insert);
        }
        await batch.ExecuteNonQueryAsync();
        return rows;
    }

    [Fact]
    public async Task Update_that_leaves_the_write_scope_is_rolled_back_with_403()
    {
        var sales = NewContext();
        var product = Product.Descriptor;
        var created = await CreateAsync(pg, product, $$"""{"Name":"Widget","Sku":"W-1","Price":10,"Cost":4,"OwnerId":"{{sales.UserId}}"}""",
            Admin(product), sales);
        var id = created.GetProperty("Id").GetGuid();
        var perms = As(product, SampleRoles.Sales);

        // Allowed: stays inside "OwnerId = currentUserId"; the response omits Cost (member deny on read).
        var renamed = await UpdateAsync(product, id, """{"Name":"Widget 2"}""", perms, sales);
        Assert.Equal("Widget 2", renamed.GetProperty("Name").GetString());
        Assert.False(renamed.TryGetProperty("Cost", out _));

        // Giving the product away would leave the caller's write scope: 403 and nothing changes.
        var ex = await Assert.ThrowsAsync<KeelForbiddenException>(() =>
            UpdateAsync(product, id, $$"""{"Name":"Stolen","OwnerId":"{{Guid.NewGuid()}}"}""", perms, sales));
        Assert.Equal(403, ex.StatusCode);
        var after = await GetAsync(pg, product, id, Admin(product), sales);
        Assert.Equal(sales.UserId, after.GetProperty("OwnerId").GetGuid());
        Assert.Equal("Widget 2", after.GetProperty("Name").GetString());

        // Another salesperson cannot see or touch it at all: 404.
        var colleague = sales with { UserId = Guid.NewGuid() };
        await Assert.ThrowsAsync<KeelNotFoundException>(() => UpdateAsync(product, id, """{"Name":"x"}""", perms, colleague));
    }

    [Fact]
    public async Task Post_check_follows_reference_paths_inside_the_transaction()
    {
        var ctx = NewContext();
        var admin = Admin(Bucket.Descriptor);
        Guid IdOf(JsonElement e) => e.GetProperty("Id").GetGuid();
        var mine = IdOf(await CreateAsync(pg, Bucket.Descriptor, $$"""{"Name":"mine","OwnerId":"{{ctx.UserId}}"}""", admin, ctx));
        var mine2 = IdOf(await CreateAsync(pg, Bucket.Descriptor, $$"""{"Name":"mine2","OwnerId":"{{ctx.UserId}}"}""", admin, ctx));
        var theirs = IdOf(await CreateAsync(pg, Bucket.Descriptor, $$"""{"Name":"theirs","OwnerId":"{{Guid.NewGuid()}}"}""", admin, ctx));
        var probe = await CreateAsync(pg, Probe, $$"""
            {"Name":"p","Token":"{{Guid.NewGuid()}}","At":"2026-01-01T00:00:00Z","Utc":"2026-01-01T00:00:00Z","Day":"2026-01-01","Data":1,"BucketId":"{{mine}}"}
            """, Admin(Probe), ctx);
        var id = probe.GetProperty("Id").GetGuid();
        var keeper = As(Probe, ProbeRoles.BucketKeeper);

        var moved = await UpdateAsync(Probe, id, $$"""{"BucketId":"{{mine2}}"}""", keeper, ctx);
        Assert.Equal(mine2, moved.GetProperty("BucketId").GetGuid());
        await Assert.ThrowsAsync<KeelForbiddenException>(() => UpdateAsync(Probe, id, $$"""{"BucketId":"{{theirs}}"}""", keeper, ctx));
        await Assert.ThrowsAsync<KeelForbiddenException>(() => UpdateAsync(Probe, id, """{"BucketId":null}""", keeper, ctx));
        Assert.Equal(mine2, (await GetAsync(pg, Probe, id, Admin(Probe), ctx)).GetProperty("BucketId").GetGuid());
    }

    private async Task<JsonElement> UpdateAsync(EntityDescriptor entity, Guid id, string json, EntityPermissions perms, CriteriaContext ctx)
    {
        var body = EntityBodyReader.Read(json, entity, perms, BodyMode.Update);
        var spec = Pg.BuildUpdate(body, id, perms, ctx);
        using var doc = await Json(w => pg.Executor.WriteUpdateAsync(spec, perms, ctx, w));
        return doc.RootElement.Clone();
    }
}
