using System.Collections.Frozen;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Json;
using Keel.Runtime.Security;

namespace Keel.Runtime.Views;

/// <summary>An appearance rule with its criteria parsed at startup and the member names the criteria reads.</summary>
public sealed record AppearanceRule(AppearanceRuleDescriptor Descriptor, CriteriaNode? Criteria, IReadOnlyList<string> Fields);

/// <summary>
/// Conditional Appearance rules: parsed strictly at startup (a malformed rule stops the host, like <c>[RuleCriteria]</c>) and trimmed
/// per caller. A rule is dropped when its criteria read a member the caller cannot read (its effect would reveal the value);
/// targets the caller cannot see are removed and a rule left without targets is dropped. Appearance is presentation only — the
/// server never enforces Visible/Enabled.
/// </summary>
public static class AppearanceRules
{
    public static FrozenDictionary<string, AppearanceRule[]> Build(ModelRegistry registry)
    {
        var errors = new List<string>();
        var result = new Dictionary<string, AppearanceRule[]>(StringComparer.Ordinal);
        foreach (var e in registry.Entities.Where(e => e.Appearance.Count > 0))
        {
            var rules = new List<AppearanceRule>();
            foreach (var a in e.Appearance)
            {
                try
                {
                    var criteria = a.Criteria is null ? null : CriteriaJson.Parse(a.Criteria);
                    var fields = criteria is null ? [] : Fields(criteria).Distinct(StringComparer.Ordinal).ToList();
                    var bad = fields.FirstOrDefault(f => e.FindMember(f) is null);
                    if (bad is not null) { errors.Add($"{a.Id}: unknown member '{bad}'."); continue; }
                    rules.Add(new AppearanceRule(a, criteria, fields));
                }
                catch (KeelQueryException ex)
                {
                    errors.Add($"{a.Id}: {ex.Message}");
                }
            }
            result[e.Id] = [.. rules];
        }
        if (errors.Count > 0)
            throw new InvalidOperationException("Keel: invalid appearance rules:" + Environment.NewLine + string.Join(Environment.NewLine, errors));
        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>Every field path a criteria tree reads.</summary>
    public static IEnumerable<string> Fields(CriteriaNode node) => node switch
    {
        GroupNode g => g.Operands.SelectMany(Fields),
        NotNode n => Fields(n.Operand),
        CompareNode c => [c.Field],
        InNode i => [i.Field],
        BetweenNode b => [b.Field],
        NullCheckNode n => [n.Field],
        PeriodNode p => [p.Field],
        CollectionNode c => ["$" + c.Collection], // never readable as a member: rules using collections are dropped by Trim
        HierarchyNode => ["$tree"], // tree relations are SQL-only: such rules are dropped by Trim too
        RelationNode => ["$relation"], // relation criteria are SQL-only too
        InSetNode => ["$inSet"], // object sets are resolved per request (SQL only)
        _ => [],
    };

    /// <summary>The rules (with their visible targets) this caller may receive.</summary>
    public static List<(AppearanceRule Rule, IReadOnlyList<string> Targets)> Trim(EntityDescriptor e, IReadOnlyList<AppearanceRule> rules,
        EffectivePermissions permissions)
    {
        var p = permissions.For(e);
        var result = new List<(AppearanceRule, IReadOnlyList<string>)>();
        if (!p.CanRead) return result;
        foreach (var rule in rules)
        {
            if (rule.Fields.Any(f => !p.CanReadMember(f))) continue;
            var targets = rule.Descriptor.Targets.Where(t => t == "*"
                || (e.FindMember(t) is { } m && p.CanReadMember(m.Index))
                || (e.FindCalculated(t) is { } c && p.CanReadCalculated(c))
                || (e.FindCollection(t) is { } coll && permissions.CanReadCollection(coll))).ToList();
            if (targets.Count > 0) result.Add((rule, targets));
        }
        return result;
    }
}
