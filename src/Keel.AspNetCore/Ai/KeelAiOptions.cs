using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Ai;

/// <summary>
/// Natural-language filters (<c>Keel:Ai:*</c>, off by default): <c>POST /api/ai/filter/{entityId}</c> turns a sentence into a filter the
/// list's advanced filter builder shows for confirmation; meta carries <c>"ai":{"filter":true}</c> while active.
/// <list type="bullet">
/// <item><c>Enabled</c> (false) — serve the endpoint (off ⇒ 404 and no meta flag).</item>
/// <item><c>Provider</c> (<c>anthropic</c>) — the Claude Messages API. Any other value means the host registers its own
/// <see cref="Keel.Runtime.Ai.IKeelAiClient"/> (the Demo Center's offline <c>fake</c>, Development only).</item>
/// <item><c>ApiKey</c> — the Claude API key, else the <c>ANTHROPIC_API_KEY</c> environment variable. Server-side only. Without a key the
/// anthropic provider stays inactive.</item>
/// <item><c>Model</c> (<c>claude-opus-5-5</c>) — <c>claude-sonnet-5-5</c> or <c>claude-haiku-5-5</c> are cheaper and fast enough for this
/// extraction task.</item>
/// <item><c>Effort</c> (<c>low</c>; empty = the model's default) — <c>output_config.effort</c>.</item>
/// <item><c>Fallbacks</c> (true) — server-side refusal fallbacks (<c>fallbacks: "default"</c>) on models that support them.</item>
/// <item><c>MaxTokens</c> (2000, 256..8000), <c>MaxTextLength</c> (500, 20..2000 characters), <c>TimeoutSeconds</c> (30, 5..120).</item>
/// <item><c>RateLimit:PermitsPerMinute</c> (10; 0 = off) and <c>RateLimit:Burst</c> (5) — per-user token bucket of this node ⇒ 429.</item>
/// <item><c>BaseUrl</c> (<c>https://api.anthropic.com</c>) — an https URL (http only for loopback test servers).</item>
/// </list>
/// </summary>
public sealed class KeelAiOptions
{
    public const string AnthropicProvider = "anthropic";

    public bool Enabled { get; set; }
    public string Provider { get; set; } = AnthropicProvider;
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "claude-opus-5-5";
    public string? Effort { get; set; } = "low";
    public bool Fallbacks { get; set; } = true;
    public int MaxTokens { get; set; } = 2000;
    public int MaxTextLength { get; set; } = Keel.Runtime.Ai.AiFilterPrompt.MaxTextLength;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
    public int PermitsPerMinute { get; set; } = 10;
    public int Burst { get; set; } = 5;
    public string BaseUrl { get; set; } = Keel.Runtime.Ai.AnthropicMessagesClient.DefaultBaseUrl;

    /// <summary>Served: enabled, and either a custom provider or an API key for the Claude API.</summary>
    public bool IsActive => Enabled && (!IsAnthropic || ApiKey is { Length: > 0 });

    public bool IsAnthropic => string.Equals(Provider, AnthropicProvider, StringComparison.OrdinalIgnoreCase);

    public KeelAiOptions ReadFrom(IConfiguration section, string? environmentApiKey = null)
    {
        ArgumentNullException.ThrowIfNull(section);
        int Int(string key, int value, int min, int max) =>
            section[key] is { Length: > 0 } s ? (int)Math.Clamp(long.Parse(s, CultureInfo.InvariantCulture), min, max) : value;
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        if (section["Provider"] is { Length: > 0 } provider)
        {
            if (provider.Length > 32 || !provider.All(char.IsAsciiLetterOrDigit))
                throw new InvalidOperationException("Keel:Ai:Provider must be a short name such as 'anthropic'.");
            Provider = provider;
        }
        ApiKey = section["ApiKey"] is { Length: > 0 } key ? key : environmentApiKey is { Length: > 0 } env ? env : ApiKey;
        if (section["Model"] is { Length: > 0 } model)
        {
            if (model.Length > 100 || !model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or ':' or '@'))
                throw new InvalidOperationException("Keel:Ai:Model must be a model id such as 'claude-opus-5-5'.");
            Model = model;
        }
        if (section["Effort"] is { } effort)
        {
            if (effort.Length > 0 && effort is not ("low" or "medium" or "high" or "xhigh" or "max"))
                throw new InvalidOperationException("Keel:Ai:Effort must be low, medium, high, xhigh, max or empty.");
            Effort = effort.Length == 0 ? null : effort;
        }
        if (section["Fallbacks"] is { Length: > 0 } fallbacks) Fallbacks = bool.Parse(fallbacks);
        MaxTokens = Int("MaxTokens", MaxTokens, 256, 8000);
        MaxTextLength = Int("MaxTextLength", MaxTextLength, 20, 2000);
        Timeout = TimeSpan.FromSeconds(Int("TimeoutSeconds", (int)Timeout.TotalSeconds, 5, 120));
        PermitsPerMinute = Int("RateLimit:PermitsPerMinute", PermitsPerMinute, 0, 10_000);
        Burst = Int("RateLimit:Burst", Burst, 1, 10_000);
        if (section["BaseUrl"] is { Length: > 0 } url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)))
                throw new InvalidOperationException("Keel:Ai:BaseUrl must be an https URL.");
            BaseUrl = uri.GetLeftPart(UriPartial.Authority);
        }
        return this;
    }
}
