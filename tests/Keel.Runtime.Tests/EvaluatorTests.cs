using Keel.Runtime.Evaluation;

namespace Keel.Runtime.Tests;

/// <summary>In-memory evaluation with SQL three-valued logic.</summary>
public sealed class EvaluatorTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly CriteriaEvaluator Eval = new(Registry, Context);
    private static readonly Guid Cat = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static object?[] Row(params (string Member, object? Value)[] values)
    {
        var row = new object?[P.Members.Count];
        foreach (var (m, v) in values) row[P.FindMember(m)!.Index] = v;
        return row;
    }

    private static readonly object?[] Drill = Row(("Id", SqlAssert.Key), ("Name", "Power Drill 50%"), ("Sku", "D_1"), ("Price", 12.50m),
        ("Cost", 7m), ("Stock", 3), ("Status", 1), ("CategoryId", null), ("OwnerId", UserId), ("ReleasedOn", new DateOnly(2026, 12, 4)),
        ("UpdatedAt", Now.AddHours(-1)));

    // Atoms: TRUE, FALSE, UNKNOWN (comparison with a NULL member).
    private static readonly CriteriaNode Tr = Crit.Eq("Stock", Operand.Of(3));
    private static readonly CriteriaNode Fa = Crit.Eq("Stock", Operand.Of(4));
    private static readonly CriteriaNode Un = Crit.Eq("CategoryId", Operand.Of(Cat));

    private static CriteriaNode Atom(bool? v) => v switch { true => Tr, false => Fa, null => Un };

    public static TheoryData<bool?, bool?> Pairs()
    {
        var data = new TheoryData<bool?, bool?>();
        bool?[] values = [true, false, null];
        foreach (var a in values) foreach (var b in values) data.Add(a, b);
        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void And_Or_TruthTables(bool? a, bool? b)
    {
        bool? and = a == false || b == false ? false : a is null || b is null ? null : true;
        bool? or = a == true || b == true ? true : a is null || b is null ? null : false;
        Assert.Equal(and, Eval.Evaluate(P, Crit.And(Atom(a), Atom(b)), Drill));
        Assert.Equal(or, Eval.Evaluate(P, Crit.Or(Atom(a), Atom(b)), Drill));
        Assert.Equal(and == true, Eval.Matches(P, Crit.And(Atom(a), Atom(b)), Drill));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, null)]
    public void Not_TruthTable(bool? a, bool? expected)
    {
        Assert.Equal(expected, Eval.Evaluate(P, Crit.Not(Atom(a)), Drill));
        Assert.Equal(a, Eval.Evaluate(P, Crit.Not(Crit.Not(Atom(a))), Drill));
        Assert.False(Eval.Matches(P, Crit.Not(Un), Drill)); // NOT UNKNOWN is not TRUE
    }

    [Fact]
    public void Nulls_Comparisons_AreUnknown_NullChecksAreDefinite()
    {
        Assert.Null(Eval.Evaluate(P, Crit.Ne("CategoryId", Operand.Of(Cat)), Drill));
        Assert.Null(Eval.Evaluate(P, Crit.In("CategoryId", Operand.Of(Cat)), Drill));
        Assert.Null(Eval.Evaluate(P, Crit.Between("ReleasedOn", Operand.Of("2026-01-01"), Operand.Of("2027-01-01")), Row()));
        Assert.Null(Eval.Evaluate(P, Crit.Contains("Name", "x"), Row()));
        Assert.True(Eval.Evaluate(P, Crit.IsNull("CategoryId"), Drill));
        Assert.False(Eval.Evaluate(P, Crit.IsNotNull("CategoryId"), Drill));
        Assert.True(Eval.Evaluate(P, Crit.IsNotNull("Name"), Drill));
        Assert.True(Eval.Evaluate(P, Crit.And(), Drill));
        Assert.False(Eval.Evaluate(P, Crit.Or(), Drill));
    }

    [Theory]
    [InlineData("eq", "12.5", true)]
    [InlineData("eq", "12.50000", true)]
    [InlineData("eq", "1.25e1", true)]
    [InlineData("ne", "12.5", false)]
    [InlineData("lt", "12.5", false)]
    [InlineData("le", "12.5", true)]
    [InlineData("gt", "12.49", true)]
    [InlineData("ge", "12.51", false)]
    public void Comparisons_Decimal(string op, string value, bool expected)
    {
        var json = $$"""{"field":"Price","op":"{{op}}","value":{{value}}}""";
        Assert.Equal(expected, Eval.Evaluate(P, Keel.Runtime.Json.CriteriaJson.Parse(json), Drill));
    }

    [Fact]
    public void Strings_PatternsAreCaseInsensitive_AndLiteral()
    {
        Assert.True(Eval.Evaluate(P, Crit.Contains("Name", "DRILL"), Drill));
        Assert.True(Eval.Evaluate(P, Crit.Contains("Name", "50%"), Drill));
        Assert.False(Eval.Evaluate(P, Crit.Contains("Name", "5_%"), Drill));    // '_' and '%' are literal, like the escaped SQL pattern
        Assert.True(Eval.Evaluate(P, Crit.StartsWith("Name", "power"), Drill));
        Assert.True(Eval.Evaluate(P, new CompareNode("Name", CompareOperator.EndsWith, Operand.Of("DRILL 50%")), Drill));
        Assert.True(Eval.Evaluate(P, Crit.Eq("Sku", Operand.Of("D_1")), Drill));
        Assert.False(Eval.Evaluate(P, Crit.Eq("Sku", Operand.Of("d_1")), Drill));    // equality is case-sensitive
        Assert.True(Eval.Evaluate(P, Crit.Lt("Sku", Operand.Of("D_2")), Drill));     // ordinal order
    }

    [Fact]
    public void Enums_Dates_Variables_InBetween()
    {
        Assert.True(Eval.Evaluate(P, Crit.Eq("Status", Operand.Of("Active")), Drill));
        Assert.True(Eval.Evaluate(P, Crit.Eq("Status", Operand.Of(1)), Drill));
        Assert.True(Eval.Evaluate(P, Crit.In("Status", Operand.Of("Draft"), Operand.Of(1)), Drill));
        Assert.False(Eval.Evaluate(P, Crit.In("Status", Operand.Of("Draft"), Operand.Of("Discontinued")), Drill));
        Assert.True(Eval.Evaluate(P, Crit.Eq("ReleasedOn", Operand.Var(CriteriaVariables.Today)), Drill));
        Assert.True(Eval.Evaluate(P, Crit.Lt("UpdatedAt", Operand.Var(CriteriaVariables.Now)), Drill));
        Assert.True(Eval.Evaluate(P, Crit.Ge("UpdatedAt", Operand.Var(CriteriaVariables.Today)), Drill));
        Assert.True(Eval.Evaluate(P, Crit.Eq("UpdatedAt", Operand.Of("2026-12-04T12:30:00+03:00")), Drill)); // instant equality across offsets
        Assert.True(Eval.Evaluate(P, Crit.IsCurrentUser("OwnerId"), Drill));
        Assert.True(Eval.Evaluate(P, Crit.Between("Stock", Operand.Of(3), Operand.Of(3)), Drill));
        Assert.False(Eval.Evaluate(P, Crit.Between("Stock", Operand.Of(4), Operand.Of(2)), Drill));
    }

    [Fact]
    public void PermissionPredicates_Evaluate()
    {
        var sales = As(P, SampleRoles.Sales);
        Assert.True(Eval.Matches(P, sales.WritePredicate, Drill));
        var someoneElse = (object?[])Drill.Clone();
        someoneElse[P.FindMember("OwnerId")!.Index] = Guid.NewGuid();
        Assert.False(Eval.Matches(P, sales.WritePredicate, someoneElse));
        Assert.True(Eval.Matches(P, sales.ReadPredicate, someoneElse));
    }

    [Fact]
    public void ReferencePaths_UseResolver_OrAreRejected()
    {
        var sm = StockMovement.Descriptor;
        var row = new object?[sm.Members.Count];
        row[sm.FindMember("ProductId")!.Index] = SqlAssert.Key;
        var filter = Crit.StartsWith("Product.Name", "Power");
        Assert.Throws<KeelQueryException>(() => Eval.Evaluate(sm, filter, row));

        var withRefs = new CriteriaEvaluator(Registry, Context, (field, key) =>
            key == SqlAssert.Key && field.TargetMember!.Name == "Name" ? "Power Drill" : null);
        Assert.True(withRefs.Evaluate(sm, filter, row));
        row[sm.FindMember("ProductId")!.Index] = Guid.NewGuid();     // missing/unreadable target ⇒ NULL ⇒ UNKNOWN
        Assert.Null(withRefs.Evaluate(sm, filter, row));
    }

    [Fact]
    public void InvalidCriteria_IsRejected_EvenWhenShortCircuitWouldHide_It()
    {
        Assert.Throws<KeelQueryException>(() => Eval.Evaluate(P, Crit.And(Fa, Crit.Eq("Nope", Operand.Of(1))), Drill));
        Assert.Throws<KeelQueryException>(() => Eval.Evaluate(P, Crit.Or(Tr, Crit.Contains("Price", "1")), Drill));
        Assert.Throws<ArgumentException>(() => Eval.Evaluate(P, Tr, new object?[3]));
    }

    [Fact]
    public void ContextNow_HasPostgresPrecision_WhateverTheClockResolution()
    {
        // Linux clocks tick in 100 ns, PostgreSQL stores µs: a stamp from Now must round-trip unchanged (offset kept).
        var raw = new DateTimeOffset(2026, 12, 7, 12, 30, 15, TimeSpan.FromHours(3)).AddTicks(5_709_954);
        var ctx = new CriteriaContext(Guid.Empty, Guid.Empty, raw);
        Assert.Equal(raw.AddTicks(-4), ctx.Now);
        Assert.Equal(TimeSpan.FromHours(3), ctx.Now.Offset);
        Assert.Equal(raw.AddTicks(-4).ToUniversalTime(), ctx.NowUtc);
        Assert.Equal(TimeSpan.Zero, ctx.NowUtc.Offset);
        Assert.Equal(raw.AddTicks(-4), (ctx with { Now = raw }).Now);
        Assert.Equal(ctx, new CriteriaContext(Guid.Empty, Guid.Empty, raw.AddTicks(-1)));
    }
}
