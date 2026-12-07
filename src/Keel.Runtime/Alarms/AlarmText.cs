using System.Globalization;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;

namespace Keel.Runtime.Alarms;

/// <summary>
/// The caller's text of an alarm: the (translated) message template with its placeholders filled. Values the caller may not read are
/// masked (<see cref="Masked"/>): the scope object's display value needs its display member, entity placeholders their member. Telemetry
/// values are visible only to callers who see the alarm at all (which already requires the watched member).
/// </summary>
public static class AlarmText
{
    public const string Masked = "•••";

    public static string Message(AlarmRuleDescriptor rule, AlarmInstance alarm, TextSource text, EffectivePermissions permissions,
        ModelRegistry registry, ReaderFormat? format = null)
    {
        format ??= ReaderFormat.Invariant;
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(alarm);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(registry);
        var template = text.AlarmMessage(rule);
        var args = new List<(string, string)> { ("scope", ScopeName(rule, alarm, permissions, registry) ?? Masked) };
        if (rule.IsTelemetry)
        {
            var unit = registry.Find(rule.EntityId) is { } e && rule.Member >= 0 ? e.Members[rule.Member].Unit : null;
            string Num(double? v) => v is { } x ? format.Number(x) + (unit is null ? "" : " " + unit) : "";
            args.Add(("value", Num(alarm.Value)));
            args.Add(("threshold", Num(rule.Condition == AlarmCondition.Below ? rule.Low : rule.High)));
            args.Add(("low", Num(rule.Low)));
            args.Add(("high", Num(rule.High)));
        }
        else if (registry.Find(rule.EntityId) is { } entity)
        {
            var values = AlarmJson.ReadValues(alarm.Values);
            var p = permissions.For(entity);
            foreach (var m in entity.Members)
            {
                if (template.IndexOf("{" + m.Name + "}", StringComparison.Ordinal) < 0) continue;
                args.Add((m.Name, p.CanReadMember(m.Index) ? format.Value(m, values.GetValueOrDefault(m.Name)) : Masked));
            }
        }
        return TextSource.Format(template, [.. args]);
    }

    /// <summary>The scope object's display value when the caller may read the display member; null otherwise.</summary>
    public static string? ScopeName(AlarmRuleDescriptor rule, AlarmInstance alarm, EffectivePermissions permissions, ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(alarm);
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(registry);
        if (alarm.ScopeName is null || registry.Find(rule.ScopeEntityId) is not { } scope) return null;
        return permissions.For(scope).CanReadMember(scope.DisplayIndex) ? alarm.ScopeName : null;
    }

    public static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
