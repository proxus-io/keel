using System.Buffers;
using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Alarms;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Live;

/// <summary>
/// Alarm transitions on the event stream (<c>event: alarm</c>), filtered per subscriber with <see cref="AlarmSecurity"/>: nothing for
/// callers who cannot see the rule; <c>{"op":"raise|ack|clear|shelve|unshelve|comment|close|reraise","id":"…","severity":"critical","self":false}</c>
/// when every alarm of the rule is visible to them; and one payload-less <c>{"op":"change","id":null,"severity":null,"self":false}</c> per
/// publish for callers whose scope permissions are criteria-based (they learn neither ids nor severities of objects they may not read; the
/// client refetches through the secured API). Never values, messages or the actor.
/// </summary>
public sealed partial class LiveHub
{
    public const string AlarmEvent = "alarm";
    private FrozenDictionary<string, AlarmRuleDescriptor>? _rules;

    private FrozenDictionary<string, AlarmRuleDescriptor> Rules =>
        _rules ??= AlarmSecurity.AllRules(Registry).ToFrozenDictionary(r => r.Id, StringComparer.Ordinal);

    public void PublishAlarms(IReadOnlyList<AlarmChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var tenant in changes.GroupBy(c => c.TenantId))
        {
            var subscribers = Snapshot(tenant.Key);
            if (subscribers.Length == 0) continue;
            var memo = new Dictionary<EffectivePermissions, List<(AlarmChange Change, AlarmAccess Access)>>(ReferenceEqualityComparer.Instance);
            var queued = 0L;
            foreach (var subscriber in subscribers)
            {
                if (!memo.TryGetValue(subscriber.Permissions, out var visible))
                {
                    visible = [];
                    foreach (var change in tenant)
                        if (Rules.TryGetValue(change.RuleId, out var rule)
                            && AlarmSecurity.Access(subscriber.Permissions, Registry, rule) is not AlarmAccess.None and var access)
                            visible.Add((change, access));
                    memo[subscriber.Permissions] = visible;
                }
                var restricted = false;
                foreach (var (change, access) in visible)
                {
                    if (access == AlarmAccess.Restricted)
                    {
                        if (restricted) continue;
                        restricted = true;
                        if (subscriber.TryEnqueue(new LiveMessage(AlarmEvent, AlarmJson(null)))) queued++;
                        continue;
                    }
                    var self = change.ActorId != Guid.Empty && change.ActorId == subscriber.UserId && !subscriber.IsViewAs;
                    if (subscriber.TryEnqueue(new LiveMessage(AlarmEvent, AlarmJson(change, self)))) queued++;
                }
            }
            if (queued > 0) KeelInstrumentation.LiveEvents.Add(queued);
        }
    }

    /// <summary>The client payload of one alarm event (null change ⇒ the payload-less "change").</summary>
    public static string AlarmJson(AlarmChange? change, bool self = false)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            if (change is null)
            {
                w.WriteString("op", "change");
                w.WriteNull("id");
                w.WriteNull("severity");
                w.WriteBoolean("self", false);
            }
            else
            {
                w.WriteString("op", AlarmNames.Event(change.Kind));
                w.WriteString("id", change.AlarmId);
                w.WriteString("severity", AlarmNames.Severity(change.Severity));
                w.WriteBoolean("self", self);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
