using System.Globalization;
using System.Text.Json;

namespace Keel.Runtime.Settings;

/// <summary>The value type of a setting. Values are always tokens, never free text, CSS, URLs or JSON blobs.</summary>
public enum SettingKind
{
    /// <summary>One string of <see cref="SettingDescriptor.Choices"/>.</summary>
    Choice,
    /// <summary>An identifier token <c>[a-z][a-z0-9-]{0,39}</c> (e.g. a theme preset id the UI defines).</summary>
    Token,
    /// <summary>A whole number in <see cref="SettingDescriptor.Min"/>..<see cref="SettingDescriptor.Max"/>.</summary>
    Int,
    /// <summary>true or false.</summary>
    Bool,
    /// <summary>An IANA time zone id known to the host (a Windows id is accepted on input and stored as its IANA id).</summary>
    TimeZone,
    /// <summary>A well-formed BCP-47 language tag (<see cref="LocaleTag"/>), stored in canonical case.</summary>
    Locale,
}

/// <summary>The layers a setting may be stored in (application defaults always apply).</summary>
[Flags]
public enum SettingScopes
{
    None = 0,
    /// <summary>An administrator may set an organization (tenant) default, optionally locked.</summary>
    Tenant = 1,
    /// <summary>Each user may set a personal preference.</summary>
    User = 2,
    Both = Tenant | User,
}

/// <summary>A validated setting value: a string (<see cref="SettingKind.Choice"/>, <see cref="SettingKind.Token"/>,
/// <see cref="SettingKind.TimeZone"/>, <see cref="SettingKind.Locale"/>), a number or a flag.</summary>
public sealed record SettingValue
{
    private SettingValue(SettingKind kind, string? text, long number, bool flag)
    {
        Kind = kind;
        Text = text;
        Number = number;
        Flag = flag;
    }

    public SettingKind Kind { get; }
    public string? Text { get; }
    public long Number { get; }
    public bool Flag { get; }

    public static SettingValue Choice(string value) => new(SettingKind.Choice, value, 0, false);
    public static SettingValue Token(string value) => new(SettingKind.Token, value, 0, false);
    public static SettingValue Int(long value) => new(SettingKind.Int, null, value, false);
    public static SettingValue Bool(bool value) => new(SettingKind.Bool, null, 0, value);
    public static SettingValue TimeZone(string value) => new(SettingKind.TimeZone, value, 0, false);
    public static SettingValue Locale(string value) => new(SettingKind.Locale, value, 0, false);

    /// <summary>A string value of <paramref name="kind"/> (choice, token, zone or locale); zones and locales are normalized (a Windows zone
    /// id becomes its IANA id, a tag gets canonical case) and kept as sent when they cannot be, so validation reports them.</summary>
    public static SettingValue OfText(SettingKind kind, string value) => kind switch
    {
        SettingKind.Choice => Choice(value),
        SettingKind.TimeZone => TimeZone(Time.KeelTimeZones.Normalize(value) ?? value),
        SettingKind.Locale => Locale(LocaleTag.Normalize(value) ?? value),
        _ => Token(value),
    };

    /// <summary>Writes the value as a JSON string, number or boolean.</summary>
    public void WriteTo(Utf8JsonWriter w)
    {
        ArgumentNullException.ThrowIfNull(w);
        switch (Kind)
        {
            case SettingKind.Int: w.WriteNumberValue(Number); break;
            case SettingKind.Bool: w.WriteBooleanValue(Flag); break;
            default: w.WriteStringValue(Text); break;
        }
    }

    /// <summary>Invariant text form (audit rows, messages).</summary>
    public override string ToString() => Kind switch
    {
        SettingKind.Int => Number.ToString(CultureInfo.InvariantCulture),
        SettingKind.Bool => Flag ? "true" : "false",
        _ => Text ?? "",
    };
}

/// <summary>
/// One allow-listed setting: its key (<c>area.name</c>, e.g. <c>ui.viewStrategy</c>), value type and allowed values, the built-in default
/// (null = the client's own default, e.g. the app's theme preset), the layers it may be stored in, a settings-page group and an English
/// caption (translated with the key <c>setting:{key}</c> when the host or a module provides one). Modules and hosts register more through
/// <c>KeelOptions.Settings.Register</c>; the settings page renders them generically.
/// </summary>
public sealed record SettingDescriptor
{
    public required string Key { get; init; }
    public required SettingKind Kind { get; init; }
    public required string Caption { get; init; }
    public IReadOnlyList<string> Choices { get; init; } = [];
    public long Min { get; init; }
    public long Max { get; init; }
    public SettingValue? Default { get; init; }
    public SettingScopes Scopes { get; init; } = SettingScopes.Both;
    /// <summary>Settings-page section: <c>appearance</c>, <c>navigation</c>, <c>lists</c>, <c>language</c> or any other token.</summary>
    public string Group { get; init; } = "other";
    /// <summary>Does this choice setting also accept any runtime dashboard (<c>dash-{uuid N}</c>, see <see cref="BuiltInSettings.RuntimeStartPageChoice"/>)?
    /// Only <c>ui.startPage</c> with runtime dashboards on; whether the caller may still see that dashboard is decided when it opens.</summary>
    public bool AcceptsRuntimeDashboards { get; init; }

    public static SettingDescriptor ForChoice(string key, string caption, string group, string? defaultValue, params string[] choices) => new()
    {
        Key = key, Kind = SettingKind.Choice, Caption = caption, Group = group, Choices = choices,
        Default = defaultValue is null ? null : SettingValue.Choice(defaultValue),
    };

    public static SettingDescriptor ForToken(string key, string caption, string group, string? defaultValue = null) => new()
    {
        Key = key, Kind = SettingKind.Token, Caption = caption, Group = group,
        Default = defaultValue is null ? null : SettingValue.Token(defaultValue),
    };

    public static SettingDescriptor ForInt(string key, string caption, string group, long defaultValue, long min, long max) => new()
    {
        Key = key, Kind = SettingKind.Int, Caption = caption, Group = group, Min = min, Max = max, Default = SettingValue.Int(defaultValue),
    };

    public static SettingDescriptor ForTimeZone(string key, string caption, string group) => new()
    {
        Key = key, Kind = SettingKind.TimeZone, Caption = caption, Group = group,
    };

    public static SettingDescriptor ForLocale(string key, string caption, string group) => new()
    {
        Key = key, Kind = SettingKind.Locale, Caption = caption, Group = group,
    };

    public static SettingDescriptor ForBool(string key, string caption, string group, bool defaultValue) => new()
    {
        Key = key, Kind = SettingKind.Bool, Caption = caption, Group = group, Default = SettingValue.Bool(defaultValue),
    };
}

/// <summary>The framework's own settings (the shell applies them; see the README "View strategies and settings").</summary>
public static class BuiltInSettings
{
    public const string ViewStrategy = "ui.viewStrategy";
    public const string DetailOpenMode = "ui.detailOpenMode";
    public const string MaxTabs = "ui.maxTabs";
    public const string Theme = "ui.theme";
    public const string ColorScheme = "ui.colorScheme";
    public const string Locale = "ui.locale";
    public const string ListPageSize = "list.pageSize";
    /// <summary>Initial range of trend charts: <c>chart</c> (each chart's declared default) or a fixed preset.</summary>
    public const string TrendRange = "telemetry.defaultRange";
    /// <summary>Refresh interval of a trend chart's "live" mode (telemetry ingest emits no live events: the chart polls its tail).</summary>
    public const string TrendLivePoll = "telemetry.livePollSeconds";
    /// <summary>Age (seconds) after which a latest value in a list column is shown as stale (dimmed, with its time in the tooltip).</summary>
    public const string SeriesStale = "telemetry.staleSeconds";
    /// <summary>The page the app opens with: <c>home</c> (the app's own start page) or a dashboard (<see cref="StartPageChoice"/>).</summary>
    public const string StartPage = "ui.startPage";
    public const string HomeStartPage = "home";
    /// <summary>Time zone (IANA): the organization zone (business days, jobs, auto numbers) and each user's viewing zone.</summary>
    public const string TimeZone = "time.zone";
    /// <summary>Formatting locale (BCP-47: numbers, dates, first day of the week), independent of the UI language.</summary>
    public const string FormatLocale = "ui.formatLocale";
    /// <summary>First day of the week: <c>auto</c> (from the formatting locale), <c>mon</c>, <c>sun</c> or <c>sat</c>.</summary>
    public const string WeekStart = "ui.weekStart";
    /// <summary>Text sort order of lists, lookups and exports: <c>locale</c> (the formatting locale's ICU collation) or <c>codepoint</c>.</summary>
    public const string SortOrder = "ui.sortOrder";
    /// <summary>The organization's currency (ISO 4217) of money members formatted as <c>currency</c> without a row currency.</summary>
    public const string Currency = "money.currency";
    /// <summary>Display units of members that opt in (<c>[Member(ConvertUnits = true)]</c>): <c>metric</c> (as stored) or <c>imperial</c>.</summary>
    public const string UnitSystem = "ui.unitSystem";

    public const int MinTabs = 2, MaxTabsLimit = 30, DefaultMaxTabs = 10;
    public const int MinPageSize = 20, MaxPageSize = 500, DefaultPageSize = 200;
    public const int MinLivePoll = 5, MaxLivePoll = 300, DefaultLivePoll = 15;
    public const int MinStale = 10, MaxStale = 604_800, DefaultStale = 300;

    /// <summary>The <c>ui.startPage</c> choice of dashboard <c>{Module}.{Name}</c>: <c>{Module}-{Name}</c> (choices cannot hold dots), or
    /// null when the id does not fit a choice token.</summary>
    public static string? StartPageChoice(string dashboardId)
    {
        var choice = dashboardId.Replace('.', '-');
        return choice.Length <= SettingsSchema.MaxTokenLength && char.IsAsciiLetter(choice[0])
            && choice.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? choice : null;
    }

    /// <summary>The <c>ui.startPage</c> choice of runtime (user-built) dashboard <paramref name="id"/>: <c>dash-{32 hex digits}</c>.</summary>
    public static string RuntimeStartPageChoice(Guid id) => "dash-" + id.ToString("N");

    /// <summary>Is <paramref name="choice"/> a <see cref="RuntimeStartPageChoice"/>, and of which dashboard?</summary>
    public static bool IsRuntimeStartPageChoice(string? choice, out Guid id)
    {
        id = Guid.Empty;
        return choice is { Length: 37 } && choice.StartsWith("dash-", StringComparison.Ordinal)
            && choice.AsSpan(5).IndexOfAnyExcept("0123456789abcdef") < 0 && Guid.TryParseExact(choice.AsSpan(5), "N", out id);
    }

    /// <summary>The built-in descriptors; <paramref name="locales"/> are the locales the server has texts for (<c>ui.locale</c> choices);
    /// <paramref name="dashboards"/> (code dashboard ids) and <paramref name="runtimeDashboards"/> (runtime dashboards are on) add the
    /// <c>ui.startPage</c> setting.</summary>
    public static IReadOnlyList<SettingDescriptor> Create(IReadOnlyList<string> locales, IReadOnlyList<string>? dashboards = null, bool runtimeDashboards = false) =>
    [
        .. StartPages(dashboards, runtimeDashboards),
        SettingDescriptor.ForToken(Theme, "Theme", "appearance"),
        SettingDescriptor.ForChoice(ColorScheme, "Color scheme", "appearance", null, "light", "dark", "auto"),
        SettingDescriptor.ForChoice(ViewStrategy, "Open views", "navigation", "single", "single", "tabs"),
        SettingDescriptor.ForChoice(DetailOpenMode, "Open details", "navigation", "page", "page", "drawer", "split"),
        SettingDescriptor.ForInt(MaxTabs, "Maximum open tabs", "navigation", DefaultMaxTabs, MinTabs, MaxTabsLimit),
        SettingDescriptor.ForInt(ListPageSize, "Rows per page", "lists", DefaultPageSize, MinPageSize, MaxPageSize),
        SettingDescriptor.ForChoice(Locale, "Language", "language", null, [.. locales]),
        SettingDescriptor.ForTimeZone(TimeZone, "Time zone", "regional"),
        SettingDescriptor.ForLocale(FormatLocale, "Number and date format", "regional"),
        SettingDescriptor.ForChoice(WeekStart, "First day of the week", "regional", Time.WeekStarts.Auto, Time.WeekStarts.Choices),
        SettingDescriptor.ForChoice(SortOrder, "Sort text", "regional", Text.SortCollations.Locale, Text.SortCollations.Locale, Text.SortCollations.CodePoint),
        SettingDescriptor.ForChoice(Currency, "Default currency", "regional", null, [.. Text.CurrencyCodes.All]) with { Scopes = SettingScopes.Tenant },
        SettingDescriptor.ForChoice(UnitSystem, "Units", "regional", "metric", "metric", "imperial"),
        SettingDescriptor.ForChoice(TrendRange, "Trend chart range", "telemetry", "chart", "chart", "last15m", "last1h", "last24h", "last7d", "last30d"),
        SettingDescriptor.ForInt(TrendLivePoll, "Live trend refresh (seconds)", "telemetry", DefaultLivePoll, MinLivePoll, MaxLivePoll),
        SettingDescriptor.ForInt(SeriesStale, "Latest value is stale after (seconds)", "telemetry", DefaultStale, MinStale, MaxStale),
    ];

    private static IEnumerable<SettingDescriptor> StartPages(IReadOnlyList<string>? dashboards, bool runtimeDashboards)
    {
        var choices = (dashboards ?? []).Select(StartPageChoice).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (choices.Count == 0 && !runtimeDashboards) yield break;
        yield return SettingDescriptor.ForChoice(StartPage, "Start page", "navigation", HomeStartPage, [HomeStartPage, .. choices])
            with { AcceptsRuntimeDashboards = runtimeDashboards };
    }
}
