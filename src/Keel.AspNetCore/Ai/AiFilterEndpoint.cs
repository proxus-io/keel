using System.Collections.Concurrent;
using System.Globalization;
using Keel.AspNetCore.Http;
using Keel.Runtime;
using Keel.Runtime.Ai;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Ai;

/// <summary>Per-user token buckets of natural-language filter calls (<see cref="KeelAiOptions.PermitsPerMinute"/>), separate from MCP's.</summary>
public sealed class KeelAiRateLimiter(TimeProvider time)
{
    private readonly Mcp.McpRateLimiter _buckets = new(time);

    public bool TryTake(Guid tenant, Guid user, KeelAiOptions options, out TimeSpan retryAfter) =>
        _buckets.TryTake(tenant, user, options.PermitsPerMinute, options.Burst, out retryAfter);
}

/// <summary>
/// <c>POST /api/ai/filter/{entityId}</c> <c>{"text":"..","locale"?:"tr","timeZone"?:"Europe/Istanbul"}</c> ⇒
/// <c>{"criteria":{..},"explanation":"..","warnings":[..]}</c>. 404 unless <see cref="KeelAiOptions.IsActive"/>; 403 when the caller cannot
/// read the entity. The prompt describes only the fields the caller's advanced filter builder offers (<see cref="AiFilterFields"/>), and the
/// answer is accepted only as criteria that pass the same validation as a client query in user mode (<see cref="AiFilterOutput"/>): a
/// prompt injection in the text can at most produce a filter the caller could have built by hand, and nothing is applied until the user
/// confirms it in the builder. Limits: text length, per-user rate limit (429 + Retry-After), provider timeout, modest <c>max_tokens</c>.
/// Token usage is logged at debug level (counts only; never the text, prompt or answer).
/// </summary>
internal static partial class AiFilterEndpoint
{
    private const int MaxBodyBytes = 16 * 1024;
    private const int MaxContexts = 1024;
    private static readonly ConcurrentDictionary<(EffectivePermissions, string, string), string> Contexts = new();

    public static async Task FilterAsync(KeelCall call)
    {
        var runtime = call.Runtime;
        var options = runtime.Options.Ai;
        if (!options.IsActive) throw new KeelNotFoundException();
        var entity = call.Entity();
        if (!call.Permissions.For(entity).CanRead) throw KeelForbiddenException.For(MessageCodes.ForbiddenRead, entity);
        var http = call.Http;
        if (!http.RequestServices.GetRequiredService<KeelAiRateLimiter>().TryTake(call.User.TenantId, call.User.UserId, options, out var wait))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Max(1, wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            throw new KeelAiException(StatusCodes.Status429TooManyRequests, AiMessageCodes.RateLimited);
        }

        string? rawText, locale, timeZone;
        using (var body = await RequestBody.ReadJsonAsync(http, MaxBodyBytes)) (rawText, locale, timeZone) = AiFilterRequest.Read(body.WrittenSpan);
        var text = AiFilterPrompt.NormalizeText(rawText, options.MaxTextLength);
        var texts = locale is not null && runtime.Catalog.Locales.Contains(locale, StringComparer.OrdinalIgnoreCase) ? runtime.Catalog.For(locale) : call.Text;
        var (zone, zoneName) = Zone(timeZone ?? call.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(call.Context.Now, zone).DateTime);

        var fields = AiFilterFields.For(runtime.Registry, entity, call.Permissions);
        var relations = AiFilterRelations.For(runtime.Registry, entity, call.Permissions);
        // Object sets are per user (personal sets): offered in the volatile user turn, resolved for this caller, never cached.
        var visible = ObjectSetWriter.Effective((await ObjectSetEndpoints.VisibleAsync(call)).Where(s => ReferenceEquals(s.Target, entity)))
            .Take(AiFilterSets.MaxSets).ToList();
        var sets = visible.Select(s => new AiFilterSet(s.Definition.Name, ObjectSetWriter.Caption(texts, s.Definition))).ToList();
        if (fields.Count == 0 && relations.Count == 0 && sets.Count == 0) throw KeelAiException.NoFilter();
        var context = ContextOf(call.Permissions, entity, fields, relations, texts);
        var request = AiFilterPrompt.Build(context, AiFilterPrompt.User(text, today, zoneName, texts.Locale, sets), options.MaxTokens);

        AiResponse response;
        try
        {
            response = await http.RequestServices.GetRequiredService<IKeelAiClient>().CompleteAsync(request, call.Aborted);
        }
        catch (KeelAiException ex) when (ex.RetryAfterSeconds is { } seconds)
        {
            http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            throw;
        }
        var u = response.Usage;
        LogUsage(runtime.Logger, entity.Id, response.StopReason, u.InputTokens, u.OutputTokens, u.CacheReadTokens, u.CacheWriteTokens);
        var answer = response.StopReason switch
        {
            AiStopReason.Refusal => throw KeelAiException.Refused(),
            AiStopReason.MaxTokens => throw KeelAiException.TooComplex(),
            AiStopReason.EndTurn when response.Text is { Length: > 0 } t => t,
            _ => throw KeelAiException.Unavailable(),
        };
        var criteriaContext = call.Context with
        {
            Sets = new Keel.Runtime.ObjectSets.ResolvedObjectSets(visible.ToDictionary(s => s.Definition.Name, StringComparer.Ordinal)),
        };
        var result = AiFilterOutput.Convert(answer, entity, fields, texts, new Keel.Runtime.Query.FieldResolver(runtime.Registry), call.Permissions,
            criteriaContext, relations, sets);

        await using var output = new JsonResponse();
        var w = output.Writer;
        w.WriteStartObject();
        w.WritePropertyName("criteria");
        w.WriteRawValue(result.CriteriaJson, skipInputValidation: true);
        w.WriteString("explanation", result.Explanation);
        w.WriteStartArray("warnings");
        foreach (var warning in result.Warnings) w.WriteStringValue(warning);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(http);
        await output.SendAsync(http);
    }

    /// <summary>The cached model context of (role set, entity, locale): deterministic bytes keep the provider's prompt cache warm.</summary>
    private static string ContextOf(EffectivePermissions permissions, Keel.Metadata.EntityDescriptor entity, IReadOnlyList<AiFilterField> fields,
        IReadOnlyList<AiFilterRelation> relations, TextSource texts)
    {
        var key = (permissions, entity.Id, texts.Locale);
        if (Contexts.TryGetValue(key, out var cached)) return cached;
        if (Contexts.Count > MaxContexts) Contexts.Clear();
        return Contexts.GetOrAdd(key, _ => AiFilterPrompt.Context(entity, fields, texts, relations));
    }

    private static (TimeZoneInfo Zone, string Name) Zone(string? id)
    {
        if (id is { Length: > 0 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '+')
            && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
            return (zone, id);
        return (TimeZoneInfo.Utc, "UTC");
    }

    [LoggerMessage(EventId = 400, Level = LogLevel.Debug,
        Message = "AI filter {Entity}: stop {StopReason}, tokens in {InputTokens} out {OutputTokens} cache read {CacheReadTokens} cache write {CacheWriteTokens}")]
    private static partial void LogUsage(ILogger logger, string entity, AiStopReason stopReason, long inputTokens, long outputTokens,
        long cacheReadTokens, long cacheWriteTokens);
}
