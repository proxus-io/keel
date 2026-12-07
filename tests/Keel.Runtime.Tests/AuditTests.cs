using System.Text.Json;
using Keel.Runtime.Audit;
using Keel.Runtime.Export;
using Keel.Runtime.Views;
using Keel.Views;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>Audit diff, row hash (golden vector), history trimming and the history/export capabilities.</summary>
public sealed class AuditTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;

    private static TypedValue[] Values(Action<TypedValue[]>? change = null)
    {
        var v = new TypedValue[P.Members.Count];
        v[P.FindMember("Id")!.Index] = TypedValue.Guid(Guid.Parse("44444444-4444-4444-4444-444444444444"));
        v[P.FindMember("Name")!.Index] = TypedValue.String("Drill");
        v[P.FindMember("Price")!.Index] = TypedValue.Decimal(10m);
        v[P.FindMember("Cost")!.Index] = TypedValue.Decimal(4m);
        v[P.FindMember("Stock")!.Index] = TypedValue.Int32(3);
        v[P.FindMember("UpdatedAt")!.Index] = TypedValue.DateTime(Now);
        change?.Invoke(v);
        return v;
    }

    [Fact]
    public void Diff_RecordsChangedMembersOnly_SkipsNoAuditMembers_AndNeverStoresSensitiveValues()
    {
        var before = Values();
        var after = Values(v =>
        {
            v[P.FindMember("Price")!.Index] = TypedValue.Decimal(12.5m);
            v[P.FindMember("UpdatedAt")!.Index] = TypedValue.DateTime(Now.AddHours(1));       // [Member(Audit = false)]
            v[P.FindMember("SupplierNotes")!.Index] = TypedValue.String("call Bob");          // [Sensitive]
        });
        Assert.Equal("""[{"m":"Price","o":10,"n":12.5},{"m":"SupplierNotes","s":1}]""", AuditDiff.Changes(P, AuditOp.Update, before, after));
        Assert.Null(AuditDiff.Changes(P, AuditOp.Update, before, Values(v => v[P.FindMember("UpdatedAt")!.Index] = TypedValue.DateTime(Now.AddDays(1)))));
        var create = AuditDiff.Changes(P, AuditOp.Create, null, after)!;
        Assert.DoesNotContain("\"Id\"", create);
        Assert.DoesNotContain("call Bob", create);
        Assert.Contains("""{"m":"Name","n":"Drill"}""", create);
        Assert.Contains("""{"m":"Cost","o":4}""", AuditDiff.Changes(P, AuditOp.Delete, before, null));
        Assert.Equal("""[{"c":"Tags","ids":["44444444-4444-4444-4444-444444444444"]}]""",
            AuditDiff.Links("Tags", [Guid.Parse("44444444-4444-4444-4444-444444444444")]));
    }

    [Fact]
    public void RowHash_MatchesTheGoldenVector_AndChainsFromZero()
    {
        var row = new AuditRow(Tenant, Guid.Parse("01a24500-0000-7000-8000-000000000001"),
            new DateTimeOffset(2026, 12, 4, 13, 30, 0, TimeSpan.FromHours(3)).AddTicks(1_234_567), UserId, "Ayşe Yılmaz", AuditOp.Update,
            Product.EntityId, Guid.Parse("44444444-4444-4444-4444-444444444444"), null, null, """[{"m":"Price","o":10,"n":12.5}]""", "price review", null);
        Assert.Equal("2026-12-04T10:30:00.123456Z", AuditHash.FormatAt(AuditHash.Truncate(row.At)));
        var hash = AuditHash.Row(row with { At = AuditHash.Truncate(row.At) });
        // Independently computed: sha256 over "13:keel.audit.v1;36:1111…;…" (see AuditHash).
        Assert.Equal("318caaf74319ebb08e1f91d6786534999b52d2392f7634d9dc5805434f41a155", Convert.ToHexStringLower(hash));
        Assert.Equal("1b65c89bb4231c788c700359327af3e484d9c1a78a37dcc5696ea98cee5ba230", Convert.ToHexStringLower(AuditHash.Chain(new byte[32], [hash])));
        Assert.NotEqual(hash, AuditHash.Row(row with { At = AuditHash.Truncate(row.At), Reason = "price review " }));
        Assert.NotEqual(hash, AuditHash.Row(row with { At = AuditHash.Truncate(row.At), Reason = null }));
        // The channel (e.g. "mcp") is hashed only when set: rows without one keep the golden vector, a channel changes the hash.
        Assert.NotEqual(hash, AuditHash.Row(row with { At = AuditHash.Truncate(row.At), Channel = "mcp" }));
        var payload = AuditPayload.Read(System.Text.Encoding.UTF8.GetBytes(AuditPayload.Write([(row with { Channel = "mcp" }, hash)])));
        Assert.Equal("mcp", Assert.Single(payload).Row.Channel);
        Assert.Null(Assert.Single(AuditPayload.Read(System.Text.Encoding.UTF8.GetBytes(AuditPayload.Write([(row, hash)])))).Row.Channel);
    }

    private static AuditRecord Record(AuditOp op, string changes, string entity = "Inventory.Product") =>
        new(Guid.CreateVersion7(), Now, UserId, "u", op, entity, Guid.CreateVersion7(), null, null, changes, null, null, 1, 0);

    [Fact]
    public void Trimmer_RemovesUnreadable_MasksSensitive_DropsEmptyUpdates_AndCollectsReadableReferences()
    {
        var category = Guid.CreateVersion7();
        var records = new[]
        {
            Record(AuditOp.Update, """[{"m":"Cost","o":4,"n":5}]"""),
            Record(AuditOp.Update, $$"""[{"m":"Cost","o":4,"n":5},{"m":"Price","o":10,"n":11},{"m":"SupplierNotes","s":1},{"m":"CategoryId","n":"{{category}}"}]"""),
            Record(AuditOp.Update, """[{"m":"Gone","o":1,"n":2}]"""),
        };
        var sales = new HistoryTrimmer(Registry, As(SampleRoles.Sales));
        var entries = sales.Trim(records);
        var entry = Assert.Single(entries);
        Assert.Equal(["Price", "SupplierNotes", "CategoryId"], entry.Changes.Select(c => c.Member!.Name));
        Assert.True(entry.Changes[1].Masked);
        Assert.Equal([category], sales.References[Category.EntityId]);

        var rep = new HistoryTrimmer(Registry, As(SampleRoles.SalesRep)).Trim(records);
        Assert.Equal(["Price", "CategoryId"], Assert.Single(rep).Changes.Select(c => c.Member!.Name));
        Assert.Empty(new HistoryTrimmer(Registry, As(SampleRoles.TelemetryOperator)).Trim(records)); // no Product read
        Assert.Equal(2, new HistoryTrimmer(Registry, As(SampleRoles.Administrator)).Trim(records).Count); // unknown members are dropped too
    }

    [Fact]
    public void Capabilities_FollowReadAuditAndExplicitDenies()
    {
        var admin = As(SampleRoles.Administrator);
        var viewer = As(SampleRoles.Viewer);
        Assert.True(admin.CanReadHistory(P) && admin.CanExport(P));
        Assert.False(admin.CanReadHistory(Category.Descriptor)); // not audited
        Assert.True(viewer.CanReadHistory(P));
        Assert.False(viewer.CanReadHistory(PurchaseOrder.Descriptor) || viewer.CanExport(P));
        Assert.False(As(SampleRoles.TelemetryOperator).CanReadHistory(P));
        Assert.False(admin.CanExport(SensorReading.Descriptor));

        // HistoryForReaders = false: only an explicit AllowHistory (or administrators) opens the history; a deny beats an allow.
        var strict = new SecurityEngine(Registry, [.. Roles,
            RoleDefinition.Create("Auditor").Allow(Product.EntityId, Operations.Read).AllowHistory(Product.EntityId).Build(),
            RoleDefinition.Create("Muted").Administrative().DenyHistory(Product.EntityId).Build()],
            new AuditPolicy(AuditScope.OptIn, HistoryForReaders: false));
        Assert.False(strict.For([SampleRoles.Viewer]).CanReadHistory(P));
        Assert.True(strict.For(["Auditor"]).CanReadHistory(P));
        Assert.False(strict.For(["Muted"]).CanReadHistory(P));
        Assert.True(new AuditPolicy(AuditScope.All).IsAudited(Category.Descriptor));
        Assert.False(new AuditPolicy(AuditScope.All).IsAudited(SensorReading.Descriptor));
    }

    [Fact]
    public void HistoryPanel_IsTrimmedWithTheCapability()
    {
        var views = ViewRegistry.Build(Registry);
        var detail = views.Default(Product.EntityId, ViewKind.Detail);
        static IEnumerable<string> Ids(LayoutNode n) => [n.Id, .. n.Children.SelectMany(Ids)];
        Assert.Contains(ViewIds.HistoryPanel, Ids(ViewTrimmer.Trim(Registry, P, detail, As(SampleRoles.Viewer)).Root));
        var order = views.Default(PurchaseOrder.EntityId, ViewKind.Detail);
        Assert.Contains(ViewIds.HistoryTab, Ids(order.Root));
        var trimmed = Ids(ViewTrimmer.Trim(Registry, PurchaseOrder.Descriptor, order, As(SampleRoles.Viewer)).Root).ToList();
        Assert.DoesNotContain(ViewIds.HistoryPanel, trimmed);
        Assert.DoesNotContain(ViewIds.HistoryTab, trimmed);
        Assert.DoesNotContain(ViewIds.HistoryTab, Ids(views.Default(Category.EntityId, ViewKind.Detail).Root));
    }
}

/// <summary>Formatting of exported cells.</summary>
public sealed class ExportValuesTests
{
    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+49 30", "'+49 30")]
    [InlineData("-x", "'-x")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tcmd", "'\tcmd")]
    [InlineData("＝HYPERLINK()", "'＝HYPERLINK()")]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    public void Guard_PrefixesCellsASpreadsheetWouldEvaluate(string text, string expected) => Assert.Equal(expected, ExportValues.Guard(text));

    [Fact]
    public void Text_KeepsNumbersInvariant_AndQuotesPerRfc4180()
    {
        var utc = TimeZoneInfo.Utc;
        Assert.Equal("-5", ExportValues.Text(TypedValue.Int32(-5), null, utc));                  // numbers are never guarded
        Assert.Equal("1234.5", ExportValues.Text(TypedValue.Decimal(1234.5000m), null, utc));
        Assert.Equal("2026-12-04T10:30:00Z", ExportValues.Text(TypedValue.DateTime(Now), null, utc));
        Assert.Equal("2026-12-04T13:30:00+03:00", ExportValues.Text(TypedValue.DateTime(Now), null, ExportValues.FindZone("Europe/Istanbul")!));
        Assert.Equal("\"a,b\"", ExportValues.Quote("a,b", ','));
        Assert.Equal("a,b", ExportValues.Quote("a,b", ';'));
        Assert.Equal("\"say \"\"hi\"\"\"", ExportValues.Quote("say \"hi\"", ','));
        Assert.Equal("\"line\nbreak\"", ExportValues.Quote("line\nbreak", ','));
        Assert.Null(ExportValues.FindZone("Mars/Base"));
    }
}
