using Keel.Data.Postgres;
using Keel.Data.Postgres.Settings;
using Keel.Runtime.Data;
using Keel.Runtime.Text;
using Npgsql;
using static Keel.Data.Tests.Postgres.ExecutorTests;

namespace Keel.Data.Tests.Postgres;

/// <summary>User-facing sort order (<see cref="CriteriaContext.SortCollation"/>): ORDER BY and the keyset comparison use the same ICU
/// collation, equality stays code point; pages are complete and in the server's collated order, also with NULLs and exact duplicates.</summary>
public sealed class SortCollationTests(PostgresFixture pg)
{
    private static readonly EntityDescriptor Probe = AllTypes.Descriptor;

    private static readonly string[] Names =
    [
        "Zeytin", "Çay", "cay", "Cay", "Dere", "Ördek", "Ozan", "oda", "Şeker", "Sabun", "Üzüm", "Uçak", "İnci", "Irmak", "ırmak", "ilik",
        "Ğ", "Gül", "gül", "Äpfel", "Apfel", "Zebra", "Straße", "Strasse", "émile", "Emil", "eagle", "Éclair", "zz", "ZZ", "123", "Ölçü",
    ];

    [Fact]
    public async Task Server_offers_icu_collations_and_locales_resolve_to_them()
    {
        var available = await PgCollations.IcuAsync(pg.App);
        Assert.Contains("und-x-icu", available);
        Assert.Equal("tr-x-icu", SortCollations.For("tr", available));
        Assert.Equal("tr-TR-x-icu", SortCollations.For("tr-TR", available));
        Assert.Equal("de-CH-x-icu", SortCollations.For("de-CH", available));
        Assert.Equal("de-x-icu", SortCollations.For("de-XX", available));
        Assert.Equal("und-x-icu", SortCollations.For("qq", available));
        Assert.Null(SortCollations.For("tr", new HashSet<string>()));
    }

    [Theory]
    [InlineData("tr-x-icu", false)]
    [InlineData("tr-x-icu", true)]
    [InlineData("de-x-icu", false)]
    [InlineData(null, false)]
    public async Task Keyset_pages_follow_the_collated_order(string? collation, bool descending)
    {
        var ctx = NewContext() with { SortCollation = collation };
        await SeedAsync(ctx);
        var expected = await ServerOrderAsync(ctx, collation, descending);

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var request = new QueryRequest
            {
                Sort = [new SortSpec(AllTypes.Fields.Note, descending)], Select = [AllTypes.Fields.Id, AllTypes.Fields.Note], Take = 5, After = cursor,
            };
            using var doc = await Json(w => pg.Executor.QueryAsync(Probe, request, Admin(Probe), ctx, w));
            seen.AddRange(doc.RootElement.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Id").GetGuid()));
            cursor = doc.RootElement.GetProperty("next").GetString();
        }
        while (cursor is not null);

        Assert.Equal(expected.Select(e => e.Id), seen);
        if (collation == "tr-x-icu" && !descending)
        {
            var notes = expected.Select(e => e.Note).ToList();
            Assert.True(notes.IndexOf("Çay") < notes.IndexOf("Dere"));     // Ç between C and D, not after Z
            Assert.True(notes.IndexOf("ırmak") < notes.IndexOf("İnci"));   // Turkish: ı before i
            Assert.True(notes.IndexOf("Zebra") > notes.IndexOf("Üzüm"));
        }
        if (collation is null) Assert.True(expected.FindIndex(e => e.Note == "Çay") > expected.FindIndex(e => e.Note == "zz"));
    }

    [Fact]
    public async Task A_cursor_of_one_collation_is_rejected_under_another()
    {
        var ctx = NewContext() with { SortCollation = "tr-x-icu" };
        await SeedAsync(ctx);
        var request = new QueryRequest { Sort = [new SortSpec(AllTypes.Fields.Note, false)], Select = [AllTypes.Fields.Id], Take = 5 };
        using var first = await Json(w => pg.Executor.QueryAsync(Probe, request, Admin(Probe), ctx, w));
        var next = first.RootElement.GetProperty("next").GetString();
        var other = ctx with { SortCollation = null };
        await Assert.ThrowsAsync<KeelQueryException>(() =>
            Json(w => pg.Executor.QueryAsync(Probe, new QueryRequest { Sort = request.Sort, Select = request.Select, Take = 5, After = next }, Admin(Probe), other, w)));
    }

    private async Task<List<(Guid Id, string? Note)>> ServerOrderAsync(CriteriaContext ctx, string? collation, bool descending)
    {
        await using var connection = await pg.App.OpenConnectionAsync();
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(ctx));
        var collate = collation is null ? "" : $" COLLATE \"{collation}\"";
        var select = new NpgsqlBatchCommand(
            $"SELECT id, note FROM probe.all_types WHERE tenant_id = $1 ORDER BY note{collate} {(descending ? "DESC" : "ASC")} NULLS LAST, id");
        select.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = ctx.TenantId });
        batch.BatchCommands.Add(select);
        await using var reader = await batch.ExecuteReaderAsync();
        await reader.NextResultAsync();
        var rows = new List<(Guid, string?)>();
        while (await reader.ReadAsync()) rows.Add((reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        return rows;
    }

    /// <summary>Every name twice (exact duplicates tie on the sort key) plus three NULLs.</summary>
    private async Task SeedAsync(CriteriaContext ctx)
    {
        await using var connection = await pg.App.OpenConnectionAsync();
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(ctx));
        foreach (var note in Names.Concat(Names).Append(null).Append(null).Append(null))
        {
            var id = Guid.NewGuid();
            var insert = new NpgsqlBatchCommand("""
                INSERT INTO probe.all_types (tenant_id, id, name, note, count, big, amount, ratio, flag, token, at, utc, day, shade, data)
                VALUES ($1, $2, 'seed', $3, 0, 0, 0, 0, false, $2, now(), now(), CURRENT_DATE, 1, '{}')
                """);
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = ctx.TenantId });
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
            insert.Parameters.Add(note is null ? PgValues.Null(DataType.String) : new NpgsqlParameter<string> { TypedValue = note });
            batch.BatchCommands.Add(insert);
        }
        await batch.ExecuteNonQueryAsync();
    }
}
