using Keel.Runtime.Views;
using Keel.Views;

namespace Keel.Runtime.Tests;

/// <summary>Diff layers: every op, orphans (skipped and reported), RenamedFrom remap, forbidden props, determinism.</summary>
public sealed class ViewMergerTests
{
    private static readonly ViewRegistry Views = ViewRegistry.Build(Registry);
    private const string ProductDetail = "Inventory.Product.DetailView";
    private const string ProductList = "Inventory.Product.ListView";

    private static (ViewDefinition View, List<ViewMergeIssue> Issues) Merge(string viewId, string opsJson, string layer = "tenant")
    {
        var result = ViewMerger.Merge(Registry, Views.Views,
            [new ViewLayer(layer, "", new Dictionary<string, IReadOnlyList<ViewOp>> { [viewId] = ViewDiffJson.ParseOps(opsJson) })]);
        return (result.Views.TryGetValue(viewId, out var v) ? v : Views.Find(viewId)!, [.. result.Issues]);
    }

    private static LayoutNode Node(ViewDefinition v, string id) => v.Root.Descendants().Single(n => n.Id == id);
    private static List<string> Children(ViewDefinition v, string id) => [.. Node(v, id).Children.Select(c => c.Id)];

    [Fact]
    public void AllOps_HappyPath()
    {
        var (v, issues) = Merge(ProductDetail, """
            [{"op":"insertAfter","anchor":"Price","node":{"type":"space","id":"space:9"}},
             {"op":"insertFirst","parent":"group:Identity","node":{"type":"group","id":"group:Notes","caption":"Notes","children":[]}},
             {"op":"move","id":"OwnerId","parent":"group:Notes","after":null},
             {"op":"move","id":"Sku","after":"CategoryId"},
             {"op":"remove","id":"Attributes"},
             {"op":"replace","id":"ReleasedOn","node":{"type":"item","id":"ReleasedOn","caption":"Launch","span":2}},
             {"op":"setProp","id":"group:Identity","prop":"columns","value":3},
             {"op":"setProp","id":"$view","prop":"caption","value":"Product card"}]
            """);
        Assert.Empty(issues);
        Assert.Equal(["Price", "space:9", "Cost", "Margin"], Children(v, "tab:Pricing"));
        Assert.Equal(["group:Notes", "Name", "CategoryId", "Sku", "Status", "PhotoId"], Children(v, "group:Identity"));
        Assert.Equal(["OwnerId"], Children(v, "group:Notes"));
        Assert.DoesNotContain(v.Root.Descendants(), n => n.Id == "Attributes");
        Assert.Equal(("Launch", 2), (Node(v, "ReleasedOn").Caption, Node(v, "ReleasedOn").Span));
        Assert.Equal(3, Node(v, "group:Identity").Columns);
        Assert.Equal("Product card", v.Caption);
    }

    [Fact]
    public void OrphanAnchor_IsReportedAndSkipped_LaterOpsStillApply()
    {
        var (v, issues) = Merge(ProductDetail, """
            [{"op":"insertAfter","anchor":"Gone","node":{"type":"space","id":"space:9"}},
             {"op":"setProp","id":"Price","prop":"caption","value":"List price"}]
            """);
        var issue = Assert.Single(issues);
        Assert.Equal((0, "insertAfter", ViewMergeCodes.UnknownNode), (issue.OpIndex, issue.Op, issue.Code));
        Assert.Equal("List price", Node(v, "Price").Caption);
    }

    [Fact]
    public void UnknownView_IsReported()
    {
        var (_, issues) = Merge("Inventory.Nope.DetailView", """[{"op":"remove","id":"X"}]""");
        Assert.Equal(ViewMergeCodes.UnknownView, Assert.Single(issues).Code);
    }

    [Fact]
    public void ForbiddenProps_AreRejected_ReadOnlyFalseIsIgnored()
    {
        var (v, issues) = Merge(ProductDetail, """
            [{"op":"setProp","id":"Cost","prop":"canRead","value":true},
             {"op":"setProp","id":"Price","prop":"dataType","value":"string"},
             {"op":"setProp","id":"$view","prop":"required","value":true},
             {"op":"setProp","id":"Price","prop":"readOnly","value":true},
             {"op":"setProp","id":"Price","prop":"readOnly","value":false},
             {"op":"setProp","id":"Price","prop":"width","value":100}]
            """);
        Assert.Equal([ViewMergeCodes.ForbiddenProp, ViewMergeCodes.ForbiddenProp, ViewMergeCodes.ForbiddenProp, ViewMergeCodes.ForbiddenProp],
            issues.Select(i => i.Code));
        Assert.True(Node(v, "Price").ReadOnly); // false never loosens
    }

    [Fact]
    public void ColumnSummary_IsSetAndChecked_AndRoundTrips()
    {
        var (v, issues) = Merge(ProductList, """
            [{"op":"setProp","id":"Price","prop":"summary","value":"sum"},
             {"op":"setProp","id":"Name","prop":"summary","value":"avg"},
             {"op":"setProp","id":"Stock","prop":"summary","value":"median"},
             {"op":"replace","id":"Stock","node":{"type":"column","id":"Stock","summary":"max"}}]
            """);
        Assert.Equal([ViewMergeCodes.InvalidValue, ViewMergeCodes.InvalidValue], issues.Select(i => i.Code));
        Assert.Equal(Keel.Query.AggregateFunction.Sum, Node(v, "Price").Summary);
        Assert.Null(Node(v, "Name").Summary);
        Assert.Equal(Keel.Query.AggregateFunction.Max, Node(v, "Stock").Summary);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer)) ViewDiffJson.WriteNode(w, Node(v, "Price"));
        Assert.Equal("""{"type":"column","id":"Price","summary":"sum"}""", System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan));
        Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseOps("""[{"op":"replace","id":"Stock","node":{"type":"column","id":"Stock","summary":"x"}}]"""));
    }

    [Fact]
    public void DuplicateInsert_MoveIntoOwnSubtree_UnknownMember_InvalidParent()
    {
        var (_, issues) = Merge(ProductDetail, """
            [{"op":"insertAfter","anchor":"Price","node":{"type":"item","id":"Name"}},
             {"op":"move","id":"tabs:Main","parent":"tab:Pricing"},
             {"op":"insertFirst","parent":"group:Identity","node":{"type":"item","id":"Secret"}},
             {"op":"insertFirst","parent":"group:Identity","node":{"type":"tab","id":"tab:X"}},
             {"op":"insertFirst","parent":"group:Identity","node":{"type":"column","id":"Price"}},
             {"op":"setProp","id":"Stock","prop":"span","value":9}]
            """);
        Assert.Equal([ViewMergeCodes.DuplicateId, ViewMergeCodes.InvalidParent, ViewMergeCodes.UnknownMember, ViewMergeCodes.InvalidParent,
            ViewMergeCodes.InvalidParent, ViewMergeCodes.InvalidValue], issues.Select(i => i.Code));
    }

    [Fact]
    public void RenamedFrom_IsRemapped()
    {
        // StockMovement.Quantity carries [RenamedFrom("Qty")] in the sample model? Use any renamed member of the model.
        var renamed = Registry.Entities.SelectMany(e => e.Members.Select(m => (Entity: e, Member: m))).FirstOrDefault(x => x.Member.RenamedFrom.Count > 0
            && !x.Member.Hidden && !x.Member.IsKey);
        if (renamed.Member is null)
        {
            // No renamed member in the sample model: exercise the remap with a hand-built descriptor.
            var e = new EntityDescriptor
            {
                Id = "T.E", Name = "E", Module = "T", Schema = "t", Table = "e", Caption = "E", Kind = EntityKind.Entity,
                Members =
                [
                    new MemberDescriptor { Id = "T.E.Id", Name = "Id", Column = "id", Index = 0, DataType = DataType.Guid, Caption = "Id", IsKey = true },
                    new MemberDescriptor { Id = "T.E.Title", Name = "Title", Column = "title", Index = 1, DataType = DataType.String, Caption = "Title", RenamedFrom = ["Name"] },
                ],
                KeyIndex = 0, DisplayIndex = 1,
            };
            var view = DefaultViewBuilder.Detail(e);
            var reports = new List<string>();
            var merged = ViewMerger.Apply(e, view, ViewDiffJson.ParseOps("""[{"op":"setProp","id":"Name","prop":"caption","value":"Heading"}]"""),
                (_, _, code, _) => reports.Add(code));
            Assert.Equal([ViewMergeCodes.Remapped], reports);
            Assert.Equal("Heading", merged.Root.Children.Single(c => c.Id == "Title").Caption);
            return;
        }
        var old = renamed.Member.RenamedFrom[0];
        var id = ViewIds.For(renamed.Entity.Id, ViewKind.Detail);
        var (v, issues) = Merge(id, $$"""[{"op":"setProp","id":"{{old}}","prop":"caption","value":"X"}]""");
        Assert.Equal(ViewMergeCodes.Remapped, Assert.Single(issues).Code);
        Assert.Equal("X", Node(v, renamed.Member.Name).Caption);
    }

    [Fact]
    public void LayersApplyInOrder_LastWins_AndListProps()
    {
        var ops1 = ViewDiffJson.ParseOps("""[{"op":"setProp","id":"Price","prop":"width","value":120},{"op":"setProp","id":"$view","prop":"sort","value":[{"member":"Price","desc":true}]}]""");
        var ops2 = ViewDiffJson.ParseOps("""[{"op":"setProp","id":"Price","prop":"width","value":140},{"op":"setProp","id":"Cost","prop":"visible","value":false}]""");
        var result = ViewMerger.Merge(Registry, Views.Views,
        [
            new ViewLayer("role", "Manager", new Dictionary<string, IReadOnlyList<ViewOp>> { [ProductList] = ops1 }),
            new ViewLayer("role", "Sales", new Dictionary<string, IReadOnlyList<ViewOp>> { [ProductList] = ops2 }),
        ]);
        var v = result.Views[ProductList];
        Assert.Empty(result.Issues);
        Assert.Equal(140, Node(v, "Price").Width);
        Assert.False(Node(v, "Cost").Visible);
        Assert.Equal([new ViewSort("Price", true)], v.Sort);
    }

    [Fact]
    public void Merge_IsDeterministic_AndIdempotentForTheSameInput()
    {
        const string json = """[{"op":"move","id":"Status","after":null},{"op":"insertAfter","anchor":"Status","node":{"type":"space","id":"space:1"}}]""";
        var (a, _) = Merge(ProductDetail, json);
        var (b, _) = Merge(ProductDetail, json);
        Assert.Equal(Dump(a.Root), Dump(b.Root));
        // Applying the same diff again on its own result: the insert is a duplicate (reported), the tree is unchanged.
        var issues = new List<string>();
        var again = ViewMerger.Apply(Product.Descriptor, a, ViewDiffJson.ParseOps(json), (_, _, code, _) => issues.Add(code));
        Assert.Equal(Dump(a.Root), Dump(again.Root));
        Assert.Equal([ViewMergeCodes.DuplicateId], issues);
    }

    private static string Dump(LayoutNode n) => n.Id + "(" + string.Join(",", n.Children.Select(Dump)) + ")";
}
