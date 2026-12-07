using System.Text.Json;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Json;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Keel.Security;

namespace Keel.AspNetCore.Http;

/// <summary><c>POST /api/security/explain</c> body.</summary>
internal sealed record ExplainRequest(IReadOnlyList<string> Roles, Guid? UserId, string EntityId, ExplainOperation Operation, Guid? ObjectId,
    string? Member, string? ActionId);

/// <summary><c>POST /api/security/view-as</c> body.</summary>
internal sealed record ViewAsRequest(IReadOnlyList<string> Roles, Guid? UserId, string? UserName, string Reason);

/// <summary>The object probe of an explanation: found, the per-object answers and each object rule's match (never member values).</summary>
internal sealed record ObjectProbe(bool Found, bool Readable, bool Writable, bool Deletable, IReadOnlyList<(string Role, int Index, bool Matches)> Rules,
    bool? TargetCriteria);

/// <summary>Strict request parsing (unknown or repeated properties ⇒ 400) and response writing of the security endpoints.</summary>
internal static class ExplainJson
{
    public const int MaxRoles = 32, MaxNameLength = 256;

    private static readonly string[] OperationNames = ["read", "write", "create", "delete", "navigate", "execute", "history", "export"];

    public static string Name(ExplainOperation op) => OperationNames[(int)op];

    public static ExplainRequest ParseExplain(ReadOnlySpan<byte> json)
    {
        List<string>? roles = null;
        Guid? userId = null, objectId = null;
        string? entityId = null, operation = null, member = null, actionId = null;
        Read(json, (string name, ref Utf8JsonReader r) =>
        {
            switch (name)
            {
                case "roles": roles = Roles(ref r); break;
                case "userId": userId = OptionalGuid(ref r, name); break;
                case "entityId": entityId = Text(ref r, name, required: true); break;
                case "operation": operation = Text(ref r, name, required: true); break;
                case "objectId": objectId = OptionalGuid(ref r, name); break;
                case "member": member = Text(ref r, name, required: false); break;
                case "actionId": actionId = Text(ref r, name, required: false); break;
                default: throw new KeelQueryException($"Unknown property '{name}'.");
            }
        });
        if (roles is null) throw new KeelQueryException("'roles' is required.");
        if (entityId is null) throw new KeelQueryException("'entityId' is required.");
        var index = Array.IndexOf(OperationNames, operation ?? throw new KeelQueryException("'operation' is required."));
        if (index < 0) throw new KeelQueryException("'operation' must be one of: " + string.Join(", ", OperationNames) + ".");
        return new ExplainRequest(roles, userId, entityId, (ExplainOperation)index, objectId, member, actionId);
    }

    public static ViewAsRequest ParseViewAs(ReadOnlySpan<byte> json)
    {
        List<string>? roles = null;
        Guid? userId = null;
        string? userName = null, reason = null;
        Read(json, (string name, ref Utf8JsonReader r) =>
        {
            switch (name)
            {
                case "roles": roles = Roles(ref r); break;
                case "userId": userId = OptionalGuid(ref r, name); break;
                case "userName": userName = Text(ref r, name, required: false); break;
                case "reason": reason = Text(ref r, name, required: false); break;
                default: throw new KeelQueryException($"Unknown property '{name}'.");
            }
        });
        if (roles is null) throw new KeelQueryException("'roles' is required.");
        reason = reason is null ? null : new string([.. reason.Where(c => !char.IsControl(c))]).Trim();
        if (reason is not { Length: > 0 and <= KeelCall.MaxAuditReasonLength })
            throw new KeelQueryException($"'reason' is required (1 to {KeelCall.MaxAuditReasonLength} characters).");
        if (userName is { Length: > Auth.ViewAsToken.MaxUserNameLength })
            throw new KeelQueryException($"'userName' exceeds {Auth.ViewAsToken.MaxUserNameLength} characters.");
        return new ViewAsRequest(roles, userId, userName, reason);
    }

    private delegate void PropertyReader(string name, ref Utf8JsonReader reader);

    private static void Read(ReadOnlySpan<byte> json, PropertyReader property)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 8 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new KeelQueryException("The body must be a JSON object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString()!;
            if (!seen.Add(name)) throw new KeelQueryException($"Property '{name}' is repeated.");
            reader.Read();
            property(name, ref reader);
        }
        if (reader.TokenType != JsonTokenType.EndObject || reader.Read()) throw new KeelQueryException("The body must be a single JSON object.");
    }

    private static List<string> Roles(ref Utf8JsonReader r)
    {
        if (r.TokenType != JsonTokenType.StartArray) throw new KeelQueryException("'roles' must be an array of role names.");
        var roles = new List<string>();
        while (r.Read() && r.TokenType != JsonTokenType.EndArray)
        {
            if (r.TokenType != JsonTokenType.String || r.GetString() is not { Length: > 0 and <= Auth.ViewAsToken.MaxRoleLength } role)
                throw new KeelQueryException("'roles' must be an array of role names.");
            if (roles.Count == MaxRoles) throw new KeelQueryException($"At most {MaxRoles} roles.");
            if (!roles.Contains(role, StringComparer.Ordinal)) roles.Add(role);
        }
        return roles;
    }

    private static Guid? OptionalGuid(ref Utf8JsonReader r, string name)
    {
        if (r.TokenType == JsonTokenType.Null) return null;
        if (r.TokenType != JsonTokenType.String || !r.TryGetGuid(out var id)) throw new KeelQueryException($"'{name}' must be a GUID.");
        return id;
    }

    private static string? Text(ref Utf8JsonReader r, string name, bool required)
    {
        if (r.TokenType == JsonTokenType.Null && !required) return null;
        if (r.TokenType != JsonTokenType.String || r.GetString() is not { Length: > 0 and <= KeelCall.MaxAuditReasonLength } text)
            throw new KeelQueryException($"'{name}' must be a non-empty string.");
        return text;
    }

    // ----------------------------------------------------------------- responses

    public static void Operations(Utf8JsonWriter w, string name, Operations ops)
    {
        w.WriteStartArray(name);
        foreach (var (flag, text) in new[] { (Keel.Security.Operations.Read, "read"), (Keel.Security.Operations.Write, "write"),
                     (Keel.Security.Operations.Create, "create"), (Keel.Security.Operations.Delete, "delete"), (Keel.Security.Operations.Navigate, "navigate") })
            if ((ops & flag) != 0) w.WriteStringValue(text);
        w.WriteEndArray();
    }

    private static void Strings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values) w.WriteStringValue(v);
        w.WriteEndArray();
    }

    /// <summary>Criteria as JSON; a constant is written as a plain boolean.</summary>
    public static void Criteria(Utf8JsonWriter w, CriteriaNode node)
    {
        if (node is ConstantNode c) w.WriteBooleanValue(c.Value);
        else CriteriaJson.Write(w, node);
    }

    private static string Policy(PermissionPolicy policy) => policy switch
    {
        PermissionPolicy.AllowAllByDefault => "allowAllByDefault",
        PermissionPolicy.ReadOnlyAllByDefault => "readOnlyAllByDefault",
        _ => "denyAllByDefault",
    };

    public static void Decision(Utf8JsonWriter w, string name, ExplainDecision d)
    {
        w.WriteStartObject(name);
        w.WriteString("result", d.Result);
        w.WriteString("code", d.Code);
        Strings(w, "roles", d.Roles);
        w.WriteString("detail", d.Detail);
        w.WriteEndObject();
    }

    public static void Explanation(Utf8JsonWriter w, KeelRuntime runtime, KeelCall call, EntityDescriptor entity, ExplainRequest request,
        PermissionExplanation x, ActionDescriptor? action, ObjectProbe? probe)
    {
        w.WriteStartObject();
        w.WriteStartObject("roles");
        Strings(w, "known", x.KnownRoles);
        Strings(w, "unknown", x.UnknownRoles);
        w.WriteEndObject();
        w.WriteBoolean("administrative", x.Administrative);
        w.WriteStartObject("entity");
        w.WriteString("id", entity.Id);
        w.WriteString("caption", call.Text.Entity(entity));
        w.WriteString("kind", entity.Kind == EntityKind.Telemetry ? "telemetry" : "entity");
        w.WriteEndObject();
        w.WriteString("operation", Name(request.Operation));
        Decision(w, "decision", x.Decision);
        w.WriteStartArray("contributions");
        foreach (var c in x.Contributions) Contribution(w, c);
        w.WriteEndArray();
        Merged(w, runtime, entity, x);
        if (entity.Kind == EntityKind.Entity)
        {
            w.WriteStartObject("rls");
            w.WriteString("table", entity.Schema + "." + entity.Table);
            w.WriteString("policy", Keel.Data.Postgres.Ddl.PostgresDdl.PolicyName);
            w.WriteBoolean("forced", true);
            w.WriteString("note", "Row-level security isolates tenants only; object criteria are enforced by the predicate above.");
            w.WriteEndObject();
        }
        else w.WriteNull("rls");
        Object(w, probe);
        if (x.Member is { } m)
        {
            w.WriteStartObject("member");
            w.WriteString("name", m.Name);
            w.WriteBoolean("readable", m.Readable);
            w.WriteBoolean("writable", m.Writable);
            Strings(w, "reasons", m.Reasons);
            w.WriteEndObject();
        }
        else w.WriteNull("member");
        if (action is not null)
        {
            w.WriteStartObject("action");
            w.WriteString("id", action.Id);
            w.WriteString("caption", call.Text.Action(action));
            w.WriteBoolean("allowed", x.Decision.Result != PermissionExplainer.Denied);
            w.WriteString("code", x.Decision.Code);
            w.WriteString("requiredOperation", action.RequiredOperation == Keel.Security.Operations.Read ? "read" : "write");
            if (ActionCriteria.Has(action)) { w.WritePropertyName("targetCriteria"); Criteria(w, ActionCriteria.Of(action)); }
            else w.WriteNull("targetCriteria");
            w.WriteEndObject();
        }
        else w.WriteNull("action");
        w.WriteEndObject();
    }

    private static void Contribution(Utf8JsonWriter w, RoleContribution c)
    {
        w.WriteStartObject();
        w.WriteString("role", c.Role);
        w.WriteBoolean("administrative", c.Administrative);
        w.WriteString("policy", Policy(c.Policy));
        Operations(w, "policyGrants", c.PolicyGrants);
        Operations(w, "typeAllow", c.TypeAllow);
        Operations(w, "typeDeny", c.TypeDeny);
        w.WriteStartArray("objectRules");
        foreach (var o in c.ObjectRules)
        {
            w.WriteStartObject();
            w.WriteNumber("index", o.Index);
            w.WriteBoolean("deny", o.Rule.Deny);
            Operations(w, "operations", o.Rule.Operations);
            w.WritePropertyName("criteria");
            Criteria(w, o.Rule.Criteria);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("memberRules");
        foreach (var m in c.MemberRules)
        {
            w.WriteStartObject();
            w.WriteBoolean("deny", m.Deny);
            Operations(w, "operations", m.Operations);
            Strings(w, "members", m.Members);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (c.ActionAllowed is null && !c.ActionDenied) w.WriteNull("action");
        else
        {
            w.WriteStartObject("action");
            w.WriteBoolean("allowed", c.ActionAllowed == true);
            w.WriteBoolean("denied", c.ActionDenied);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    /// <summary>The merged predicate (Read / Write / Delete) and, for PostgreSQL entities, its displayed SQL with labelled parameters.</summary>
    private static void Merged(Utf8JsonWriter w, KeelRuntime runtime, EntityDescriptor entity, PermissionExplanation x)
    {
        if (x.Predicate is not { } predicate)
        {
            w.WriteNull("merged");
            return;
        }
        w.WriteStartObject("merged");
        w.WritePropertyName("criteria");
        Criteria(w, predicate);
        if (entity.Kind == EntityKind.Entity && entity.Key is not null)
        {
            var permissions = runtime.Security.For(x.KnownRoles).For(entity);
            var probe = runtime.Postgres.Compiler.BuildPredicateProbe(entity, predicate, permissions);
            w.WriteString("sql", probe.Sql);
            w.WriteStartArray("parameters");
            foreach (var p in probe.Parameters)
            {
                w.WriteStartObject();
                w.WriteString("name", p.Name);
                w.WriteString("type", Meta.MetaWriter.DataTypeName(p.DataType));
                w.WriteString("source", p.Source);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        else
        {
            w.WriteNull("sql");
            w.WriteStartArray("parameters");
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void Object(Utf8JsonWriter w, ObjectProbe? probe)
    {
        if (probe is null)
        {
            w.WriteNull("object");
            return;
        }
        w.WriteStartObject("object");
        w.WriteBoolean("found", probe.Found);
        if (probe.Found)
        {
            w.WriteBoolean("readable", probe.Readable);
            w.WriteBoolean("writable", probe.Writable);
            w.WriteBoolean("deletable", probe.Deletable);
            w.WriteStartArray("rules");
            foreach (var (role, index, matches) in probe.Rules)
            {
                w.WriteStartObject();
                w.WriteString("role", role);
                w.WriteNumber("index", index);
                w.WriteBoolean("matches", matches);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (probe.TargetCriteria is { } t) w.WriteBoolean("targetCriteria", t); else w.WriteNull("targetCriteria");
        }
        w.WriteEndObject();
    }

    /// <summary>One matrix cell (role or combined role set × entity).</summary>
    public static void Cell(Utf8JsonWriter w, MatrixCell c)
    {
        w.WriteStartObject();
        w.WriteString("role", c.Role);
        w.WriteString("entity", c.EntityId);
        w.WriteString("read", c.Read);
        w.WriteString("write", c.Write);
        w.WriteString("create", c.Create);
        w.WriteString("delete", c.Delete);
        w.WriteString("navigate", c.Navigate);
        w.WriteString("history", c.History);
        w.WriteString("export", c.Export);
        Strings(w, "memberDenies", c.MemberDenies);
        Strings(w, "deniedActions", c.DeniedActions);
        w.WriteEndObject();
    }
}
