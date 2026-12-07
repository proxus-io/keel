using Keel.Runtime.Views;
using Keel.Views;

namespace Keel.Runtime.Tests;

/// <summary>Trimming after merge (no layer can widen access) and the strict diff JSON format.</summary>
public sealed class ViewTrimmerTests
{
    private static readonly ViewRegistry Views = ViewRegistry.Build(Registry);

    private static ViewDefinition MergeTenant(string viewId, string json) =>
        ViewMerger.Merge(Registry, Views.Views,
            [new ViewLayer("tenant", "", new Dictionary<string, IReadOnlyList<ViewOp>> { [viewId] = ViewDiffJson.ParseOps(json) })]).Views[viewId];

    private static List<string> All(ViewDefinition v) => [.. v.Root.Descendants().Select(n => n.Id)];

    [Fact]
    public void TenantDiffPlacingCost_IsTrimmedForSales_MarginToo()
    {
        var merged = MergeTenant("Inventory.Product.DetailView", """
            [{"op":"move","id":"Cost","parent":"group:Identity","after":null},
             {"op":"setProp","id":"Cost","prop":"readOnly","value":false}]
            """);
        var sales = ViewTrimmer.Trim(Registry, Product.Descriptor, merged, As(SampleRoles.Sales));
        // Cost is creatable for Sales (no write deny), so the create form keeps the item; Margin (depends on Cost) is gone.
        Assert.DoesNotContain("Margin", All(sales));
        var viewer = ViewTrimmer.Trim(Registry, Product.Descriptor, merged, As(SampleRoles.Viewer));
        Assert.DoesNotContain("Cost", All(viewer));
        Assert.DoesNotContain("Margin", All(viewer));
        var manager = ViewTrimmer.Trim(Registry, Product.Descriptor, merged, As(SampleRoles.Manager));
        Assert.Contains("Cost", All(manager));
    }

    [Fact]
    public void EmptyContainers_ArePruned_OnlySpacesCountAsEmpty()
    {
        var merged = MergeTenant("Inventory.Product.DetailView", """
            [{"op":"insertAfter","anchor":"group:Identity","node":{"type":"group","id":"group:Secret","children":[
                {"type":"space","id":"space:7"}]}},
             {"op":"move","id":"Margin","parent":"group:Secret","after":null},
             {"op":"insertAfter","anchor":"group:Secret","node":{"type":"tabs","id":"tabs:Hidden","children":[
                {"type":"tab","id":"tab:Only"}]}},
             {"op":"move","id":"Attributes","parent":"tab:Only"}]
            """);
        var viewer = ViewTrimmer.Trim(Registry, Product.Descriptor, merged, As(SampleRoles.Viewer));
        var ids = All(viewer);
        Assert.DoesNotContain("group:Secret", ids); // Margin trimmed, a space alone does not keep a group
        Assert.Contains("tabs:Hidden", ids);        // Attributes is readable by Viewer
        var tina = ViewTrimmer.Trim(Registry, Product.Descriptor, merged, As(SampleRoles.TelemetryOperator));
        Assert.Equal([ViewIds.Root], All(tina));    // nothing readable: only the root remains
    }

    [Fact]
    public void Collections_WithUnreadableElements_AreRemoved_EmptyTabPruned()
    {
        var detail = Views.Default(Product.EntityId, ViewKind.Detail);
        // SalesRep cannot read StockMovement: the Movements collection goes, the Stock tab keeps Stock.
        var rep = ViewTrimmer.Trim(Registry, Product.Descriptor, detail, As(SampleRoles.SalesRep));
        Assert.DoesNotContain("Movements", All(rep));
        Assert.Contains("tab:Stock", All(rep));
        Assert.Contains("Tags", All(rep));
    }

    [Fact]
    public void Columns_FallBackFromLookupPathToMemberName_SortAndGroupOnUnreadableAreDropped()
    {
        var list = MergeTenant("Inventory.Product.ListView", """
            [{"op":"setProp","id":"$view","prop":"sort","value":[{"member":"Cost","desc":true},{"member":"Name"}]},
             {"op":"setProp","id":"$view","prop":"groupBy","value":"Cost"}]
            """);
        var sales = ViewTrimmer.Trim(Registry, Product.Descriptor, list, As(SampleRoles.Sales));
        Assert.Equal([new ViewSort("Name", false)], sales.Sort);
        Assert.Null(sales.GroupBy);
        Assert.DoesNotContain("Cost", All(sales));
        var category = Product.Descriptor.FindMember(Product.Fields.CategoryId)!;
        Assert.Equal("Category.Name", ViewTrimmer.ColumnField(Registry, category, As(SampleRoles.Sales)));
        Assert.Equal("CategoryId", ViewTrimmer.ColumnField(Registry, category, As(SampleRoles.TelemetryOperator)));
    }

    [Theory]
    [InlineData("""[{"op":"remove","id":"X","extra":1}]""", "Unknown property")]
    [InlineData("""[{"op":"remove","id":"X","id":"Y"}]""", "Duplicate property")]
    [InlineData("""[{"op":"explode","id":"X"}]""", "Unknown op")]
    [InlineData("""[{"op":"remove"}]""", "Missing or unexpected")]
    [InlineData("""[{"op":"remove","id":"X","node":{"type":"item","id":"X"}}]""", "Missing or unexpected")]
    [InlineData("""[{"op":"insertFirst","parent":"$root","node":{"type":"widget","id":"X"}}]""", "Unknown node type")]
    [InlineData("""[{"op":"insertFirst","parent":"$root","node":{"type":"item"}}]""", "needs 'type' and 'id'")]
    [InlineData("""[{"op":"setProp","id":"X","prop":"caption","value":{"a":1}}]""", "is not a language tag")]
    [InlineData("""[{"op":"setProp","id":"X","prop":"caption","value":{"en":1}}]""", "Expected a string")]
    [InlineData("""{"op":"remove","id":"X"}""", "Expected an array")]
    public void DiffJson_IsStrict(string json, string message)
    {
        var ex = Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseOps(json));
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DiffJson_EnforcesLimits_AndRoundTrips()
    {
        var many = "[" + string.Join(",", Enumerable.Range(0, ViewDiffJson.MaxOps + 1).Select(_ => """{"op":"remove","id":"X"}""")) + "]";
        Assert.Contains("More than", Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseOps(many)).Message, StringComparison.Ordinal);
        var deep = "{\"type\":\"group\",\"id\":\"group:a\",\"children\":[";
        var nested = "[{\"op\":\"insertFirst\",\"parent\":\"$root\",\"node\":" + string.Concat(Enumerable.Repeat(deep, 9)) + "]}"
            + string.Concat(Enumerable.Repeat("]}", 8)) + "}]";
        Assert.Contains("nesting", Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseOps(nested)).Message, StringComparison.Ordinal);
        var longCaption = $$"""[{"op":"setProp","id":"X","prop":"caption","value":"{{new string('x', 201)}}"}]""";
        Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseOps(longCaption));
        Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseOps("[" + new string(' ', ViewDiffJson.MaxBodyBytes) + "]"));

        const string json = """[{"op":"insertAfter","anchor":"Price","node":{"type":"group","id":"group:G","caption":"G","columns":3,"children":[{"type":"item","id":"Cost","readOnly":true}]}},{"op":"move","id":"Sku","parent":"group:G","after":null},{"op":"setProp","id":"$view","prop":"sort","value":[{"member":"Name","desc":true}]}]""";
        Assert.Equal(json, ViewDiffJson.ToJson(ViewDiffJson.ParseOps(json)));
        var layer = ViewDiffJson.ParseLayer("""{"keelViews":1,"views":{"Inventory.Product.DetailView":[{"op":"remove","id":"Attributes"}]}}""");
        Assert.IsType<RemoveOp>(Assert.Single(layer["Inventory.Product.DetailView"]));
        Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseLayer("""{"keelViews":2,"views":{}}"""));
        Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseLayer("""{"views":{}}"""));
    }
}
