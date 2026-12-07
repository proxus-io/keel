using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Keel.Runtime.Ai;

/// <summary>Settings of <see cref="AnthropicMessagesClient"/>. The API key stays on the server (never written to meta or responses).</summary>
public sealed record AnthropicClientOptions(string ApiKey, string Model, string? Effort, TimeSpan Timeout, bool Fallbacks,
    string BaseUrl = AnthropicMessagesClient.DefaultBaseUrl);

/// <summary>
/// Minimal Claude Messages API client (<c>POST /v1/messages</c>, non-streaming) over <see cref="HttpClient"/>, written with
/// <see cref="Utf8JsonWriter"/> and read with <see cref="JsonDocument"/>: no serializer, no reflection, Native-AOT clean. (The official
/// <c>Anthropic</c> NuGet package, MIT, produces IL2026/IL3050 trim/AOT warnings — reflection-based System.Text.Json — so Keel does not
/// reference it.) Each request: the system blocks with <c>cache_control</c> breakpoints where <see cref="AiTextBlock.Cache"/>, one user
/// turn, structured output (<c>output_config.format</c> = the request's JSON schema), <c>output_config.effort</c> when configured, and —
/// for models that support them — server-side refusal fallbacks (<c>fallbacks: "default"</c>, beta <c>server-side-fallback-2026-07-01</c>).
/// Thinking is left to the model's default (Claude Opus 5.5 cannot disable it); no assistant prefill, no forced tool use.
/// HTTP 429 / 529 ⇒ <see cref="KeelAiException.Busy"/>, timeout ⇒ <see cref="KeelAiException.Timeout"/>, anything else ⇒
/// <see cref="KeelAiException.Unavailable"/>; provider error bodies are never surfaced (the status is reported to the caller-supplied log).
/// </summary>
public sealed class AnthropicMessagesClient(HttpClient http, AnthropicClientOptions options, Action<int>? onHttpError = null) : IKeelAiClient
{
    public const string DefaultBaseUrl = "https://api.anthropic.com";
    public const string ApiVersion = "2026-10-21";
    public const string FallbackBeta = "server-side-fallback-2026-07-01";

    /// <summary>Models documented to accept <c>fallbacks: "default"</c>; other models are called without it.</summary>
    public static bool SupportsFallbacks(string model) =>
        model is "claude-opus-5-5" or "claude-opus-5" or "claude-sonnet-5-5" or "claude-fable-5-1" or "claude-fable-5-2";

    public async Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
    {
        var fallbacks = options.Fallbacks && SupportsFallbacks(options.Model);
        using var message = new HttpRequestMessage(HttpMethod.Post, options.BaseUrl.TrimEnd('/') + "/v1/messages")
        {
            Content = new ByteArrayContent(WriteBody(request, options.Model, options.Effort, fallbacks)),
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        message.Headers.Add("x-api-key", options.ApiKey);
        message.Headers.Add("anthropic-version", ApiVersion);
        if (fallbacks) message.Headers.Add("anthropic-beta", FallbackBeta);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);
        HttpResponseMessage response;
        byte[] body;
        try
        {
            response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            body = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw KeelAiException.Timeout();
        }
        catch (HttpRequestException)
        {
            throw KeelAiException.Unavailable();
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                onHttpError?.Invoke(status);
                throw status is 429 or 529
                    ? KeelAiException.Busy(RetryAfter(response))
                    : status is (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.GatewayTimeout ? KeelAiException.Timeout() : KeelAiException.Unavailable();
            }
            return ParseResponse(body);
        }
    }

    private static int? RetryAfter(HttpResponseMessage response) =>
        response.Headers.RetryAfter?.Delta is { } delta ? (int)Math.Clamp(Math.Ceiling(delta.TotalSeconds), 1, 3600) : null;

    /// <summary>The request JSON (public for tests: cache breakpoint placement, no prefill, structured output).</summary>
    public static byte[] WriteBody(AiRequest request, string model, string? effort, bool fallbacks)
    {
        var buffer = new ArrayBufferWriter<byte>(16 * 1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("model", model);
            w.WriteNumber("max_tokens", request.MaxTokens);
            w.WriteStartArray("system");
            foreach (var block in request.System)
            {
                w.WriteStartObject();
                w.WriteString("type", "text");
                w.WriteString("text", block.Text);
                if (block.Cache)
                {
                    w.WriteStartObject("cache_control");
                    w.WriteString("type", "ephemeral");
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("messages");
            w.WriteStartObject();
            w.WriteString("role", "user");
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", request.User);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteStartObject("output_config");
            if (effort is { Length: > 0 }) w.WriteString("effort", effort);
            w.WriteStartObject("format");
            w.WriteString("type", "json_schema");
            w.WritePropertyName("schema");
            using (var schema = JsonDocument.Parse(request.Schema)) schema.RootElement.WriteTo(w);
            w.WriteEndObject();
            w.WriteEndObject();
            if (fallbacks) w.WriteString("fallbacks", "default");
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Reads a Messages API response: <c>stop_reason</c> first (refusal / max_tokens / context exhaustion carry no usable answer), then the
    /// last <c>text</c> block (after any <c>thinking</c> or <c>fallback</c> blocks) and <c>usage</c>. Malformed ⇒ <see cref="KeelAiException.Unavailable"/>.
    /// </summary>
    public static AiResponse ParseResponse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 64 });
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw KeelAiException.Unavailable();
            var stop = root.TryGetProperty("stop_reason", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            var reason = stop switch
            {
                "end_turn" or "stop_sequence" => AiStopReason.EndTurn,
                "refusal" => AiStopReason.Refusal,
                "max_tokens" or "model_context_window_exceeded" => AiStopReason.MaxTokens,
                _ => AiStopReason.Other,
            };
            string? text = null;
            if (reason == AiStopReason.EndTurn && root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                foreach (var block in content.EnumerateArray())
                    if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var type) && type.ValueEquals("text")
                        && block.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        text = t.GetString();
            var usage = root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object
                ? new AiUsage(Long(u, "input_tokens"), Long(u, "output_tokens"), Long(u, "cache_read_input_tokens"), Long(u, "cache_creation_input_tokens"))
                : default;
            var model = root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            return new AiResponse(reason, text, usage, model);
        }
        catch (JsonException)
        {
            throw KeelAiException.Unavailable();
        }
    }

    private static long Long(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
