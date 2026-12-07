using Keel.Runtime.BusinessTime;
using Keel.Runtime.Caching;
using Keel.Runtime.Settings;
using Keel.Runtime.Time;

namespace Keel.Runtime.Tests;

/// <summary>
/// Fixes of the business-time / meta / device-zone review: per-row telemetry business time only for callers who may read the site path,
/// per-statement caps on per-row branches and parameters, client formatting locales restricted to known languages, the bounded LRU of
/// meta documents and the negative cache of unknown zone ids.
/// </summary>
public sealed class SecurityReviewFixTests
{
    private static readonly TimeZoneInfo Istanbul = KeelTimeZones.Find("Europe/Istanbul")!;
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 22, 30, 0, TimeSpan.Zero); // Berlin 23:30, Istanbul 01:30 (8th)

    private static CriteriaContext Ctx(params string[] zones) =>
        new(UserId, Tenant, Now)
        {
            Time = new TimeAnchor(Istanbul, DayOfWeek.Monday, Istanbul),
            Business = new BusinessTimeSnapshot(zones.Length == 0 ? ["America/Chicago", "Europe/Berlin"] : zones,
                new Dictionary<string, WorkCalendar>(StringComparer.Ordinal)),
        };

    private static SqlCommandSpec Readings(CriteriaNode filter, EntityPermissions permissions, CriteriaContext context) =>
        ClickHouse.BuildRows(SensorReading.Descriptor, new QueryRequest { Filter = filter, From = Now.AddDays(-1), To = Now }, permissions, context);

    [Fact]
    public void TelemetryZonePath_IsReadable_OnlyWithEveryHop()
    {
        var path = BusinessZonePath.Of(Registry, SensorReading.Descriptor)!;
        Assert.True(path.IsTelemetry);
        Assert.True(path.ReadableBy(As(SampleRoles.Administrator)));
        // The operator reads readings and devices but not warehouses (where the zone lives).
        Assert.False(path.ReadableBy(As(SampleRoles.TelemetryOperator)));
    }

    [Fact]
    public void TelemetryPerRow_ForACallerWithoutThePath_UsesTheOrganizationZone_NotTheStoredColumns()
    {
        var filter = Crit.InPeriod("Timestamp", DatePeriod.Today);
        var admin = Readings(filter, Admin(SensorReading.Descriptor), Ctx());
        Assert.Contains("t.`business_zone`", admin.Sql);

        var op = Readings(filter, As(SensorReading.Descriptor, SampleRoles.TelemetryOperator), Ctx());
        Assert.DoesNotContain("business_zone", op.Sql);
        Assert.DoesNotContain("CASE", op.Sql);
        Assert.DoesNotContain(op.Parameters, p => p.DataType == DataType.String && p.Value.AsString is "Europe/Berlin" or "America/Chicago");
        // Today in the organization zone (Istanbul: the 8th), never a site zone's day.
        var instants = op.Parameters.Where(p => p.DataType == DataType.DateTime).Select(p => p.Value.AsDateTime).ToList();
        Assert.Contains(new DateTimeOffset(2026, 12, 7, 21, 0, 0, TimeSpan.Zero), instants);
    }

    [Fact]
    public void PerRowBranches_AreCappedPerStatement()
    {
        var zones = Enumerable.Range(0, 100).Select(i => "Zone/" + i).ToArray(); // 101 branches per condition
        CriteriaNode Today(int n) => new GroupNode(GroupOperator.Or,
            [.. Enumerable.Range(0, n).Select(_ => (CriteriaNode)Crit.InPeriod("InstalledOn", DatePeriod.Today))]);
        CommandFor(Today(5)); // 505 branches
        var ex = Assert.Throws<KeelQueryException>(() => CommandFor(Today(6))); // 606 branches
        Assert.Contains("timeZone", ex.Message);

        void CommandFor(CriteriaNode filter) =>
            Postgres.BuildRows(Device.Descriptor, new QueryRequest { Filter = filter, Select = ["Name"] }, Admin(Device.Descriptor), Ctx(zones));
    }

    [Fact]
    public void BusinessKeys_InUserMode_BindTheTenantAsTheFirstParameter()
    {
        // The executor's defense in depth requires p1 = tenant; the per-hop zone lookups of user mode add parameters of their own.
        foreach (var permissions in new[] { Admin(Device.Descriptor), As(Device.Descriptor, SampleRoles.TelemetryOperator) })
        {
            var spec = Postgres.BuildBusinessKeys(Device.Descriptor, [Guid.NewGuid()], permissions, Ctx());
            Assert.Equal(DataType.Guid, spec.Parameters[0].DataType);
            Assert.Equal(Tenant, spec.Parameters[0].Value.AsGuid);
        }
    }

    [Fact]
    public void Statements_OverTheParameterLimit_Are400()
    {
        var values = Enumerable.Range(0, 30_000).Select(i => Operand.Of("n" + i)).ToList();
        var ex = Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(Product.Descriptor,
            new QueryRequest { Filter = Crit.In("Name", [.. values]), Select = ["Name"] }, Admin(Product.Descriptor), Ctx()));
        Assert.Equal(400, ex.StatusCode);
        Assert.Contains("too complex", ex.Message);
    }

    [Theory]
    [InlineData("de-CH", "de-CH")]
    [InlineData("zh-hant-tw", "zh-Hant-TW")]
    [InlineData("de-CH-u-nu-latn", "de-CH")]
    [InlineData("en-US-x-private1", "en-US")]
    [InlineData("es-419", "es-419")]
    [InlineData("fil-PH", "fil-PH")]
    [InlineData("qq-QQ", null)]
    [InlineData("xyz", null)]
    [InlineData("bad tag!", null)]
    public void ClientFormatLocales_MustNameAKnownLanguage(string tag, string? expected) => Assert.Equal(expected, LocaleTag.FromClient(tag));

    [Fact]
    public void ClientFormatLocales_UnknownLanguages_FallBack()
    {
        var r = TimeResolution.Resolve(SettingsLayer.Empty, null, new Dictionary<string, SettingValue>(), null, "qx-AA", "zz, fr-FR;q=0.5",
            "en", TimeZoneInfo.Utc);
        Assert.Equal(("fr-FR", "accept"), (r.FormatLocale, r.FormatLocaleSource));
        r = TimeResolution.Resolve(SettingsLayer.Empty, null, new Dictionary<string, SettingValue>(), null, "qx-AA", "zz", "tr", TimeZoneInfo.Utc);
        Assert.Equal(("tr", "language"), (r.FormatLocale, r.FormatLocaleSource));
    }

    [Fact]
    public void LruCache_EvictsTheLeastRecentlyUsedEntry()
    {
        var cache = new LruCache<int, string>(3);
        var builds = 0;
        string Build(int k, int _) { builds++; return "v" + k; }
        foreach (var k in new[] { 1, 2, 3 }) cache.GetOrAdd(k, Build, 0);
        Assert.True(cache.TryGetValue(1, out _)); // 1 is now the most recent
        cache.GetOrAdd(4, Build, 0);              // evicts 2
        Assert.Equal(3, cache.Count);
        Assert.False(cache.TryGetValue(2, out _));
        Assert.True(cache.TryGetValue(1, out var one));
        Assert.Equal("v1", one);
        Assert.Equal("v3", cache.GetOrAdd(3, Build, 0));
        Assert.Equal(4, builds);
    }

    [Fact]
    public void UnknownZoneIds_StayUnknown()
    {
        for (var i = 0; i < 3; i++) Assert.Null(KeelTimeZones.Find("Mars/Olympus_Mons"));
        for (var i = 0; i < KeelTimeZones.MaxUnknownIds + 10; i++) Assert.Null(KeelTimeZones.Normalize("Nowhere/Zone" + i));
        Assert.NotNull(KeelTimeZones.Find("Europe/Berlin"));
    }
}
