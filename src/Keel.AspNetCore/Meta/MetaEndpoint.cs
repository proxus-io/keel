using System.Security.Cryptography;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Runtime.Caching;
using Keel.Metadata;
using Keel.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Keel.AspNetCore.Meta;

/// <summary>A trimmed model document of one role set and its strong ETag (hash of the bytes, i.e. of model + role set).</summary>
public sealed class MetaDocument(byte[] utf8Json)
{
    public byte[] Utf8Json { get; } = utf8Json;
    public string ETag { get; } = "\"" + Convert.ToHexStringLower(SHA256.HashData(utf8Json).AsSpan(0, 16)) + "\"";

    public static MetaDocument Build(ModelRegistry registry, Keel.Runtime.Views.IViewSource views, EffectivePermissions permissions, MetaLocale? locale = null)
    {
        using var buffer = new PooledBufferWriter(32 * 1024);
        using (var w = new Utf8JsonWriter(buffer))
        {
            if (locale is null) MetaWriter.Write(w, registry, views, permissions);
            else MetaWriter.Write(w, registry, views, permissions, locale);
        }
        return new MetaDocument(buffer.WrittenSpan.ToArray());
    }
}

/// <summary>
/// <c>GET /api/meta</c> with <c>ETag</c> / <c>If-None-Match</c> (304). Documents are cached per (effective role set, locale, resolved
/// time zone / formatting locale / week start) — the security engine caches <see cref="EffectivePermissions"/> per sorted set of known roles — and, with database view layers,
/// also per layer stamp: the ETag (hash of the bytes) changes exactly when the caller's effective trimmed views or locale change. Both
/// caches are bounded (2048 entries each, least recently used evicted first); client-supplied formatting locales are restricted to known
/// languages (<see cref="Keel.Runtime.Settings.LocaleTag.FromClient"/>) and device zones to known zone ids.
/// </summary>
internal static class MetaEndpoint
{
    private const int MaxDocuments = 2048;
    private static readonly LruCache<(EffectivePermissions, string, Keel.Runtime.Time.ResolvedTime?), MetaDocument> Cache = new(MaxDocuments);
    private static readonly LruCache<(EffectivePermissions, string, string, Keel.Runtime.Time.ResolvedTime?), MetaDocument> LayeredCache = new(MaxDocuments);

    public static MetaDocument For(KeelRuntime runtime, EffectivePermissions permissions, string? locale = null, Keel.Runtime.Time.ResolvedTime? time = null)
    {
        var text = runtime.Catalog.For(locale);
        var key = (permissions, text.Locale, time);
        return Cache.GetOrAdd(key, static (k, a) => MetaDocument.Build(a.runtime.Registry, a.runtime.Views, k.Item1, new MetaLocale(a.text, a.runtime.Catalog.Locales, k.Item3?.ZoneId) { Time = k.Item3, Live = a.runtime.Options.Live.IsActive, SecurityTools = a.runtime.Options.Security.Tools, ViewAs = a.runtime.Options.Security.ViewAsEnabled, Branding = a.runtime.Options.BrandingEnabled, Import = a.runtime.Options.Import.Enabled, Bulk = a.runtime.Options.Bulk.Enabled, Settings = a.runtime.Options.Settings.Enabled, Users = a.runtime.UsersActive, Dashboards = a.runtime.Views.Dashboards, Attachments = a.runtime.Options.Attachments, FilesHardMaxBytes = a.runtime.Options.FilesHardMaxBytes, Alarms = a.runtime.AlarmsActive, AiFilter = a.runtime.Options.Ai.IsActive }), (runtime, text));
    }

    /// <summary>The caller's document: code views, or code views merged with the database layers that apply to the caller.</summary>
    public static async Task<MetaDocument> ForCallAsync(KeelCall call)
    {
        var runtime = call.Runtime;
        var rows = await runtime.ViewLayers.ApplicableAsync(call.Context, call.Permissions, call.Aborted);
        if (rows.Count == 0) return For(runtime, call.Permissions, call.Locale, call.Time);
        var views = runtime.ViewLayers.Merge(call.Context.TenantId, rows);
        var key = (call.Permissions, views.Stamp, call.Locale, call.Time);
        if (LayeredCache.TryGetValue(key, out var cached)) return cached;
        var locale = new MetaLocale(call.Text, runtime.Catalog.Locales, call.TimeZoneId) { Time = call.Time, Live = runtime.Options.Live.IsActive, SecurityTools = runtime.Options.Security.Tools, ViewAs = runtime.Options.Security.ViewAsEnabled, Branding = runtime.Options.BrandingEnabled, Import = runtime.Options.Import.Enabled, Bulk = runtime.Options.Bulk.Enabled, Settings = runtime.Options.Settings.Enabled, Users = runtime.UsersActive, Dashboards = runtime.Views.Dashboards, Attachments = runtime.Options.Attachments, FilesHardMaxBytes = runtime.Options.FilesHardMaxBytes, Alarms = runtime.AlarmsActive, AiFilter = runtime.Options.Ai.IsActive };
        return LayeredCache.GetOrAdd(key, static (k, a) => MetaDocument.Build(a.runtime.Registry, a.views, k.Item1, a.locale), (runtime, views, locale));
    }

    public static async Task GetAsync(KeelCall call)
    {
        var document = await ForCallAsync(call);
        var response = call.Http.Response;
        response.Headers.ETag = document.ETag;
        response.Headers.CacheControl = "private, no-cache";
        response.Headers.Vary = "Authorization, Accept-Language, X-Keel-Locale, X-Keel-Format-Locale, X-Keel-Time-Zone";
        if (Matches(call.Http.Request.Headers.IfNoneMatch, document.ETag))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        await JsonResponse.SendBytesAsync(call.Http, document.Utf8Json);
    }

    private static bool Matches(Microsoft.Extensions.Primitives.StringValues ifNoneMatch, string etag)
    {
        if (ifNoneMatch.Count == 0) return false;
        if (!EntityTagHeaderValue.TryParseList(ifNoneMatch, out var tags)) return false;
        foreach (var tag in tags)
            if (tag.Equals(EntityTagHeaderValue.Any) || string.Equals(tag.Tag.Value, etag, StringComparison.Ordinal)) return true;
        return false;
    }
}
