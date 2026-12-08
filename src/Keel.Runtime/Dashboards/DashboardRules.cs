using System.Globalization;
using System.Text.RegularExpressions;
using Keel.Runtime.Telemetry;
using Keel.Runtime.Time;

namespace Keel.Runtime.Dashboards;

/// <summary>
/// Limits and structural rules of a <see cref="DashboardDocument"/> (no model access): sizes, id patterns, the 24-column grid, layout ↔
/// element references, variable references, time tokens, link targets and safe color tokens. <see cref="Check"/> throws one
/// <see cref="KeelValidationException"/> listing every problem by path (<c>$.elements.w1.queries[0].take</c>).
/// </summary>
public static partial class DashboardRules
{
    public const int MaxDocumentBytes = 65_536;
    public const int MaxElements = 200;
    public const int MaxOptionsBytes = 16_384;
    public const int MaxCriteriaBytes = 16_384;
    public const int MaxLanguages = 16;
    public const int MaxTitle = 200;
    public const int MaxDescription = 2000;
    public const int MaxTags = 20;
    public const int MaxTag = 50;
    public const int MaxFolder = 200;
    public const int MaxVariables = 32;
    public const int MaxChoices = 200;
    public const int MaxIds = 200;
    public const int MaxQueries = 16;
    public const int MaxSeries = 32;
    public const int MaxSections = 50;
    public const int MaxLinks = 20;
    public const int MaxQuickRanges = 20;
    public const int MaxOverrides = 50;
    public const int MaxThresholds = 32;
    public const int MaxMappings = 100;
    public const int Columns = 24;
    public const int MaxRow = 10_000;
    public const int MaxHeight = 200;
    public const int MaxTake = 1000;
    public const string ThisVariable = "this";
    public const int MaxTransformations = 20;
    public const int MaxFieldName = 128;
    public const int MaxOrganizeFields = 200;
    public const int MaxGroupBy = 10;
    public const int MaxTransformAggregates = 20;
    public const int MaxReduceCalcs = 10;
    public const int MaxLimit = 10_000;
    public const int MaxAlias = 64;
    public const int MaxUnit = 64;

    /// <summary>The v1 widget types; any other type matching <see cref="IsWidgetType"/> is a custom widget of the application.</summary>
    public static readonly IReadOnlySet<string> KnownTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "timeseries", "stat", "gauge", "bargauge", "state", "statetimeline", "bar", "pie", "table", "list", "alarms", "markdown", "image", "links", "clock",
    };

    /// <summary>Relative period tokens a time range may start with (<c>to</c> omitted).</summary>
    public static readonly IReadOnlySet<string> PeriodTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        "today", "yesterday", "thisWeek", "lastWeek", "thisMonth", "lastMonth", "thisQuarter", "lastQuarter", "thisYear", "lastYear",
        "thisShift", "lastShift", "productionDay", "lastProductionDay",
    };

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,63}$")]
    private static partial Regex VariablePattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,15}$")]
    private static partial Regex RefPattern();

    [GeneratedRegex("^[a-z][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex TypePattern();

    [GeneratedRegex("^[a-zA-Z]{2,8}(-[a-zA-Z0-9]{1,8}){0,3}$")]
    private static partial Regex LanguagePattern();

    [GeneratedRegex("^now(-[1-9][0-9]{0,5}[smhdwMy])?$")]
    private static partial Regex RelativePattern();

    /// <summary>Theme tokens (<c>green</c>, <c>red.6</c>) and CSS colors without functions beyond rgb/hsl (no <c>url(</c>, <c>;</c>, <c>:</c>).</summary>
    [GeneratedRegex(@"^(#[0-9A-Fa-f]{3,8}|[a-z][a-z0-9-]{0,31}(\.[0-9])?|(rgb|rgba|hsl|hsla)\([0-9., %]{1,40}\))$")]
    private static partial Regex ColorPattern();

    public static bool IsId(string? s) => s is not null && IdPattern().IsMatch(s);
    public static bool IsVariableName(string? s) => s is not null && VariablePattern().IsMatch(s);
    public static bool IsWidgetType(string? s) => s is not null && TypePattern().IsMatch(s);
    public static bool IsLanguageTag(string? s) => s is not null && LanguagePattern().IsMatch(s);
    public static bool IsColor(string? s) => s is not null && ColorPattern().IsMatch(s);

    /// <summary>A time token: <c>now</c>, <c>now-15m</c> (s m h d w M y), a period token (as <c>from</c>) or an ISO-8601 instant with offset.</summary>
    public static bool IsTimeToken(string? s, bool allowPeriod) =>
        s is { Length: > 0 and <= 40 } && (RelativePattern().IsMatch(s) || (allowPeriod && PeriodTokens.Contains(s))
            || (s.Contains('T', StringComparison.Ordinal) && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)));

    /// <summary>The time zone of a range: an anchor keyword or a known IANA id.</summary>
    public static bool IsZone(string? s) =>
        s is "business" or "viewer" or "tenant" or "utc" || (s is { Length: > 0 and <= 64 } && KeelTimeZones.Normalize(s) is not null);

    /// <summary>A series bucket: <c>auto</c>, a width (<c>1m</c>, <c>1h</c>, ...), <c>productionDay</c> or <c>shift</c>.</summary>
    public static bool IsBucket(string? s) => s is "auto" || SeriesBuckets.IsBusiness(s) || (s is { Length: > 0 and <= 8 } && SeriesBuckets.Seconds(s) is not null);

    /// <summary>
    /// A link target: an app route (<c>/orders</c>, never <c>//host</c>), an absolute <c>https</c> URL, a runtime dashboard id or a code dashboard
    /// id (<c>Module.Name</c>). Drill-down templates (<c>${__id}</c>) may appear in routes and URLs.
    /// </summary>
    public static bool IsLinkTarget(string? s)
    {
        if (s is not { Length: > 0 and <= 2000 } || s.Any(char.IsControl)) return false;
        if (s[0] == '/') return s.Length == 1 || (s[1] != '/' && s[1] != '\\');
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(s.Replace("${", "x", StringComparison.Ordinal).Replace("}", "x", StringComparison.Ordinal), UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0;
        return Guid.TryParse(s, out _) || IsCodeDashboardId(s);
    }

    public static bool IsCodeDashboardId(string s)
    {
        var dot = s.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && dot < s.Length - 1 && s.Length <= 200 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.');
    }

    /// <summary>Checks every rule; throws one validation error listing all problems (field = JSONPath-like location).</summary>
    public static void Check(DashboardDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var errors = new DashboardErrors();
        Collect(doc, errors);
        errors.ThrowIfAny();
    }

    private static void Collect(DashboardDocument doc, DashboardErrors e)
    {
        Text(e, "$.title", doc.Title, MaxTitle, required: true);
        Text(e, "$.description", doc.Description, MaxDescription);
        if (doc.Tags is { } tags)
        {
            for (var i = 0; i < tags.Count; i++)
                if (tags[i].Trim().Length is 0 or > MaxTag || tags[i].Any(char.IsControl)) e.Add($"$.tags[{i}]", $"A tag has 1 to {MaxTag} characters.");
            if (tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tags.Count) e.Add("$.tags", "Tags must be unique.");
        }
        if (doc.Folder is { } folder && FolderError(folder) is { } folderError) e.Add("$.folder", folderError);
        CheckTime(e, "$.time", doc.Time);
        var variables = CheckVariables(e, doc);
        if (doc.ContextEntity is not null) variables.Add(ThisVariable);
        if (doc.ContextEntity is { Length: 0 or > 256 }) e.Add("$.context.entity", "Unknown entity.");
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var sectionIds = new HashSet<string>(StringComparer.Ordinal);
        var elementIds = doc.Elements.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (doc.Elements.Count > MaxElements) e.Add("$.elements", $"At most {MaxElements} elements.");
        for (var s = 0; s < doc.Sections.Count; s++)
        {
            var section = doc.Sections[s];
            var path = $"$.layout.sections[{s}]";
            if (!IsId(section.Id) || !sectionIds.Add(section.Id)) e.Add(path + ".id", "Section ids are unique ([A-Za-z][A-Za-z0-9_-]{0,63}).");
            Text(e, path + ".title", section.Title, MaxTitle);
            for (var i = 0; i < section.Items.Count; i++)
            {
                var item = section.Items[i];
                var p = $"{path}.items[{i}]";
                if (!elementIds.Contains(item.Element)) e.Add(p + ".element", $"Unknown element '{Clip(item.Element)}'.");
                else if (!placed.Add(item.Element)) e.Add(p + ".element", $"Element '{item.Element}' is placed twice.");
                if (item.X < 0 || item.W < 1 || item.X + item.W > Columns) e.Add(p, $"The item must fit the {Columns}-column grid (x ≥ 0, w ≥ 1, x + w ≤ {Columns}).");
                if (item.Y is < 0 or > MaxRow || item.H is < 1 or > MaxHeight) e.Add(p, $"y must be 0..{MaxRow} and h 1..{MaxHeight}.");
            }
        }
        foreach (var (id, widget) in doc.Elements) CheckWidget(e, $"$.elements.{id}", widget, variables);
        CheckLinks(e, "$.links", doc.Links);
        if (e.Count == 0 && System.Text.Encoding.UTF8.GetByteCount(DashboardJson.ToJson(doc)) > MaxDocumentBytes)
            e.Add("$", $"The document exceeds {MaxDocumentBytes} bytes.");
    }

    /// <summary>Why <paramref name="folder"/> is not a folder path ('/'-separated names), or null.</summary>
    public static string? FolderError(string folder) =>
        folder.Length > MaxFolder || folder.Any(char.IsControl) || (folder.Length > 0 && folder.Split('/').Any(part => part.Trim().Length == 0))
            ? $"A folder is a '/'-separated path of names (at most {MaxFolder} characters)."
            : null;

    private static void CheckTime(DashboardErrors e, string path, DashboardTime t)
    {
        if (!IsTimeToken(t.From, allowPeriod: t.To is null)) e.Add(path + ".from", "Expected now, now-<n><unit>, a period token or an ISO instant.");
        if (t.To is { } to && !IsTimeToken(to, allowPeriod: false)) e.Add(path + ".to", "Expected now, now-<n><unit> or an ISO instant.");
        if (t.Zone is { } zone && !IsZone(zone)) e.Add(path + ".zone", "Expected business, viewer, tenant, utc or an IANA time zone.");
        if (t.Refresh is { } refresh && refresh != 0 && refresh is < 5 or > 86_400) e.Add(path + ".refresh", "The refresh is 0 (off) or 5 to 86400 seconds.");
        if (t.QuickRanges is { } quick)
            for (var i = 0; i < quick.Count; i++)
                if (!IsTimeToken(quick[i], allowPeriod: true)) e.Add($"{path}.quickRanges[{i}]", "Expected a time token.");
    }

    private static HashSet<string> CheckVariables(DashboardErrors e, DashboardDocument doc)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var list = doc.Variables ?? [];
        for (var i = 0; i < list.Count; i++)
        {
            var v = list[i];
            var path = $"$.variables[{i}]";
            if (!IsVariableName(v.Name) || v.Name == ThisVariable || !names.Add(v.Name))
                e.Add(path + ".name", "Variable names are unique identifiers ([A-Za-z][A-Za-z0-9_]{0,63}, not 'this').");
            Text(e, path + ".label", v.Label, MaxTitle);
        }
        for (var i = 0; i < list.Count; i++)
        {
            var path = $"$.variables[{i}]";
            switch (list[i])
            {
                case ObjectVariable o:
                    if (o.Entity.Length is 0 or > 256) e.Add(path + ".entity", "Unknown entity.");
                    if ((o.Parent is null) != (o.ParentMember is null)) e.Add(path + ".parent", "'parent' and 'parentMember' go together.");
                    if (o.Parent is { } parent && (parent == o.Name || !list.Any(x => x is ObjectVariable && x.Name == parent)))
                        e.Add(path + ".parent", $"'{Clip(parent)}' is not another object variable.");
                    if (o.Default is { } ids) Ids(e, path + ".default", ids);
                    if (o.Filter is { } filter) CheckParams(e, path + ".filter", filter, names);
                    break;
                case ChoiceVariable c:
                    if (c.Options.Count == 0) e.Add(path + ".options", "At least one option.");
                    if (c.Options.Select(x => x.Value).Distinct(StringComparer.Ordinal).Count() != c.Options.Count) e.Add(path + ".options", "Option values must be unique.");
                    for (var j = 0; j < c.Options.Count; j++) Text(e, $"{path}.options[{j}].label", c.Options[j].Label, MaxTitle);
                    if (c.Default is { } d && d.Any(x => !c.Options.Any(o => o.Value == x))) e.Add(path + ".default", "Defaults must be option values.");
                    break;
            }
        }
        return names;
    }

    private static void CheckWidget(DashboardErrors e, string path, DashboardWidget w, HashSet<string> variables)
    {
        if (!IsWidgetType(w.Type)) e.Add(path + ".type", "A widget type is [a-z][A-Za-z0-9._-]{0,63}.");
        Text(e, path + ".title", w.Title, MaxTitle);
        Text(e, path + ".description", w.Description, MaxDescription);
        if (w.Time is { } time)
        {
            if (!IsTimeToken(time.From, allowPeriod: time.To is null)) e.Add(path + ".time.from", "Expected a time token.");
            if (time.To is { } to && !IsTimeToken(to, allowPeriod: false)) e.Add(path + ".time.to", "Expected a time token.");
            if (time.Zone is { } zone && !IsZone(zone)) e.Add(path + ".time.zone", "Expected business, viewer, tenant, utc or an IANA time zone.");
        }
        var refs = new HashSet<string>(StringComparer.Ordinal);
        var queries = w.Queries ?? [];
        for (var i = 0; i < queries.Count; i++)
        {
            var q = queries[i];
            var p = $"{path}.queries[{i}]";
            if (!RefPattern().IsMatch(q.Ref) || !refs.Add(q.Ref)) e.Add(p + ".ref", "Query refs are unique per widget ([A-Za-z][A-Za-z0-9_]{0,15}).");
            CheckQuery(e, p, q, variables);
        }
        CheckExpressions(e, path, queries);
        CheckTransformations(e, path, w);
        if (w.FieldConfig is { } fc)
        {
            if (fc.Defaults is { } defaults) CheckDefaults(e, path + ".fieldConfig.defaults", defaults);
            for (var i = 0; i < (fc.Overrides?.Count ?? 0); i++) CheckDefaults(e, $"{path}.fieldConfig.overrides[{i}].set", fc.Overrides![i].Set);
        }
        CheckLinks(e, path + ".links", w.Links);
    }

    private static void CheckQuery(DashboardErrors e, string p, WidgetQuery q, HashSet<string> variables)
    {
        if (q.EntityId is { Length: 0 or > 256 }) e.Add(p + ".entity", "Unknown entity.");
        switch (q)
        {
            case EntityQuery x:
                if (x.Filter is { } filter) CheckParams(e, p + ".filter", filter, variables);
                if (x.Take is { } take && take is < 1 or > MaxTake) e.Add(p + ".take", $"take is 1 to {MaxTake}.");
                break;
            case TelemetryQuery x:
                if (x.Filter is { } telemetryFilter) CheckParams(e, p + ".filter", telemetryFilter, variables);
                if (x.Top is { } top && top is < 1 or > 100) e.Add(p + ".top", "top is 1 to 100.");
                if (x.Bucket is { } bucket && !IsBucket(bucket)) e.Add(p + ".bucket", "Expected auto, a width (1m, 1h, ...), productionDay or shift.");
                Live(e, p, x.Live);
                break;
            case LatestQuery x:
                IdsRef(e, p + ".ids", x.Ids, variables);
                Live(e, p, x.Live);
                break;
            case ObjectSeriesQuery x:
                IdsRef(e, p + ".id", x.Id, variables);
                if (x.Bucket is { } seriesBucket && !IsBucket(seriesBucket)) e.Add(p + ".bucket", "Expected auto, a width (1m, 1h, ...), productionDay or shift.");
                Live(e, p, x.Live);
                break;
            case AlarmQuery x:
                if (x.Ids is { } ids) IdsRef(e, p + ".ids", ids, variables);
                if (x.Take is { } alarmTake && alarmTake is < 1 or > 500) e.Add(p + ".take", "take is 1 to 500.");
                break;
        }
    }

    private static void Live(DashboardErrors e, string p, LiveSpec? live)
    {
        if (live?.MaxHz is { } hz && hz is <= 0 or > 10) e.Add(p + ".live.maxHz", "maxHz is above 0 and at most 10.");
    }

    private static void IdsRef(DashboardErrors e, string p, IdsRef ids, HashSet<string> variables)
    {
        if (ids.Param is { } param && !variables.Contains(param)) e.Add(p + ".param", $"Unknown variable '{Clip(param)}'.");
        if (ids.Ids is { } list) Ids(e, p, list);
    }

    private static void Ids(DashboardErrors e, string p, IReadOnlyList<string> ids)
    {
        if (ids.Any(id => !Guid.TryParse(id, out _))) e.Add(p, "Object ids are UUIDs.");
    }

    private static void CheckParams(DashboardErrors e, string p, string criteria, HashSet<string> variables)
    {
        try
        {
            foreach (var param in DashboardCriteria.Params(criteria))
                if (!variables.Contains(param)) e.Add(p, $"Unknown variable '{Clip(param)}'.");
        }
        catch (KeelQueryException ex)
        {
            e.Add(p, ex.Message);
        }
    }

    private static void CheckDefaults(DashboardErrors e, string p, FieldDefaults d)
    {
        Text(e, p + ".displayName", d.DisplayName, MaxTitle);
        if (d.Decimals is { } decimals && decimals is < 0 or > 10) e.Add(p + ".decimals", "decimals is 0 to 10.");
        if (d.Unit is { Length: > 64 }) e.Add(p + ".unit", "At most 64 characters.");
        if (d.NoValue is { Length: > 64 }) e.Add(p + ".noValue", "At most 64 characters.");
        for (var i = 0; i < (d.Thresholds?.Count ?? 0); i++)
            if (!IsColor(d.Thresholds![i].Color)) e.Add($"{p}.thresholds[{i}].color", "Expected a theme color token or a CSS color.");
        for (var i = 0; i < (d.Mappings?.Count ?? 0); i++)
        {
            var m = d.Mappings![i];
            if (m.Color is { } color && !IsColor(color)) e.Add($"{p}.mappings[{i}].color", "Expected a theme color token or a CSS color.");
            Text(e, $"{p}.mappings[{i}].text", m.Text, MaxTitle);
        }
        if (d.Color?.Fixed is { } fixedColor && !IsColor(fixedColor)) e.Add(p + ".color.fixed", "Expected a theme color token or a CSS color.");
    }

    private static void CheckLinks(DashboardErrors e, string p, IReadOnlyList<DashboardLink>? links)
    {
        for (var i = 0; i < (links?.Count ?? 0); i++)
        {
            Text(e, $"{p}[{i}].title", links![i].Title, MaxTitle, required: true);
            if (!IsLinkTarget(links[i].Target)) e.Add($"{p}[{i}].target", "Expected an app route (/...), an https URL or a dashboard id.");
        }
    }

    private static void Text(DashboardErrors e, string p, LocalText? text, int max, bool required = false)
    {
        if (text is null) return;
        IEnumerable<string> values = text.Plain is { } plain ? [plain] : (text.ByLanguage ?? []).Select(x => x.Value);
        foreach (var v in values)
            if (v.Length > max || (required && v.Trim().Length == 0))
            {
                e.Add(p, required ? $"Required, at most {max} characters." : $"At most {max} characters.");
                return;
            }
    }

    private static string Clip(string s) => s.Length <= 64 ? s : s[..64] + "…";
}

/// <summary>Validation problems by path.</summary>
public sealed class DashboardErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public int Count => _errors.Count;

    public void Add(string path, string message)
    {
        if (_errors.Count >= 100) return;
        if (!_errors.TryGetValue(path, out var list)) _errors[path] = list = [];
        if (!list.Contains(message)) list.Add(message);
    }

    public void ThrowIfAny()
    {
        if (_errors.Count == 0) return;
        throw new KeelValidationException(_errors.ToDictionary(x => x.Key, x => x.Value.ToArray(), StringComparer.Ordinal));
    }
}
