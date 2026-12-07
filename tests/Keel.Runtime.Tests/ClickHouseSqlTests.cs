using Keel.Runtime.Data;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>Golden SQL for ClickHouse: telemetry rows/keyset/rollups with the mandatory time window, entity queries, inserts.</summary>
public sealed class ClickHouseSqlTests
{
    private static readonly EntityDescriptor R = SensorReading.Descriptor;
    private static readonly EntityPermissions Operator = As(R, SampleRoles.TelemetryOperator);
    private const string Dt = "DateTime64(3, 'UTC')";
    private const string RowsPrefix = "SELECT t.`device_id`, t.`metric`, t.`value`, t.`quality`, t.`timestamp` FROM `telemetry`.`sensor_reading` AS t "
        + "WHERE t.`tenant_id` = {p1:UUID} AND t.`timestamp` >= {p2:" + Dt + "} AND t.`timestamp` < {p3:" + Dt + "} AND t.`metric` = {p4:String}";
    // Keyset keys (the ORDER BY key), then the remaining readable members as deterministic tiebreakers inside a full tie.
    private const string RowsOrderBy = " ORDER BY t.`device_id` ASC, t.`metric` ASC, t.`timestamp` ASC, t.`value` ASC, t.`quality` ASC";
    private const string RowsOrder = RowsOrderBy + " LIMIT 101";

    private static QueryRequest Window(int days = 1, string? after = null) =>
        new() { From = Now.AddDays(-days), To = Now, Filter = Crit.Eq("Metric", Operand.Of("temp")), After = after };

    [Fact]
    public void TelemetryRows_TenantAndTimeWindow_OrderByKey()
    {
        var spec = ClickHouse.BuildRows(R, Window(), Operator, Context);
        Golden(spec, RowsPrefix + RowsOrder,
            $"p1:Guid={T}", "p2:DateTime=2026-12-03T10:30:00.0000000+00:00", "p3:DateTime=2026-12-04T10:30:00.0000000+00:00", "p4:String=temp");
        Assert.Equal("DeviceId:Guid, Metric:String, Value:Double, Quality:Int32, Timestamp:DateTime", Columns(spec));
        Assert.Equal([0, 1, 4], spec.Page!.CursorColumns);
    }

    [Fact]
    public void TelemetryKeyset_IsInclusive_AndSkipsTheTiesAlreadyReturned()
    {
        var page = ClickHouse.BuildRows(R, Window(), Operator, Context).Page!;
        Assert.True(page.CountsTies);
        var keys = new[] { TypedValue.Guid(UserId), TypedValue.String("temp"), TypedValue.DateTime(Now) };
        // The last row of page 1 was the only one with its keys: page 2 re-admits the tie group and skips that one row.
        var cursor = page.CreateCursor(keys, trailingTies: 1);
        var inclusive = RowsPrefix + " AND (t.`device_id` > {p5:UUID} OR (t.`device_id` = {p5:UUID} AND t.`metric` > {p6:String})"
            + " OR (t.`device_id` = {p5:UUID} AND t.`metric` = {p6:String} AND t.`timestamp` > {p7:" + Dt + "})"
            + " OR (t.`device_id` = {p5:UUID} AND t.`metric` = {p6:String} AND t.`timestamp` = {p7:" + Dt + "}))" + RowsOrderBy;
        string[] parameters = [$"p1:Guid={T}", "p2:DateTime=2026-12-03T10:30:00.0000000+00:00", "p3:DateTime=2026-12-04T10:30:00.0000000+00:00",
            "p4:String=temp", $"p5:Guid={U}", "p6:String=temp", "p7:DateTime=2026-12-04T10:30:00.0000000+00:00"];
        var second = ClickHouse.BuildRows(R, Window(after: cursor), Operator, Context);
        Golden(second, inclusive + " LIMIT 101 OFFSET 1", parameters);

        // A page that lies entirely inside the cursor's tie group adds its rows to the count; a page ending on new keys restarts it.
        var third = ClickHouse.BuildRows(R, Window(after: second.Page!.CreateCursor(keys, trailingTies: 100)), Operator, Context);
        Golden(third, inclusive + " LIMIT 101 OFFSET 101", parameters);
        var later = new[] { TypedValue.Guid(UserId), TypedValue.String("temp"), TypedValue.DateTime(Now.AddSeconds(1)) };
        var fourth = ClickHouse.BuildRows(R, Window(after: third.Page!.CreateCursor(later, trailingTies: 2)), Operator, Context);
        Assert.EndsWith(" LIMIT 101 OFFSET 2", fourth.Sql);

        // Tie counts exist only in telemetry cursors: a keyed entity rejects a cursor that carries one.
        var codec = ClickHouse.Cursors;
        var binding = new byte[32];
        var withTies = codec.Encode(binding, [TypedValue.Int32(1)], ties: 3);
        Assert.Throws<KeelQueryException>(() => codec.Decode(withTies, binding, [(DataType.Int32, false)]));
        Assert.Equal(1, codec.Decode(withTies, binding, [(DataType.Int32, false)], out var ties)[0].AsInt32);
        Assert.Equal(3, ties);
    }

    [Fact]
    public void TelemetryRows_ClientSort_GetsKeyTiebreakers()
    {
        var spec = ClickHouse.BuildRows(R, new QueryRequest { From = Now.AddDays(-1), To = Now, Sort = [new("Timestamp", true)], Select = ["Value"] }, Operator, Context);
        Assert.EndsWith(" ORDER BY t.`timestamp` DESC, t.`device_id` ASC, t.`metric` ASC, t.`value` ASC, t.`quality` ASC LIMIT 101", spec.Sql);
        Assert.Equal("Value:Double, Timestamp*:DateTime, DeviceId*:Guid, Metric*:String", Columns(spec));
    }

    [Fact]
    public void TelemetryRollup_Groups()
    {
        var spec = ClickHouse.BuildGroups(R, new QueryRequest
        {
            From = Now.AddDays(-90), To = Now, GroupBy = "Metric",
            Aggregates = [new("Value", AggregateFunction.Avg), new("Value", AggregateFunction.Min), new("Quality", AggregateFunction.Sum)],
        }, Operator, Context);
        Golden(spec,
            "SELECT t.`metric`, count(*), avg(t.`value`), min(t.`value`), sum(t.`quality`) FROM `telemetry`.`sensor_reading` AS t "
            + "WHERE t.`tenant_id` = {p1:UUID} AND t.`timestamp` >= {p2:" + Dt + "} AND t.`timestamp` < {p3:" + Dt + "} "
            + "GROUP BY t.`metric` ORDER BY t.`metric` ASC LIMIT 1001",
            $"p1:Guid={T}", "p2:DateTime=2026-09-05T10:30:00.0000000+00:00", "p3:DateTime=2026-12-04T10:30:00.0000000+00:00");
        Assert.Equal("Metric:String, count:Int64, Avg(Value):Double, Min(Value):Double, Sum(Quality):Int64", Columns(spec));
    }

    [Theory]
    [InlineData(null, 1, "require 'from' and 'to'")]
    [InlineData(-1, 0, "'to' must be later than 'from'")]
    [InlineData(32, 0, "exceeds the maximum of 31 days")]
    public void TelemetryWindow_IsMandatoryAndBounded(int? fromDaysAgo, int toDaysAgo, string message)
    {
        var request = new QueryRequest { From = fromDaysAgo is { } f ? Now.AddDays(-f) : null, To = Now.AddDays(-toDaysAgo) };
        Assert.Contains(message, Assert.Throws<KeelQueryException>(() => ClickHouse.BuildRows(R, request, Operator, Context)).Message);
        Assert.Contains("366 days", Assert.Throws<KeelQueryException>(() =>
            ClickHouse.BuildGroups(R, new QueryRequest { From = Now.AddDays(-400), To = Now, GroupBy = "Metric" }, Operator, Context)).Message);
        var custom = new SqlCompiler(Registry, ClickHouseDialect.Instance, new SqlCompilerOptions { CursorKey = CursorKey, MaxTelemetryRowRange = TimeSpan.FromDays(400) });
        Assert.NotNull(custom.BuildRows(R, new QueryRequest { From = Now.AddDays(-399), To = Now }, Operator, Context));
    }

    [Fact]
    public void Telemetry_TypeDeny_Is403()
    {
        Assert.Throws<KeelForbiddenException>(() => ClickHouse.BuildRows(R, Window(), As(R, SampleRoles.Viewer), Context));
        Assert.Throws<KeelForbiddenException>(() => ClickHouse.BuildRows(R, Window(), As(R, SampleRoles.TelemetryOperator, SampleRoles.Viewer), Context));
    }

    [Fact]
    public void EntityRows_UseJoinUseNulls()
    {
        var p = Product.Descriptor;
        Golden(ClickHouse.BuildRows(p, new QueryRequest { Filter = Crit.StartsWith("Name", "Dr") }, As(p, SampleRoles.Sales), Context),
            "SELECT t.`id`, t.`name`, t.`sku`, t.`price`, t.`stock`, t.`status`, t.`category_id`, j1.`name`, t.`owner_id`, t.`released_on`, t.`attributes`, t.`updated_at`, t.`supplier_notes`, t.`photo_id` "
            + "FROM `inventory`.`product` AS t LEFT JOIN `inventory`.`category` AS j1 ON j1.`tenant_id` = t.`tenant_id` AND j1.`id` = t.`category_id` "
            + "WHERE t.`tenant_id` = {p1:UUID} AND lowerUTF8(replaceAll(replaceAll(t.`name`, 'İ', 'i'), 'Σ', 'σ')) LIKE lowerUTF8(replaceAll(replaceAll({p2:String}, 'İ', 'i'), 'Σ', 'σ')) ORDER BY t.`id` ASC LIMIT 101 SETTINGS join_use_nulls = 1",
            $"p1:Guid={T}", "p2:String=Dr%");
        Golden(ClickHouse.BuildRows(p, new QueryRequest { Select = ["Name"], Filter = Crit.Between("Price", Operand.Of(1m), Operand.Of(2.5m)) }, As(p, SampleRoles.Sales), Context),
            "SELECT t.`name`, t.`id` FROM `inventory`.`product` AS t WHERE t.`tenant_id` = {p1:UUID} AND t.`price` BETWEEN {p2:Decimal(18, 4)} AND {p3:Decimal(18, 4)} ORDER BY t.`id` ASC LIMIT 101",
            $"p1:Guid={T}", "p2:Decimal=1", "p3:Decimal=2.5");
    }

    [Fact]
    public void Lookup_And_Groups_OnEntity()
    {
        var c = Category.Descriptor;
        Golden(ClickHouse.BuildLookup(c, "to", 5, As(c, SampleRoles.Sales), Context),
            "SELECT t.`id`, t.`name` FROM `inventory`.`category` AS t WHERE t.`tenant_id` = {p1:UUID} AND lowerUTF8(replaceAll(replaceAll(t.`name`, 'İ', 'i'), 'Σ', 'σ')) LIKE lowerUTF8(replaceAll(replaceAll({p2:String}, 'İ', 'i'), 'Σ', 'σ')) ORDER BY t.`name` ASC, t.`id` ASC LIMIT 5",
            $"p1:Guid={T}", "p2:String=%to%");
        Assert.Throws<KeelQueryException>(() => ClickHouse.BuildLookup(R, null, 5, Operator, Context));
        Golden(ClickHouse.BuildGroups(Product.Descriptor, new QueryRequest { GroupBy = "Status", Aggregates = [new("Stock", AggregateFunction.Sum)] }, Admin(Product.Descriptor), Context),
            "SELECT t.`status`, count(*), sum(t.`stock`) FROM `inventory`.`product` AS t WHERE t.`tenant_id` = {p1:UUID} GROUP BY t.`status` ORDER BY t.`status` ASC LIMIT 1001",
            $"p1:Guid={T}");
    }

    [Fact]
    public void Insert_Telemetry_FromGeneratedWriter_WithoutBoxing()
    {
        var sink = new TypedValueSink(R);
        new SensorReading { DeviceId = UserId, Metric = "temp", Value = 1.5, Quality = 1, Timestamp = Now }.Write(sink);
        var spec = ClickHouse.BuildInsert(R, sink.Values, sink.Present, Operator, Context);
        Golden(spec,
            "INSERT INTO `telemetry`.`sensor_reading` (`tenant_id`, `device_id`, `metric`, `value`, `quality`, `timestamp`) "
            + "VALUES ({p1:UUID}, {p2:UUID}, {p3:String}, {p4:Float64}, {p5:Int32}, {p6:" + Dt + "})",
            $"p1:Guid={T}", $"p2:Guid={U}", "p3:String=temp", "p4:Double=1.5", "p5:Int32=1", "p6:DateTime=2026-12-04T10:30:00.0000000+00:00");
        Assert.Empty(spec.Columns);

        var c = Customer.Descriptor;
        var body = EntityBodyReader.Read("""{"Name":"ACME","Email":"a@b.c","Country":null}""", c, Admin(c), BodyMode.Create);
        var customer = ClickHouse.BuildInsert(body, Admin(c), Context);
        Assert.EndsWith("({p1:UUID}, {p2:UUID}, {p3:String}, {p4:String}, {p5:Nullable(String)})", customer.Sql);
        Assert.True(customer.Parameters[4].Value.IsNull);
        Assert.Throws<KeelForbiddenException>(() => ClickHouse.BuildInsert(R, sink.Values, sink.Present, As(R, SampleRoles.Viewer), Context));
    }

    [Fact]
    public void Mutations_AreNotSupported()
    {
        var p = Product.Descriptor;
        Assert.Throws<NotSupportedException>(() => ClickHouse.BuildDelete(p, Key, Admin(p), Context));
        var body = EntityBodyReader.Read("""{"Name":"x"}""", p, Admin(p), BodyMode.Update);
        Assert.Throws<NotSupportedException>(() => ClickHouse.BuildUpdate(body, Key, Admin(p), Context));
        Assert.Throws<NotSupportedException>(() => Postgres.BuildDelete(R, Key, Admin(R), Context));
    }

    [Fact]
    public void ColumnTypes()
    {
        var p = Product.Descriptor;
        string Ch(string m) => ClickHouseDialect.Instance.ColumnType(p.FindMember(m)!);
        string Pg(string m) => PostgresDialect.Instance.ColumnType(p.FindMember(m)!);
        Assert.Equal(["String", "Decimal(18, 4)", "Nullable(UUID)", "Nullable(Date32)", "Nullable(String)", "DateTime64(3, 'UTC')", "Int32"],
            new[] { "Name", "Price", "CategoryId", "ReleasedOn", "Attributes", "UpdatedAt", "Status" }.Select(Ch));
        Assert.Equal(["varchar(200)", "numeric(18,4)", "uuid", "date", "jsonb", "timestamptz", "integer"],
            new[] { "Name", "Price", "CategoryId", "ReleasedOn", "Attributes", "UpdatedAt", "Status" }.Select(Pg));
        Assert.Equal("LowCardinality(String)", ClickHouseDialect.Instance.ColumnType(R.FindMember("Metric")!));
        Assert.Equal(@"`we\`ird`", ClickHouseDialect.Instance.Quote("we`ird"));
        Assert.Equal("\"we\"\"ird\"", PostgresDialect.Instance.Quote("we\"ird"));
    }
}
