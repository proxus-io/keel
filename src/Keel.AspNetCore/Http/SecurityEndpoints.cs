using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keel.AspNetCore.Auth;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Administrative security tools under <c>/api/security</c> (<see cref="KeelSecurityToolsOptions"/>):
/// <list type="bullet">
/// <item><c>POST explain</c>: why a role set may or may not do an operation on an entity (decision, role contributions, merged criteria,
/// displayed SQL with labelled parameters, RLS note), optionally on one object (found / readable / writable / deletable and each object
/// rule's match — never values) and for one member or action.</item>
/// <item><c>GET matrix[?combine=A,B]</c>: the role × entity matrix (static per model: strong ETag, <c>Cache-Control: private, no-cache</c>).</item>
/// <item><c>POST view-as</c>: an HMAC token (≤ 30 min) for read-only "view as" (<see cref="ViewAsGate"/>); every start writes one
/// <c>Keel.Security</c> audit row (hash-chained, with the reason) and log event 61.</item>
/// </list>
/// The guard is the first statement of every handler — before the body or any route or query value is read — so a non-administrator
/// (or any caller while the tools are off) always gets the same 403 body, whatever it sent. Log event 60 records actor, roles and entity,
/// never results.
/// </summary>
internal static partial class SecurityEndpoints
{
    private static readonly ConditionalWeakTable<SecurityEngine, SecurityMatrixResult> Matrices = [];

    /// <summary>403 <c>keel.forbidden.securityTools</c> unless the caller is administrative and the tools are enabled.</summary>
    internal static void Guard(KeelCall call)
    {
        if (!call.Permissions.IsAdministrative || !call.Runtime.Options.Security.Tools)
            throw new KeelForbiddenException(MessageCodes.Template(MessageCodes.ForbiddenSecurityTools)) { Code = MessageCodes.ForbiddenSecurityTools };
    }

    public static async Task ExplainAsync(KeelCall call)
    {
        Guard(call);
        var runtime = call.Runtime;
        ExplainRequest request;
        using (var body = await call.ReadBodyAsync()) request = ExplainJson.ParseExplain(body.WrittenSpan);
        var entity = runtime.Registry.Find(request.EntityId) is { Kind: not EntityKind.Parameters } e ? e
            : throw new KeelQueryException("Unknown entity.") { Field = "entityId" };
        call.Describe(Keel.Runtime.Diagnostics.KeelInstrumentation.EntityTag, entity.Id);
        if (request.Member is { } member && entity.FindMember(member) is null && entity.FindCalculated(member) is null) throw new KeelQueryException("Unknown member.") { Field = "member" };
        ActionDescriptor? action = null;
        if (request.Operation == ExplainOperation.Execute)
        {
            action = request.ActionId is { } id && runtime.Registry.FindAction(id) is { } a && a.EntityId == entity.Id ? a
                : throw new KeelQueryException("'actionId' must name an action of the entity.") { Field = "actionId" };
        }
        else if (request.ActionId is not null) throw new KeelQueryException("'actionId' is only used with operation 'execute'.") { Field = "actionId" };
        if (request.ObjectId is not null && (entity.Kind != EntityKind.Entity || entity.Key is null))
            throw new KeelQueryException("'objectId' is only supported for entities with a key.") { Field = "objectId" };
        LogExplain(runtime.Logger, call.User.UserId, string.Join(',', request.Roles), entity.Id, ExplainJson.Name(request.Operation));

        var x = PermissionExplainer.Explain(runtime.Security, request.Roles, entity, request.Operation, request.Member, action);
        var probe = request.ObjectId is { } objectId ? await ProbeAsync(call, entity, objectId, request, x, action) : null;
        await using var response = new JsonResponse();
        ExplainJson.Explanation(response.Writer, runtime, call, entity, request, x, action, probe);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>
    /// One SELECT of the object in the caller's tenant (system permissions, so a missing and a foreign object are the same
    /// <c>found:false</c>; RLS applies through the caller's tenant) with boolean flags only: the explained role set's read, read∧write and
    /// read∧delete predicates, each object rule and the action's target criteria, evaluated with <c>currentUserId</c> = the explained
    /// user (or the empty GUID). Member values are selected by the shared builder but never returned.
    /// </summary>
    private static async Task<ObjectProbe> ProbeAsync(KeelCall call, EntityDescriptor entity, Guid objectId, ExplainRequest request,
        PermissionExplanation x, ActionDescriptor? action)
    {
        var runtime = call.Runtime;
        var p = runtime.Security.For(x.KnownRoles).For(entity);
        var flags = new List<CriteriaNode>
        {
            p.ReadPredicate,
            CriteriaSimplifier.And([p.ReadPredicate, p.WritePredicate]),
            CriteriaSimplifier.And([p.ReadPredicate, p.DeletePredicate]),
        };
        var rules = new List<(string Role, int Index)>();
        foreach (var c in x.Contributions)
            foreach (var o in c.ObjectRules)
            {
                rules.Add((c.Role, o.Index));
                flags.Add(o.Rule.Criteria);
            }
        var target = action is not null && ActionCriteria.Has(action);
        if (target) flags.Add(ActionCriteria.Of(action!));
        var context = new CriteriaContext(request.UserId ?? Guid.Empty, call.Context.TenantId, call.Context.Now);
        var postgres = runtime.Postgres;
        var spec = postgres.Compiler.BuildGetForView(entity, objectId, SystemPermissions.For(runtime.Registry).For(entity), context, flags);
        var rows = await postgres.ReadRowsAsync(spec, context, call.Aborted);
        if (rows.Count == 0) return new ObjectProbe(false, false, false, false, [], null);
        var values = new List<bool>(flags.Count);
        for (var i = 0; i < spec.Columns.Count; i++)
            if (spec.Columns[i] is { Kind: SqlColumnKind.Capability, IsInternal: true }) values.Add(!rows[0][i].IsNull && rows[0][i].AsBoolean);
        return new ObjectProbe(true, values[0], values[1], values[2],
            [.. rules.Select((r, i) => (r.Role, r.Index, values[3 + i]))], target ? values[^1] : null);
    }

    public static async Task MatrixAsync(KeelCall call)
    {
        Guard(call);
        var runtime = call.Runtime;
        var combine = Combine(call.Http.Request.Query["combine"].ToString());
        var matrix = Matrices.GetValue(runtime.Security, static s => SecurityMatrix.Build(s));
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("roles");
        foreach (var role in matrix.Roles) w.WriteStringValue(role);
        w.WriteEndArray();
        w.WriteStartArray("entities");
        foreach (var e in matrix.Entities)
        {
            w.WriteStartObject();
            w.WriteString("id", e.Id);
            w.WriteString("caption", call.Text.Entity(e));
            w.WriteString("kind", e.Kind == EntityKind.Telemetry ? "telemetry" : "entity");
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("cells");
        foreach (var c in matrix.Cells) ExplainJson.Cell(w, c);
        w.WriteEndArray();
        if (combine.Count > 0)
        {
            w.WriteStartObject("combined");
            w.WriteStartArray("roles");
            foreach (var role in combine.Where(r => runtime.Security.FindRole(r) is not null).Order(StringComparer.Ordinal)) w.WriteStringValue(role);
            w.WriteEndArray();
            w.WriteStartArray("unknown");
            foreach (var role in combine.Where(r => runtime.Security.FindRole(r) is null).Order(StringComparer.Ordinal)) w.WriteStringValue(role);
            w.WriteEndArray();
            w.WriteStartArray("cells");
            foreach (var c in SecurityMatrix.Combine(runtime.Security, combine)) ExplainJson.Cell(w, c);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        else w.WriteNull("combined");
        w.WriteEndObject();
        await w.FlushAsync(call.Aborted);
        var etag = "\"" + Convert.ToHexStringLower(SHA256.HashData(response.Written.Span)) + "\"";
        call.Http.Response.Headers.ETag = etag;
        call.Http.Response.Headers.CacheControl = "private, no-cache";
        if (call.Http.Request.Headers.IfNoneMatch.ToString() == etag)
        {
            call.Http.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        await response.SendAsync(call.Http);
    }

    private static List<string> Combine(string? text)
    {
        var roles = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return roles;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > ViewAsToken.MaxRoleLength) throw new KeelQueryException("'combine' must list role names.");
            if (roles.Count == ExplainJson.MaxRoles) throw new KeelQueryException($"'combine' lists at most {ExplainJson.MaxRoles} roles.");
            if (!roles.Contains(part, StringComparer.Ordinal)) roles.Add(part);
        }
        return roles;
    }

    public static async Task ViewAsAsync(KeelCall call)
    {
        Guard(call);
        var runtime = call.Runtime;
        var options = runtime.Options.Security;
        if (options.ViewAsKey is not { Length: >= 32 } key) throw new KeelNotFoundException("Unknown endpoint.");
        ViewAsRequest request;
        using (var body = await call.ReadBodyAsync()) request = ExplainJson.ParseViewAs(body.WrittenSpan);
        if (request.Roles.Count == 0) throw new KeelQueryException("'roles' must name at least one role.") { Field = "roles" };
        if (request.Roles.FirstOrDefault(r => runtime.Security.FindRole(r) is null) is { } unknown)
            throw new KeelQueryException($"Unknown role '{unknown}'.") { Field = "roles" };
        var now = runtime.Time.GetUtcNow();
        var expires = now + (options.ViewAsDuration > TimeSpan.FromMinutes(KeelSecurityToolsOptions.MaxViewAsMinutes)
            ? TimeSpan.FromMinutes(KeelSecurityToolsOptions.MaxViewAsMinutes) : options.ViewAsDuration);
        expires = DateTimeOffset.FromUnixTimeSeconds(expires.ToUnixTimeSeconds());
        var claims = new ViewAsClaims(call.User.TenantId, call.User.UserId, request.Roles, request.UserId, request.UserName, expires, Guid.CreateVersion7());

        await using (var session = call.OpenSession())
        {
            session.AuditReason = request.Reason;
            session.RecordSecurityAudit(claims.Id, AuditChanges(claims));
            await session.CommitAsync(call.Aborted);
        }
        LogViewAs(runtime.Logger, call.User.UserId, string.Join(',', request.Roles), request.UserId, expires, claims.Id);

        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteString("token", ViewAsToken.Create(key, claims));
        w.WriteString("expiresAt", expires);
        w.WriteStartArray("roles");
        foreach (var role in request.Roles) w.WriteStringValue(role);
        w.WriteEndArray();
        if (request.UserId is { } user) w.WriteString("userId", user); else w.WriteNull("userId");
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary><c>[{"a":"$viewAs","roles":[..],"user":uuid|null,"exp":"..."}]</c> (the audit row of a view-as start).</summary>
    private static string AuditChanges(ViewAsClaims claims)
    {
        using var buffer = new PooledBufferWriter(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteString("a", "$viewAs");
            w.WriteStartArray("roles");
            foreach (var role in claims.Roles) w.WriteStringValue(role);
            w.WriteEndArray();
            if (claims.UserId is { } user) w.WriteString("user", user); else w.WriteNull("user");
            w.WriteString("exp", claims.ExpiresAt);
            w.WriteEndObject();
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [LoggerMessage(EventId = 60, Level = LogLevel.Information,
        Message = "Security explain by {Actor} for roles [{Roles}] on {Entity} ({Operation}).")]
    private static partial void LogExplain(ILogger logger, Guid actor, string roles, string entity, string operation);

    [LoggerMessage(EventId = 61, Level = LogLevel.Warning,
        Message = "View-as started by {Actor} as roles [{Roles}] (user {ViewedUser}) until {ExpiresAt:o}, token {TokenId}.")]
    private static partial void LogViewAs(ILogger logger, Guid actor, string roles, Guid? viewedUser, DateTimeOffset expiresAt, Guid tokenId);
}
