using System.Text.Json;
using Keel.Runtime.Data;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Runtime.Text;
using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>
/// Regression tests for the stage-D review findings at compiler/evaluator level: object denies on NULL fields, the telemetry
/// keyset tie count, client text that no store can hold, and references on telemetry. Database behaviour is covered by
/// Keel.Data.Tests and Keel.Integration.Tests.
/// </summary>
public sealed class ReviewFixTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly Guid Cat = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly CriteriaEvaluator Eval = new(Registry, Context);

    private static readonly SecurityEngine Custom = new(Registry,
    [
        RoleDefinition.Create("NotThatCategory").Allow(P.Id, Operations.Read | Operations.Write | Operations.Delete)
            .DenyObjects(P.Id, Crit.Eq(Product.Fields.CategoryId, Operand.Of(Cat)), Operations.Read | Operations.Write | Operations.Delete)
            .Build(),
        RoleDefinition.Create("NotDiscontinued").Allow(P.Id, Operations.Read)
            .DenyObjects(P.Id, Crit.Eq(Product.Fields.Status, Operand.Of("Discontinued")), Operations.Read).Build(),
        RoleDefinition.Create("NotToolsByName").Allow(P.Id, Operations.Read).Allow(Category.EntityId, Operations.Read)
            .DenyObjects(P.Id, Crit.Eq("Category.Name", Operand.Of("Tools")), Operations.Read).Build(),
    ]);

    private static object?[] Row(Guid? category, int status = 1)
    {
        var row = new object?[P.Members.Count];
        row[P.FindMember("Id")!.Index] = Key;
        row[P.FindMember("Name")!.Index] = "Drill";
        row[P.FindMember("Status")!.Index] = status;
        row[P.FindMember("CategoryId")!.Index] = category;
        row[P.FindMember("OwnerId")!.Index] = UserId;
        return row;
    }

    // ----------------------------------------------------------------- object denies and NULL

    [Fact]
    public void ObjectDeny_OnANullableMember_DoesNotHideObjectsWhoseFieldIsNull()
    {
        var p = Custom.For(["NotThatCategory"]).For(P);
        // NOT (CategoryId IS NOT NULL AND CategoryId = X): TRUE for a NULL category, unlike the three-valued NOT (CategoryId = X).
        Assert.Equal($$$"""{"not":{"and":[{"field":"CategoryId","op":"isNotNull"},{"field":"CategoryId","op":"eq","value":"{{{Cat}}}"}]}}""",
            CriteriaJson.ToJson(p.ReadPredicate));
        foreach (var predicate in new[] { p.ReadPredicate, p.WritePredicate, p.DeletePredicate })
        {
            Assert.True(Eval.Matches(P, predicate, Row(null)));          // was: hidden (NULL ⇒ unknown ⇒ not matched)
            Assert.True(Eval.Matches(P, predicate, Row(Guid.NewGuid())));
            Assert.False(Eval.Matches(P, predicate, Row(Cat)));
        }
        var sql = Postgres.BuildRows(P, new QueryRequest(), p, Context).Sql;
        Assert.Contains("""NOT ((t."category_id" IS NOT NULL AND t."category_id" = $2))""", sql);
    }

    [Fact]
    public void ObjectDeny_OnANonNullableMember_KeepsItsPlainForm_AndReferencePathsAreGuarded()
    {
        Assert.Equal("""{"not":{"field":"Status","op":"eq","value":"Discontinued"}}""",
            CriteriaJson.ToJson(Custom.For(["NotDiscontinued"]).For(P).ReadPredicate));
        // A reference path is NULL when the FK is NULL or the target is unreadable: guarded too.
        Assert.Equal("""{"not":{"and":[{"field":"Category.Name","op":"isNotNull"},{"field":"Category.Name","op":"eq","value":"Tools"}]}}""",
            CriteriaJson.ToJson(Custom.For(["NotToolsByName"]).For(P).ReadPredicate));
    }

    public static TheoryData<string> DenyShapes() =>
    [
        """{"field":"CategoryId","op":"eq","value":"55555555-5555-5555-5555-555555555555"}""",
        """{"not":{"field":"CategoryId","op":"eq","value":"55555555-5555-5555-5555-555555555555"}}""",
        """{"or":[{"field":"CategoryId","op":"eq","value":"55555555-5555-5555-5555-555555555555"},{"field":"ReleasedOn","op":"lt","value":"2026-01-01"}]}""",
        """{"and":[{"not":{"field":"ReleasedOn","op":"ge","value":"2026-01-01"}},{"field":"Stock","op":"between","low":1,"high":5}]}""",
        """{"not":{"or":[{"field":"CategoryId","op":"in","values":["55555555-5555-5555-5555-555555555555"]},{"field":"Status","op":"eq","value":1}]}}""",
        """{"or":[{"field":"CategoryId","op":"isNull"},{"not":{"field":"ReleasedOn","op":"isNotNull"}}]}""",
    ];

    [Theory]
    [MemberData(nameof(DenyShapes))]
    public void IsTrue_IsTwoValued_AndTrueExactlyWhereTheCriteriaAreTrue(string json)
    {
        var node = CriteriaJson.Parse(json);
        var rewritten = CriteriaSimplifier.IsTrue(node, path => P.FindMember(path) is not { IsNullable: false });
        foreach (Guid? category in new Guid?[] { null, Cat, Guid.NewGuid() })
        foreach (DateOnly? released in new DateOnly?[] { null, new DateOnly(2025, 6, 1), new DateOnly(2026, 6, 1) })
        foreach (var stock in new[] { 0, 3 })
        foreach (var status in new[] { 0, 1 })
        {
            var row = Row(category, status);
            row[P.FindMember("ReleasedOn")!.Index] = released;
            row[P.FindMember("Stock")!.Index] = stock;
            var truth = Eval.Evaluate(P, rewritten, row);
            Assert.NotNull(truth);
            Assert.Equal(Eval.Evaluate(P, node, row) == true, truth);
        }
    }

    // ----------------------------------------------------------------- telemetry keyset tie count

    [Fact]
    public void RowPageWriter_CountsTrailingTies_IntoTheNextCursor()
    {
        var r = SensorReading.Descriptor;
        var op = As(r, SampleRoles.TelemetryOperator);
        var device = Guid.NewGuid();
        QueryRequest Request(string? after = null) => new() { From = Now.AddDays(-1), To = Now, Take = 3, After = after };
        var request = Request();
        var spec = ClickHouse.BuildRows(r, request, op, Context);
        TypedValue[] Reading(int second, double value) =>
            [TypedValue.Guid(device), TypedValue.String("temp"), TypedValue.Double(value), TypedValue.Int32(0), TypedValue.DateTime(Now.AddSeconds(-second))];

        string Page(SqlCommandSpec s, params TypedValue[][] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new Utf8JsonWriter(stream);
            var page = new RowPageWriter(s, writer);
            foreach (var row in rows) if (!page.Add(row)) break;
            return page.Complete()!;
        }

        // Page 1: one row at t-9, then two rows tied at t-5 (plus the look-ahead row) ⇒ next page skips those two ties.
        var next = Page(spec, Reading(9, 1), Reading(5, 1), Reading(5, 2), Reading(5, 3));
        var second = ClickHouse.BuildRows(r, Request(next), op, Context);
        Assert.EndsWith(" LIMIT 4 OFFSET 2", second.Sql);
        // Page 2 lies entirely in the same tie group ⇒ 2 + 3 rows already returned.
        next = Page(second, Reading(5, 3), Reading(5, 4), Reading(5, 5), Reading(5, 6));
        Assert.EndsWith(" LIMIT 4 OFFSET 5", ClickHouse.BuildRows(r, Request(next), op, Context).Sql);
        // Keyed entities never carry tie counts.
        Assert.False(Postgres.BuildRows(P, new QueryRequest(), Admin(P), Context).Page!.CountsTies);
    }

    // ----------------------------------------------------------------- text no store can hold

    [Theory]
    [InlineData("""{"field":"Name","op":"eq","value":"a\u0000b"}""")]
    [InlineData("""{"field":"Name","op":"contains","value":"\u0000"}""")]
    [InlineData("""{"field":"Name","op":"eq","value":"a\ud800b"}""")]
    [InlineData("""{"field":"Name","op":"in","values":["\udc00"]}""")]
    [InlineData("""{"field":"Na\u0000me","op":"isNull"}""")]
    public void CriteriaStrings_WithNulOrUnpairedSurrogates_Are400(string json)
    {
        var ex = Assert.ThrowsAny<KeelQueryException>(() => CriteriaJson.Parse(json));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public void Lookup_And_OperandConversion_RejectUnstorableText()
    {
        Assert.Contains("NUL", Assert.Throws<KeelQueryException>(() => Postgres.BuildLookup(P, "a\0b", 10, Admin(P), Context)).Message);
        // Criteria built in code (not parsed from JSON) are checked when converted.
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(P, new QueryRequest { Filter = Crit.Eq("Name", Operand.Of("x\ud800")) }, Admin(P), Context));
        Assert.True(KeelText.IsStorable("İstanbul 😀 ß"));
        Assert.False(KeelText.IsStorable("\udc00\ud800"));
    }

    [Theory]
    [InlineData("""{"Name":"a\u0000b","Sku":"s"}""")]
    [InlineData("""{"Name":"a\ud800","Sku":"s"}""")]
    [InlineData("""{"Name":"a","Sku":"s","CategoryId":"\ud800"}""")]
    [InlineData("""{"Name":"a","Sku":"s","Attributes":{"k":"\u0000"}}""")]
    [InlineData("""{"Name":"a","Sku":"s","Attributes":{"\ud800":1}}""")]
    [InlineData("""{"Name":"a","Sku":"s","Na\udfffme":"x"}""")]
    public void Bodies_WithNulOrUnpairedSurrogates_Are400(string json)
    {
        var ex = Assert.ThrowsAny<KeelQueryException>(() => EntityBodyReader.Read(json, P, Admin(P), BodyMode.Create));
        Assert.Equal(400, ex.StatusCode);
    }

    // ----------------------------------------------------------------- references on telemetry

    [Fact]
    public void ModelRegistry_RejectsReferencesOnTelemetry()
    {
        var reading = SensorReading.Descriptor;
        var members = reading.Members.Select(m => m.Name == "DeviceId"
            ? new MemberDescriptor
            {
                Id = m.Id, Name = m.Name, Column = m.Column, Index = m.Index, DataType = m.DataType, Caption = m.Caption,
                ReferenceEntityId = Category.EntityId,
            }
            : m).ToArray();
        var telemetry = new EntityDescriptor
        {
            Id = "Probe.Reading", Name = "Reading", Module = "Probe", Schema = "probe", Table = "reading", Caption = "Reading",
            Kind = EntityKind.Telemetry, Members = members, TimeIndex = reading.TimeIndex, OrderBy = reading.OrderBy,
        };
        var probe = new ProbeManifest(telemetry);
        var ex = Assert.Throws<InvalidOperationException>(() => new ModelRegistry([.. Registry.Modules, probe]));
        Assert.Contains("not on or to [Telemetry]", ex.Message);
    }

    private sealed class ProbeManifest(EntityDescriptor entity) : Keel.Modules.KeelModuleManifest
    {
        public override string Name => "Probe";
        public override IReadOnlyList<EntityDescriptor> Entities => [entity];
    }
}
