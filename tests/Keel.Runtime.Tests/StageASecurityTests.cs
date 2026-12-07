using Keel.Runtime.Data;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Text;
using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>
/// Insert object-scope checks, the FK existence-oracle check, the telemetry object-rule rejection and Keel's string semantics
/// (<see cref="KeelText"/>) at the compiler/evaluator level. Database behaviour is covered by Keel.Data.Tests/Integration.Tests.
/// </summary>
public sealed class StageASecurityTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;

    private static readonly SecurityEngine Custom = new(Registry,
    [
        .. Roles,
        RoleDefinition.Create("PublicCatalogClerk")
            .Allow(P.Id, Operations.Read | Operations.Write | Operations.Create)
            .AllowObjects(Category.EntityId, Crit.Eq(Category.Fields.Code, Operand.Of("TOO")), Operations.Read)
            .Build(),
        RoleDefinition.Create("CategoryBlindClerk").Allow(P.Id, Operations.Read | Operations.Write | Operations.Create).Build(),
        RoleDefinition.Create("CreateOnly").Allow(P.Id, Operations.Create).Build(),
        RoleDefinition.Create("HiddenOwner")
            .Allow(P.Id, Operations.Read | Operations.Create)
            .AllowObjects(P.Id, Crit.IsCurrentUser(Product.Fields.OwnerId), Operations.Write)
            .DenyMembers(P.Id, Operations.Read, Product.Fields.OwnerId)
            .Build(),
    ]);

    private static EntityPermissions Role(string role) => Custom.For([role]).For(P);

    private static EntityBody Body(string json, EntityPermissions permissions) => EntityBodyReader.Read(json, P, permissions, BodyMode.Create);

    [Fact]
    public void Insert_ScopeChecks_FollowObjectRestriction()
    {
        // Sales: type-level Read, object-level Write ⇒ only the write predicate.
        var sales = As(P, SampleRoles.Sales);
        var spec = Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}"}""", sales), sales, Context);
        Assert.Equal([sales.WritePredicate], spec.ScopeChecks);

        // SalesRep: Read and Write both object-level with the same criteria ⇒ one check.
        var rep = As(P, SampleRoles.SalesRep);
        spec = Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}"}""", rep), rep, Context);
        Assert.Single(spec.ScopeChecks);
        Assert.Equal(rep.ReadPredicate, rep.WritePredicate);

        // Unrestricted roles and create-only roles add no checks.
        Assert.Empty(Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}"}""", Admin(P)), Admin(P), Context).ScopeChecks);
        Assert.Empty(Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}"}""", As(P, SampleRoles.Manager)), As(P, SampleRoles.Manager), Context).ScopeChecks);
        var createOnly = Role("CreateOnly");
        spec = Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}"}""", createOnly), createOnly, Context);
        Assert.Empty(spec.ScopeChecks);
        Assert.Equal("Id*:Guid, $version*:Int64", Columns(spec)); // nothing readable: the key still comes back (internal) so RETURNING is valid
        Assert.EndsWith("""RETURNING "id", (xmin::text)::bigint""", spec.Sql);
    }

    [Fact]
    public void Insert_ReturnsUnreadablePredicateMembers_AsInternalColumns()
    {
        var role = Role("HiddenOwner");
        var spec = Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}"}""", role), role, Context);
        Assert.Equal([role.WritePredicate], spec.ScopeChecks);
        Assert.Contains("OwnerId*:Guid", Columns(spec));
        Assert.DoesNotContain("OwnerId:Guid", Columns(spec));
    }

    [Fact]
    public void ReferenceCheck_UsesTargetReadPredicate_InSql()
    {
        var clerk = Role("PublicCatalogClerk");
        const string cat = "55555555-5555-5555-5555-555555555555";
        var spec = Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}","CategoryId":"{{cat}}"}""", clerk), clerk, Context);
        Golden(spec.ReferenceCheck!,
            """SELECT (EXISTS (SELECT 1 FROM "inventory"."category" AS r1 WHERE r1."tenant_id" = $1 AND r1."id" = $2 AND r1."code" = $3))""",
            $"p1:Guid={T}", $"p2:Guid={cat}", "p3:String=TOO");

        var update = EntityBodyReader.Read($$"""{"CategoryId":"{{cat}}"}""", P, clerk, BodyMode.Update);
        Golden(Postgres.BuildUpdate(update, Key, clerk, Context).ReferenceCheck!,
            """SELECT (EXISTS (SELECT 1 FROM "inventory"."category" AS r1 WHERE r1."tenant_id" = $1 AND r1."id" = $2 AND r1."code" = $3))""",
            $"p1:Guid={T}", $"p2:Guid={cat}", "p3:String=TOO");

        // Unreadable target type ⇒ FALSE (still decided by the executor, after the 404 check of an update).
        var blind = Role("CategoryBlindClerk");
        Golden(Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}","CategoryId":"{{cat}}"}""", blind), blind, Context).ReferenceCheck!,
            "SELECT (FALSE)", $"p1:Guid={T}");

        // No check: reference absent or null, target readable without criteria, or no RETURNING/mutation dialect.
        Assert.Null(Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}","CategoryId":null}""", clerk), clerk, Context).ReferenceCheck);
        Assert.Null(Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}"}""", clerk), clerk, Context).ReferenceCheck);
        var manager = As(P, SampleRoles.Manager);
        Assert.Null(Postgres.BuildInsert(Body($$"""{"Name":"a","Sku":"s","OwnerId":"{{U}}","CategoryId":"{{cat}}"}""", manager), manager, Context).ReferenceCheck);
    }

    [Fact]
    public void TelemetryObjectRules_AreReadOnly()
    {
        RoleDefinition role = RoleDefinition.Create("x")
            .AllowObjects(SensorReading.EntityId, Crit.Eq("Metric", Operand.Of("temperature")), Operations.Read | Operations.Write);
        var ex = Assert.Throws<InvalidOperationException>(() => new SecurityEngine(Registry, [role]));
        Assert.Contains("object permissions on telemetry entity 'Telemetry.SensorReading' support only Read", ex.Message);
        // Read-only object rules restrict reads: the read predicate is part of every telemetry statement.
        var reader = new SecurityEngine(Registry, [RoleDefinition.Create("r", Keel.Security.PermissionPolicy.DenyAllByDefault)
            .AllowObjects(SensorReading.EntityId, Crit.Eq("Metric", Operand.Of("temperature")), Operations.Read).Build()]).For(["r"]).For(SensorReading.Descriptor);
        Assert.True(reader.CanRead);
        Assert.False(reader.CanCreate);
        var rows = ClickHouse.BuildRows(SensorReading.Descriptor, new QueryRequest { From = Now.AddHours(-1), To = Now }, reader, Context);
        Assert.Contains("t.`metric` = {p2:String}", rows.Sql);
        _ = new SecurityEngine(Registry, [RoleDefinition.Create("ok").Allow(SensorReading.EntityId, Operations.Read)
            .DenyMembers(SensorReading.EntityId, Operations.Read, "Quality").Build()]);
    }

    [Theory]
    [InlineData("İSTANBUL", "istanbul")]
    [InlineData("IŞIK ığdır", "işik ığdır")]       // I → i (no Turkish tailoring), ı stays ı
    [InlineData("ŞĞÜÖÇ şğüöç", "şğüöç şğüöç")]
    [InlineData("STRASSE Straße ẞ", "strasse straße ß")]
    [InlineData("ÀÉÎÕÜ Ñ Ø Å Æ Œ", "àéîõü ñ ø å æ œ")]
    [InlineData("ΣΊΣΥΦΟΣ ς", "σίσυφοσ ς")]          // simple mapping: no final-sigma context
    [InlineData("ДОБРО", "добро")]
    [InlineData("𐐀𐐁 Ａ", "𐐨𐐩 ａ")]               // supplementary (Deseret) and fullwidth letters
    [InlineData("plain ascii 123", "plain ascii 123")]
    public void Fold_IsSimpleLowercaseMapping(string input, string expected) => Assert.Equal(expected, KeelText.Fold(input));

    [Fact]
    public void Fold_Table_IsWellFormed_AndPinsKnownDifferencesFromDotNet()
    {
        Assert.Equal('i', KeelText.Fold(0x130));      // .NET's invariant casing keeps U+0130
        Assert.Equal(0x131, KeelText.Fold(0x131));
        Assert.Equal(0xA7CE, KeelText.Fold(0xA7CE)); // Unicode 17 additions are not in PostgreSQL 18's tables
        var mapped = 0;
        for (var cp = 0; cp <= 0x10FFFF; cp++)
        {
            if (cp is >= 0xD800 and <= 0xDFFF) continue;
            var f = KeelText.Fold(cp);
            if (f == cp) continue;
            mapped++;
            Assert.True(f is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF), $"U+{cp:X4} ⇒ U+{f:X4}");
            Assert.Equal(cp > 0xFFFF, f > 0xFFFF); // never changes the UTF-16 length
        }
        Assert.Equal(1460, mapped);
    }

    [Fact]
    public void Compare_IsCodePointOrder()
    {
        string[] sorted = ["", "A", "Z", "a", "z", "Ç", "Ö", "ß", "ç", "ö", "ğ", "İ", "ı", "Ş", "ş", "", "Ａ", "😀", "𐐀"];
        string[] byCodePoint = [.. sorted.OrderBy(s => s, Comparer<string>.Create((x, y) =>
        {
            var a = x.EnumerateRunes().Select(r => r.Value).ToArray();
            var b = y.EnumerateRunes().Select(r => r.Value).ToArray();
            for (var i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
            return a.Length.CompareTo(b.Length);
        }))];
        string[] actual = [.. sorted.OrderBy(s => s, Comparer<string>.Create(KeelText.Compare))];
        Assert.Equal(byCodePoint, actual);
        Assert.True(KeelText.Compare("Ａ", "😀") < 0);  // UTF-16 ordinal would say the opposite
        Assert.True(string.CompareOrdinal("Ａ", "😀") > 0);
        Assert.True(KeelText.Compare("I", "ı") < 0 && KeelText.Compare("i", "İ") < 0 && KeelText.Compare("abc", "abcd") < 0);
    }

    [Theory]
    [InlineData("İstanbul Şube", "contains", "ist", true)]
    [InlineData("İstanbul Şube", "contains", "ŞUB", true)]
    [InlineData("Işık", "startsWith", "ışı", false)]       // I folds to i, not ı
    [InlineData("Işık", "startsWith", "iŞ", true)]
    [InlineData("Işık", "startsWith", "IŞI", false)]      // the stored ı never matches I or i
    [InlineData("Großhandel", "contains", "GROSS", false)] // no full case folding
    [InlineData("Großhandel", "contains", "GROẞ", true)]
    [InlineData("Crème Brûlée", "endsWith", "BRÛLÉE", true)]
    [InlineData("50% off_now", "contains", "% OFF_", true)]
    public void Evaluator_Patterns_UseFold(string name, string op, string value, bool expected)
    {
        var row = new object?[P.Members.Count];
        row[P.FindMember("Name")!.Index] = name;
        var node = new CompareNode("Name", op switch
        {
            "contains" => CompareOperator.Contains,
            "startsWith" => CompareOperator.StartsWith,
            _ => CompareOperator.EndsWith,
        }, Operand.Of(value));
        Assert.Equal(expected, new CriteriaEvaluator(Registry, Context).Matches(P, node, row));
    }
}
