using Keel.Metadata;
using Keel.Query;
using Keel.Runtime;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Integration.Tests.Differential;

/// <summary>A caller of the differential tests: a user with one role (sample or test role).</summary>
public sealed record Caller(string Name, Guid User, string Role)
{
    public override string ToString() => Name;
}

/// <summary>
/// The in-memory side of the differential tests: <see cref="CriteriaEvaluator"/> over the administrator's full row set,
/// with the caller's permissions (read predicate in system mode, client filter in user mode) and reference values that honour
/// the target's read predicate — exactly what the SQL LEFT JOIN … ON (target read predicate) does. Sorting and grouping use
/// the PostgreSQL semantics Keel compiles to: NULLS LAST, ordinal strings (COLLATE "C"), key ASC as the final tiebreaker.
/// </summary>
public sealed class Oracle
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly EntityDescriptor C = Category.Descriptor;

    private readonly IReadOnlyList<object?[]> _products;
    private readonly IReadOnlyDictionary<Guid, object?[]> _categories;
    private readonly CriteriaEvaluator _evaluator;
    private readonly CriteriaEvaluator _system;
    private readonly FieldResolver _resolver = new(KeelStack.Registry);

    public Oracle(Caller caller, Guid tenant, IReadOnlyList<object?[]> products, IReadOnlyDictionary<Guid, object?[]> categories)
    {
        _products = products;
        _categories = categories;
        Context = new CriteriaContext(caller.User, tenant, DateTimeOffset.UtcNow);
        Permissions = KeelStack.Security.For([caller.Role]).For(P);
        var categoryRead = Permissions.Owner.For(C);
        _system = new CriteriaEvaluator(KeelStack.Registry, Context);
        References = (field, key) =>
            _categories.TryGetValue(key, out var row) && categoryRead.CanRead && _system.Matches(C, categoryRead.ReadPredicate, row)
                ? row[field.TargetMember!.Index]
                : null;
        _evaluator = new CriteriaEvaluator(KeelStack.Registry, Context, References);
        Readable = [.. products.Where(r => _evaluator.Matches(P, Permissions.ReadPredicate, r))];
    }

    public CriteriaContext Context { get; }

    /// <summary>Resolves <c>Category.*</c> reference paths the way the caller sees them (unreadable category ⇒ null).</summary>
    public ReferenceValueResolver References { get; }
    public EntityPermissions Permissions { get; }

    /// <summary>Rows the caller may read (read predicate only).</summary>
    public List<object?[]> Readable { get; }

    public static Guid Id(object?[] row) => (Guid)row[P.KeyIndex]!;

    /// <summary>Readable rows matching <paramref name="filter"/>, or the 400 message the server must produce.</summary>
    public (List<object?[]>? Rows, string? Error) Filter(CriteriaNode? filter)
    {
        if (filter is null) return (Readable, null);
        try
        {
            // Every row is evaluated (validation must not depend on which rows are readable), then the read predicate applies.
            var matches = _products.Where(r => _evaluator.Matches(P, filter, r, Permissions)).Select(Id).ToHashSet();
            return ([.. Readable.Where(r => matches.Contains(Id(r)))], null);
        }
        catch (KeelQueryException ex)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>The value of a (validated) field path for a row; reference paths honour the target's read predicate.</summary>
    public object? Value(object?[] row, string path, FieldUsage usage)
    {
        var field = _resolver.Resolve(P, path, Permissions, usage);
        var root = row[field.Root.Index];
        if (!field.IsReference) return root;
        if (root is not Guid key || !_categories.TryGetValue(key, out var target)) return null;
        var read = Permissions.Owner.For(C);
        return read.CanRead && _system.Matches(C, read.ReadPredicate, target) ? target[field.TargetMember!.Index] : null;
    }

    /// <summary>Validates sort fields like the compiler does; null when valid, else the 400 message.</summary>
    public string? CheckSort(IReadOnlyList<SortSpec> sort)
    {
        try
        {
            foreach (var s in sort) _resolver.Resolve(P, s.Field, Permissions, FieldUsage.Sort);
            return null;
        }
        catch (KeelQueryException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Rows in the order of <c>ORDER BY keys (NULLS LAST), Id ASC</c>.</summary>
    public List<object?[]> Order(List<object?[]> rows, IReadOnlyList<SortSpec> sort)
    {
        var keys = new List<SortSpec>();
        foreach (var s in sort)
            if (!keys.Exists(k => k.Field == s.Field)) keys.Add(s);
        if (!keys.Exists(k => k.Field == "Id")) keys.Add(new SortSpec("Id"));
        var sorted = rows.ToList();
        sorted.Sort((a, b) =>
        {
            foreach (var k in keys)
            {
                var c = CompareNullsLast(Value(a, k.Field, FieldUsage.Sort), Value(b, k.Field, FieldUsage.Sort), k.Descending);
                if (c != 0) return c;
            }
            return 0;
        });
        return sorted;
    }

    /// <summary>NULLs after every value in both directions (Keel emits NULLS LAST for nullable sort keys).</summary>
    public static int CompareNullsLast(object? a, object? b, bool descending)
    {
        if (a is null || b is null) return a is null ? (b is null ? 0 : 1) : -1;
        var c = CompareValues(a, b);
        return descending ? -c : c;
    }

    public static int CompareValues(object a, object b) => (a, b) switch
    {
        (string x, string y) => Keel.Runtime.Text.KeelText.Compare(x, y),                  // COLLATE "C" = code point order
        (Guid x, Guid y) => string.CompareOrdinal(x.ToString("N"), y.ToString("N")),         // uuid: byte order
        (decimal x, decimal y) => x.CompareTo(y),
        (int x, int y) => x.CompareTo(y),
        (DateOnly x, DateOnly y) => x.CompareTo(y),
        (DateTimeOffset x, DateTimeOffset y) => x.UtcTicks.CompareTo(y.UtcTicks),
        _ => throw new InvalidOperationException($"Cannot compare {a.GetType()} with {b.GetType()}."),
    };
}
