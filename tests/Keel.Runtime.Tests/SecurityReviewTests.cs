using Keel.Security;
using static Keel.Security.Operations;

namespace Keel.Runtime.Tests;

/// <summary>Unit-level regression tests for the 2026-12 security review (LOW findings of the permission engine).</summary>
public sealed class SecurityReviewTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;

    /// <summary>core-5: when Write is granted by a member allow-list only, Create is limited to the same members (and the key).</summary>
    [Fact]
    public void Create_FollowsAMembersOnlyWriteAllowList()
    {
        var engine = new SecurityEngine(Registry,
        [
            RoleDefinition.Create("NotesOnly", PermissionPolicy.DenyAllByDefault)
                .Allow(P.Id, Read | Create).AllowMembers(P.Id, Write, Product.Fields.Name).Build(),
            RoleDefinition.Create("CreateOnly", PermissionPolicy.DenyAllByDefault).Allow(P.Id, Create).Build(),
            RoleDefinition.Create("Writer", PermissionPolicy.DenyAllByDefault).Allow(P.Id, Read | Write | Create)
                .DenyMembers(P.Id, Write, Product.Fields.Cost).Build(),
        ]);
        int Index(string name) => P.FindMember(name)!.Index;

        var notes = engine.For(["NotesOnly"]).For(P);
        Assert.True(notes.CanCreateMember(Index(Product.Fields.Name)));
        Assert.True(notes.CanCreateMember(P.Key!.Index));
        Assert.False(notes.CanCreateMember(Index(Product.Fields.Price))); // before the fix: true
        Assert.False(notes.CanWriteMember(Index(Product.Fields.Price)));

        // Unchanged: a create-only role (no write grant at all) and a type-level writer minus member denies.
        var createOnly = engine.For(["CreateOnly"]).For(P);
        Assert.True(createOnly.CanCreateMember(Index(Product.Fields.Price)));
        var writer = engine.For(["Writer"]).For(P);
        Assert.True(writer.CanCreateMember(Index(Product.Fields.Price)));
        Assert.False(writer.CanCreateMember(Index(Product.Fields.Cost)));
        // Combined with a type-level writer the allow-list no longer restricts.
        Assert.True(engine.For(["NotesOnly", "Writer"]).For(P).CanCreateMember(Index(Product.Fields.Price)));
    }
}
