using System.Text;
using Keel.Runtime.Live;

namespace Keel.Runtime.Tests;

/// <summary>The NOTIFY codec (round trip, 8000-byte chunking, strict decoding) and the per-subscriber filter rules (design 5b §2).</summary>
public sealed class LiveTests
{
    private static int Index(string member) => Product.Descriptor.FindMember(member)!.Index;

    private static LiveGroup Update(params string[] members) =>
        new(Product.EntityId, LiveOp.Update, [Guid.CreateVersion7()], [812345], [.. members.Select(Index)]);

    [Fact]
    public void Codec_RoundTrips()
    {
        var ids = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        var batch = new LiveBatch(Tenant, UserId,
        [
            new LiveGroup(Product.EntityId, LiveOp.Update, ids, [1, 2], [3, 5]),
            new LiveGroup(Product.EntityId, LiveOp.Link, [ids[0]], null, [], "Tags"),
            new LiveGroup(Category.EntityId, LiveOp.Delete, [ids[1]], null, []),
            new LiveGroup(Category.EntityId, LiveOp.Create, null, null, []),
        ]);
        var payload = Assert.Single(LiveCodec.Encode(batch));
        var decoded = LiveCodec.Decode(payload)!;
        Assert.Equal((Tenant, UserId), (decoded.TenantId, decoded.ActorId));
        Assert.Equal(4, decoded.Groups.Count);
        Assert.Equal(ids, decoded.Groups[0].Ids);
        Assert.Equal([1L, 2L], decoded.Groups[0].Versions);
        Assert.Equal([3, 5], decoded.Groups[0].Members);
        Assert.Equal(("Tags", LiveOp.Link), (decoded.Groups[1].Collection, decoded.Groups[1].Op));
        Assert.Null(decoded.Groups[2].Versions);
        Assert.Null(decoded.Groups[3].Ids);
    }

    [Fact]
    public void Codec_SplitsBelowTheNotifyLimit_AndKeepsEveryId()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => Guid.CreateVersion7()).ToList();
        var batch = new LiveBatch(Tenant, UserId, [new LiveGroup(Product.EntityId, LiveOp.Update, ids, [.. ids.Select((_, i) => (long)i)], [3])]);
        var payloads = LiveCodec.Encode(batch);
        Assert.True(payloads.Count > 1);
        Assert.All(payloads, p => Assert.True(Encoding.UTF8.GetByteCount(p) <= LiveCodec.DefaultMaxBytes, p.Length.ToString()));
        var decoded = payloads.SelectMany(p => LiveCodec.Decode(p)!.Groups).ToList();
        Assert.Equal(ids, decoded.SelectMany(g => g.Ids!));
        Assert.Equal(Enumerable.Range(0, 1000).Select(i => (long)i), decoded.SelectMany(g => g.Versions!));
        // A group that cannot fit at all (absurd budget) becomes entity-wide instead of being dropped.
        var tiny = LiveCodec.Encode(new LiveBatch(Tenant, UserId, [new LiveGroup(Product.EntityId, LiveOp.Update, [ids[0]], [1], [3])]), maxBytes: 150);
        Assert.Null(LiveCodec.Decode(Assert.Single(tiny))!.Groups.Single().Ids);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"v":2,"t":"11111111-1111-1111-1111-111111111111","a":"33333333-3333-3333-3333-333333333333","g":[]}""")]
    [InlineData("""{"v":1,"t":"00000000-0000-0000-0000-000000000000","a":"33333333-3333-3333-3333-333333333333","g":[]}""")]
    [InlineData("""{"v":1,"t":"11111111-1111-1111-1111-111111111111","a":"33333333-3333-3333-3333-333333333333","g":[],"x":1}""")]
    [InlineData("""{"v":1,"t":"11111111-1111-1111-1111-111111111111","a":"33333333-3333-3333-3333-333333333333","g":[{"e":"A.B","o":"z"}]}""")]
    [InlineData("""{"v":1,"t":"11111111-1111-1111-1111-111111111111","a":"33333333-3333-3333-3333-333333333333","g":[{"e":"A.B","o":"u","r":[1]}]}""")]
    [InlineData("""{"v":1,"t":"11111111-1111-1111-1111-111111111111","a":"33333333-3333-3333-3333-333333333333","g":[{"e":"A.B","o":"l","i":[]}]}""")]
    [InlineData("""{"v":1,"t":"11111111-1111-1111-1111-111111111111","a":"33333333-3333-3333-3333-333333333333","g":[]} {}""")]
    public void Codec_RejectsMalformedPayloads(string payload) => Assert.Null(LiveCodec.Decode(payload));

    [Fact]
    public void Filter_UnreadableEntity_GetsNothing()
    {
        var reading = new LiveGroup(SensorReading.EntityId, LiveOp.Create, [Guid.CreateVersion7()], [1], []);
        Assert.Null(LiveFilter.For(reading, Engine.For([SampleRoles.Viewer]), false, Registry));
        Assert.Null(LiveFilter.For(new LiveGroup(Product.EntityId, LiveOp.Create, [Guid.CreateVersion7()], [1], []),
            Engine.For([SampleRoles.TelemetryOperator]), false, Registry));
        Assert.Null(LiveFilter.For(reading with { EntityId = "Unknown.Entity" }, Engine.For([SampleRoles.Administrator]), false, Registry));
    }

    [Fact]
    public void Filter_ChangeOfUnreadableMembersOnly_GetsNothing()
    {
        var cost = Update(nameof(Product.Cost));
        Assert.Null(LiveFilter.For(cost, Engine.For([SampleRoles.Sales]), false, Registry));
        Assert.Null(LiveFilter.For(cost, Engine.For([SampleRoles.Viewer]), false, Registry));
        Assert.NotNull(LiveFilter.For(cost, Engine.For([SampleRoles.Manager]), false, Registry));
        // One readable member among the changed ones is enough.
        Assert.NotNull(LiveFilter.For(Update(nameof(Product.Cost), nameof(Product.Price)), Engine.For([SampleRoles.Sales]), false, Registry));
        // Unknown members (empty list): the entity's readability decides.
        Assert.NotNull(LiveFilter.For(cost with { Members = [] }, Engine.For([SampleRoles.Sales]), false, Registry));
    }

    [Fact]
    public void Filter_CriteriaScopedReader_GetsNoIds()
    {
        var price = Update(nameof(Product.Price));
        var rep = LiveFilter.For(price, Engine.For([SampleRoles.SalesRep]), false, Registry)!;
        Assert.Equal(("update", null, null), (rep.Op, rep.Ids, rep.Versions));
        var manager = LiveFilter.For(price, Engine.For([SampleRoles.Manager]), true, Registry)!;
        Assert.Equal(price.Ids, manager.Ids);
        Assert.Equal([812345L], manager.Versions);
        Assert.True(manager.Self);
    }

    [Fact]
    public void Filter_Links_NeedOwnerAndElementReadable_AndAreOwnerUpdates()
    {
        var link = new LiveGroup(Product.EntityId, LiveOp.Link, [Guid.CreateVersion7()], null, [], "Tags");
        var manager = LiveFilter.For(link, Engine.For([SampleRoles.Manager]), false, Registry)!;
        Assert.Equal(("update", link.Ids), (manager.Op, manager.Ids));
        Assert.Null(manager.Versions);
        Assert.Null(LiveFilter.For(link with { Collection = "Nope" }, Engine.For([SampleRoles.Manager]), false, Registry));
        Assert.Null(LiveFilter.For(link, Engine.For([SampleRoles.TelemetryOperator]), false, Registry));
    }

    [Fact]
    public void Filter_Deletes_CarryIdsButNoVersions()
    {
        var delete = new LiveGroup(Product.EntityId, LiveOp.Delete, [Guid.CreateVersion7()], [5], []);
        var e = LiveFilter.For(delete, Engine.For([SampleRoles.Sales]), false, Registry)!;
        Assert.Equal(("delete", delete.Ids), (e.Op, e.Ids));
        Assert.Null(e.Versions);
    }
}
