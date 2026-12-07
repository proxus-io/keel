using System.Globalization;
using Keel.Metadata;
using Keel.Query;

namespace Keel.Integration.Tests.Differential;

/// <summary>
/// Seeded random criteria trees over <see cref="Product"/>: every operator (comparisons, patterns, in, between, null checks,
/// and/or/not/const), every data type of the entity incl. enums by name and number, dates, date-times, decimals, GUIDs, the
/// reference path <c>Category.*</c> and variables. Operands are sampled from the actual rows (so equality hits), mutated
/// (case, substrings, ±1, ±1 tick) or taken from edge pools (LIKE metacharacters, extremes). With <c>invalid</c> enabled a small
/// share of leaves are deliberately wrong (type mismatch, NULL literal, unsupported operator, unknown or hidden field).
/// </summary>
public sealed class CriteriaGenerator(int seed, IReadOnlyList<object?[]> products, IReadOnlyDictionary<Guid, object?[]> categories, bool invalid = true)
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly EntityDescriptor C = Category.Descriptor;
    private readonly Random _rng = new(seed);

    private static readonly string[] Fields =
    [
        "Name", "Name", "Sku", "Price", "Price", "Cost", "Stock", "Stock", "Status", "Status", "CategoryId", "OwnerId", "Id",
        "ReleasedOn", "ReleasedOn", "UpdatedAt", "Category.Name", "Category.Name", "Category.Code",
    ];

    public static readonly string[] Specials =
    [
        "%", "_", "\\", "", "a_b", "a%b", "50%", "%b", "_b", "x", "X", "DRILL", "'", "\\%", "Alpha",
        "i", "I", "İ", "ı", "is", "İS", "IŞ", "ış", "şiş", "ŞİŞ", "ğ", "Ğ", "ü", "Ö", "ç", "Ç", "ß", "ẞ", "ss", "SS", "é", "É", "e\u0301",
        "ä", "Ä", "œ", "Œ", "σ", "Σ", "ς", "Д", "ａ", "Ａ", "😀", "𐐨", "𐐀", "\uE000", "\uFFFF",
    ];

    public static readonly string[] SortFields =
        ["Name", "Sku", "Price", "Cost", "Stock", "Status", "CategoryId", "OwnerId", "ReleasedOn", "UpdatedAt", "Category.Name", "Category.Code", "Id"];

    public static readonly string[] GroupFields = ["Status", "CategoryId", "OwnerId", "Category.Name", "ReleasedOn", "Stock", "Name"];

    public CriteriaNode Tree() => Node(0);

    public IReadOnlyList<SortSpec> Sort()
    {
        var count = _rng.Next(1, 3);
        return [.. Enumerable.Range(0, count).Select(_ => new SortSpec(Pick(SortFields), _rng.Next(2) == 0))];
    }

    public string Group() => Pick(GroupFields);

    private T Pick<T>(IReadOnlyList<T> values) => values[_rng.Next(values.Count)];

    private bool Chance(int percent) => _rng.Next(100) < percent;

    private CriteriaNode Node(int depth)
    {
        var r = _rng.Next(100);
        if (depth < 4 && r < 28)
        {
            var n = Chance(4) ? 0 : _rng.Next(1, 5);
            var children = Enumerable.Range(0, n).Select(_ => Node(depth + 1)).ToArray();
            return new GroupNode(_rng.Next(2) == 0 ? GroupOperator.And : GroupOperator.Or, children);
        }
        if (depth < 4 && r < 38) return new NotNode(Node(depth + 1));
        if (r < 40) return Chance(50) ? ConstantNode.True : ConstantNode.False;
        return invalid && Chance(7) ? Invalid() : Leaf(Pick(Fields));
    }

    private CriteriaNode Leaf(string field)
    {
        var type = TypeOf(field);
        var r = _rng.Next(100);
        if (r < 8) return new NullCheckNode(field, Chance(50));
        if (r < 18 && type != DataType.Boolean)
            return new InNode(field, [.. Enumerable.Range(0, _rng.Next(1, 5)).Select(_ => Value(field, type))]);
        if (r < 26 && type is not (DataType.Guid or DataType.Boolean))
            return new BetweenNode(field, Value(field, type), Value(field, type));
        if (type == DataType.String && r < 50)
        {
            var op = Pick(new[] { CompareOperator.Contains, CompareOperator.StartsWith, CompareOperator.EndsWith });
            return new CompareNode(field, op, Operand.Of(Fragment(field)));
        }
        var ops = type is DataType.Guid or DataType.Boolean
            ? new[] { CompareOperator.Eq, CompareOperator.Ne }
            : [CompareOperator.Eq, CompareOperator.Eq, CompareOperator.Ne, CompareOperator.Lt, CompareOperator.Le, CompareOperator.Gt, CompareOperator.Ge];
        return new CompareNode(field, Pick(ops), Value(field, type));
    }

    private CriteriaNode Invalid() => _rng.Next(13) switch
    {
        0 => new CompareNode("Price", CompareOperator.Contains, Operand.Of("1")),
        1 => new CompareNode("OwnerId", CompareOperator.Lt, Operand.Of(Guid.CreateVersion7())),
        2 => new BetweenNode("CategoryId", Operand.Of(Guid.Empty), Operand.Of(Guid.Empty)),
        3 => new CompareNode(Pick(Fields), CompareOperator.Eq, Operand.Null),
        4 => new CompareNode("Stock", CompareOperator.Eq, Operand.Of("abc")),
        5 => new CompareNode("Id", CompareOperator.Eq, Operand.Of("not-a-guid")),
        6 => new CompareNode("ReleasedOn", CompareOperator.Ge, Operand.Of("2026-13-01")),
        7 => new InNode("Status", [Operand.Of("Active"), Operand.Of("Nope")]),
        8 => new CompareNode("Status", CompareOperator.Eq, Operand.Of(7L)),
        9 => new NullCheckNode("Attributes", true),
        10 => new CompareNode("Bogus", CompareOperator.Eq, Operand.Of("x")),
        11 => new CompareNode("Category.Name.Extra", CompareOperator.Eq, Operand.Of("x")),
        _ => new CompareNode("Stock", CompareOperator.Gt, Operand.Of(3_000_000_000L)),
    };

    private static DataType TypeOf(string field) => field.StartsWith("Category.", StringComparison.Ordinal)
        ? C.FindMember(field[9..])!.DataType
        : P.FindMember(field)!.DataType;

    /// <summary>A value of <paramref name="field"/> from a random row (reference paths follow CategoryId); may be null.</summary>
    private object? Sample(string field)
    {
        var row = Pick(products);
        if (!field.StartsWith("Category.", StringComparison.Ordinal)) return row[P.FindMember(field)!.Index];
        if (row[P.FindMember("CategoryId")!.Index] is not Guid id || !categories.TryGetValue(id, out var category))
            category = Pick(categories.Values.ToList());
        return category[C.FindMember(field[9..])!.Index];
    }

    private object? SampleNonNull(string field)
    {
        for (var i = 0; i < 8; i++)
            if (Sample(field) is { } v) return v;
        return null;
    }

    private string Fragment(string field)
    {
        if (Chance(30) || SampleNonNull(field) is not string s) return Pick(Specials);
        var start = _rng.Next(s.Length + 1);
        var end = start + _rng.Next(s.Length - start + 1);
        if (start > 0 && start < s.Length && char.IsLowSurrogate(s[start])) start--; // never split a surrogate pair
        if (end > 0 && end < s.Length && char.IsLowSurrogate(s[end])) end++;
        var text = s[start..end];
        return _rng.Next(3) switch { 0 => text.ToUpperInvariant(), 1 => text.ToLowerInvariant(), _ => text };
    }

    private Operand Value(string field, DataType type)
    {
        if (Chance(6) && Variable(field, type) is { } variable) return variable;
        var sample = SampleNonNull(field);
        return type switch
        {
            DataType.String => Operand.Of(_rng.Next(5) switch
            {
                0 or 1 when sample is string s => s,
                2 when sample is string s => Chance(50) ? s.ToUpperInvariant() : s.ToLowerInvariant(),
                3 => Fragment(field),
                _ => Pick(Specials),
            }),
            DataType.Decimal => Operand.Of(_rng.Next(5) switch
            {
                0 or 1 when sample is decimal d => d,
                2 when sample is decimal d => d + (Chance(50) ? 0.0001m : -0.0001m),
                3 => Pick(DifferentialData.Prices),
                _ => Pick(DifferentialData.Costs),
            }),
            DataType.Int32 => Operand.Of((long)(_rng.Next(4) switch
            {
                0 or 1 when sample is int i => i,
                2 when sample is int i => i == int.MaxValue ? i : i + 1,
                _ => Pick(DifferentialData.Stocks),
            })),
            DataType.Enum => Chance(50)
                ? Operand.Of((long)(sample is int e ? e : _rng.Next(3)))
                : Operand.Of(((ProductStatus)(sample is int n && !Chance(30) ? n : _rng.Next(3))).ToString()),
            DataType.Guid => Operand.Of(_rng.Next(5) switch
            {
                0 or 1 or 2 when sample is Guid g => g,
                3 => DemoTenants.Alice,
                _ => Guid.CreateVersion7(),
            }),
            DataType.Date => Operand.Of(ShiftDate(sample is DateOnly d ? d : new DateOnly(2000, 2, 29), Chance(50) ? 0 : _rng.Next(-2, 3))
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            DataType.DateTime => Operand.Of(sample is DateTimeOffset t
                ? t.AddTicks(_rng.Next(7) switch { 0 => 1, 1 => -1, 2 => 10, 3 => -10_000, 4 => 10_000_000, _ => 0 })
                : DateTimeOffset.UtcNow),
            _ => throw new InvalidOperationException($"No generator for {type}."),
        };
    }

    private static DateOnly ShiftDate(DateOnly d, int days) =>
        d.DayNumber + days < DateOnly.MinValue.DayNumber || d.DayNumber + days > DateOnly.MaxValue.DayNumber ? d : d.AddDays(days);

    private Operand? Variable(string field, DataType type) => type switch
    {
        DataType.Guid => Operand.Var(Chance(80) ? CriteriaVariables.CurrentUserId : CriteriaVariables.CurrentTenantId),
        DataType.Date or DataType.DateTime => Operand.Var(Chance(50) ? CriteriaVariables.Today : CriteriaVariables.Now),
        _ => null,
    };
}
