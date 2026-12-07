using System.Text.Json;
using Keel.Data.Postgres;
using Keel.Logic;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Data;
using Keel.Runtime.Sql;
using Keel.Security;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>POST /api/actions/{actionId}</c> with <c>{ "ids": [..], "parameters": {..} }</c> runs a server action in one session:
/// <list type="number">
/// <item>Unknown action, or its entity unreadable for the caller ⇒ 404; action denied (DenyAction, or no required operation) ⇒ 403.
/// App actions (<c>{Module}.App.{Method}</c>, no entity) take no ids and are denied (403) unless administrative or allowed by AllowAction;
/// each run is audited as an <see cref="AppActionAuditEntity"/> row.</item>
/// <item>Strict body: only <c>ids</c> (distinct GUIDs, count per <see cref="Selection"/>, at most <see cref="MaxTargets"/>), <c>reason</c>
/// (string or null, sanitized like the audit reason header and winning over it; at most 500 characters; required and non-empty for
/// transitions with <c>RequireReason</c> ⇒ else 400 <c>errors.reason</c>) and
/// <c>parameters</c> (popup: the parameters object, unknown members 400, failed rules 400 <c>errors</c>; single choice:
/// <c>{"value": "<choice>"}</c>; simple: absent or empty).</item>
/// <item>Targets are loaded with the caller's read predicate (and write predicate for Write actions) and locked; any id missing,
/// unreadable or not writable ⇒ 404 (indistinguishable).</item>
/// <item>TargetCriteria is evaluated in SQL on every target ⇒ 400 with <c>invalidIds</c>.</item>
/// <item>The action runs, then the session commits (logic, validation, permission-checked writes) in the same transaction. Vetoes
/// (<see cref="ActionInvocation.Veto"/>) fail it with 400. State machine transitions grant their own state change on every target
/// (<see cref="Keel.Data.Postgres.KeelSession.AllowTransition"/>): the state member is otherwise not writable.</item>
/// </list>
/// Response: <c>{ "message": string|null, "refresh": true, "affected": n, "navigateTo": {"entityId","id"}|null }</c>.
/// </summary>
internal static class ActionEndpoints
{
    public const int MaxTargets = SqlCompilerOptions.MaxTake;

    /// <summary>Entity id of the audit rows of app actions (<c>{Module}.App.{Method}</c>): one <c>action</c> row per run, object id = a fresh
    /// run id, written with the commit in the tenant's hash chain (when <c>Keel:Audit:Actions</c> is on) whatever the audit policy says.</summary>
    public const string AppActionAuditEntity = "Keel.AppAction";

    public static async Task RunAsync(KeelCall call)
    {
        var actionId = call.Http.Request.RouteValues["actionId"] as string;
        var action = actionId is { Length: > 0 and <= 512 } ? call.Runtime.Registry.FindAction(actionId) : null;
        var entity = action is null || action.IsApp ? null : call.Runtime.Registry.Find(action.EntityId);
        if (action is null || (!action.IsApp && (entity is null || !call.Permissions.For(entity).CanRead))) throw new KeelNotFoundException("Unknown action.");
        call.Describe(Keel.Runtime.Diagnostics.KeelInstrumentation.ActionTag, action.Id);
        if (!call.Permissions.CanExecute(action)) throw new KeelForbiddenException($"Running '{action.Caption}' is not allowed.") { Code = MessageCodes.ForbiddenAction, Args = [MessageArg.Action(action)] };

        using var body = await call.ReadBodyAsync();
        var (ids, parameters, reason) = ParseBody(body.WrittenSpan, action);
        var transition = action.Transition;
        if (transition is { RequireReason: true } && reason is null)
            throw new KeelValidationException(
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["reason"] = [call.Text.Message(MessageCodes.ReasonRequired, MessageCodes.English[MessageCodes.ReasonRequired],
                        ("action", call.Text.Action(action)))],
                },
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["reason"] = [MessageCodes.ReasonRequired] });
        if (transition is not null) call.Describe(Keel.Runtime.Diagnostics.KeelInstrumentation.TransitionTag, transition.Id);
        var argument = action.Kind switch
        {
            ActionKind.Popup => ParametersReader.Read(parameters ?? "{}"u8.ToArray(), action.Parameters!),
            ActionKind.SingleChoice => Choice(parameters, action),
            _ => parameters is null || IsEmptyObject(parameters) ? null : throw new KeelQueryException("This action takes no parameters."),
        };

        await using var session = call.OpenSession();
        if (reason is not null) session.AuditReason = reason;
        session.FirstObjectErrorsByMember = false; // several targets: every error names its object
        var targets = new List<object>(ids.Count);
        if (ids.Count > 0 && entity is not null)
        {
            var hasCriteria = ActionCriteria.Has(action);
            var flags = hasCriteria ? [ActionCriteria.Of(action)] : Array.Empty<Keel.Criteria.CriteriaNode>();
            var write = action.RequiredOperation == Operations.Write;
            var loaded = await session.LoadManyAsync(entity, new SessionLoad
            {
                Ids = ids, Take = ids.Count, Operation = write ? Operations.Write : Operations.Read, Lock = write, Flags = flags,
            }, call.Aborted);
            if (loaded.Count != ids.Count) throw new KeelNotFoundException();
            var byKey = loaded.ToDictionary(e => e.Key);
            // Optimistic concurrency for single-object actions: the object must still have the version the client shows.
            if (ids.Count == 1 && call.IfMatchVersion() is { } version) session.ExpectVersion(byKey[ids[0]], version);
            var invalid = hasCriteria ? ids.Where(id => !byKey[id].Flags[0]).ToList() : [];
            if (invalid.Count > 0) throw new KeelActionTargetException(invalid);
            targets.AddRange(ids.Select(id => byKey[id].Object));
            if (transition is not null)
                foreach (var id in ids) session.AllowTransition(byKey[id], transition);
        }

        if (call.Runtime.Options.AuditActions && action.IsApp)
            session.RecordFrameworkAudit(AppActionAuditEntity, Guid.CreateVersion7(), Keel.Runtime.Audit.AuditOp.Action, Keel.Runtime.Audit.AuditDiff.Action(action.Id));
        else if (call.Runtime.Options.AuditActions)
            foreach (var id in ids) session.RecordAction(action, id);
        var invocation = new ActionInvocation(action, session, targets, call.Http.RequestServices, call.Aborted) { Reason = reason };
        using (var span = Keel.Runtime.Diagnostics.KeelInstrumentation.Source.StartActivity("keel action.execute"))
        {
            span?.SetTag(Keel.Runtime.Diagnostics.KeelInstrumentation.ActionTag, action.Id);
            span?.SetTag("keel.action.targets", targets.Count);
            if (transition is not null) span?.SetTag(Keel.Runtime.Diagnostics.KeelInstrumentation.TransitionTag, transition.Id);
            try
            {
                await action.Invoke(invocation, argument);
            }
            catch (Exception ex)
            {
                Keel.Runtime.Diagnostics.KeelInstrumentation.Fail(span, ex);
                throw;
            }
        }
        if (invocation.Vetoes.Count > 0)
            throw new KeelValidationException(
                new Dictionary<string, string[]>(StringComparer.Ordinal) { [""] = [.. invocation.Vetoes] },
                new Dictionary<string, string[]>(StringComparer.Ordinal) { [""] = [.. invocation.Vetoes.Select(_ => MessageCodes.Logic)] });
        await session.CommitAsync(call.Aborted);
        if (transition is not null && Keel.Runtime.Diagnostics.KeelInstrumentation.StateTransitions.Enabled)
            Keel.Runtime.Diagnostics.KeelInstrumentation.StateTransitions.Add(targets.Count,
                new KeyValuePair<string, object?>("keel.state.machine", transition.Machine.Id),
                new KeyValuePair<string, object?>("keel.state.transition", transition.Name));

        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        if (invocation.Message is { } message) w.WriteString("message", message); else w.WriteNull("message");
        w.WriteBoolean("refresh", true);
        w.WriteNumber("affected", session.Affected);
        if (invocation.NavigateTo is { } target && call.Runtime.Registry.Find(target.EntityId) is not null)
        {
            w.WriteStartObject("navigateTo");
            w.WriteString("entityId", target.EntityId);
            w.WriteString("id", target.Id);
            w.WriteEndObject();
        }
        else
        {
            w.WriteNull("navigateTo");
        }
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    private static (List<Guid> Ids, byte[]? Parameters, string? Reason) ParseBody(ReadOnlySpan<byte> json, ActionDescriptor action)
    {
        var ids = new List<Guid>();
        byte[]? parameters = null;
        string? reason = null;
        var seenIds = false;
        var seenReason = false;
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 64 });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new KeelQueryException("The body must be a JSON object.");
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var name = reader.GetString();
                reader.Read();
                switch (name)
                {
                    case "ids" when !seenIds:
                        seenIds = true;
                        if (reader.TokenType != JsonTokenType.StartArray) throw new KeelQueryException("'ids' must be an array of GUIDs.");
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        {
                            if (reader.TokenType != JsonTokenType.String || !reader.TryGetGuid(out var id))
                                throw new KeelQueryException("'ids' must be an array of GUIDs.");
                            if (ids.Contains(id)) throw new KeelQueryException("'ids' contains duplicates.");
                            if (ids.Count == MaxTargets) throw new KeelQueryException($"An action runs on at most {MaxTargets} objects.");
                            ids.Add(id);
                        }
                        break;
                    case "parameters" when parameters is null:
                        if (reader.TokenType == JsonTokenType.Null) { parameters = "{}"u8.ToArray(); break; }
                        using (var doc = JsonDocument.ParseValue(ref reader)) parameters = JsonSerializerRaw(doc.RootElement);
                        break;
                    case "reason" when !seenReason:
                        seenReason = true;
                        if (reader.TokenType == JsonTokenType.Null) break;
                        if (reader.TokenType != JsonTokenType.String) throw new KeelQueryException("'reason' must be a string or null.");
                        reason = SanitizeReason(reader.GetString()!);
                        break;
                    default:
                        throw new KeelQueryException(name is "ids" or "parameters" or "reason"
                            ? $"Duplicate property '{name}'."
                            : $"Unknown property '{(name is { Length: > 64 } ? name[..64] : name)}': the body accepts 'ids', 'parameters' and 'reason'.");
                }
            }
        }
        catch (JsonException ex)
        {
            throw new KeelQueryException("Malformed JSON body.", ex);
        }
        var expected = action.Selection switch
        {
            Selection.None when ids.Count > 0 => "This action does not take target objects.",
            Selection.Single when ids.Count != 1 => "This action needs exactly one target object.",
            Selection.Multiple when ids.Count == 0 => "This action needs at least one target object.",
            _ => null,
        };
        if (expected is not null) throw new KeelQueryException(expected);
        return (ids, parameters, reason);
    }

    /// <summary>The <c>reason</c> of the body, sanitized like the audit reason header (trimmed, control characters removed); empty ⇒ null.</summary>
    private static string? SanitizeReason(string value)
    {
        var text = new string([.. value.Where(c => !char.IsControl(c))]).Trim();
        if (text.Length > KeelCall.MaxAuditReasonLength)
            throw new KeelValidationException("reason", $"The reason exceeds {KeelCall.MaxAuditReasonLength} characters.");
        return text.Length == 0 ? null : text;
    }

    private static byte[] JsonSerializerRaw(JsonElement element) => System.Text.Encoding.UTF8.GetBytes(element.GetRawText());

    private static bool IsEmptyObject(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.EnumerateObject().Any();
    }

    /// <summary>Single choice: <c>{"value": "<choice>"}</c>; the value must be one of <see cref="ActionDescriptor.Choices"/>.</summary>
    private static string Choice(byte[]? parameters, ActionDescriptor action)
    {
        if (parameters is null) throw new KeelValidationException("value", "Choose a value.");
        using var doc = JsonDocument.Parse(parameters);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new KeelQueryException("'parameters' must be a JSON object.");
        string? value = null;
        foreach (var p in root.EnumerateObject())
        {
            if (p.Name != "value") throw new KeelQueryException($"Unknown parameter '{(p.Name.Length > 64 ? p.Name[..64] : p.Name)}'.");
            value = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
        }
        if (value is null) throw new KeelValidationException("value", "Choose a value.");
        if (!action.Choices.Any(c => string.Equals(c.Value, value, StringComparison.Ordinal)))
            throw new KeelValidationException("value", "The value is not one of the choices.");
        return value;
    }
}
