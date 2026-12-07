using Keel.Runtime.I18n;

namespace Keel.Runtime.Ai;

/// <summary>
/// One structured-output completion: the system blocks (in order; <see cref="AiTextBlock.Cache"/> places a prompt-cache breakpoint
/// after the block), the user turn and the JSON schema the answer must follow. Nothing else of the model's output is used.
/// </summary>
public sealed record AiRequest(IReadOnlyList<AiTextBlock> System, string User, string Schema, int MaxTokens);

/// <summary>A system text block; <see cref="Cache"/>: end of a stable prefix (<c>cache_control: ephemeral</c>).</summary>
public sealed record AiTextBlock(string Text, bool Cache = false);

/// <summary>Why the model stopped. Only <see cref="EndTurn"/> carries a usable answer.</summary>
public enum AiStopReason : byte { EndTurn, Refusal, MaxTokens, Other }

/// <summary>Token usage of one call (logged at debug level; no content).</summary>
public readonly record struct AiUsage(long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens);

/// <summary>The completion: stop reason, the answer text (the last text block; null when none) and usage.</summary>
public sealed record AiResponse(AiStopReason StopReason, string? Text, AiUsage Usage, string? Model = null);

/// <summary>
/// The model call behind natural-language filters. The default implementation is <see cref="AnthropicMessagesClient"/> (Claude Messages
/// API over <see cref="HttpClient"/>); hosts and tests register their own (e.g. a deterministic fake). Implementations throw
/// <see cref="KeelAiException"/> for transport failures (busy, timeout, unavailable) and return refusals / truncation as stop reasons.
/// </summary>
public interface IKeelAiClient
{
    Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// A client-safe AI failure (<see cref="AiMessageCodes"/>): 400 bad input, 422 no usable filter / refusal / truncation, 429 rate limit,
/// 503 provider busy / timeout / unavailable. Messages never contain model output or provider error bodies.
/// </summary>
public sealed class KeelAiException : KeelException
{
    public KeelAiException(int statusCode, string code, params ReadOnlySpan<(string Name, string Value)> args)
        : base(statusCode, TextSource.Format(MessageCodes.Template(code), args))
    {
        Code = code;
        var list = new MessageArg[args.Length];
        for (var i = 0; i < args.Length; i++) list[i] = new MessageArg(args[i].Name, args[i].Value);
        Args = list;
    }

    /// <summary>Seconds a client should wait (429 / 503 busy), when known.</summary>
    public int? RetryAfterSeconds { get; init; }

    public static KeelAiException NoFilter() => new(422, AiMessageCodes.NoFilter);
    public static KeelAiException Invalid() => new(422, AiMessageCodes.Invalid);
    public static KeelAiException Refused() => new(422, AiMessageCodes.Refused);
    public static KeelAiException TooComplex() => new(422, AiMessageCodes.TooComplex);
    public static KeelAiException Busy(int? retryAfter = null) => new(503, AiMessageCodes.Busy) { RetryAfterSeconds = retryAfter };
    public static KeelAiException Timeout() => new(503, AiMessageCodes.Timeout);
    public static KeelAiException Unavailable() => new(503, AiMessageCodes.Unavailable);
}
