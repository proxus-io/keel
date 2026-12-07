using Keel.Metadata;
using Keel.Runtime.Alarms;
using Keel.Runtime.Time;

namespace Keel.AspNetCore.Alarms;

/// <summary>
/// Working-time limits of telemetry rules (<c>[Alarm(Calendar = AlarmCalendar.WorkingTime)]</c>, <c>Shifts = [..]</c>): a raise is kept only
/// when it happens on a working production day inside a shift (or, with <c>Shifts</c>, inside one of the named shifts) of the scope object's
/// site calendar. A suppressed raise leaves the scope inactive, so a violation that continues into working time raises at its next bucket.
/// </summary>
public sealed partial class AlarmEngine
{
    /// <summary>True when <paramref name="at"/> is inside the rule's working time on <paramref name="clock"/>.</summary>
    public static bool InWorkingTime(AlarmRuleDescriptor rule, BusinessClock clock, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(clock);
        var shift = clock.ShiftAt(at);
        if (rule.Shifts is { Count: > 0 } names) return shift is { } s && names.Contains(s.Name, StringComparer.Ordinal);
        if (rule.Calendar != AlarmCalendar.WorkingTime) return true;
        return clock.IsWorkingDay(clock.ProductionDate(at)) && (clock.Calendar.Shifts.Count == 0 || shift is not null);
    }

    /// <summary>Drops raises outside working time (see the class remarks); null filter when the rule has no limits.</summary>
    private async Task<List<AlarmTransition>> WorkingTimeAsync(Guid tenant, AlarmRuleDescriptor rule, AlarmRuleState state,
        List<AlarmTransition> transitions, CancellationToken ct)
    {
        if (!rule.UsesCalendar || !runtime.UsesBusinessTime || transitions.Count == 0
            || runtime.Registry.Find(rule.ScopeEntityId) is not { BusinessZone: not null } scope) return transitions;
        var ids = transitions.Where(t => t.Raise).Select(t => t.Scope).Distinct().ToList();
        if (ids.Count == 0) return transitions;
        var times = await runtime.BusinessTime.ResolveAsync(tenant, scope, ids, ct);
        var kept = new List<AlarmTransition>(transitions.Count);
        for (var i = 0; i < transitions.Count; i++)
        {
            var t = transitions[i];
            if (!t.Raise || !times.TryGetValue(t.Scope, out var of) || InWorkingTime(rule, of.Clock, DateTimeOffset.FromUnixTimeMilliseconds(t.AtMs)))
            {
                kept.Add(t);
                continue;
            }
            var later = false;
            for (var j = i + 1; j < transitions.Count && !later; j++) later = transitions[j].Scope == t.Scope;
            if (!later && state.Scopes.TryGetValue(t.Scope, out var track))
            {
                track.Active = false;
                track.PendingSinceMs = null;
            }
        }
        return kept;
    }
}
