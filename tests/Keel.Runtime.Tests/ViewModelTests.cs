using Keel.Runtime.Views;
using Keel.Views;

namespace Keel.Runtime.Tests;

/// <summary>Default views, fluent EntityViews and the view registry.</summary>
public sealed class ViewModelTests
{
    private static readonly ViewRegistry Views = ViewRegistry.Build(Registry);

    private static List<string> Ids(LayoutNode node) => [.. node.Children.Select(c => c.Id)];

    [Fact]
    public void DefaultDetail_OrdersMembers_WideSpans_CalculatedAfterMembers_AggregatedInline_CollectionTabs()
    {
        var po = DefaultViewBuilder.Detail(PurchaseOrder.Descriptor);
        Assert.Equal("Inventory.PurchaseOrder.DetailView", po.Id);
        Assert.Equal(2, po.Root.Columns);
        var members = DefaultViewBuilder.DefaultMembers(PurchaseOrder.Descriptor).Select(m => m.Name).ToList();
        Assert.Equal(members, Ids(po.Root).Take(members.Count));
        var lines = po.Root.Children.Single(c => c.Id == "Lines");
        Assert.Equal((LayoutNodeType.Collection, "inline", 2), (lines.Type, lines.Display, lines.Span));

        var product = DefaultViewBuilder.Detail(Product.Descriptor);
        var ids = Ids(product.Root);
        Assert.True(ids.IndexOf("Margin") > ids.IndexOf("UpdatedAt"));           // calculated after every member
        Assert.Equal(2, product.Root.Children.Single(c => c.Id == "Attributes").Span); // json is wide
        var tabs = product.Root.Children.Last();
        Assert.Equal((DefaultViewBuilder.CollectionTabsId, LayoutNodeType.Tabs), (tabs.Id, tabs.Type));
        Assert.Equal(["tab:Movements", "tab:Tags"], Ids(tabs));
        Assert.Equal(("Movements", "list"), (tabs.Children[0].Children[0].Id, tabs.Children[0].Children[0].Display));
        Assert.DoesNotContain("Id", ids);
    }

    [Fact]
    public void DefaultList_HasEveryVisibleColumn_TelemetrySortsByTimeDesc_LookupShowsDisplay()
    {
        var list = DefaultViewBuilder.List(StockMovement.Descriptor);
        Assert.Equal(DefaultViewBuilder.DefaultMembers(StockMovement.Descriptor).Select(m => m.Name), Ids(list.Root));
        Assert.Empty(list.Sort);
        var readings = DefaultViewBuilder.List(SensorReading.Descriptor);
        Assert.Equal([new ViewSort("Timestamp", true)], readings.Sort);
        Assert.Equal(["Name"], Ids(DefaultViewBuilder.Lookup(Product.Descriptor).Root));
    }

    [Fact]
    public void FluentProductViews_AreApplied_WithImplicitRest()
    {
        var detail = Views.Default(Product.EntityId, ViewKind.Detail);
        Assert.Equal(["group:Identity", "tabs:Main", "OwnerId", "ReleasedOn", "Attributes", "UpdatedAt", "SupplierNotes"], Ids(detail.Root));
        var main = detail.Root.Children[1];
        // Product has [Attachments], is the scope of an [Alarm] rule and is [Audited]: the default detail view gets the Attachments, Alarms
        // and History tabs (panels) appended to its last root-level tabs.
        Assert.Equal(["tab:Pricing", "tab:Stock", "tab:Tags", "tab:Attachments", "tab:Alarms", "tab:History"], Ids(main));
        Assert.Equal(["panel:attachments"], Ids(main.Children[3]));
        Assert.Equal(["panel:alarms"], Ids(main.Children[4]));
        Assert.Equal(["panel:history"], Ids(main.Children[5]));
        Assert.Equal(["Price", "Cost", "Margin"], Ids(main.Children[0]));
        Assert.Equal(3, main.Children[0].Columns);
        Assert.Equal(["Stock", "Movements"], Ids(main.Children[1]));
        Assert.Equal("list", main.Children[1].Children[1].Display);

        var quick = Views.Find("Inventory.Product.Quick.DetailView")!;
        Assert.Equal(("Quick", "Quick edit"), (quick.Name, quick.Caption));
        Assert.Equal(["Name", "Price", "Status"], Ids(quick.Root)); // named views are exclusive (no implicit Rest)

        var list = Views.Default(Product.EntityId, ViewKind.List);
        // The photo thumbnail leads; the other columns keep the default order.
        Assert.Equal(["PhotoId", .. DefaultViewBuilder.DefaultMembers(Product.Descriptor).Select(m => m.Name).Where(n => n != "PhotoId")], Ids(list.Root));
        Assert.Equal(90, list.Root.Children.Single(c => c.Id == "Stock").Width);
        Assert.False(list.Root.Children.Single(c => c.Id == "UpdatedAt").Visible);
        Assert.Equal([new ViewSort("Name", false)], list.Sort);
        Assert.Equal(["Inventory.Product.DetailView", "Inventory.Product.ListView", "Inventory.Product.LookupListView",
            "Inventory.Product.Quick.DetailView"], Views.ViewsOf(Product.EntityId).Select(v => v.Id));
    }

    [Fact]
    public void Fluent_Rest_RespectsExclude_AndExplicitPosition()
    {
        var b = new ViewsBuilder();
        b.Detail(d => d.Rest().Item(Product.Fields.Name).Exclude(Product.Fields.Attributes));
        var view = FluentViews.Resolve(Product.Descriptor, b.Specs[0], [])!;
        var ids = Ids(view.Root);
        Assert.Equal("Name", ids[^1]);                // explicitly placed after Rest()
        Assert.DoesNotContain("Attributes", ids);
        Assert.Equal(1, ids.Count(i => i == "Name"));
    }

    [Fact]
    public void Fluent_ReportsEveryError_AtOnce()
    {
        var b = new ViewsBuilder();
        b.Detail("Bad", d => d.Columns(7).Item("Nope").Item(Product.Fields.Name).Item(Product.Fields.Name).Collection("Ghost"));
        b.List(l => l.Column(Product.Fields.Name, width: 5).SortBy(Product.Fields.Attributes));
        b.List("Totals", l => l.Column(Product.Fields.Name, summary: AggregateFunction.Sum).Column(Product.Fields.CategoryId, summary: AggregateFunction.Max)
            .Column(Product.Fields.Price, summary: AggregateFunction.Avg).Column(Product.Fields.Stock, summary: AggregateFunction.Count));
        var errors = new List<string>();
        foreach (var spec in b.Specs) Assert.Null(FluentViews.Resolve(Product.Descriptor, spec, errors));
        Assert.Contains(errors, e => e.Contains("'columns'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Unknown item 'Nope'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Duplicate node id 'Name'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Unknown item 'Ghost'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("'width'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Cannot sort by 'Attributes'", StringComparison.Ordinal));
        // Footer summaries: sum needs a number, a reference column counts only; numeric avg and count are fine.
        Assert.Contains(errors, e => e.Contains("Summary 'sum' is not supported for column 'Name'", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Summary 'max' is not supported for column 'CategoryId'", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Contains("'Price'", StringComparison.Ordinal) || e.Contains("'Stock'", StringComparison.Ordinal));
    }

    [Fact]
    public void Fluent_TabOutsideTabs_AndInvalidName_AreErrors()
    {
        var spec = new ViewSpec(ViewKind.Detail, null, null, new LayoutNode
        {
            Id = ViewIds.Root, Type = LayoutNodeType.Root, Children = [new LayoutNode { Id = "tab:X", Type = LayoutNodeType.Tab }],
        }, [], null, [], true);
        var errors = new List<string>();
        Assert.Null(FluentViews.Resolve(Product.Descriptor, spec, errors));
        Assert.Contains(errors, e => e.Contains("cannot be placed", StringComparison.Ordinal));
        var b = new ViewsBuilder();
        b.Detail("ListView", d => d.Item(Product.Fields.Name));
        Assert.Null(FluentViews.Resolve(Product.Descriptor, b.Specs[0], errors));
        Assert.Contains(errors, e => e.Contains("C# identifier", StringComparison.Ordinal));
    }

    [Fact]
    public void ReconfiguringAView_ReplacesIt()
    {
        var b = new ViewsBuilder();
        b.Detail("Q", d => d.Item(Product.Fields.Name)).Detail("Q", d => d.Item(Product.Fields.Sku));
        Assert.Equal("Sku", Assert.Single(b.Specs).Root.Children[0].Id);
    }

    [Fact]
    public void Appearance_IsParsed_AndTrimmedPerCaller()
    {
        var rules = Views.AppearanceOf(Product.EntityId);
        Assert.Equal(["Discontinued", "DiscontinuedLocked", "LowStock"], rules.Select(r => r.Descriptor.Name));
        Assert.Equal(["Status"], rules[0].Fields);
        Assert.Equal(["*"], rules[0].Descriptor.Targets);
        Assert.Equal(AppearanceContext.DetailView, rules[1].Descriptor.Context);

        // A rule reading Cost is dropped for Sales (its effect would reveal Cost); targets Sales cannot read are removed.
        var costRule = new AppearanceRule(new AppearanceRuleDescriptor { Id = "x.Cost", Name = "Cost", Targets = ["*"], Bold = true },
            CriteriaJson("""{"field":"Cost","op":"gt","value":1}"""), ["Cost"]);
        var targetRule = new AppearanceRule(new AppearanceRuleDescriptor { Id = "x.T", Name = "T", Targets = ["Cost", "Margin"], Bold = true },
            null, []);
        var mixed = new AppearanceRule(new AppearanceRuleDescriptor { Id = "x.M", Name = "M", Targets = ["Cost", "Price"], Bold = true }, null, []);
        var sales = AppearanceRules.Trim(Product.Descriptor, [costRule, targetRule, mixed], As(SampleRoles.Sales));
        Assert.Equal(["M"], sales.Select(r => r.Rule.Descriptor.Name));
        Assert.Equal(["Price"], sales[0].Targets);
        Assert.Equal(3, AppearanceRules.Trim(Product.Descriptor, [costRule, targetRule, mixed], As(SampleRoles.Manager)).Count);
    }

    private static CriteriaNode CriteriaJson(string json) => Keel.Runtime.Json.CriteriaJson.Parse(json);
}
