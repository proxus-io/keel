using System.Security.Cryptography;
using System.Text.Json;
using Keel.Data.Postgres.Settings;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Layered settings (<c>Keel:Settings:Enabled</c>): application defaults (code and <c>Keel:Settings:Defaults:*</c>) → organization defaults
/// (optionally locked) → user preferences. Values are allow-listed tokens, numbers and flags only.
/// <list type="bullet">
/// <item><c>GET /api/settings</c> (every user; under view-as without the user layer): one entry per setting with its type, allowed values,
/// built-in and app default, the organization value and lock, the caller's value, and the effective value with its source; plus both layer
/// versions and what the caller may change. ETag bound to the tenant and user, <c>private, no-cache</c>.</item>
/// <item><c>PUT /api/settings/user</c> <c>{"values":{..}}</c> replaces the caller's preferences (locked keys are 400
/// <c>keel.settings.locked</c>); <c>DELETE</c> resets them. Optional <c>If-Match: "userVersion"</c>.</item>
/// <item><c>PUT /api/settings/tenant</c> <c>{"values":{..},"locked":[..]}</c> replaces the organization defaults; <c>DELETE</c> resets them.
/// Administrators or <c>AllowSettings</c> (no <c>DenySettings</c>), else 403 <c>keel.forbidden.settings</c>; <c>If-Match:
/// "tenantVersion"</c> (409 on a lost update); audited as <c>Keel.Settings</c>.</item>
/// </list>
/// View-as sessions are read-only (the gate allows only <c>settings</c>, and the session refuses writes).
/// </summary>
internal static class SettingsEndpoints
{
    public static async Task GetAsync(KeelCall call)
    {
        var (schema, app) = Schema(call);
        var includeUser = call.ViewAs is null;
        var (tenant, user) = await new PgSettingsStore(call.Runtime.Postgres.DataSource).GetAsync(call.Context, schema, includeUser, call.Aborted);
        await SendAsync(call, schema, app, tenant, includeUser ? user : null);
    }

    public static async Task PutUserAsync(KeelCall call)
    {
        var (schema, _) = Schema(call);
        var expected = call.IfMatchVersion();
        var (tenant, _) = await new PgSettingsStore(call.Runtime.Postgres.DataSource).GetAsync(call.Context, schema, includeUser: false, call.Aborted);
        SettingsLayer layer;
        using (var body = await RequestBody.ReadJsonAsync(call.Http, SettingsRules.MaxBodyBytes))
            layer = SettingsRules.Parse(body.WrittenSpan, schema, SettingScopes.User, tenant.Layer, call.Text);
        await using (var session = call.OpenSession())
        {
            await PgSettingsStore.SaveUserAsync(session, layer, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
            call.Runtime.InvalidateTimeLayers(call.Context.TenantId, call.Context.UserId);
        }
        await GetAsync(call);
    }

    public static async Task DeleteUserAsync(KeelCall call)
    {
        Schema(call);
        var expected = call.IfMatchVersion();
        await using (var session = call.OpenSession())
        {
            await PgSettingsStore.ResetUserAsync(session, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
            call.Runtime.InvalidateTimeLayers(call.Context.TenantId, call.Context.UserId);
        }
        await GetAsync(call);
    }

    public static async Task PutTenantAsync(KeelCall call)
    {
        var (schema, _) = Schema(call);
        RequireTenantEdit(call);
        SettingsLayer layer;
        using (var body = await RequestBody.ReadJsonAsync(call.Http, SettingsRules.MaxBodyBytes))
            layer = SettingsRules.Parse(body.WrittenSpan, schema, SettingScopes.Tenant, text: call.Text);
        var expected = call.IfMatchVersion();
        await using (var session = call.OpenSession())
        {
            await PgSettingsStore.SaveTenantAsync(session, schema, layer, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
            call.Runtime.InvalidateTimeLayers(call.Context.TenantId, null);
        }
        await GetAsync(call);
    }

    public static async Task DeleteTenantAsync(KeelCall call)
    {
        var (schema, _) = Schema(call);
        RequireTenantEdit(call);
        var expected = call.IfMatchVersion();
        await using (var session = call.OpenSession())
        {
            await PgSettingsStore.ResetTenantAsync(session, schema, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
            call.Runtime.InvalidateTimeLayers(call.Context.TenantId, null);
        }
        await GetAsync(call);
    }

    private static (SettingsSchema Schema, IReadOnlyDictionary<string, SettingValue> App) Schema(KeelCall call)
    {
        var options = call.Runtime.Options.Settings;
        if (!options.Enabled) throw new KeelNotFoundException();
        return options.Build(call.Runtime.Catalog.Locales);
    }

    private static void RequireTenantEdit(KeelCall call)
    {
        if (!call.Permissions.CanEditTenantSettings)
            throw new KeelForbiddenException(MessageCodes.Template(MessageCodes.ForbiddenSettings)) { Code = MessageCodes.ForbiddenSettings };
    }

    private static async Task SendAsync(KeelCall call, SettingsSchema schema, IReadOnlyDictionary<string, SettingValue> app,
        StoredSettings tenant, StoredSettings? user)
    {
        await using var response = new JsonResponse();
        var canEditTenant = call.ViewAs is null && call.Permissions.CanEditTenantSettings;
        Write(response.Writer, schema, app, tenant, user, call.Text, canEditTenant, canEditUser: user is not null);
        await response.Writer.FlushAsync(call.Aborted);
        // Tenant and user ids are part of the hash: equal documents of two callers never share an ETag.
        Span<byte> ids = stackalloc byte[32];
        call.Context.TenantId.TryWriteBytes(ids);
        call.Context.UserId.TryWriteBytes(ids[16..]);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(ids);
        hash.AppendData(response.Written.Span);
        var etag = "\"" + Convert.ToHexStringLower(hash.GetHashAndReset())[..32] + "\"";
        var headers = call.Http.Response.Headers;
        headers.ETag = etag;
        headers.CacheControl = "private, no-cache";
        headers.Vary = "Authorization, X-Keel-View-As, X-Keel-Locale, Accept-Language";
        if (HttpMethods.IsGet(call.Http.Request.Method) && Matches(call.Http.Request.Headers.IfNoneMatch, etag))
        {
            call.Http.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        await response.SendAsync(call.Http, StatusCodes.Status200OK);
    }

    /// <summary>
    /// <c>{"settings":[{"key","type","choices"?,"min"?,"max"?,"default","app","scopes":[..],"group","caption","tenant","locked","user",
    /// "value","source"}],"tenantVersion","userVersion","canEditTenant","canEditUser"}</c>; <c>user</c> is null under view-as.
    /// </summary>
    internal static void Write(Utf8JsonWriter w, SettingsSchema schema, IReadOnlyDictionary<string, SettingValue> app, StoredSettings tenant,
        StoredSettings? user, TextSource text, bool canEditTenant, bool canEditUser)
    {
        var resolved = SettingsRules.Resolve(schema, app, tenant.Layer, user?.Layer);
        w.WriteStartObject();
        w.WriteStartArray("settings");
        foreach (var r in resolved)
        {
            var s = r.Setting;
            w.WriteStartObject();
            w.WriteString("key", s.Key);
            w.WriteString("type", s.Kind switch
            {
                SettingKind.Choice => "choice",
                SettingKind.Token => "token",
                SettingKind.Int => "int",
                SettingKind.TimeZone => "timeZone",
                SettingKind.Locale => "locale",
                _ => "bool",
            });
            if (s.Kind == SettingKind.Choice)
            {
                w.WriteStartArray("choices");
                foreach (var c in s.Choices) w.WriteStringValue(c);
                w.WriteEndArray();
            }
            if (s.Kind == SettingKind.Int)
            {
                w.WriteNumber("min", s.Min);
                w.WriteNumber("max", s.Max);
            }
            Value(w, "default", s.Default);
            Value(w, "app", app.GetValueOrDefault(s.Key));
            w.WriteStartArray("scopes");
            if ((s.Scopes & SettingScopes.Tenant) != 0) w.WriteStringValue("tenant");
            if ((s.Scopes & SettingScopes.User) != 0) w.WriteStringValue("user");
            w.WriteEndArray();
            w.WriteString("group", s.Group);
            w.WriteString("caption", text.Find("setting:" + s.Key) ?? s.Caption);
            Value(w, "tenant", tenant.Layer.Values.GetValueOrDefault(s.Key));
            w.WriteBoolean("locked", r.Locked);
            Value(w, "user", user?.Layer.Values.GetValueOrDefault(s.Key));
            Value(w, "value", r.Value);
            w.WriteString("source", r.Source switch
            {
                SettingSource.User => "user",
                SettingSource.Tenant => "tenant",
                SettingSource.App => "app",
                _ => "default",
            });
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("tenantVersion", tenant.Version);
        if (user is null) w.WriteNull("userVersion"); else w.WriteNumber("userVersion", user.Version);
        w.WriteBoolean("canEditTenant", canEditTenant);
        w.WriteBoolean("canEditUser", canEditUser);
        w.WriteEndObject();
    }

    private static void Value(Utf8JsonWriter w, string name, SettingValue? value)
    {
        w.WritePropertyName(name);
        if (value is null) w.WriteNullValue(); else value.WriteTo(w);
    }

    private static bool Matches(Microsoft.Extensions.Primitives.StringValues ifNoneMatch, string etag)
    {
        if (ifNoneMatch.Count == 0 || !EntityTagHeaderValue.TryParseList(ifNoneMatch, out var tags)) return false;
        foreach (var tag in tags)
            if (tag.Equals(EntityTagHeaderValue.Any) || string.Equals(tag.Tag.Value, etag, StringComparison.Ordinal)) return true;
        return false;
    }
}
