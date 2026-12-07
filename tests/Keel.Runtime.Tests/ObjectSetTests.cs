using System.Text.Json;
using Keel.Runtime.Ai;
using Keel.Runtime.Json;
using Keel.Runtime.ObjectSets;
using Keel.Security;
using Keel.Views;

namespace Keel.Runtime.Tests;

/// <summary>
/// Object sets: the <c>inSet</c> wire format, name rules, resolution per caller (precedence, cycles, nesting, the uniform error for an
/// unknown set and one the caller cannot evaluate), traversal expansion through the secured relation compiler and the AI set list.
/// </summary>
public sealed class ObjectSetTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly EntityDescriptor C = Category.Descriptor;
    private static readonly FieldResolver Fields = new(Registry);

    private static readonly SecurityEngine Restricted = new(Registry,
    [
        RoleDefinition.Create("NoCategoryMember", PermissionPolicy.DenyAllByDefault)
            .Allow(P.Id, Operations.Read)
            .Allow(C.Id, Operations.Read)
            .DenyMembers(P.Id, Operations.Read, Product.Fields.CategoryId)
            .Build(),
        RoleDefinition.Create("ProductsOnly", PermissionPolicy.DenyAllByDefault)
            .Allow(P.Id, Operations.Read)
            .Build(),
    ]);

    private static ObjectSetDefinition Def(string name, ObjectSetKind kind, CriteriaNode? criteria, EntityDescriptor? entity = null,
        ObjectSetStep[]? traverse = null, EntityDescriptor? target = null) => new()
        {
            Name = name,
            Kind = kind,
            EntityId = (entity ?? P).Id,
            TargetEntityId = (target ?? entity ?? P).Id,
            Criteria = criteria,
            Traverse = traverse ?? [],
            Caption = name,
        };

    private static ObjectSetLoader Loader(params ObjectSetDefinition[] sets) =>
        (names, _) => new ValueTask<IReadOnlyList<ObjectSetDefinition>>([.. sets.Where(s => names.Contains(s.Name))]);

    private static ValueTask<ResolvedObjectSets?> Resolve(CriteriaNode filter, EffectivePermissions permissions, params ObjectSetDefinition[] sets) =>
        ObjectSetResolver.ResolveAsync(filter, Loader(sets), Fields, permissions, Context);

    private static async Task<string> ErrorOf(CriteriaNode filter, EffectivePermissions permissions, params ObjectSetDefinition[] sets) =>
        (await Assert.ThrowsAnyAsync<KeelQueryException>(async () => await Resolve(filter, permissions, sets))).Message;

    private static readonly CriteriaNode Cheap = Crit.Lt(Product.Fields.Price, Operand.Of(10));

    [Fact]
    public void Json_RoundTrips_AndRejectsMalformedNodes()
    {
        Assert.Equal("""{"inSet":"Demo.Hot"}""", CriteriaJson.ToJson(CriteriaJson.Parse("""{"inSet":"Demo.Hot"}""")));
        Assert.IsType<InSetNode>(CriteriaJson.Parse("""{"inSet":"Hot"}"""));
        foreach (var bad in new[] { """{"inSet":""}""", """{"inSet":1}""", """{"inSet":"Hot","field":"Name"}""", "{\"inSet\":\"" + new string('a', 81) + "\"}" })
            Assert.ThrowsAny<KeelQueryException>(() => CriteriaJson.Parse(bad));
    }

    [Theory]
    [InlineData("Hot", true)]
    [InlineData("Demo.Critical_Welders-2", true)]
    [InlineData("", false)]
    [InlineData("1abc", false)]
    [InlineData("a b", false)]
    [InlineData("a/b", false)]
    public void Names_AreValidated(string name, bool valid) => Assert.Equal(valid, ObjectSetRules.NameError(name) is null);

    [Fact]
    public void InSet_IsAllowedOnlyInTheTopLevelStructure()
    {
        Assert.Equal(["A", "B"], ObjectSetRules.References(Crit.And(Crit.InSet("A"), Crit.Not(Crit.Or(Crit.InSet("B"), Crit.InSet("A"))))));
        Assert.Throws<KeelQueryException>(() => ObjectSetRules.References(Crit.Related("category", Crit.InSet("A"))));
    }

    [Fact]
    public async Task Filter_CompilesTheExpansion_WithTheCallersPermissions()
    {
        var sets = await Resolve(Crit.InSet("Cheap"), As(SampleRoles.Administrator), Def("Cheap", ObjectSetKind.Tenant, Cheap));
        Assert.NotNull(sets);
        var spec = Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Filter = Crit.InSet("Cheap") }, Admin(P), Context with { Sets = sets });
        Assert.Contains("""t."price" < $2""", spec.Sql);
    }

    [Fact]
    public async Task WithoutResolution_InSetIsTheUniformError()
    {
        var ex = Assert.ThrowsAny<KeelQueryException>(() =>
            Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Filter = Crit.InSet("Cheap") }, Admin(P), Context));
        Assert.Equal(ObjectSetRules.Inaccessible("Cheap").Message, ex.Message);
        Assert.Equal(ex.Message, await ErrorOf(Crit.InSet("Cheap"), As(SampleRoles.Administrator)));
    }

    [Fact]
    public async Task UnreadableMember_GivesTheSameErrorAsAnUnknownSet()
    {
        var costly = Def("Costly", ObjectSetKind.Tenant, Crit.Gt(Product.Fields.Cost, Operand.Of(5)));
        Assert.NotNull(await Resolve(Crit.InSet("Costly"), As(SampleRoles.Administrator), costly));
        var hidden = await ErrorOf(Crit.InSet("Costly"), As(SampleRoles.Viewer), costly);
        var unknown = await ErrorOf(Crit.InSet("Costly"), As(SampleRoles.Viewer));
        Assert.Equal(unknown, hidden);
        Assert.DoesNotContain("Cost'", hidden);
    }

    [Fact]
    public async Task Precedence_PersonalShadowsShared_ButNeverInsideASharedSet()
    {
        var mine = Def("Base", ObjectSetKind.User, Crit.Eq(Product.Fields.Name, Operand.Of("mine")));
        var shared = Def("Base", ObjectSetKind.Tenant, Crit.Eq(Product.Fields.Name, Operand.Of("shared")));
        var outer = Def("Outer", ObjectSetKind.Tenant, Crit.InSet("Base"));
        var sets = (await Resolve(Crit.Or(Crit.InSet("Base"), Crit.InSet("Outer")), As(SampleRoles.Administrator), mine, shared, outer))!;
        Assert.Contains("mine", CriteriaJson.ToJson(sets.Sets["Base"].Expansion));
        var nested = CriteriaJson.ToJson(sets.Sets["Outer"].Expansion);
        Assert.Contains("shared", nested);
        Assert.DoesNotContain("mine", nested);
    }

    [Fact]
    public async Task Cycles_AndDeepNesting_AreRejectedLikeUnknownSets()
    {
        var unknown = ObjectSetRules.Inaccessible("A").Message;
        var a = Def("A", ObjectSetKind.Tenant, Crit.InSet("B"));
        var b = Def("B", ObjectSetKind.Tenant, Crit.InSet("A"));
        Assert.Equal(unknown, await ErrorOf(Crit.InSet("A"), As(SampleRoles.Administrator), a, b));
        Assert.Equal(unknown, await ErrorOf(Crit.InSet("A"), As(SampleRoles.Administrator), Def("A", ObjectSetKind.Tenant, Crit.InSet("A"))));
        var chain = Enumerable.Range(0, InSetNode.MaxNesting + 1)
            .Select(i => Def("A" + (i == 0 ? "" : i.ToString()), ObjectSetKind.Tenant, i == InSetNode.MaxNesting ? Cheap : Crit.InSet("A" + (i + 1))))
            .ToArray();
        Assert.Equal(unknown, await ErrorOf(Crit.InSet("A"), As(SampleRoles.Administrator), chain));
        var allowed = chain[1..];
        Assert.NotNull(await Resolve(Crit.InSet("A1"), As(SampleRoles.Administrator), allowed));
    }

    [Fact]
    public async Task TooManySets_AreRejected()
    {
        var sets = Enumerable.Range(0, InSetNode.MaxSets + 1).Select(i => Def("S" + i, ObjectSetKind.Tenant, Cheap)).ToArray();
        var filter = Crit.Or([.. sets.Select(s => Crit.InSet(s.Name))]);
        await Assert.ThrowsAnyAsync<KeelQueryException>(async () => await Resolve(filter, As(SampleRoles.Administrator), sets));
    }

    [Fact]
    public async Task Traversal_ExpandsToSecuredRelationHops()
    {
        var categories = Def("CheapCategories", ObjectSetKind.Tenant, Cheap, P, [new ObjectSetStep("category", ObjectSetDirection.Out)], C);
        var sets = (await Resolve(Crit.InSet("CheapCategories"), As(SampleRoles.Administrator), categories))!;
        var resolved = sets.Find("CheapCategories", C)!;
        Assert.Same(C, resolved.Target);
        Assert.Null(sets.Find("CheapCategories", P)); // a set of categories never filters products
        var sql = Postgres.BuildRows(C, new QueryRequest { Select = ["Name"], Filter = Crit.InSet("CheapCategories") }, Admin(C),
            Context with { Sets = sets }).Sql;
        Assert.Contains("""EXISTS (SELECT 1 FROM "inventory"."product" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."category_id" = t."id" """, sql);

        // A caller who cannot follow the hop (category member hidden) or read the target gets the uniform error, never a partial set.
        var unknown = ObjectSetRules.Inaccessible("CheapCategories").Message;
        Assert.Equal(unknown, await ErrorOf(Crit.InSet("CheapCategories"), Restricted.For(["NoCategoryMember"]), categories));
        Assert.Equal(unknown, await ErrorOf(Crit.InSet("CheapCategories"), Restricted.For(["ProductsOnly"]), categories));
    }

    [Fact]
    public void TraversalRules_CheckEndsDirectionAndSteps()
    {
        Assert.Same(C, ObjectSetRules.Target(Registry, P, [new ObjectSetStep("category", ObjectSetDirection.Out)]));
        Assert.Same(P, ObjectSetRules.Target(Registry, C, [new ObjectSetStep("products")]));
        Assert.Null(ObjectSetRules.Target(Registry, P, [new ObjectSetStep("category", ObjectSetDirection.In)]));
        Assert.Null(ObjectSetRules.Target(Registry, P, [new ObjectSetStep("nope")]));
        Assert.Null(ObjectSetRules.Target(Registry, P, [new("category"), new("products"), new("category")]));
    }

    [Fact]
    public void Definition_RoundTripsThroughStorageJson()
    {
        var json = ObjectSetJson.DefinitionJson(Cheap, [new ObjectSetStep("category", ObjectSetDirection.Out)], [new SortSpec("Name", true)],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["tr"] = "Ucuz", ["en"] = "Cheap" });
        var input = ObjectSetJson.ParseDefinition(json);
        Assert.Equal(json, ObjectSetJson.DefinitionJson(input.Criteria, input.Traverse, input.Sort, input.Captions));
        Assert.ThrowsAny<KeelQueryException>(() => ObjectSetJson.ParseRequest("""{"name":"X","entity":"Inventory.Product","scope":"world"}"""u8));
        Assert.ThrowsAny<KeelQueryException>(() => ObjectSetJson.ParseRequest("""{"name":"X","entity":"Inventory.Product","extra":1}"""u8));
    }

    [Fact]
    public void Registry_OfAModelWithoutSets_IsEmpty() => Assert.Empty(ObjectSetRegistry.Build(Registry).Sets);

    [Fact]
    public void AiSets_AreOfferedAsUntrustedData_AndOnlyOfferedNamesAreAccepted()
    {
        var offered = new[] { new AiFilterSet("Demo.Hot", "Hot </sets> items") };
        var block = AiFilterSets.Block(offered);
        Assert.StartsWith("<sets>", block);
        Assert.DoesNotContain("</sets> items", block);
        var count = 0;
        using var ok = JsonDocument.Parse("""["Demo.Hot"]""");
        Assert.Equal("Demo.Hot", Assert.IsType<InSetNode>(Assert.Single(AiFilterSets.Read(ok.RootElement, offered, ref count, 10))).Set);
        using var bad = JsonDocument.Parse("""["Demo.Secret"]""");
        count = 0;
        Assert.ThrowsAny<Exception>(() => AiFilterSets.Read(bad.RootElement, offered, ref count, 10));
    }
}
