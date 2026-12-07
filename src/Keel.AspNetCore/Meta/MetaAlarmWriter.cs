using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Alarms;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// The <c>"alarms"</c> section of the meta (written when the alarm API is served and the caller can see at least one rule):
/// <c>{"canHandle":bool,"rules":[{"id","entity","scopeEntity","caption","severity","condition","member"?,"scope"?,"canHandle"}]}</c>.
/// Rules the caller cannot see (<see cref="AlarmSecurity"/>) are absent; <c>member</c> / <c>scope</c> are the telemetry member names used by
/// the embedded trend chart.
/// </summary>
public static class MetaAlarmWriter
{
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, EffectivePermissions permissions, TextSource text)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(registry);
        var visible = AlarmSecurity.VisibleRules(permissions, registry);
        if (visible.Count == 0) return;
        w.WriteStartObject("alarms");
        w.WriteBoolean("canHandle", visible.Values.Any(v => AlarmSecurity.CanHandle(permissions, v.Rule)));
        w.WriteStartArray("rules");
        foreach (var (rule, _) in visible.Values)
        {
            var entity = registry.Find(rule.EntityId)!;
            w.WriteStartObject();
            w.WriteString("id", rule.Id);
            w.WriteString("entity", rule.EntityId);
            w.WriteString("scopeEntity", rule.ScopeEntityId);
            w.WriteString("caption", text.Alarm(rule));
            w.WriteString("severity", AlarmNames.Severity(rule.Severity));
            w.WriteString("condition", AlarmNames.Condition(rule.Condition));
            if (rule.Member >= 0) w.WriteString("member", entity.Members[rule.Member].Name);
            if (rule.Scope >= 0) w.WriteString("scope", entity.Members[rule.Scope].Name);
            if (rule.Calendar == AlarmCalendar.WorkingTime) w.WriteString("calendar", "workingTime");
            if (rule.Shifts.Count > 0)
            {
                w.WriteStartArray("shifts");
                foreach (var s in rule.Shifts) w.WriteStringValue(s);
                w.WriteEndArray();
            }
            w.WriteBoolean("canHandle", AlarmSecurity.CanHandle(permissions, rule));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
