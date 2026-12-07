using System.Text.Json;
using Keel.Data.Postgres;
using Keel.Runtime.Data;

namespace Keel.Data.Tests.Postgres;

public sealed class ExecutorTests(PostgresFixture pg)
{
    private static readonly EntityDescriptor Probe = AllTypes.Descriptor;

    private const string FullBody = """
        {"Name":"Alpha","Note":"line1\nline2 ünicode ✓ 'q' \\ %_","Count":-2147483648,"MaybeCount":42,
         "Big":9007199254740993,"MaybeBig":null,"Amount":12345678901234.5678,"MaybeAmount":-0.0001,
         "Ratio":1.5e-7,"MaybeRatio":null,"Flag":true,"MaybeFlag":false,
         "Token":"0f8fad5b-d9cb-469f-a165-70867728950e","MaybeToken":null,
         "At":"2026-12-04T10:30:00.123Z","MaybeAt":"2026-01-01T00:00:00+03:00","Utc":"2026-06-01T12:00:00Z",
         "Day":"2026-02-28","MaybeDay":null,"Shade":"Blue","MaybeShade":2,
         "Data":{"a":[1,2,{"b":null}],"s":"x"},"MaybeData":null,"Code":"C-1"}
        """;

    internal static async Task<JsonElement> CreateAsync(PostgresFixture pg, EntityDescriptor entity, string json, EntityPermissions perms, CriteriaContext ctx)
    {
        var body = EntityBodyReader.Read(json, entity, perms, BodyMode.Create);
        var spec = Pg.BuildInsert(body, perms, ctx);
        using var doc = await Json(w => pg.Executor.WriteInsertAsync(spec, perms, ctx, w));
        return doc.RootElement.Clone();
    }

    internal static async Task<JsonElement> GetAsync(PostgresFixture pg, EntityDescriptor entity, Guid id, EntityPermissions perms, CriteriaContext ctx)
    {
        var spec = Pg.BuildGetById(entity, id, perms, ctx);
        using var doc = await Json(w => pg.Executor.WriteObjectAsync(spec, ctx, w));
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task Every_data_type_round_trips_through_insert_and_get()
    {
        var ctx = NewContext();
        var created = await CreateAsync(pg, Probe, FullBody, Admin(Probe), ctx);
        var id = created.GetProperty("Id").GetGuid();
        Assert.Equal(7, id.Version); // generated with Guid.CreateVersion7()

        foreach (var row in new[] { created, await GetAsync(pg, Probe, id, Admin(Probe), ctx) })
        {
            Assert.Equal("Alpha", row.GetProperty("Name").GetString());
            Assert.Equal("line1\nline2 ünicode ✓ 'q' \\ %_", row.GetProperty("Note").GetString());
            Assert.Equal(int.MinValue, row.GetProperty("Count").GetInt32());
            Assert.Equal(42, row.GetProperty("MaybeCount").GetInt32());
            Assert.Equal(9007199254740993L, row.GetProperty("Big").GetInt64());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("MaybeBig").ValueKind);
            Assert.Equal(12345678901234.5678m, row.GetProperty("Amount").GetDecimal());
            Assert.Equal(-0.0001m, row.GetProperty("MaybeAmount").GetDecimal());
            Assert.Equal(1.5e-7, row.GetProperty("Ratio").GetDouble());
            Assert.True(row.GetProperty("Flag").GetBoolean());
            Assert.False(row.GetProperty("MaybeFlag").GetBoolean());
            Assert.Equal(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), row.GetProperty("Token").GetGuid());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("MaybeToken").ValueKind);
            Assert.Equal("2026-12-04T10:30:00.123Z", row.GetProperty("At").GetString());
            Assert.Equal("2025-12-31T21:00:00Z", row.GetProperty("MaybeAt").GetString());
            Assert.Equal("2026-06-01T12:00:00Z", row.GetProperty("Utc").GetString());
            Assert.Equal("2026-02-28", row.GetProperty("Day").GetString());
            Assert.Equal(7, row.GetProperty("Shade").GetInt32());
            Assert.Equal(2, row.GetProperty("MaybeShade").GetInt32());
            using var expected = JsonDocument.Parse("""{"s":"x","a":[1,2,{"b":null}]}""");
            Assert.True(JsonElement.DeepEquals(expected.RootElement, row.GetProperty("Data")));
            Assert.Equal(JsonValueKind.Null, row.GetProperty("MaybeData").ValueKind);
            Assert.Equal("C-1", row.GetProperty("Code").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("BucketId").ValueKind);
        }
    }

    [Fact]
    public async Task Typed_repository_round_trips_every_member_and_honors_the_tenant()
    {
        var ctx = NewContext();
        var repo = new KeelRepository<AllTypes>(pg.App, Pg);
        var original = new AllTypes
        {
            Name = "Typed", Note = null, Count = 7, MaybeCount = null, Big = long.MaxValue, MaybeBig = -1,
            Amount = 99999999999999.9999m, MaybeAmount = null, Ratio = double.Epsilon, MaybeRatio = -0.5,
            Flag = false, MaybeFlag = null, Token = Guid.NewGuid(), MaybeToken = Guid.NewGuid(),
            At = new DateTimeOffset(2026, 3, 1, 8, 0, 0, 123, TimeSpan.FromHours(2)), MaybeAt = null,
            Utc = new DateTime(2026, 3, 1, 6, 0, 0, DateTimeKind.Utc), Day = new DateOnly(2024, 2, 29), MaybeDay = DateOnly.MinValue,
            Shade = Shade.Green, MaybeShade = null, Data = JsonDocument.Parse("[true,\"x\"]").RootElement, MaybeData = null, Code = "R",
        };
        var stored = await repo.InsertAsync(ctx, original);
        Assert.NotEqual(Guid.Empty, stored.Id);
        AssertSame(original, stored);

        var loaded = await repo.GetAsync(ctx, stored.Id);
        Assert.NotNull(loaded);
        AssertSame(original, loaded);
        Assert.Null(await repo.GetAsync(NewContext(), stored.Id)); // other tenant

        loaded.Name = "Changed";
        loaded.MaybeData = JsonDocument.Parse("{\"k\":1}").RootElement;
        var updated = await repo.UpdateAsync(ctx, loaded);
        Assert.Equal("Changed", updated!.Name);
        Assert.Equal(1, updated.MaybeData!.Value.GetProperty("k").GetInt32());

        var found = await repo.QueryAsync(ctx, Crit.Eq(AllTypes.Fields.Name, Operand.Of("Changed")));
        Assert.Equal(stored.Id, Assert.Single(found).Id);
        Assert.True(await repo.DeleteAsync(ctx, stored.Id));
        Assert.False(await repo.DeleteAsync(ctx, stored.Id));
    }

    private static void AssertSame(AllTypes expected, AllTypes actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Note, actual.Note);
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected.MaybeCount, actual.MaybeCount);
        Assert.Equal(expected.Big, actual.Big);
        Assert.Equal(expected.MaybeBig, actual.MaybeBig);
        Assert.Equal(expected.Amount, actual.Amount);
        Assert.Equal(expected.MaybeAmount, actual.MaybeAmount);
        Assert.Equal(expected.Ratio, actual.Ratio);
        Assert.Equal(expected.MaybeRatio, actual.MaybeRatio);
        Assert.Equal(expected.Flag, actual.Flag);
        Assert.Equal(expected.MaybeFlag, actual.MaybeFlag);
        Assert.Equal(expected.Token, actual.Token);
        Assert.Equal(expected.MaybeToken, actual.MaybeToken);
        Assert.Equal(expected.At.UtcTicks, actual.At.UtcTicks);
        Assert.Equal(TimeSpan.Zero, actual.At.Offset);
        Assert.Equal(expected.MaybeAt, actual.MaybeAt);
        Assert.Equal(expected.Utc, actual.Utc);
        Assert.Equal(DateTimeKind.Utc, actual.Utc.Kind);
        Assert.Equal(expected.Day, actual.Day);
        Assert.Equal(expected.MaybeDay, actual.MaybeDay);
        Assert.Equal(expected.Shade, actual.Shade);
        Assert.Equal(expected.MaybeShade, actual.MaybeShade);
        Assert.True(JsonElement.DeepEquals(expected.Data, actual.Data));
        Assert.Equal(expected.MaybeData.HasValue, actual.MaybeData.HasValue);
        Assert.Equal(expected.Code, actual.Code);
    }

    [Fact]
    public async Task Rows_project_reference_display_and_groups_lookup_work()
    {
        var ctx = NewContext();
        var bucket = await CreateAsync(pg, Bucket.Descriptor, $$"""{"Name":"Blue bucket","OwnerId":"{{ctx.UserId}}"}""", Admin(Bucket.Descriptor), ctx);
        var bucketId = bucket.GetProperty("Id").GetGuid();
        for (var i = 0; i < 5; i++)
            await CreateAsync(pg, Probe, $$"""
                {"Name":"P{{i}}","Token":"{{Guid.NewGuid()}}","At":"2026-01-01T00:00:00Z","Utc":"2026-01-01T00:00:00Z","Day":"2026-01-01",
                 "Data":{},"Shade":{{(i % 2 == 0 ? 1 : 7)}},"Amount":{{i}}.5,"BucketId":{{(i < 3 ? $"\"{bucketId}\"" : "null")}}}
                """, Admin(Probe), ctx);

        var request = new QueryRequest { Sort = [new SortSpec(AllTypes.Fields.Name)], Take = 10 };
        using var rows = await Json(w => pg.Executor.QueryAsync(Probe, request, Admin(Probe), ctx, w));
        var list = rows.RootElement.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(5, list.Count);
        Assert.Equal("Blue bucket", list[0].GetProperty("Bucket.Name").GetString());
        Assert.Equal(JsonValueKind.Null, list[4].GetProperty("Bucket.Name").ValueKind);
        Assert.Equal(JsonValueKind.Null, rows.RootElement.GetProperty("next").ValueKind);

        var groups = new QueryRequest { GroupBy = AllTypes.Fields.Shade, Aggregates = [new AggregateSpec(AllTypes.Fields.Amount, AggregateFunction.Sum)] };
        using var g = await Json(w => pg.Executor.QueryAsync(Probe, groups, Admin(Probe), ctx, w));
        Assert.Equal("""{"groups":[{"key":1,"count":3,"aggregates":{"Sum(Amount)":7.5000}},{"key":7,"count":2,"aggregates":{"Sum(Amount)":5.0000}}],"truncated":false}""",
            g.RootElement.GetRawText());

        using var lookup = await Json(w => pg.Executor.WriteLookupAsync(Pg.BuildLookup(Probe, "p3", 10, Admin(Probe), ctx), ctx, w));
        var item = Assert.Single(lookup.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("P3", item.GetProperty("Name").GetString());
    }

    [Fact]
    public async Task Other_tenants_objects_are_not_found_and_delete_reports_404()
    {
        var ctx = NewContext();
        var created = await CreateAsync(pg, Category.Descriptor, """{"Name":"Mine"}""", Admin(Category.Descriptor), ctx);
        var id = created.GetProperty("Id").GetGuid();
        var other = NewContext();
        await Assert.ThrowsAsync<KeelNotFoundException>(() => GetAsync(pg, Category.Descriptor, id, Admin(Category.Descriptor), other));
        await Assert.ThrowsAsync<KeelNotFoundException>(() =>
            pg.Executor.DeleteAsync(Pg.BuildDelete(Category.Descriptor, id, Admin(Category.Descriptor), other), other));
        await pg.Executor.DeleteAsync(Pg.BuildDelete(Category.Descriptor, id, Admin(Category.Descriptor), ctx), ctx);
        await Assert.ThrowsAsync<KeelNotFoundException>(() => GetAsync(pg, Category.Descriptor, id, Admin(Category.Descriptor), ctx));
    }

    [Fact]
    public async Task Statements_must_be_bound_to_the_request_tenant_and_conflicts_map_to_409()
    {
        var ctx = NewContext();
        var spec = Pg.BuildGetById(Category.Descriptor, Guid.NewGuid(), Admin(Category.Descriptor), NewContext());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Json(w => pg.Executor.WriteObjectAsync(spec, ctx, w)));

        var created = await CreateAsync(pg, Category.Descriptor, """{"Name":"Dup"}""", Admin(Category.Descriptor), ctx);
        var dup = $$"""{"Id":"{{created.GetProperty("Id").GetGuid()}}","Name":"Dup"}""";
        var ex = await Assert.ThrowsAsync<KeelConflictException>(() => CreateAsync(pg, Category.Descriptor, dup, Admin(Category.Descriptor), ctx));
        Assert.Equal(409, ex.StatusCode);
    }
}
