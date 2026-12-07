using System.Net;
using System.Text;
using Keel.Runtime.Ai;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Tests;

/// <summary>The raw Claude Messages API client against a fake <see cref="HttpMessageHandler"/>: headers, stop reasons, usage and error mapping.</summary>
public sealed class AnthropicClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            return respond(request, cancellationToken);
        }
    }

    private static readonly AiRequest Request = new([new AiTextBlock("rules", true), new AiTextBlock("model", true)], "text", "{\"type\":\"object\"}", 100);

    private static (AnthropicMessagesClient Client, Handler Handler, List<int> Errors) Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
        string model = "claude-opus-5-5", TimeSpan? timeout = null)
    {
        var handler = new Handler(respond);
        var errors = new List<int>();
        var client = new AnthropicMessagesClient(new HttpClient(handler), new AnthropicClientOptions("sk-test", model, "low", timeout ?? TimeSpan.FromSeconds(5), true),
            errors.Add);
        return (client, handler, errors);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Success_SendsKeyVersionAndFallbackBeta_AndReadsTheLastTextBlock()
    {
        var (client, handler, _) = Client((_, _) => Task.FromResult(Json(HttpStatusCode.OK, """
            {"model":"claude-opus-5-5","stop_reason":"end_turn","content":[{"type":"thinking","thinking":""},{"type":"text","text":"{\"a\":1}"}],
             "usage":{"input_tokens":12,"output_tokens":34,"cache_read_input_tokens":1000,"cache_creation_input_tokens":0}}
            """)));
        var response = await client.CompleteAsync(Request, TestContext.Current.CancellationToken);
        Assert.Equal(AiStopReason.EndTurn, response.StopReason);
        Assert.Equal("{\"a\":1}", response.Text);
        Assert.Equal(new AiUsage(12, 34, 1000, 0), response.Usage);
        var sent = handler.Last!;
        Assert.Equal("https://api.anthropic.com/v1/messages", sent.RequestUri!.ToString());
        Assert.Equal("sk-test", sent.Headers.GetValues("x-api-key").Single());
        Assert.Equal(AnthropicMessagesClient.ApiVersion, sent.Headers.GetValues("anthropic-version").Single());
        Assert.Equal(AnthropicMessagesClient.FallbackBeta, sent.Headers.GetValues("anthropic-beta").Single());

        var (haiku, haikuHandler, _) = Client((_, _) => Task.FromResult(Json(HttpStatusCode.OK, """{"stop_reason":"end_turn","content":[]}""")), "claude-haiku-5-5");
        Assert.Null((await haiku.CompleteAsync(Request, TestContext.Current.CancellationToken)).Text);
        Assert.False(haikuHandler.Last!.Headers.Contains("anthropic-beta"));
    }

    [Fact]
    public void StopReason_IsCheckedBeforeContent()
    {
        var refusal = AnthropicMessagesClient.ParseResponse("""{"stop_reason":"refusal","stop_details":null,"content":[{"type":"text","text":"{\"partial\""}]}"""u8);
        Assert.Equal((AiStopReason.Refusal, null), (refusal.StopReason, refusal.Text));
        Assert.Equal(AiStopReason.MaxTokens, AnthropicMessagesClient.ParseResponse("""{"stop_reason":"max_tokens","content":[{"type":"text","text":"{"}]}"""u8).StopReason);
        Assert.Equal(AiStopReason.MaxTokens, AnthropicMessagesClient.ParseResponse("""{"stop_reason":"model_context_window_exceeded","content":[]}"""u8).StopReason);
        Assert.Equal(AiStopReason.Other, AnthropicMessagesClient.ParseResponse("""{"stop_reason":"pause_turn","content":[]}"""u8).StopReason);
        // A fallback model served the turn: the fallback block precedes its text.
        var fallback = AnthropicMessagesClient.ParseResponse("""{"stop_reason":"end_turn","content":[{"type":"fallback","from":{"model":"a"},"to":{"model":"b"}},{"type":"text","text":"ok"}]}"""u8);
        Assert.Equal("ok", fallback.Text);
        Assert.Equal(AiMessageCodes.Unavailable, Assert.Throws<KeelAiException>(() => AnthropicMessagesClient.ParseResponse("<html>"u8)).Code);
    }

    [Theory]
    [InlineData(429, AiMessageCodes.Busy)]
    [InlineData(529, AiMessageCodes.Busy)]
    [InlineData(500, AiMessageCodes.Unavailable)]
    [InlineData(401, AiMessageCodes.Unavailable)]
    [InlineData(400, AiMessageCodes.Unavailable)]
    [InlineData(504, AiMessageCodes.Timeout)]
    public async Task HttpErrors_BecomeFriendlyErrors_WithoutTheProviderBody(int status, string code)
    {
        var (client, _, errors) = Client((_, _) =>
        {
            var response = Json((HttpStatusCode)status, """{"type":"error","error":{"type":"x","message":"secret provider detail"}}""");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return Task.FromResult(response);
        });
        var error = await Assert.ThrowsAsync<KeelAiException>(() => client.CompleteAsync(Request, TestContext.Current.CancellationToken));
        Assert.Equal((503, code), (error.StatusCode, error.Code));
        Assert.DoesNotContain("secret", error.Message);
        Assert.Equal([status], errors);
        Assert.Equal(code == AiMessageCodes.Busy ? 7 : null, error.RetryAfterSeconds);
    }

    [Fact]
    public async Task SlowOrUnreachableProvider_TimesOut_OrIsUnavailable()
    {
        var (slow, _, _) = Client(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return Json(HttpStatusCode.OK, "{}");
        }, timeout: TimeSpan.FromMilliseconds(50));
        Assert.Equal(AiMessageCodes.Timeout, (await Assert.ThrowsAsync<KeelAiException>(() => slow.CompleteAsync(Request, TestContext.Current.CancellationToken))).Code);

        var (down, _, _) = Client((_, _) => throw new HttpRequestException("connection refused"));
        Assert.Equal(AiMessageCodes.Unavailable, (await Assert.ThrowsAsync<KeelAiException>(() => down.CompleteAsync(Request, TestContext.Current.CancellationToken))).Code);

        // The caller's own cancellation is not a provider timeout.
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow.CompleteAsync(Request, cancelled.Token));
    }
}
