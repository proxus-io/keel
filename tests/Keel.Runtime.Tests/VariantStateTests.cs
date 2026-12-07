using Keel.Runtime.Query;
using Keel.Runtime.Views;

namespace Keel.Runtime.Tests;

/// <summary>Saved list view variant state: strict, permission-checked, no existence oracle.</summary>
public sealed class VariantStateTests
{
    private static readonly FieldResolver Resolver = new(Registry);

    private static string Error(string json, params string[] roles)
    {
        var ex = Assert.ThrowsAny<KeelQueryException>(() =>
            VariantStateJson.Validate(json, Resolver, Product.Descriptor, As(Product.Descriptor, roles), Context));
        return ex.Message;
    }

    [Fact]
    public void ValidState_Passes()
    {
        VariantStateJson.Validate("""
            {"v":1,"filter":{"field":"Status","op":"eq","value":"Active"},"search":"x","sort":[{"field":"Category.Name","desc":true}],
             "groupBy":"Status","columns":[{"id":"Whatever","visible":false,"width":120,"pin":"left"},{"id":"Price","pin":"right"}],"columnFilters":{"Name":{"kind":"text","value":"a"}},
             "advancedFilter":{"v":1,"nodes":[{"parent":-1,"group":"or","not":true},{"parent":0,"field":"Name","op":"in","values":[1,2]}]},
             "totals":[{"field":"Price","fn":"sum"},{"field":"Name","fn":"count"},{"field":"Category.Name","fn":"max"}]}
            """, Resolver, Product.Descriptor, As(Product.Descriptor, SampleRoles.Sales), Context);
    }

    [Theory]
    [InlineData("""{"v":1,"sort":[{"field":"{F}"}]}""")]
    [InlineData("""{"v":1,"groupBy":"{F}"}""")]
    [InlineData("""{"v":1,"filter":{"field":"{F}","op":"gt","value":1}}""")]
    [InlineData("""{"v":1,"totals":[{"field":"{F}","fn":"sum"}]}""")]
    [InlineData("""{"v":1,"totals":[{"field":"{F}","fn":"count"}]}""")]
    public void UnreadableField_FailsExactlyLikeUnknownField(string template)
    {
        var cost = Error(template.Replace("{F}", "Cost", StringComparison.Ordinal), SampleRoles.Sales);
        var nope = Error(template.Replace("{F}", "Nope", StringComparison.Ordinal), SampleRoles.Sales);
        Assert.Equal(cost.Replace("Cost", "X", StringComparison.Ordinal), nope.Replace("Nope", "X", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"sort":[]}""", "Missing 'v'")]
    [InlineData("""{"v":2}""", "Unsupported")]
    [InlineData("""{"v":1,"owner":"x"}""", "Unknown property")]
    [InlineData("""{"v":1,"v":1}""", "Duplicate property")]
    [InlineData("""{"v":1,"columns":[{"visible":true}]}""", "Missing 'id'")]
    [InlineData("""{"v":1,"columns":[{"id":"a","width":5}]}""", "width")]
    [InlineData("""{"v":1,"sort":[{"field":"Name","asc":true}]}""", "Unknown property")]
    [InlineData("""{"v":1,"columns":[{"id":"a","pin":"middle"}]}""", "'left' or 'right'")]
    [InlineData("""{"v":1,"columns":[{"id":"a","pin":true}]}""", "")]
    [InlineData("""{"v":1,"totals":[{"field":"Price","fn":"median"}]}""", "Expected count")]
    [InlineData("""{"v":1,"totals":[{"field":"Price"}]}""", "Missing 'field' or 'fn'")]
    [InlineData("""{"v":1,"totals":[{"field":"Name","fn":"sum"}]}""", "not supported")]
    [InlineData("""{"v":1,"totals":[{"field":"Price","fn":"sum","x":1}]}""", "Unknown property")]
    [InlineData("""{"v":1,"totals":{}}""", "")]
    [InlineData("""{"v":1,"columnFilters":{"a":{"b":{"c":{"d":{"e":{"f":{"g":{"h":{"i":{}}}}}}}}}}}""", "nesting")]
    [InlineData("""{"v":1,"advancedFilter":[]}""", "an object")]
    [InlineData("""{"v":1,"advancedFilter":{"a":{"b":{"c":{"d":{"e":{"f":{"g":{"h":{"i":{}}}}}}}}}}}""", "nesting")]
    public void State_IsStrict(string json, string message) =>
        Assert.Contains(message, Error(json, SampleRoles.Manager), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Totals_AreLimited()
    {
        var totals = string.Join(",", Enumerable.Repeat("""{"field":"Price","fn":"sum"}""", VariantStateJson.MaxTotals + 1));
        Assert.Contains("More than", Error("{\"v\":1,\"totals\":[" + totals + "]}", SampleRoles.Manager), StringComparison.Ordinal);
    }

    [Fact]
    public void RequestBody_AndNames()
    {
        var (name, isDefault, state) = VariantStateJson.ParseRequest("""{"name":"Mine","isDefault":true,"state":{"v":1,"search":"}"}}"""u8);
        Assert.Equal(("Mine", true, """{"v":1,"search":"}"}"""), (name, isDefault, System.Text.Encoding.UTF8.GetString(state!)));
        Assert.Throws<CriteriaFormatException>(() => VariantStateJson.ParseRequest("""{"name":"a","ownerId":"x"}"""u8));
        Assert.Null(VariantStateJson.NameError("Mine"));
        Assert.NotNull(VariantStateJson.NameError(" padded"));
        Assert.NotNull(VariantStateJson.NameError(new string('x', 101)));
        Assert.NotNull(VariantStateJson.NameError(""));
    }
}
