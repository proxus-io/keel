using System.Text;
using Keel.Runtime.Export;
using Keel.Runtime.I18n;
using Keel.Runtime.Numbering;
using Keel.Runtime.Settings;
using Keel.Runtime.Telemetry;
using Keel.Runtime.Time;

namespace Keel.Runtime.Tests;

/// <summary>Zone ids (IANA, Windows via the embedded CLDR table), locale tags, week starts, settings kinds, per-request precedence, numbering
/// zone, local series buckets across DST, CSV decimal comma and the tzdata self-check.</summary>
public sealed class TimeZoneTests
{
    private static readonly TimeZoneInfo Berlin = KeelTimeZones.Find("Europe/Berlin")!;
    private static readonly TimeZoneInfo Tokyo = KeelTimeZones.Find("Asia/Tokyo")!;
    private static readonly TimeZoneInfo Chicago = KeelTimeZones.Find("America/Chicago")!;

    [Theory]
    [InlineData("W. Europe Standard Time", "Europe/Berlin")]
    [InlineData("w. europe standard time", "Europe/Berlin")]
    [InlineData("Tokyo Standard Time", "Asia/Tokyo")]
    [InlineData("Central Standard Time", "America/Chicago")]
    [InlineData("Turkey Standard Time", "Europe/Istanbul")]
    [InlineData("UTC", "UTC")]
    [InlineData("Etc/UTC", "UTC")]
    [InlineData("Europe/Istanbul", "Europe/Istanbul")]
    public void Normalize_ConvertsWindowsIds_AndKeepsIana(string input, string expected) => Assert.Equal(expected, KeelTimeZones.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("Europe/../etc/passwd")]
    [InlineData("Europe//Berlin")]
    [InlineData("Not A Windows Zone")]
    public void Normalize_RejectsUnknownOrMalformedIds(string input) => Assert.Null(KeelTimeZones.Normalize(input));

    [Fact]
    public void WindowsTable_IsTheEmbeddedCldrRelease()
    {
        Assert.Equal("49", WindowsZones.CldrVersion);
        Assert.True(WindowsZones.Count > 130);
        Assert.Equal("Europe/Berlin", KeelTimeZones.IdOf(KeelTimeZones.Find("W. Europe Standard Time")!));
    }

    [Fact]
    public void SelfCheck_ResolvesANonUtcZone() => Assert.Null(KeelTimeZones.SelfCheck());

    [Theory]
    [InlineData("de-ch", "de-CH")]
    [InlineData("zh-hant-tw", "zh-Hant-TW")]
    [InlineData("en_US", "en-US")]
    [InlineData("tr", "tr")]
    [InlineData("sr-Latn-RS", "sr-Latn-RS")]
    [InlineData("de-DE-u-co-phonebk", "de-DE-u-co-phonebk")]
    public void LocaleTag_NormalizesCase(string input, string expected) => Assert.Equal(expected, LocaleTag.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("english")]
    [InlineData("de-")]
    [InlineData("de--CH")]
    [InlineData("de-CH-x")]
    [InlineData("de;DROP")]
    [InlineData("abcdefghijklmnopqrstuvwxyz-abcdefghij")]
    public void LocaleTag_RejectsMalformedTags(string input) => Assert.Null(LocaleTag.Normalize(input));

    [Theory]
    [InlineData("en-US", DayOfWeek.Sunday)]
    [InlineData("en", DayOfWeek.Sunday)]
    [InlineData("en-GB", DayOfWeek.Monday)]
    [InlineData("de-DE", DayOfWeek.Monday)]
    [InlineData("tr", DayOfWeek.Monday)]
    [InlineData("ja", DayOfWeek.Sunday)]
    [InlineData("ar-EG", DayOfWeek.Saturday)]
    [InlineData("fa", DayOfWeek.Saturday)]
    [InlineData("pt-PT", DayOfWeek.Sunday)]
    [InlineData("es-419", DayOfWeek.Monday)]
    public void WeekStart_FollowsCldr(string locale, DayOfWeek expected) => Assert.Equal(expected, WeekStarts.FromLocale(locale));

    // ----------------------------------------------------------------- settings

    private static readonly SettingsSchema Schema = SettingsSchema.Create(BuiltInSettings.Create(["en", "tr"]));

    private static SettingsLayer Parse(string json, SettingScopes layer, SettingsLayer? tenant = null) =>
        SettingsRules.Parse(Encoding.UTF8.GetBytes(json), Schema, layer, tenant);

    [Fact]
    public void Settings_StoreIanaZones_AndCanonicalTags()
    {
        var layer = Parse("""{"values":{"time.zone":"W. Europe Standard Time","ui.formatLocale":"de-ch","ui.weekStart":"sun"}}""", SettingScopes.User);
        Assert.Equal(SettingValue.TimeZone("Europe/Berlin"), layer.Values["time.zone"]);
        Assert.Equal(SettingValue.Locale("de-CH"), layer.Values["ui.formatLocale"]);
        Assert.Equal(SettingValue.Choice("sun"), layer.Values["ui.weekStart"]);
        var stored = SettingsRules.ReadStored(Schema, SettingsRules.ValuesJson(layer.Values), null);
        Assert.Equal(layer.Values, stored.Values);
        Assert.Equal(SettingValue.TimeZone("Asia/Tokyo"), SettingsSchema.ParseText(Schema.Find("time.zone")!, "Tokyo Standard Time"));
    }

    [Theory]
    [InlineData("""{"values":{"time.zone":"Mars/Base"}}""", "time.zone")]
    [InlineData("""{"values":{"time.zone":12}}""", "time.zone")]
    [InlineData("""{"values":{"ui.formatLocale":"not a tag"}}""", "ui.formatLocale")]
    [InlineData("""{"values":{"ui.weekStart":"tue"}}""", "ui.weekStart")]
    public void Settings_RejectInvalidValues(string json, string key) =>
        Assert.Contains(key, Assert.Throws<KeelValidationException>(() => Parse(json, SettingScopes.Tenant)).Errors.Keys);

    [Fact]
    public void Settings_StoredGarbageIsIgnored()
    {
        var stored = SettingsRules.ReadStored(Schema, """{"time.zone":"Nowhere/Zone","ui.formatLocale":"??"}""", null);
        Assert.Empty(stored.Values);
    }

    // ----------------------------------------------------------------- precedence

    private static SettingsLayer Layer(params (string Key, SettingValue Value)[] values) =>
        new(values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal), []);

    private static readonly Dictionary<string, SettingValue> NoApp = [];

    [Fact]
    public void ViewerZone_UserThenClaimThenTenantThenInstall()
    {
        var tenant = Layer(("time.zone", SettingValue.TimeZone("Europe/Istanbul")));
        var user = Layer(("time.zone", SettingValue.TimeZone("Asia/Tokyo")));
        ResolvedTime R(SettingsLayer t, SettingsLayer? u, string? claim) => TimeResolution.Resolve(t, u, NoApp, claim, null, null, "en", Chicago);

        Assert.Equal(("Asia/Tokyo", "user"), Pair(R(tenant, user, "Europe/Berlin")));
        Assert.Equal(("Europe/Berlin", "claim"), Pair(R(tenant, null, "Europe/Berlin")));
        Assert.Equal(("Europe/Istanbul", "tenant"), Pair(R(tenant, null, "Bogus/Zone")));
        Assert.Equal(("America/Chicago", "install"), Pair(R(SettingsLayer.Empty, null, null)));
        Assert.Equal(("Asia/Tokyo", "app"), Pair(TimeResolution.Resolve(SettingsLayer.Empty, null,
            new Dictionary<string, SettingValue> { ["time.zone"] = SettingValue.TimeZone("Asia/Tokyo") }, null, null, null, "en", TimeZoneInfo.Utc)));
        // A locked organization zone wins over the user's and the claim.
        var locked = tenant with { Locked = ["time.zone"] };
        Assert.Equal(("Europe/Istanbul", "tenant"), Pair(R(locked, user, "Europe/Berlin")));
        // The organization zone (numbering, system sessions) ignores the user.
        Assert.Equal("Europe/Istanbul", KeelTimeZones.IdOf(R(tenant, user, null).TenantZone));
        Assert.Equal("America/Chicago", KeelTimeZones.IdOf(R(SettingsLayer.Empty, user, null).TenantZone));
    }

    private static (string, string) Pair(ResolvedTime t) => (t.ZoneId, t.ZoneSource);

    [Fact]
    public void ViewerZone_DeviceComesAfterTheClaim_AndBeforeTheOrganization_TheLockWins()
    {
        var tenant = Layer(("time.zone", SettingValue.TimeZone("Europe/Istanbul")));
        var user = Layer(("time.zone", SettingValue.TimeZone("Asia/Tokyo")));
        ResolvedTime R(SettingsLayer t, SettingsLayer? u, string? claim, string? device) =>
            TimeResolution.Resolve(t, u, NoApp, claim, null, null, "en", TimeZoneInfo.Utc, device);

        Assert.Equal(("Asia/Tokyo", "user"), Pair(R(tenant, user, "Europe/Berlin", "America/Chicago")));
        Assert.Equal(("Europe/Berlin", "claim"), Pair(R(tenant, null, "Europe/Berlin", "America/Chicago")));
        Assert.Equal(("America/Chicago", "device"), Pair(R(tenant, null, null, "America/Chicago")));
        Assert.Equal(("Europe/Berlin", "device"), Pair(R(tenant, null, null, "W. Europe Standard Time"))); // Windows ids convert
        // A malformed or unknown device zone is ignored, never an error.
        foreach (var bad in new[] { "Mars/Olympus", "../etc/passwd", "", new string('A', 65) })
            Assert.Equal(("Europe/Istanbul", "tenant"), Pair(R(tenant, null, null, bad)));
        Assert.Equal(("UTC", "install"), Pair(R(SettingsLayer.Empty, null, null, "Nowhere/Land")));
        // The organization's lock beats the device as well.
        Assert.Equal(("Europe/Istanbul", "tenant"), Pair(R(tenant with { Locked = ["time.zone"] }, user, "Europe/Berlin", "America/Chicago")));
        // The device never becomes the organization zone (numbering, system sessions).
        Assert.Equal("Europe/Istanbul", KeelTimeZones.IdOf(R(tenant, null, null, "America/Chicago").TenantZone));
    }

    [Fact]
    public void UserAnchor_UserSettingThenLastDeviceThenOrganization_MondayWithoutLocale()
    {
        var tenant = Layer(("time.zone", SettingValue.TimeZone("Europe/Istanbul")));
        var user = Layer(("time.zone", SettingValue.TimeZone("Asia/Tokyo")));
        Assert.Equal("Asia/Tokyo", TimeResolution.UserAnchor(tenant, user, NoApp, "America/Chicago", TimeZoneInfo.Utc).ZoneId);
        var device = TimeResolution.UserAnchor(tenant, null, NoApp, "America/Chicago", TimeZoneInfo.Utc);
        Assert.Equal(("America/Chicago", DayOfWeek.Monday), (device.ZoneId, device.WeekStart));
        Assert.Equal("Europe/Istanbul", TimeResolution.UserAnchor(tenant, null, NoApp, null, TimeZoneInfo.Utc).ZoneId);
        Assert.Equal("UTC", TimeResolution.UserAnchor(SettingsLayer.Empty, null, NoApp, null, TimeZoneInfo.Utc).ZoneId);
        Assert.Equal("Europe/Istanbul",
            TimeResolution.UserAnchor(tenant with { Locked = ["time.zone"] }, user, NoApp, "America/Chicago", TimeZoneInfo.Utc).ZoneId);
        // A formatting locale setting still picks the week: en-US starts on Sunday.
        var us = Layer(("ui.formatLocale", SettingValue.Locale("en-US")));
        Assert.Equal(DayOfWeek.Sunday, TimeResolution.UserAnchor(tenant, us, NoApp, null, TimeZoneInfo.Utc).WeekStart);
    }

    [Fact]
    public void FormatLocale_AndWeekStart_Precedence()
    {
        ResolvedTime R(SettingsLayer t, SettingsLayer? u, string? header, string? accept, string ui = "en") =>
            TimeResolution.Resolve(t, u, NoApp, null, header, accept, ui, TimeZoneInfo.Utc);
        var tenant = Layer(("ui.formatLocale", SettingValue.Locale("de-DE")));
        var user = Layer(("ui.formatLocale", SettingValue.Locale("en-GB")));

        Assert.Equal(("en-GB", "user"), Locale(R(tenant, user, "fr-FR", "es-ES")));
        Assert.Equal(("de-DE", "tenant"), Locale(R(tenant, null, "fr-FR", "es-ES")));
        Assert.Equal(("fr-CH", "header"), Locale(R(SettingsLayer.Empty, null, "fr-ch", "es-ES")));
        Assert.Equal(("es-MX", "accept"), Locale(R(SettingsLayer.Empty, null, "bad tag!", "es-ES;q=0.5, es-MX, *")));
        Assert.Equal(("tr", "language"), Locale(R(SettingsLayer.Empty, null, null, null, "tr")));

        Assert.Equal(DayOfWeek.Sunday, R(SettingsLayer.Empty, null, "en-US", null).WeekStart);  // auto from the locale
        Assert.Equal(DayOfWeek.Monday, R(SettingsLayer.Empty, null, "en-GB", null).WeekStart);
        var sat = Layer(("ui.weekStart", SettingValue.Choice("sat")));
        Assert.Equal(DayOfWeek.Saturday, R(SettingsLayer.Empty, sat, "en-US", null).WeekStart);
        Assert.Equal(DayOfWeek.Saturday, R(sat, null, "en-US", null).WeekStart);
    }

    private static (string, string) Locale(ResolvedTime t) => (t.FormatLocale, t.FormatLocaleSource);

    [Fact]
    public void TenantAnchor_IsTheOrganizationZone_WithMondayWeeks()
    {
        var anchor = TimeResolution.TenantAnchor(Layer(("time.zone", SettingValue.TimeZone("Asia/Tokyo"))), NoApp, TimeZoneInfo.Utc);
        Assert.Equal(("Asia/Tokyo", DayOfWeek.Monday), (anchor.ZoneId, anchor.WeekStart));
        Assert.Equal("UTC", TimeResolution.TenantAnchor(SettingsLayer.Empty, NoApp, TimeZoneInfo.Utc).ZoneId);
    }

    // ----------------------------------------------------------------- numbering

    [Fact]
    public void Numbering_UsesTheTenantZone_UnlessOverridden()
    {
        var lateNewYearsEve = new DateTimeOffset(2026, 12, 31, 22, 30, 0, TimeSpan.Zero); // 2027-01-01 07:30 in Tokyo
        Assert.Equal(new DateOnly(2027, 1, 1), AutoNumberOptions.Default.LocalDate(Tenant, lateNewYearsEve, Tokyo));
        Assert.Equal(new DateOnly(2026, 12, 31), AutoNumberOptions.Default.LocalDate(Tenant, lateNewYearsEve));
        Assert.Equal(new DateOnly(2026, 12, 31), new AutoNumberOptions { Override = Chicago }.LocalDate(Tenant, lateNewYearsEve, Tokyo));
        Assert.Equal(new DateOnly(2026, 12, 31),
            new AutoNumberOptions { TenantTimeZone = _ => TimeZoneInfo.Utc }.LocalDate(Tenant, lateNewYearsEve, Tokyo));
    }

    // ----------------------------------------------------------------- buckets

    [Fact]
    public void SixHourBuckets_FollowTheLocalWallClock_AcrossTheSpringForward()
    {
        // Berlin, Sunday 2026-03-29: 02:00 → 03:00. The local 00:00–06:00 bucket lasts 5 hours, the others 6.
        var from = new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero); // 00:00 local (+01)
        var plan = BucketPlan.Create(from, from.AddHours(23), "6h", Berlin);
        Assert.Equal(BucketKind.LocalFixed, plan.Kind);
        Assert.True(plan.IsCalendar);
        var starts = plan.Starts.Select(DateTimeOffset.FromUnixTimeMilliseconds).ToArray();
        Assert.Equal([from, from.AddHours(5), from.AddHours(11), from.AddHours(17)], starts);
        Assert.Equal(from.AddHours(23), plan.To); // next local midnight (+02)
        Assert.Equal(1, plan.SlotOf(from.AddHours(5).ToUnixTimeMilliseconds()));
        Assert.Equal(0, plan.SlotOf(from.AddHours(4).AddMinutes(59).ToUnixTimeMilliseconds()));
    }

    [Fact]
    public void SixHourBuckets_FallBack_AddsAnHour()
    {
        var from = new DateTimeOffset(2026, 10, 24, 22, 0, 0, TimeSpan.Zero); // 00:00 local (+02), Sunday 25 Oct
        var plan = BucketPlan.Create(from, from.AddHours(25), "6h", Berlin);
        var widths = plan.Starts.Zip(plan.Starts.Skip(1).Append(plan.End)).Select(p => (p.Second - p.First) / 3_600_000).ToArray();
        Assert.Equal([7L, 6, 6, 6], widths);
    }

    [Fact]
    public void WeekAndMonthBuckets_AreLocalCalendarPeriods()
    {
        var from = new DateTimeOffset(2026, 3, 18, 12, 0, 0, TimeSpan.Zero);
        var weeks = BucketPlan.Create(from, from.AddDays(14), "1w", Berlin);
        Assert.Equal(BucketKind.Week, weeks.Kind);
        Assert.Equal(new DateOnly(2026, 3, 16), weeks.OriginDay); // Monday
        Assert.Equal(new DateTimeOffset(2026, 3, 15, 23, 0, 0, TimeSpan.Zero), weeks.From);
        Assert.Equal(167L * 3_600_000, weeks.Starts[2] - weeks.Starts[1]); // the DST week
        var sunday = BucketPlan.Create(from, from.AddDays(7), "1w", Chicago, DayOfWeek.Sunday);
        Assert.Equal(new DateOnly(2026, 3, 15), sunday.OriginDay);

        var months = BucketPlan.Create(new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 4, 2, 0, 0, 0, TimeSpan.Zero), "1mo", Tokyo);
        Assert.Equal(BucketKind.Month, months.Kind);
        Assert.Equal(4, months.Count);
        Assert.Equal(new DateTimeOffset(2025, 12, 31, 15, 0, 0, TimeSpan.Zero), months.From);
        Assert.Equal(2026L * 12, months.OriginMonth);
    }

    // ----------------------------------------------------------------- exports

    [Fact]
    public void Csv_DecimalComma()
    {
        var price = TypedValue.Decimal(1234.50m);
        Assert.Equal("1234.5", ExportValues.Text(price, null, TimeZoneInfo.Utc));
        Assert.Equal("1234,5", ExportValues.Text(price, null, TimeZoneInfo.Utc, decimalComma: true));
        Assert.Equal("0,25", ExportValues.Text(TypedValue.Double(0.25), null, TimeZoneInfo.Utc, decimalComma: true));
        Assert.Equal("12", ExportValues.Text(TypedValue.Int32(12), null, TimeZoneInfo.Utc, decimalComma: true));
        Assert.Equal("\"1234,5\"", ExportValues.Quote("1234,5", ','));
        Assert.Equal("1234,5", ExportValues.Quote("1234,5", ';'));
    }

    [Fact]
    public void Texts_AreInvariant() => Assert.Equal("en", TextSource.Invariant.Locale);
}
