namespace DemoCenter.Module;

/// <summary>A fixed demo login: the dev token endpoint of DemoCenter.Host mints tokens only for these.</summary>
/// <remarks><paramref name="Operator"/>: the dev token also carries the system operator role (<c>Keel:Users:OperatorRole</c>), which is
/// never a code-defined role.
/// <paramref name="Zone"/>: IANA zone sent as the token's <c>zoneinfo</c> claim (the viewer zone unless a setting overrides it).</remarks>
public sealed record Persona(string Id, Guid UserId, Guid TenantId, string[] Roles, string Name, string Description, string? Locale = null,
    bool Operator = false, string? Zone = null);

/// <summary>Personas of the demo center. Feature pages say which persona shows what ("log in as viewer").</summary>
public static class DemoPersonas
{
    public static readonly Persona Admin = new("admin", U(1), DemoTenants.Acme, [DemoRoles.Administrator], "Admin",
        "Administrative role: sees and may do everything in Acme.");
    public static readonly Persona Manager = new("manager", U(2), DemoTenants.Acme, [DemoRoles.Manager], "Mia Manager",
        "AllowAllByDefault policy; approves leave requests.");
    public static readonly Persona Clerk = new("clerk", U(3), DemoTenants.Acme, [DemoRoles.Clerk], "Cem Clerk",
        "DenyAllByDefault plus explicit grants on tickets, invoices, leave requests and contracts.");
    public static readonly Persona Rep = new("rep", U(4), DemoTenants.Acme, [DemoRoles.SalesRep], "Rita Rep",
        "Object-level permissions: sees and edits only her own documents.");
    public static readonly Persona Viewer = new("viewer", U(5), DemoTenants.Acme, [DemoRoles.Viewer], "Vic Viewer",
        "ReadOnlyAllByDefault: no Salary, no exports, no contract history.");
    public static readonly Persona Mixed = new("mixed", U(6), DemoTenants.Acme, [DemoRoles.Manager, DemoRoles.NoDelete], "Max Mixed",
        "Manager + NoDelete: a deny in any role wins.");
    public static readonly Persona Globex = new("globex", U(7), DemoTenants.Globex, [DemoRoles.Manager], "Gus Globex",
        "Manager in the other tenant: same screens, disjoint rows.");
    public static readonly Persona Ayse = new("ayse", U(8), DemoTenants.Acme, [DemoRoles.Manager], "Ayşe Yılmaz",
        "Manager with the locale claim \"tr\": Turkish captions and formats.", Locale: "tr");
    public static readonly Persona Plant = new("plant", U(9), DemoTenants.Acme, [DemoRoles.PlantManager], "Pelin Plant",
        "Tree-scoped role: sees only the Istanbul plant and everything below it.");

    public static readonly Persona Trainee = new("trainee", U(10), DemoTenants.Acme, [DemoRoles.Clerk], "Tara Trainee",
        "Clerk in the token; an administrator can add roles in the user directory (union role source).");
    public static readonly Persona Inactive = new("inactive", U(11), DemoTenants.Acme, [DemoRoles.Clerk], "Ines Inactive",
        "Deactivated in the user directory: a valid token still gets 403 on every request.");
    public static readonly Persona Ops = new("ops", U(12), DemoTenants.Acme, [DemoRoles.Viewer], "Oz Operator",
        "System operator (operator role in the token): lists, renames and suspends tenants; a Viewer inside Acme.", Operator: true);
    public static readonly Persona Lines = new("lines", U(13), DemoTenants.Acme, [DemoRoles.LineGuest], "Lale Lines",
        "Read-only plant visitor: no Line 2, no feed chain, no manuals; the relation graph shows only what she may traverse.");
    public static readonly Persona Kenji = new("kenji", U(14), DemoTenants.Acme, [DemoRoles.Manager], "Kenji Tanaka",
        "Manager in Tokyo (zoneinfo claim Asia/Tokyo): today and this week end at Tokyo midnight.", Zone: "Asia/Tokyo");
    public static readonly Persona Carla = new("carla", U(15), DemoTenants.Acme, [DemoRoles.Manager], "Carla Diaz",
        "Manager in Chicago (zoneinfo claim America/Chicago, US formats): Sunday weeks, 15 hours behind Kenji.", Locale: "en-US",
        Zone: "America/Chicago");

    public static IReadOnlyList<Persona> All { get; } =
        [Admin, Manager, Clerk, Rep, Viewer, Mixed, Globex, Ayse, Plant, Trainee, Inactive, Ops, Lines, Kenji, Carla];

    public static Persona? Find(string id) => All.FirstOrDefault(p => p.Id == id);

    private static Guid U(int n) => Guid.Parse($"de000000-0000-4000-8000-{n:D12}");
}
