using Keel.Metadata;

namespace Keel.Runtime.Security;

/// <summary>
/// One cell of the role matrix (a role, or a combined role set, on one entity). Read / Write / Delete: <c>allow</c> (type-level, every
/// object), <c>allowExcept</c> (type-level minus object denies), <c>criteria</c> (object rules), <c>members</c> (member allows only),
/// <c>deny</c> (explicit type-level deny) or <c>none</c>. Create / Navigate: <c>allow</c>, <c>deny</c> or <c>none</c>. History / Export:
/// <c>allow</c>, <c>deny</c> (capability denied), <c>none</c> or <c>na</c> (not audited / not exportable). Telemetry Write / Delete are <c>na</c> (append-only).
/// <see cref="MemberDenies"/>: members the role set cannot read although it can read the type; <see cref="DeniedActions"/>: actions of
/// the entity denied explicitly (<c>DenyAction</c>).
/// </summary>
public sealed record MatrixCell(string Role, string EntityId, string Read, string Write, string Create, string Delete, string Navigate,
    string History, string Export, IReadOnlyList<string> MemberDenies, IReadOnlyList<string> DeniedActions);

/// <summary>The role × entity matrix: every known role (ordinal order), every entity (model order), one cell per pair.</summary>
public sealed record SecurityMatrixResult(IReadOnlyList<string> Roles, IReadOnlyList<EntityDescriptor> Entities, IReadOnlyList<MatrixCell> Cells);

/// <summary>
/// Builds the role matrix from the engine. Each cell is computed from <see cref="PermissionExplainer"/>, i.e. from the effective
/// permissions that enforce the API (<see cref="SecurityEngine.For(IEnumerable{string})"/>), so the matrix cannot disagree with
/// enforcement. Static per model: callers may cache it.
/// </summary>
public static class SecurityMatrix
{
    public const string Allow = "allow", AllowExcept = "allowExcept", Criteria = "criteria", Members = "members", Deny = "deny",
        None = "none", NotApplicable = "na";

    public static SecurityMatrixResult Build(SecurityEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var roles = engine.RoleNames.Order(StringComparer.Ordinal).ToList();
        var entities = engine.Registry.Entities.ToList();
        var cells = new List<MatrixCell>(roles.Count * entities.Count);
        foreach (var role in roles)
            foreach (var entity in entities)
                cells.Add(Cell(engine, [role], role, entity));
        return new SecurityMatrixResult(roles, entities, cells);
    }

    /// <summary>One merged cell per entity for the union of <paramref name="roles"/> (unknown names grant nothing, as in enforcement).
    /// The cell's role is the known role names joined with <c>+</c>.</summary>
    public static IReadOnlyList<MatrixCell> Combine(SecurityEngine engine, IReadOnlyList<string> roles)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(roles);
        var known = roles.Where(r => engine.FindRole(r) is not null).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var name = string.Join('+', known);
        return [.. engine.Registry.Entities.Select(e => Cell(engine, known, name, e))];
    }

    private static MatrixCell Cell(SecurityEngine engine, IReadOnlyList<string> roles, string name, EntityDescriptor entity)
    {
        string Op(ExplainOperation op) => Map(PermissionExplainer.Explain(engine, roles, entity, op).Decision);
        var effective = engine.For(roles);
        var p = effective.For(entity);
        var memberDenies = p.CanRead
            ? entity.Members.Where(m => !p.CanReadMember(m.Index)).Select(m => m.Name)
                .Concat(entity.Series.Where(s => !p.CanReadSeries(s)).Select(s => s.Name)).ToList()
            : [];
        // Ids and group ids ({Module}.*.{Method}) of the entity's actions: a group deny denies the entity's copy too.
        var actions = engine.Registry.ActionsOf(entity.Id).SelectMany(a => a.Group is { } g ? [a.Id, g] : new[] { a.Id }).ToHashSet(StringComparer.Ordinal);
        var denied = roles.Select(r => engine.FindRole(r)!).SelectMany(r => r.DeniedActions).Where(actions.Contains)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new MatrixCell(name, entity.Id, Op(ExplainOperation.Read), Op(ExplainOperation.Write), Op(ExplainOperation.Create),
            Op(ExplainOperation.Delete), Op(ExplainOperation.Navigate), Op(ExplainOperation.History), Op(ExplainOperation.Export),
            memberDenies, denied);
    }

    /// <summary>The matrix cell value of an explanation decision.</summary>
    public static string Map(ExplainDecision decision) => decision.Code switch
    {
        "administrative" or "typeAllow" or "historyForReaders" or "exportForReaders" or "capabilityAllowed" => Allow,
        "typeAllowExceptObjects" => AllowExcept,
        "objectRules" => Criteria,
        "memberOnly" => Members,
        "typeDeny" or "capabilityDenied" => Deny,
        "notAudited" or "notSupported" or "appendOnly" => NotApplicable,
        _ => decision.Result == PermissionExplainer.Denied ? None : Allow,
    };
}
