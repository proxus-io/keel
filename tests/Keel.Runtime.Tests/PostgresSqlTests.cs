using Keel.Runtime.Data;
using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>Golden SQL for PostgreSQL: rows, keyset, groups, lookup, get, insert, update, delete.</summary>
public sealed class PostgresSqlTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private const string ProductFrom = """ FROM "inventory"."product" AS t LEFT JOIN "inventory"."category" AS j1 ON j1."tenant_id" = t."tenant_id" AND j1."id" = t."category_id" """;
    private const string SalesColumns = """SELECT t."id", t."name", t."sku", t."price", t."stock", t."status", t."category_id", j1."name", t."owner_id", t."released_on", t."attributes", t."updated_at", t."supplier_notes", t."photo_id" """;

    [Fact]
    public void Rows_Admin_DefaultProjection()
    {
        var spec = Postgres.BuildRows(P, new QueryRequest(), Admin(P), Context);
        Golden(spec,
            """SELECT t."id", t."name", t."sku", t."price", t."cost", t."stock", t."status", t."category_id", j1."name", t."owner_id", t."released_on", t."attributes", t."updated_at", t."supplier_notes", t."photo_id" """.TrimEnd()
            + ProductFrom + """WHERE t."tenant_id" = $1 ORDER BY t."id" ASC LIMIT 101""",
            $"p1:Guid={T}");
        Assert.Equal("Id:Guid, Name:String, Sku:String, Price:Decimal, Cost:Decimal, Stock:Int32, Status:Enum, CategoryId:Guid, Category.Name:String, OwnerId:Guid, ReleasedOn:Date, Attributes:Json, UpdatedAt:DateTime, SupplierNotes:String, PhotoId:Guid",
            Columns(spec));
        Assert.Equal((101, 100), (spec.Limit, spec.Page!.Take));
        Assert.Equal([0], spec.Page.CursorColumns);
    }

    [Fact]
    public void Rows_Sales_FilterSortEscaping_CostNeverProjected()
    {
        var spec = Postgres.BuildRows(P, new QueryRequest
        {
            Filter = Crit.And(Crit.Contains("Name", "a%b_c\\"), Crit.Gt("Price", Operand.Of(10m)), Crit.In("Status", Operand.Of("Active"), Operand.Of(2))),
            Sort = [new("Category.Name", true), new("Price")],
            Take = 50,
        }, As(P, SampleRoles.Sales), Context);
        Golden(spec,
            SalesColumns.TrimEnd() + ProductFrom
            + """WHERE t."tenant_id" = $1 AND (lower(t."name" COLLATE "pg_c_utf8") LIKE lower($2 COLLATE "pg_c_utf8") AND t."price" > $3 AND t."status" IN ($4, $5)) ORDER BY j1."name" DESC NULLS LAST, t."price" ASC, t."id" ASC LIMIT 51""",
            $"p1:Guid={T}", @"p2:String=%a\%b\_c\\%", "p3:Decimal=10", "p4:Enum=1", "p5:Enum=2");
        Assert.DoesNotContain("cost", spec.Sql);
        Assert.Equal([7, 3, 0], spec.Page!.CursorColumns);
    }

    [Fact]
    public void Rows_Keyset_DescNullsLast_AndNullCursorValue()
    {
        var sales = As(P, SampleRoles.Sales);
        var request = new QueryRequest { Sort = [new("Category.Name", true)] };
        var page = Postgres.BuildRows(P, request, sales, Context).Page!;

        var after = Postgres.BuildRows(P, new QueryRequest { Sort = request.Sort, After = page.CreateCursor([TypedValue.String("Tools"), TypedValue.Guid(Key)]) }, sales, Context);
        Golden(after,
            SalesColumns.TrimEnd() + ProductFrom
            + """WHERE t."tenant_id" = $1 AND ((j1."name" < $2 OR j1."name" IS NULL) OR (j1."name" = $2 AND t."id" > $3)) ORDER BY j1."name" DESC NULLS LAST, t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", "p2:String=Tools", $"p3:Guid={K}");

        var afterNull = Postgres.BuildRows(P, new QueryRequest { Sort = request.Sort, After = page.CreateCursor([TypedValue.Null(DataType.String), TypedValue.Guid(Key)]) }, sales, Context);
        Golden(afterNull,
            SalesColumns.TrimEnd() + ProductFrom
            + """WHERE t."tenant_id" = $1 AND (j1."name" IS NULL AND t."id" > $2) ORDER BY j1."name" DESC NULLS LAST, t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", $"p2:Guid={K}");

        // Ascending nullable key; sort key not selected ⇒ internal column.
        var asc = Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Sort = [new("ReleasedOn")] }, sales, Context);
        Assert.Equal("Name:String, ReleasedOn*:Date, Id*:Guid", Columns(asc));
        var ascAfter = Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Sort = [new("ReleasedOn")],
            After = asc.Page!.CreateCursor(["x", new DateOnly(2026, 1, 2), Key]) }, sales, Context);
        Golden(ascAfter,
            """SELECT t."name", t."released_on", t."id" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND ((t."released_on" > $2 OR t."released_on" IS NULL) OR (t."released_on" = $2 AND t."id" > $3)) ORDER BY t."released_on" ASC NULLS LAST, t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", "p2:Date=2026-01-02", $"p3:Guid={K}");
    }

    [Fact]
    public void Rows_ReadPredicate_And_TargetReadPredicateInJoin()
    {
        var engine = new SecurityEngine(Registry,
        [
            RoleDefinition.Create("Clerk").Allow(StockMovement.EntityId, Operations.Read)
                .AllowObjects(StockMovement.EntityId, Crit.Eq("Product.OwnerId", Operand.Var(CriteriaVariables.CurrentUserId)), Operations.Write)
                .AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.OwnerId), Operations.Read)
                .AllowObjects(Warehouse.EntityId, Crit.Eq(Warehouse.Fields.City, Operand.Of("Izmir")), Operations.Read).Build(),
        ]);
        var sm = StockMovement.Descriptor;
        var perms = engine.For(["Clerk"]).For(sm);
        var rows = Postgres.BuildRows(sm, new QueryRequest { Filter = Crit.StartsWith("Product.Name", "Dr") }, perms, Context);
        Golden(rows,
            """SELECT t."id", t."product_id", j1."name", t."warehouse_id", j2."name", t."quantity", t."moved_at", t."note" FROM "inventory"."stock_movement" AS t """
            + """LEFT JOIN "inventory"."product" AS j1 ON j1."tenant_id" = t."tenant_id" AND j1."id" = t."product_id" AND j1."owner_id" = $2 """
            + """LEFT JOIN "inventory"."warehouse" AS j2 ON j2."tenant_id" = t."tenant_id" AND j2."id" = t."warehouse_id" AND j2."city" = $3 """
            + """WHERE t."tenant_id" = $1 AND lower(j1."name" COLLATE "pg_c_utf8") LIKE lower($4 COLLATE "pg_c_utf8") ORDER BY t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", $"p2:Guid={U}", "p3:String=Izmir", "p4:String=Dr%");

        // Object read predicate of the root entity.
        var product = engine.For(["Clerk"]).For(P);
        var own = Postgres.BuildRows(P, new QueryRequest { Select = ["Name"] }, product, Context);
        Golden(own,
            """SELECT t."name", t."id" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND t."owner_id" = $2 ORDER BY t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", $"p2:Guid={U}");

        // Update guarded by a reference-path write predicate ⇒ EXISTS form with a TRUSTED join (no target read predicate: permission
        // predicates are evaluated over true data, security review core-1).
        var body = EntityBodyReader.Read("""{"quantity":5}""", sm, perms, BodyMode.Update);
        Golden(Postgres.BuildUpdate(body, Key, perms, Context),
            """UPDATE "inventory"."stock_movement" AS u SET "quantity" = $4 WHERE u."tenant_id" = $1 AND u."id" = $2 AND EXISTS (SELECT 1 FROM "inventory"."stock_movement" AS t LEFT JOIN "inventory"."product" AS j1 ON j1."tenant_id" = t."tenant_id" AND j1."id" = t."product_id" WHERE t."tenant_id" = u."tenant_id" AND t."id" = u."id" AND j1."owner_id" = $3) RETURNING u."id", u."product_id", u."warehouse_id", u."quantity", u."moved_at", u."note", (u.xmin::text)::bigint""",
            $"p1:Guid={T}", $"p2:Guid={K}", $"p3:Guid={U}", "p4:Int32=5");
    }

    [Fact]
    public void Take_IsClamped()
    {
        Assert.Equal(2, Postgres.BuildRows(P, new QueryRequest { Take = 0 }, Admin(P), Context).Limit);
        Assert.Equal(1001, Postgres.BuildRows(P, new QueryRequest { Take = 50_000 }, Admin(P), Context).Limit);
    }

    [Fact]
    public void Groups_WithAggregates_ReadPredicateBeforeGrouping()
    {
        var spec = Postgres.BuildGroups(P, new QueryRequest
        {
            GroupBy = "Category.Name",
            Aggregates = [new("Price", AggregateFunction.Sum), new("Stock", AggregateFunction.Avg), new("Price", AggregateFunction.Max), new("Price", AggregateFunction.Sum)],
            Filter = Crit.Eq("Status", Operand.Of("Active")),
            Sort = [new("Category.Name", true)],
        }, As(P, SampleRoles.Sales), Context);
        Golden(spec,
            """SELECT j1."name", count(*), sum(t."price"), avg(t."stock"), max(t."price")""" + ProductFrom
            + """WHERE t."tenant_id" = $1 AND t."status" = $2 GROUP BY j1."name" ORDER BY j1."name" DESC NULLS LAST LIMIT 1001""",
            $"p1:Guid={T}", "p2:Enum=1");
        Assert.Equal("Category.Name:String, count:Int64, Sum(Price):Decimal, Avg(Stock):Decimal, Max(Price):Decimal", Columns(spec));

        var engine = new SecurityEngine(Registry, [RoleDefinition.Create("Own").AllowObjects(Product.EntityId, Crit.IsCurrentUser("OwnerId"), Operations.Read).Build()]);
        var totals = Postgres.BuildGroups(P, new QueryRequest { Aggregates = [new("Stock", AggregateFunction.Sum)] }, engine.For(["Own"]).For(P), Context);
        Golden(totals,
            """SELECT count(*), sum(t."stock") FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND t."owner_id" = $2""",
            $"p1:Guid={T}", $"p2:Guid={U}");
        Assert.Null(totals.Limit);
    }

    [Fact]
    public void Groups_Rejections()
    {
        var sales = As(P, SampleRoles.Sales);
        Assert.Throws<KeelQueryException>(() => Postgres.BuildGroups(P, new QueryRequest { GroupBy = "Status", After = "x" }, sales, Context));
        Assert.Throws<KeelQueryException>(() => Postgres.BuildGroups(P, new QueryRequest { GroupBy = "Status", Sort = [new("Name")] }, sales, Context));
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(P, new QueryRequest { GroupBy = "Status" }, sales, Context));
    }

    [Fact]
    public void Lookup()
    {
        Golden(Postgres.BuildLookup(P, "Dr_ill", 500, As(P, SampleRoles.Sales), Context),
            """SELECT t."id", t."name" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND lower(t."name" COLLATE "pg_c_utf8") LIKE lower($2 COLLATE "pg_c_utf8") ORDER BY t."name" ASC, t."id" ASC LIMIT 50""",
            $"p1:Guid={T}", @"p2:String=%Dr\_ill%");
        Golden(Postgres.BuildLookup(StockMovement.Descriptor, "2026", 10, Admin(StockMovement.Descriptor), Context),
            """SELECT t."id", t."moved_at" FROM "inventory"."stock_movement" AS t WHERE t."tenant_id" = $1 AND lower(CAST(t."moved_at" AS text) COLLATE "pg_c_utf8") LIKE lower($2 COLLATE "pg_c_utf8") ORDER BY t."moved_at" ASC, t."id" ASC LIMIT 10""",
            $"p1:Guid={T}", "p2:String=%2026%");
        Golden(Postgres.BuildLookup(Category.Descriptor, null, 0, As(Category.Descriptor, SampleRoles.Sales), Context),
            """SELECT t."id", t."name" FROM "inventory"."category" AS t WHERE t."tenant_id" = $1 ORDER BY t."name" ASC, t."id" ASC LIMIT 1""",
            $"p1:Guid={T}");
        Assert.Throws<KeelForbiddenException>(() => Postgres.BuildLookup(Device.Descriptor, null, 10, As(Device.Descriptor, SampleRoles.Sales), Context));
    }

    [Fact]
    public void GetById()
    {
        // Viewer cannot write or delete at all: the capability columns are constant FALSE.
        var viewer = Postgres.BuildGetById(P, Key, As(P, SampleRoles.Viewer), Context);
        Golden(viewer, SalesColumns.TrimEnd() + ", FALSE, FALSE, (t.xmin::text)::bigint" + ProductFrom + """WHERE t."tenant_id" = $1 AND t."id" = $2""",
            $"p1:Guid={T}", $"p2:Guid={K}");
        Assert.EndsWith("$canWrite:Boolean, $canDelete:Boolean, $version*:Int64", Columns(viewer));
    }

    [Fact]
    public void GetById_CapabilityColumns_EvaluateTheObjectLevelWriteAndDeletePredicates()
    {
        // Sales writes only its own products (OwnerId = currentUserId) and cannot delete: $canWrite is that predicate on the row.
        var sales = Postgres.BuildGetById(P, Key, As(P, SampleRoles.Sales), Context);
        Assert.Contains("""COALESCE((t."owner_id" = $3), FALSE), FALSE, (t.xmin::text)::bigint FROM""", sales.Sql);
        Assert.Equal($"p3:Guid={U}", $"{sales.Parameters[2].Name}:{sales.Parameters[2].DataType}={sales.Parameters[2].Value}");
        // An administrator may do both on every object.
        Assert.Contains(", TRUE, TRUE FROM", Postgres.BuildGetById(P, Key, As(P, SampleRoles.Administrator), Context).Sql.Replace(", (t.xmin::text)::bigint", ""));
    }

    [Fact]
    public void Insert_Update_Delete()
    {
        var sales = As(P, SampleRoles.Sales);
        var body = EntityBodyReader.Read($$"""{"Id":"{{K}}","Name":"Drill","Sku":"D-1","Price":12.5,"OwnerId":"{{U}}"}""", P, sales, BodyMode.Create);
        Golden(Postgres.BuildInsert(body, sales, Context),
            """INSERT INTO "inventory"."product" ("tenant_id", "id", "name", "sku", "price", "cost", "stock", "status", "owner_id") VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9) RETURNING "id", "name", "sku", "price", "stock", "status", "category_id", "owner_id", "released_on", "attributes", "updated_at", "supplier_notes", "photo_id", (xmin::text)::bigint""",
            $"p1:Guid={T}", $"p2:Guid={K}", "p3:String=Drill", "p4:String=D-1", "p5:Decimal=12.5", "p6:Decimal=0", "p7:Int32=0", "p8:Enum=0", $"p9:Guid={U}");

        var update = EntityBodyReader.Read("""{"Name":"Drill 2","Price":13,"CategoryId":null}""", P, sales, BodyMode.Update);
        Golden(Postgres.BuildUpdate(update, Key, sales, Context),
            """UPDATE "inventory"."product" AS t SET "name" = $4, "price" = $5, "category_id" = $6 WHERE t."tenant_id" = $1 AND t."id" = $2 AND t."owner_id" = $3 RETURNING t."id", t."name", t."sku", t."price", t."stock", t."status", t."category_id", t."owner_id", t."released_on", t."attributes", t."updated_at", t."supplier_notes", t."photo_id", (t.xmin::text)::bigint""",
            $"p1:Guid={T}", $"p2:Guid={K}", $"p3:Guid={U}", "p4:String=Drill 2", "p5:Decimal=13", "p6:Guid=NULL");

        Golden(Postgres.BuildDelete(P, Key, As(P, SampleRoles.Manager), Context),
            """DELETE FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND t."id" = $2""",
            $"p1:Guid={T}", $"p2:Guid={K}");
        Assert.Throws<KeelForbiddenException>(() => Postgres.BuildDelete(P, Key, sales, Context));
    }

    [Fact]
    public void Mutations_EnforcePermissions_DefenseInDepth()
    {
        var category = Category.Descriptor;
        var sales = As(category, SampleRoles.Sales);
        var values = new TypedValue[category.Members.Count];
        for (var i = 0; i < values.Length; i++) values[i] = TypedValue.Null(category.Members[i].DataType);
        values[0] = TypedValue.Guid(Key);
        values[1] = TypedValue.String("x");
        var present = new bool[values.Length];
        present[0] = present[1] = true;
        Assert.Throws<KeelForbiddenException>(() => Postgres.BuildInsert(category, values, present, sales, Context));
        Assert.Throws<KeelForbiddenException>(() => Postgres.BuildUpdate(category, Key, values, present, sales, Context));

        var manager = As(category, SampleRoles.Manager);
        Assert.Equal("Field 'Id' is not writable.",
            Assert.Throws<KeelForbiddenException>(() => Postgres.BuildUpdate(category, Key, values, present, manager, Context)).Message);
        present[0] = false;
        values[1] = TypedValue.Null(DataType.String);
        Assert.Throws<KeelQueryException>(() => Postgres.BuildUpdate(category, Key, values, present, manager, Context));
        present[1] = false;
        Assert.Equal("No fields to update.", Assert.Throws<KeelQueryException>(() => Postgres.BuildUpdate(category, Key, values, present, manager, Context)).Message);
        Assert.Throws<ArgumentException>(() => Postgres.BuildRows(category, new QueryRequest(), As(P, SampleRoles.Manager), Context));
    }
}
