using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Time;

/// <summary>
/// The JSON definition of a <see cref="WorkCalendar"/> (camelCase, unknown properties rejected):
/// <c>{"productionDayStart":"06:00","workingDays":["mon",..]?,"shifts":[{"name":"Night","caption"?,"start":"22:00","end":"06:00",
/// "days":["mon",..]}],"holidays":[{"date":"2026-12-25","name":"Christmas","yearly":true}]}</c>. Times are <c>HH:mm</c>; at most 12 shifts
/// (distinct names) and 366 holidays. Problems are collected per field and thrown as one <see cref="KeelValidationException"/>.
/// </summary>
public static class WorkCalendarJson
{
    public const int MaxBytes = 32_768;
    private static readonly string[] DayNames = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    /// <summary>Parses and validates <paramref name="definition"/> (UTF-8 JSON) as calendar <paramref name="name"/>.</summary>
    public static WorkCalendar Parse(string name, ReadOnlySpan<byte> definition)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Error(string field, string message) => errors.TryAdd(field, [message]);
        if (definition.Length > MaxBytes) throw new KeelQueryException($"The calendar definition exceeds {MaxBytes} bytes.");
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(definition.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            throw new KeelQueryException("The calendar definition is not valid JSON.") { Field = "definition" };
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new KeelQueryException("The calendar definition must be an object.") { Field = "definition" };
            var start = TimeOnly.MinValue;
            IReadOnlySet<DayOfWeek>? working = null;
            var shifts = new List<WorkShift>();
            var holidays = new List<WorkHoliday>();
            foreach (var p in root.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "productionDayStart":
                        if (Time(p.Value) is { } t) start = t;
                        else Error("definition.productionDayStart", "Expected a time HH:mm.");
                        break;
                    case "workingDays":
                        working = p.Value.ValueKind == JsonValueKind.Null ? null : Days(p.Value, "definition.workingDays", Error);
                        break;
                    case "shifts": Shifts(p.Value, shifts, Error); break;
                    case "holidays": Holidays(p.Value, holidays, Error); break;
                    default: Error("definition", $"Unknown property '{Short(p.Name)}'."); break;
                }
            }
            if (errors.Count > 0) throw new KeelValidationException(errors);
            return new WorkCalendar(name, start, shifts, holidays, working);
        }
    }

    public static WorkCalendar Parse(string name, string definition) => Parse(name, Encoding.UTF8.GetBytes(definition));

    private static void Shifts(JsonElement value, List<WorkShift> shifts, Action<string, string> error)
    {
        if (value.ValueKind != JsonValueKind.Array) { error("definition.shifts", "Expected an array."); return; }
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var path = $"definition.shifts[{i++}]";
            if (shifts.Count == WorkCalendar.MaxShifts) { error("definition.shifts", $"At most {WorkCalendar.MaxShifts} shifts."); return; }
            if (item.ValueKind != JsonValueKind.Object) { error(path, "Expected an object."); continue; }
            string? name = null, caption = null;
            TimeOnly? start = null, end = null;
            IReadOnlySet<DayOfWeek>? days = null;
            foreach (var p in item.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "name": name = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null; break;
                    case "caption":
                        caption = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                        if (caption is { Length: > WorkCalendar.MaxCaptionLength } || caption?.Any(char.IsControl) == true)
                            error(path + ".caption", $"At most {WorkCalendar.MaxCaptionLength} characters without control characters.");
                        break;
                    case "start": start = Time(p.Value); if (start is null) error(path + ".start", "Expected a time HH:mm."); break;
                    case "end": end = Time(p.Value); if (end is null) error(path + ".end", "Expected a time HH:mm."); break;
                    case "days": days = Days(p.Value, path + ".days", error); break;
                    default: error(path, $"Unknown property '{Short(p.Name)}'."); break;
                }
            }
            if (!WorkCalendar.IsValidName(name)) error(path + ".name", "A shift name is 1-64 characters: a letter, then letters, digits, '_' or '-'.");
            else if (shifts.Any(s => s.Name == name)) error(path + ".name", $"Shift '{name}' is declared twice.");
            if (start is null || end is null) error(path, "A shift needs 'start' and 'end'.");
            if (days is null || days.Count == 0) error(path + ".days", "A shift needs at least one weekday.");
            if (name is not null && start is { } s0 && end is { } e0 && days is { Count: > 0 })
                shifts.Add(new WorkShift(name, s0, e0, days, string.IsNullOrWhiteSpace(caption) ? null : caption.Trim()));
        }
    }

    private static void Holidays(JsonElement value, List<WorkHoliday> holidays, Action<string, string> error)
    {
        if (value.ValueKind != JsonValueKind.Array) { error("definition.holidays", "Expected an array."); return; }
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var path = $"definition.holidays[{i++}]";
            if (holidays.Count == WorkCalendar.MaxHolidays) { error("definition.holidays", $"At most {WorkCalendar.MaxHolidays} holidays."); return; }
            if (item.ValueKind != JsonValueKind.Object) { error(path, "Expected an object."); continue; }
            DateOnly? date = null;
            var name = "";
            var yearly = false;
            foreach (var p in item.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "date":
                        if (p.Value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(p.Value.GetString(), "yyyy-MM-dd",
                                CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date = d;
                        else error(path + ".date", "Expected a date yyyy-MM-dd.");
                        break;
                    case "name": name = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()?.Trim() ?? "" : ""; break;
                    case "yearly": yearly = p.Value.ValueKind == JsonValueKind.True; break;
                    default: error(path, $"Unknown property '{Short(p.Name)}'."); break;
                }
            }
            if (name.Length > WorkCalendar.MaxCaptionLength || name.Any(char.IsControl))
                error(path + ".name", $"At most {WorkCalendar.MaxCaptionLength} characters without control characters.");
            else if (date is { } dt) holidays.Add(new WorkHoliday(dt, name, yearly));
            else error(path + ".date", "A holiday needs a date.");
        }
    }

    private static HashSet<DayOfWeek>? Days(JsonElement value, string path, Action<string, string> error)
    {
        if (value.ValueKind != JsonValueKind.Array) { error(path, "Expected an array of weekdays (mon..sun)."); return null; }
        var set = new HashSet<DayOfWeek>();
        foreach (var item in value.EnumerateArray())
        {
            var index = item.ValueKind == JsonValueKind.String ? Array.IndexOf(DayNames, item.GetString()) : -1;
            if (index < 0) { error(path, "Weekdays are mon, tue, wed, thu, fri, sat, sun."); return null; }
            set.Add((DayOfWeek)index);
        }
        return set;
    }

    private static TimeOnly? Time(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 5 } text
        && TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    private static string Short(string name) => name.Length > 64 ? name[..64] : name;

    /// <summary>The weekday wire name (<c>mon</c>).</summary>
    public static string DayName(DayOfWeek day) => DayNames[(int)day];

    /// <summary>Writes the definition of <paramref name="calendar"/> (canonical order: weekdays Monday first).</summary>
    public static void Write(Utf8JsonWriter w, WorkCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(calendar);
        w.WriteStartObject();
        w.WriteString("productionDayStart", Format(calendar.ProductionDayStart));
        if (calendar.WorkingDays is { Count: > 0 } working) WriteDays(w, "workingDays", working);
        w.WriteStartArray("shifts");
        foreach (var s in calendar.Shifts)
        {
            w.WriteStartObject();
            w.WriteString("name", s.Name);
            if (s.Caption is not null) w.WriteString("caption", s.Caption);
            w.WriteString("start", Format(s.Start));
            w.WriteString("end", Format(s.End));
            WriteDays(w, "days", s.Days);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("holidays");
        foreach (var h in calendar.Holidays)
        {
            w.WriteStartObject();
            w.WriteString("date", h.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            w.WriteString("name", h.Name);
            if (h.Yearly) w.WriteBoolean("yearly", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>The canonical definition JSON of <paramref name="calendar"/>.</summary>
    public static string ToJson(WorkCalendar calendar)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream)) Write(w, calendar);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteDays(Utf8JsonWriter w, string name, IReadOnlySet<DayOfWeek> days)
    {
        w.WriteStartArray(name);
        for (var i = 1; i <= 7; i++)
            if (days.Contains((DayOfWeek)(i % 7))) w.WriteStringValue(DayNames[i % 7]);
        w.WriteEndArray();
    }

    public static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
