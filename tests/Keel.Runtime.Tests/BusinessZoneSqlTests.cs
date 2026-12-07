using Keel.Runtime.BusinessTime;
using Keel.Runtime.Telemetry;
using Keel.Runtime.Time;
using Sample.Inventory;
using Sample.Telemetry;

namespace Keel.Runtime.Tests;

/// <summary>
/// Per-row business time in SQL: relative periods and <c>today</c> on an entity with a business zone become one CASE branch per zone in
/// use (PostgreSQL: the zone read through the path, per hop under the caller's permissions; ClickHouse: the stored columns), the
/// organization zone for everything else; pinned zones and <c>zoneMode</c> anchor; business buckets compile to stored or instant grids.
/// </summary>
public sealed class BusinessZoneSqlTests
{
    private static readonly TimeZoneInfo Berlin = KeelTimeZones.Find("Europe/Berlin")!;
    private static readonly TimeZoneInfo Istanbul = KeelTimeZones.Find("Europe/Istanbul")!;
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 22, 30, 0, TimeSpan.Zero); // Berlin 23:30, Chicago 16:30, Istanbul 01:30 (8th)

    private static readonly WorkCalendar Shifts = new("ThreeShift", new TimeOnly(6, 0),
        [new WorkShift("Early", new TimeOnly(6, 0), new TimeOnly(14, 0), new HashSet<DayOfWeek> { DayOfWeek.Monday })], []);

    private static CriteriaContext Ctx(ZoneMode mode = ZoneMode.Business) =>
        new(UserId, Tenant, Now)
        {
            Time = new TimeAnchor(Istanbul, DayOfWeek.Monday, Istanbul),
            Business = new BusinessTimeSnapshot(["America/Chicago", "Europe/Berlin"],
                new Dictionary<string, WorkCalendar>(StringComparer.Ordinal) { ["ThreeShift"] = Shifts }),
            ZoneMode = mode,
        };

    private static SqlCommandSpec Devices(CriteriaNode filter, EntityPermissions permissions, CriteriaContext context) =>
        Postgres.BuildRows(Device.Descriptor, new QueryRequest { Filter = filter, Select = ["Name"] }, permissions, context);

    [Fact]
    public void Model_DeclaresThePaths()
    {
        Assert.Equal(BusinessZoneSource.Self, Warehouse.Descriptor.BusinessZone?.Source);
        Assert.Equal(BusinessZoneSource.Declared, Device.Descriptor.BusinessZone?.Source);
        Assert.Equal(["WarehouseId"], Device.Descriptor.BusinessZone?.Steps);
        Assert.Equal(BusinessZoneSource.Scope, SensorReading.Descriptor.BusinessZone?.Source);
        Assert.True(Warehouse.Descriptor.Members.Single(m => m.Name == "TimeZone").TimeZone);
        Assert.True(Warehouse.Descriptor.Members.Single(m => m.Name == "Calendar").WorkCalendar);
    }

    [Fact]
    public void Today_IsChosenPerRow_ThroughTheWarehouse_WithOneBranchPerZone()
    {
        var spec = Devices(Crit.InPeriod("InstalledOn", DatePeriod.Today), Admin(Device.Descriptor), Ctx());
        Assert.Contains("CASE (SELECT", spec.Sql); // the zone read through the warehouse is the CASE operand
        Assert.Contains("\"time_zone\"", spec.Sql);
        Assert.Contains(" ELSE ", spec.Sql);
        var dates = spec.Parameters.Where(p => p.DataType == DataType.Date).Select(p => p.Value.AsDate).ToList();
        // Chicago and Berlin are still on the 7th, the organization (Istanbul) is on the 8th.
        Assert.Contains(new DateOnly(2026, 12, 7), dates);
        Assert.Contains(new DateOnly(2026, 12, 8), dates);
        var zones = spec.Parameters.Where(p => p.DataType == DataType.String).Select(p => p.Value.AsString).ToList();
        Assert.Contains("Europe/Berlin", zones);
        Assert.Contains("America/Chicago", zones);
    }

    [Fact]
    public void ZoneModesAndPins_Anchor_WithoutPerRowBranches()
    {
        foreach (var ctx in new[] { Ctx(ZoneMode.Anchor), Ctx() with { Business = null } })
            Assert.DoesNotContain("CASE", Devices(Crit.InPeriod("InstalledOn", DatePeriod.Today), Admin(Device.Descriptor), ctx).Sql);
        // Products have no business zone: the anchor applies.
        Assert.DoesNotContain("CASE", Postgres.BuildRows(Product.Descriptor,
            new QueryRequest { Filter = Crit.InPeriod("ReleasedOn", DatePeriod.Today), Select = ["Name"] }, Admin(Product.Descriptor), Ctx()).Sql);
    }

    [Fact]
    public void AnUnreadableWarehouse_YieldsNoZone_SoTheRowUsesTheOrganizationZone()
    {
        var operatorPerms = As(Device.Descriptor, SampleRoles.TelemetryOperator);
        var spec = Devices(Crit.InPeriod("InstalledOn", DatePeriod.Today), operatorPerms, Ctx());
        Assert.Contains("CASE NULL WHEN", spec.Sql);
        Assert.DoesNotContain("warehouse", spec.Sql);
    }

    [Fact]
    public void CalendarPeriods_BranchPerCalendar_AndTelemetryUsesTheStoredColumns()
    {
        var pg = Devices(Crit.InPeriod("InstalledOn", DatePeriod.ProductionDay), Admin(Device.Descriptor), Ctx());
        Assert.Contains("(CASE (SELECT", pg.Sql); // the calendar operand inside the zone branch
        Assert.Contains("\"calendar\"", pg.Sql);
        var ch = ClickHouse.BuildRows(SensorReading.Descriptor, new QueryRequest
        {
            Filter = Crit.InPeriod("Timestamp", DatePeriod.ThisShift), From = Now.AddDays(-1), To = Now,
        }, Admin(SensorReading.Descriptor), Ctx());
        Assert.Contains("CASE t.`business_zone`", ch.Sql);
        Assert.Contains("t.`work_calendar`", ch.Sql);
    }

    [Fact]
    public void SeriesBuckets_PerSite_UseTheStoredProductionDateAndShift()
    {
        var request = new SeriesRequest
        {
            From = Now.AddDays(-2), To = Now, Bucket = SeriesBuckets.Shift, TimeZone = "Europe/Istanbul", ZoneMode = SeriesZoneModes.Business,
            Series = [new SeriesSpec("Value", TrendAggregate.Avg)], PerSite = ["Early", "Late", "Night"],
        };
        var plan = ClickHouse.PlanSeries(SensorReading.Descriptor, request, Admin(SensorReading.Descriptor));
        Assert.True(plan.Buckets.PerSite);
        var spec = ClickHouse.BuildSeries(plan, Ctx());
        Assert.Contains("t.`production_date`", spec.Sql);
        Assert.Contains("t.`shift`", spec.Sql);
        Assert.Contains("HAVING __keel_slot >= 0", spec.Sql);

        var grid = ClickHouse.PlanSeries(SensorReading.Descriptor, new SeriesRequest
        {
            From = Now.AddDays(-2), To = Now, Bucket = SeriesBuckets.ProductionDay, TimeZone = "Europe/Berlin", Series = request.Series,
            Clock = new BusinessClock(Berlin, Shifts),
        }, Admin(SensorReading.Descriptor));
        Assert.Equal(BucketKind.Grid, grid.Buckets.Kind);
        Assert.Contains("arrayFirstIndex", ClickHouse.BuildSeries(grid, Ctx()).Sql);
        // Business buckets need a business zone on the telemetry (per site) entity.
        Assert.Throws<KeelQueryException>(() => ClickHouse.PlanSeries(SensorReading.Descriptor,
            new SeriesRequest { From = Now.AddDays(-1), To = Now, Bucket = "fortnight", TimeZone = "UTC", Series = request.Series },
            Admin(SensorReading.Descriptor)));
    }
}
