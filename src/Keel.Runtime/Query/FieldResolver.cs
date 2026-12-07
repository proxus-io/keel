using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Query;

/// <summary>How a field path is used; drives the filterable/sortable/groupable checks.</summary>
public enum FieldUsage : byte { Select, Filter, Sort, Group, Aggregate }

/// <summary>
/// A validated field path: a root member ("Name") or one reference hop ("Category.Name" where "Category" is the
/// reference member "CategoryId" without its trailing "Id").
/// </summary>
public sealed record ResolvedField(string Path, EntityDescriptor Entity, MemberDescriptor Root, EntityDescriptor? Target = null, MemberDescriptor? TargetMember = null)
{
    public bool IsReference => TargetMember is not null;
    /// <summary>The member whose value the path denotes.</summary>
    public MemberDescriptor Leaf => TargetMember ?? Root;
    public DataType DataType => Leaf.DataType;
    /// <summary>Reference paths are always nullable (LEFT JOIN; unreadable targets project NULL).</summary>
    public bool IsNullable => IsReference || Leaf.IsNullable;
}

/// <summary>
/// Resolves field paths against generated metadata and (optionally) the caller's permissions.
/// Unknown and unreadable fields raise the SAME message (<see cref="KeelQueryException.Inaccessible"/>), so the
/// response cannot be used as an oracle for the existence of fields the caller may not read.
/// </summary>
public sealed class FieldResolver(ModelRegistry registry)
{
    public ModelRegistry Registry { get; } = registry;

    /// <summary>"CategoryId" → "Category"; members not ending in "Id" keep their name.</summary>
    public static string ReferenceName(MemberDescriptor member) =>
        member.Name.Length > 2 && member.Name.EndsWith("Id", StringComparison.Ordinal) ? member.Name[..^2] : member.Name;

    /// <summary>
    /// Resolves <paramref name="path"/>. When <paramref name="permissions"/> is null the path is resolved in system mode
    /// (permission criteria): only existence is checked. Otherwise every member on the path must be readable.
    /// </summary>
    public ResolvedField Resolve(EntityDescriptor entity, string path, EntityPermissions? permissions, FieldUsage usage)
    {
        var field = Find(entity, path, permissions) ?? throw KeelQueryException.Inaccessible(path);
        var leaf = field.Leaf;
        switch (usage)
        {
            // Filterable is a client-facing option: server-defined permission criteria (system mode) may use any member.
            case FieldUsage.Filter when permissions is not null && (!leaf.Filterable || (field.IsReference && !field.Root.Filterable)):
                throw new KeelQueryException($"Field '{path}' is not filterable.");
            case FieldUsage.Sort when !leaf.Sortable || leaf.DataType is DataType.Json:
                throw new KeelQueryException($"Field '{path}' is not sortable.");
            case FieldUsage.Group when !leaf.Groupable || leaf.DataType is DataType.Json:
                throw new KeelQueryException($"Field '{path}' is not groupable.");
        }
        return field;
    }

    private ResolvedField? Find(EntityDescriptor entity, string path, EntityPermissions? permissions)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var dot = path.IndexOf('.');
        if (dot < 0)
        {
            var member = entity.FindMember(path);
            if (member is null || (permissions is not null && !permissions.CanReadMember(member.Index))) return null;
            return new ResolvedField(path, entity, member);
        }

        if (path.IndexOf('.', dot + 1) >= 0) return null; // one hop max
        var refName = path.AsSpan(0, dot);
        var leafName = path[(dot + 1)..];
        foreach (var root in entity.Members)
        {
            if (root.ReferenceEntityId is null || !refName.SequenceEqual(ReferenceName(root))) continue;
            var target = Registry.Find(root.ReferenceEntityId);
            var leaf = target?.FindMember(leafName);
            if (target is null || leaf is null) return null;
            if (permissions is not null)
            {
                if (!permissions.CanReadMember(root.Index)) return null;
                var targetPermissions = permissions.Owner.For(target);
                if (!targetPermissions.CanRead || !targetPermissions.CanReadMember(leaf.Index)) return null;
            }
            return new ResolvedField(path, entity, root, target, leaf);
        }
        return null;
    }

    /// <summary>
    /// Resolves a collection of <paramref name="entity"/> by name. With <paramref name="permissions"/> (user mode) the collection must be
    /// readable (<see cref="EffectivePermissions.CanReadCollection"/>: element entity and, one-to-many, its inverse reference); unknown
    /// and unreadable collections share the <see cref="KeelQueryException.Inaccessible"/> message.
    /// </summary>
    public (CollectionDescriptor Collection, EntityDescriptor Element) ResolveCollection(EntityDescriptor entity, string name, EntityPermissions? permissions)
    {
        if (entity.FindCollection(name) is { } c && Registry.Find(c.ElementEntityId) is { } element
            && (permissions is null || permissions.Owner.CanReadCollection(c)))
            return (c, element);
        throw KeelQueryException.Inaccessible(name);
    }

    /// <summary>Validates that <paramref name="op"/> can be applied to the field's data type.</summary>
    public static void CheckOperator(ResolvedField field, CompareOperator op)
    {
        var ok = field.DataType switch
        {
            DataType.String => true,
            DataType.Json => false,
            DataType.Boolean or DataType.Guid => op is CompareOperator.Eq or CompareOperator.Ne,
            _ => op is not (CompareOperator.Contains or CompareOperator.StartsWith or CompareOperator.EndsWith),
        };
        if (!ok) throw OperatorError(field, OperatorName(op));
    }

    /// <summary>Validates IN / BETWEEN (<paramref name="between"/>) for the field's data type.</summary>
    public static void CheckSetOperator(ResolvedField field, bool between)
    {
        var ok = field.DataType switch
        {
            DataType.Json => false,
            DataType.Boolean or DataType.Guid => !between,
            _ => true,
        };
        if (!ok) throw OperatorError(field, between ? "between" : "in");
    }

    /// <summary>Validates an aggregate function for the field's data type.</summary>
    public static void CheckAggregate(ResolvedField field, AggregateFunction fn)
    {
        var t = field.DataType;
        var ok = fn switch
        {
            AggregateFunction.Count => true,
            AggregateFunction.Sum or AggregateFunction.Avg => t is DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double,
            _ => field.Leaf.Sortable && t is not (DataType.Json or DataType.Boolean or DataType.Guid),
        };
        if (!ok) throw new KeelQueryException($"Aggregate '{AggregateName(fn)}' is not supported for field '{field.Path}'.");
    }

    private static KeelQueryException OperatorError(ResolvedField field, string op) =>
        new($"Operator '{op}' is not supported for field '{field.Path}'.");

    public static string OperatorName(CompareOperator op) => op switch
    {
        CompareOperator.Eq => "eq",
        CompareOperator.Ne => "ne",
        CompareOperator.Lt => "lt",
        CompareOperator.Le => "le",
        CompareOperator.Gt => "gt",
        CompareOperator.Ge => "ge",
        CompareOperator.Contains => "contains",
        CompareOperator.StartsWith => "startsWith",
        CompareOperator.EndsWith => "endsWith",
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    public static string AggregateName(AggregateFunction fn) => fn switch
    {
        AggregateFunction.Count => "count",
        AggregateFunction.Sum => "sum",
        AggregateFunction.Min => "min",
        AggregateFunction.Max => "max",
        AggregateFunction.Avg => "avg",
        _ => throw new ArgumentOutOfRangeException(nameof(fn)),
    };
}
