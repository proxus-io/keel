using System.Net.Http;
using Keel.Runtime.Ai;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keel.AspNetCore.Ai;

/// <summary>
/// The default <see cref="IKeelAiClient"/>: the Claude Messages API with the configured key, model and effort over one pooled
/// <see cref="HttpClient"/> (connections recycled every 5 minutes for DNS changes). Without a key, or for another provider the host did
/// not register, a client that always answers 503 <c>ai.unavailable</c> (the endpoint is 404 then anyway, see <see cref="KeelAiOptions.IsActive"/>).
/// </summary>
internal static partial class KeelAiClientFactory
{
    public static IKeelAiClient Create(KeelAiOptions options, ILoggerFactory? loggers)
    {
        if (!options.IsAnthropic || options.ApiKey is not { Length: > 0 } key) return Unconfigured.Instance;
        var logger = (loggers ?? NullLoggerFactory.Instance).CreateLogger("Keel.Ai");
        var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = Timeout.InfiniteTimeSpan, // the client applies KeelAiOptions.Timeout per call
        };
        return new AnthropicMessagesClient(http, new AnthropicClientOptions(key, options.Model, options.Effort, options.Timeout, options.Fallbacks,
            options.BaseUrl), status => LogHttpError(logger, status));
    }

    private sealed class Unconfigured : IKeelAiClient
    {
        public static readonly Unconfigured Instance = new();
        public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken) => throw KeelAiException.Unavailable();
    }

    [LoggerMessage(EventId = 401, Level = LogLevel.Warning,
        Message = "Keel AI provider answered HTTP {Status}; the natural-language filter request failed (check Keel:Ai:ApiKey / Model when this persists).")]
    private static partial void LogHttpError(ILogger logger, int status);
}
