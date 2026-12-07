using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Logic;

/// <summary>Startup checks of state machines (<see cref="ModelRegistry.StateMachines"/>) that need the runtime (criteria resolution, roles).</summary>
public static class StateMachineRules
{
    /// <summary>One role that may run a transition but cannot read (or filter) a field its guard uses.</summary>
    public sealed record GuardFieldIssue(string Role, string Transition, string Message);

    /// <summary>
    /// Validates every transition guard in system mode (fields resolve, operators suit the types, operands convert; collection criteria
    /// allowed). All problems are reported in one <see cref="InvalidOperationException"/>.
    /// </summary>
    public static void Validate(ModelRegistry registry)
    {
        var resolver = new FieldResolver(registry);
        var probe = new CriteriaContext(Guid.Empty, Guid.Empty, DateTimeOffset.UnixEpoch);
        var errors = new List<string>();
        foreach (var machine in registry.StateMachines)
        {
            var entity = registry.Get(machine.EntityId);
            foreach (var t in machine.Transitions)
            {
                if (t.Guard is null) continue;
                try
                {
                    CriteriaWalker.Validate(resolver, entity, t.Guard, null, probe);
                }
                catch (KeelQueryException ex)
                {
                    errors.Add($"Transition '{t.Id}' has an invalid guard: {ex.Message}");
                }
            }
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
    }

    /// <summary>
    /// Roles that may run a guarded transition but could not evaluate its guard themselves. Guards run in system mode, so the transition's
    /// presence in <c>$actions</c> reveals one bit about those fields (the same property as action TargetCriteria): logged as a warning.
    /// </summary>
    public static IReadOnlyList<GuardFieldIssue> UnreadableGuardFields(SecurityEngine engine)
    {
        var issues = new List<GuardFieldIssue>();
        var registry = engine.Registry;
        var resolver = new FieldResolver(registry);
        var probe = new CriteriaContext(Guid.Empty, Guid.Empty, DateTimeOffset.UnixEpoch);
        foreach (var role in engine.RoleNames.Order(StringComparer.Ordinal))
        {
            var permissions = engine.For([role]);
            foreach (var machine in registry.StateMachines)
            {
                var entity = registry.Get(machine.EntityId);
                var p = permissions.For(entity);
                if (!p.CanRead) continue;
                foreach (var action in machine.Actions)
                {
                    if (action.Transition?.Guard is not { } guard || !permissions.CanExecute(action)) continue;
                    try
                    {
                        CriteriaWalker.Validate(resolver, entity, guard, p, probe);
                    }
                    catch (KeelQueryException ex)
                    {
                        issues.Add(new GuardFieldIssue(role, action.Id, ex.Message));
                    }
                }
            }
        }
        return issues;
    }
}
