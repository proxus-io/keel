using System.Text;
using Keel.Runtime.I18n;
using Keel.Runtime.Users;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>Database role assignment: role source modes, privilege-escalation guards, the last-administrator rule and body parsing.</summary>
public sealed class UserRoleRulesTests
{
    private const string UserAdmin = "UserAdmin", NoUserAdmin = "NoUserAdmin";
    private static readonly SecurityEngine Users = new(Registry, [.. Roles,
        RoleDefinition.Create(UserAdmin).AllowUserAdmin().Build(),
        RoleDefinition.Create(NoUserAdmin).DenyUserAdmin().Build()]);

    private static readonly Guid Caller = Guid.CreateVersion7(), Target = Guid.CreateVersion7(), Other = Guid.CreateVersion7();

    private static UserRoles User(Guid id, string[] token, string[] db, bool active = true) => new(id, active, token, db);

    [Fact]
    public void Effective_FollowsTheRoleSource()
    {
        string[] token = [SampleRoles.Sales, SampleRoles.Viewer];
        string[] db = [SampleRoles.Viewer, SampleRoles.Manager];
        Assert.Equal(token, UserRoleRules.Effective(RoleSource.Token, token, db));
        Assert.Equal(db, UserRoleRules.Effective(RoleSource.Database, token, db));
        Assert.Equal([SampleRoles.Sales, SampleRoles.Viewer, SampleRoles.Manager], UserRoleRules.Effective(RoleSource.Union, token, db));
        Assert.Same(token, UserRoleRules.Effective(RoleSource.Union, token, []));
        Assert.Empty(UserRoleRules.Effective(RoleSource.Database, token, []));
    }

    [Fact]
    public void Capability_AdministrativeOrAllowUserAdmin_DenyWinsEvenOverAdministrative()
    {
        Assert.True(Users.For([SampleRoles.Administrator]).CanAdminUsers);
        Assert.True(Users.For([UserAdmin]).CanAdminUsers);
        Assert.False(Users.For([SampleRoles.Manager]).CanAdminUsers);
        Assert.False(Users.For([SampleRoles.Administrator, NoUserAdmin]).CanAdminUsers);
        Assert.False(Users.For([UserAdmin, NoUserAdmin]).CanAdminUsers);
    }

    [Fact]
    public void TokenMode_RefusesAssignments()
    {
        var ex = Assert.Throws<UserAdminException>(() => UserRoleRules.PlanRoles(Users, RoleSource.Token, Caller,
            Users.For([SampleRoles.Administrator]), User(Target, [SampleRoles.Sales], []), [SampleRoles.Viewer]));
        Assert.Equal((409, UserMessageCodes.RoleSource), (ex.StatusCode, ex.Code));
    }

    [Theory]
    [InlineData(RoleSource.Union)]
    [InlineData(RoleSource.Database)]
    public void Administrator_AssignsAssignableRoles_IncludingAdministrative(RoleSource mode)
    {
        var admin = Users.For([SampleRoles.Administrator]);
        var next = UserRoleRules.PlanRoles(Users, mode, Caller, admin, User(Target, [SampleRoles.Sales], []),
            [SampleRoles.Viewer, SampleRoles.Administrator, SampleRoles.Viewer]);
        Assert.Equal([SampleRoles.Administrator, SampleRoles.Viewer], next);
    }

    [Fact]
    public void NoSelfChange_EvenForAdministrators()
    {
        var ex = Assert.Throws<UserAdminException>(() => UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller,
            Users.For([SampleRoles.Administrator]), User(Caller, [SampleRoles.Administrator], []), [SampleRoles.Manager]));
        Assert.Equal((403, UserMessageCodes.Self), (ex.StatusCode, ex.Code));
        Assert.Throws<UserAdminException>(() => UserRoleRules.CheckStatusChange(Users, RoleSource.Union, Caller,
            Users.For([SampleRoles.Administrator]), User(Caller, [SampleRoles.Administrator], [])));
    }

    [Fact]
    public void NonAssignableAndUnknownRoles_AreRefused_RemovingAStaleRoleIsAllowed()
    {
        var admin = Users.For([SampleRoles.Administrator]);
        var target = User(Target, [], [SampleRoles.Viewer, "RemovedFromCode"]);
        var notAssignable = Assert.Throws<UserAdminException>(() =>
            UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, admin, target, [SampleRoles.TelemetryOperator]));
        Assert.Equal((403, UserMessageCodes.NotAssignable, SampleRoles.TelemetryOperator), (notAssignable.StatusCode, notAssignable.Code, notAssignable.Role));
        Assert.Throws<UserAdminException>(() => UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, admin, target, ["Ghost"]));
        Assert.Throws<UserAdminException>(() => UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, admin, target, [UserAdmin]));
        Assert.Equal([SampleRoles.Viewer], UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, admin, target, [SampleRoles.Viewer]));
    }

    [Fact]
    public void NonAdministrativeUserAdmin_GrantsOnlyRolesItHolds_NeverAdministrative()
    {
        var manager = Users.For([UserAdmin, SampleRoles.Viewer]);
        var target = User(Target, [SampleRoles.Sales], []);
        Assert.Equal([SampleRoles.Viewer], UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, manager, target, [SampleRoles.Viewer]));
        var more = Assert.Throws<UserAdminException>(() =>
            UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, manager, target, [SampleRoles.Manager]));
        Assert.Equal((UserMessageCodes.Escalation, SampleRoles.Manager), (more.Code, more.Role));
        var admin = Assert.Throws<UserAdminException>(() =>
            UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, manager, target, [SampleRoles.Administrator]));
        Assert.Equal(UserMessageCodes.Escalation, admin.Code);
        // Removing a role the caller does not hold is an escalation too (it would decide about a power it does not have).
        Assert.Throws<UserAdminException>(() =>
            UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, manager, User(Target, [], [SampleRoles.Manager]), []));
    }

    [Fact]
    public void NonAdministrativeUserAdmin_CannotTouchAnAdministrator()
    {
        var manager = Users.For([UserAdmin, SampleRoles.Viewer]);
        var adminTarget = User(Target, [SampleRoles.Administrator], []);
        var roles = Assert.Throws<UserAdminException>(() =>
            UserRoleRules.PlanRoles(Users, RoleSource.Union, Caller, manager, adminTarget, [SampleRoles.Viewer]));
        Assert.Equal(UserMessageCodes.Protected, roles.Code);
        var status = Assert.Throws<UserAdminException>(() => UserRoleRules.CheckStatusChange(Users, RoleSource.Union, Caller, manager, adminTarget));
        Assert.Equal(UserMessageCodes.Protected, status.Code);
        // In database mode the token's Administrator does not count: the target is not an administrator there.
        UserRoleRules.CheckStatusChange(Users, RoleSource.Database, Caller, manager, adminTarget);
    }

    [Fact]
    public void WithoutTheCapability_NothingCanBeChanged()
    {
        var target = User(Target, [], []);
        Assert.Equal(UserMessageCodes.Forbidden, UserRoleRules.CannotEdit(Users, RoleSource.Union, Caller, Users.For([SampleRoles.Manager]), target));
        Assert.Equal(UserMessageCodes.Forbidden,
            UserRoleRules.CannotEdit(Users, RoleSource.Union, Caller, Users.For([SampleRoles.Administrator, NoUserAdmin]), target));
    }

    [Fact]
    public void Options_ExplainEveryRole()
    {
        var manager = Users.For([UserAdmin, SampleRoles.Viewer]);
        var options = UserRoleRules.Options(Users, RoleSource.Union, Caller, manager, User(Target, [], [SampleRoles.Viewer]));
        Assert.DoesNotContain(options, o => o.Name == SampleRoles.TelemetryOperator || o.Name == UserAdmin);
        var viewer = Assert.Single(options, o => o.Name == SampleRoles.Viewer);
        Assert.True(viewer is { Assigned: true, CanChange: true });
        Assert.Equal(UserMessageCodes.Escalation, Assert.Single(options, o => o.Name == SampleRoles.Administrator).Reason);
        Assert.True(Assert.Single(options, o => o.Name == SampleRoles.Administrator).Administrative);
        Assert.All(UserRoleRules.Options(Users, RoleSource.Token, Caller, Users.For([SampleRoles.Administrator]), User(Target, [], [])),
            o => Assert.Equal(UserMessageCodes.RoleSource, o.Reason));
        Assert.All(UserRoleRules.Options(Users, RoleSource.Union, Caller, Users.For([SampleRoles.Administrator]), User(Caller, [], [])),
            o => Assert.Equal(UserMessageCodes.Self, o.Reason));
    }

    [Theory]
    [InlineData(RoleSource.Union, true)]
    [InlineData(RoleSource.Database, true)]
    [InlineData(RoleSource.Token, false)]
    public void LastAdministrator_IsKept(RoleSource mode, bool viaDatabase)
    {
        string[] admin = [SampleRoles.Administrator];
        var before = viaDatabase ? User(Target, [], admin) : User(Target, admin, []);
        var demoted = before with { DatabaseRoles = [], TokenRoles = viaDatabase ? before.TokenRoles : [] };
        var deactivated = before with { Active = false };
        Assert.True(UserRoleRules.WouldRemoveLastAdministrator(Users, mode, before, demoted, []));
        Assert.True(UserRoleRules.WouldRemoveLastAdministrator(Users, mode, before, deactivated, [User(Other, [], [], active: true)]));
        var otherAdmin = viaDatabase ? User(Other, [], admin) : User(Other, admin, []);
        Assert.False(UserRoleRules.WouldRemoveLastAdministrator(Users, mode, before, deactivated, [otherAdmin]));
        Assert.True(UserRoleRules.WouldRemoveLastAdministrator(Users, mode, before, deactivated, [otherAdmin with { Active = false }]));
        // The target itself never counts as "another" administrator.
        Assert.True(UserRoleRules.WouldRemoveLastAdministrator(Users, mode, before, deactivated, [before]));
        // A change that keeps the target administrative is always fine.
        Assert.False(UserRoleRules.WouldRemoveLastAdministrator(Users, mode, before, before, []));
    }

    [Fact]
    public void Database_IgnoresTokenAdministrators_ForTheLastAdministratorRule()
    {
        var before = User(Target, [], [SampleRoles.Administrator]);
        var tokenOnlyAdmin = User(Other, [SampleRoles.Administrator], []);
        Assert.True(UserRoleRules.WouldRemoveLastAdministrator(Users, RoleSource.Database, before, before with { DatabaseRoles = [] }, [tokenOnlyAdmin]));
        Assert.False(UserRoleRules.WouldRemoveLastAdministrator(Users, RoleSource.Union, before, before with { DatabaseRoles = [] }, [tokenOnlyAdmin]));
    }

    [Fact]
    public void Bodies_AreStrict()
    {
        var (roles, reason) = UsersJson.ParseRoles(Encoding.UTF8.GetBytes("""{"roles":["A","B"],"reason":"  onboarding\u0007 "}"""));
        Assert.Equal(["A", "B"], roles);
        Assert.Equal("onboarding", reason);
        Assert.ThrowsAny<KeelQueryException>(() => UsersJson.ParseRoles(Encoding.UTF8.GetBytes("""{"roles":["A"],"admin":true}""")));
        Assert.ThrowsAny<KeelQueryException>(() => UsersJson.ParseRoles(Encoding.UTF8.GetBytes("""{"roles":["A"],"roles":["B"]}""")));
        Assert.ThrowsAny<KeelQueryException>(() => UsersJson.ParseRoles(Encoding.UTF8.GetBytes("""{"reason":"x"}""")));
        Assert.ThrowsAny<KeelQueryException>(() => UsersJson.ParseRoles(Encoding.UTF8.GetBytes("""{"roles":[""]}""")));
        Assert.ThrowsAny<KeelQueryException>(() => UsersJson.ParseRoles(Encoding.UTF8.GetBytes("""{"roles":[1]}""")));
        var tooMany = "{\"roles\":[" + string.Join(',', Enumerable.Range(0, 65).Select(i => $"\"R{i}\"")) + "]}";
        Assert.ThrowsAny<KeelQueryException>(() => UsersJson.ParseRoles(Encoding.UTF8.GetBytes(tooMany)));
        Assert.ThrowsAny<KeelQueryException>(() => UsersJson.ParseReason(Encoding.UTF8.GetBytes("{\"reason\":\"" + new string('x', 501) + "\"}")));
        Assert.Null(UsersJson.ParseReason([]));

        var patch = UsersJson.ParseTenantPatch(Encoding.UTF8.GetBytes("""{"displayName":" Acme ","suspended":true}"""));
        Assert.Equal(new TenantPatch(true, "Acme", true, null), patch);
        Assert.Equal(new TenantPatch(false, null, false, null), UsersJson.ParseTenantPatch(Encoding.UTF8.GetBytes("""{"suspended":false}""")));
        var invalid = Assert.Throws<KeelValidationException>(() =>
            UsersJson.ParseTenantPatch(Encoding.UTF8.GetBytes("{\"displayName\":\"" + new string('x', 101) + "\"}")));
        Assert.Contains("displayName", invalid.Errors!.Keys);
        Assert.ThrowsAny<KeelQueryException>(() => UsersJson.ParseTenantPatch(Encoding.UTF8.GetBytes("""{"suspended":"yes"}""")));
    }

    [Fact]
    public void TokenIdentity_IsNormalized()
    {
        Assert.Equal("Ayşe Yılmaz", UsersJson.DisplayName("  Ayşe\u0007 Yılmaz "));
        Assert.Null(UsersJson.DisplayName("bad\u0000name"));
        Assert.Null(UsersJson.DisplayName("   "));
        Assert.Equal(200, UsersJson.DisplayName(new string('a', 300))!.Length);
        Assert.Equal("ayse@acme.example", UsersJson.Email(" ayse@acme.example "));
        Assert.Null(UsersJson.Email("not-an-email"));
        Assert.Null(UsersJson.Email("a@b@c"));
        Assert.Null(UsersJson.Email("a b@c.d"));
        Assert.Null(UsersJson.Email("<script>@x.y"));
        Assert.Equal(["A", "B"], UsersJson.ReadRoleArray("""["A","B","A",1,""]"""));
        Assert.Empty(UsersJson.ReadRoleArray("{bad"));
        Assert.Equal("""["A","B"]""", UsersJson.WriteRoleArray(["A", "B"]));
    }

    [Fact]
    public void Audit_RecordsOldAndNewRoles()
    {
        Assert.Equal("""[{"m":"roles","o":["A"],"n":["A","B"]}]""", UserRoleRules.AuditRoles(["A"], ["A", "B"]));
        Assert.Equal("""[{"m":"active","o":true,"n":false}]""", UserRoleRules.AuditFlag("active", true, false));
    }

    [Fact]
    public void Messages_HaveTurkishTexts()
    {
        foreach (var code in UserMessageCodes.English.Keys)
        {
            Assert.Contains(code, BuiltInTranslations.TurkishCodes);
            Assert.NotEqual(code, MessageCodes.Template(code));
        }
    }
}
