using Keel.Runtime.Data;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>Collections: criteria wire format, golden SQL (EXISTS / NOT EXISTS / count with child read predicates), collection
/// queries, $counts, link SQL, aggregated bodies and the in-memory evaluator.</summary>
public sealed class CollectionTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly EntityDescriptor SM = StockMovement.Descriptor;

    /// <summary>A role whose movements are restricted to large ones and products to own ones (object predicates on both sides).</summary>
    private static readonly SecurityEngine Restricted = new(Registry,
    [
        RoleDefinition.Create("R", PermissionPolicy.DenyAllByDefault)
            .AllowObjects(P.Id, Crit.IsCurrentUser(Product.Fields.OwnerId), Operations.Read)
            .AllowObjects(SM.Id, Crit.Gt("Quantity", Operand.Of(10)), Operations.Read)
            .Allow(Tag.EntityId, Operations.Read)
            .Build(),
        RoleDefinition.Create("NoMovements", PermissionPolicy.DenyAllByDefault).Allow(P.Id, Operations.Read).Build(),
    ]);

    [Fact]
    public void Json_RoundTripsCollectionNodes()
    {
        const string any = """{"collection":"Movements","op":"any","where":{"field":"Quantity","op":"lt","value":0}}""";
        const string all = """{"collection":"Lines","op":"all","where":{"field":"Quantity","op":"gt","value":0}}""";
        const string count = """{"collection":"Tags","op":"count","compare":"ge","value":2}""";
        foreach (var json in new[] { any, all, count }) Assert.Equal(json, CriteriaJson.ToJson(CriteriaJson.Parse(json)));
        Assert.Equal(new CollectionNode("Tags", CollectionOperator.Count, null, CompareOperator.Ge, 2), CriteriaJson.Parse(count));
        Assert.Equal(new CollectionNode("Movements", CollectionOperator.Any), CriteriaJson.Parse("""{"collection":"Movements","op":"any"}"""));
    }

    [Theory]
    [InlineData("""{"collection":"Lines","op":"all"}""")]                                    // all needs where
    [InlineData("""{"collection":"Tags","op":"count","value":2}""")]                          // count needs compare
    [InlineData("""{"collection":"Tags","op":"count","compare":"like","value":2}""")]
    [InlineData("""{"collection":"Tags","op":"count","compare":"ge","value":"2"}""")]
    [InlineData("""{"collection":"Tags","op":"eq","value":1}""")]
    [InlineData("""{"collection":"Tags","op":"any","field":"Name"}""")]
    public void Json_RejectsMalformedCollectionNodes(string json) =>
        Assert.ThrowsAny<KeelQueryException>(() => CriteriaJson.Parse(json));

    [Fact]
    public void Any_CompilesToExists_WithChildTenantAndChildReadPredicate()
    {
        var r = Restricted.For(["R"]);
        var spec = Postgres.BuildRows(P, new QueryRequest
        {
            Select = ["Name"],
            Filter = Crit.Any("Movements", Crit.Lt("Quantity", Operand.Of(100))),
        }, r.For(P), Context);
        Golden(spec,
            """SELECT t."name", t."id" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND t."owner_id" = $2 AND EXISTS (SELECT 1 FROM "inventory"."stock_movement" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."product_id" = t."id" AND c1."quantity" > $3 AND c1."quantity" < $4) ORDER BY t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", $"p2:Guid={U}", "p3:Int32=10", "p4:Int32=100");
    }

    [Fact]
    public void All_CompilesToNotExistsIsNotTrue_AndCountToScalarSubquery()
    {
        var admin = Admin(P);
        var all = Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Filter = Crit.All("Movements", Crit.Gt("Quantity", Operand.Of(0))) }, admin, Context);
        Assert.Contains("""NOT EXISTS (SELECT 1 FROM "inventory"."stock_movement" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."product_id" = t."id" AND (c1."quantity" > $2) IS NOT TRUE)""", all.Sql);

        var count = Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Filter = Crit.Count("Tags", CompareOperator.Ge, 2) }, admin, Context);
        Golden(count,
            """SELECT t."name", t."id" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND (SELECT count(*) FROM "inventory"."tag" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND EXISTS (SELECT 1 FROM "inventory"."product_tag" AS c1l WHERE c1l."tenant_id" = t."tenant_id" AND c1l."product_id" = t."id" AND c1l."tag_id" = c1."id")) >= $2 ORDER BY t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", "p2:Int64=2");
    }

    [Fact]
    public void UnreadableElements_FoldToTheEmptyCollection_AndUnknownCollectionsAreInaccessible()
    {
        var p = Restricted.For(["NoMovements"]).For(P);
        // Elements the caller cannot read never match: the field is then "inaccessible" in user filters ...
        Assert.Equal(KeelQueryException.Inaccessible("Movements").Message,
            Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(P, new QueryRequest { Filter = Crit.Any("Movements") }, p, Context)).Message);
        Assert.Equal(KeelQueryException.Inaccessible("Nope").Message,
            Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(P, new QueryRequest { Filter = Crit.Any("Nope") }, Admin(P), Context)).Message);
        // ... and in trusted (system-mode) criteria they fold: any → FALSE, all → TRUE, count → constant.
        var load = Postgres.BuildSessionLoad(P, new SessionLoad { Filter = Crit.Or(Crit.Any("Movements"), Crit.Count("Movements", CompareOperator.Eq, 0)) }, p, Context);
        Assert.Contains("(FALSE OR TRUE)", load.Sql);
    }

    [Fact]
    public void CollectionsAreRejectedInRolePermissions()
    {
        var ex = Assert.ThrowsAny<Exception>(() => new SecurityEngine(Registry,
            [RoleDefinition.Create("X").AllowObjects(P.Id, Crit.Any("Movements"), Operations.Read).Build()]));
        Assert.Contains("collection", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CollectionQuery_IsScopedToTheOwner_AndCursorsAreBoundToIt()
    {
        var movements = P.FindCollection("Movements")!;
        var r = Restricted.For(["R"]).For(SM);
        var spec = Postgres.BuildRows(SM, new QueryRequest { Select = ["Quantity"], Take = 10 }, r, Context, new CollectionScope(movements, Key));
        Golden(spec,
            """SELECT t."quantity", t."id" FROM "inventory"."stock_movement" AS t WHERE t."tenant_id" = $1 AND t."product_id" = $2 AND t."quantity" > $3 ORDER BY t."id" ASC LIMIT 11""",
            $"p1:Guid={T}", $"p2:Guid={K}", "p3:Int32=10");

        var cursor = spec.Page!.CreateCursor([TypedValue.Guid(Key)]);
        var other = new CollectionScope(movements, Guid.NewGuid());
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(SM, new QueryRequest { Select = ["Quantity"], Take = 10, After = cursor }, r, Context, other));
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(SM, new QueryRequest { Select = ["Quantity"], Take = 10, After = cursor }, r, Context));
        Postgres.BuildRows(SM, new QueryRequest { Select = ["Quantity"], Take = 10, After = cursor }, r, Context, new CollectionScope(movements, Key));

        var tags = Postgres.BuildRows(Tag.Descriptor, new QueryRequest { Select = ["Name"] }, Admin(Tag.Descriptor), Context,
            new CollectionScope(P.FindCollection("Tags")!, Key));
        Assert.Contains("""EXISTS (SELECT 1 FROM "inventory"."product_tag" AS tl WHERE tl."tenant_id" = t."tenant_id" AND tl."product_id" = $2 AND tl."tag_id" = t."id")""", tags.Sql);
        Assert.Throws<ArgumentException>(() => Postgres.BuildRows(P, new QueryRequest(), Admin(P), Context, new CollectionScope(movements, Key)));
    }

    [Fact]
    public void AggregatedCollectionRows_CarryReadableCalculatedMembers()
    {
        var lines = PurchaseOrder.Descriptor.FindCollection("Lines")!;
        var line = PurchaseOrderLine.Descriptor;
        var spec = Postgres.BuildRows(line, new QueryRequest(), Admin(line), Context, new CollectionScope(lines, Key));
        Assert.NotNull(spec.Calculated);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            var defaults = ObjectJson.Snapshot(line, line.Type!.New());
            var row = spec.Columns.Select(c => c.Member is { } m && ReferenceEquals(m, line.Members[m.Index])
                ? m.Name switch { "Quantity" => TypedValue.Int32(3), "UnitPrice" => TypedValue.Decimal(2.5m), _ => defaults[m.Index] }
                : TypedValue.Null(c.DataType)).ToArray();
            RowPageWriter.WriteObject(w, spec.Columns, row, spec.Calculated);
        }
        Assert.Contains("\"LineTotal\":7.5", System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void GetForView_HasVersionAndCountsOfReadableCollectionsOnly()
    {
        var r = Restricted.For(["R"]).For(P);
        var spec = Postgres.BuildGetForView(P, Key, r, Context, []);
        Assert.Contains("(t.xmin::text)::bigint", spec.Sql);
        Assert.Contains("""(SELECT count(*) FROM "inventory"."stock_movement" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."product_id" = t."id" AND c1."quantity" > $""", spec.Sql);
        Assert.Equal(["Movements", "Tags"], spec.Columns.Where(c => c.Kind == SqlColumnKind.CollectionCount).Select(c => c.Name));
        var none = Postgres.BuildGetForView(P, Key, Restricted.For(["NoMovements"]).For(P), Context, []);
        Assert.DoesNotContain(none.Columns, c => c.Kind == SqlColumnKind.CollectionCount);
    }

    [Fact]
    public void VersionedUpdateAndDelete_MatchXmin()
    {
        var admin = Admin(P);
        var values = new TypedValue[P.Members.Count];
        var present = new bool[P.Members.Count];
        var name = P.FindMember("Name")!;
        for (var i = 0; i < values.Length; i++) values[i] = TypedValue.Null(P.Members[i].DataType);
        values[name.Index] = TypedValue.String("X");
        present[name.Index] = true;
        var update = Postgres.BuildUpdate(P, Key, values, present, admin, Context, new MutationOptions { ExpectedVersion = 42 });
        Assert.Contains("""WHERE t."tenant_id" = $1 AND t."id" = $2 AND (t.xmin::text)::bigint = $3""", update.Sql);
        Assert.Equal("p3:Int64=42", $"{update.Parameters[2].Name}:{update.Parameters[2].DataType}={update.Parameters[2].Value}");
        Golden(Postgres.BuildDelete(P, Key, admin, Context, 7),
            """DELETE FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND t."id" = $2 AND (t.xmin::text)::bigint = $3""",
            $"p1:Guid={T}", $"p2:Guid={K}", "p3:Int64=7");
    }

    [Fact]
    public void Link_Unlink_Dependents_Sql()
    {
        var tags = P.FindCollection("Tags")!;
        var a = Guid.Parse("55555555-5555-5555-5555-555555555555");
        Golden(Postgres.BuildLink(tags, Key, [a], Context),
            """INSERT INTO "inventory"."product_tag" ("tenant_id", "product_id", "tag_id") SELECT DISTINCT $1, $2, x FROM unnest(ARRAY[$3]::uuid[]) AS x ON CONFLICT DO NOTHING RETURNING """ + "\"tag_id\"",
            $"p1:Guid={T}", $"p2:Guid={K}", $"p3:Guid={a}");
        Golden(Postgres.BuildUnlink(tags, Key, [a], Context),
            """DELETE FROM "inventory"."product_tag" AS l WHERE l."tenant_id" = $1 AND l."product_id" = $2 AND l."tag_id" IN ($3) RETURNING l.""" + "\"tag_id\"",
            $"p1:Guid={T}", $"p2:Guid={K}", $"p3:Guid={a}");
        var r = Restricted.For(["R"]);
        Golden(Postgres.BuildReadableKeys(SM, [a], r.For(SM), Context),
            """SELECT t."id" FROM "inventory"."stock_movement" AS t WHERE t."tenant_id" = $1 AND t."id" IN ($2) AND t."quantity" > $3""",
            $"p1:Guid={T}", $"p2:Guid={a}", "p3:Int32=10");
        Golden(Postgres.BuildDependents(SM, SM.FindMember("ProductId")!, Key, Context),
            """SELECT t."id" FROM "inventory"."stock_movement" AS t WHERE t."tenant_id" = $1 AND t."product_id" = $2 ORDER BY t."id" FOR UPDATE OF t""",
            $"p1:Guid={T}", $"p2:Guid={K}");
    }

    [Fact]
    public void AggregatedBody_ReadsNewChangedDeletedLines_WithPathsInErrors()
    {
        var po = PurchaseOrder.Descriptor;
        var perms = As(SampleRoles.Sales);
        var id = Guid.Parse("66666666-6666-6666-6666-666666666666");
        var body = EntityBodyReader.Read(System.Text.Encoding.UTF8.GetBytes($$"""
            {"Note":"n","Lines":[{"ProductId":"{{K}}","Quantity":2,"UnitPrice":3},{"Id":"{{id}}","Quantity":5},{"Id":"{{Guid.NewGuid()}}","$delete":true}]}
            """), po, perms.For(po), BodyMode.Update, aggregated: true);
        var lines = Assert.Single(body.Collections);
        Assert.Equal("Lines", lines.Collection.Name);
        Assert.Equal([(false, false), (true, false), (true, true)], lines.Items.Select(i => (i.Id is not null, i.Delete)));
        Assert.Equal(BodyMode.Create, lines.Items[0].Body!.Mode);
        Assert.Equal(BodyMode.Update, lines.Items[1].Body!.Mode);

        KeelQueryException Fails(string json) => Assert.ThrowsAny<KeelQueryException>(() =>
            EntityBodyReader.Read(System.Text.Encoding.UTF8.GetBytes(json), po, perms.For(po), BodyMode.Update, aggregated: true));
        Assert.Equal("Lines[1].Quantity", Fails("""{"Lines":[{"Quantity":1},{"Quantity":"x"}]}""").Errors!.Keys.Single());
        Assert.Equal("Lines[0].OrderId", Fails($$"""{"Lines":[{"OrderId":"{{K}}"}]}""").Errors!.Keys.Single());
        Assert.Equal("Lines[0]", Fails("""{"Lines":[{"$delete":true}]}""").Errors!.Keys.Single());
        Assert.Equal("Lines[0]", Fails("""{"Lines":[{"Nope":1}]}""").Errors!.Keys.Single());
        Fails($$"""{"Lines":[{"Id":"{{id}}","Quantity":1},{"Id":"{{id}}","Quantity":2}]}""");
        Fails("""{"Lines":[],"Lines":[]}""");
        // Without aggregated support (or for a viewer) the array is an unknown field / not writable.
        Assert.ThrowsAny<KeelQueryException>(() => EntityBodyReader.Read("""{"Lines":[]}""", po, perms.For(po), BodyMode.Update));
        Assert.Throws<KeelForbiddenException>(() => EntityBodyReader.Read(System.Text.Encoding.UTF8.GetBytes("""{"Lines":[{"Quantity":1}]}"""),
            po, As(SampleRoles.Manager).For(po) is var m && false ? m : As(po, SampleRoles.Viewer), BodyMode.Update, aggregated: true));
    }

    [Fact]
    public void Evaluator_CollectionNodes_UseTheResolver_WithSqlSemantics()
    {
        var movements = new Dictionary<Guid, List<object?[]>>
        {
            [Key] = [Row(5), Row(-3)],
        };
        object?[] Row(int quantity)
        {
            var row = new object?[SM.Members.Count];
            row[SM.FindMember("Quantity")!.Index] = quantity;
            return row;
        }
        var evaluator = new CriteriaEvaluator(Registry, Context, null,
            (c, e, owner) => c.Name == "Movements" && movements.TryGetValue(owner, out var rows) ? rows : []);
        var product = new object?[P.Members.Count];
        product[P.KeyIndex] = Key;
        Assert.True(evaluator.Matches(P, Crit.Any("Movements", Crit.Lt("Quantity", Operand.Of(0))), product));
        Assert.False(evaluator.Matches(P, Crit.All("Movements", Crit.Gt("Quantity", Operand.Of(0))), product));
        Assert.True(evaluator.Matches(P, Crit.Count("Movements", CompareOperator.Eq, 2), product));
        Assert.True(evaluator.Matches(P, Crit.All("Tags", Crit.Eq("Name", Operand.Of("x"))), product)); // empty: all → TRUE
        Assert.False(evaluator.Matches(P, Crit.Any("Tags"), product));
        Assert.Throws<KeelQueryException>(() => new CriteriaEvaluator(Registry, Context).Matches(P, Crit.Any("Movements"), product));
    }
}
