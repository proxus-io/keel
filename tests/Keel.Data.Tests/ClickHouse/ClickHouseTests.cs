using System.Buffers;
using System.Text.Json;
using Keel.Data.ClickHouse;

namespace Keel.Data.Tests.ClickHouse;

public sealed class ClickHouseTests(ClickHouseFixture ch)
{
    private static readonly EntityDescriptor SignalEntity = Signal.Descriptor;
    /// <summary>
    /// UTC midnight three days ago: the anchor of every test that writes <see cref="Signal"/> rows. <see cref="Signal"/> has
    /// <c>TtlDays = 30</c>, and ClickHouse drops expired rows when it writes the part, so a fixed date makes those tests start
    /// failing 30 days after it was written. Three days back keeps <c>T0 + 2 days</c> in the past.
    /// </summary>
    internal static readonly DateTimeOffset RecentDay = new(DateTime.UtcNow.Date.AddDays(-3), TimeSpan.Zero);
    private static readonly DateTimeOffset T0 = RecentDay.AddHours(8).AddMinutes(15).AddSeconds(30).AddMilliseconds(123);

    /// <summary>The JSON text form of a DateTime64(3) value.</summary>
    internal static string Iso(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

    internal static Signal Full(Guid source, DateTimeOffset at, string kind = "temp") => new()
    {
        Source = source, Kind = kind, Label = "a\tb\\c'd\n✓", Count = int.MinValue, MaybeCount = 5, Big = long.MaxValue, MaybeBig = -7,
        Amount = 99999999999999.9999m, MaybeAmount = -0.0001m, Value = Math.PI, MaybeValue = -0.0, Flag = true, MaybeFlag = false,
        Token = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"), MaybeToken = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"),
        At = at, MaybeAt = at.AddDays(-1), Day = new DateOnly(1900, 2, 28), MaybeDay = new DateOnly(2299, 12, 31),
        Shade = Shade.Blue, MaybeShade = Shade.Red, Data = JsonDocument.Parse("""{"x":[1,2,null],"y":"z"}""").RootElement,
    };

    internal static Signal Nulls(Guid source, DateTimeOffset at) => new()
    {
        Source = source, Kind = "", Count = 0, Big = 0, Amount = 0, Value = 0, Flag = false, Token = Guid.Empty, At = at,
        Day = new DateOnly(1970, 1, 1), Shade = Shade.Green,
    };

    internal static async Task InsertAsync(ClickHouseClient client, CriteriaContext ctx, IEnumerable<Signal> rows, string? token = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var sink = new RowBinarySink(SignalEntity, buffer);
        foreach (var row in rows)
        {
            sink.BeginRow(ctx.TenantId);
            row.Write(sink);
            sink.EndRow();
        }
        await client.InsertRowBinaryAsync(ClickHouseDdl.TableName(SignalEntity), RowBinarySink.Columns(SignalEntity), buffer.WrittenMemory, token);
    }

    private async Task<List<JsonElement>> QueryAsync(CriteriaContext ctx, QueryRequest request, EntityPermissions? perms = null)
    {
        using var doc = await Json(w => ch.Executor.QueryAsync(SignalEntity, request, perms ?? Admin(SignalEntity), ctx, w));
        return [.. doc.RootElement.GetProperty("rows").EnumerateArray().Select(e => e.Clone())];
    }

    [Fact]
    public void Uuid_is_encoded_as_two_little_endian_halves()
    {
        var buffer = new ArrayBufferWriter<byte>();
        RowBinary.WriteUuid(buffer, Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"));
        Assert.Equal(Convert.FromHexString("7766554433221100ffeeddccbbaa9988"), buffer.WrittenSpan.ToArray());
        buffer.Clear();
        RowBinary.WriteString(buffer, new string('x', 200));
        Assert.Equal([0xC8, 0x01], buffer.WrittenSpan[..2].ToArray()); // LEB128(200)
    }

    [Fact]
    public async Task Every_data_type_round_trips_through_row_binary_including_uuid_and_nulls()
    {
        var ctx = NewContext();
        Guid a = Guid.Parse("10000000-0000-0000-0000-000000000000"), b = Guid.Parse("20000000-0000-0000-0000-000000000000");
        await InsertAsync(ch.Client, ctx, [Full(a, T0), Nulls(b, T0)]);

        var rows = await QueryAsync(ctx, new QueryRequest { From = T0.AddHours(-1), To = T0.AddHours(1) });
        Assert.Equal(2, rows.Count);
        var full = rows[0];
        Assert.Equal(a, full.GetProperty("Source").GetGuid());
        Assert.Equal("temp", full.GetProperty("Kind").GetString());
        Assert.Equal("a\tb\\c'd\n✓", full.GetProperty("Label").GetString());
        Assert.Equal(int.MinValue, full.GetProperty("Count").GetInt32());
        Assert.Equal(5, full.GetProperty("MaybeCount").GetInt32());
        Assert.Equal(long.MaxValue, full.GetProperty("Big").GetInt64());
        Assert.Equal(-7, full.GetProperty("MaybeBig").GetInt64());
        Assert.Equal(99999999999999.9999m, full.GetProperty("Amount").GetDecimal());
        Assert.Equal(-0.0001m, full.GetProperty("MaybeAmount").GetDecimal());
        Assert.Equal(Math.PI, full.GetProperty("Value").GetDouble());
        Assert.True(full.GetProperty("Flag").GetBoolean());
        Assert.False(full.GetProperty("MaybeFlag").GetBoolean());
        Assert.Equal(Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"), full.GetProperty("Token").GetGuid());
        Assert.Equal(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), full.GetProperty("MaybeToken").GetGuid());
        Assert.Equal(Iso(T0), full.GetProperty("At").GetString());
        Assert.Equal(Iso(T0.AddDays(-1)), full.GetProperty("MaybeAt").GetString());
        Assert.Equal("1900-02-28", full.GetProperty("Day").GetString());
        Assert.Equal("2299-12-31", full.GetProperty("MaybeDay").GetString());
        Assert.Equal(7, full.GetProperty("Shade").GetInt32());
        Assert.Equal(1, full.GetProperty("MaybeShade").GetInt32());
        using (var data = JsonDocument.Parse("""{"y":"z","x":[1,2,null]}"""))
            Assert.True(JsonElement.DeepEquals(data.RootElement, full.GetProperty("Data")));

        var nulls = rows[1];
        foreach (var name in new[] { "Label", "MaybeCount", "MaybeBig", "MaybeAmount", "MaybeValue", "MaybeFlag", "MaybeToken", "MaybeAt", "MaybeDay", "MaybeShade", "Data" })
            Assert.Equal(JsonValueKind.Null, nulls.GetProperty(name).ValueKind);
        Assert.Equal(Guid.Empty, nulls.GetProperty("Token").GetGuid());
        Assert.Equal("1970-01-01", nulls.GetProperty("Day").GetString());

        // The server's own text form of the stored UUIDs proves the RowBinary byte order (not just a symmetric round trip).
        Assert.Equal("00112233-4455-6677-8899-aabbccddeeff\t0f8fad5b-d9cb-469f-a165-70867728950e\t" + ctx.TenantId.ToString("D"),
            await ch.Client.QueryScalarAsync($"SELECT toString(token), toString(maybe_token), toString(tenant_id) FROM probe.signal WHERE source = '{a}' AND tenant_id = '{ctx.TenantId}'"));
    }

    [Fact]
    public async Task Telemetry_query_requires_and_applies_the_time_range_and_the_tenant()
    {
        var ctx = NewContext();
        var source = Guid.NewGuid();
        await InsertAsync(ch.Client, ctx, [Full(source, T0.AddDays(-10)), Full(source, T0.AddMinutes(-5), "rpm"), Full(source, T0), Full(source, T0.AddDays(1))]);
        await InsertAsync(ch.Client, NewContext(), [Full(source, T0.AddMinutes(-1))]); // other tenant, inside the range

        var rows = await QueryAsync(ctx, new QueryRequest { From = T0.AddDays(-1), To = T0.AddSeconds(1), Sort = [new SortSpec(Signal.Fields.At, true)] });
        Assert.Equal([Iso(T0), Iso(T0.AddMinutes(-5))], rows.Select(r => r.GetProperty("At").GetString()));

        var filtered = await QueryAsync(ctx, new QueryRequest
        {
            From = T0.AddDays(-1), To = T0.AddSeconds(1),
            Filter = Crit.Eq(Signal.Fields.Label, Operand.Of("a\tb\\c'd\n✓")), // escaped parameter text
            Select = [Signal.Fields.Kind],
        });
        Assert.Equal(2, filtered.Count);
        Assert.All(filtered, r => Assert.Single(r.EnumerateObject()));

        await Assert.ThrowsAsync<KeelQueryException>(() => QueryAsync(ctx, new QueryRequest()));
        await Assert.ThrowsAsync<KeelQueryException>(() => QueryAsync(ctx, new QueryRequest { From = T0.AddDays(-40), To = T0 }));

        var groups = new QueryRequest
        {
            From = T0.AddDays(-30), To = T0.AddDays(2), GroupBy = Signal.Fields.Kind,
            Aggregates = [new AggregateSpec(Signal.Fields.Value, AggregateFunction.Avg), new AggregateSpec(Signal.Fields.Count, AggregateFunction.Sum)],
        };
        using var g = await Json(w => ch.Executor.QueryAsync(SignalEntity, groups, Admin(SignalEntity), ctx, w));
        Assert.False(g.RootElement.GetProperty("truncated").GetBoolean());
        var list = g.RootElement.GetProperty("groups").EnumerateArray().ToList();
        Assert.Equal(["rpm", "temp"], list.Select(x => x.GetProperty("key").GetString()));
        Assert.Equal([1L, 3L], list.Select(x => x.GetProperty("count").GetInt64()));
        Assert.Equal([-2147483648L, -6442450944L], list.Select(x => x.GetProperty("aggregates").GetProperty("Sum(Count)").GetInt64()));
        Assert.All(list, x => Assert.Equal(Math.PI, x.GetProperty("aggregates").GetProperty("Avg(Value)").GetDouble(), 12));
    }

    [Fact]
    public async Task Keyset_paging_over_telemetry_visits_every_row_once()
    {
        var ctx = NewContext();
        var source = Guid.NewGuid();
        await InsertAsync(ch.Client, ctx, Enumerable.Range(0, 95).Select(i => Full(source, T0.AddSeconds(i))));
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var request = new QueryRequest { From = T0, To = T0.AddHours(1), Take = 10, After = cursor, Select = [Signal.Fields.At] };
            using var doc = await Json(w => ch.Executor.QueryAsync(SignalEntity, request, Admin(SignalEntity), ctx, w));
            seen.AddRange(doc.RootElement.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("At").GetString()!));
            cursor = doc.RootElement.GetProperty("next").GetString();
        }
        while (cursor is not null);
        // Every row exactly once (the inclusive keyset re-admits the cursor row; the tie count in the cursor skips it), in order.
        Assert.Equal(95, seen.Count);
        Assert.Equal(95, seen.Distinct().Count());
        Assert.Equal(seen.Order(StringComparer.Ordinal), seen);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(10)]
    public async Task Keyset_paging_over_rows_tied_on_every_key_returns_each_row_once_and_ends(int take)
    {
        // Telemetry has no unique key: rows equal on (Source, Kind, At) — exact duplicates and rows differing only in Value — span
        // page boundaries. Before the tie count, take=1 returned the same row and cursor forever.
        var ctx = NewContext();
        var source = Guid.NewGuid();
        Signal Row(DateTimeOffset at, double value) { var s = Full(source, at); s.Value = value; return s; }
        List<Signal> rows = [Row(T0, 1), Row(T0, 1), Row(T0, 1), Row(T0, 2), Row(T0, 3), Row(T0.AddSeconds(1), 1), Row(T0.AddSeconds(1), 1), Row(T0.AddSeconds(2), 5)];
        await InsertAsync(ch.Client, ctx, rows);
        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            Assert.True(++pages <= rows.Count + 1, "paging did not end");
            var request = new QueryRequest { From = T0, To = T0.AddHours(1), Take = take, After = cursor, Select = [Signal.Fields.At, Signal.Fields.Value] };
            using var doc = await Json(w => ch.Executor.QueryAsync(SignalEntity, request, Admin(SignalEntity), ctx, w));
            seen.AddRange(doc.RootElement.GetProperty("rows").EnumerateArray()
                .Select(r => r.GetProperty("At").GetString() + "|" + r.GetProperty("Value").GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture)));
            cursor = doc.RootElement.GetProperty("next").GetString();
        }
        while (cursor is not null);
        var expected = rows.Select(r => r.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture)
            + "|" + r.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, seen.Order(StringComparer.Ordinal).ToList());
        Assert.Equal(seen.Order(StringComparer.Ordinal), seen); // keys, then the readable tiebreakers: a deterministic order
    }

    [Fact]
    public async Task Same_deduplication_token_stores_a_block_once()
    {
        var ctx = NewContext();
        var rows = new[] { Full(Guid.NewGuid(), T0), Full(Guid.NewGuid(), T0) };
        await InsertAsync(ch.Client, ctx, rows, "dedup-" + ctx.TenantId.ToString("N"));
        await InsertAsync(ch.Client, ctx, rows, "dedup-" + ctx.TenantId.ToString("N")); // retry of the same block
        Assert.Equal("2", await CountAsync(ctx));
        await InsertAsync(ch.Client, ctx, rows, "other-" + ctx.TenantId.ToString("N"));
        Assert.Equal("4", await CountAsync(ctx));
    }

    internal Task<string> CountAsync(CriteriaContext ctx) =>
        ch.Client.QueryScalarAsync($"SELECT count() FROM probe.signal WHERE tenant_id = '{ctx.TenantId}'");
}
