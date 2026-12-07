using System.Security.Cryptography;
using System.Text.Json;
using Keel.Data.Postgres.Branding;
using Keel.Runtime;
using Keel.Runtime.Branding;
using Keel.Runtime.Files;
using Keel.Runtime.I18n;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Tenant branding (<c>Keel:Branding:Enabled</c>): validated design tokens and raster images, never CSS.
/// <list type="bullet">
/// <item><c>GET /api/branding</c> (every user of the tenant, also under view-as): <c>{"appName","primaryColor","radius","font","theme",
/// "logoLight"|"logoDark"|"favicon": {"contentType","sha256","size"}|null,"version","canEdit"}</c>. Strong ETag over the tenant id and the
/// bytes (a 304 can never hand one tenant's document to another), <c>private, no-cache</c>; nothing is cached on the server.</item>
/// <item><c>PUT /api/branding</c> (tokens; <c>If-Match: "version"</c>, 0 = nothing stored) and <c>DELETE /api/branding</c> (reset):
/// administrators or <c>AllowBranding</c>, else 403 <c>keel.forbidden.branding</c>; audited (<c>Keel.Branding</c>) in the commit.</item>
/// <item><c>PUT|DELETE /api/branding/assets/{logoLight|logoDark|favicon}</c>: raw body, at most <c>Keel:Branding:MaxImageBytes</c>, sniffed
/// PNG / JPEG / WebP only. <c>GET</c> serves the bytes inline with <c>nosniff</c>, a sandboxing CSP and same-origin CORP; immutable
/// caching only for <c>?v=&lt;sha256&gt;</c> of the current image.</item>
/// </list>
/// </summary>
internal static class BrandingEndpoints
{
    public static async Task GetAsync(KeelCall call)
    {
        var stored = await Store(call).GetAsync(call.Context, call.Aborted);
        await SendDocumentAsync(call, stored, StatusCodes.Status200OK);
    }

    public static async Task PutAsync(KeelCall call)
    {
        Store(call);
        RequireEdit(call);
        BrandingSettings settings;
        using (var body = await RequestBody.ReadJsonAsync(call.Http, BrandingRules.MaxBodyBytes)) settings = BrandingRules.Parse(body.WrittenSpan, call.Text);
        var expected = call.IfMatchVersion();
        await using (var session = call.OpenSession())
        {
            await PgBrandingStore.SaveAsync(session, settings, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        await GetAsync(call);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        Store(call);
        RequireEdit(call);
        var expected = call.IfMatchVersion();
        await using (var session = call.OpenSession())
        {
            await PgBrandingStore.ResetAsync(session, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        await GetAsync(call);
    }

    public static async Task PutImageAsync(KeelCall call)
    {
        Store(call);
        var slot = Slot(call);
        RequireEdit(call);
        var max = call.Runtime.Options.BrandingMaxImageBytes;
        var data = await ReadImageAsync(call.Http, max);
        var type = ContentSniffer.Sniff(data.AsSpan(0, Math.Min(data.Length, ContentSniffer.HeaderBytes)));
        if (!BrandingRules.IsAllowedImage(type))
        {
            var message = call.Text.Message(MessageCodes.BrandingImage, MessageCodes.Template(MessageCodes.BrandingImage));
            throw new KeelValidationException(
                new Dictionary<string, string[]>(StringComparer.Ordinal) { [slot] = [message] },
                new Dictionary<string, string[]>(StringComparer.Ordinal) { [slot] = [MessageCodes.BrandingImage] });
        }
        await using (var session = call.OpenSession())
        {
            await PgBrandingStore.SaveImageAsync(session, slot, type!, data, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        await GetAsync(call);
    }

    public static async Task DeleteImageAsync(KeelCall call)
    {
        Store(call);
        var slot = Slot(call);
        RequireEdit(call);
        await using (var session = call.OpenSession())
        {
            if (await PgBrandingStore.DeleteImageAsync(session, slot, call.Aborted) is null) throw new KeelNotFoundException();
            await session.CommitAsync(call.Aborted);
        }
        await GetAsync(call);
    }

    public static async Task GetImageAsync(KeelCall call)
    {
        var store = Store(call);
        var slot = Slot(call);
        var image = await store.GetImageAsync(call.Context, slot, call.Aborted) ?? throw new KeelNotFoundException();
        var sha = Convert.ToHexStringLower(image.Sha256);
        var etag = "\"" + sha[..32] + "\"";
        var response = call.Http.Response;
        var headers = response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers.Vary = "Authorization, X-Keel-View-As";
        headers.ETag = etag;
        // Immutable only under the content-addressed URL of the current image; a stale ?v= must not pin other bytes to it.
        headers.CacheControl = string.Equals(call.Http.Request.Query["v"].ToString(), sha, StringComparison.Ordinal)
            ? "private, max-age=31536000, immutable" : "private, no-cache";
        if (Matches(call.Http.Request.Headers.IfNoneMatch, etag))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = image.ContentType;
        response.ContentLength = image.Data.Length;
        headers.ContentDisposition = FileNames.ContentDisposition(slot + Extension(image.ContentType), inline: true);
        await response.Body.WriteAsync(image.Data, call.Aborted);
    }

    private static PgBrandingStore Store(KeelCall call)
    {
        if (!call.Runtime.Options.BrandingEnabled) throw new KeelNotFoundException();
        return new PgBrandingStore(call.Runtime.Postgres.DataSource);
    }

    private static void RequireEdit(KeelCall call)
    {
        if (!call.Permissions.CanEditBranding)
            throw new KeelForbiddenException(MessageCodes.Template(MessageCodes.ForbiddenBranding)) { Code = MessageCodes.ForbiddenBranding };
    }

    private static string Slot(KeelCall call) =>
        call.Http.Request.RouteValues["slot"] is string s && BrandingRules.ImageSlots.Contains(s, StringComparer.Ordinal) ? s : throw new KeelNotFoundException();

    private static string Extension(string contentType) => contentType switch
    {
        ContentSniffer.Png => ".png",
        ContentSniffer.Jpeg => ".jpg",
        _ => ".webp",
    };

    /// <summary>The raw request body, at most <paramref name="maxBytes"/> (413 above, checked up front and while reading); empty ⇒ 400.</summary>
    private static async Task<byte[]> ReadImageAsync(HttpContext http, long maxBytes)
    {
        var request = http.Request;
        if (request.ContentLength > maxBytes) throw new KeelFileTooLargeException(maxBytes);
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = maxBytes;
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        try
        {
            int read;
            while ((read = await request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
            {
                if (buffer.Length + read > maxBytes) throw new KeelFileTooLargeException(maxBytes);
                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new KeelFileTooLargeException(maxBytes);
        }
        if (buffer.Length == 0) throw new KeelQueryException("Empty body.");
        return buffer.ToArray();
    }

    private static async Task SendDocumentAsync(KeelCall call, StoredBranding stored, int status)
    {
        await using var response = new JsonResponse();
        Write(response.Writer, stored, call.Permissions.CanEditBranding);
        await response.Writer.FlushAsync(call.Aborted);
        // The tenant id is part of the hash: equal documents of two tenants never share an ETag.
        Span<byte> tenant = stackalloc byte[16];
        call.Context.TenantId.TryWriteBytes(tenant);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(tenant);
        hash.AppendData(response.Written.Span);
        var etag = "\"" + Convert.ToHexStringLower(hash.GetHashAndReset())[..32] + "\"";
        var headers = call.Http.Response.Headers;
        headers.ETag = etag;
        headers.CacheControl = "private, no-cache";
        headers.Vary = "Authorization, X-Keel-View-As";
        if (status == StatusCodes.Status200OK && HttpMethods.IsGet(call.Http.Request.Method) && Matches(call.Http.Request.Headers.IfNoneMatch, etag))
        {
            call.Http.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        await response.SendAsync(call.Http, status);
    }

    /// <summary>Writes the branding document (images as type, hash and size; the UI loads them from <c>branding/assets/{slot}?v=sha256</c>).</summary>
    internal static void Write(Utf8JsonWriter w, StoredBranding b, bool canEdit)
    {
        w.WriteStartObject();
        String(w, "appName", b.Settings.AppName);
        String(w, "primaryColor", b.Settings.PrimaryColor);
        String(w, "radius", b.Settings.Radius);
        String(w, "font", b.Settings.Font);
        String(w, "theme", b.Settings.Theme);
        foreach (var slot in BrandingRules.ImageSlots)
        {
            if (b.Image(slot) is not { } image)
            {
                w.WriteNull(slot);
                continue;
            }
            w.WriteStartObject(slot);
            w.WriteString("contentType", image.ContentType);
            w.WriteString("sha256", image.Sha256Hex);
            w.WriteNumber("size", image.Size);
            w.WriteEndObject();
        }
        w.WriteNumber("version", b.Version);
        w.WriteBoolean("canEdit", canEdit);
        w.WriteEndObject();
    }

    private static void String(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name); else w.WriteString(name, value);
    }

    private static bool Matches(Microsoft.Extensions.Primitives.StringValues ifNoneMatch, string etag)
    {
        if (ifNoneMatch.Count == 0 || !EntityTagHeaderValue.TryParseList(ifNoneMatch, out var tags)) return false;
        foreach (var tag in tags)
            if (tag.Equals(EntityTagHeaderValue.Any) || string.Equals(tag.Tag.Value, etag, StringComparison.Ordinal)) return true;
        return false;
    }
}
