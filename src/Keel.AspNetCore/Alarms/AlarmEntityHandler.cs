using Keel.Events;
using Keel.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Alarms;

/// <summary>
/// Outbox consumer <c>keel.alarms.entity</c>: re-evaluates the criteria alarm rules of a changed entity for the changed objects at once
/// (created / updated objects that match raise, objects that no longer match or were deleted clear). Waits for the rule's advisory lock,
/// so a change is never lost to a concurrent sweep.
/// </summary>
internal sealed class AlarmEntityHandler(IReadOnlyCollection<string> topics) : IKeelEventHandler
{
    public const string ConsumerName = "keel.alarms.entity";

    public string Name => ConsumerName;
    public IReadOnlyCollection<string> Topics { get; } = topics;

    /// <summary>The entity-specific topics of the modules' criteria rules (empty ⇒ no handler is registered).</summary>
    public static IReadOnlyCollection<string> TopicsOf(IEnumerable<EntityDescriptor> entities) =>
        [.. entities.Where(e => e.Alarms.Any(a => !a.IsTelemetry)).Select(e => KeelTopics.EntityChangedOf(e.Id)).Distinct(StringComparer.Ordinal)];

    public async ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken)
    {
        var changed = e.AsEntityChanged();
        if (changed.Ids.Count == 0) return;
        var runtime = context.Services.GetRequiredService<KeelRuntime>();
        if (!runtime.AlarmsActive) return;
        foreach (var rule in runtime.AlarmRules.Values)
            if (!rule.IsTelemetry && string.Equals(rule.EntityId, changed.EntityId, StringComparison.Ordinal))
                await runtime.AlarmEngine.EvaluateEntityAsync(context.TenantId, rule, [.. changed.Ids], cancellationToken);
    }
}
