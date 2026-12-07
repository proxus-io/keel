using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Members inherited from an [EntityBase] class (<see cref="AuditedEntity"/> → <see cref="Inspection"/>) are real columns: they
/// round-trip through the API and the database, and member permissions, read-only rules and query checks apply to them exactly as
/// to declared members.
/// </summary>
public sealed class InheritedMemberTests(KeelStack stack)
{
    [Fact]
    public async Task InheritedColumns_RoundTrip_AndAreStampedByLogic()
    {
        var t = new Tenant(stack);
        var created = await (await t.Manager.PostJson(DataUrl(Inspection.EntityId), """{"title":"Dock 3","passed":true}""")).Json(HttpStatusCode.Created);
        var id = created.GetProperty("Id").GetGuid();

        var get = await t.GetAsync(Inspection.EntityId, id);
        Assert.Equal(t.ManagerId, get.GetProperty("CreatedBy").GetGuid());
        var createdAt = get.GetProperty("CreatedAt").GetDateTimeOffset();
        Assert.True(DateTimeOffset.UtcNow - createdAt < TimeSpan.FromMinutes(5));
        Assert.Equal(JsonValueKind.Null, get.GetProperty("ModifiedAt").ValueKind);

        await (await t.Manager.PatchJson(DataUrl(Inspection.EntityId, id), """{"remarks":"ok"}""")).Json();
        var updated = await t.GetAsync(Inspection.EntityId, id);
        Assert.Equal(createdAt, updated.GetProperty("CreatedAt").GetDateTimeOffset());
        Assert.NotEqual(JsonValueKind.Null, updated.GetProperty("ModifiedAt").ValueKind);

        // Filter, sort and select on the inherited columns like on any member.
        var rows = await t.Manager.AllRows(Inspection.EntityId,
            $$"""{"filter":{"field":"CreatedBy","op":"eq","value":"{{t.ManagerId}}"},"sort":[{"field":"CreatedAt","desc":true}],"select":["Title","CreatedAt"]}""");
        var row = Assert.Single(rows);
        Assert.Equal("Dock 3", row.GetProperty("Title").GetString());
    }

    [Fact]
    public async Task InheritedReadOnlyMember_Is403()
    {
        var t = new Tenant(stack);
        Assert.Equal("Field 'CreatedAt' is read-only.",
            await (await t.Manager.PostJson(DataUrl(Inspection.EntityId), """{"title":"X","createdAt":"2001-01-01T00:00:00Z"}"""))
                .Problem(HttpStatusCode.Forbidden));
        Assert.Empty(await t.Manager.Ids(Inspection.EntityId));
    }

    [Fact]
    public async Task InheritedMember_ReadDeny_LooksLikeAnUnknownField()
    {
        var t = new Tenant(stack);
        var blind = t.As(Guid.CreateVersion7(), TestRoles.AuditBlind);
        var id = (await (await blind.PostJson(DataUrl(Inspection.EntityId), """{"title":"Mine"}""")).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

        var get = await (await blind.GetAsync(DataUrl(Inspection.EntityId, id))).Json();
        Assert.False(get.TryGetProperty("CreatedBy", out _));
        Assert.True(get.TryGetProperty("CreatedAt", out _));
        Assert.All(await blind.AllRows(Inspection.EntityId), r => Assert.False(r.TryGetProperty("CreatedBy", out _)));

        foreach (var template in new[] { """{"filter":{"field":"#","op":"isNull"}}""", """{"sort":[{"field":"#"}]}""", """{"select":["#"]}""", """{"groupBy":"#"}""" })
        {
            var denied = await (await blind.PostJson(QueryUrl(Inspection.EntityId), template.Replace("#", "CreatedBy"))).Problem(HttpStatusCode.BadRequest);
            Assert.Equal(string.Format(UnknownField, "CreatedBy"), denied);
        }
        // The manager still sees the inherited column (the 400 above is the permission).
        Assert.Equal(HttpStatusCode.OK, (await t.Manager.PostJson(QueryUrl(Inspection.EntityId), """{"groupBy":"CreatedBy"}""")).StatusCode);

        var meta = await (await blind.GetAsync("/api/meta")).Json();
        var inspection = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Inspection.EntityId);
        var members = inspection.GetProperty("members").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!);
        Assert.False(members.TryGetValue("CreatedBy", out var createdBy) && createdBy.GetProperty("canRead").GetBoolean());
        Assert.True(members["CreatedAt"].GetProperty("canRead").GetBoolean());
    }

    [Fact]
    public async Task InheritedMember_WriteDeny_Is403()
    {
        var t = new Tenant(stack);
        var blind = t.As(Guid.CreateVersion7(), TestRoles.AuditBlind);
        var response = await blind.PostJson(DataUrl(Inspection.EntityId), """{"title":"Y","remarks":"no"}""");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await t.Manager.Ids(Inspection.EntityId));
    }
}
