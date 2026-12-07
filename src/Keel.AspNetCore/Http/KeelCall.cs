using System.Diagnostics;
using System.Text.Json;
using Keel.AspNetCore.Auth;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Http;

/// <summary>One authenticated Keel API call: the runtime, the caller (<see cref="CurrentUser"/>), its effective permissions and
/// the criteria context (user, tenant, request time).</summary>
public sealed partial class KeelCall
{
    internal KeelCall(HttpContext http, KeelRuntime runtime, CurrentUser user, Activity? activity = null)
    {
        Activity = activity;
        Http = http;
        Runtime = runtime;
        User = user;
        Context = CriteriaContext.For(user, runtime.Time.GetUtcNow());
        Permissions = runtime.Security.For(user);
    }

    public HttpContext Http { get; }
    public KeelRuntime Runtime { get; }
    public CurrentUser User { get; }
    public CriteriaContext Context { get; private set; }
    public EffectivePermissions Permissions { get; }
    public CancellationToken Aborted => Http.RequestAborted;

    /// <summary>Set when an administrator views the API as other roles (<c>X-Keel-View-As</c>, see <see cref="ViewAsGate"/>):
    /// <see cref="User"/> and <see cref="Permissions"/> are then those of the viewed roles, and every session is read-only.</summary>
    public ViewAsInfo? ViewAs { get; internal init; }

    /// <summary>The caller as resolved by the user directory (token and database roles, email); null when <c>Keel:Users</c> is off.
    /// Under view-as it still describes the administrator, not the viewed roles.</summary>
    public Users.ResolvedCaller? Caller { get; internal init; }

    /// <summary><see cref="HttpContext.Items"/> key of an in-process identity (<see cref="RunAsIdentity"/>), set only by framework code.</summary>
    internal const string RunAsItem = "Keel.RunAs";

    /// <summary>Set when framework code runs this call on a user's behalf (scheduled reports): no token, no view-as.</summary>
    internal RunAsIdentity? RunAs { get; init; }

    private TextSource? _text;

    /// <summary>The caller's locale (<see cref="I18n.LocaleResolver"/>; always one of the catalog's locales).</summary>
    public string Locale => Text.Locale;

    /// <summary>Texts in the caller's locale (captions and messages).</summary>
    public TextSource Text => _text ??= Runtime.Catalog.For(
        I18n.LocaleResolver.Resolve(Http.Request, Http.User, Runtime.Catalog, Runtime.Options.LocaleClaim));

    /// <summary>The token's IANA time zone claim (<c>zoneinfo</c>); null when absent or implausible. The effective zone is
    /// <see cref="TimeZoneId"/>.</summary>
    public string? TimeZone => Http.User.FindFirst(Runtime.Options.TimeZoneClaim)?.Value is { Length: > 0 and <= 64 } tz
        && tz.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '+') ? tz : null;

    /// <summary>The call's <c>keel {operation}</c> span (null when nobody listens to the "Keel" activity source).</summary>
    public Activity? Activity { get; }

    /// <summary>The resolved model id of the call (entity or action) and its tag name, used as metric tag; null until resolved.</summary>
    internal string? ModelId { get; private set; }
    internal string ModelTag { get; private set; } = KeelInstrumentation.EntityTag;

    /// <summary>Records the resolved entity / action id on the span and the request metrics (model ids only, never raw URL input).</summary>
    internal void Describe(string tag, string id)
    {
        ModelId = id;
        ModelTag = tag;
        Activity?.SetTag(tag, id);
    }

    /// <summary>The entity named by the <c>{entityId}</c> route value; unknown ids are 404.</summary>
    public EntityDescriptor Entity()
    {
        var id = Http.Request.RouteValues["entityId"] as string;
        if (id is not { Length: > 0 and <= 256 } || Runtime.Registry.Find(id) is not { } entity)
            throw new KeelNotFoundException("Unknown entity.");
        Describe(KeelInstrumentation.EntityTag, entity.Id);
        return entity;
    }

    /// <summary>The <c>{id}</c> route value; anything that is not a GUID cannot exist ⇒ 404.</summary>
    public Guid ObjectId() =>
        Http.Request.RouteValues["id"] is string s && Guid.TryParse(s, out var id) ? id : throw new KeelNotFoundException();

    /// <summary>
    /// The row version of an <c>If-Match</c> header (<c>"123"</c>, <c>W/"123"</c> or <c>123</c>); null when absent or <c>*</c>.
    /// Anything else is a malformed request (400).
    /// </summary>
    public long? IfMatchVersion()
    {
        var header = Http.Request.Headers.IfMatch;
        if (header.Count == 0) return null;
        if (header.Count > 1) throw new KeelQueryException("Send a single If-Match version.");
        var text = header.ToString().Trim();
        if (text.Length == 0 || text == "*") return null;
        if (text.StartsWith("W/", StringComparison.Ordinal)) text = text[2..];
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') text = text[1..^1];
        return long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? v : throw new KeelQueryException("Invalid If-Match header: expected the object's $version.");
    }

    /// <summary>A secured unit of work for this caller (dispose it; uncommitted changes roll back).</summary>
    public Keel.Data.Postgres.KeelSession OpenSession()
    {
        var reason = AuditReason();
        var session = Keel.Data.Postgres.KeelSession.Open(Runtime.Postgres, User, Permissions, Context.Now, Http.RequestServices, Runtime.Logger, Aborted,
            Context.Time);
        session.AuditReason = reason;
        session.AuditChannel = Channel;
        session.Text = Text;
        session.ReadOnly = ViewAs is not null;
        return session;
    }

    /// <summary><see cref="HttpContext.Items"/> key of the request channel (e.g. <c>mcp</c>) recorded in the audit rows of its sessions.</summary>
    public const string ChannelItem = "Keel.Channel";

    /// <summary>How the call arrived when not through the REST API (<c>mcp</c> for MCP tool calls); null for REST.</summary>
    public string? Channel => Http.Items.TryGetValue(ChannelItem, out var value) ? value as string : null;

    public const int MaxAuditReasonLength = 500;

    /// <summary>The audit reason header (<c>Keel:Audit:ReasonHeader</c>): trimmed, control characters removed; over 500 characters ⇒ 400.</summary>
    public string? AuditReason()
    {
        var header = Http.Request.Headers[Runtime.Options.AuditReasonHeader];
        if (header.Count == 0) return null;
        var text = new string([.. header.ToString().Where(c => !char.IsControl(c))]).Trim();
        if (text.Length > MaxAuditReasonLength)
            throw new KeelQueryException($"{Runtime.Options.AuditReasonHeader} exceeds {MaxAuditReasonLength} characters.");
        return text.Length == 0 ? null : text;
    }

    internal Task<PooledBufferWriter> ReadBodyAsync() => RequestBody.ReadJsonAsync(Http, Runtime.Options.MaxRequestBodyBytes);
}

/// <summary>Runs Keel handlers: resolves the caller (401 without valid user/tenant claims) and maps errors to problem details —
/// <see cref="KeelException.StatusCode"/> (400/403/404/409/413/415) with its client-safe message, malformed JSON ⇒ 400,
/// anything else ⇒ 500 with a generic message (logged, never echoed).</summary>
internal static partial class KeelHandler
{
    /// <summary>The endpoint delegate of <paramref name="handler"/>; <paramref name="operation"/> names its span (<c>keel {operation}</c>) and
    /// tags its metrics (low cardinality: one constant per endpoint).</summary>
    public static RequestDelegate Wrap(string operation, Func<KeelCall, Task> handler)
    {
        var spanName = "keel " + operation;
        return http => RunAsync(http, operation, spanName, handler);
    }

    private static async Task RunAsync(HttpContext http, string operation, string spanName, Func<KeelCall, Task> handler)
    {
        KeelRuntime? runtime = null;
        KeelCall? call = null;
        var started = Stopwatch.GetTimestamp();
        using var activity = KeelInstrumentation.Source.StartActivity(spanName);
        activity?.SetTag(KeelInstrumentation.OperationTag, operation);
        try
        {
            runtime = http.RequestServices.GetRequiredService<KeelRuntime>();
            // In-process work on a user's behalf (schedules): the identity was resolved by framework code; never reachable from a request.
            if (http.Items.TryGetValue(KeelCall.RunAsItem, out var runAs) && runAs is RunAsIdentity identity)
            {
                call = new KeelCall(http, runtime, identity.User, activity) { RunAs = identity };
                await call.ResolveTimeAsync();
                await handler(call);
                return;
            }
            if (!KeelClaims.TryGetUser(http.User, runtime.Options.Auth, out var user))
            {
                http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
                throw new KeelHttpException(StatusCodes.Status401Unauthorized, "The token has no valid user id or tenant claim.");
            }
            Users.ResolvedCaller? caller = null;
            if (runtime.UsersActive)
            {
                caller = await runtime.Users.ResolveAsync(http.User, user, operation, http.RequestAborted);
                user = caller.User;
            }
            ViewAsInfo? viewAs = null;
            if (http.Request.Headers.TryGetValue(ViewAsGate.Header, out var viewAsHeader))
            {
                (user, viewAs) = ViewAsGate.Resolve(runtime, user, viewAsHeader.Count == 1 ? viewAsHeader.ToString() : null, operation);
                activity?.SetTag("keel.view_as", true);
                activity?.SetTag("keel.view_as.admin", viewAs.Admin.ToString("D"));
            }
            call = new KeelCall(http, runtime, user, activity) { ViewAs = viewAs, Caller = caller };
            await call.ResolveTimeAsync();
            using var scope = viewAs is null ? null : runtime.Logger.BeginScope("ViewAsAdmin:{ViewAsAdmin}", viewAs.Admin);
            await handler(call);
        }
        catch (KeelException ex)
        {
            KeelInstrumentation.Fail(activity, ex);
            await KeelProblem.WriteAsync(http, ex.StatusCode, KeelProblem.Localize(ex, call?.Text ?? TextFor(http, runtime), runtime?.Registry), ex);
        }
        catch (JsonException)
        {
            await KeelProblem.WriteAsync(http, StatusCodes.Status400BadRequest, "Malformed JSON body.");
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            // client went away
        }
        catch (Exception ex) when (Keel.Data.Postgres.PgErrors.IsTimeout(ex))
        {
            KeelInstrumentation.Fail(activity, new KeelTimeoutException());
            // statement_timeout outside a mapped call site (e.g. while streaming rows): the same clean 503 as the mapped ones.
            if (runtime is not null) LogTimeout(runtime.Logger, http.Request.Method, http.Request.Path.Value ?? "");
            var timeout = new KeelTimeoutException(ex);
            await KeelProblem.WriteAsync(http, timeout.StatusCode, KeelProblem.Localize(timeout, call?.Text, runtime?.Registry), timeout);
        }
        catch (Exception ex)
        {
            KeelInstrumentation.Fail(activity, ex);
            if (runtime is not null) LogUnhandled(runtime.Logger, http.Request.Method, http.Request.Path.Value ?? "", ex);
            await KeelProblem.WriteAsync(http, StatusCodes.Status500InternalServerError, "An unexpected error occurred.");
        }
        finally
        {
            Record(http, operation, call, activity, started);
        }
    }

    /// <summary>The caller's texts when the call could not be built (e.g. a deactivated user): locale from the request and token.</summary>
    private static TextSource? TextFor(HttpContext http, KeelRuntime? runtime) => runtime is null
        ? null
        : runtime.Catalog.For(I18n.LocaleResolver.Resolve(http.Request, http.User, runtime.Catalog, runtime.Options.LocaleClaim));

    private static void Record(HttpContext http, string operation, KeelCall? call, Activity? activity, long started)
    {
        var status = http.Response.StatusCode;
        activity?.SetTag(KeelInstrumentation.StatusCodeTag, status);
        if (status >= 500) activity?.SetStatus(ActivityStatusCode.Error);
        if (!KeelInstrumentation.RequestDuration.Enabled) return;
        var tags = new TagList
        {
            { KeelInstrumentation.OperationTag, operation },
            { KeelInstrumentation.StatusCodeTag, status },
        };
        if (call?.ModelId is { } modelId) tags.Add(call.ModelTag, modelId);
        KeelInstrumentation.RequestDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
    }

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Keel request {Method} {Path} was cancelled by the statement timeout.")]
    private static partial void LogTimeout(ILogger logger, string method, string path);

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Keel request {Method} {Path} failed.")]
    private static partial void LogUnhandled(ILogger logger, string method, string path, Exception exception);
}

/// <summary>
/// A user resolved by framework code for work on their behalf without a request (scheduled reports and subscriptions): the user with the
/// roles the directory gives them now, the zone the work is anchored in (null = the user's own resolution without a device) and the
/// audit channel.
/// </summary>
internal sealed record RunAsIdentity(CurrentUser User, string? ZoneId, string Channel = "schedule");
