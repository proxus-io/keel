using System.Globalization;
using System.Text.Json;
using Keel.Runtime.Time;

namespace Keel.Runtime.Schedules;

/// <summary>
/// Strict, reflection-free JSON of schedules (<see cref="JsonDocument"/> for reading, <see cref="Utf8JsonWriter"/> for writing). Body:
/// <c>{"kind":"report"|"subscription","name","source":{..},"format"?,"recurrence":{..},"recipients"?:[uuid],"email"?,"enabled"?}</c>.
/// Every violation is a 400 with the offending field (<see cref="KeelQueryException.Field"/>). The model, permission and zone checks
/// follow in the endpoint.
/// </summary>
public static class ScheduleJson
{
    public const int MaxBodyBytes = 64 * 1024, MaxQueryBytes = 32 * 1024, MaxNameLength = 200, MaxIds = 50, MaxIdLength = 256;
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 64 };
    private static readonly string[] DayNames = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    public static ScheduleInput ParseInput(ReadOnlySpan<byte> utf8, int maxRecipients)
    {
        if (utf8.Length > MaxBodyBytes) throw Bad("$", $"The schedule exceeds {MaxBodyBytes} bytes.");
        using var doc = Parse(utf8);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw Bad("$", "Expected an object.");
        Only(root, "$", "kind", "name", "source", "format", "recurrence", "recipients", "email", "enabled");
        var kind = Str(root, "kind") switch
        {
            "report" => ScheduleKind.Report,
            "subscription" => ScheduleKind.Subscription,
            _ => throw Bad("kind", "'kind' must be 'report' or 'subscription'."),
        };
        var name = Str(root, "name")?.Trim();
        if (name is not { Length: > 0 and <= MaxNameLength } || name.Any(char.IsControl)) throw Bad("name", $"A name of 1 to {MaxNameLength} characters is required.");
        if (!root.TryGetProperty("source", out var s)) throw Bad("source", "'source' is required.");
        var source = ReadSource(s);
        if (!ScheduleSource.Allowed(kind, source.Type))
            throw Bad("source", $"A {(kind == ScheduleKind.Report ? "report" : "subscription")} cannot use a '{ScheduleSource.TypeName(source.Type)}' source.");
        var format = Str(root, "format") ?? (source.Type == ScheduleSourceType.Export ? "xlsx" : "html");
        if (source.Type == ScheduleSourceType.Export && kind == ScheduleKind.Report ? format is not ("csv" or "xlsx") : format != "html")
            throw Bad("format", source.Type == ScheduleSourceType.Export ? "'format' must be 'csv' or 'xlsx'." : "'format' must be 'html'.");
        if (!root.TryGetProperty("recurrence", out var r)) throw Bad("recurrence", "'recurrence' is required.");
        var recurrence = ReadRecurrence(r);
        var recipients = new List<Guid>();
        if (root.TryGetProperty("recipients", out var list) && list.ValueKind != JsonValueKind.Null)
        {
            if (list.ValueKind != JsonValueKind.Array) throw Bad("recipients", "'recipients' must be an array of user ids.");
            foreach (var e in list.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.String || !e.TryGetGuid(out var g) || g == Guid.Empty) throw Bad("recipients", "Invalid user id.");
                if (!recipients.Contains(g)) recipients.Add(g);
            }
            if (recipients.Count > maxRecipients) throw Bad("recipients", $"At most {maxRecipients} recipients.");
        }
        return new ScheduleInput(kind, name, source, format, recurrence, recipients, Bool(root, "email") ?? true, Bool(root, "enabled") ?? true);
    }

    /// <summary>A recurrence body (also <c>/api/schedules/next-runs</c>: <c>{"recurrence":{..}}</c>).</summary>
    public static Recurrence ParseRecurrenceBody(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBodyBytes) throw Bad("$", "Body too large.");
        using var doc = Parse(utf8);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("recurrence", out var r))
            throw Bad("recurrence", "'recurrence' is required.");
        return ReadRecurrence(r);
    }

    public static Recurrence ParseRecurrence(string json)
    {
        using var doc = Parse(System.Text.Encoding.UTF8.GetBytes(json));
        return ReadRecurrence(doc.RootElement);
    }

    public static ScheduleSource ParseSource(string json)
    {
        using var doc = Parse(System.Text.Encoding.UTF8.GetBytes(json));
        return ReadSource(doc.RootElement);
    }

    public static Recurrence ReadRecurrence(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object) throw Bad("recurrence", "'recurrence' must be an object.");
        Only(r, "recurrence", "type", "time", "days", "day", "minutes", "timeZone", "calendar", "shift", "workingDaysOnly");
        var kind = Str(r, "type", "recurrence.type") switch
        {
            "daily" => RecurrenceKind.Daily,
            "weekdays" => RecurrenceKind.Weekdays,
            "weekly" => RecurrenceKind.Weekly,
            "monthly" => RecurrenceKind.Monthly,
            "interval" => RecurrenceKind.Interval,
            "productionDay" => RecurrenceKind.ProductionDay,
            "shiftEnd" => RecurrenceKind.ShiftEnd,
            _ => throw Bad("recurrence.type", "Unknown recurrence type (daily, weekdays, weekly, monthly, interval, productionDay, shiftEnd)."),
        };
        string? zone = null;
        if (Str(r, "timeZone", "recurrence.timeZone") is { } tz)
            zone = KeelTimeZones.Normalize(tz) ?? throw Bad("recurrence.timeZone", "Unknown time zone.");
        var result = new Recurrence(kind, TimeZone: kind == RecurrenceKind.Interval ? null : zone);
        switch (kind)
        {
            case RecurrenceKind.Interval:
                var minutes = Int(r, "minutes", "recurrence.minutes") ?? throw Bad("recurrence.minutes", "'minutes' is required.");
                if (minutes is < Recurrence.MinMinutes or > Recurrence.MaxMinutes)
                    throw Bad("recurrence.minutes", $"'minutes' must be {Recurrence.MinMinutes} to {Recurrence.MaxMinutes}.");
                return result with { Minutes = minutes };
            case RecurrenceKind.ProductionDay or RecurrenceKind.ShiftEnd:
                var calendar = Str(r, "calendar", "recurrence.calendar");
                if (calendar is not null && !WorkCalendar.IsValidName(calendar)) throw Bad("recurrence.calendar", "Invalid calendar name.");
                var shift = kind == RecurrenceKind.ShiftEnd ? Str(r, "shift", "recurrence.shift") : null;
                if (shift is not null && !WorkCalendar.IsValidName(shift)) throw Bad("recurrence.shift", "Invalid shift name.");
                return result with { Calendar = calendar, Shift = shift, WorkingDaysOnly = Bool(r, "workingDaysOnly") ?? true };
        }
        var text = Str(r, "time", "recurrence.time") ?? throw Bad("recurrence.time", "'time' (HH:mm) is required.");
        if (text.Length != 5 || !TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            throw Bad("recurrence.time", "'time' must be HH:mm.");
        result = result with { Time = time };
        if (kind == RecurrenceKind.Weekly)
        {
            if (!r.TryGetProperty("days", out var days) || days.ValueKind != JsonValueKind.Array || days.GetArrayLength() is 0 or > 7)
                throw Bad("recurrence.days", "'days' must list 1 to 7 weekdays.");
            var set = new HashSet<DayOfWeek>();
            foreach (var d in days.EnumerateArray())
            {
                var index = d.ValueKind == JsonValueKind.String ? Array.IndexOf(DayNames, d.GetString()) : -1;
                if (index < 0) throw Bad("recurrence.days", "Weekdays are mon, tue, wed, thu, fri, sat, sun.");
                set.Add((DayOfWeek)index);
            }
            return result with { Days = set };
        }
        if (kind == RecurrenceKind.Monthly)
        {
            var day = Int(r, "day", "recurrence.day") ?? throw Bad("recurrence.day", "'day' is required.");
            if (day is < 1 or > 31) throw Bad("recurrence.day", "'day' must be 1 to 31.");
            return result with { Day = day };
        }
        return result;
    }

    public static ScheduleSource ReadSource(JsonElement s)
    {
        if (s.ValueKind != JsonValueKind.Object) throw Bad("source", "'source' must be an object.");
        var type = Str(s, "type", "source.type") switch
        {
            "export" => ScheduleSourceType.Export,
            "dashboard" => ScheduleSourceType.Dashboard,
            "alarms" => ScheduleSourceType.Alarms,
            "objectSet" => ScheduleSourceType.ObjectSet,
            "watch" => ScheduleSourceType.Watch,
            _ => throw Bad("source.type", "Unknown source type (export, dashboard, alarms, objectSet, watch)."),
        };
        switch (type)
        {
            case ScheduleSourceType.Export:
                Only(s, "source", "type", "entity", "query", "label");
                var label = Str(s, "label", "source.label")?.Trim();
                if (label is { Length: > MaxNameLength }) throw Bad("source.label", "The label is too long.");
                return new(type) { Entity = Id(s, "entity"), QueryJson = Raw(s, "query", required: false) ?? "{}", Label = label is { Length: > 0 } ? label : null };
            case ScheduleSourceType.Dashboard:
                Only(s, "source", "type", "dashboard");
                return new(type) { Dashboard = Id(s, "dashboard") };
            case ScheduleSourceType.Alarms:
                Only(s, "source", "type", "minSeverity", "scopeEntity", "scope");
                var severity = Str(s, "minSeverity", "source.minSeverity");
                if (severity is not (null or "info" or "warning" or "critical")) throw Bad("source.minSeverity", "'minSeverity' must be info, warning or critical.");
                Guid? scope = null;
                if (Str(s, "scope", "source.scope") is { } text)
                    scope = Guid.TryParse(text, CultureInfo.InvariantCulture, out var g) ? g : throw Bad("source.scope", "Invalid scope id.");
                return new(type) { MinSeverity = severity, ScopeEntity = s.TryGetProperty("scopeEntity", out _) ? Id(s, "scopeEntity") : null, Scope = scope };
            case ScheduleSourceType.ObjectSet:
                Only(s, "source", "type", "set");
                return new(type) { Set = Id(s, "set") };
            default:
                Only(s, "source", "type", "entity", "ids", "filter");
                var ids = new List<Guid>();
                if (s.TryGetProperty("ids", out var list) && list.ValueKind != JsonValueKind.Null)
                {
                    if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxIds) throw Bad("source.ids", $"'ids' must list at most {MaxIds} ids.");
                    foreach (var e in list.EnumerateArray())
                        if (e.ValueKind != JsonValueKind.String || !e.TryGetGuid(out var g)) throw Bad("source.ids", "Invalid id.");
                        else if (!ids.Contains(g)) ids.Add(g);
                }
                var filter = Raw(s, "filter", required: false);
                if (ids.Count == 0 && filter is null) throw Bad("source", "A watch needs 'ids' or a 'filter'.");
                return new(type) { Entity = Id(s, "entity"), Ids = ids, FilterJson = filter };
        }
    }

    public static void WriteSource(Utf8JsonWriter w, ScheduleSource s)
    {
        w.WriteStartObject();
        w.WriteString("type", ScheduleSource.TypeName(s.Type));
        if (s.Entity is not null) w.WriteString("entity", s.Entity);
        if (s.QueryJson is not null) { w.WritePropertyName("query"); w.WriteRawValue(s.QueryJson); }
        if (s.Label is not null) w.WriteString("label", s.Label);
        if (s.Dashboard is not null) w.WriteString("dashboard", s.Dashboard);
        if (s.MinSeverity is not null) w.WriteString("minSeverity", s.MinSeverity);
        if (s.ScopeEntity is not null) w.WriteString("scopeEntity", s.ScopeEntity);
        if (s.Scope is { } scope) w.WriteString("scope", scope);
        if (s.Set is not null) w.WriteString("set", s.Set);
        if (s.Type == ScheduleSourceType.Watch)
        {
            w.WriteStartArray("ids");
            foreach (var id in s.Ids ?? []) w.WriteStringValue(id);
            w.WriteEndArray();
            if (s.FilterJson is not null) { w.WritePropertyName("filter"); w.WriteRawValue(s.FilterJson); }
        }
        w.WriteEndObject();
    }

    public static void WriteRecurrence(Utf8JsonWriter w, Recurrence r)
    {
        w.WriteStartObject();
        w.WriteString("type", r.Kind switch
        {
            RecurrenceKind.Daily => "daily",
            RecurrenceKind.Weekdays => "weekdays",
            RecurrenceKind.Weekly => "weekly",
            RecurrenceKind.Monthly => "monthly",
            RecurrenceKind.Interval => "interval",
            RecurrenceKind.ProductionDay => "productionDay",
            _ => "shiftEnd",
        });
        if (r.Kind is RecurrenceKind.Daily or RecurrenceKind.Weekdays or RecurrenceKind.Weekly or RecurrenceKind.Monthly)
            w.WriteString("time", r.Time.ToString("HH:mm", CultureInfo.InvariantCulture));
        if (r.Kind == RecurrenceKind.Weekly)
        {
            w.WriteStartArray("days");
            for (var d = 1; d <= 7; d++)
                if (r.Days?.Contains((DayOfWeek)(d % 7)) == true) w.WriteStringValue(DayNames[d % 7]);
            w.WriteEndArray();
        }
        if (r.Kind == RecurrenceKind.Monthly) w.WriteNumber("day", r.Day);
        if (r.Kind == RecurrenceKind.Interval) w.WriteNumber("minutes", r.Minutes);
        if (r.Calendar is not null) w.WriteString("calendar", r.Calendar);
        if (r.Shift is not null) w.WriteString("shift", r.Shift);
        if (r.Kind == RecurrenceKind.ProductionDay) w.WriteBoolean("workingDaysOnly", r.WorkingDaysOnly);
        if (r.TimeZone is not null) w.WriteString("timeZone", r.TimeZone);
        w.WriteEndObject();
    }

    public static string ToJson(Action<Utf8JsonWriter> write)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer)) write(w);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static JsonDocument Parse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            return JsonDocument.Parse(utf8.ToArray(), Options);
        }
        catch (JsonException)
        {
            throw Bad("$", "Malformed JSON.");
        }
    }

    private static void Only(JsonElement e, string path, params string[] allowed)
    {
        foreach (var p in e.EnumerateObject())
            if (Array.IndexOf(allowed, p.Name) < 0) throw Bad(path == "$" ? p.Name : path + "." + p.Name, $"Unknown property '{p.Name}'.");
    }

    private static string? Str(JsonElement e, string name, string? field = null)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : throw Bad(field ?? name, $"'{name}' must be a string.");
    }

    private static string Id(JsonElement e, string name)
    {
        var value = Str(e, name, "source." + name);
        return value is { Length: > 0 and <= MaxIdLength } && !value.Any(char.IsControl) ? value : throw Bad("source." + name, $"'{name}' is required.");
    }

    private static bool? Bool(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Bad(name, $"'{name}' must be true or false."),
        };
    }

    private static int? Int(JsonElement e, string name, string field)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : throw Bad(field, $"'{name}' must be a whole number.");
    }

    private static string? Raw(JsonElement e, string name, bool required)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            return required ? throw Bad("source." + name, $"'{name}' is required.") : null;
        if (v.ValueKind != JsonValueKind.Object) throw Bad("source." + name, $"'{name}' must be an object.");
        var raw = v.GetRawText();
        return raw.Length <= MaxQueryBytes ? raw : throw Bad("source." + name, $"'{name}' exceeds {MaxQueryBytes} bytes.");
    }

    private static KeelQueryException Bad(string field, string message) => new(message) { Field = field };
}
