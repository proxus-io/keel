using Keel.Runtime.Graph;

namespace Keel.Runtime.Tests;

/// <summary>Relations derived by <see cref="ModelRegistry"/> (defaults, declarations, collisions), the traversal rule
/// (<see cref="GraphRules"/>), the neighbor statement and the engine's limits.</summary>
public sealed class RelationTests
{
    private static RelationDescriptor Relation(string id) => Registry.FindRelation(id) ?? throw new Xunit.Sdk.XunitException($"no relation {id}");

    [Fact]
    public void EveryReference_LinkAndTreeParent_IsARelation_WithDefaultNames()
    {
        var category = Relation(Product.EntityId + ".category");
        Assert.Equal("products", category.InverseName); // the Category.Products collection over the member names the inverse end
        Assert.Equal(RelationStorage.Reference, category.Storage);
        Assert.Equal(RelationCardinality.ManyToOne, category.Cardinality);
        Assert.True(category.IsDefault);

        var tags = Relation(Product.EntityId + ".tags");
        Assert.Equal(RelationStorage.Link, tags.Storage);
        Assert.Equal(RelationCardinality.ManyToMany, tags.Cardinality);
        Assert.Equal("products", tags.InverseName);
        Assert.Equal(Tag.EntityId, tags.TargetEntityId);

        var tree = Relation(Location.EntityId + ".parent");
        Assert.Equal(("children", RelationStorage.Tree, true, true), (tree.InverseName, tree.Storage, tree.Transitive, tree.Containment));

        var movements = Registry.FindRelationEnd(Product.EntityId, "movements")!.Value;
        Assert.False(movements.IsForward);
        Assert.Equal(StockMovement.EntityId, movements.ToEntityId);
        Assert.False(movements.IsSingle);
        Assert.True(Registry.FindRelationEnd(StockMovement.EntityId, "product")!.Value.IsSingle);

        foreach (var e in Registry.Entities)
        {
            var names = Registry.RelationEndsOf(e.Id).Select(x => x.Name).ToList();
            Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        }
    }

    [Fact]
    public void Declarations_NameTheEnds_DefaultsAvoidCollisions_AndExclusionsDisappear()
    {
        var registry = Probe(
            Ref("LineId", "Probe.Line", new RelationDeclaration { Name = "partOf", Inverse = "hasPart", Containment = true }),
            Ref("BackupLineId", "Probe.Line"),
            Ref("SpareLineId", "Probe.Line"),
            Ref("CreatedById", "Probe.Line", new RelationDeclaration { Name = "" }),
            Ref("FeedsId", "Probe.Machine", new RelationDeclaration { Name = "feeds", Inverse = "fedBy", Transitive = true }));
        var partOf = registry.FindRelation("Probe.Machine.partOf")!;
        Assert.Equal(("hasPart", true, false), (partOf.InverseName, partOf.Containment, partOf.IsDefault));
        Assert.Equal("machines", registry.FindRelation("Probe.Machine.backupLine")!.InverseName);
        Assert.Equal("machinesBySpareLine", registry.FindRelation("Probe.Machine.spareLine")!.InverseName);
        Assert.Null(registry.FindRelation("Probe.Machine.createdBy"));
        Assert.True(registry.FindRelation("Probe.Machine.feeds")!.Transitive);
        Assert.Equal(["hasPart", "machines", "machinesBySpareLine"], registry.RelationEndsOf("Probe.Line").Select(e => e.Name));
        Assert.Equal(["partOf", "backupLine", "spareLine", "feeds", "fedBy"], registry.RelationEndsOf("Probe.Machine").Select(e => e.Name));
    }

    [Fact]
    public void DuplicateDeclaredNames_AndNonSelfTransitive_FailStartup()
    {
        var duplicate = Assert.Throws<InvalidOperationException>(() => Probe(
            Ref("LineId", "Probe.Line", new RelationDeclaration { Name = "partOf", Inverse = "parts" }),
            Ref("OtherLineId", "Probe.Line", new RelationDeclaration { Name = "x", Inverse = "parts" })));
        Assert.Contains("'parts'", duplicate.Message);
        var transitive = Assert.Throws<InvalidOperationException>(() => Probe(
            Ref("LineId", "Probe.Line", new RelationDeclaration { Name = "partOf", Transitive = true })));
        Assert.Contains("is transitive", transitive.Message);
    }

    [Fact]
    public void Traversal_NeedsBothEntities_AndTheCarryingMember()
    {
        var category = Relation(Product.EntityId + ".category");
        Assert.True(GraphRules.CanTraverse(As(SampleRoles.Manager), category.End(RelationDirection.Inverse)));
        // SalesRep reads own products (object criteria) and categories: traversable, objects are filtered per hop.
        Assert.True(GraphRules.CanTraverse(As(SampleRoles.SalesRep), category.End(RelationDirection.Forward)));
        Assert.False(GraphRules.CanTraverse(As(SampleRoles.TelemetryOperator), category.End(RelationDirection.Forward)));
        Assert.False(GraphRules.AnyTraversable(Registry, As(SampleRoles.TelemetryOperator)));
        Assert.Empty(GraphRules.Traversable(Registry, As(SampleRoles.SalesRep), Customer.EntityId));
    }

    [Fact]
    public void NeighborStatement_IsTenantBound_ReadSecured_AndCapped()
    {
        var end = Registry.FindRelationEnd(Category.EntityId, "products")!.Value;
        var frontier = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var spec = Postgres.BuildNeighbors(end, frontier, As(SampleRoles.SalesRep), Context, 7);
        Assert.Equal(Tenant, spec.Parameters[0].Value.AsGuid);
        Assert.Contains("row_number() OVER (PARTITION BY", spec.Sql, StringComparison.Ordinal);
        Assert.Contains("g.rn <= 7", spec.Sql, StringComparison.Ordinal);
        Assert.Contains(UserId, spec.Parameters.Select(p => p.Value).Where(v => v.Type == DataType.Guid).Select(v => v.AsGuid)); // owner criteria
        Assert.Equal(14, spec.Limit);

        var blind = Postgres.BuildNeighbors(end, frontier, As(SampleRoles.TelemetryOperator), Context, 7);
        Assert.Contains("FALSE", blind.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain(frontier[0], blind.Parameters.Where(p => p.Value.Type == DataType.Guid).Select(p => p.Value.AsGuid));
    }

    [Fact]
    public async Task Engine_StopsAtTheNodeLimit_AndReportsTruncation()
    {
        var seed = Guid.NewGuid();
        var engine = new GraphEngine(Postgres, As(SampleRoles.Manager), Context, (spec, _) =>
        {
            var rows = new List<TypedValue[]>();
            if (spec.Columns[0].Name != "src")
                rows.Add([TypedValue.Guid(seed), TypedValue.String("Seed")]);
            else if (spec.Parameters.Skip(1).Any(p => p.Value.Type == DataType.Guid && p.Value.AsGuid == seed))
                for (var i = 0; i < 5; i++)
                    rows.Add([TypedValue.Guid(seed), TypedValue.Guid(Guid.NewGuid()), TypedValue.String("n" + i), TypedValue.Int64(10)]);
            return Task.FromResult(rows);
        }, new GraphLimits { MaxNodes = 3, FanOut = 5 });
        var result = await engine.ExpandAsync(Category.EntityId, seed, 2, GraphFilter.All, CancellationToken.None);
        Assert.Equal(3, result.Nodes.Count);
        Assert.Equal(2, result.Edges.Count);
        Assert.True(result.LimitReached);
        var cut = Assert.Single(result.Truncated);
        Assert.Equal((seed, "products", 8L), (cut.Id, cut.Relation, cut.Omitted));
        await Assert.ThrowsAsync<KeelQueryException>(() => engine.ExpandAsync(Category.EntityId, seed, 5, GraphFilter.All, CancellationToken.None));
        await Assert.ThrowsAsync<KeelQueryException>(() =>
            engine.ExpandAsync(Category.EntityId, seed, 1, new GraphFilter(new HashSet<string> { "nope" }), CancellationToken.None));
    }

    private static MemberDescriptor Ref(string name, string target, RelationDeclaration? relation = null) => new()
    {
        Id = "Probe.Machine." + name, Name = name, Column = Naming(name), Index = 0, DataType = DataType.Guid, Caption = name,
        IsNullable = true, ReferenceEntityId = target, Relation = relation,
    };

    private static string Naming(string name) => string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    private static ModelRegistry Probe(params MemberDescriptor[] references)
    {
        static MemberDescriptor Key(string entity) =>
            new() { Id = entity + ".Id", Name = "Id", Column = "id", Index = 0, DataType = DataType.Guid, Caption = "Id", IsKey = true };
        var members = new List<MemberDescriptor> { Key("Probe.Machine") };
        foreach (var r in references)
            members.Add(new MemberDescriptor
            {
                Id = r.Id, Name = r.Name, Column = r.Column, Index = members.Count, DataType = r.DataType, Caption = r.Caption, IsNullable = true,
                ReferenceEntityId = r.ReferenceEntityId, Relation = r.Relation,
            });
        var machine = new EntityDescriptor
        {
            Id = "Probe.Machine", Name = "Machine", Module = "Probe", Schema = "probe", Table = "machine", Caption = "Machine",
            Kind = EntityKind.Entity, KeyIndex = 0, Members = members,
        };
        var line = new EntityDescriptor
        {
            Id = "Probe.Line", Name = "Line", Module = "Probe", Schema = "probe", Table = "line", Caption = "Line", Kind = EntityKind.Entity,
            KeyIndex = 0, Members = [Key("Probe.Line")],
        };
        return new ModelRegistry([new ProbeModule(machine, line)]);
    }

    private sealed class ProbeModule(params EntityDescriptor[] entities) : Keel.Modules.KeelModuleManifest
    {
        public override string Name => "Probe";
        public override IReadOnlyList<EntityDescriptor> Entities => entities;
    }
}
