using System.Text.Json;
using Keel.Runtime.Ai;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Tests;

/// <summary>Natural-language filters across relations: offered ends trimmed per caller and bounded, prompt context, schema shape and the
/// validation of relation answers (offered ends only, related fields only, depth, inner level, re-validation).</summary>
public sealed class AiFilterRelationTests
{
    private static IReadOnlyList<AiFilterRelation> Relations(EntityDescriptor e, string role) => AiFilterRelations.For(Registry, e, As(role));

    private static string Convert(string answer, string role = SampleRoles.Manager, EntityDescriptor? entity = null)
    {
        var e = entity ?? Product.Descriptor;
        return AiFilterOutput.Convert(answer, e, AiFilterFields.For(Registry, e, As(role)), TextSource.Invariant, new FieldResolver(Registry), As(role),
            Context, Relations(e, role)).CriteriaJson;
    }

    private static string Answer(string relations) =>
        $$"""{"match":"all","conditions":[],"relations":{{relations}},"groups":[],"explanation":"x","warnings":[]}""";

    private static string Rel(string name, string op = "any", string conditions = "[]", int depth = 1, string inner = "[]") =>
        $$"""{"relation":"{{name}}","op":"{{op}}","depth":{{depth}},"match":"all","conditions":{{conditions}},"relations":{{inner}}}""";

    private static string Cond(string field, string op, string value) =>
        $$"""{"field":"{{field}}","op":"{{op}}","value":{{value}},"valueTo":null,"values":[]}""";

    [Fact]
    public void OfferedEnds_AreTheTraversableOnes_WithTheRelatedFields()
    {
        var manager = Relations(Product.Descriptor, SampleRoles.Manager);
        var category = Assert.Single(manager, r => r.End.Name == "category");
        Assert.Contains(category.Fields, f => f.Member.Name == "Name");
        Assert.Contains(category.Relations, r => r.End.Name == "products");
        Assert.All(category.Relations, r => Assert.Empty(r.Relations)); // one inner level only
        Assert.True(manager.Count <= AiFilterRelations.MaxRelations);
        Assert.Empty(Relations(Product.Descriptor, SampleRoles.TelemetryOperator));
        // SalesRep cannot read Cost: not offered on the related products either.
        var products = Assert.Single(Relations(Category.Descriptor, SampleRoles.SalesRep), r => r.End.Name == "products");
        Assert.DoesNotContain(products.Fields, f => f.Member.Name == "Cost");
    }

    [Fact]
    public void Context_ListsRelations_AndSchemaHasTwoExplicitLevels()
    {
        var context = AiFilterPrompt.Context(Product.Descriptor, AiFilterFields.For(Registry, Product.Descriptor, As(SampleRoles.Manager)),
            TextSource.Invariant, Relations(Product.Descriptor, SampleRoles.Manager));
        using var json = JsonDocument.Parse(context["<model>\n".Length..^"\n</model>".Length]);
        var tags = json.RootElement.GetProperty("relations").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "tags");
        Assert.True(tags.GetProperty("many").GetBoolean());
        Assert.Equal("Tag", tags.GetProperty("entity").GetString());
        Assert.Contains(tags.GetProperty("fields").EnumerateArray(), f => f.GetProperty("name").GetString() == "Name");
        Assert.Contains("Relations:", AiFilterPrompt.Instructions);
        using var schema = JsonDocument.Parse(AiFilterSchema.Json);
        var defs = schema.RootElement.GetProperty("$defs");
        Assert.True(defs.GetProperty("relation").GetProperty("properties").TryGetProperty("relations", out _));
        Assert.False(defs.GetProperty("innerRelation").GetProperty("properties").TryGetProperty("relations", out _));
    }

    [Fact]
    public void RelationAnswers_BecomeRelationCriteria()
    {
        Assert.Equal("""{"and":[{"relation":"category","op":"any","where":{"field":"Name","op":"eq","value":"Tools"}}]}""",
            Convert(Answer("[" + Rel("category", conditions: "[" + Cond("Name", "eq", "\"Tools\"") + "]") + "]")));
        Assert.Equal("""{"and":[{"relation":"tags","op":"none"}]}""", Convert(Answer("[" + Rel("tags", "none") + "]")));
        Assert.Equal("""{"and":[{"relation":"category","op":"any","where":{"relation":"products","op":"any","where":{"field":"Price","op":"gt","value":5}}}]}""",
            Convert(Answer("[" + Rel("category", inner: "[" + Rel("products", conditions: "[" + Cond("Price", "gt", "5") + "]") + "]") + "]")));
        Assert.Equal("""{"and":[{"relation":"children","op":"any","where":{"field":"Name","op":"eq","value":"x"},"depth":2}]}""",
            Convert(Answer("[" + Rel("children", conditions: "[" + Cond("Name", "eq", "\"x\"") + "]", depth: 2) + "]"), entity: Location.Descriptor));
        // Answers without "relations" (older prompts, the fake client) still work.
        Assert.Equal("""{"and":[{"field":"Name","op":"contains","value":"a"}]}""",
            Convert("""{"match":"all","conditions":[""" + Cond("Name", "contains", "\"a\"") + """],"groups":[],"explanation":"","warnings":[]}"""));
    }

    [Theory]
    [InlineData("""[{"relation":"nope","op":"any","depth":1,"match":"all","conditions":[],"relations":[]}]""")]              // not offered
    [InlineData("""[{"relation":"category","op":"all","depth":1,"match":"all","conditions":[],"relations":[]}]""")]          // bad op
    [InlineData("""[{"relation":"category","op":"any","depth":2,"match":"all","conditions":[],"relations":[]}]""")]          // not transitive
    [InlineData("""[{"relation":"category","op":"any","depth":3,"match":"all","conditions":[],"relations":[]}]""")]
    [InlineData("""[{"relation":"category","op":"any","depth":1,"match":"all","conditions":[{"field":"Price","op":"gt","value":1,"valueTo":null,"values":[]}],"relations":[]}]""")] // field of the wrong entity
    [InlineData("""[{"relation":"category","op":"any","depth":1,"match":"all","conditions":[],"relations":[{"relation":"products","op":"any","depth":1,"match":"all","conditions":[],"relations":[{"relation":"category","op":"any"}]}]}]""")] // third level
    public void InvalidRelationAnswers_Are422(string relations) =>
        Assert.Equal(422, Assert.Throws<KeelAiException>(() => Convert(Answer(relations))).StatusCode);

    [Fact]
    public void HiddenRelatedFields_AreRejected()
    {
        var answer = Answer("[" + Rel("products", conditions: "[" + Cond("Cost", "gt", "1") + "]") + "]");
        Assert.Equal(422, Assert.Throws<KeelAiException>(() => Convert(answer, SampleRoles.SalesRep, Category.Descriptor)).StatusCode);
        Assert.Contains("\"Cost\"", Convert(answer, SampleRoles.Manager, Category.Descriptor));
    }
}
