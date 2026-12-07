using System.Globalization;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Alarms;

namespace Keel.AspNetCore.Alarms;

/// <summary>
/// The caller's view of alarms (one per request): the visible rules (<see cref="AlarmSecurity.VisibleRules"/>) and, for rules whose access
/// is restricted, the per-object check — the scope object must exist and pass the caller's read predicate (database), and the telemetry
/// predicate must admit it (<see cref="AlarmSecurity.TelemetryAdmits"/>). Anything else is invisible, and single alarms answer 404 alike.
/// </summary>
internal sealed partial class AlarmVisibility(KeelCall call)
{
    public Dictionary<string, (AlarmRuleDescriptor Rule, AlarmAccess Access)> Rules { get; } =
        AlarmSecurity.VisibleRules(call.Permissions, call.Runtime.Registry);

    /// <summary>May the caller acknowledge / shelve / comment alarms of <paramref name="rule"/>? Never under view-as.</summary>
    public bool CanHandle(AlarmRuleDescriptor rule) => call.ViewAs is null && AlarmSecurity.CanHandle(call.Permissions, rule);

    /// <summary>Is there any visible rule the caller may handle?</summary>
    public bool CanHandleAny => Rules.Values.Any(r => CanHandle(r.Rule));

    /// <summary>The visible ones of <paramref name="alarms"/> (order kept).</summary>
    public async Task<List<T>> FilterAsync<T>(IReadOnlyList<T> alarms, Func<T, (string RuleId, Guid ScopeId)> key)
    {
        var restricted = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal); // scope entity ⇒ ids to check
        foreach (var a in alarms)
        {
            var (ruleId, scope) = key(a);
            if (Rules.TryGetValue(ruleId, out var r) && r.Access == AlarmAccess.Restricted)
            {
                if (!restricted.TryGetValue(r.Rule.ScopeEntityId, out var set)) restricted[r.Rule.ScopeEntityId] = set = [];
                set.Add(scope);
            }
        }
        var readable = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        var postgres = call.Runtime.Postgres;
        foreach (var (entityId, ids) in restricted)
        {
            var entity = call.Runtime.Registry.Get(entityId);
            var permissions = call.Permissions.For(entity);
            var found = readable[entityId] = [];
            foreach (var chunk in ids.Chunk(500))
                foreach (var row in await postgres.ReadRowsAsync(postgres.Compiler.BuildReadableKeys(entity, chunk, permissions, call.Context),
                             call.Context, call.Aborted))
                    found.Add(row[0].AsGuid);
        }
        var result = new List<T>(alarms.Count);
        foreach (var a in alarms)
        {
            var (ruleId, scope) = key(a);
            if (!Rules.TryGetValue(ruleId, out var r)) continue;
            if (r.Access == AlarmAccess.Restricted
                && (!readable[r.Rule.ScopeEntityId].Contains(scope)
                    || !AlarmSecurity.TelemetryAdmits(call.Permissions, call.Runtime.Registry, r.Rule, scope, call.Context)))
                continue;
            result.Add(a);
        }
        return result;
    }

    /// <summary>The alarm when the caller may see it; otherwise 404 (unknown, other tenant and invisible alike).</summary>
    public async Task<(AlarmInstance Alarm, AlarmRuleDescriptor Rule)> RequireAsync(Guid id)
    {
        if (await call.Runtime.AlarmStore.GetAsync(call.Context, id, call.Aborted) is not { } alarm
            || !Rules.TryGetValue(alarm.RuleId, out var r)
            || (await FilterAsync([alarm], static a => (a.RuleId, a.ScopeId))).Count == 0)
            throw new KeelNotFoundException();
        return (alarm, r.Rule);
    }

    /// <summary>One alarm for the caller: texts translated, unreadable values masked, never values of rules the caller cannot see.</summary>
    public void Write(Utf8JsonWriter w, AlarmInstance alarm, AlarmRuleDescriptor rule, DateTimeOffset now)
    {
        var registry = call.Runtime.Registry;
        w.WriteStartObject();
        w.WriteString("id", alarm.Id);
        w.WriteString("rule", rule.Id);
        w.WriteString("caption", call.Text.Alarm(rule));
        w.WriteString("entity", rule.EntityId);
        w.WriteString("scopeEntity", rule.ScopeEntityId);
        w.WriteString("scopeId", alarm.ScopeId);
        if (AlarmText.ScopeName(rule, alarm, call.Permissions, registry) is { } name) w.WriteString("scopeName", name);
        else w.WriteNull("scopeName");
        WriteZone(w, alarm, rule);
        w.WriteString("severity", AlarmNames.Severity(alarm.Severity));
        w.WriteString("state", AlarmNames.State(alarm.State));
        w.WriteString("condition", AlarmNames.Condition(rule.Condition));
        w.WriteString("message", AlarmText.Message(rule, alarm, call.Text, call.Permissions, registry,
            new Keel.Runtime.I18n.ReaderFormat(call.FormatLocale, call.ViewerZone, call.Text)));
        if (rule.IsTelemetry && alarm.Value is { } v && double.IsFinite(v)) w.WriteNumber("value", v);
        else w.WriteNull("value");
        Time(w, "raisedAt", alarm.RaisedAt);
        Time(w, "lastRaisedAt", alarm.LastRaisedAt);
        Time(w, "clearedAt", alarm.ClearedAt);
        Time(w, "acknowledgedAt", alarm.AcknowledgedAt);
        Time(w, "closedAt", alarm.ClosedAt);
        Time(w, "shelvedUntil", alarm.IsShelved(now) ? alarm.ShelvedUntil : null);
        w.WriteBoolean("shelved", alarm.IsShelved(now));
        w.WriteNumber("occurrences", alarm.Occurrences);
        w.WriteBoolean("canHandle", CanHandle(rule) && alarm.State != AlarmState.Closed);
        w.WriteString("version", alarm.Version.ToString(CultureInfo.InvariantCulture));
        w.WriteEndObject();
    }

    public static void Time(Utf8JsonWriter w, string name, DateTimeOffset? value)
    {
        if (value is { } t) w.WriteString(name, t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
        else w.WriteNull(name);
    }

    /// <summary>Opaque keyset cursor of a listing: <c>{ticks}.{id}</c> of the last item.</summary>
    public static string Cursor(AlarmInstance last) =>
        last.LastRaisedAt.UtcTicks.ToString(CultureInfo.InvariantCulture) + "." + last.Id.ToString("N");

    public static bool TryParseCursor(string text, out (DateTimeOffset At, Guid Id) cursor)
    {
        cursor = default;
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || !long.TryParse(text.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParseExact(text.AsSpan(dot + 1), "N", out var id))
            return false;
        cursor = (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        return true;
    }
}
