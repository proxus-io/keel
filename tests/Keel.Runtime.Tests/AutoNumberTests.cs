using Keel.Runtime.Data;
using Keel.Runtime.I18n;
using Keel.Runtime.Numbering;

namespace Keel.Runtime.Tests;

/// <summary>
/// [AutoNumber] without a database: the pattern grammar, formatting and counter scopes, the time zone of the date tokens, and the
/// ownership of the member (no role may write it, the body reader rejects it, system sessions may set it).
/// </summary>
public sealed class AutoNumberTests
{
    private static readonly EntityDescriptor Po = PurchaseOrder.Descriptor;
    private static readonly MemberDescriptor Number = Po.FindMember(PurchaseOrder.Fields.Number)!;
    private static readonly DateOnly March5 = new(2026, 3, 5);

    [Theory]
    [InlineData("PO-{yyyy}-{0000}", 7, "PO-2026-0007")]
    [InlineData("PO-{yyyy}-{0000}", 12345, "PO-2026-12345")]        // the width is a minimum
    [InlineData("{yy}{MM}{dd}-{0}", 7, "260305-7")]
    [InlineData("{{{yyyy}}}/{00}", 7, "{2026}/07")]                 // escaped braces
    [InlineData("INV {000000000000000000}", 1, "INV 000000000000000001")]
    [InlineData("Fatura-{yyyy}/{000}", 42, "Fatura-2026/042")]      // non-ASCII literal text
    public void Format_RendersDateTokensCounterAndLiterals(string pattern, long counter, string expected) =>
        Assert.Equal(expected, AutoNumberPattern.Parse(pattern).Format(counter, March5));

    [Theory]
    [InlineData("PO-{yyyy}-{0000}", "PO-2026-")]
    [InlineData("{yy}{MM}-{000}", "2603-")]
    [InlineData("INV-{00000}", "INV-")]                             // no date token: never restarts
    public void DefaultScope_IsThePatternWithoutItsCounter(string pattern, string scope) =>
        Assert.Equal(scope, AutoNumberPattern.Parse(pattern).RenderScope(March5));

    [Theory]
    [InlineData("{")]
    [InlineData("}")]
    [InlineData("PO-{x}")]
    [InlineData("PO-{0a}")]
    [InlineData("PO-{}")]
    [InlineData("PO-{0000000000000000000}")]                        // 19 zeros
    [InlineData("PO-\n{0}")]
    public void Parse_RejectsMalformedPatterns(string pattern) =>
        Assert.Throws<FormatException>(() => AutoNumberPattern.Parse(pattern));

    [Fact]
    public void Compiled_ChecksCounters_AndUsesExplicitScope()
    {
        static AutoNumberDescriptor D(string? pattern, string? scope = null) => new() { Pattern = pattern, Scope = scope, Assign = static (_, _) => { } };
        Assert.Throws<InvalidOperationException>(() => AutoNumberPattern.For(D("PO-{yyyy}")));
        Assert.Throws<InvalidOperationException>(() => AutoNumberPattern.For(D("{0}-{00}")));
        Assert.Throws<InvalidOperationException>(() => AutoNumberPattern.For(D("PO-{0}", "{0}")));

        var integer = AutoNumberPattern.For(D(null, "{yyyy}"));
        Assert.Equal(("2026", 41L), (integer.Scope(March5), (long)integer.Value(41, March5)));
        Assert.Equal("", AutoNumberPattern.For(D(null)).Scope(March5));
        Assert.Equal("", AutoNumberPattern.For(D("PO-{0000}", "")).Scope(March5)); // explicit "": one counter forever
        var d = D("PO-{yyyy}-{0000}");
        Assert.Same(AutoNumberPattern.For(d), AutoNumberPattern.For(d));
    }

    [Fact]
    public void LocalDate_UsesTheTenantZone_ThenTheConfiguredZone()
    {
        var lateNewYearsEve = new DateTimeOffset(2026, 12, 31, 22, 30, 0, TimeSpan.Zero);
        var istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul"); // UTC+3
        Assert.Equal(new DateOnly(2026, 12, 31), AutoNumberOptions.Default.LocalDate(Tenant, lateNewYearsEve));
        Assert.Equal(new DateOnly(2027, 1, 1), new AutoNumberOptions { TimeZone = istanbul }.LocalDate(Tenant, lateNewYearsEve));
        var perTenant = new AutoNumberOptions { TimeZone = istanbul, TenantTimeZone = t => t == OtherTenant ? TimeZoneInfo.Utc : null };
        Assert.Equal(new DateOnly(2026, 12, 31), perTenant.LocalDate(OtherTenant, lateNewYearsEve));
        Assert.Equal(new DateOnly(2027, 1, 1), perTenant.LocalDate(Tenant, lateNewYearsEve));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData(0, true)]
    [InlineData(0L, true)]
    [InlineData("PO-1", false)]
    [InlineData(5, false)]
    [InlineData(5L, false)]
    public void IsUnassigned_NullEmptyOrZero(object? value, bool expected) => Assert.Equal(expected, AutoNumberRules.IsUnassigned(value));

    [Fact]
    public void Descriptor_IsGenerated_ReadOnly_WithATypedAssignment()
    {
        Assert.Equal(("PO-{yyyy}-{0000}", AutoNumberWhen.OnCreate, true), (Number.AutoNumber!.Pattern, Number.AutoNumber.When, Number.ReadOnly));
        var order = new PurchaseOrder();
        Number.AutoNumber.Assign(order, "PO-2026-0001");
        Assert.Equal("PO-2026-0001", order.Number);
        AutoNumberRules.Validate(Registry);
    }

    [Fact]
    public void NoRole_MayWriteOrCreateTheMember_SystemSessionsMay()
    {
        foreach (var role in new[] { SampleRoles.Administrator, SampleRoles.Manager, SampleRoles.Sales })
        {
            var p = Engine.For([role]).For(Po);
            Assert.True(p.CanReadMember(Number.Index), role);
            Assert.False(p.CanWriteMember(Number.Index) || p.CanCreateMember(Number.Index), role);
            Assert.True(p.IsAutoNumberMember(Number.Index));
        }
        var system = SystemPermissions.For(Registry).For(Po);
        Assert.True(system.CanWriteMember(Number.Index) && system.CanCreateMember(Number.Index));
        Assert.False(Engine.For([SampleRoles.Administrator]).For(Po).IsAutoNumberMember(Po.FindMember(PurchaseOrder.Fields.Note)!.Index));
    }

    [Theory]
    [InlineData(BodyMode.Create, """{"Number":"PO-2026-9999","SupplierId":"44444444-4444-4444-4444-444444444444"}""")]
    [InlineData(BodyMode.Update, """{"number":"PO-2026-9999"}""")]
    [InlineData(BodyMode.Update, """{"Note":"x","Number":""}""")]
    public void BodyReader_RejectsTheNumber_ForEveryRole(BodyMode mode, string json)
    {
        foreach (var role in new[] { SampleRoles.Administrator, SampleRoles.Manager })
        {
            var ex = Assert.Throws<KeelForbiddenException>(() => EntityBodyReader.Read(json, Po, Engine.For([role]).For(Po), mode));
            Assert.Equal((MessageCodes.AutoNumberMember, "'Number' is numbered automatically."), (ex.Code, ex.Message));
        }
    }

    [Fact]
    public void BodyReader_LeavesAnAbsentNumberAbsent()
    {
        // Neither required nor defaulted by the body (the commit assigns it).
        var body = EntityBodyReader.Read("""{"SupplierId":"44444444-4444-4444-4444-444444444444","OrderDate":"2026-12-05"}""", Po,
            Engine.For([SampleRoles.Manager]).For(Po), BodyMode.Create);
        Assert.False(body.IsPresent(PurchaseOrder.Fields.Number));
    }

    [Fact]
    public void Explainer_NamesTheNumbering()
    {
        var e = PermissionExplainer.Explain(Engine, [SampleRoles.Administrator], Po, ExplainOperation.Write, PurchaseOrder.Fields.Number);
        Assert.False(e.Member!.Writable);
        Assert.Contains("autoNumberMember", e.Member.Reasons);
    }

    [Fact]
    public void Rules_RejectAnUnknownTransition()
    {
        var doc = new EntityDescriptor
        {
            Id = "Probe.Doc", Name = "Doc", Module = "Probe", Schema = "probe", Table = "doc", Caption = "Doc", Kind = EntityKind.Entity,
            KeyIndex = 0,
            Members =
            [
                new MemberDescriptor { Id = "Probe.Doc.Id", Name = "Id", Column = "id", Index = 0, DataType = DataType.Guid, Caption = "Id", IsKey = true },
                new MemberDescriptor
                {
                    Id = "Probe.Doc.Ref", Name = "Ref", Column = "ref", Index = 1, DataType = DataType.String, Caption = "Ref", IsNullable = true,
                    ReadOnly = true,
                    AutoNumber = new() { Pattern = "R-{0}", When = AutoNumberWhen.OnTransition, Transition = "Approve", Assign = static (_, _) => { } },
                },
            ],
        };
        var registry = new ModelRegistry([.. Registry.Modules, new ProbeModule(doc)]);
        var ex = Assert.Throws<InvalidOperationException>(() => AutoNumberRules.Validate(registry));
        Assert.Contains("'Probe.Doc.Ref' is assigned on transition 'Approve'", ex.Message);
    }

    private sealed class ProbeModule(EntityDescriptor entity) : Keel.Modules.KeelModuleManifest
    {
        public override string Name => "Probe";
        public override IReadOnlyList<EntityDescriptor> Entities => [entity];
    }
}
