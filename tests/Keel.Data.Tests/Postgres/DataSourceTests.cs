using Keel.Data.Postgres;
using Keel.Runtime.I18n;
using Keel.Security;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// Reference data source criteria (<c>[Reference(DataSourceCriteria)]</c>) enforced by the session on every save: <see cref="Depot.TownId"/>
/// may only reference an active <see cref="Town"/> of the depot's own <see cref="Depot.RegionId"/>.
/// </summary>
public sealed class DataSourceTests(PostgresFixture pg)
{
    private KeelSession Open(Guid tenant, params string[] roles) =>
        KeelSession.Open(pg.Executor, new CurrentUser(Guid.CreateVersion7(), tenant, "u", roles.Length == 0 ? [SampleRoles.Manager] : roles),
            Engine.For(roles.Length == 0 ? [SampleRoles.Manager] : roles), DateTimeOffset.UtcNow);

    private sealed record World(Guid North, Guid South, Guid NorthTown, Guid NorthClosed, Guid SouthTown);

    private async Task<World> SeedAsync(Guid tenant)
    {
        await using var s = Open(tenant);
        var north = s.Create<Region>();
        north.Name = "North";
        var south = s.Create<Region>();
        south.Name = "South";
        Town Town(Region region, string name, bool active = true)
        {
            var t = s.Create<Town>();
            t.Name = name;
            t.RegionId = region.Id;
            t.Active = active;
            return t;
        }
        var world = new World(north.Id, south.Id, Town(north, "Nordby").Id, Town(north, "Closed", active: false).Id, Town(south, "Sudby").Id);
        await s.CommitAsync();
        return world;
    }

    private static async Task<KeelValidationException> Rejected(KeelSession s)
    {
        var ex = await Assert.ThrowsAsync<KeelValidationException>(async () => await s.CommitAsync());
        Assert.Equal([MessageCodes.DataSource], ex.ErrorCodes![Depot.Fields.TownId]);
        return ex;
    }

    [Fact]
    public async Task Create_AcceptsATownOfTheRegion_AndRejectsOthers()
    {
        var tenant = Guid.CreateVersion7();
        var w = await SeedAsync(tenant);
        await using (var s = Open(tenant))
        {
            var ok = s.Create<Depot>();
            ok.Name = "ok";
            ok.RegionId = w.North;
            ok.TownId = w.NorthTown;
            await s.CommitAsync();
        }
        foreach (var (region, town) in new (Guid?, Guid)[] { (w.North, w.SouthTown), (w.North, w.NorthClosed), (null, w.NorthTown) })
        {
            await using var s = Open(tenant);
            var bad = s.Create<Depot>();
            bad.Name = "bad";
            bad.RegionId = region;
            bad.TownId = town;
            var ex = await Rejected(s);
            Assert.DoesNotContain("Sudby", ex.Errors[Depot.Fields.TownId][0]); // the message never names the target object
        }
        await using (var s = Open(tenant))
        {
            var noTown = s.Create<Depot>();
            noTown.Name = "no town";
            noTown.RegionId = w.South;
            await s.CommitAsync(); // a null reference is always allowed
        }
    }

    [Fact]
    public async Task Update_ChangingTheParameter_RevalidatesTheReference()
    {
        var tenant = Guid.CreateVersion7();
        var w = await SeedAsync(tenant);
        Guid id;
        await using (var s = Open(tenant))
        {
            var d = s.Create<Depot>();
            d.Name = "d";
            d.RegionId = w.North;
            d.TownId = w.NorthTown;
            await s.CommitAsync();
            id = d.Id;
        }
        await using (var s = Open(tenant))
        {
            var d = (await s.GetAsync<Depot>(id))!;
            d.RegionId = w.South; // the town (North) is now outside the data source
            await Rejected(s);
        }
        await using (var s = Open(tenant))
        {
            var d = (await s.GetAsync<Depot>(id))!;
            d.RegionId = w.South;
            d.TownId = w.SouthTown;
            await s.CommitAsync();
        }
        await using (var s = Open(tenant))
        {
            var d = (await s.GetAsync<Depot>(id))!;
            d.Name = "renamed"; // neither the reference nor a parameter changed: no probe needed, still valid
            await s.CommitAsync();
        }
    }

    [Fact]
    public async Task TargetCreatedInTheSameUnitOfWork_IsEvaluatedOnItsPendingValues()
    {
        var tenant = Guid.CreateVersion7();
        var w = await SeedAsync(tenant);
        await using (var s = Open(tenant))
        {
            var town = s.Create<Town>();
            town.Name = "New";
            town.RegionId = w.South;
            var d = s.Create<Depot>();
            d.Name = "d";
            d.RegionId = w.South;
            d.TownId = town.Id;
            await s.CommitAsync();
        }
        await using (var s = Open(tenant))
        {
            var d = s.Create<Depot>(); // first object: its errors are keyed by member
            d.Name = "d";
            d.RegionId = w.South;
            var town = s.Create<Town>();
            town.Name = "Wrong region";
            town.RegionId = w.North;
            d.TownId = town.Id;
            await Rejected(s);
        }
    }

    [Fact]
    public async Task UnreadableCriteriaField_FailsClosed_WithTheSameError()
    {
        var tenant = Guid.CreateVersion7();
        var w = await SeedAsync(tenant);
        await using var s = Open(tenant, ProbeRoles.TownBlind);
        var d = s.Create<Depot>();
        d.Name = "d";
        d.RegionId = w.North;
        d.TownId = w.NorthTown; // valid for a manager, but Town.Active is unreadable for this role: no oracle on it
        await Rejected(s);
    }

    [Fact]
    public async Task OtherTenantsTown_IsNeverAllowed()
    {
        var mine = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var w = await SeedAsync(mine);
        var foreign = await SeedAsync(other);
        await using var s = Open(mine);
        var d = s.Create<Depot>();
        d.Name = "d";
        d.RegionId = w.North;
        d.TownId = foreign.NorthTown;
        await Rejected(s);
    }

    [Fact]
    public void Binding_NullParameters_AreFalse_AndValuesBecomeLiterals()
    {
        var member = Depot.Descriptor.FindMember(Depot.Fields.TownId)!;
        Assert.Equal(["RegionId"], member.DataSourceParameters);
        var criteria = DataSourceCriteria.Of(member)!;
        var unbound = DataSourceCriteria.Bind(criteria, _ => null);
        Assert.Equal("""{"and":[{"const":false},{"field":"Active","op":"eq","value":true}]}""", Keel.Runtime.Json.CriteriaJson.ToJson(unbound));
        var region = Guid.CreateVersion7();
        var bound = DataSourceCriteria.Bind(criteria, _ => Operand.Of(region));
        Assert.Contains(region.ToString("D"), Keel.Runtime.Json.CriteriaJson.ToJson(bound));
        Assert.Empty(DataSourceCriteria.Parameters(bound));
    }
}
